using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PSADT.ProcessManagement;
using Xunit;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// Runs the client executable and collects what it exited with and wrote.
    /// </summary>
    /// <remarks>
    /// The exit code is the contract the PowerShell module reads through
    /// <c language="powershell">Invoke-ADTClientServerOperation</c>, so it is what these tests assert on. Reaching it means
    /// running the real executable: <c language="csharp">Main</c> cannot be called in process, because it answers an
    /// empty argument list with a modal dialog and answers a failure in a launcher with
    /// <c language="csharp">Environment.FailFast</c>.
    /// <para>
    /// Every run is bounded and the process killed if it outstays that bound, so a switch that blocks
    /// on a dialog fails its own test rather than hanging the suite.
    /// </para>
    /// </remarks>
    internal static class ClientProcess
    {
        /// <summary>
        /// How long a client is given before it is killed.
        /// </summary>
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Runs the client with the given arguments and waits for it to exit.
        /// </summary>
        /// <param name="arguments">The arguments to pass.</param>
        /// <returns>What the client exited with and wrote.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client is absent or could not be started.</exception>
        /// <exception cref="TimeoutException">Thrown if the client did not exit within the time allowed.</exception>
        public static Task<ClientResult> RunAsync(params string[] arguments)
        {
            return TestEnvironment.ClientExecutable is not FileInfo executable
                ? throw new InvalidOperationException("The client executable was not found beside the test assembly.")
                : RunAsync(executable, arguments);
        }

        /// <summary>
        /// Runs the given copy of the client with the given arguments and waits for it to exit.
        /// </summary>
        /// <param name="executable">The client to run.</param>
        /// <param name="arguments">The arguments to pass.</param>
        /// <returns>What the client exited with and wrote.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client could not be started.</exception>
        /// <exception cref="TimeoutException">Thrown if the client did not exit within the time allowed.</exception>
        public static Task<ClientResult> RunAsync(FileInfo executable, params string[] arguments)
        {
            return RunCommandLineAsync(executable, Quote(arguments));
        }

        /// <summary>
        /// Runs the client with its arguments exactly as written, and waits for it to exit.
        /// </summary>
        /// <remarks>Stands in for Windows starting a block's debugger, which appends its creator's command line as it stands.</remarks>
        /// <param name="arguments">The arguments, as they follow the client's path on its command line.</param>
        /// <returns>What the client exited with and wrote.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client is absent or could not be started.</exception>
        /// <exception cref="TimeoutException">Thrown if the client did not exit within the time allowed.</exception>
        public static Task<ClientResult> RunWithCommandLineAsync(string arguments)
        {
            return TestEnvironment.ClientExecutable is not FileInfo executable
                ? throw new InvalidOperationException("The client executable was not found beside the test assembly.")
                : RunCommandLineAsync(executable, arguments);
        }

        /// <summary>
        /// Runs the client with the given arguments and standard input, and waits for it to exit.
        /// </summary>
        /// <param name="standardInput">The text to write to the client's standard input, which is closed after it.</param>
        /// <param name="arguments">The arguments to pass.</param>
        /// <returns>What the client exited with and wrote.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client is absent or could not be started.</exception>
        /// <exception cref="TimeoutException">Thrown if the client did not exit within the time allowed.</exception>
        public static Task<ClientResult> RunWithStandardInputAsync(string standardInput, params string[] arguments)
        {
            return TestEnvironment.ClientExecutable is not FileInfo executable
                ? throw new InvalidOperationException("The client executable was not found beside the test assembly.")
                : RunWithStandardInputAsync(executable, standardInput, arguments);
        }

        /// <summary>
        /// Runs the given copy of the client with the given arguments and standard input, and waits for it to exit.
        /// </summary>
        /// <remarks>
        /// Started through the toolkit's own launcher, as the module starts a client it hands arguments to. That writes
        /// standard input exactly, where .NET Framework's <c language="csharp">Process</c> puts a byte order mark ahead of it
        /// under a UTF-8 console code page. The launcher ends a client still running once the time allowed is up.
        /// </remarks>
        /// <param name="executable">The client to run.</param>
        /// <param name="standardInput">The text to write to the client's standard input, which is closed after it.</param>
        /// <param name="arguments">The arguments to pass.</param>
        /// <returns>What the client exited with and wrote.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client could not be started.</exception>
        /// <exception cref="TimeoutException">Thrown if the client did not exit within the time allowed.</exception>
        public static async Task<ClientResult> RunWithStandardInputAsync(FileInfo executable, string standardInput, params string[] arguments)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(Timeout);
            ProcessLaunchInfo launchInfo = new(executable.FullName, arguments, workingDirectory: null, runAsActiveUser: null, inheritEnvironmentVariables: false, expandEnvironmentVariables: false, denyUserTermination: false, elevatedTokenType: null, standardInput: [standardInput], useShellExecute: false, verb: null, createNoWindow: true, waitForChildProcesses: false, killChildProcessesWithParent: false, streamEncoding: null, windowStyle: null, priorityClass: null, cancellationToken: timeout.Token, noTerminateOnTimeout: false);
            using ProcessResult result = await (ProcessManager.LaunchAsync(launchInfo) ?? throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Failed to start [{executable.FullName}]."))).ConfigureAwait(false);
            return result.ExitCode == ProcessManager.TimeoutExitCode && timeout.IsCancellationRequested
                ? throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"The client did not exit within {Timeout.TotalSeconds} seconds. Arguments: [{Quote(arguments)}]."))
                : new(result.ExitCode, string.Join(Environment.NewLine, result.StdOut), string.Join(Environment.NewLine, result.StdErr));
        }

        /// <summary>
        /// Waits for a client the toolkit started to exit, ending it if it outstays the time allowed.
        /// </summary>
        /// <remarks>Ending the client completes its launch, so a client that never exits fails a test rather than hanging it.</remarks>
        /// <param name="client">The client, started by the caller.</param>
        /// <returns>What the client exited with and wrote.</returns>
        /// <exception cref="TimeoutException">Thrown if the client was ended for not exiting in time.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The client is started by the caller, which owns it.")]
        public static async Task<ProcessResult> WaitAsync(ProcessHandle client)
        {
            using CancellationTokenSource delay = new();
            if (await Task.WhenAny(client.Task, Task.Delay(Timeout, delay.Token)).ConfigureAwait(false) == client.Task)
            {
                await delay.CancelAsync().ConfigureAwait(false);
                return await client.Task.ConfigureAwait(false);
            }
            client.Process.Kill();
            (await client.Task.ConfigureAwait(false)).Dispose();
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"The client did not exit within {Timeout.TotalSeconds} seconds, so it was ended. Command line: [{client.CommandLine}]."));
        }

        /// <summary>
        /// Runs the given copy of the client with its arguments as written, and waits for it to exit.
        /// </summary>
        /// <param name="executable">The client to run.</param>
        /// <param name="arguments">The arguments, as they follow the client's path on its command line.</param>
        /// <returns>What the client exited with and wrote.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client could not be started.</exception>
        /// <exception cref="TimeoutException">Thrown if the client did not exit within the time allowed.</exception>
        private static async Task<ClientResult> RunCommandLineAsync(FileInfo executable, string arguments)
        {
            using Process process = Process.Start(new ProcessStartInfo(executable.FullName, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Failed to start [{executable.FullName}]."));

            // Both streams are drained before the wait so a client writing more than a pipe buffer
            // holds cannot block on a write nobody is reading.
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            Task<string> standardError = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            if (!await Task.Run(() => process.WaitForExit((int)Timeout.TotalMilliseconds), TestContext.Current.CancellationToken).ConfigureAwait(false))
            {
                TryKill(process);
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"The client did not exit within {Timeout.TotalSeconds} seconds. Arguments: [{arguments}]."));
            }
            return new(process.ExitCode, await standardOutput.ConfigureAwait(false), await standardError.ConfigureAwait(false));
        }

        /// <summary>
        /// Joins arguments into a command line, quoting any that contain whitespace.
        /// </summary>
        /// <remarks>
        /// .NET Framework has no <c language="csharp">ArgumentList</c>, so the command line is assembled here. Serialized
        /// arguments dictionaries are Base64 and the switches are single words, so nothing these tests
        /// pass contains a quote of its own to escape.
        /// </remarks>
        /// <param name="arguments">The arguments to join.</param>
        /// <returns>The assembled command line.</returns>
        private static string Quote(string[] arguments)
        {
            return string.Join(" ", (arguments ?? []).Select(static argument =>
                argument.Any(char.IsWhiteSpace) ? $"\"{argument}\"" : argument));
        }

        /// <summary>
        /// Kills a process that outstayed its bound, ignoring a race with its own exit.
        /// </summary>
        /// <param name="process">The process to kill.</param>
        private static void TryKill(Process process)
        {
            try
            {
                if (!process.WaitForExit(0))
                {
                    process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
                // The process exited between the check and the kill, which is the outcome wanted anyway.
            }
        }
    }
}
