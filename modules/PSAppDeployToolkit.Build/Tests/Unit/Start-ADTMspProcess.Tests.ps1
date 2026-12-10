BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Start-ADTMspProcess' {
    # Contract only. Applying a patch changes installed software on the machine running the tests.
    Context 'Input Validation' {
        It 'Refuses a patch that is not there' {
            { Start-ADTMspProcess -FilePath "$TestDrive\NeverExisted.msp" -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMspProcess'
        }

        It 'Requires a patch to apply' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Start-ADTMspProcess) | Should -BeFalse
        }

        It 'Refuses a blank path' {
            { Start-ADTMspProcess -FilePath '   ' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }

    Context 'Handing back its result' {
        BeforeAll {
            # Start-ADTMsiProcess is stood in for. No patch is applied.
            Mock -ModuleName PSAppDeployToolkit Start-ADTMsiProcess { [PSADT.ProcessManagement.ProcessResult]::new(0, $null, $null, $null) }
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped. Should can't tell a null from nothing.
            @(Start-ADTMspProcess -FilePath "$TestDrive\Probe.msp" -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself' {
            # The output leaves the function outside its catch.
            $failure = { Start-ADTMspProcess -FilePath "$TestDrive\Probe.msp" -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }

    Context 'Not waiting' {
        BeforeAll {
            # Start-ADTMsiProcess is stood in for. No patch is applied.
            Mock -ModuleName PSAppDeployToolkit Start-ADTMsiProcess { }
        }

        It 'Hands -NoWait on' {
            Start-ADTMspProcess -FilePath "$TestDrive\Probe.msp" -NoWait -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 1 -Exactly -ParameterFilter { $NoWait }
        }

        It 'Refuses -NoWait with -<Parameter> at its own call' -ForEach @(
            @{ Parameter = 'SuccessExitCodes'; Value = 0 }
            @{ Parameter = 'RebootExitCodes'; Value = 3010 }
            @{ Parameter = 'IgnoreExitCodes'; Value = '1' }
            @{ Parameter = 'ExitOnProcessFailure'; Value = $true }
        ) {
            $arguments = @{ FilePath = "$TestDrive\Probe.msp"; NoWait = $true; $Parameter = $Value }
            { Start-ADTMspProcess @arguments -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Start-ADTMspProcess'
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTMsiProcess -Times 0 -Exactly
        }

        It 'Refuses -NoWait with -<Parameter> for another account' -ForEach @(
            @{ Parameter = 'SuccessExitCodes'; Value = 0 }
            @{ Parameter = 'RebootExitCodes'; Value = 3010 }
            @{ Parameter = 'IgnoreExitCodes'; Value = '1' }
            @{ Parameter = 'ExitOnProcessFailure'; Value = $true }
        ) {
            $command = Get-Command Start-ADTMspProcess
            Test-ADTParameterSetSatisfied -Command $command -Parameter FilePath, RunAsActiveUser, NoWait | Should -BeTrue
            Test-ADTParameterSetSatisfied -Command $command -Parameter FilePath, RunAsActiveUser, NoWait, $Parameter | Should -BeFalse
            Test-ADTParameterSetSatisfied -Command $command -Parameter FilePath, UseUnelevatedToken, NoWait | Should -BeTrue
            Test-ADTParameterSetSatisfied -Command $command -Parameter FilePath, UseUnelevatedToken, NoWait, $Parameter | Should -BeFalse
        }
    }
}
