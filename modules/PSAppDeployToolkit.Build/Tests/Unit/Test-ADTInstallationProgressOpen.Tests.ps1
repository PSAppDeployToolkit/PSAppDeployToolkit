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
Describe 'Test-ADTInstallationProgressOpen' {
    Context 'Functionality' -Skip:(!$script:UserSignedIn) {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ProgressOpenProbe' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Reports no dialog when none was shown' {
            # Show-ADTInstallationProgress asks this before deciding whether to open a dialog or update the
            # one already up, so a wrong answer either stacks dialogs or updates one that is not there.
            InModuleScope -ModuleName PSAppDeployToolkit {
                Test-ADTInstallationProgressOpen -RunAsActiveUser (Get-ADTClientServerUser -ErrorAction Stop) -ErrorAction Stop | Assert-ADTTestBoolean -Expected $false
            }
        }

        It 'Answers with a boolean' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                Test-ADTInstallationProgressOpen -RunAsActiveUser (Get-ADTClientServerUser -ErrorAction Stop) -ErrorAction Stop | Should -BeOfType ([System.Boolean])
            }
        }
    }

    Context 'Input Validation' {
        It 'Requires a user to ask about' {
            # The dialog belongs to a user's session, so there is no answer without one.
            Test-ADTMandatoryParameter -Command (InModuleScope PSAppDeployToolkit { Get-Command Test-ADTInstallationProgressOpen }) -Parameter RunAsActiveUser | Should -BeTrue
        }

        It 'Refuses something that is not a user' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Test-ADTInstallationProgressOpen -RunAsActiveUser 'not a user' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
            }
        }
    }
}
