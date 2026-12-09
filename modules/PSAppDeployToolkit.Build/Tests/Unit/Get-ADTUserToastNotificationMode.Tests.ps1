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
Describe 'Get-ADTUserToastNotificationMode' {
    Context 'Functionality' {
        It 'Returns a toast notification mode' -Skip:(!$script:UserSignedIn) {
            Get-ADTUserToastNotificationMode -ErrorAction Stop | Should -BeOfType ([Windows.UI.Notifications.ToastNotificationMode])
        }

        It 'Returns a mode the enumeration declares' -Skip:(!$script:UserSignedIn) {
            [System.Enum]::IsDefined([Windows.UI.Notifications.ToastNotificationMode], (Get-ADTUserToastNotificationMode -ErrorAction Stop)) | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            # The user and client are stood in for, giving a mode.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { 0 } -ParameterFilter { $PesterBoundParameters.ContainsKey('GetUserToastNotificationMode') }
            $failure = { Get-ADTUserToastNotificationMode -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTUserToastNotificationMode') } -Times 0 -Exactly
        }
    }
}
