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
Describe 'Test-ADTUserIsBusy' {
    Context 'Functionality' {
        It 'Returns a boolean' {
            Test-ADTUserIsBusy -ErrorAction Stop | Should -BeOfType ([System.Boolean])
        }

        It 'Says the user is busy exactly when one of its inputs says so' -Skip:(!$script:UserSignedIn) {
            # The function is the union of the individual checks, so it must not report quiet while any one
            # of them reports busy, nor busy while all of them are quiet.
            $notificationState = Get-ADTUserNotificationState -ErrorAction Stop
            $notificationsBlocked = ($notificationState -ne [PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::QUNS_ACCEPTS_NOTIFICATIONS) -and ($notificationState -ne [PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::QUNS_APP)
            $expected = (Test-ADTMicrophoneInUse -ErrorAction Stop) -or (Test-ADTUserInFocusMode -ErrorAction Stop) -or ((Get-ADTUserToastNotificationMode -ErrorAction Stop) -gt 0) -or $notificationsBlocked -or (Test-ADTPowerPoint -ErrorAction Stop)
            Test-ADTUserIsBusy -ErrorAction Stop | Should -Be $expected
        }

        It 'Lets the failure of a downstream command through as itself' {
            # Handed back outside the function's catch, so the failure is not rethrown as the function's own.
            $failure = { Test-ADTUserIsBusy -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }
    }

    Context 'Order of the checks' {
        BeforeEach {
            # Every check finds the user free unless the test says otherwise.
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false) }
            Mock -ModuleName PSAppDeployToolkit Test-ADTMicrophoneInUse { $false }
            Mock -ModuleName PSAppDeployToolkit Test-ADTUserInFocusMode { $false }
            Mock -ModuleName PSAppDeployToolkit Get-ADTUserToastNotificationMode { 0 }
            Mock -ModuleName PSAppDeployToolkit Get-ADTUserNotificationState { [PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::QUNS_ACCEPTS_NOTIFICATIONS }
            Mock -ModuleName PSAppDeployToolkit Test-ADTPowerPoint { $false }
        }

        It 'Reports the user busy once <Check> does, without running the checks after it' -ForEach @(
            @{ Check = 'Test-ADTMicrophoneInUse'; Busy = { $true }; Later = @('Test-ADTUserInFocusMode', 'Get-ADTUserToastNotificationMode', 'Get-ADTUserNotificationState', 'Test-ADTPowerPoint') }
            @{ Check = 'Test-ADTUserInFocusMode'; Busy = { $true }; Later = @('Get-ADTUserToastNotificationMode', 'Get-ADTUserNotificationState', 'Test-ADTPowerPoint') }
            @{ Check = 'Get-ADTUserToastNotificationMode'; Busy = { 1 }; Later = @('Get-ADTUserNotificationState', 'Test-ADTPowerPoint') }
            @{ Check = 'Get-ADTUserNotificationState'; Busy = { [PSADT.Interop.QUERY_USER_NOTIFICATION_STATE]::QUNS_BUSY }; Later = @('Test-ADTPowerPoint') }
            @{ Check = 'Test-ADTPowerPoint'; Busy = { $true }; Later = @() }
        ) {
            Mock -ModuleName PSAppDeployToolkit $Check $Busy
            $result = @(Test-ADTUserIsBusy -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -BeTrue
            foreach ($command in $Later)
            {
                Should -Invoke -ModuleName PSAppDeployToolkit $command -Times 0 -Exactly
            }
        }

        It 'Reports the user free once every check has' {
            $result = @(Test-ADTUserIsBusy -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -BeFalse
            Should -Invoke -ModuleName PSAppDeployToolkit Test-ADTPowerPoint -Times 1 -Exactly
        }

        It 'Reports the user free without running any check when no one is logged on' {
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerUser { }
            $result = @(Test-ADTUserIsBusy -ErrorAction Stop)
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([System.Boolean])
            $result[0] | Should -BeFalse
            Should -Invoke -ModuleName PSAppDeployToolkit Test-ADTMicrophoneInUse -Times 0 -Exactly
        }
    }
}
