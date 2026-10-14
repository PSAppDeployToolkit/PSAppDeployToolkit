BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Get-ADTPresentationSettingsEnabledUsers' {
    Context 'Functionality' {
        It 'Returns nothing when no user is presenting' {
            # Presentation mode is off unless somebody turns it on, so the empty result is the case that
            # matters: callers treat anything returned as a reason not to interrupt.
            Get-ADTPresentationSettingsEnabledUsers -ErrorAction Stop | Should -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' } -Times 0 -Exactly
        }

        It 'Warns that it is deprecated' {
            $null = Get-ADTPresentationSettingsEnabledUsers -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter {
                $Severity -eq 'Warning' -and $Message -match 'deprecated and will be removed'
            }
        }
    }

    Context 'Handing back who is presenting' {
        BeforeAll {
            # The profiles and the read of each one's setting are stood in for, so that one user is presenting.
            Mock -ModuleName PSAppDeployToolkit Get-ADTUserProfiles {
                [PSADT.AccountManagement.UserProfileInfo]::new(
                    'PESTER\User',
                    'S-1-5-21-1-2-3-1001',
                    'C:\Users\Pester',
                    'C:\Users\Pester\AppData\Roaming',
                    'C:\Users\Pester\AppData\Local',
                    'C:\Users\Pester\Desktop',
                    'C:\Users\Pester\Documents',
                    'C:\Users\Pester\AppData\Roaming\Microsoft\Windows\Start Menu',
                    'C:\Users\Pester\AppData\Local\Temp',
                    'C:\Users\Pester\OneDrive',
                    'C:\Users\Pester\OneDrive'
                )
            }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTAllUsersRegistryAction { $PesterBoundParameters['UserProfiles'] }
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTPresentationSettingsEnabledUsers -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTPresentationSettingsEnabledUsers') } -Times 0 -Exactly
        }
    }
}
