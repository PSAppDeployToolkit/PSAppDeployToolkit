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
Describe 'Invoke-ADTClientServerOperation' {
    # The operations are covered through their callers.
    # Here is only the handover and the report back.
    Context 'Functionality' -Skip:(!$script:UserSignedIn) {
        It 'Hands a standalone client its arguments on its standard input, writing nothing to the registry' {
            # Without a session, a standalone client gets the operation.
            Mock -ModuleName PSAppDeployToolkit Set-ADTRegistryKey { }
            InModuleScope -ModuleName PSAppDeployToolkit { Invoke-ADTClientServerOperation -GetEnvironmentVariable -User (Get-ADTClientServerUser -ErrorAction Stop) -Variable 'TEMP' -ErrorAction Stop } | Should -Not -BeNullOrEmpty
            Should -Invoke -ModuleName PSAppDeployToolkit Set-ADTRegistryKey -Times 0 -Exactly
        }

        It 'Starts a standalone client with nothing to hand it for an operation that takes no arguments' {
            # Called as the module calls it, without common parameters.
            $result = @(InModuleScope -ModuleName PSAppDeployToolkit { Invoke-ADTClientServerOperation -GetUserNotificationState -User (Get-ADTClientServerUser -ErrorAction Stop) })
            $result.Count | Should -Be 1
            $result[0] | Should -BeOfType ([PSADT.Interop.QUERY_USER_NOTIFICATION_STATE])
        }

        It 'Uses the instance already open, not a caller''s variable of the same name' {
            # A stand-in open instance answers with a value of its own.
            # The caller's variable is one a scope-chain lookup would find.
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
            # A ShellExecute launch reports back without any UI.
            # Its flag is named for when and by which process it was asked.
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
            # Other operations' reports appear during the wait.
            # The client then fails without reporting, and the caller must hear that.
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $dataPath = "$($user.SID.Value)\$([PSADT.Foundation.ClientServerUtilities]::UserDataRegistryPath -replace '^HKEY_CURRENT_USER\\')"
            $others = [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty, "$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_2000-01-01T00:00:00.0000000Z_0"

            # Runs at once take turns over these names.
            $lock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.OperationReports'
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
                    # The key is made as the module makes it, its stable parent first.
                    $relative = "$($SID.Value)\$($LiteralPath -replace '^HKEY_CURRENT_USER\\')"
                    $parent = [Microsoft.Win32.Registry]::Users.CreateSubKey([System.IO.Path]::GetDirectoryName($relative))
                    try
                    {
                        $data = $parent.CreateSubKey([System.IO.Path]::GetFileName($relative), [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Microsoft.Win32.RegistryOptions]::Volatile)
                    }
                    finally
                    {
                        $parent.Dispose()
                    }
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
                Exit-ADTTestLock -Lock $lock
            }
        }

        It 'Leaves alone the reports made for other -NoWait operations' {
            # Other operations' reports, made before this operation starts.
            # This one must neither clear them nor take them as its own.
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $options = [PSADT.ProcessManagement.UserShellExecuteOptions]::new('cmd.exe', [System.String[]]('/c', 'exit 0'), [NullString]::Value, $false, [NullString]::Value, $true)
            $others = [PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty, "$([PSADT.Foundation.ClientServerUtilities]::OperationSuccessRegistryProperty)_2000-01-01T00:00:00.0000000Z_0"

            # Runs at once take turns over these names.
            $lock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.OperationReports'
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
                Exit-ADTTestLock -Lock $lock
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
            # A stand-in user leaves the two operations as the only thing to refuse.
            InModuleScope -ModuleName PSAppDeployToolkit {
                $user = [PSADT.Foundation.RunAsActiveUser]::new([System.Security.Principal.NTAccount]'PESTER\User', [System.Security.Principal.SecurityIdentifier]'S-1-5-21-1-2-3-1001', 1, $false)
                { Invoke-ADTClientServerOperation -ProgressDialogOpen -NotifyIconOpen -User $user -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Invoke-ADTClientServerOperation'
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

    Context 'Reporting a client that failed without saying why' {
        BeforeAll {
            # The two failures built from the client's exit code, read from the file and run on their own.
            $file = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, '..', '..', '..', 'PSAppDeployToolkit', 'Private', 'Invoke-ADTClientServerOperation.ps1'))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'Builders', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
            $script:Builders = @([System.Management.Automation.Language.Parser]::ParseFile($file, [ref]$null, [ref]$null).FindAll({ ($args[0] -is [System.Management.Automation.Language.StatementBlockAst]) -and ($args[0].Statements.Count -gt 0) -and $args[0].Statements[0].Extent.Text.StartsWith('$exitCodeText = ', [System.StringComparison]::Ordinal) }, $true))
        }

        It 'Builds both failures' {
            $script:Builders.Count | Should -Be 2
        }

        It 'Names exit code <ExitCode> only where the client''s error doesn''t: <Expected>' -ForEach @(
            @{ ExitCode = -1073741819; Message = 'The client failed.'; Expected = $true }
            @{ ExitCode = 70000; Message = 'The client failed.'; Expected = $true }
            @{ ExitCode = 5; Message = 'The client failed.'; Expected = $true }
            @{ ExitCode = 5; Message = 'The client failed with exit code 5.'; Expected = $false }
        ) {
            # PowerShell 7 bound the exit code to String.Contains(char). One outside a char's range broke it.
            $clientServerProcessResult = [PSADT.ProcessManagement.ProcessResult]::new($ExitCode)
            $record = [System.Management.Automation.ErrorRecord]::new([System.Exception]::new('The operation failed.', [System.Exception]::new($Message)), 'ClientFailure', [System.Management.Automation.ErrorCategory]::NotSpecified, $null)
            foreach ($builder in $script:Builders)
            {
                $failure = $record | ForEach-Object ([System.Management.Automation.ScriptBlock]::Create([System.String]::Join([System.Environment]::NewLine, $builder.Statements.Extent.Text)))
                $failure.Message.Contains("Exit Code: [$ExitCode].") | Should -Be $Expected
            }
            $clientServerProcessResult.Dispose()
        }
    }

    Context 'Reporting what a client wrote' {
        BeforeAll {
            # The worker that reads it, from the file and run on its own.
            $file = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, '..', '..', '..', 'PSAppDeployToolkit', 'Private', 'Invoke-ADTClientServerOperation.ps1'))
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'Ast', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
            $script:Ast = [System.Management.Automation.Language.Parser]::ParseFile($file, [ref]$null, [ref]$null)
            . ([System.Management.Automation.ScriptBlock]::Create($script:Ast.Find({ ($args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst]) -and ($args[0].Name -eq 'Get-ADTClientServerProcessException') }, $true).Extent.Text))
        }

        It 'Builds every failure from what the client wrote through the worker' {
            @($script:Ast.FindAll({ ($args[0] -is [System.Management.Automation.Language.InvokeMemberExpressionAst]) -and ($args[0].Extent.Text -like '`[System.ApplicationException`]::new(*Get-ADTClientServerProcessException*') }, $true)).Count | Should -Be 3
        }

        It 'Hands back the exception the client serialized' {
            $result = [PSADT.ProcessManagement.ProcessResult]::new(1, $null, [System.String[]]@([PSADT.ClientServer.DataSerialization]::SerializeToString([System.Exception]::new('The client failed.'))), $null)
            try
            {
                (Get-ADTClientServerProcessException -ProcessResult $result).Message | Should -BeExactly 'The client failed.'
            }
            finally
            {
                $result.Dispose()
            }
        }

        It 'Hands back the text of a client that died before it could report' {
            # The runtime's report from a client without its error handling.
            $result = [PSADT.ProcessManagement.ProcessResult]::new(-532462766, $null, [System.String[]]@('', 'Unhandled Exception: System.BadImageFormatException: Could not load file or assembly ''System.Collections.Immutable''.', '   at PSADT.ClientServer.ClientExecutable.Main(String[] argv)', ''), $null)
            try
            {
                $failure = Get-ADTClientServerProcessException -ProcessResult $result
                $failure.GetType() | Should -Be ([System.Exception])
                $failure.Message | Should -BeExactly "Unhandled Exception: System.BadImageFormatException: Could not load file or assembly 'System.Collections.Immutable'.$([System.Environment]::NewLine)   at PSADT.ClientServer.ClientExecutable.Main(String[] argv)"
            }
            finally
            {
                $result.Dispose()
            }
        }
    }
}
