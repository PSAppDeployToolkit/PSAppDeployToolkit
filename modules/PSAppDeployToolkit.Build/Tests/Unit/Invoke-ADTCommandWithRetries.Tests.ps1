BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # A probe that fails a set number of times, then succeeds.
    # A CommandInfo reaches it, where a mock of the name would not.
    $script:ProbeAttempts = 0
    function Test-ADTRetryProbe
    {
        param
        (
            [Parameter(Mandatory = $false)]
            [System.Int32]$FailTimes = 0,

            [Parameter(Mandatory = $false)]
            [System.String]$Return = 'succeeded',

            [Parameter(Mandatory = $false)]
            [System.String]$Partial
        )

        $script:ProbeAttempts++
        if ($script:ProbeAttempts -le $FailTimes)
        {
            if ($Partial)
            {
                $Partial
            }
            throw "deliberate failure $($script:ProbeAttempts)"
        }
        return $Return
    }
    $script:Probe = Get-Command Test-ADTRetryProbe

    # A probe that hands back a null of its own.
    function Test-ADTRetryNullProbe
    {
        $script:ProbeAttempts++
        return $null
    }
    $script:NullProbe = Get-Command Test-ADTRetryNullProbe
}

Describe 'Invoke-ADTCommandWithRetries' {
    BeforeEach {
        $script:ProbeAttempts = 0
    }

    Context 'Functionality' {
        It 'Runs the command once when it succeeds' {
            # Deliberately passes nothing through to the target. That leaves $Parameters null, which used to
            # throw out of Convert-ADTValuesFromRemainingArguments and broke every argument-free call.
            Invoke-ADTCommandWithRetries -Command $script:Probe -ErrorAction Stop | Should -BeExactly 'succeeded'
            $script:ProbeAttempts | Should -Be 1
        }

        It 'Resolves a command given by name, with no arguments of its own' {
            Invoke-ADTCommandWithRetries -Command Get-ADTPowerShellProcessPath -ErrorAction Stop | Should -Not -BeNullOrEmpty
        }

        It 'Resolves a command given by name, with arguments' {
            # The name path goes through the module's own command table rather than the CommandInfo branch
            # the rest of these use.
            Invoke-ADTCommandWithRetries -Command Get-ADTFreeDiskSpace -Drive $env:SystemDrive -ErrorAction Stop | Should -BeOfType ([System.UInt64])
        }

        It 'Retries until the command succeeds' {
            Invoke-ADTCommandWithRetries -Command $script:Probe -SleepDuration 0.01 -FailTimes 2 -ErrorAction Stop | Should -BeExactly 'succeeded'
            $script:ProbeAttempts | Should -Be 3
        }

        It 'Hands back nothing from an attempt that failed part way' {
            # Each attempt is collected whole, so only the one that succeeded is handed back.
            $result = @(Invoke-ADTCommandWithRetries -Command $script:Probe -SleepDuration 0.01 -FailTimes 1 -Partial 'partial' -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeExactly 'succeeded'
        }

        It 'Hands back a null the command returns' {
            $result = @(Invoke-ADTCommandWithRetries -Command $script:NullProbe -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeNullOrEmpty
        }

        It 'Hands back nothing once every attempt has failed' {
            @(Invoke-ADTCommandWithRetries -Command $script:Probe -Retries 1 -SleepDuration 0.01 -FailTimes 99 -ErrorAction SilentlyContinue).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself, without running the command again' {
            # Written out after the retries, keeping a downstream failure its own.
            $script:Ran = 0
            $failure = { Invoke-ADTCommandWithRetries -Command $script:Probe -SleepDuration 0.01 -ErrorAction Stop | ForEach-Object { $script:Ran++; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            $script:ProbeAttempts | Should -Be 1
            $script:Ran | Should -Be 1
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Warning' } -Times 0 -Exactly
        }

        It 'Passes on the last failure of one of the toolkit''s own commands as it stands, under -ErrorAction <Label>' -ForEach @(
            @{ Label = 'SilentlyContinue'; Splat = @{ ErrorAction = 'SilentlyContinue' } }
            @{ Label = 'Stop'; Splat = @{ ErrorAction = 'Stop' } }
            @{ Label = 'left out'; Splat = @{} }
        ) {
            # The toolkit's commands report their own failures.
            # Their last one passes over this function's catches whatever -ErrorAction says.
            # It keeps the error id the command gave it.
            $Error.Clear()
            { Invoke-ADTCommandWithRetries -Command (Get-Command Get-ADTShortcut) -LiteralPath "$TestDrive\Missing.lnk" -Retries 1 -SleepDuration ([System.TimeSpan]::FromMilliseconds(10)) @Splat } | Should -Throw -ErrorId 'LiteralPathNotFound,Get-ADTShortcut'
            @($Error | Where-Object { ($_ -is [System.Management.Automation.ErrorRecord]) -and ($_.FullyQualifiedErrorId -like 'VariableIsUndefined*') }).Count | Should -Be 0
        }

        It 'Passes remaining arguments through to the command' {
            Invoke-ADTCommandWithRetries -Command $script:Probe -SleepDuration 0.01 -Return 'passed-through' -ErrorAction Stop | Should -BeExactly 'passed-through'
        }

        It 'Makes one more attempt than the retry count before giving up' {
            # -Retries counts the retries after the first attempt, so 2 means three attempts in all.
            { Invoke-ADTCommandWithRetries -Command $script:Probe -Retries 2 -SleepDuration 0.01 -FailTimes 99 -ErrorAction Stop } | Should -Throw -ExpectedMessage 'deliberate failure 3'
            $script:ProbeAttempts | Should -Be 3
        }

        It 'Surfaces the failure from the final attempt' {
            { Invoke-ADTCommandWithRetries -Command $script:Probe -Retries 1 -SleepDuration 0.01 -FailTimes 99 -ErrorAction Stop } | Should -Throw -ExpectedMessage 'deliberate failure 2'
        }

        It 'Waits the requested duration between attempts' {
            $elapsed = Measure-Command { { Invoke-ADTCommandWithRetries -Command $script:Probe -Retries 1 -SleepDuration 0.25 -FailTimes 99 -ErrorAction Stop } | Should -Throw -ExpectedMessage 'deliberate failure 2' }
            $script:ProbeAttempts | Should -Be 2
            $elapsed.TotalMilliseconds | Should -BeGreaterThan 200
        }

        It 'Stops retrying once the maximum elapsed time has passed' {
            $elapsed = Measure-Command { { Invoke-ADTCommandWithRetries -Command $script:Probe -Retries 20 -SleepDuration 0.2 -MaximumElapsedTime 0.5 -FailTimes 99 -ErrorAction Stop } | Should -Throw -ExpectedMessage 'deliberate failure *' }
            # The clock is checked after sleeping, so it can overshoot by one sleep, but it must give up well
            # before the twenty retries would have.
            $elapsed.TotalSeconds | Should -BeLessThan 2
            $script:ProbeAttempts | Should -BeGreaterThan 1
            $script:ProbeAttempts | Should -BeLessThan 10
        }
    }

    Context 'Input Validation' {
        It 'Should verify that -<Parameter> is greater than zero' -ForEach @(
            @{ Parameter = 'Retries' }
            @{ Parameter = 'SleepDuration' }
            @{ Parameter = 'MaximumElapsedTime' }
        ) {
            $splat = @{ Command = $script:Probe; $Parameter = 0 }
            { Invoke-ADTCommandWithRetries @splat -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException]) -ErrorId 'ParameterArgumentValidationError,Invoke-ADTCommandWithRetries'
        }

        It 'Should accept a bare number as seconds for -<Parameter>' -ForEach @(
            @{ Parameter = 'SleepDuration' }
            @{ Parameter = 'MaximumElapsedTime' }
        ) {
            # TimeSpanTransformation reads a bare number as seconds, which is what the help's examples use.
            $splat = @{ Command = $script:Probe; Return = 'ok'; $Parameter = 90 }
            Invoke-ADTCommandWithRetries @splat -ErrorAction Stop | Should -BeExactly 'ok'
        }
    }
}
