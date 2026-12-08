BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Invoke-ADTFunctionErrorHandler' {
    Context 'Functionality' {
        BeforeAll {
            # Mirrors how every module function uses the pair: initialise, do the work, and hand any failure
            # to the handler, which decides whether to rethrow based on what the caller asked for.
            function Test-Probe
            {
                [CmdletBinding()]
                [OutputType([System.String])]
                param
                (
                    [Parameter(Mandatory = $false)]
                    [System.Collections.Hashtable]$HandlerSplat = @{},

                    [Parameter(Mandatory = $false)]
                    [System.Management.Automation.SwitchParameter]$ForceStop,

                    [Parameter(Mandatory = $false)]
                    [System.Management.Automation.SwitchParameter]$WriteAgain
                )

                # Forced the way Open-ADTSession forces it, so that the caller cannot override it.
                if ($ForceStop)
                {
                    $PSBoundParameters.ErrorAction = [System.Management.Automation.ActionPreference]::Stop
                }
                Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
                try
                {
                    throw 'the deliberate failure'
                }
                catch
                {
                    Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ @HandlerSplat
                }

                # A failure of the probe's own, written after the handler has dealt with the first.
                if ($WriteAgain)
                {
                    $PSCmdlet.WriteError([System.Management.Automation.ErrorRecord]::new([System.Exception]::new('the second failure'), 'SecondFailure', [System.Management.Automation.ErrorCategory]::NotSpecified, $null))
                }
                return 'reached the end'
            }
        }

        It 'Rethrows when the caller asked to stop' {
            { Test-Probe -ErrorAction Stop } | Should -Throw -ExpectedMessage '*the deliberate failure*'
        }

        It 'Throws the failure rather than writing it when the caller asked to stop' {
            # Writing it stops the caller too, but leaves an ActionPreferenceStopException in their error variable.
            try
            {
                $null = Test-Probe -ErrorAction Stop -ErrorVariable probeErrors
            }
            catch
            {
                $null = $_
            }
            $probeErrors | & { process { if ($_ -is [System.Management.Automation.ActionPreferenceStopException]) { return $_ } } } | Should -BeNullOrEmpty
        }

        It 'Stops a function that forced it to, whatever the caller asked' {
            { Test-Probe -ForceStop -ErrorAction SilentlyContinue } | Should -Throw -ExpectedMessage '*the deliberate failure*'
        }

        It 'Carries on when told to, whatever the caller asked' {
            # The calling command's own -ErrorAction would otherwise decide what becomes of the error it writes.
            Test-Probe -HandlerSplat @{ ErrorAction = 'SilentlyContinue' } -ErrorAction Stop | Should -BeExactly 'reached the end'
        }

        It 'Keeps quiet when told to, whatever the caller asked' {
            $stream = Test-Probe -HandlerSplat @{ ErrorAction = 'SilentlyContinue' } -ErrorAction Continue 2>&1
            $stream | & { process { if ($_ -is [System.Management.Automation.ErrorRecord]) { return $_ } } } | Should -BeNullOrEmpty
        }

        It 'Shows the failure without stopping when told to continue, whatever the caller asked' {
            # Still written as the calling command's own error.
            $stream = Test-Probe -HandlerSplat @{ ErrorAction = 'Continue' } -ErrorAction Stop 2>&1
            $records = @($stream | & { process { if ($_ -is [System.Management.Automation.ErrorRecord]) { return $_ } } })
            $records.Count | Should -Be 1
            $records[0].FullyQualifiedErrorId | Should -BeExactly 'the deliberate failure,Test-Probe'
        }

        It 'Gives the caller their error action back once the failure is written' {
            # The second failure is the probe's own, so the caller's -ErrorAction Stop applies to it again.
            { Test-Probe -HandlerSplat @{ ErrorAction = 'SilentlyContinue' } -WriteAgain -ErrorAction Stop } | Should -Throw -ErrorId 'SecondFailure,Test-Probe'
        }

        It 'Leaves the caller its own preference once the failure is written, when it was given no error action' {
            # The probe's own preference is the Stop that Initialize-ADTFunction sets, so its second failure stops it.
            { Test-Probe -HandlerSplat @{ ErrorAction = 'SilentlyContinue' } -WriteAgain } | Should -Throw -ErrorId 'SecondFailure,Test-Probe'
        }

        It 'Writes nothing when told to ignore the failure' {
            # Windows PowerShell refuses Ignore as a preference variable unless it is held as a string.
            Test-Probe -HandlerSplat @{ ErrorAction = 'Ignore' } 2>&1 | Should -BeExactly 'reached the end'
        }

        It 'Lets the caller carry on when they asked to continue' {
            # The caller's own ErrorAction is what decides this, recovered from the OriginalErrorAction that
            # Initialize-ADTFunction archived off.
            Test-Probe -ErrorAction SilentlyContinue -ErrorVariable probeErrors | Should -BeExactly 'reached the end'
        }

        It 'Carries the original failure into the error it writes' {
            $null = Test-Probe -ErrorAction SilentlyContinue -ErrorVariable probeErrors
            $probeErrors[0].Exception.Message | Should -BeLike '*the deliberate failure*'
        }

        It 'Stays quiet with -Silent' {
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            { Test-Probe -HandlerSplat @{ Silent = $true } -ErrorAction Stop } | Should -Throw -ExpectedMessage '*the deliberate failure*'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Rejects -Silent alongside a log message' {
            # They sit in different parameter sets: a silent handler has nothing to log.
            { Test-Probe -HandlerSplat @{ Silent = $true; LogMessage = 'anything' } } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Resolves the error record into the log when the caller asked to <CallerAction> and the handler was given <Given>' -ForEach @(
            @{ CallerAction = 'Continue'; Given = 'nothing more'; HandlerSplat = @{} }
            @{ CallerAction = 'Stop'; Given = 'nothing more'; HandlerSplat = @{} }
            @{ CallerAction = 'Continue'; Given = '-DisableErrorResolving:$false'; HandlerSplat = @{ DisableErrorResolving = $false } }
            @{ CallerAction = 'Stop'; Given = '-DisableErrorResolving:$false'; HandlerSplat = @{ DisableErrorResolving = $false } }
            @{ CallerAction = 'SilentlyContinue'; Given = '-DisableErrorResolving:$false'; HandlerSplat = @{ DisableErrorResolving = $false } }
            @{ CallerAction = 'Ignore'; Given = '-DisableErrorResolving:$false'; HandlerSplat = @{ DisableErrorResolving = $false } }
            @{ CallerAction = 'Continue'; Given = '-ResolveErrorProperties'; HandlerSplat = @{ ResolveErrorProperties = 'Message' } }
            @{ CallerAction = 'Stop'; Given = '-ResolveErrorProperties'; HandlerSplat = @{ ResolveErrorProperties = 'Message' } }
            @{ CallerAction = 'SilentlyContinue'; Given = '-ResolveErrorProperties'; HandlerSplat = @{ ResolveErrorProperties = 'Message' } }
            @{ CallerAction = 'Ignore'; Given = '-ResolveErrorProperties'; HandlerSplat = @{ ResolveErrorProperties = 'Message' } }
            @{ CallerAction = 'Continue'; Given = '-AdditionalResolveErrorProperties'; HandlerSplat = @{ AdditionalResolveErrorProperties = 'CategoryInfo' } }
            @{ CallerAction = 'Stop'; Given = '-AdditionalResolveErrorProperties'; HandlerSplat = @{ AdditionalResolveErrorProperties = 'CategoryInfo' } }
            @{ CallerAction = 'SilentlyContinue'; Given = '-AdditionalResolveErrorProperties'; HandlerSplat = @{ AdditionalResolveErrorProperties = 'CategoryInfo' } }
            @{ CallerAction = 'Ignore'; Given = '-AdditionalResolveErrorProperties'; HandlerSplat = @{ AdditionalResolveErrorProperties = 'CategoryInfo' } }
        ) {
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            if ($CallerAction -eq 'Stop')
            {
                { Test-Probe -HandlerSplat $HandlerSplat -ErrorAction Stop } | Should -Throw -ExpectedMessage '*the deliberate failure*'
            }
            else
            {
                $null = Test-Probe -HandlerSplat $HandlerSplat -ErrorAction $CallerAction 2>$null
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -clike "the deliberate failure`n*" } -Times 1 -Exactly
        }

        It 'Logs the message alone when the caller asked to <CallerAction> and the handler was given <Given>' -ForEach @(
            @{ CallerAction = 'Continue'; Given = '-DisableErrorResolving'; HandlerSplat = @{ DisableErrorResolving = $true } }
            @{ CallerAction = 'Stop'; Given = '-DisableErrorResolving'; HandlerSplat = @{ DisableErrorResolving = $true } }
            @{ CallerAction = 'SilentlyContinue'; Given = 'nothing more'; HandlerSplat = @{} }
            @{ CallerAction = 'Ignore'; Given = 'nothing more'; HandlerSplat = @{} }
            @{ CallerAction = 'SilentlyContinue'; Given = '-DisableErrorResolving'; HandlerSplat = @{ DisableErrorResolving = $true } }
            @{ CallerAction = 'Ignore'; Given = '-DisableErrorResolving'; HandlerSplat = @{ DisableErrorResolving = $true } }
        ) {
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            if ($CallerAction -eq 'Stop')
            {
                { Test-Probe -HandlerSplat $HandlerSplat -ErrorAction Stop } | Should -Throw -ExpectedMessage '*the deliberate failure*'
            }
            else
            {
                $null = Test-Probe -HandlerSplat $HandlerSplat -ErrorAction $CallerAction 2>$null
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -ceq 'the deliberate failure' } -Times 1 -Exactly
        }

        It 'Appends the message of the failure to the given log message when not resolving the record' {
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            $null = Test-Probe -HandlerSplat @{ LogMessage = 'The probe failed.'; DisableErrorResolving = $true } -ErrorAction Continue 2>$null
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -ceq 'The probe failed. the deliberate failure' } -Times 1 -Exactly
        }

        It 'Resolves a default property once when it is also named as an additional one' {
            # Resolve-ADTErrorRecord refuses a property named twice, whatever its casing, and that refusal would replace the failure.
            Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
            $null = Test-Probe -HandlerSplat @{ AdditionalResolveErrorProperties = 'targetObject', 'CategoryInfo' } -ErrorAction Continue 2>$null
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and (@($Message -split '\r?\n' -match '^TargetObject\s*:').Count -eq 1) -and (@($Message -split '\r?\n' -match '^CategoryInfo\s*:').Count -eq 1) } -Times 1 -Exactly
        }

        It 'Rejects two error resolution modes at once' {
            { Test-Probe -HandlerSplat @{ DisableErrorResolving = $true; ResolveErrorProperties = 'Message' } } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Requires an error record to handle' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Invoke-ADTFunctionErrorHandler) -Parameter Cmdlet, SessionState | Should -BeFalse
        }
    }
}
