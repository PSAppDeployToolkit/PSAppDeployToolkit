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
        It 'Hands a standalone client its arguments on its standard input, writing nothing to the registry' {
            # Without a session the operation goes to a standalone client. Its arguments once went through the user's registry,
            # where the user could rewrite them before a client started above the user's own level read them.
            Mock -ModuleName PSAppDeployToolkit Set-ADTRegistryKey { }
            InModuleScope -ModuleName PSAppDeployToolkit { Invoke-ADTClientServerOperation -GetEnvironmentVariable -User (Get-ADTClientServerUser -ErrorAction Stop) -Variable 'TEMP' -ErrorAction Stop } | Should -Not -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Set-ADTRegistryKey -Times 0 -Exactly
        }

        It 'Starts a standalone client with nothing to hand it for an operation that takes no arguments' {
            # The client then reads only its command line, so it has no standard input to be told about. Called as the module
            # calls it, without common parameters, as any bound one would be handed over as an argument.
            $result = @(InModuleScope -ModuleName PSAppDeployToolkit { Invoke-ADTClientServerOperation -GetUserNotificationState -User (Get-ADTClientServerUser -ErrorAction Stop) })
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE])
        }

        It 'Uses the instance already open, not a caller''s variable of the same name' {
            # The open instance is stood in for, answering with a value of its own. The caller's variable is one a lookup up
            # the scope chain would otherwise find.
            Mock -ModuleName PSAppDeployToolkit Test-ADTClientServerActive { $true }

            # The user is looked up here, out of the mock's reach.
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            Mock -ModuleName PSAppDeployToolkit Get-ADTClientServerInstance {
                $instance = [pscustomobject]@{ RunAsActiveUser = $user; IsRunning = $true }
                $instance | Add-Member -MemberType ScriptMethod -Name GetUserNotificationStateAsync -Value { [System.Threading.Tasks.Task]::FromResult('from the open instance') }
                $instance | Add-Member -MemberType ScriptMethod -Name GetLogWriterException -Value { $null }
                $instance
            }.GetNewClosure()
            $result = InModuleScope -ModuleName PSAppDeployToolkit {
                [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'clientServerInstance', Justification = 'Only the function under test reads it, through the scope chain.')]
                $clientServerInstance = 'a caller''s variable'
                Invoke-ADTClientServerOperation -GetUserNotificationState -User (Get-ADTClientServerUser -ErrorAction Stop)
            }
            $result | Should -BeExactly 'from the open instance'
        }

        It 'Waits for the client to report a -NoWait operation started, in the data subkey under a name of its own, and takes the report away' {
            # A ShellExecute launch has the client report back without any UI, and nothing else ends the wait early.
            # The name is for when and by which process the operation was asked for.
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
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $dataPath = "$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath -replace '^HKEY_CURRENT_USER\\')"
            $others = [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty, "$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_2000-01-01T00:00:00.0000000Z_0"

            # Runs at once take turns over these names.
            $lock = [System.Threading.Mutex]::new($false, 'Global\PSADT.Tests.OperationReports')
            $null = $lock.WaitOne()
            try
            {
                # Only the reports made here are written and removed again.
                $existing = @()
                if ($data = [Microsoft.Win32.Registry]::Users.OpenSubKey($dataPath))
                {
                    try
                    {
                        $existing = $data.GetValueNames()
                    }
                    finally
                    {
                        $data.Dispose()
                    }
                }
                $script:MadeReports = @($others | Where-Object { $existing -notcontains $_ })
                Mock -ModuleName PSAppDeployToolkit Get-ADTRegistryKey -ParameterFilter { $LiteralPath -eq [PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath } {
                    $data = [Microsoft.Win32.Registry]::Users.OpenSubKey("$($SID.Value)\$($LiteralPath -replace '^HKEY_CURRENT_USER\\')", $true)
                    try
                    {
                        foreach ($other in $script:MadeReports)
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
                try
                {
                    # Options of another type are refused by the client before it launches anything.
                    { InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ User = $user } { Invoke-ADTClientServerOperation -ShellExecuteProcess -User $User -Options 'Not the options of a launch.' -NoWait -ErrorAction Stop } } | Should -Throw -ErrorId 'ClientServerResultError,*'
                }
                finally
                {
                    if ($data = [Microsoft.Win32.Registry]::Users.OpenSubKey($dataPath, $true))
                    {
                        try
                        {
                            foreach ($other in $script:MadeReports)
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
            finally
            {
                $lock.ReleaseMutex()
                $lock.Dispose()
            }
        }

        It 'Leaves alone the reports made for other -NoWait operations' {
            # Made before this operation starts, as other operations' clients could have, under the name every operation
            # once shared and under another operation's own. This one must neither clear them nor take them as its own.
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $options = [PSADT.ProcessManagement.UserShellExecuteOptions]::new('cmd.exe', [System.String[]]('/c', 'exit 0'), [NullString]::Value, $false, [NullString]::Value, $true)
            $others = [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty, "$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_2000-01-01T00:00:00.0000000Z_0"

            # Runs at once take turns over these names.
            $lock = [System.Threading.Mutex]::new($false, 'Global\PSADT.Tests.OperationReports')
            $null = $lock.WaitOne()
            try
            {
                $parent = [Microsoft.Win32.Registry]::Users.CreateSubKey("$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserRegistryPath -replace '^HKEY_CURRENT_USER\\')")
                $data = $parent.CreateSubKey([System.IO.Path]::GetFileName([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath), [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Microsoft.Win32.RegistryOptions]::Volatile)
                $made = @()
                try
                {
                    # Only the reports made here are written and removed again.
                    $existing = $data.GetValueNames()
                    $made = @($others | Where-Object { $existing -notcontains $_ })
                    foreach ($other in $made)
                    {
                        $data.SetValue($other, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
                    }
                    InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ User = $user; Options = $options } { Invoke-ADTClientServerOperation -ShellExecuteProcess -User $User -Options $Options -NoWait -ErrorAction Stop } | Should -BeNullOrEmpty
                    foreach ($other in $others)
                    {
                        $data.GetValueNames() | Should -Contain $other -Because "the report under [$other] was made for another operation"
                    }
                }
                finally
                {
                    foreach ($other in $made)
                    {
                        $data.DeleteValue($other, $false)
                    }
                    $data.Dispose()
                    $parent.Dispose()
                }
            }
            finally
            {
                $lock.ReleaseMutex()
                $lock.Dispose()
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
                { Invoke-ADTClientServerOperation -ProgressDialogOpen -NotifyIconOpen -User (Get-ADTClientServerUser -ErrorAction Stop) -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
            }
        }

        It 'Requires a user to perform it as' {
            # The client belongs to a logged-on session, so there is nowhere to run an operation without
            # naming whose session it is.
            Test-ADTParameterSetSatisfied -Command (InModuleScope PSAppDeployToolkit { Get-Command Invoke-ADTClientServerOperation }) -Parameter ProgressDialogOpen | Should -BeFalse
        }

        It 'Refuses something that is not a user' {
            InModuleScope -ModuleName PSAppDeployToolkit {
                { Invoke-ADTClientServerOperation -ProgressDialogOpen -User 'not a user' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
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
