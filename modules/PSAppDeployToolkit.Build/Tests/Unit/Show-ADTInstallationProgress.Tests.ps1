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
Describe 'Show-ADTInstallationProgress' {
    # Only the silent path is exercised. A progress dialog shown for real belongs to the user interface
    # effort rather than here.
    Context 'In a silent deployment' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ProgressSilent' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop

            # Stand in for the client, keeping any dialog from reaching the user.
            $script:ShowsSomething = { $ShowModalDialog -or $ShowProgressDialog -or $ShowBalloonTip -or $InitCloseAppsDialog -or $PromptToCloseApps -or $MinimizeAllWindows }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { } -ParameterFilter $script:ShowsSomething

            # The stand-in answers the client's reads too, reporting nothing open.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Shows nothing' {
            { Show-ADTInstallationProgress -StatusMessage 'Nothing should appear' -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Says why it showed nothing' {
            Show-ADTInstallationProgress -StatusMessage 'Nothing should appear' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*Bypassing*' }
        }

        It 'Leaves no dialog behind' {
            # Deployments call this repeatedly to update the message, and every one of those calls must
            # stay a no-op rather than the first one opening something.
            Show-ADTInstallationProgress -StatusMessage 'Nothing should appear' -ErrorAction Stop
            Show-ADTInstallationProgress -StatusMessage 'Nor should this' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Does not object to being called without a message' {
            { Show-ADTInstallationProgress -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Returns nothing' {
            @(Show-ADTInstallationProgress -StatusMessage 'Nothing should appear' -ErrorAction Stop).Count | Should -Be 0
        }
    }

    Context 'Input Validation' {
        It 'Refuses a window position it does not know' {
            { Show-ADTInstallationProgress -Title 'Pester' -Subtitle 'Pester' -WindowLocation 'Nowhere' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Show-ADTInstallationProgress'
        }

        It 'Refuses a message alignment it does not know' {
            { Show-ADTInstallationProgress -Title 'Pester' -Subtitle 'Pester' -MessageAlignment 'Sideways' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Show-ADTInstallationProgress'
        }
    }
}
