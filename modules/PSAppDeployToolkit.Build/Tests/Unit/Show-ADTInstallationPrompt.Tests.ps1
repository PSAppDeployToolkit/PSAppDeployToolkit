BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Show-ADTInstallationPrompt' {
    # Only the silent path is exercised. A prompt shown for real waits on a person answering it, which is
    # left to the user interface effort.
    Context 'In a silent deployment' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'PromptSilent' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop

            # Stand in for the client, keeping any dialog from reaching the user.
            $script:ShowsSomething = { $ShowModalDialog -or $ShowProgressDialog -or $ShowBalloonTip -or $InitCloseAppsDialog -or $PromptToCloseApps -or $MinimizeAllWindows }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { } -ParameterFilter $script:ShowsSomething
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Shows nothing' {
            # A prompt in a silent deployment would block it until the timeout, which is the worst of both
            # outcomes: nobody sees it and the deployment stalls anyway.
            { Show-ADTInstallationPrompt -Message 'Nothing should appear' -ButtonRightText 'OK' -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Says why it showed nothing' {
            Show-ADTInstallationPrompt -Message 'Nothing should appear' -ButtonRightText 'OK' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*Bypassing*' }
        }

        It 'Returns nothing' {
            Show-ADTInstallationPrompt -Message 'Nothing should appear' -ButtonRightText 'OK' -ErrorAction Stop | Should -BeNullOrEmpty
        }

        It 'Requires at least one button' {
            # Checked ahead of the silent bypass, so an undismissable prompt is reported when it is written
            # rather than on the first interactive run. Asked here as the session supplies the title.
            { Show-ADTInstallationPrompt -Message 'Anything' -ErrorAction Stop } | Should -Throw -ErrorId 'MandatoryParameterMissing,Show-ADTInstallationPrompt'
        }
        It 'Returns nothing when it was asked for input' {
            # The caller is expecting a string back, so the silent path has to give them nothing to test
            # rather than an empty answer that reads as a real one.
            Show-ADTInstallationPrompt -Message 'Nothing should appear' -ButtonRightText 'OK' -RequestInput -ErrorAction Stop | Should -BeNullOrEmpty
        }
    }

    Context 'In an interactive deployment' {
        BeforeEach {
            # Whoever the prompt would be shown to. The client is stood in for, so nothing reaches them, and answers with
            # the prompt's timeout, the one result it can be handed without a dialog.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.CustomDialogResult]::DefaultResult }
            Mock -ModuleName PSAppDeployToolkit Test-ADTClientServerActive { $false }
        }

        It 'Hands back the answer, just the once' {
            $result = @(Show-ADTInstallationPrompt -Message 'Pester' -Title 'Pester' -Subtitle 'Pester' -ButtonRightText 'OK' -NoExitOnTimeout -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -Be ([PSADT.UserInterface.DialogResults.CustomDialogResult]::DefaultResult)
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Show-ADTInstallationPrompt -Message 'Pester' -Title 'Pester' -Subtitle 'Pester' -ButtonRightText 'OK' -NoExitOnTimeout -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Show-ADTInstallationPrompt') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Requires a message' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationPrompt) | Should -BeFalse
        }


        It 'Refuses a default answer without asking for input' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationPrompt) -Parameter Message, Title, Subtitle, DefaultValue | Should -BeFalse
        }

        It 'Refuses a default answer alongside a secure one' {
            # A secure prompt returns a SecureString, which there is no way to prefill from a plain one.
            { Show-ADTInstallationPrompt -Message 'Anything' -RequestInput -DefaultValue 'preset' -SecureInput -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
