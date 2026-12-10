BeforeDiscovery {
    # Machine policy is laid over the configuration last, overriding these tests' values.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'MachinePolicyPresent', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:MachinePolicyPresent = Test-Path -LiteralPath 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\PSAppDeployToolkit'
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
    Initialize-ADTTestModule -Path $TestDrive
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Test-ADTCallerOwnsConfiguredPaths' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            InModuleScope -ModuleName PSAppDeployToolkit { Test-ADTCallerOwnsConfiguredPaths -ErrorAction Stop } | Should -BeOfType ([System.Boolean])
        }

        It 'Follows <Decider> when PathsBasedOnSystemContext is <Mode>' -ForEach @(
            @{ Mode = $false; Decider = 'IsAdmin' }
            @{ Mode = $true; Decider = 'IsLocalSystemAccount' }
        ) {
            # Asserted as an equivalence rather than for one case, so it holds whatever account the tests run under.
            InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ Mode = $Mode; Decider = $Decider } {
                $config = @{ Toolkit = @{ PathsBasedOnSystemContext = $Mode } }
                Test-ADTCallerOwnsConfiguredPaths -Config $config -ErrorAction Stop | Should -Be (Get-ADTEnvironmentTable -ErrorAction Stop).$Decider
            }
        }

        It 'Reads the seated config when none is supplied' -Skip:($script:MachinePolicyPresent) {
            # Every caller but Import-ADTConfig relies on this, since the config is established by then.
            InModuleScope -ModuleName PSAppDeployToolkit {
                (Get-ADTConfig -ErrorAction Stop).Toolkit.PathsBasedOnSystemContext | Should -BeFalse
                Test-ADTCallerOwnsConfiguredPaths -ErrorAction Stop | Should -Be (Get-ADTEnvironmentTable -ErrorAction Stop).IsAdmin
            }
        }

        It 'Refuses an empty config' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Test-ADTCallerOwnsConfiguredPaths -Config @{} -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Test-ADTCallerOwnsConfiguredPaths'
            }
        }
    }
}
