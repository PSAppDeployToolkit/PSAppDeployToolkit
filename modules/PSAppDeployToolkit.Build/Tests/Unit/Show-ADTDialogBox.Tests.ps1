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
Describe 'Show-ADTDialogBox' {
    # Only the silent path is exercised. -Force, which overrides the bypass and puts a real dialog box on
    # screen, is never used here.
    Context 'In a silent deployment' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'DialogBoxSilent' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop

            # Stand in for the client, keeping any dialog from reaching the user.
            $script:ShowsSomething = { $ShowModalDialog -or $ShowProgressDialog -or $ShowBalloonTip -or $InitCloseAppsDialog -or $PromptToCloseApps -or $MinimizeAllWindows }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { } -ParameterFilter $script:ShowsSomething
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Shows nothing' {
            { Show-ADTDialogBox -Text 'Nothing should appear' -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation -ParameterFilter $script:ShowsSomething -Times 0 -Exactly
        }

        It 'Says why it showed nothing' {
            Show-ADTDialogBox -Text 'Nothing should appear' -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*Bypassing*' }
        }

        It 'Returns nothing' {
            # Callers branch on which button came back, so the silent path giving them a button name would
            # have a silent deployment take whichever branch that name implied.
            @(Show-ADTDialogBox -Text 'Nothing should appear' -ErrorAction Stop).Count | Should -Be 0
        }
    }

    Context 'In an interactive deployment' {
        BeforeEach {
            # A user for the dialog, kept from it by the stand-in client.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.UserInterface.DialogResults.DialogBoxResult]::OK }
        }

        It 'Hands back the button that was pressed, just the once' {
            $result = @(Show-ADTDialogBox -Text 'Pester' -Title 'Pester' -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -Be ([PSADT.UserInterface.DialogResults.DialogBoxResult]::OK)
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Show-ADTDialogBox -Text 'Pester' -Title 'Pester' -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Show-ADTDialogBox') } -Times 0 -Exactly
        }
    }

    Context 'Input Validation' {
        BeforeAll {
            # A binding that slipped through would otherwise reach the desktop.
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { }
        }

        It 'Requires something to say' {
            Test-ADTMandatoryParameter -Command (Get-Command Show-ADTDialogBox) -Parameter Text | Should -BeTrue
            Test-ADTMandatoryParameter -Command (Get-Command Show-ADTDialogBox) -Parameter Title | Should -BeTrue
        }

        It 'Refuses an icon it cannot draw' {
            { Show-ADTDialogBox -Text 'Anything' -Title 'Pester' -Icon 'Confused' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Show-ADTDialogBox'
        }

        It 'Refuses a set of buttons it does not have' {
            { Show-ADTDialogBox -Text 'Anything' -Title 'Pester' -Buttons 'MaybeLater' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentTransformationError,Show-ADTDialogBox'
        }
    }
}
