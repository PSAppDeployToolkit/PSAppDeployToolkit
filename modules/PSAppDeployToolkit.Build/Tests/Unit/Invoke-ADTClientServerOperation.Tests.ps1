BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}
Describe 'Invoke-ADTClientServerOperation' {
    # Every operation this offers reaches the client running in the logged-on user's session, and the
    # ones worth asserting against are covered through the functions that call it: Test-ADTNotifyIconOpen,
    # Test-ADTInstallationProgressOpen and Start-ADTProcessAsUser among them. Here is only the handover and the report back.
    Context 'Functionality' {
        It 'Hands a standalone client its arguments in a subkey, named for when and by which process they were written' {
            # Without a session the operation goes to a standalone client, which reads its arguments from
            # the user's registry. The name lets anything left behind be traced to the run that wrote it.
            Mock -ModuleName PSAppDeployToolkit Set-ADTRegistryKey { & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Set-ADTRegistryKey') @PesterBoundParameters }
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $before = [System.DateTime]::UtcNow
            InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ User = $user } { Invoke-ADTClientServerOperation -GetEnvironmentVariable -User $User -Variable 'TEMP' -ErrorAction Stop } | Should -Not -BeNullOrEmpty
            $after = [System.DateTime]::UtcNow

            Should -Invoke -ModuleName PSAppDeployToolkit Set-ADTRegistryKey -Times 1 -Exactly -ParameterFilter {
                ($LiteralPath -eq [PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath) -and ($Name -match "^(?<Written>.+)_$PID`$") -and
                ($written = [System.DateTime]::ParseExact($Matches.Written, 'O', [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind)).Kind.Equals([System.DateTimeKind]::Utc) -and
                ($written -ge $before) -and ($written -le $after)
            }

            # The client has read them by the time the operation returns, so they are gone by then.
            $key = [Microsoft.Win32.Registry]::Users.OpenSubKey("$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath -replace '^HKEY_CURRENT_USER\\')")
            try
            {
                $key.GetValueNames() | Where-Object { $_.EndsWith("_$PID") } | Should -BeNullOrEmpty
            }
            finally
            {
                $key.Dispose()
            }
        }

        It 'Asks for the data subkey volatile, beneath a parent it makes stable first' {
            # Volatile so any left behind go at logoff; made in the same call, a missing parent would be volatile too and refuse
            # the stable keys kept beneath it. Not probed: in a loaded hive, a name once held stable comes back stable regardless.
            Mock -ModuleName PSAppDeployToolkit Set-ADTRegistryKey { & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Set-ADTRegistryKey') @PesterBoundParameters }
            InModuleScope -ModuleName PSAppDeployToolkit { Invoke-ADTClientServerOperation -GetEnvironmentVariable -User (Get-ADTClientServerUser -ErrorAction Stop) -Variable 'TEMP' -ErrorAction Stop } | Should -Not -BeNullOrEmpty

            Should -Invoke -ModuleName PSAppDeployToolkit Set-ADTRegistryKey -Times 1 -Exactly -ParameterFilter {
                ($LiteralPath -eq [PSADT.Foundation.ClientServerUtilities]::UserRegistryPath) -and !$PesterBoundParameters.ContainsKey('Name') -and !$PesterBoundParameters.ContainsKey('RegistryOptions')
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Set-ADTRegistryKey -Times 1 -Exactly -ParameterFilter {
                ($LiteralPath -eq [PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath) -and ($RegistryOptions -eq [Microsoft.Win32.RegistryOptions]::Volatile)
            }
        }

        It 'Waits for the client to report a -NoWait operation started, in the data subkey under a name of its own, and takes the report away' {
            # A ShellExecute launch has the client report back without any UI, and nothing else ends the wait early.
            # The name is for when and by which process the operation was asked for, as the arguments' is.
            Mock -ModuleName PSAppDeployToolkit Get-ADTRegistryKey { & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Get-ADTRegistryKey') @PesterBoundParameters }
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $options = [PSADT.ProcessManagement.UserShellExecuteOptions]::new('cmd.exe', [System.String[]]('/c', 'exit 0'), [NullString]::Value, $false, [NullString]::Value, $true)
            $before = [System.DateTime]::UtcNow
            InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ User = $user; Options = $options } { Invoke-ADTClientServerOperation -ShellExecuteProcess -User $User -Options $Options -NoWait -ErrorAction Stop } | Should -BeNullOrEmpty
            $after = [System.DateTime]::UtcNow

            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTRegistryKey -ParameterFilter {
                ($LiteralPath -eq [PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath) -and ($Name -match "^$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_(?<Written>.+)_$PID`$") -and
                ($written = [System.DateTime]::ParseExact($Matches.Written, 'O', [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind)).Kind.Equals([System.DateTimeKind]::Utc) -and
                ($written -ge $before) -and ($written -le $after)
            }
            $key = [Microsoft.Win32.Registry]::Users.OpenSubKey("$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath -replace '^HKEY_CURRENT_USER\\')")
            try
            {
                $key.GetValueNames() | Where-Object { $_.StartsWith([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty) -and $_.EndsWith("_$PID") } | Should -BeNullOrEmpty
            }
            finally
            {
                $key.Dispose()
            }
        }

        It 'Is not ended by a report made for another -NoWait operation while it waits' {
            # The reports appear once the wait has begun: one under the name every operation once shared, and one under
            # another operation's own. The client then fails without reporting, which is what the caller must hear.
            Mock -ModuleName PSAppDeployToolkit Get-ADTRegistryKey -ParameterFilter { $LiteralPath -eq [PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath } {
                $data = [Microsoft.Win32.Registry]::Users.OpenSubKey("$($SID.Value)\$($LiteralPath -replace '^HKEY_CURRENT_USER\\')", $true)
                try
                {
                    foreach ($other in [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty, "$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_2000-01-01T00:00:00.0000000Z_0")
                    {
                        $data.SetValue($other, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
                    }
                }
                finally
                {
                    $data.Dispose()
                }
                & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Get-ADTRegistryKey') @PesterBoundParameters
            }
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            try
            {
                # Options of another type are refused by the client before it launches anything.
                { InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ User = $user } { Invoke-ADTClientServerOperation -ShellExecuteProcess -User $User -Options 'Not the options of a launch.' -NoWait -ErrorAction Stop } } | Should -Throw -ErrorId 'ClientServerResultError,*'
            }
            finally
            {
                if ($data = [Microsoft.Win32.Registry]::Users.OpenSubKey("$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath -replace '^HKEY_CURRENT_USER\\')", $true))
                {
                    try
                    {
                        foreach ($other in [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty, "$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_2000-01-01T00:00:00.0000000Z_0")
                        {
                            $data.DeleteValue($other, $false)
                        }
                    }
                    finally
                    {
                        $data.Dispose()
                    }
                }
            }
        }

        It 'Leaves alone the reports made for other -NoWait operations' {
            # Made before this operation starts, as other operations' clients could have, under the name every operation
            # once shared and under another operation's own. This one must neither clear them nor take them as its own.
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $options = [PSADT.ProcessManagement.UserShellExecuteOptions]::new('cmd.exe', [System.String[]]('/c', 'exit 0'), [NullString]::Value, $false, [NullString]::Value, $true)
            $others = [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty, "$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_2000-01-01T00:00:00.0000000Z_0"
            $parent = [Microsoft.Win32.Registry]::Users.CreateSubKey("$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserRegistryPath -replace '^HKEY_CURRENT_USER\\')")
            $data = $parent.CreateSubKey([System.IO.Path]::GetFileName([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath), [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Microsoft.Win32.RegistryOptions]::Volatile)
            try
            {
                foreach ($other in $others)
                {
                    $data.SetValue($other, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
                }
                InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ User = $user; Options = $options } { Invoke-ADTClientServerOperation -ShellExecuteProcess -User $User -Options $Options -NoWait -ErrorAction Stop } | Should -BeNullOrEmpty
                foreach ($other in $others)
                {
                    $data.GetValue($other) | Should -Be 1 -Because "the report under [$other] was made for another operation"
                }
            }
            finally
            {
                foreach ($other in $others)
                {
                    $data.DeleteValue($other, $false)
                }
                $data.Dispose()
                $parent.Dispose()
            }
        }
    }

    Context 'Input Validation' {
        It 'Requires an operation to perform' {
            # Each operation is its own switch in its own parameter set, so a call naming none of them
            # cannot resolve to anything.
            Test-ADTParameterSetSatisfied -Command (InModuleScope PSAppDeployToolkit { Get-Command Invoke-ADTClientServerOperation }) | Should -BeFalse
        }

        It 'Refuses two operations at once' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Invoke-ADTClientServerOperation -ProgressDialogOpen -NotifyIconOpen -User (Get-ADTClientServerUser) } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
            }
        }

        It 'Requires a user to perform it as' {
            # The client belongs to a logged-on session, so there is nowhere to run an operation without
            # naming whose session it is.
            Test-ADTParameterSetSatisfied -Command (InModuleScope PSAppDeployToolkit { Get-Command Invoke-ADTClientServerOperation }) -Parameter ProgressDialogOpen | Should -BeFalse
        }

        It 'Refuses something that is not a user' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Invoke-ADTClientServerOperation -ProgressDialogOpen -User 'not a user' } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
            }
        }

        It 'Requires a silent restart to be asked for without waiting' {
            # SilentRestart has no counterpart on ServerInstance, so it only works via the argv route that
            # -NoWait selects. Without it the call reaches a SilentRestartAsync() that does not exist,
            # which being mandatory turns into a binding failure instead.
            Test-ADTParameterSetSatisfied -Command (InModuleScope PSAppDeployToolkit { Get-Command Invoke-ADTClientServerOperation }) -Parameter SilentRestart, User, Options | Should -BeFalse
            Test-ADTParameterSetSatisfied -Command (InModuleScope PSAppDeployToolkit { Get-Command Invoke-ADTClientServerOperation }) -Parameter SilentRestart, User, Options, NoWait | Should -BeTrue
        }

        It 'Requires a silent restart to say what it is restarting for' {
            # The countdown, the reason and the force-close switch all travel as one serialized object
            # now, so a call without it reaches the client with nothing to act on.
            Test-ADTParameterSetSatisfied -Command (InModuleScope PSAppDeployToolkit { Get-Command Invoke-ADTClientServerOperation }) -Parameter SilentRestart, User, NoWait | Should -BeFalse
        }
    }
}
