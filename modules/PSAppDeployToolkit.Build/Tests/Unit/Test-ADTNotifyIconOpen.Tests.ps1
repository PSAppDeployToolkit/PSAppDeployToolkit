BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()
}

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
Describe 'Test-ADTNotifyIconOpen' {
    Context 'Functionality' -Skip:(!$script:UserSignedIn) {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'NotifyIconOpenProbe' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Reports no icon when none was shown' {
            # Show-ADTBalloonTip routes through the notification icon when one is already up and falls back
            # to a balloon when it is not, so this decides which of the two the user sees.
            InModuleScope -ModuleName PSAppDeployToolkit {
                Test-ADTNotifyIconOpen -RunAsActiveUser (Get-ADTClientServerUser -ErrorAction Stop) -ErrorAction Stop | Assert-ADTTestBoolean -Expected $false
            }
        }

        It 'Answers with a boolean' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                Test-ADTNotifyIconOpen -RunAsActiveUser (Get-ADTClientServerUser -ErrorAction Stop) -ErrorAction Stop | Should -BeOfType ([System.Boolean])
            }
        }
    }

    Context 'Input Validation' {
        It 'Requires a user to ask about' {
            Test-ADTMandatoryParameter -Command (InModuleScope PSAppDeployToolkit { Get-Command Test-ADTNotifyIconOpen }) -Parameter RunAsActiveUser | Should -BeTrue
        }

        It 'Refuses something that is not a user' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Test-ADTNotifyIconOpen -RunAsActiveUser 'not a user' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
            }
        }
    }
}
