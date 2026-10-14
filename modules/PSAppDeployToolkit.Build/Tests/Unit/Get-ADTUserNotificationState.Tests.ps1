BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Get-ADTUserNotificationState' {
    Context 'Functionality' {
        It 'Returns a notification state' {
            Get-ADTUserNotificationState -ErrorAction Stop | Should -BeOfType ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE])
        }

        It 'Returns a state the enumeration declares' {
            [System.Enum]::IsDefined([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE], (Get-ADTUserNotificationState -ErrorAction Stop)) | Should -BeTrue
        }

        It 'Never reports the state as not-present while a user is logged on' {
            # QUNS_NOT_PRESENT means no interactive session at all, which contradicts having resolved a
            # client/server user to ask in the first place.
            Get-ADTUserNotificationState -ErrorAction Stop | Should -Not -Be ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::QUNS_NOT_PRESENT)
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating.
            $failure = { Get-ADTUserNotificationState -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserNotificationState') } -Times 0 -Exactly
        }
    }
}
