BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Test-ADTMicrophoneInUse' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            Test-ADTMicrophoneInUse -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Agrees with the native call it wraps' {
            Test-ADTMicrophoneInUse -ErrorAction Stop | Should -Be ([PSADT.DeviceManagement.DeviceUtilities]::IsMicrophoneInUse())
        }

        It 'Answers without needing a logged-on user' {
            # Unlike the other user-state checks, this reads a machine-wide capability rather than going
            # through the client process, so it must not bypass itself.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { }
            Mock -ModuleName PSAppDeployToolkit Get-ADTLoggedOnUser { }
            $answer = Test-ADTMicrophoneInUse -ErrorAction Stop
            $answer | Should -BeOfType ([System.Boolean])
            $answer | Should -Be ([PSADT.DeviceManagement.DeviceUtilities]::IsMicrophoneInUse())
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Test-ADTMicrophoneInUse -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Test-ADTMicrophoneInUse') } -Times 0 -Exactly
        }
    }
}
