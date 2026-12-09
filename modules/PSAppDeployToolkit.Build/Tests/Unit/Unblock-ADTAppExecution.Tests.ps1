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
Describe 'Unblock-ADTAppExecution' {
    # The worker stands in, as the real one would end a live deployment's block on this machine.
    Context 'Handing over to its worker' {
        BeforeAll {
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'UnblockProbe' -DeployMode Silent -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        BeforeEach {
            Mock -ModuleName PSAppDeployToolkit Unblock-ADTAppExecutionInternal { }
        }

        It 'Does not object' {
            # Deployments unblock in their finally blocks whether or not they ever blocked anything.
            { Unblock-ADTAppExecution -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Returns nothing' {
            @(Unblock-ADTAppExecution -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Hands the unblocking to its worker only for an administrator' {
            Unblock-ADTAppExecution -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Unblock-ADTAppExecutionInternal -Times ([System.Int32](Test-ADTCallerIsAdmin)) -Exactly
        }

        It 'Can be called repeatedly' {
            { 1..2 | ForEach-Object { Unblock-ADTAppExecution -ErrorAction Stop } } | Should -Not -Throw
        }
    }
}
