using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.ProcessManagement;
using PSADT.Security;
using PSADT.ShortcutManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests launching a process and collecting what it did.
    /// </summary>
    /// <remarks>
    /// Almost every launch here is the command interpreter running a single built-in command and exiting,
    /// in the caller's own account and with no window, or a hidden one where it goes through the shell. The
    /// rest have the interpreter start a ping that would run for two minutes, which each test sees ended,
    /// whether by cancelling the launch or through the job that takes a process's children with it. Nothing
    /// is installed, configured or left behind, so the machine is in the same state afterwards as before.
    /// <para>
    /// Launching as another user is not exercised. It brokers a token, which registers a scheduled task
    /// to run a broker as the local system account, and it cannot succeed on a machine with no second
    /// session signed in regardless. Whether such a launch could leave a job is checked without making one,
    /// in a 32-bit Windows PowerShell that puts itself in a job first.
    /// </para>
    /// <para>
    /// Note that the streams are only captured for a console application launched with no window: a
    /// launch that puts a console on screen leaves the output on that console, where there is nothing to
    /// read it from. So every test that reads output asks for no window, which is also what keeps a
    /// window from appearing while the suite runs.
    /// </para>
    /// </remarks>
    public sealed class ProcessManagerTests
    {
        /// <summary>
        /// Verifies that the exit code a process ends with is the exit code reported.
        /// </summary>
        /// <param name="exitCode">The code for the process to exit with.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(42)]
        public async Task LaunchAsync_ReportsTheExitCodeAsync(int exitCode)
        {
            // Act
            using ProcessResult result = await RunAsync($"exit {exitCode.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(true);

            // Assert
            Assert.Equal(exitCode, result.ExitCode);
        }

        /// <summary>
        /// Verifies that what a process writes to its output stream is captured.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_CapturesStandardOutputAsync()
        {
            // Act
            using ProcessResult result = await RunAsync("echo out-one& echo out-two").ConfigureAwait(true);

            // Assert
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(["out-one", "out-two"], result.StdOut);
            Assert.Empty(result.StdErr);
        }

        /// <summary>
        /// Verifies that a launch run with its creator's own token starts, with its output captured as well.
        /// </summary>
        /// <remarks>The extended flags and the inherited handles then share one attribute list.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_RunsAsTheInvokerWithItsOutputCapturedAsync()
        {
            // Arrange
            using CancellationTokenSource timeout = new(LaunchTimeout);

            // Act
            using ProcessResult result = await LaunchAsync(new(CommandInterpreter, ["/c", "echo out& exit 7"], runAsInvoker: true, createNoWindow: true, cancellationToken: timeout.Token)).ConfigureAwait(true);

            // Assert
            Assert.Equal(7, result.ExitCode);
            Assert.Equal(["out"], result.StdOut);
        }

        /// <summary>
        /// Verifies that what a process writes to its error stream is captured separately from its
        /// output, since a caller decides whether something went wrong by looking at them apart.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_CapturesStandardErrorAsync()
        {
            // Act
            using ProcessResult result = await RunAsync("echo to-error 1>&2").ConfigureAwait(true);

            // Assert
            Assert.Equal(["to-error"], result.StdErr);
            Assert.Empty(result.StdOut);
        }

        /// <summary>
        /// Verifies that output whose last line has no line break is captured, which is how output ends when a
        /// process is terminated part-way through writing a line.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_CapturesALastLineWithNoLineBreakAsync()
        {
            // Act
            using ProcessResult result = await RunAsync("<nul set /p =no-line-break& exit 0").ConfigureAwait(true);

            // Assert
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(["no-line-break"], result.StdOut);
        }

        /// <summary>
        /// Verifies that both streams are also collected together, which is what a log wants: the two in
        /// the order they were actually written rather than one after the other.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_CollectsBothStreamsTogetherAsync()
        {
            // Act
            using ProcessResult result = await RunAsync("echo to-output& echo to-error 1>&2").ConfigureAwait(true);

            // Assert
            Assert.Contains("to-output", result.Interleaved, StringComparer.Ordinal);
            Assert.Contains("to-error", result.Interleaved, StringComparer.Ordinal);
            Assert.Equal(result.StdOut.Count + result.StdErr.Count, result.Interleaved.Count);
        }

        /// <summary>
        /// Verifies that what a caller supplies as standard input reaches the process.
        /// </summary>
        /// <remarks>
        /// Sorting is used because it has to read its input to completion before it can write anything,
        /// so a test that passes proves the whole input arrived rather than merely the first line of it.
        /// <para>
        /// It also catches a byte-order mark at the head of the stream, which is what this found when it
        /// was first written. A mark is not skipped by the process reading it - it arrives as part of the
        /// first line - and sorting moves that line to the end, where it is unmistakable.
        /// </para>
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_WritesStandardInputAsync()
        {
            // Arrange
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "sort"], standardInput: ["charlie", "alpha", "bravo"], createNoWindow: true, cancellationToken: timeout.Token);

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).ConfigureAwait(true);

            // Assert
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(["alpha", "bravo", "charlie"], result.StdOut);
        }

        /// <summary>
        /// Verifies that input given to a windowed program reaches it, and its output comes back.
        /// </summary>
        /// <remarks>Only a console program used to be given pipes, so a windowed one's input was dropped.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_WritesStandardInputToAWindowedProgramAsync()
        {
            // Arrange: a windowed program that echoes the first line it reads
            using TempDirectory temp = new();
            string echo = BuildWindowedEcho(temp);
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(echo, standardInput: ["hello"], createNoWindow: true, cancellationToken: timeout.Token);

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).ConfigureAwait(true);

            // Assert
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(["hello"], result.StdOut);
        }

        /// <summary>
        /// Verifies that a process is started in the working directory it was given, since a launch that
        /// ignored it would run an installer against the wrong folder.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_StartsInTheWorkingDirectoryItWasGivenAsync()
        {
            // Arrange
            using TempDirectory temp = new();
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "cd"], temp.Directory.FullName, createNoWindow: true, cancellationToken: timeout.Token);

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).ConfigureAwait(true);

            // Assert
            Assert.Equal(temp.Directory.FullName, Assert.Single(result.StdOut), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that the arguments reach the process as separate arguments rather than as one string
        /// the process has to split again.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_PassesArgumentsThroughAsync()
        {
            // Arrange: a script that writes each argument it parsed on a line of its own
            using TempDirectory temp = new();
            string script = temp.WriteFile("arguments.ps1", "$args | ForEach-Object { $_ }");
            using CancellationTokenSource timeout = new(LaunchTimeout);
            string powerShell = Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

            // Act: a value with a space in it, which is where quoting either works or does not
            using ProcessResult result = await LaunchAsync(new(powerShell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "a value with spaces", "second"], createNoWindow: true, cancellationToken: timeout.Token)).ConfigureAwait(true);

            // Assert: two arguments, the first kept whole
            Assert.Equal(["a value with spaces", "second"], result.StdOut);
        }

        /// <summary>
        /// Verifies that a process inherits the caller's environment, which is how a deployment passes
        /// context down to what it launches.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "The variable has to be seeded on this process without the wrapper, since what is under test is that the launch carries this process's environment down.")]
        [Fact]
        public async Task LaunchAsync_PassesTheCallersEnvironmentDownAsync()
        {
            // Arrange
            string name = $"PSADT_TESTS_{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            try
            {
                Environment.SetEnvironmentVariable(name, "inherited");

                // Act
                using ProcessResult result = await RunAsync($"echo %{name}%").ConfigureAwait(true);

                // Assert
                Assert.Equal("inherited", Assert.Single(result.StdOut));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that a de-elevated process takes the caller's environment too.
        /// </summary>
        /// <remarks>CreateProcessWithToken would otherwise give the user's profile environment.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "The variable has to be seeded on this process without the wrapper, since what is under test is that the launch carries this process's environment down.")]
        [Fact]
        public async Task LaunchAsync_PassesTheCallersEnvironmentDownWhenDeElevatingAsync()
        {
            // Arrange: the launch brokers through a SYSTEM task without a limited token
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            Assert.SkipUnless(TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(token, TOKEN_INFORMATION_CLASS.TokenElevationType) is TOKEN_ELEVATION_TYPE.TokenElevationTypeFull && AccountUtilities.CallerIsLoggedOnUser, "Requires an elevated caller whose token is split, signed into its own session.");
            bool limitedTokenFound = ProcessTokenProvider.TryGetToken(AccountUtilities.CallerSessionId, AccountUtilities.CallerSid, ElevatedTokenType.None, uiAccess: false, out SafeAccessTokenHandle? limitedToken);
            limitedToken?.Dispose();
            Assert.SkipUnless(limitedTokenFound, "Requires a limited token in the caller's session to launch with.");
            string name = $"PSADT_TESTS_{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            try
            {
                Environment.SetEnvironmentVariable(name, "inherited");

                // Act
                using CancellationTokenSource timeout = new(LaunchTimeout);
                using ProcessResult result = await LaunchAsync(new(CommandInterpreter, ["/c", $"if %{name}%==inherited (exit 23) else (exit 1)"], elevatedTokenType: ElevatedTokenType.None, createNoWindow: true, cancellationToken: timeout.Token)).ConfigureAwait(true);

                // Assert
                Assert.Equal(23, result.ExitCode);
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that cancelling a launch ends it promptly with the timeout code and terminates the process,
        /// rather than leaving it or anything it started running with nothing waiting on it.
        /// </summary>
        /// <remarks>
        /// Cancellation is watched for through the job object, which is only set up when the launch was
        /// asked to account for child processes - so that is asked for here. The process launched starts a
        /// ping that runs for two minutes. The test finds the ping first and checks it ends.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_CancellingTerminatesTheProcessAsync()
        {
            // Arrange
            using CancellationTokenSource cancellation = new();
            ProcessLaunchInfo launchInfo = new(
                CommandInterpreter,
                ["/c", "ping -n 120 127.0.0.1"],
                createNoWindow: true,
                waitForChildProcesses: true,
                cancellationToken: cancellation.Token);

            // Act
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            int processId = handle.Process.Id;
            using Process ping = await FindChildAsync(processId, "PING").ConfigureAwait(true);
            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                await cancellation.CancelAsync().ConfigureAwait(true);
                using ProcessResult result = await handle.Task.ConfigureAwait(true);
                TimeSpan elapsed = stopwatch.Elapsed;

                // Assert
                Assert.Equal(ProcessManager.TimeoutExitCode, result.ExitCode);
                Assert.True(handle.Process.WaitForExit(0), $"Process {processId.ToString(CultureInfo.InvariantCulture)} was left running after being cancelled.");
                Assert.True(ping.WaitForExit(10000), "The ping outlived the cancellation of the launch it belonged to.");
                Assert.True(elapsed < TimeSpan.FromSeconds(30), $"The launch took {elapsed.TotalSeconds.ToString("N0", CultureInfo.InvariantCulture)}s to end after being cancelled.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that cancelling a wait on a child that outlived its parent still ends it promptly.
        /// </summary>
        /// <remarks>The parent's own exit has come before the cancellation, so the end can't wait for it. The parent keeps
        /// its own exit code.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_CancellingEndsAWaitOnAChildThatOutlivedItsParentAsync()
        {
            // Arrange: the interpreter waits long enough for its ping to be found, then exits
            using CancellationTokenSource cancellation = new();
            string signal = $"PSADTNeverSignalled{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            ProcessLaunchInfo launchInfo = new(
                CommandInterpreter,
                ["/c", $"start /b ping -n 120 127.0.0.1 >nul 2>&1 & waitfor /t 3 {signal} >nul 2>&1 & exit 0"],
                createNoWindow: true,
                waitForChildProcesses: true,
                cancellationToken: cancellation.Token);

            // Act
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            using Process ping = await FindChildAsync(handle.Process.Id, "PING").ConfigureAwait(true);
            try
            {
                Assert.True(handle.Process.WaitForExit(30_000), "The interpreter did not exit after starting the ping.");
                Stopwatch stopwatch = Stopwatch.StartNew();
                await cancellation.CancelAsync().ConfigureAwait(true);
                using ProcessResult result = await handle.Task.ConfigureAwait(true);
                TimeSpan elapsed = stopwatch.Elapsed;

                // Assert
                Assert.Equal(0, result.ExitCode);
                Assert.True(elapsed < TimeSpan.FromSeconds(30), $"The launch took {elapsed.TotalSeconds.ToString("N0", CultureInfo.InvariantCulture)}s to end after being cancelled.");
                Assert.True(ping.WaitForExit(10_000), "The ping outlived the cancelled launch.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a launch that kills child processes with the parent, without waiting for them, ends once the parent exits
        /// and takes its children with it, whatever code the parent exits with.
        /// </summary>
        /// <remarks>
        /// Windows reports an exit code it counts as abnormal, such as an access violation's or Ctrl+C's, as a message of its own
        /// in place of the usual one. The interpreter starts a ping that would run for two minutes, waits long enough for it to be
        /// found, then exits, so a launch that ends well inside that is one that ended with its parent.
        /// </remarks>
        /// <param name="exitCode">The code the parent exits with.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(1)]
        [InlineData(unchecked((int)0xC0000005))]
        [InlineData(unchecked((int)0xC000013A))]
        public async Task LaunchAsync_KillsChildProcessesOnceTheParentExitsAsync(int exitCode)
        {
            // Arrange
            using CancellationTokenSource cancellation = new(LaunchTimeout);

            // A unique signal no other waitfor instance is waiting on.
            string signal = $"PSADTNeverSignalled{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            ProcessLaunchInfo launchInfo = new(
                CommandInterpreter,
                ["/c", $"start /b ping -n 120 127.0.0.1 >nul 2>&1 & waitfor /t 3 {signal} >nul 2>&1 & exit {exitCode.ToString(CultureInfo.InvariantCulture)}"],
                createNoWindow: true,
                killChildProcessesWithParent: true,
                cancellationToken: cancellation.Token);

            // Act
            Stopwatch stopwatch = Stopwatch.StartNew();
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            using Process ping = await FindChildAsync(handle.Process.Id, "PING").ConfigureAwait(true);
            try
            {
                using ProcessResult result = await handle.Task.ConfigureAwait(true);
                TimeSpan elapsed = stopwatch.Elapsed;

                // Assert
                Assert.Equal(exitCode, result.ExitCode);
                Assert.True(elapsed < TimeSpan.FromSeconds(30), $"The launch took {elapsed.TotalSeconds.ToString("N0", CultureInfo.InvariantCulture)}s to end, so it waited on the ping rather than ending with its parent.");
                Assert.True(ping.WaitForExit(10000), "The ping outlived the launch it belonged to.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a process left running at its timeout keeps its children only while it runs itself, as the job that
        /// ends them goes to it rather than staying with this process.
        /// </summary>
        /// <remarks>The interpreter starts a ping that would run for two minutes and waits on it. Once the launch has timed out,
        /// ending the interpreter is all that should end the ping.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_GivesTheJobToAProcessLeftRunningAtItsTimeoutAsync()
        {
            // Arrange
            using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(3));
            ProcessLaunchInfo launchInfo = new(
                CommandInterpreter,
                ["/c", "ping -n 120 127.0.0.1 >nul 2>&1"],
                createNoWindow: true,
                killChildProcessesWithParent: true,
                cancellationToken: cancellation.Token,
                noTerminateOnTimeout: true);
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            using Process ping = await FindChildAsync(handle.Process.Id, "PING").ConfigureAwait(true);
            try
            {
                // Act: the launch times out and leaves the interpreter running
                using ProcessResult result = await handle.Task.ConfigureAwait(true);
                bool runningAfterTheTimeout = !handle.Process.HasExited;
                handle.Process.Kill();

                // Assert
                Assert.Equal(ProcessManager.TimeoutExitCode, result.ExitCode);
                Assert.True(runningAfterTheTimeout, "The interpreter was ended at the timeout it was to be left running at.");
                Assert.True(ping.WaitForExit(10000), "The ping outlived the interpreter it belonged to.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a launch with nothing to launch is refused.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void LaunchAsync_RefusesANullLaunchInfo()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => ProcessManager.LaunchAsync(null!));
        }

        /// <summary>
        /// Verifies that a path to something that is not there fails at the launch rather than producing
        /// a handle to a process that does not exist.
        /// </summary>
        [Fact]
        public void LaunchAsync_FailsForAnExecutableThatIsNotThere()
        {
            // Arrange
            ProcessLaunchInfo launchInfo = new(Path.Join(Environment.SystemDirectory, "PSADTNoSuchExecutable.exe"), createNoWindow: true);

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(() => ProcessManager.LaunchAsync(launchInfo));
        }

        /// <summary>
        /// Verifies that a process created to bypass image file execution options runs to completion. The flag
        /// that bypasses them also makes this process its debugger, and a debuggee nobody releases never runs.
        /// </summary>
        /// <remarks>
        /// The launch is given a timeout rather than an open-ended wait, so a process left debugged fails the
        /// test rather than hanging it.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_RunsAProcessCreatedToBypassImageFileExecutionOptionsAsync()
        {
            // Arrange
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "echo ran& exit 7"], bypassIfeo: true, createNoWindow: true, cancellationToken: timeout.Token);

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).ConfigureAwait(true);

            // Assert
            Assert.Equal(7, result.ExitCode);
            Assert.Equal(["ran"], result.StdOut);
        }

        /// <summary>
        /// Verifies that a command line taken as given is started exactly so, with Windows finding the program a bare name
        /// gives, past image file execution options as a block's relaunch is.
        /// </summary>
        /// <remarks>Command Prompt reads its own command line, so the quoted comparison holds only if every character
        /// reaches it as given, the doubled space included.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_StartsACommandLineAsGivenAsync()
        {
            // Arrange: a bare name only the command line can find
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new("cmd", bypassIfeo: true, createNoWindow: true, cancellationToken: timeout.Token, commandLine: "cmd /d /c if \"a  b\"==\"a  b\" exit 23");

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).ConfigureAwait(true);

            // Assert
            Assert.Equal(23, result.ExitCode);
        }

        /// <summary>
        /// Verifies that a console program given its command line writes to its caller's standard output, as a relaunch
        /// it stands in for would, rather than to a console of its own.
        /// </summary>
        /// <remarks>Launched from 32-bit Windows PowerShell, whose standard output the helper reads.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending.")]
        [Fact(Skip = "Requires 32-bit Windows PowerShell beside a 64-bit .NET Framework test host.", SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task LaunchAsync_GivesACommandLineItsCallersStandardOutputAsync()
        {
            // Arrange: the internal constructor taking a command line, reached by reflection
            const string body = """
                $constructor = [PSADT.ProcessManagement.ProcessLaunchInfo].GetConstructors([System.Reflection.BindingFlags]'NonPublic, Instance') | Where-Object { $_.GetParameters().Name -contains 'commandLine' }
                $values = [System.Collections.Generic.List[System.Object]]::new()
                foreach ($parameter in $constructor.GetParameters())
                {
                    $values.Add($(switch ($parameter.Name) { 'filePath' { 'cmd' } 'commandLine' { 'cmd /d /c echo PSADTPassedThrough' } default { $parameter.DefaultValue } }))
                }
                $handle = [PSADT.ProcessManagement.ProcessManager]::LaunchAsync($constructor.Invoke($values.ToArray()))
                $handle.Task.GetAwaiter().GetResult().ExitCode
                """;

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync(body).ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal("0", result.Value);
            Assert.Contains("PSADTPassedThrough", result.StandardOutput, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a launch through the shell runs to completion and reports its exit code, which is
        /// what proves the process the shell was asked to hold suspended is released once it has been set up.
        /// </summary>
        /// <remarks>
        /// The shell is used for a console application only when a window is not asked to be suppressed, so
        /// the window is hidden through the style instead. The launch is given a timeout rather than an
        /// open-ended wait, so a process left suspended fails the test rather than hanging it.
        /// </remarks>
        /// <param name="exitCode">The code for the process to exit with.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(0)]
        [InlineData(7)]
        public async Task LaunchAsync_ShellExecute_ReportsTheExitCodeAsync(int exitCode)
        {
            // Arrange
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", $"exit {exitCode.ToString(CultureInfo.InvariantCulture)}"], useShellExecute: true, windowStyle: ProcessWindowStyle.Hidden, cancellationToken: timeout.Token);

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).ConfigureAwait(true);

            // Assert
            Assert.Equal(exitCode, result.ExitCode);
        }

        /// <summary>
        /// Verifies that the working directory, arguments and verb all reach the shell, from a caller already
        /// on a single-threaded apartment, which is where the module calls from.
        /// </summary>
        /// <remarks>
        /// Output cannot be captured through the shell, so the process creates a file instead, by a relative
        /// name, so that the file turning up in the directory is itself the proof.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The launch is started by this test, on the apartment it hops onto to do so.")]
        [Fact]
        public async Task LaunchAsync_ShellExecute_StartsInTheWorkingDirectoryItWasGivenAsync()
        {
            // Arrange
            using TempDirectory temp = new();
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "cd > cwd.txt"], temp.FullName, useShellExecute: true, verb: "open", windowStyle: ProcessWindowStyle.Hidden, cancellationToken: timeout.Token);

            // Act
            ProcessHandle? handle = null;
            StaThread.Run(() => handle = ProcessManager.LaunchAsync(launchInfo));
            Assert.NotNull(handle);
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert
            Assert.Equal(0, result.ExitCode);
            Assert.True(File.Exists(Path.Join(temp.FullName, "cwd.txt")), "The process did not run in the directory it was given.");
        }

        /// <summary>
        /// Verifies that a process launched through the shell is in its job before it can start anything, so
        /// a child it starts straight away is killed with it rather than escaping.
        /// </summary>
        /// <remarks>
        /// The interpreter starts a ping that would run for two minutes, and cancelling the launch has to end
        /// the ping as well. The job is private to the handle, so membership is checked against any job at
        /// all; that says something only when this host is outside every job, which is the usual case.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_ShellExecute_KillsChildProcessesWithTheParentAsync()
        {
            // Arrange
            using CancellationTokenSource cancellation = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "ping -n 120 127.0.0.1"], useShellExecute: true, killChildProcessesWithParent: true, windowStyle: ProcessWindowStyle.Hidden, cancellationToken: cancellation.Token);

            // Act
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            using Process ping = await FindChildAsync(handle.Process.Id, "PING").ConfigureAwait(true);
            try
            {
                using Process host = Process.GetCurrentProcess();
                _ = NativeMethods.IsProcessInJob(host.SafeHandle, out BOOL hostInJob);
                _ = NativeMethods.IsProcessInJob(ping.SafeHandle, out BOOL pingInJob);
                await cancellation.CancelAsync().ConfigureAwait(true);
                using ProcessResult result = await handle.Task.ConfigureAwait(true);

                // Assert
                Assert.Equal(ProcessManager.TimeoutExitCode, result.ExitCode);
                Assert.True(hostInJob || pingInJob, "The ping was outside every job, so the launch's job did not contain it.");
                Assert.True(ping.WaitForExit(10000), "The ping outlived the launch it belonged to, so the launch's job did not contain it.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that the priority class reaches a process launched directly, which is created with it.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_AppliesThePriorityClassAsync()
        {
            // Arrange: the interpreter runs long enough to be looked at, and its ping goes with it
            using CancellationTokenSource cancellation = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "ping -n 120 127.0.0.1"], createNoWindow: true, killChildProcessesWithParent: true, priorityClass: ProcessPriorityClass.BelowNormal, cancellationToken: cancellation.Token);

            // Act
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            using Process ping = await FindChildAsync(handle.Process.Id, "PING").ConfigureAwait(true);
            try
            {
                try
                {
                    // Assert
                    Assert.Equal(ProcessPriorityClass.BelowNormal, handle.Process.PriorityClass);
                }
                finally
                {
                    await cancellation.CancelAsync().ConfigureAwait(true);
                    (await handle.Task.ConfigureAwait(true)).Dispose();
                }
                Assert.True(ping.WaitForExit(10_000), "The ping outlived the cancelled launch.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that the priority class reaches a process launched through the shell, which is applied
        /// after the launch rather than through the shell itself.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_ShellExecute_AppliesThePriorityClassAsync()
        {
            // Arrange: the interpreter runs long enough to be looked at, and its ping goes with it
            using CancellationTokenSource cancellation = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "ping -n 120 127.0.0.1"], useShellExecute: true, killChildProcessesWithParent: true, windowStyle: ProcessWindowStyle.Hidden, priorityClass: ProcessPriorityClass.BelowNormal, cancellationToken: cancellation.Token);

            // Act
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            using Process ping = await FindChildAsync(handle.Process.Id, "PING").ConfigureAwait(true);
            try
            {
                try
                {
                    // Assert
                    Assert.Equal(ProcessPriorityClass.BelowNormal, handle.Process.PriorityClass);
                }
                finally
                {
                    await cancellation.CancelAsync().ConfigureAwait(true);
                    (await handle.Task.ConfigureAwait(true)).Dispose();
                }
                Assert.True(ping.WaitForExit(10_000), "The ping outlived the cancelled launch.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a path to something that is not there fails at the launch through the shell as
        /// well, rather than producing a handle to a process that does not exist.
        /// </summary>
        [Fact]
        public void LaunchAsync_ShellExecute_FailsForAFileThatIsNotThere()
        {
            // Arrange
            ProcessLaunchInfo launchInfo = new(Path.Join(Environment.SystemDirectory, "PSADTNoSuchExecutable.exe"), useShellExecute: true, windowStyle: ProcessWindowStyle.Hidden);

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(() => ProcessManager.LaunchAsync(launchInfo));
        }

        /// <summary>
        /// Verifies that a hidden console program given a verb goes to the shell, which knows verbs, rather than to a
        /// direct launch that would ignore it.
        /// </summary>
        [Fact]
        public void LaunchAsync_ShellExecute_HandsAVerbToTheShellForAHiddenConsoleProgram()
        {
            // Arrange: a verb nothing registers and the shell refuses
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 3"], useShellExecute: true, verb: "PSADTNoSuchVerb", createNoWindow: true);

            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(() => ProcessManager.LaunchAsync(launchInfo));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_NO_ASSOCIATION, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a process the shell creates to bypass image file execution options runs to completion,
        /// which needs the debugger the flag attaches to be detached on the thread that made the call.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task LaunchAsync_ShellExecute_RunsAProcessCreatedToBypassImageFileExecutionOptionsAsync()
        {
            // Arrange
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 7"], bypassIfeo: true, useShellExecute: true, windowStyle: ProcessWindowStyle.Hidden, cancellationToken: timeout.Token);

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).ConfigureAwait(true);

            // Assert
            Assert.Equal(7, result.ExitCode);
        }

        /// <summary>
        /// Verifies that a launch which bypassed image file execution options leaves no debug object behind on the
        /// thread that created the process, since CreateProcess parks one there that would otherwise outlive the
        /// launch and hold on to anything that could not be detached from it.
        /// </summary>
        /// <param name="useShellExecute">Whether to launch through the shell.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The launch is started by this test, on the apartment it hops onto to do so.")]
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LaunchAsync_LeavesNoDebugObjectBehindAfterBypassingImageFileExecutionOptionsAsync(bool useShellExecute)
        {
            // Arrange: the object is per thread, so the launch and the check share one
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 7"], bypassIfeo: true, useShellExecute: useShellExecute, createNoWindow: !useShellExecute, windowStyle: ProcessWindowStyle.Hidden, cancellationToken: timeout.Token);
            ProcessHandle? handle = null;
            HANDLE debugObject = default;

            // Act
            StaThread.Run(() =>
            {
                handle = ProcessManager.LaunchAsync(launchInfo);
                debugObject = NativeMethods.DbgUiGetThreadDebugObject();
            });
            Assert.NotNull(handle);
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert
            Assert.True(debugObject.IsNull, "The launch left its debug object on the creating thread.");
            Assert.Equal(7, result.ExitCode);
        }

        /// <summary>
        /// Verifies that a bypass launch on a thread that was already debugging leaves that thread's debug object in
        /// place, since CreateProcess attaches the process to the object the thread already has, and closing it
        /// would end everything else attached to it.
        /// </summary>
        /// <param name="useShellExecute">Whether to launch through the shell.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The launch is started by this test, on the apartment it hops onto to do so.")]
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LaunchAsync_LeavesAnExistingDebugObjectAloneAfterBypassingImageFileExecutionOptionsAsync(bool useShellExecute)
        {
            // Arrange: the object is per thread, so the thread gets one of its own before the launch and the check share it
            [DllImport("ntdll.dll", SetLastError = false, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DbgUiConnectToDbg();
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 7"], bypassIfeo: true, useShellExecute: useShellExecute, createNoWindow: !useShellExecute, windowStyle: ProcessWindowStyle.Hidden, cancellationToken: timeout.Token);
            ProcessHandle? handle = null;
            HANDLE before = default, after = default;

            // Act
            StaThread.Run(() =>
            {
                _ = DbgUiConnectToDbg();
                before = NativeMethods.DbgUiGetThreadDebugObject();
                try
                {
                    handle = ProcessManager.LaunchAsync(launchInfo);
                    after = NativeMethods.DbgUiGetThreadDebugObject();
                }
                finally
                {
                    // The process was detached by the launch, so closing the object ends nothing that should still run.
                    NativeMethods.DbgUiSetThreadDebugObject(HANDLE.Null);
                    using SafeFileHandle debugObject = new(before, ownsHandle: true);
                }
            });
            Assert.NotNull(handle);
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert
            Assert.False(before.IsNull, "The thread was not given a debug object to begin with.");
            Assert.Equal(before, after);
            Assert.Equal(7, result.ExitCode);
        }

        /// <summary>
        /// Verifies that bypassing image file execution options is refused for a launch the shell would perform
        /// through DDE, since the shell waits on that inside the call and a debugged process could never answer.
        /// </summary>
        /// <remarks>
        /// The launch is only attempted once the detector has agreed the target is a DDE launch. The document's type
        /// is the test's own, whose command does nothing but exit.
        /// </remarks>
        [Fact]
        public void LaunchAsync_ShellExecute_RefusesToBypassImageFileExecutionOptionsForADdeLaunch()
        {
            // Arrange
            using DdeFileType type = new();
            using TempDirectory temp = new();
            string document = temp.WriteFile($"document{type.Extension}", string.Empty);
            ProcessLaunchInfo launchInfo = new(document, bypassIfeo: true, useShellExecute: true, windowStyle: ProcessWindowStyle.Hidden);
            Assert.True(HasDdeCommand(launchInfo), "The document is not taken for a DDE launch, so launching it would not be refused.");

            // Act & Assert
            _ = Assert.Throws<NotSupportedException>(() => ProcessManager.LaunchAsync(launchInfo));
        }

        /// <summary>
        /// Verifies that a launch with another account's token from inside a job is allowed only where the job lets its processes
        /// break away, and is otherwise refused for the privilege that would force the breakaway or, where that is held, for the job.
        /// </summary>
        /// <remarks>The check reads the job of the process making it, and a test host is never put in one, so it is made in a 32-bit
        /// Windows PowerShell that puts itself in a job first. Only the net472 host can hand that its build.</remarks>
        /// <param name="limitFlags">The job's limit flags.</param>
        /// <param name="holdsTcbPrivilege">Whether the caller is taken to hold SeTcbPrivilege.</param>
        /// <param name="expected">The status the check gives.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell and C# source, which parse either line ending.")]
        [Theory(Skip = "Requires the net472 host, whose build Windows PowerShell can load.", SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        [InlineData(0x0000u, false, "SeTcbPrivilege")]
        [InlineData(0x0000u, true, "JobBreakawayNotPermitted")]
        [InlineData(0x0800u, false, "OK")]
        [InlineData(0x1000u, false, "OK")]
        public async Task CanCreateProcessUsingToken_LetsAnotherAccountsTokenOutOfAJobOnlyWhereItAllowsBreakawayAsync(uint limitFlags, bool holdsTcbPrivilege, string expected)
        {
            // Arrange: a job of its own with the flags given, then the check for a token not its own
            string privileges = holdsTcbPrivilege ? "[PSADT.Interop.SE_PRIVILEGE]::SeTcbPrivilege" : string.Empty;
            string body = $$"""
                Add-Type -TypeDefinition @'
                using System;
                using System.ComponentModel;
                using System.Runtime.InteropServices;
                public static class PsadtJobProbe
                {
                    [StructLayout(LayoutKind.Sequential)]
                    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
                    {
                        public long PerProcessUserTimeLimit;
                        public long PerJobUserTimeLimit;
                        public uint LimitFlags;
                        public UIntPtr MinimumWorkingSetSize;
                        public UIntPtr MaximumWorkingSetSize;
                        public uint ActiveProcessLimit;
                        public UIntPtr Affinity;
                        public uint PriorityClass;
                        public uint SchedulingClass;
                    }
                    [StructLayout(LayoutKind.Sequential)]
                    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                    {
                        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
                        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
                        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
                    }
                    [DllImport("kernel32.dll", SetLastError = true)]
                    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, IntPtr lpName);
                    [DllImport("kernel32.dll", SetLastError = true)]
                    private static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInformationClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInformation, int cbJobObjectInformationLength);
                    [DllImport("kernel32.dll", SetLastError = true)]
                    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);
                    [DllImport("kernel32.dll")]
                    private static extern IntPtr GetCurrentProcess();
                    public static void Enter(uint limitFlags)
                    {
                        IntPtr job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
                        if (job == IntPtr.Zero)
                        {
                            throw new Win32Exception();
                        }
                        JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                        info.BasicLimitInformation.LimitFlags = limitFlags;
                        if (!SetInformationJobObject(job, 9, ref info, Marshal.SizeOf(info)))
                        {
                            throw new Win32Exception();
                        }
                        if (!AssignProcessToJobObject(job, GetCurrentProcess()))
                        {
                            throw new Win32Exception();
                        }
                    }
                }
                '@
                [PsadtJobProbe]::Enter({{limitFlags.ToString(CultureInfo.InvariantCulture)}})
                $api = [PSADT.ProcessManagement.ProcessManager].GetNestedType('CreateProcessApi', [System.Reflection.BindingFlags]::NonPublic)
                $check = $api.GetMethod('CanCreateProcessUsingToken', [System.Reflection.BindingFlags]'NonPublic, Static')
                $privileges = [System.Collections.ObjectModel.ReadOnlyCollection[PSADT.Interop.SE_PRIVILEGE]]::new([PSADT.Interop.SE_PRIVILEGE[]]@({{privileges}}))
                $check.Invoke($null, @($false, $privileges)).ToString()
                """;

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync(body).ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(expected, result.Value);
        }

        /// <summary>
        /// Verifies that a launch is not taken for a DDE conversation where nothing is registered for it:
        /// an executable, under the default verb and another; something with no extension at all; and an
        /// extension and a protocol that exist nowhere.
        /// </summary>
        /// <param name="filePath">The file or protocol to launch.</param>
        /// <param name="verb">The verb to launch it with, or null for the default.</param>
        [Theory]
        [InlineData("cmd.exe", null)]
        [InlineData("cmd.exe", "runas")]
        [InlineData("cmd", null)]
        [InlineData("file.psadt-nosuch", "open")]
        [InlineData("psadt-nosuch:launch", null)]
        public void HasDdeCommand_IsFalseWhereNothingIsRegistered(string filePath, string? verb)
        {
            Assert.False(HasDdeCommand(new(filePath, useShellExecute: true, verb: verb)));
        }

        /// <summary>
        /// Verifies that a launch the shell would carry out through a DDE conversation is recognised as one,
        /// since that is the launch that must not be held suspended.
        /// </summary>
        [Fact(Skip = "Requires a DDE association to be registered.", SkipUnless = nameof(TestEnvironment.HasDdeAssociation), SkipType = typeof(TestEnvironment))]
        public void HasDdeCommand_IsTrueForARegisteredAssociation()
        {
            // Arrange
            string? target = TestEnvironment.DdeLaunchTarget;
            Assert.NotNull(target);

            // Act & Assert
            Assert.True(HasDdeCommand(new(target, useShellExecute: true)));
        }

        /// <summary>
        /// Verifies that the copy of an environment made for a client keeps every variable but those that have .NET load code
        /// into it, matched by prefix without regard to case.
        /// </summary>
        [Fact]
        public void RemoveClrLoaderVariables_KeepsEverythingButTheLoaderVariables()
        {
            // Arrange: a block as CreateEnvironmentBlock builds one, with a drive's directory and a lookalike that stays
            char[] block = "PATH=C:\\Windows\0COR_ENABLE_PROFILING=1\0cor_profiler={00000000-0000-0000-0000-000000000000}\0COMPlus_ReadyToRun=0\0APPDOMAIN_MANAGER_TYPE=Manager\0CORECLR_PROFILER_PATH=C:\\p.dll\0DOTNET_STARTUP_HOOKS=C:\\h.dll\0=C:=C:\\\0CORPORATE=kept\0\0".ToCharArray();
            using SafePinnedGCHandle pinned = SafePinnedGCHandle.Alloc(block);
            using SafeEnvironmentBlockHandle environment = new(pinned.DangerousGetHandle(), ownsHandle: false);

            // Act
            string copy = new(RemoveClrLoaderVariables(environment));

            // Assert: the strings up to the empty one that ends the copy
            Assert.Equal(["PATH=C:\\Windows", "=C:=C:\\", "CORPORATE=kept"], copy[..copy.IndexOf("\0\0", StringComparison.Ordinal)].Split('\0'));
        }

        /// <summary>
        /// Verifies that a launch with no verb is judged under the type's default verb, as the shell picks it, and
        /// not under open: a type whose default verb is the one with DDE is a DDE launch, and the same type under
        /// its open verb is not.
        /// </summary>
        [Fact]
        public void HasDdeCommand_UsesTheDefaultVerbWhenNoneIsGiven()
        {
            // Arrange
            using DdeFileType type = new(verb: "edit");
            string document = $"document{type.Extension}";

            // Act & Assert
            Assert.True(HasDdeCommand(new(document, useShellExecute: true)));
            Assert.False(HasDdeCommand(new(document, useShellExecute: true, verb: "open")));
        }

        /// <summary>
        /// Verifies that a shortcut is judged by what it points at, since the shell launches its target, so a
        /// shortcut to a DDE document is a DDE launch and one to an executable is not.
        /// </summary>
        [Fact]
        public void HasDdeCommand_FollowsAShortcutToItsTarget()
        {
            // Arrange
            using DdeFileType type = new();
            using TempDirectory temp = new();
            string documentShortcut = SaveShortcut(temp.GetPath("document.lnk"), temp.WriteFile($"document{type.Extension}", string.Empty));
            string executableShortcut = SaveShortcut(temp.GetPath("executable.lnk"), CommandInterpreter);

            // Act & Assert
            Assert.True(HasDdeCommand(new(documentShortcut, useShellExecute: true)));
            Assert.False(HasDdeCommand(new(executableShortcut, useShellExecute: true)));
        }

        /// <summary>
        /// Verifies that a shortcut given by a relative name is looked for in the launch's working directory, as the
        /// shell does, and not in this process's current directory.
        /// </summary>
        [Fact]
        public void HasDdeCommand_FindsARelativeShortcutInTheWorkingDirectory()
        {
            // Arrange
            using DdeFileType type = new();
            using TempDirectory temp = new();
            _ = SaveShortcut(temp.GetPath("document.lnk"), temp.WriteFile($"document{type.Extension}", string.Empty));

            // Act & Assert
            Assert.True(HasDdeCommand(new("document.lnk", workingDirectory: temp.FullName, useShellExecute: true)));
            Assert.False(HasDdeCommand(new("document.lnk", useShellExecute: true)));
        }

        /// <summary>
        /// Saves a shortcut to a target.
        /// </summary>
        /// <param name="path">Where to save the shortcut.</param>
        /// <param name="target">What it points at.</param>
        /// <returns>The shortcut's path.</returns>
        private static string SaveShortcut(string path, string target)
        {
            using ShellLinkFile shortcut = ShellLinkFile.Create(target);
            shortcut.Save(path);
            return path;
        }

        /// <summary>
        /// Copies an environment block through the launcher's own filter, which stays private rather than being widened for the
        /// tests.
        /// </summary>
        /// <param name="environment">The block to copy.</param>
        /// <returns>The copy.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the filter cannot be found or does not return a copy.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The filter is deliberately private, so the tests reach it by reflection rather than widening it.")]
        private static char[] RemoveClrLoaderVariables(SafeEnvironmentBlockHandle environment)
        {
            Type api = typeof(ProcessManager).GetNestedType("CreateProcessApi", BindingFlags.NonPublic) ?? throw new InvalidOperationException("The CreateProcessApi type was not found.");
            MethodInfo filter = api.GetMethod("RemoveClrLoaderVariables", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new InvalidOperationException("The RemoveClrLoaderVariables method was not found.");
            return filter.Invoke(null, [environment]) as char[] ?? throw new InvalidOperationException("The RemoveClrLoaderVariables method did not return a copy.");
        }

        /// <summary>
        /// Asks the launcher's own DDE detector, which stays private rather than being widened for the tests.
        /// </summary>
        /// <param name="launchInfo">The launch to inspect.</param>
        /// <returns><see langword="true"/> if the shell would perform the launch through DDE; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the detector cannot be found or does not return a boolean.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The detector is deliberately private, so the tests reach it by reflection rather than widening it.")]
        private static bool HasDdeCommand(ProcessLaunchInfo launchInfo)
        {
            Type api = typeof(ProcessManager).GetNestedType("ShellExecuteExApi", BindingFlags.NonPublic) ?? throw new InvalidOperationException("The ShellExecuteExApi type was not found.");
            MethodInfo detector = api.GetMethod("HasDdeCommand", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new InvalidOperationException("The HasDdeCommand method was not found.");
            return detector.Invoke(null, [launchInfo]) is bool result ? result : throw new InvalidOperationException("The HasDdeCommand method did not return a boolean.");
        }

        /// <summary>
        /// Builds a windowed program that writes back the first line of its input, into the given directory.
        /// </summary>
        /// <remarks>Built by .NET Framework's own compiler, which either test host can run.</remarks>
        /// <param name="directory">The directory to build it in.</param>
        /// <returns>The path of the built program.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the compiler doesn't start.</exception>
        private static string BuildWindowedEcho(TempDirectory directory)
        {
            string source = directory.WriteFile("Echo.cs", "class Echo { static void Main() { System.Console.Out.WriteLine(System.Console.In.ReadLine()); } }");
            string output = directory.GetPath("Echo.exe");
            string compiler = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            using Process csc = Process.Start(new ProcessStartInfo(compiler, $"/nologo /target:winexe \"/out:{output}\" \"{source}\"") { UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("The compiler did not start.");
            Assert.True(csc.WaitForExit(60_000), "The compiler was still running after a minute.");
            Assert.Equal(0, csc.ExitCode);
            return output;
        }

        /// <summary>
        /// Waits for a process to start a child of the given name, which one held suspended by its launch can
        /// only do once it has been released.
        /// </summary>
        /// <param name="parentId">The identifier of the process expected to start the child.</param>
        /// <param name="name">The child's process name.</param>
        /// <returns>The child, which the caller disposes.</returns>
        private static async Task<Process> FindChildAsync(int parentId, string name)
        {
            // A gone or unopenable candidate is not the child sought.
            static bool IsChildOf(Process candidate, int parentId)
            {
                try
                {
                    using ValueProcess? parent = ProcessUtilities.GetParentProcess((uint)candidate.Id);
                    return parent?.Id == parentId;
                }
                catch (ArgumentException)
                {
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            while (true)
            {
                Process[] candidates = Process.GetProcessesByName(name);
                Process? child = Array.Find(candidates, candidate => IsChildOf(candidate, parentId));
                foreach (Process candidate in candidates.Where(candidate => candidate != child))
                {
                    using (candidate)
                    {
                        // CodeQL prefers using statements.
                    }
                }
                if (child is not null)
                {
                    return child;
                }
                Assert.True(stopwatch.Elapsed < LaunchTimeout, $"Process {parentId.ToString(CultureInfo.InvariantCulture)} did not start a {name} process.");
                await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Runs a single command through the interpreter with its output captured.
        /// </summary>
        /// <param name="command">The command for the interpreter to run.</param>
        /// <returns>What the process did.</returns>
        private static async Task<ProcessResult> RunAsync(string command)
        {
            using CancellationTokenSource timeout = new(LaunchTimeout);
            return await LaunchAsync(new(CommandInterpreter, ["/c", command], createNoWindow: true, cancellationToken: timeout.Token)).ConfigureAwait(true);
        }

        /// <summary>
        /// Launches a process and waits for it, failing the test rather than returning nothing if it
        /// could not be started at all.
        /// </summary>
        /// <param name="launchInfo">What to launch.</param>
        /// <returns>What the process did.</returns>
        private static Task<ProcessResult> LaunchAsync(ProcessLaunchInfo launchInfo)
        {
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            return handle.Task;
        }

        /// <summary>
        /// The command interpreter, which every Windows installation has and which can be made to produce
        /// a known exit code and known output without anything being installed to do it.
        /// </summary>
        private static readonly string CommandInterpreter = Path.Join(Environment.SystemDirectory, "cmd.exe");

        /// <summary>
        /// How long a launch through the shell is given before it is cancelled, which ends a process that was
        /// never released as a failure rather than a hang.
        /// </summary>
        private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(60);
    }
}
