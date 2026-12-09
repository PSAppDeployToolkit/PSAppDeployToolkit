BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # Looking for a prompt already open goes through the user's session, which no test here may reach.
    Mock -ModuleName PSAppDeployToolkit Get-ADTWindowTitle { }
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Show-ADTInstallationRestartPrompt' {
    # -AllowSilentRestart arms a restart for when the invocation exits, which is not something a test run
    # gets to do to the machine it is running on. Exit-ADTInvocation is mocked above, so none ever goes ahead.
    Context 'In a silent deployment' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'RestartPromptSilent' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop

            # Stand in for the client, keeping any dialog from reaching the user.
            $script:ShowsSomething = { $ShowModalDialog -or $ShowProgressDialog -or $ShowBalloonTip -or $InitCloseAppsDialog -or $PromptToCloseApps -or $MinimizeAllWindows }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { } -ParameterFilter $script:ShowsSomething
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterEach {
            # Two tests below arm a restart deliberately, and the module state holding it outlives the
            # session that set it, so every other test here would inherit it.
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions = $null
            }
        }

        It 'Shows nothing and restarts nothing' {
            { Show-ADTInstallationRestartPrompt -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Says it skipped the restart' {
            # Silence alone is not enough here: a deployment that expected a restart needs the log to say
            # plainly that it did not happen and why.
            Show-ADTInstallationRestartPrompt -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*Skipping restart*' }
        }

        It 'Arms nothing for the end of the deployment' {
            Show-ADTInstallationRestartPrompt -ErrorAction Stop
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions | Should -BeNullOrEmpty
            }
        }

        It 'Returns nothing' {
            @(Show-ADTInstallationRestartPrompt -ErrorAction Stop).Count | Should -Be 0
        }

        # -Force is the way past the silence, and the dialog it reaches is mocked out because showing a
        # real one would leave a window open on the machine running the tests.
        It 'Shows the prompt anyway when forced' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
            Show-ADTInstallationRestartPrompt -Force -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter { $ShowModalDialog -and ($DialogType -eq 'RestartDialog') }
        }

        # -CustomMessageText must not depend on -CustomMessage, matching Show-ADTInstallationWelcome.
        It 'Shows the custom message <Name>' -ForEach @(
            @{ Name = 'from -CustomMessageText alone'; Splat = @{ CustomMessageText = 'Custom text' }; Expected = 'Custom text' }
            @{ Name = 'from -CustomMessageText over -CustomMessage'; Splat = @{ CustomMessage = $true; CustomMessageText = 'Custom text' }; Expected = 'Custom text' }
            @{ Name = 'as nothing when neither is given'; Splat = @{}; Expected = $null }
        ) {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
            Show-ADTInstallationRestartPrompt -Force @Splat -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter { $ShowModalDialog -and ($Options.CustomMessageText -ceq $Expected) } -Times 1 -Exactly
        }

        It 'Forwards the exact Fluent accent option to the restart dialog' {
            $config = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTConfig -ErrorAction Stop }
            $originalExact = $config.UI.FluentAccentColorExact
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }

            try
            {
                $config.UI.FluentAccentColorExact = $true
                Show-ADTInstallationRestartPrompt -Force -ErrorAction Stop

                Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter {
                    $ShowModalDialog -and ($DialogType -eq 'RestartDialog') -and $Options.FluentAccentColorExact
                }
            }
            finally
            {
                $config.UI.FluentAccentColorExact = $originalExact
            }
        }

        # Asking for both is not a contradiction the binder can catch, so the function has to decide, and
        # a caller who asked to see the dialog gets to see it rather than having a restart armed behind it.
        It 'Prefers the forced prompt over arming a silent restart' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
            Show-ADTInstallationRestartPrompt -AllowSilentRestart -Force -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter { $ShowModalDialog -and ($DialogType -eq 'RestartDialog') }
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions | Should -BeNullOrEmpty
            }
        }

        # Forcing the prompt cannot conjure someone to answer it, and a restart nobody asked to happen
        # silently is not the consolation prize. -AllowSilentRestart is the only thing that permits one.
        It 'Restarts nothing when forced with no user logged on' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
            Show-ADTInstallationRestartPrompt -Force -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -Times 0 -Exactly
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions | Should -BeNullOrEmpty
            }
        }

        It 'Arms the restart when allowed with no user logged on' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { }
            Show-ADTInstallationRestartPrompt -AllowSilentRestart -Force -ErrorAction Stop
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions | Should -Not -BeNullOrEmpty
            }
        }

        # A prompt already open is counting down to a restart of its own, so another is not shown over it, and
        # nothing is armed behind it either. It is found by the title every restart prompt is given.
        It 'Leaves a prompt that is already open alone' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
            Mock -ModuleName PSAppDeployToolkit Get-ADTWindowTitle { [pscustomobject]@{ WindowTitle = 'Pester' } }
            $title = (Get-ADTStringTable -ErrorAction Stop).RestartPrompt.Title

            Show-ADTInstallationRestartPrompt -AllowSilentRestart -Force -ErrorAction Stop

            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTWindowTitle -Times 1 -Exactly -ParameterFilter { ($WindowTitle -eq $title) -and ($PesterBoundParameters['InformationAction'] -eq 'SilentlyContinue') }
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*existing restart prompt was detected*' }
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions | Should -BeNullOrEmpty
            }
        }

        # The same holds without -Force, where the deployment's silence would otherwise arm one.
        It 'Arms nothing behind a prompt that is already open' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Get-ADTWindowTitle { [pscustomobject]@{ WindowTitle = 'Pester' } }

            Show-ADTInstallationRestartPrompt -AllowSilentRestart -ErrorAction Stop

            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*existing restart prompt was detected*' }
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions | Should -BeNullOrEmpty
            }
        }

        # Looking starts a client as the logged-on user, which can fail where the restart's own client, run
        # as the caller, would not. The real lookup runs here, so its failure is handled as it would be.
        It 'Arms the restart even when it cannot look for a prompt already open' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Get-ADTWindowTitle { & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Get-ADTWindowTitle') @PesterBoundParameters }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { throw 'The client could not be started.' }

            $streamed = Show-ADTInstallationRestartPrompt -AllowSilentRestart -ErrorAction Stop 2>&1

            @($streamed).Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTWindowTitle') -and ($Message -like 'Failed to get requested window title(s).*The client could not be started.*') }
            InModuleScope -ModuleName PSAppDeployToolkit {
                $Module.State.RestartOnExitOptions | Should -Not -BeNullOrEmpty
            }
        }

        It 'Shows the prompt anyway when forced, even when it cannot look for one already open' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Get-ADTWindowTitle { & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Get-ADTWindowTitle') @PesterBoundParameters }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { throw 'The client could not be started.' } -ParameterFilter { $GetProcessWindowInfo }

            Show-ADTInstallationRestartPrompt -Force -ErrorAction Stop

            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -Times 1 -Exactly -ParameterFilter { $ShowModalDialog -and ($DialogType -eq 'RestartDialog') }
        }
    }

    Context 'Outside a deployment session' {
        BeforeEach {
            # The prompt is waited for here, so its answer comes back. The client is stood in for, so nothing reaches the
            # user, and answers as though they had cancelled.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.RestartDialogResult]::Cancel }
        }

        It 'Hands back the answer, just the once' {
            $result = @(Show-ADTInstallationRestartPrompt -Title 'Pester' -Subtitle 'Pester' -AllowCancel -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -Be ([PSADT.UserInterface.DialogResults.RestartDialogResult]::Cancel)
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Show-ADTInstallationRestartPrompt -Title 'Pester' -Subtitle 'Pester' -AllowCancel -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Show-ADTInstallationRestartPrompt') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Refuses a countdown that is not a duration' {
            { Show-ADTInstallationRestartPrompt -InteractiveCountdown 'soon' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a silent countdown without a silent restart' {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationRestartPrompt) -Parameter SilentCountdown, Title, Subtitle | Should -BeFalse
        }

        # A countdown and no countdown at all remain the two ways of shaping the dialog, so naming both
        # is still a contradiction whether or not the call also says what to do in silence.
        It 'Refuses a countdown alongside no countdown <Name>' -ForEach @(
            @{ Name = 'on its own'; Parameter = 'InteractiveCountdown', 'NoInteractiveCountdown', 'Title', 'Subtitle' }
            @{ Name = 'with a silent restart'; Parameter = 'InteractiveCountdown', 'NoInteractiveCountdown', 'AllowSilentRestart', 'Title', 'Subtitle' }
            @{ Name = 'with a hide cutoff'; Parameter = 'InteractiveCountdownNoHide', 'NoInteractiveCountdown', 'Title', 'Subtitle' }
        ) {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationRestartPrompt) -Parameter $Parameter | Should -BeFalse
        }

        # Every one of these is what deployments written before the renames call the parameter, and the
        # aliases are what keep those scripts reaching the same parameter as before. -Countdown is the one
        # that cannot be left to abbreviation: without an alias of its own it is a prefix of both
        # -InteractiveCountdown and -InteractiveCountdownNoHide, and the binder refuses it as ambiguous.
        It 'Answers to the former name -<Former>' -ForEach @(
            @{ Former = 'Countdown'; Current = 'InteractiveCountdown' }
            @{ Former = 'CountdownSeconds'; Current = 'InteractiveCountdown' }
            @{ Former = 'CountdownNoHide'; Current = 'InteractiveCountdownNoHide' }
            @{ Former = 'CountdownNoHideSeconds'; Current = 'InteractiveCountdownNoHide' }
            @{ Former = 'NoCountdown'; Current = 'NoInteractiveCountdown' }
            @{ Former = 'SilentRestart'; Current = 'AllowSilentRestart' }
            @{ Former = 'SilentCountdownSeconds'; Current = 'SilentCountdown' }
        ) {
            (Get-Command Show-ADTInstallationRestartPrompt).ResolveParameter($Former).Name | Should -BeExactly $Current
        }

        # -AllowSilentRestart only says what is to happen should the deployment turn out to be silent. An
        # interactive one still shows the dialog, so everything that shapes that dialog has to bind
        # alongside it; each of these named a set the parameter was absent from and could not be asked for.
        It 'Accepts -<Parameter2> alongside a silent restart' -ForEach @(
            @{ Parameter2 = 'InteractiveCountdown' }
            @{ Parameter2 = 'InteractiveCountdownNoHide' }
            @{ Parameter2 = 'PersistPrompt' }
            @{ Parameter2 = 'CustomMessage' }
            @{ Parameter2 = 'CustomMessageText' }
            @{ Parameter2 = 'AllowCancel' }
            @{ Parameter2 = 'Force' }
        ) {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationRestartPrompt) -Parameter AllowSilentRestart, $Parameter2, Title, Subtitle | Should -BeTrue
        }

        # The dialog the silent restart path falls back to can be the countdown one or the immediate one,
        # and the silent countdown has to survive either choice.
        It 'Accepts a silent countdown <Name>' -ForEach @(
            @{ Name = 'with a countdown dialog'; Parameter = 'AllowSilentRestart', 'SilentCountdown', 'InteractiveCountdown', 'Title', 'Subtitle' }
            @{ Name = 'with no countdown dialog'; Parameter = 'AllowSilentRestart', 'SilentCountdown', 'NoInteractiveCountdown', 'Title', 'Subtitle' }
        ) {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationRestartPrompt) -Parameter $Parameter | Should -BeTrue
        }

        # Both parameters that shape the shutdown.exe call have to reach every path ending in a restart,
        # and each path sits in a different parameter set. A set one was left out of binds nothing and
        # the caller's intent is dropped without an error, as -ShutdownReasonText was on the silent path.
        It 'Accepts <Parameter2> on the <Name> path' -ForEach @(
            @{ Name = 'countdown'; Parameter2 = 'NoForceCloseApps'; Parameter = 'InteractiveCountdown', 'NoForceCloseApps', 'Title', 'Subtitle' }
            @{ Name = 'no countdown'; Parameter2 = 'NoForceCloseApps'; Parameter = 'NoInteractiveCountdown', 'NoForceCloseApps', 'Title', 'Subtitle' }
            @{ Name = 'countdown silent restart'; Parameter2 = 'NoForceCloseApps'; Parameter = 'InteractiveCountdown', 'AllowSilentRestart', 'NoForceCloseApps', 'Title', 'Subtitle' }
            @{ Name = 'no countdown silent restart'; Parameter2 = 'NoForceCloseApps'; Parameter = 'NoInteractiveCountdown', 'AllowSilentRestart', 'NoForceCloseApps', 'Title', 'Subtitle' }
            @{ Name = 'countdown'; Parameter2 = 'ShutdownReasonText'; Parameter = 'InteractiveCountdown', 'ShutdownReasonText', 'Title', 'Subtitle' }
            @{ Name = 'no countdown'; Parameter2 = 'ShutdownReasonText'; Parameter = 'NoInteractiveCountdown', 'ShutdownReasonText', 'Title', 'Subtitle' }
            @{ Name = 'countdown silent restart'; Parameter2 = 'ShutdownReasonText'; Parameter = 'InteractiveCountdown', 'AllowSilentRestart', 'ShutdownReasonText', 'Title', 'Subtitle' }
            @{ Name = 'no countdown silent restart'; Parameter2 = 'ShutdownReasonText'; Parameter = 'NoInteractiveCountdown', 'AllowSilentRestart', 'ShutdownReasonText', 'Title', 'Subtitle' }
        ) {
            Test-ADTParameterSetSatisfied -Command (Get-Command Show-ADTInstallationRestartPrompt) -Parameter $Parameter | Should -BeTrue
        }
    }
}
