using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32;
using Windows.Win32.Foundation;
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
    /// no window, so nothing is left behind. The timeout tests are the exceptions: one times out a ping,
    /// which ends it, two debug their process to hold it on its way out until the launch has timed out, as
    /// nothing else makes a process end just before a timeout, and two have the interpreter leave a waitfor
    /// holding its output, which each signals once done. The constructor's tests hand it a command
    /// interpreter created suspended, which never runs, or no process at all, and the lockdown's tests lock
    /// down a PING held suspended, or are handed an invalid handle.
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
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true, cancellationToken: timeout.Token);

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
        /// Verifies that a handle that fails to release its process leaves it to the launch, which ends a process it held
        /// through what it gave and then disposes of it, so neither may have been done here.
        /// </summary>
        [Fact]
        public void Constructor_LeavesTheProcessToTheLaunchWhenItFails()
        {
            // Arrange: a process held for the launch, and a resume that fails
            using SuspendedProcess subject = SuspendedProcess.Start(CommandInterpreter);
            using ValueProcess process = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter);
            InvalidOperationException failure = new("The process could not be resumed.");

            // Act
            InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => new ProcessHandle(launchInfo, process, launchInfo.MakeCommandLine(), () => throw failure));

            // Assert: the failure is the resume's own, the process is still held, and the launch can still end it
            Assert.Same(failure, thrown);
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(subject.Handle, 1000));
            process.Kill();
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
        }

        /// <summary>
        /// Verifies that a handle is refused a null process before it resumes anything, as it would otherwise release a process
        /// it has nothing to track.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void Constructor_RefusesANullProcess()
        {
            // Arrange
            ProcessLaunchInfo launchInfo = new(CommandInterpreter);
            bool resumed = false;

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => new ProcessHandle(launchInfo, null!, launchInfo.MakeCommandLine(), () => resumed = true));
            Assert.False(resumed);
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
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true, cancellationToken: timeout.Token);

            // Act
            ProcessHandle handle = LaunchAsync(launchInfo);
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert: the handle and the result agree, and both agree with the request
            Assert.Equal(launchInfo.MakeCommandLine(), handle.CommandLine, StringComparer.Ordinal);
            Assert.Equal(handle.CommandLine, result.CommandLine, StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that awaiting the handle gives the same result as awaiting the task it wraps, and that its
        /// awaiter is the task's own, since the two are interchangeable to a caller.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task GetAwaiter_GivesTheSameResultAsTheTaskAsync()
        {
            // Arrange
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessHandle handle = LaunchAsync(new(CommandInterpreter, ["/c", "exit 7"], createNoWindow: true, cancellationToken: timeout.Token));

            // Act
            using ProcessResult awaited = await handle.ConfigureAwait(true);

            // Assert: the same object, not merely an equal one
            Assert.Same(await handle.Task.ConfigureAwait(true), awaited);
            Assert.Equal(7, awaited.ExitCode);
            Assert.Equal(handle.Task.GetAwaiter(), handle.GetAwaiter());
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
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessHandle handle = LaunchAsync(new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true, cancellationToken: timeout.Token));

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
            using CancellationTokenSource timeout = new(LaunchTimeout);
            ProcessLaunchInfo launchInfo = new(CommandInterpreter, ["/c", "exit 0"], createNoWindow: true, cancellationToken: timeout.Token);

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
                // The result is ignored for a process the launch already ended.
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
                ValueProcess? process = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
                try
                {
                    handle = new(launchInfo, process, launchInfo.MakeCommandLine(), static () => { });
                    process = null;
                }
                finally
                {
                    process?.Dispose();
                }

                // Act: it ends unseen while held, and the launch times out first
                subject.End(7);
                cancellation.Cancel();
            }
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert
            Assert.Equal(7, result.ExitCode);
        }

        /// <summary>
        /// Verifies that a launch left running at its timeout gives up a process on its way out without faulting, whichever
        /// way Windows refuses to hand that process the job.
        /// </summary>
        /// <remarks>The process is this thread's debuggee, so the launch is waited on before the process is let go, on the
        /// thread the test starts on. Windows refuses a copy into a process mid-exit with ERROR_NO_SYSTEM_RESOURCES, and one
        /// without the right to take it with ERROR_ACCESS_DENIED.</remarks>
        /// <param name="canHandOver">Whether the launch holds the right to hand the process the job.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0042:Do not use blocking calls in an async method", Justification = "The launch must have given up on the process before the process is let go, which only waiting synchronously guarantees.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S6966:Awaitable method should be used", Justification = "The launch must have given up on the process before the process is let go, which only waiting synchronously guarantees.")]
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Task_GivesUpAProcessOnItsWayOutAtItsTimeoutAsync(bool canHandOver)
        {
            // Arrange: a launch keeping the process's children with it, held as it starts
            using CancellationTokenSource cancellation = new();
            ProcessHandle handle;
            using (ExitingProcess subject = ExitingProcess.StartRunning())
            {
                ProcessLaunchInfo launchInfo = new(ExitingProcess.ImagePath, waitForChildProcesses: true, killChildProcessesWithParent: true, cancellationToken: cancellation.Token, noTerminateOnTimeout: true);
                ValueProcess? process = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA | (canHandOver ? PROCESS_ACCESS_RIGHTS.PROCESS_DUP_HANDLE : 0));
                try
                {
                    handle = new(launchInfo, process, launchInfo.MakeCommandLine(), static () => { });
                    process = null;
                }
                finally
                {
                    process?.Dispose();
                }

                // Act: it ends unseen while held, and the launch times out with the process on its way out
                subject.End(7);
                cancellation.Cancel();
                Assert.True(((IAsyncResult)handle.Task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(30)), "The launch had not given up on the process thirty seconds after its timeout.");
            }
            using ProcessResult result = await handle.Task.ConfigureAwait(true);

            // Assert: left running at its timeout, as asked
            Assert.Equal(ProcessManager.TimeoutExitCode, result.ExitCode);
        }

        /// <summary>
        /// Verifies that a process that ended before its timeout is reported with its own exit code and output, though
        /// something it started still holds its output open when the timeout fires.
        /// </summary>
        /// <remarks>The interpreter starts a waitfor in the background, which inherits its output and outlives it until it
        /// is signalled.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Task_ReportsAProcessThatEndedThoughItsOutputIsHeldPastTheTimeoutAsync()
        {
            // Arrange: a unique name for a domain-wide waitfor signal
            string signal = $"PSADTOutputHeld{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(5));
            try
            {
                // Act
                Stopwatch stopwatch = Stopwatch.StartNew();
                ProcessHandle handle = LaunchAsync(new(CommandInterpreter, ["/c", $"start /b waitfor /t 60 {signal} & echo done"], createNoWindow: true, cancellationToken: cancellation.Token));
                using ProcessResult result = await handle.Task.ConfigureAwait(true);

                // Assert
                Assert.Equal(0, result.ExitCode);
                Assert.Contains("done", result.StdOut, StringComparer.Ordinal);
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), "The launch waited on the output's holder rather than its own timeout.");
            }
            finally
            {
                SendSignal(signal);
            }
        }

        /// <summary>
        /// Verifies that a process ended at its timeout is reported at once, rather than once something it started stops
        /// holding its output open.
        /// </summary>
        /// <remarks>The interpreter waits on a waitfor, which inherits its output and survives it being ended until it is
        /// signalled.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Task_ReportsAProcessEndedAtItsTimeoutThoughItsOutputIsStillHeldAsync()
        {
            // Arrange: a unique name for a domain-wide waitfor signal
            string signal = $"PSADTOutputHeld{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(3));
            try
            {
                // Act
                Stopwatch stopwatch = Stopwatch.StartNew();
                ProcessHandle handle = LaunchAsync(new(CommandInterpreter, ["/c", $"echo started & waitfor /t 60 {signal}"], createNoWindow: true, cancellationToken: cancellation.Token));
                using ProcessResult result = await handle.Task.ConfigureAwait(true);

                // Assert
                Assert.Equal(ProcessManager.TimeoutExitCode, result.ExitCode);
                Assert.Contains("started", result.StdOut, StringComparer.Ordinal);
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), "The launch waited on the output's holder after its timeout.");
            }
            finally
            {
                SendSignal(signal);
            }
        }

        /// <summary>
        /// Verifies that the lockdown leaves the user only the rights to query the process and wait on it, so that the user's own
        /// processes cannot end it once the privileges that see past an access list are set aside.
        /// </summary>
        [Fact]
        public void DenyProcessTermination_LeavesTheUserOnlyTheRightsToQueryAndWait()
        {
            // Arrange: a suspended PING this host started, which it may lock down
            using SuspendedProcess process = SuspendedProcess.Start(Path.Join(Environment.SystemDirectory, "PING.EXE"));
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act
            DenyProcessTermination(process.Handle);

            // Assert: the access list alone decides for a token with its privileges disabled
            WindowsIdentity.RunImpersonated(token, () =>
            {
                _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE, bInheritHandle: false, process.Id).Dispose());
                NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, process.Id).Dispose();
            });
        }

        /// <summary>
        /// Verifies that the lockdown leaves the process's owner no right to read or change its access list, so a process of the
        /// same user can't put back the rights it took away.
        /// </summary>
        [Fact]
        public void DenyProcessTermination_LeavesItsOwnerNoRightToChangeTheAccessList()
        {
            // Arrange: a suspended PING this host started, and so owned by this host's user or its administrators
            using SuspendedProcess process = SuspendedProcess.Start(Path.Join(Environment.SystemDirectory, "PING.EXE"));
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act
            DenyProcessTermination(process.Handle);

            // Assert: an owner may otherwise always read and change the access list
            WindowsIdentity.RunImpersonated(token, () =>
            {
                _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_WRITE_DAC, bInheritHandle: false, process.Id).Dispose());
                _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_READ_CONTROL, bInheritHandle: false, process.Id).Dispose());
            });
        }

        /// <summary>
        /// Verifies that a refusal to apply the lockdown, as EDR software has made in real deployments, is swallowed so the launch
        /// goes ahead without it.
        /// </summary>
        [Fact]
        public void DenyProcessTermination_SwallowsARefusalToApplyIt()
        {
            // Arrange: a handle without the right to change the access list, which Windows refuses as EDR software does
            using SuspendedProcess process = SuspendedProcess.Start(Path.Join(Environment.SystemDirectory, "PING.EXE"));
            using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, process.Id);
            List<Exception> thrown = [];

            // Act
            _ = FirstChanceExceptions.Record(() =>
            {
                DenyProcessTermination(hProcess);
                return true;
            }, thrown);

            // Assert: refused, and the refusal went no further
            Assert.Contains(thrown, static ex => ex is UnauthorizedAccessException);
        }

        /// <summary>
        /// Verifies that a fault of the caller's own, such as an invalid handle, is raised rather than swallowed with the refusals.
        /// </summary>
        [Fact]
        public void DenyProcessTermination_RaisesAFaultOfTheCallersOwn()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => DenyProcessTermination(invalid));
        }

        /// <summary>
        /// Signals a waitfor, ending it.
        /// </summary>
        /// <remarks>Without /s, Windows broadcasts the signal to every system in the domain.</remarks>
        /// <param name="signal">The signal it waits on.</param>
        /// <exception cref="InvalidOperationException">Thrown if waitfor could not be started.</exception>
        private static void SendSignal(string signal)
        {
            using Process signaller = Process.Start(new ProcessStartInfo(Path.Join(Environment.SystemDirectory, "waitfor.exe"), $"/si {signal}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("waitfor could not be started to send the signal.");
            _ = signaller.WaitForExit(30_000);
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
        /// Locks a process down through the private step a launch takes, raising what that raises.
        /// </summary>
        /// <param name="hProcess">The process to lock down.</param>
        /// <exception cref="InvalidOperationException">Thrown when ProcessHandle no longer carries the step this calls.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The step is private, as only a launch takes it.")]
        private static void DenyProcessTermination(SafeProcessHandle hProcess)
        {
            MethodInfo step = typeof(ProcessHandle).GetMethod("DenyProcessTermination", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("ProcessHandle no longer carries the lockdown step for the tests to call.");
            try
            {
                _ = step.Invoke(obj: null, [new ProcessLaunchInfo(Path.Join(Environment.SystemDirectory, "PING.EXE")), hProcess, null]);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// The command interpreter, which every Windows installation has and which can be made to exit
        /// with a known code without anything being installed to do it.
        /// </summary>
        private static readonly string CommandInterpreter = Path.Join(Environment.SystemDirectory, "cmd.exe");

        /// <summary>
        /// How long a launch is given before it is cancelled. A process that never finishes then fails its test.
        /// </summary>
        private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(60);
    }
}
