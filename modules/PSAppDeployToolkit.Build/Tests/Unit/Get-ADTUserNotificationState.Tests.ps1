BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()

    # Only a caller signed into its own session can ask for the state itself.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'CallerOwnsItsSession', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:CallerOwnsItsSession = Test-ADTCallerOwnsItsSession
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # The same query the function makes in the user's session.
    Add-Type -Namespace PSADT.Pester -Name NotificationState -MemberDefinition @'
[DllImport("shell32.dll", ExactSpelling = true)]
public static extern int SHQueryUserNotificationState(out int pquns);
'@
}
Describe 'Get-ADTUserNotificationState' {
    Context 'Functionality' {
        It 'Returns a notification state' -Skip:(!$script:UserSignedIn) {
            Get-ADTUserNotificationState -ErrorAction Stop | Should -BeOfType ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE])
        }

        It 'Returns a state the enumeration declares' -Skip:(!$script:UserSignedIn) {
            [System.Enum]::IsDefined([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE], (Get-ADTUserNotificationState -ErrorAction Stop)) | Should -BeTrue
        }

        It 'Reports the state the session gives when asked directly' -Skip:(!$script:CallerOwnsItsSession) {
            # Any state can be right, QUNS_NOT_PRESENT included. It means locked, a screen saver or an inactive session.
            $state = 0
            [PSADT.Pester.NotificationState]::SHQueryUserNotificationState([ref]$state) | Should -Be 0
            Get-ADTUserNotificationState -ErrorAction Stop | Should -Be ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]$state)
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
