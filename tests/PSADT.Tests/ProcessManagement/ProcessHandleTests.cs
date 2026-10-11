using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests the handle a launch hands back.
    /// </summary>
    /// <remarks>
    /// This is what a caller holds between starting a process and finding out what it did, so what
    /// matters is that it describes the launch it came from and that every way of waiting on it arrives
    /// at the same answer. It is awaitable directly as well as through the task it wraps, and a caller
    /// may reasonably use either.
    /// <para>
    /// The subject is the command interpreter exiting immediately, in the caller's own account and with
    /// no window, so nothing is left behind. The timeout tests are the exceptions: one cancels a ping,
    /// which ends it, and the other debugs its process to hold it on its way out until the launch has
    /// timed out, as nothing else makes a process end just before a timeout.
    /// </para>
    /// </remarks>
    public sealed class ProcessHandleTests
    {
        /// <summary>
        /// Verifies that the handle describes the launch it came from, so a caller holding one can say
        /// what it started without having kept the request.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ProcessHandle_DescribesTheLaunchAsync()
        {
            // Arrange
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true);

            // Act
            ProcessHandle handle = LaunchAsync(launchInfo);
            try
            {
                // Assert
                Assert.Same(launchInfo, handle.LaunchInfo);
                Assert.False(string.IsNullOrWhiteSpace(handle.CommandLine));
                Assert.Contains("cmd.exe", handle.CommandLine, StringComparison.OrdinalIgnoreCase);
                Assert.True(handle.Process.Id > 0);
            }
            finally
            {
                (await handle.Task.ConfigureAwait(true)).Dispose();
            }
        }

        /// <summary>
        /// Verifies that the command line reported is the one the launch was assembled into, so a log
        /// records what actually ran rather than what was asked for.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task CommandLine_IsTheAssembledCommandLineAsync()
        {
            // Arrange
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true);

            // Act
            ProcessHandle handle = LaunchAsync(launchInfo);
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert: the handle and the result agree, and both agree with the request
            Assert.Equal(launchInfo.MakeCommandLine(), handle.CommandLine, StringComparer.Ordinal);
            Assert.Equal(handle.CommandLine, result.CommandLine, StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that awaiting the handle directly gives the same result as awaiting the task it
        /// wraps, since the two are interchangeable to a caller.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task GetAwaiter_GivesTheSameResultAsTheTaskAsync()
        {
            // Arrange
            ProcessHandle handle = LaunchAsync(new(CommandInterpreter, ["/c", "exit 7"], createNoWindow: true));

            // Act
            using ProcessResult awaited = await handle.ConfigureAwait(true);

            // Assert: the same object, not merely an equal one
            Assert.Same(await handle.Task.ConfigureAwait(true), awaited);
            Assert.Equal(7, awaited.ExitCode);
        }

        /// <summary>
        /// Verifies that the handle reports itself as finished once the process has been waited for, and
        /// as neither failed nor cancelled.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Status_ReportsCompletionOnceTheProcessHasBeenWaitedForAsync()
        {
            // Arrange
            ProcessHandle handle = LaunchAsync(new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true));

            // Act
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert
            Assert.True(handle.IsCompleted);
            Assert.False(handle.IsFaulted);
            Assert.False(handle.IsCanceled);
            Assert.Equal(TaskStatus.RanToCompletion, handle.Status);
        }

        /// <summary>
        /// Verifies that the result carries back the launch it came from, so a caller that kept only the
        /// result can still say what produced it.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Task_ResultCarriesBackTheLaunchAsync()
        {
            // Arrange
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true);

            // Act
            using ProcessResult result = await LaunchAsync(launchInfo).Task.ConfigureAwait(true);

            // Assert
            Assert.Same(launchInfo, result.LaunchInfo);
            Assert.NotNull(result.Process);
        }

        /// <summary>
        /// Verifies that a launch with no job object ends a process that times out with the exit code for a timeout,
        /// so the exit code reported is the one the process ended with.
        /// </summary>
        /// <remarks>Only a launch asked to account for child processes has a job object, so none is asked for here,
        /// and the ping is launched directly so that ending it ends everything the launch started.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Task_EndsAProcessThatTimesOutWithTheTimeoutExitCodeAsync()
        {
            // Arrange: a ping that would run for two minutes, and a handle of the test's own to it
            using CancellationTokenSource cancellation = new();
            ProcessHandle handle = LaunchAsync(new(Path.Join(Environment.SystemDirectory, "PING.EXE"), ["-n", "120", "127.0.0.1"], createNoWindow: true, cancellationToken: cancellation.Token));
            using SafeProcessHandle ping = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE, bInheritHandle: false, (uint)handle.Process.Id);
            try
            {
                // Act
                await cancellation.CancelAsync().ConfigureAwait(true);
                using ProcessResult result = await handle.Task.ConfigureAwait(true);

                // Assert: the ping ended with that exit code, rather than only being reported to have
                _ = NativeMethods.GetExitCodeProcess(ping, out uint exitCode);
                Assert.Equal(unchecked((uint)ProcessManager.TimeoutExitCode), exitCode);
                Assert.Equal(ProcessManager.TimeoutExitCode, result.ExitCode);
            }
            finally
            {
                // Not checked, as one the launch has ended refuses to be ended again.
                _ = PInvoke.TerminateProcess(ping, 1);
            }
        }

        /// <summary>
        /// Verifies that a process that ended by itself just as its launch timed out is reported with the exit code it
        /// ended with, since the timeout was not what ended it.
        /// </summary>
        /// <remarks>The process is this thread's debuggee, so everything up to letting it go is done before the first
        /// await, on the thread the test starts on.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0042:Do not use blocking calls in an async method", Justification = "The launch must have timed out before the process is let go, which only cancelling synchronously guarantees.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S6966:Awaitable method should be used", Justification = "The launch must have timed out before the process is let go, which only cancelling synchronously guarantees.")]
        [Fact]
        public async Task Task_ReportsTheExitCodeOfAProcessThatEndedAsItTimedOutAsync()
        {
            // Arrange: a launch waiting on a process that is still running, held as it starts
            using CancellationTokenSource cancellation = new();
            ProcessHandle handle;
            using (ExitingProcess subject = ExitingProcess.StartRunning())
            {
                ProcessLaunchInfo launchInfo = new(ExitingProcess.ImagePath, cancellationToken: cancellation.Token);
                SafeProcessHandle? hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE, bInheritHandle: false, subject.Id);
                try
                {
                    handle = new(launchInfo, hProcess, subject.Id, launchInfo.MakeCommandLine(), static () => { });
                    hProcess = null;
                }
                finally
                {
                    hProcess?.Dispose();
                }

                // Act: it ends by itself, unseen while it is held, and the launch times out before it is let go
                subject.End(7);
                cancellation.Cancel();
            }
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert
            Assert.Equal(7, result.ExitCode);
        }

        /// <summary>
        /// Launches a process, failing the test rather than returning nothing if it could not be started.
        /// </summary>
        /// <param name="launchInfo">What to launch.</param>
        /// <returns>The handle to it.</returns>
        private static ProcessHandle LaunchAsync(ProcessLaunchInfo launchInfo)
        {
            ProcessHandle? handle = ProcessManager.LaunchAsync(launchInfo);
            Assert.NotNull(handle);
            return handle;
        }

        /// <summary>
        /// The command interpreter, which every Windows installation has and which can be made to exit
        /// with a known code without anything being installed to do it.
        /// </summary>
        private static readonly string CommandInterpreter = Path.Join(Environment.SystemDirectory, "cmd.exe");
    }
}
