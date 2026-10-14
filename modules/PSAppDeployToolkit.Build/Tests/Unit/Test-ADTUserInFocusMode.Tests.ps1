BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Test-ADTUserInFocusMode' {
    Context 'Functionality' {
        It 'Answers with a boolean, or with nothing where it cannot tell' {
            # Nothing is one of its documented answers: the API is absent on older builds of Windows, and
            # there is nobody to ask about when no user is logged on.
            $focusMode = Test-ADTUserInFocusMode -ErrorAction Stop
            if ($null -ne $focusMode)
            {
                $focusMode | Should -BeOfType ([System.Boolean])
            }
        }

        It 'Bypasses itself when nobody is logged on' {
            # Focus mode belongs to a user, so with none there is nothing to ask the client. Deliberately
            # not compared against toast notification mode: separate queries against separate facilities.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { }
            Test-ADTUserInFocusMode -ErrorAction Stop | Should -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message.StartsWith('Bypassing') } -Times 1 -Exactly
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Written outside the function's catches, so the failure is not taken for its own, whether rethrown relabelled
            # or, by default, passed over as non-terminating. The user and the client are stood in for, so there is an answer.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Invoke-ADTClientServerOperation { 0 } -ParameterFilter { $PesterBoundParameters.ContainsKey('GetUserFocusModeState') }
            $failure = { Test-ADTUserInFocusMode -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTUserInFocusMode') } -Times 0 -Exactly
        }
    }
}
