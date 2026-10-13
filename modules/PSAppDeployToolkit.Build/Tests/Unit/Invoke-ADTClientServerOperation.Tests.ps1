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

        It 'Waits for the client to report a -NoWait operation started, in the data subkey, and takes the report away' {
            # A ShellExecute launch has the client report back without any UI, and nothing else ends the wait early.
            Mock -ModuleName PSAppDeployToolkit Get-ADTRegistryKey { & (Get-Command -Source PSAppDeployToolkit -CommandType Function -Name 'Get-ADTRegistryKey') @PesterBoundParameters }
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $options = [PSADT.ProcessManagement.UserShellExecuteOptions]::new('cmd.exe', [System.String[]]('/c', 'exit 0'), [NullString]::Value, $false, [NullString]::Value, $true)
            InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ User = $user; Options = $options } { Invoke-ADTClientServerOperation -ShellExecuteProcess -User $User -Options $Options -NoWait -ErrorAction Stop } | Should -BeNullOrEmpty

            Should -Invoke -ModuleName PSAppDeployToolkit Get-ADTRegistryKey -ParameterFilter {
                ($LiteralPath -eq [PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath) -and ($Name -eq [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)
            }
            $key = [Microsoft.Win32.Registry]::Users.OpenSubKey("$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath -replace '^HKEY_CURRENT_USER\\')")
            try
            {
                $key.GetValueNames() | Should -Not -Contain ([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)
            }
            finally
            {
                $key.Dispose()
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
