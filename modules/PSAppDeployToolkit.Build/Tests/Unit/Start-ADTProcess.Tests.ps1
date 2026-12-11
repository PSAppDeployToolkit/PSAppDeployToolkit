BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Dropping an elevated token back to the user's needs the caller to be that user, so a deployment
    # running as LocalSystem inside somebody else's session is refused outright rather than de-elevated.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'CallerOwnsItsSession', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:CallerOwnsItsSession = (Get-ADTLoggedOnUser -ErrorAction Stop | & { process { if ($_.IsCurrentSession) { return $_ } } } | Select-Object -First 1 -ExpandProperty SID) -eq (Get-ADTCallerSid)

    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # A package that is not there, so that msiexec fails at opening it rather than installing anything.
    $script:AbsentPackage = "$TestDrive\NeverExisted.msi"
}

AfterAll {
    Import-ADTModuleUnderTest -Force
}
Describe 'Start-ADTProcess' {
    Context 'Running a process' {
        It 'Returns nothing unless asked' {
            @(Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -ErrorAction Stop).Count | Should -Be 0
        }

        It 'Returns a result with -PassThru' {
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru -ErrorAction Stop
            $result | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $result.ExitCode | Should -Be 0
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $failure = { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Start-ADTProcess') } -Times 0 -Exactly
        }

        It 'Records the command line it built' {
            # Deployments are diagnosed from the log long after the fact, so what was actually run has to
            # travel with the result rather than having to be reconstructed from the parameters.
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru -ErrorAction Stop
            $result.CommandLine | Should -BeLike '*cmd.exe*'
            $result.CommandLine | Should -BeLike '*exit 0*'
        }

        It 'Captures standard output' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'echo captured-out' -CreateNoWindow -PassThru -ErrorAction Stop).StdOut | Should -Contain 'captured-out'
        }

        It 'Captures standard error' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'echo captured-err 1>&2' -CreateNoWindow -PassThru -ErrorAction Stop).StdErr | Should -Contain 'captured-err'
        }

        It 'Captures a last line that has no line break' {
            # Output ends this way whenever a process is stopped part-way through a line, as a timeout does.
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', '<nul set /p =no-line-break& exit 0' -CreateNoWindow -PassThru -ErrorAction Stop).StdOut | Should -Contain 'no-line-break'
        }

        It 'Keeps the two streams apart' {
            # An installer writing progress to stderr is common enough that conflating the two would have
            # every second deployment looking like it failed.
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'echo to-out & echo to-err 1>&2' -CreateNoWindow -PassThru -ErrorAction Stop
            $result.StdOut | Should -Contain 'to-out'
            $result.StdOut | Should -Not -Contain 'to-err'
            $result.StdErr | Should -Contain 'to-err'
        }

        It 'Offers both streams together as well' {
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'echo to-out & echo to-err 1>&2' -CreateNoWindow -PassThru -ErrorAction Stop
            $result.Interleaved | Should -Contain 'to-out'
            $result.Interleaved | Should -Contain 'to-err'
        }

        It 'Runs in the working directory it was given' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'cd' -CreateNoWindow -PassThru -WorkingDirectory $TestDrive -ErrorAction Stop).StdOut | Should -Contain "$TestDrive"
        }

        It 'Expands environment variables in the file path when asked' {
            # Vendor documentation routinely gives paths as %ProgramFiles%\Thing\setup.exe.
            (Start-ADTProcess -FilePath '%ComSpec%' -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru -ExpandEnvironmentVariables -ErrorAction Stop).ExitCode | Should -Be 0
        }
    }

    Context 'Exit codes' {
        It 'Fails on an exit code it was not told about' {
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExitCodeError,Start-ADTProcess'
        }

        It 'Disposes of a result a failure keeps it from handing back under -PassThru' {
            # The result never reaches the caller. Its process handle is released here.
            $failure = { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -PassThru -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExitCodeError,Start-ADTProcess' -PassThru
            $result = $failure.Exception.Result
            $result | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $thrown = { $result.Process.Kill(1) } | Should -Throw -PassThru
            $thrown.Exception.InnerException | Should -BeOfType ([System.ObjectDisposedException])
        }

        It 'Reports the exit code rather than a binding failure when the arguments are secured' {
            # Securing the arguments means telling the error resolver which properties to print, and that
            # list belongs to a parameter set the silent handler is not in. A failing process is handled
            # silently, so the two together used to resolve to no parameter set at all.
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 1' -CreateNoWindow -SecureArgumentList -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExitCodeError,Start-ADTProcess'
        }

        It 'Accepts an exit code nominated as success' {
            # Installers signalling "already installed" with their own code are the norm, not the exception.
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -PassThru -SuccessExitCodes 3 -ErrorAction Stop).ExitCode | Should -Be 3
        }

        It 'Still reports the real code when it was nominated as success' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -PassThru -SuccessExitCodes 0, 3 -ErrorAction Stop).ExitCode | Should -Be 3
        }

        It 'Hands back the result when the caller silences the failure' {
            # -PassThru with -ErrorAction SilentlyContinue is the documented way to inspect a failure.
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -PassThru -ErrorAction SilentlyContinue).ExitCode | Should -Be 3
        }

        It 'Says nothing of a missing result when it hands one back from a silenced failure' {
            @(Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3' -CreateNoWindow -PassThru -ErrorAction SilentlyContinue).Count | Should -Be 1
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*however no result was available*' } -Times 0 -Exactly
        }
    }

    Context 'Not waiting' {
        It 'Returns a handle rather than a result' {
            $handle = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -NoWait -PassThru -ErrorAction Stop
            $handle | Should -BeOfType ([PSADT.ProcessManagement.ProcessHandle])
        }

        It 'Carries something the caller can wait on' {
            $handle = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -NoWait -PassThru -ErrorAction Stop
            $handle.Task | Should -Not -BeNullOrEmpty
            $null = $handle.Task.GetAwaiter().GetResult()
            $handle.IsCompleted | Should -BeTrue
        }

        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The handle comes back from its own branch before the wait.
            $failure = { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -NoWait -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Start-ADTProcess') } -Times 0 -Exactly
        }
    }

    Context 'Timing out' {
        It 'Terminates a process that takes too long' {
            { Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExecutionCancelled,Start-ADTProcess'
        }

        It 'Gives up rather than waiting the process out' {
            # A timeout that only reported afterwards would leave a deployment hanging for exactly as long
            # as it was trying to avoid.
            $elapsed = [System.Diagnostics.Stopwatch]::StartNew()
            $null = Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -PassThru -Timeout ([System.TimeSpan]::FromSeconds(1)) -ErrorAction SilentlyContinue
            $elapsed.Stop()
            $elapsed.Elapsed.TotalSeconds | Should -BeLessThan 15
        }

        It 'Starts the timeout once the process starts, after any wait for the MSI mutex' {
            # A long mutex wait used to use up the timeout. The process was then ended as soon as it started.
            Mock -ModuleName PSAppDeployToolkit Test-ADTMutexAvailability { Start-Sleep -Seconds 2; $true }
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -WaitForMsiExec -Timeout ([System.TimeSpan]::FromSeconds(1)) -PassThru -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Reports a timeout rather than a cancellation when it left the process running' {
            # -NoTerminateOnTimeout is for GUI installers that are expected to outlive the wait, so the
            # distinction is what tells the caller whether anything was killed.
            { Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -NoTerminateOnTimeout -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExecutionTimedOut,Start-ADTProcess'
        }

        It 'Follows -TimeoutAction ahead of the default error action' {
            # The case under test binds no -ErrorAction.
            { Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction SilentlyContinue } | Should -Not -Throw
        }

        It 'Follows -TimeoutAction ahead of an error action the caller passed' {
            { Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction SilentlyContinue -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Keeps a timeout off the error stream with -TimeoutAction SilentlyContinue' {
            # Even for a caller whose own error action would show it.
            $stream = Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction SilentlyContinue -ErrorAction Continue 2>&1
            $stream | & { process { if ($_ -is [System.Management.Automation.ErrorRecord]) { return $_ } } } | Should -BeNullOrEmpty
        }

        It 'Writes a timeout without stopping with -TimeoutAction Continue' {
            # Written as this command's own error, whatever the caller's error action.
            $stream = Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction Continue -ErrorAction Stop 2>&1
            $records = @($stream | & { process { if ($_ -is [System.Management.Automation.ErrorRecord]) { return $_ } } })
            $records.Count | Should -Be 1
            $records[0].FullyQualifiedErrorId | Should -BeExactly 'ProcessExecutionCancelled,Start-ADTProcess'
            $records[0].CategoryInfo.Activity | Should -BeExactly 'Start-ADTProcess'
        }

        It 'Accepts -TimeoutAction Ignore' {
            # Windows PowerShell refuses Ignore as a preference variable unless it is held as a string.
            { Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction Ignore -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Logs a timeout that -TimeoutAction carries on from' {
            $null = Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction SilentlyContinue -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -like 'Process terminated because execution took too long to complete.*' } -Times 1 -Exactly
        }

        It 'Logs a timeout as its message alone' {
            # Even for a caller whose error action would otherwise have the error record resolved into the log.
            $null = Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction SilentlyContinue -ErrorAction Continue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -ceq 'Process terminated because execution took too long to complete.' } -Times 1 -Exactly
        }

        It 'Reads a bare number as seconds' {
            # Read as ticks, it would time out at once.
            $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
            { Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout 2 -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExecutionCancelled,Start-ADTProcess'
            $stopwatch.Elapsed.TotalSeconds | Should -BeGreaterOrEqual 1.9
        }
    }

    Context 'Reporting the exit code' {
        It 'Explains an installer exit code in the installer''s own terms' {
            # msiexec reports failures as Windows Installer codes, which mean nothing on their own, so the
            # message is looked up rather than left as a number. Pointed at a package that is not there,
            # so it fails at opening it rather than installing anything.
            Start-ADTProcess -FilePath 'msiexec.exe' -ArgumentList '/i', $script:AbsentPackage, '/qn' -CreateNoWindow -ErrorAction SilentlyContinue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*ERROR_INSTALL_PACKAGE_OPEN_FAILED*' }
        }

        It 'Reports a code nominated as needing a reboot' {
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3010' -CreateNoWindow -RebootExitCodes 3010 -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*A reboot is required*' }
        }

        It 'Reports a code it was told to ignore as ignored' {
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 5' -CreateNoWindow -IgnoreExitCodes 5 -WarningAction SilentlyContinue -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*is being ignored*' }
        }

        It 'Ignores every code when told to ignore all of them' {
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 7' -CreateNoWindow -IgnoreExitCodes '*' -WarningAction SilentlyContinue -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Says that ignoring exit codes is on its way out' {
            # Deprecated in favour of -SuccessExitCodes and -RebootExitCodes, so anyone still using it
            # needs to hear about it while it still works.
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 5' -CreateNoWindow -IgnoreExitCodes 5 -WarningAction SilentlyContinue -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*obsolete*' -and $Severity -eq 'Warning' }
        }
    }

    Context 'How the process is launched' {
        It 'Keeps the arguments out of the execution log with -SecureArgumentList' {
            # Installers are handed credentials and licence keys on the command line, and the log is
            # written to disk and collected.
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0', 'a-secret-value' -CreateNoWindow -SecureArgumentList -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*Parameters Hidden*' }
        }

        It 'Keeps the argument values out of the log entirely with -SecureArgumentList' {
            # Not just out of the execution message: the debug dump of every bound parameter has to
            # withhold them too, since that is written on exactly the runs whose logs get collected.
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0', 'a-secret-value' -CreateNoWindow -SecureArgumentList -ErrorAction Stop
            Should -Not -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*a-secret-value*' }
        }

        It 'Says the streams are unavailable when it was not asked for a hidden window' {
            # Redirecting the streams requires the process to be created without a window, so a caller who
            # wants a window has to be told the output will not be captured.
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -WindowStyle Hidden -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*streams will not be available*' }
        }

        It 'Waits for the installer mutex when asked' {
            # Two installers at once is what the mutex exists to prevent, so a caller running one has to
            # be able to queue behind whatever else is going.
            Mock -ModuleName PSAppDeployToolkit Test-ADTMutexAvailability { $true }
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -WaitForMsiExec -ErrorAction Stop } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Test-ADTMutexAvailability -Times 1 -Exactly -ParameterFilter { $MutexName -eq 'Global\_MSIExecute' }
        }

        It 'Runs without capturing the streams when asked' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'echo nothing-captured' -CreateNoWindow -NoStreamLogging -PassThru -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Accepts a priority to run at' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PriorityClass BelowNormal -PassThru -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Accepts an encoding for the streams' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'echo encoded' -CreateNoWindow -StreamEncoding ([System.Text.Encoding]::UTF8) -PassThru -ErrorAction Stop).StdOut | Should -Contain 'encoded'
        }

        It 'Runs with an unelevated token when asked' -Skip:(!$script:CallerOwnsItsSession) {
            # A process starting says nothing about which token it was started with, so the request that
            # was made is read back off the launch information the result carries.
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -UseUnelevatedToken -PassThru -ErrorAction Stop
            $result.ExitCode | Should -Be 0
            $result.LaunchInfo.ElevatedTokenType | Should -Be ([PSADT.Security.ElevatedTokenType]::None)
        }

        It 'Refuses to de-elevate into a session it does not own' -Skip:$script:CallerOwnsItsSession {
            # The token being dropped to is the caller's own, so there is none to drop to when the caller
            # is not the one signed in. A deployment running as LocalSystem is told so rather than handed
            # somebody else's token.
            #
            # Matched on the message rather than the type: the refusal is an InvalidOperationException
            # raised inside a .NET method, and PowerShell hands those to the caller wrapped in a
            # MethodInvocationException, so the type that arrives says nothing about which refusal it was.
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -UseUnelevatedToken -ErrorAction Stop } | Should -Throw -ExpectedMessage '*unelevated token*different user*session*'
        }

        It 'Reports the installer being busy rather than queueing forever' {
            # The installer's mutex reads as held by another installer.
            Mock -ModuleName PSAppDeployToolkit Test-ADTMutexAvailability { $false }
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -WaitForMsiExec -MsiExecWaitTime ([System.TimeSpan]::FromSeconds(1)) -ErrorAction Stop } | Should -Throw -ErrorId 'MsiExecUnavailable,Start-ADTProcess'
            Should -Invoke -ModuleName PSAppDeployToolkit Test-ADTMutexAvailability -ParameterFilter { $MutexName -eq 'Global\_MSIExecute' } -Times 1 -Exactly
        }

        It 'Accepts <Switch> as a way of handling child processes' -ForEach @(
            @{ Switch = 'KillChildProcessesWithParent' }
            @{ Switch = 'WaitForChildProcesses' }
        ) {
            $splat = @{ $Switch = $true }
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PassThru @splat -ErrorAction Stop).ExitCode | Should -Be 0
        }
    }

    Context 'Running as the active user' -Skip:(!$script:UserSignedIn) {
        BeforeAll {
            $script:ActiveUser = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
        }

        It 'Runs the process in the user''s session' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser $script:ActiveUser -PassThru -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Hands the process to the shell when asked' {
            # ShellExecute is how a document or a registered file type gets opened as the user would, and
            # it gives up the output streams in exchange.
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser $script:ActiveUser -UseShellExecute -PassThru -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Accepts a verb for the shell to use' {
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser $script:ActiveUser -UseShellExecute -Verb 'open' -PassThru -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Accepts <Switch> when choosing the token' -ForEach @(
            @{ Switch = 'UseLinkedAdminToken' }
            @{ Switch = 'UseHighestAvailableToken' }
            @{ Switch = 'DenyUserTermination' }
            @{ Switch = 'InheritEnvironmentVariables' }
        ) {
            # Which token the process gets decides what it can do, and each of these picks a different one.
            # Only an administrator has a linked token to hand over.
            if (($Switch -eq 'UseLinkedAdminToken') -and ($script:ActiveUser.IsLocalAdmin -ne $true))
            {
                Set-ItResult -Skipped -Because 'the user is not an administrator, so has no linked token to ask for'
                return
            }
            $splat = @{ $Switch = $true }
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser $script:ActiveUser -PassThru @splat -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Asks for the <Expected> token with -<Switch>' -ForEach @(
            @{ Switch = 'UseLinkedAdminToken'; Expected = 'HighestMandatory' }
            @{ Switch = 'UseHighestAvailableToken'; Expected = 'HighestAvailable' }
        ) {
            # The switch above only covers that the process ran. Which of the two elevated tokens was asked
            # for is the whole of what these do, and the two differ only in whether they may fall back.
            # Only an administrator has a linked token to hand over.
            if (($Switch -eq 'UseLinkedAdminToken') -and ($script:ActiveUser.IsLocalAdmin -ne $true))
            {
                Set-ItResult -Skipped -Because 'the user is not an administrator, so has no linked token to ask for'
                return
            }
            $splat = @{ $Switch = $true }
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser $script:ActiveUser -PassThru @splat -ErrorAction Stop
            $result.LaunchInfo.ElevatedTokenType | Should -Be ([PSADT.Security.ElevatedTokenType]$Expected)
        }

        It 'Drops to the caller''s own token when the caller is the one signed in' -Skip:(!$script:CallerOwnsItsSession) {
            # Naming the caller as the user to run as asks for nothing out of the ordinary, so the process
            # is started with the plain token of the account already running.
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser ([PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser) -PassThru -ErrorAction Stop
            $result.ExitCode | Should -Be 0
            $result.LaunchInfo.ElevatedTokenType | Should -Be ([PSADT.Security.ElevatedTokenType]::None)
        }

        It 'Starts the process rather than refusing when the caller is not the one signed in' -Skip:$script:CallerOwnsItsSession {
            # The same request from LocalSystem, or from an administrator testing through runas, has no
            # caller token to drop to. Asking for one anyway is read further down as a de-elevation into
            # somebody else's session and refused outright, so nothing may be asked for here.
            $result = Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser ([PSADT.AccountManagement.AccountUtilities]::CallerRunAsActiveUser) -PassThru -ErrorAction Stop
            $result.ExitCode | Should -Be 0
            $result.LaunchInfo.ElevatedTokenType | Should -BeNullOrEmpty
        }
    }

    Context 'Within a deployment session' {
        BeforeEach {
            $script:Deploy = "$TestDrive\Deploy$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path "$script:Deploy\Files" -ItemType Directory -Force

            # Five is a second success code for the exit code tests.
            $script:Session = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ProcessSession' -DeployMode Silent -ScriptDirectory $script:Deploy -AppSuccessExitCodes 0, 5 -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterEach {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Runs an installer from the deployment''s own Files folder' {
            # An installer given by name rather than by path is expected to sit alongside the deployment,
            # so that is where it is run from. msiexec is the case that cannot take its directory from the
            # executable, since that is a Windows one.
            Start-ADTProcess -FilePath 'msiexec.exe' -ArgumentList '/i', $script:AbsentPackage, '/qn' -CreateNoWindow -ErrorAction SilentlyContinue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like "*$($script:Session.DirFiles)*" }
        }

        It 'Records a successful exit code against the deployment' {
            # A deployment's exit code is set from every process it runs, not only the ones that fail, so
            # that a run which succeeds throughout reports as much.
            # A success may replace another success, but never an error.
            $script:Session.SetExitCode(5)
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -ErrorAction Stop
            $script:Session.GetExitCode() | Should -Be 0
        }

        It 'Runs in the user''s session from within a deployment' -Skip:(!$script:UserSignedIn) {
            # Reaching the user's session from a deployment is the case that has to make the deployment's
            # own content readable to them first.
            $user = InModuleScope -ModuleName PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            (Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -RunAsActiveUser $user -PassThru -ErrorAction Stop).ExitCode | Should -Be 0
        }

        It 'Records a failing exit code against the deployment' {
            # This is how a deployment ends up reporting the installer's own code rather than a generic
            # failure, which is what the reporting on the other side keys off.
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 9' -CreateNoWindow -ErrorAction Stop } | Should -Throw -ErrorId 'ProcessExitCodeError,Start-ADTProcess'
            $script:Session.GetExitCode() | Should -Be 9
        }

        It 'Leaves the deployment''s exit code alone when the caller silenced the failure' {
            # Silencing it says the caller is handling the code themselves, so the deployment must not be
            # marked as failed behind their back.
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 9' -CreateNoWindow -ErrorAction SilentlyContinue
            $script:Session.GetExitCode() | Should -Be 0
        }

        It 'Follows -TimeoutAction ahead of an error action the caller passed' {
            { Start-ADTProcess -FilePath ping.exe -ArgumentList '-n', '30', '127.0.0.1' -CreateNoWindow -Timeout ([System.TimeSpan]::FromSeconds(1)) -TimeoutAction SilentlyContinue -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Records the exit code of a process an extension module starts' {
            # An extension's module name starts like the toolkit's own. It used to count as the toolkit.
            $extension = New-Module -Name 'PSAppDeployToolkit.Extensions' -ScriptBlock {
                function Invoke-ADTTestExtensionProcess
                {
                    Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3010' -CreateNoWindow -ErrorAction Stop
                }
            } | Import-Module -PassThru
            try
            {
                Invoke-ADTTestExtensionProcess
                $script:Session.GetExitCode() | Should -Be 3010
            }
            finally
            {
                Remove-Module -ModuleInfo $extension
            }
        }

        It 'Takes the deployment''s reboot exit codes without being told them' {
            # The session carries the codes the package is known to return, so a caller does not have to
            # repeat them at every call.
            $script:Session.AppRebootExitCodes | Should -Contain 3010
            Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 3010' -CreateNoWindow -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like '*A reboot is required*' }
        }
    }

    Context 'Ending the deployment on a failure' {
        BeforeEach {
            $script:Deploy = "$TestDrive\Deploy$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path "$script:Deploy\Files" -ItemType Directory -Force
            $script:Session = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ProcessSession' -DeployMode Silent -ScriptDirectory $script:Deploy -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterEach {
            # A failed test can leave the session open.
            if (Test-ADTSessionActive)
            {
                Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
            }
        }

        It 'Closes the session with the exit code under -ExitOnProcessFailure and -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
            @{ Preference = 'SilentlyContinue' }
            @{ Preference = 'Ignore' }
        ) {
            # Closing the session breaks out of the nearest loop.
            do
            {
                Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 9' -CreateNoWindow -ExitOnProcessFailure -ErrorAction $Preference
            }
            while ($false)
            $script:Session.IsClosed() | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Exit-ADTInvocation -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 9 }
        }

        It 'Closes the session with the exit code under -ExitOnProcessFailure and the caller''s own -<Parameter>' -ForEach @(
            @{ Parameter = 'SuccessExitCodes'; Codes = 0 }
            @{ Parameter = 'RebootExitCodes'; Codes = 3010 }
        ) {
            $declaration = @{ $Parameter = $Codes }
            do
            {
                Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 1603' -CreateNoWindow -ExitOnProcessFailure -ErrorAction Stop @declaration
            }
            while ($false)
            $script:Session.IsClosed() | Should -BeTrue
            Should -Invoke -ModuleName PSAppDeployToolkit Exit-ADTInvocation -Times 1 -Exactly -ParameterFilter { $ExitCode -eq 1603 }
        }
    }

    Context 'Logging a failure to start' {
        It 'Resolves the failure into the log for a caller asking to <CallerAction><Arguments>' -ForEach @(
            @{ CallerAction = 'Continue'; Arguments = ''; ExtraParams = @{} }
            @{ CallerAction = 'SilentlyContinue'; Arguments = ''; ExtraParams = @{} }
            @{ CallerAction = 'Ignore'; Arguments = ''; ExtraParams = @{} }
            @{ CallerAction = 'Continue'; Arguments = ', with its arguments secured'; ExtraParams = @{ SecureArgumentList = $true } }
            @{ CallerAction = 'SilentlyContinue'; Arguments = ', with its arguments secured'; ExtraParams = @{ SecureArgumentList = $true } }
            @{ CallerAction = 'Ignore'; Arguments = ', with its arguments secured'; ExtraParams = @{ SecureArgumentList = $true } }
        ) {
            # An unhandled failure is logged in full and thrown, even when errors are silenced.
            { Start-ADTProcess -FilePath 'ADTNoSuchProgram.exe' -ArgumentList 'a-secret-value' -CreateNoWindow -ErrorAction $CallerAction @ExtraParams } | Should -Throw -ErrorId 'LiteralPathNotFound,Start-ADTProcess'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -clike "Error occurred while attempting to start the specified process.`n*" } -Times 1 -Exactly
        }

        It 'Leaves the position message out of the failure with -SecureArgumentList' {
            # It quotes the caller's own command line, arguments and all.
            { Start-ADTProcess -FilePath 'ADTNoSuchProgram.exe' -ArgumentList 'a-secret-value' -CreateNoWindow -SecureArgumentList -ErrorAction Continue } | Should -Throw -ErrorId 'LiteralPathNotFound,Start-ADTProcess'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Severity -eq 'Error' -and $Message -clike "Error occurred while attempting to start the specified process.`n*" -and ($Message -notmatch '(?m)^PositionMessage\s*:') } -Times 1 -Exactly
        }
    }

    Context 'Input Validation' {
        It 'Refuses a blank file path' {
            { Start-ADTProcess -FilePath '   ' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Start-ADTProcess'
        }

        It 'Reports a file path that is not there' {
            { Start-ADTProcess -FilePath 'C:\ADTNoSuchDirectory\nothing.exe' -CreateNoWindow -ErrorAction Stop } | Should -Throw -ErrorId 'DirectoryNotFoundException,Start-ADTProcess'
        }

        It 'Reports a working directory that is not there' {
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -WorkingDirectory 'C:\ADTNoSuchDirectory' -ErrorAction Stop } | Should -Throw -ErrorId 'LiteralPathNotFound,Start-ADTProcess'
        }

        It 'Refuses to both wait and not wait' {
            { Start-ADTProcess -FilePath cmd.exe -NoWait -Timeout ([System.TimeSpan]::FromSeconds(1)) -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Start-ADTProcess'
        }

        It 'Refuses a window style alongside no window at all' {
            { Start-ADTProcess -FilePath cmd.exe -CreateNoWindow -WindowStyle Hidden -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Start-ADTProcess'
        }

        It 'Refuses a priority class it does not know' {
            { Start-ADTProcess -FilePath cmd.exe -ArgumentList '/c', 'exit 0' -CreateNoWindow -PriorityClass 'Urgent' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
