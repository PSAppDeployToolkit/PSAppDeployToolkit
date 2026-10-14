BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Get-ADTUserToastNotificationMode' {
    Context 'Functionality' {
        It 'Returns a toast notification mode' {
            Get-ADTUserToastNotificationMode -ErrorAction Stop | Should -BeOfType ([Windows.UI.Notifications.ToastNotificationMode])
        }

        It 'Returns a mode the enumeration declares' {
            [System.Enum]::IsDefined([Windows.UI.Notifications.ToastNotificationMode], (Get-ADTUserToastNotificationMode -ErrorAction Stop)) | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating. The user and the client are stood in for, so there is a mode.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { 0 } -ParameterFilter { $PesterBoundParameters.ContainsKey('GetUserToastNotificationMode') }
            $failure = { Get-ADTUserToastNotificationMode -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserToastNotificationMode') } -Times 0 -Exactly
        }
    }
}
