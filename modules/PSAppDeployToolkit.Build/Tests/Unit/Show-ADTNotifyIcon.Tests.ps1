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
Describe 'Show-ADTNotifyIcon' {
    # Only the silent path is exercised, for the same reason as the rest of the dialogs. -Force is never
    # used, since it is what overrides the bypass being tested.
    Context 'In a silent deployment' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'NotifyIconSilent' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop

            # Stand in for the client, keeping any icon out of the tray.
            $script:ShowsSomething = { $ShowNotifyIcon -or $UpdateNotifyIcon }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { } -ParameterFilter $script:ShowsSomething

            # The stand-in answers the client's reads too, reporting no icon open.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Shows nothing' {
            { Show-ADTNotifyIcon -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Says why it showed nothing' {
            Show-ADTNotifyIcon -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*`[Mode: Silent`]*' }
        }

        It 'Leaves no icon behind' {
            # An icon left in the tray outlives the deployment that put it there, so the bypass has to
            # mean nothing was created rather than something created and hidden.
            Show-ADTNotifyIcon -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter { $ShowNotifyIcon } -Times 0 -Exactly
        }

        It 'Returns nothing' {
            @(Show-ADTNotifyIcon -ErrorAction Stop).Count | Should -Be 0
        }
    }
}
