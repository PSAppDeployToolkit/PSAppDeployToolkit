BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Get-ADTUserNotificationState' {
    Context 'Functionality' {
        It 'Returns a notification state' -Skip:(!$script:UserSignedIn) {
            Get-ADTUserNotificationState -ErrorAction Stop | Should -BeOfType ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE])
        }

        It 'Returns a state the enumeration declares' -Skip:(!$script:UserSignedIn) {
            [System.Enum]::IsDefined([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE], (Get-ADTUserNotificationState -ErrorAction Stop)) | Should -BeTrue
        }

        It 'Never reports the state as not-present while a user is logged on' -Skip:(!$script:UserSignedIn) {
            # QUNS_NOT_PRESENT means no interactive session at all, which contradicts having resolved a
            # client/server user to ask in the first place.
            Get-ADTUserNotificationState -ErrorAction Stop | Should -Not -Be ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::QUNS_NOT_PRESENT)
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            # The user and client are stood in for, giving a state.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { [PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::QUNS_ACCEPTS_NOTIFICATIONS } -ParameterFilter { $PesterBoundParameters.ContainsKey('GetUserNotificationState') }
            $failure = { Get-ADTUserNotificationState -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserNotificationState') } -Times 0 -Exactly
        }
    }
}
