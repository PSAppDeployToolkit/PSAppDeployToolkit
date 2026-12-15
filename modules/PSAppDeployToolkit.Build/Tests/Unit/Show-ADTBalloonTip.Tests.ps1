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
Describe 'Show-ADTBalloonTip' {
    # Only the silent path is exercised. A balloon shown for real needs a person to see it and is left to
    # the user interface effort, so -Force, which overrides the silent bypass, is never used here.
    Context 'In a silent deployment' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'BalloonTipSilent' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop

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
            # A silent deployment is one nobody is watching, so anything on screen is a defect rather than
            # a nicety.
            { Show-ADTBalloonTip -BalloonTipText 'Nothing should appear' -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Says why it showed nothing' {
            Show-ADTBalloonTip -BalloonTipText 'Nothing should appear' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*`[Mode: Silent`]*' }
        }

        It 'Returns nothing' {
            @(Show-ADTBalloonTip -BalloonTipText 'Nothing should appear' -ErrorAction Stop).Count | Should -Be 0
        }
    }

    Context 'Input Validation' {
        BeforeAll {
            # A binding that slipped through would otherwise reach the desktop.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
        }

        It 'Requires something to say' {
            Test-ADTMandatoryParameter -Command (Get-Command Show-ADTBalloonTip) -Parameter Text | Should -BeTrue
            Test-ADTMandatoryParameter -Command (Get-Command Show-ADTBalloonTip) -Parameter Title | Should -BeTrue
        }

        It 'Refuses an icon it cannot draw' {
            { Show-ADTBalloonTip -BalloonTipText 'Anything' -Title 'Pester' -BalloonTipIcon 'Exclamation' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Show-ADTBalloonTip'
        }
    }
}
