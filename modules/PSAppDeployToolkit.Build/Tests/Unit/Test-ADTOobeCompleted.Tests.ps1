BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Test-ADTOobeCompleted' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            Test-ADTOobeCompleted -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Reports the out-of-box experience as finished on a machine in use' {
            # A machine running tests has been through setup, so anything else would mean the check is
            # reading the wrong thing. The toolkit uses this to hold deployments back during provisioning.
            Test-ADTOobeCompleted -ErrorAction Stop | Should -BeTrue
        }

        It 'Agrees with the native call it wraps' {
            Test-ADTOobeCompleted -ErrorAction Stop | Should -Be ([PSADT.DeviceManagement.DeviceUtilities]::IsOOBEComplete())
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Test-ADTOobeCompleted -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTOobeCompleted') } -Times 0 -Exactly
        }
    }
}
