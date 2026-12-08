using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Interop.Utilities;
using PSADT.Security;
using Windows.Wdk.System.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;
using Windows.Win32.System.WindowsProgramming;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// A process that holds its own handle, opened with every right the caller may have over it or with the rights it
    /// asked for, and that compares by which process it is rather than by which object it is.
    /// </summary>
    /// <remarks>
    /// A <see cref="Process"/> obtained by identifier holds no handle, which leaves two problems. Windows hands a
    /// process identifier back out as soon as the process holding it has gone, so acting on one later is acting on
    /// whichever process holds it by then; and <see cref="Process.Kill()"/> uses a handle it already holds without
    /// asking whether that handle may do so, so a process opened without the right to end it cannot be ended. Opening
    /// here answers both: a handle of its own pins the identifier for as long as this is held, however the one it was
    /// opened with is closed, and it is opened with every right its caller may have over it, unless the caller names the
    /// rights it wants.
    /// <para>
    /// Equality is by the identifier and the creation time read when it was opened, which together are what identify
    /// a process. Both are kept, so two of these compare the same before and after either is disposed of, where every
    /// member inherited from <see cref="Process"/> stops answering once it has been. Being equal does not make two of
    /// these interchangeable: they are separate handles, opened with possibly different rights and disposed of
    /// separately. The operators are defined so they cannot quietly disagree with <see cref="Equals(ValueProcess)"/>,
    /// though as with any value equality on a reference type they compare references where the compiler sees only the
    /// base type.
    /// </para>
    /// </remarks>
    public sealed class ValueProcess : Process, IEquatable<ValueProcess>
    {
        /// <summary>
        /// Gets a <see cref="ValueProcess"/> for the current process, opened as <see cref="GetProcessById(int)"/> opens one.
        /// </summary>
        /// <returns>The current process.</returns>
        public static new ValueProcess GetCurrentProcess()
        {
            return GetProcessById(PInvoke.GetCurrentProcessId());
        }

        /// <summary>
        /// Opens the process with the given identifier with every right this caller may have over it, which must include the
        /// right to query limited information.
        /// </summary>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is not a valid identifier.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not query that process.</exception>
        public static new ValueProcess GetProcessById(int processId)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            return GetProcessById((uint)processId);
        }

        /// <summary>
        /// Gets an array of all processes on the local computer, each opened with every right this caller may have over it,
        /// which must include the right to query limited information.
        /// </summary>
        /// <remarks>A process this caller may not query, or one that has gone by the time it is opened, is left out.</remarks>
        /// <returns>An array of <see cref="ValueProcess"/> objects representing the processes on the local computer.</returns>
        public static new ValueProcess[] GetProcesses()
        {
            return GetProcessesBySystemProcessInformation(SystemProcessInformation.Enumerate());
        }

        /// <summary>
        /// Gets an array of all processes on the local computer with the specified name, each opened with every right this
        /// caller may have over it, which must include the right to query limited information.
        /// </summary>
        /// <remarks>A process this caller may not query, or one that has gone by the time it is opened, is left out.</remarks>
        /// <param name="processName">The name of the processes to retrieve.</param>
        /// <returns>An array of <see cref="ValueProcess"/> objects representing the processes with the specified name on the local computer.</returns>
        public static new ValueProcess[] GetProcessesByName(string processName)
        {
            return GetProcessesBySystemProcessInformation(SystemProcessInformation.Enumerate().Where(spi => spi.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Opens the process with the given identifier with every right this caller may have over it, which must include the
        /// right to query limited information.
        /// </summary>
        /// <remarks>A protected process refuses a request for every right outright where its access list grants more than
        /// its protection allows, so one is opened to be queried and waited on instead, or only to be queried where it
        /// refuses the wait too.</remarks>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is not a valid identifier.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not query that process.</exception>
        internal static ValueProcess GetProcessById(uint processId)
        {
            return GetProcessWithMaximumAccessRights(GetProcessById, processId);
        }

        /// <summary>
        /// Opens the process with the given identifier with the given rights.
        /// </summary>
        /// <remarks>Ask for every right the process will be used for. A right left out cannot be added later, and
        /// one asked for needlessly narrows what opens at all, since a process may grant some and refuse others.</remarks>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <param name="accessRights">The rights to open it with.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is not a valid identifier.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not open that process with those rights.</exception>
        internal static ValueProcess GetProcessById(uint processId, PROCESS_ACCESS_RIGHTS accessRights)
        {
            // The handle is the process object's once it has been handed over, and disposing of that closes it. Until
            // then it is this method's to close, which is what the finally is for: nulling it out is the handover.
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            SafeProcessHandle? hProcess = NativeMethods.OpenProcess(accessRights, bInheritHandle: false, processId);
            try
            {
                ValueProcess process = GetProcessByIdAndHandle(processId, hProcess);
                hProcess = null;
                return process;
            }
            finally
            {
                hProcess?.Dispose();
            }
        }

        /// <summary>
        /// Gets a <see cref="ValueProcess"/> for the process with the given identifier and handle, which is opened with the rights the handle was opened with.
        /// </summary>
        /// <param name="processId">The identifier of the process.</param>
        /// <param name="hProcess">The handle of the process.</param>
        /// <returns>The <see cref="ValueProcess"/> representing the process.</returns>
        /// <exception cref="ArgumentException">Thrown if the provided process handle is invalid or closed, or is for a different process.</exception>
        internal static ValueProcess GetProcessByIdAndHandle(uint processId, SafeProcessHandle hProcess)
        {
            return hProcess?.IsInvalid is not false || hProcess.IsClosed
                ? throw new ArgumentException("The provided process handle is invalid or closed.", nameof(hProcess))
                : NativeMethods.GetProcessId(hProcess) != processId
                ? throw new ArgumentException($"The provided process handle is not for the process with ID [{processId.ToString(CultureInfo.InvariantCulture)}].", nameof(hProcess))
                : new(processId, hProcess);
        }

        /// <summary>
        /// Opens the process the given snapshot entry describes with every right this caller may have over it, which must
        /// include the right to query limited information.
        /// </summary>
        /// <remarks>A protected process refuses a request for every right outright where its access list grants more than
        /// its protection allows, so one is opened to be queried and waited on instead, or only to be queried where it
        /// refuses the wait too.</remarks>
        /// <param name="processInfo">The snapshot entry describing the process to open.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier, or the process holding it is not the one the entry describes.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not query that process.</exception>
        internal static ValueProcess GetProcessBySystemProcessInformation(SystemProcessInformation processInfo)
        {
            return GetProcessWithMaximumAccessRights(GetProcessBySystemProcessInformation, processInfo);
        }

        /// <summary>
        /// Opens the process the given snapshot entry describes with the given rights.
        /// </summary>
        /// <remarks>The right to end the process has to be asked for here rather than when it is ended, because
        /// <see cref="Process.Kill()"/> uses the handle this holds without asking whether it may.</remarks>
        /// <param name="processInfo">The snapshot entry describing the process to open.</param>
        /// <param name="accessRights">The rights to open it with.</param>
        /// <returns>The process, which the caller must dispose of.</returns>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier, or the process holding it is not the one the entry describes.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not open that process with those rights.</exception>
        internal static ValueProcess GetProcessBySystemProcessInformation(SystemProcessInformation processInfo, PROCESS_ACCESS_RIGHTS accessRights)
        {
            // The constructor refuses a process that is not the one the entry describes; until it has the handle, closing it is this method's job.
            SafeProcessHandle? hProcess = NativeMethods.OpenProcess(accessRights, bInheritHandle: false, processInfo.ProcessId);
            try
            {
                ValueProcess process = new(processInfo, hProcess);
                hProcess = null;
                return process;
            }
            finally
            {
                hProcess?.Dispose();
            }
        }

        /// <summary>
        /// Opens a process through the given opener with each of <see cref="ProcessAccessCandidates"/> in turn, from every right
        /// this caller may have over it down to the right to query limited information alone, until one opens it.
        /// </summary>
        /// <remarks>A refusal moves on to the next set of rights, and the refusal of the last is the one thrown. Anything
        /// else the opener throws, such as there being no such process, is thrown at once.</remarks>
        /// <typeparam name="TInput">The type of what identifies the process to the opener.</typeparam>
        /// <param name="func">The opener, given the input and the rights to ask for.</param>
        /// <param name="input">What identifies the process to the opener.</param>
        /// <returns>The process, opened with the first set of rights it allowed, which the caller must dispose of.</returns>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not query the process.</exception>
        internal static ValueProcess GetProcessWithMaximumAccessRights<TInput>(Func<TInput, PROCESS_ACCESS_RIGHTS, ValueProcess> func, TInput input)
        {
            for (int i = 0; i < ProcessAccessCandidates.Count - 1; i++)
            {
                try
                {
                    return func(input, ProcessAccessCandidates[i]);
                }
                catch (UnauthorizedAccessException)
                {
                    // Refused: the next candidate asks for less.
                }
            }
            return func(input, ProcessAccessCandidates[ProcessAccessCandidates.Count - 1]);
        }

        /// <summary>
        /// Ends the process, leaving one that has exited, or is on its way out, to finish as it is.
        /// </summary>
        /// <remarks>Ended with an exit code of -1, as <see cref="Process.Kill()"/> ends one. A refusal by Windows is passed on
        /// as the <see cref="Win32Exception"/> the base throws for it, so that code catching it there catches it here too,
        /// though this class's other members, and PSADT elsewhere, throw <see cref="UnauthorizedAccessException"/> for one.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="Win32Exception">Thrown if the process could not be ended and has no exit code, as one opened
        /// without the right to end it cannot be.</exception>
        public new void Kill()
        {
            Kill(uint.MaxValue);
        }

        /// <summary>
        /// Ends the process with the given exit code, leaving one that has exited, or is on its way out, to finish as it is
        /// with the exit code it already has.
        /// </summary>
        /// <remarks>Refuses as <see cref="Kill()"/> does, with the base's exception.</remarks>
        /// <param name="exitCode">The exit code to end the process with, as <see cref="Process.ExitCode"/> reports one.</param>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="Win32Exception">Thrown if the process could not be ended and has no exit code, as one opened
        /// without the right to end it cannot be.</exception>
        public void Kill(int exitCode)
        {
            Kill(unchecked((uint)exitCode));
        }

#if !NETFRAMEWORK
        /// <summary>
        /// Ends the process and, if asked, every process descended from it, leaving one that has exited, or is on its way
        /// out, to finish as it is.
        /// </summary>
        /// <remarks>Shadows the base's, which reads the raw handle, so would end whatever a handle closed under it was handed
        /// to next, and which ends the descendants of a process it may not end before failing on that process. One this may
        /// not end is refused here before anything is ended, from the rights it was opened with rather than by Windows, so
        /// with <see cref="UnauthorizedAccessException"/>.</remarks>
        /// <param name="entireProcessTree"><see langword="true"/> to end every process descended from this one too;
        /// otherwise, <see langword="false"/>.</param>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if asked to end the tree of a running process this was opened
        /// without the right to end.</exception>
        /// <exception cref="Win32Exception">Thrown if, asked to end the process alone, it could not be ended and has no exit
        /// code, as <see cref="Kill()"/> throws.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the calling process is in the tree, which the base refuses.</exception>
        /// <exception cref="AggregateException">Thrown if a process in the tree could not be ended.</exception>
        public new void Kill(bool entireProcessTree)
        {
            if (!entireProcessTree)
            {
                Kill();
                return;
            }
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            if ((AccessRights & PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE) is not PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE && NativeMethods.GetExitCodeProcess(SafeHandle, out uint exitCode) && exitCode == (uint)NTSTATUS.STATUS_PENDING.Value)
            {
                throw new UnauthorizedAccessException("The process was opened without the right to end it, so its tree cannot be ended.");
            }

            // Held open while the base works through the tree, as it reads the raw value, which a handle closed meanwhile would free for reuse.
            SafeProcessHandle hProcess = SafeHandle;
            bool hProcessAddRef = false;
            try
            {
                hProcess.DangerousAddRef(ref hProcessAddRef);
                base.Kill(entireProcessTree);
            }
            finally
            {
                if (hProcessAddRef)
                {
                    hProcess.DangerousRelease();
                }
            }
        }
#endif

        /// <summary>
        /// Refuses to start a process, as this stands for one it opened.
        /// </summary>
        /// <remarks>Shadows the base's, which closes the handle this was opened with before starting another process, and
        /// then answers for that one. The base is marked disposed of from the outset, so it refuses too when asked through a
        /// <see cref="Process"/>, though only once it has closed that handle.</remarks>
        /// <returns>Nothing, as this always throws.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown otherwise, as this was opened rather than started.</exception>
        public new bool Start()
        {
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            throw new InvalidOperationException("This process was opened rather than started, so it cannot be started.");
        }

        /// <summary>
        /// Waits indefinitely for this process to exit, which is once it has gone, as <see cref="HasExited"/> reports it.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process is still running and was opened without the
        /// right to wait on it.</exception>
        public new void WaitForExit()
        {
            _ = WaitForExit(Timeout.Infinite);
        }

        /// <summary>
        /// Waits up to the given number of milliseconds for this process to exit, which is once it has gone, as
        /// <see cref="HasExited"/> reports it.
        /// </summary>
        /// <remarks>Shadows the base's, which waits on a handle opened without the right to be waited on as though it could:
        /// on an MTA thread that throws, and on an STA thread, as PowerShell's are, it returns at once without waiting.</remarks>
        /// <param name="milliseconds">How long to wait, or -1 to wait indefinitely.</param>
        /// <returns><see langword="true"/> if the process has gone; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="milliseconds"/> is less than -1.</exception>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process is still running and was opened without the
        /// right to wait on it.</exception>
        public new bool WaitForExit(int milliseconds)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, Timeout.Infinite);
            if (HasExited)
            {
                return true;
            }
            ThrowIfCannotBeWaitedOn();
            using ProcessWaitHandle waitHandle = new(SafeHandle);

            // Asked again once it has gone, which raises Exited before this returns, as the base's wait does.
            return waitHandle.WaitOne(milliseconds) && HasExited;
        }

#if !NETFRAMEWORK
        /// <summary>
        /// Waits up to the given time for this process to exit, which is once it has gone, as <see cref="HasExited"/>
        /// reports it.
        /// </summary>
        /// <param name="timeout">How long to wait, or <see cref="Timeout.InfiniteTimeSpan"/> to wait indefinitely.</param>
        /// <returns><see langword="true"/> if the process has gone; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="timeout"/> is less than
        /// <see cref="Timeout.InfiniteTimeSpan"/>, or longer than <see cref="int.MaxValue"/> milliseconds.</exception>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process is still running and was opened without the
        /// right to wait on it.</exception>
        public new bool WaitForExit(TimeSpan timeout)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(timeout, Timeout.InfiniteTimeSpan);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(timeout, TimeSpan.FromMilliseconds(int.MaxValue));
            return WaitForExit((int)timeout.TotalMilliseconds);
        }
#endif

        /// <summary>
        /// Waits for this process to exit, which is once it has gone, as <see cref="HasExited"/> reports it.
        /// </summary>
        /// <remarks>Shadows the base's, which on .NET completes as soon as there is an exit code, and for a process opened
        /// without the right to wait on it ends this process. On .NET Framework there is no other, as nothing is polyfilled
        /// onto <see cref="Process"/>.</remarks>
        /// <param name="cancellationToken">A token to stop waiting with.</param>
        /// <returns>A task that completes once the process has gone.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process is still running and was opened without the
        /// right to wait on it.</exception>
        /// <exception cref="OperationCanceledException">Thrown if the wait is cancelled before the process has gone.</exception>
#if NETFRAMEWORK
        public async Task WaitForExitAsync(CancellationToken cancellationToken = default)
#else
        public new async Task WaitForExitAsync(CancellationToken cancellationToken = default)
#endif
        {
            // One that has gone needs no wait, which also spares one that may not be waited on a refusal.
            if (HasExited)
            {
                return;
            }
            ThrowIfCannotBeWaitedOn();

            // Waited on directly rather than through Exited, which the base raises only once, so may already have spent.
            using ProcessWaitHandle waitHandle = new(SafeHandle);
            TaskCompletionSource<bool> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
            RegisteredWaitHandle registration = ThreadPool.RegisterWaitForSingleObject(waitHandle, (_, _) => exited.TrySetResult(true), state: null, Timeout.Infinite, executeOnlyOnce: true);
            try
            {
                using CancellationTokenRegistration cancellation = cancellationToken.Register(() => exited.TrySetCanceled(cancellationToken));
                _ = await exited.Task.ConfigureAwait(false);
            }
            finally
            {
                _ = registration.Unregister(waitObject: null);
            }

            // Asked again once it has gone, which raises Exited before this completes, as the base's completes from it.
            _ = HasExited;
        }

        /// <summary>
        /// Waits indefinitely for this process to be waiting for user input with none pending, as a graphical process is once it
        /// has started up.
        /// </summary>
        /// <returns><see langword="true"/> once the process is idle.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited, or exits while waited on.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process was opened without the right to wait on it.</exception>
        /// <exception cref="Win32Exception">Thrown if the process has no graphical interface, or the wait fails for any other reason.</exception>
        public new bool WaitForInputIdle()
        {
            return WaitForInputIdle(Timeout.Infinite);
        }

        /// <summary>
        /// Waits up to the given number of milliseconds for this process to be waiting for user input with none pending.
        /// </summary>
        /// <remarks>Shadows the base's, which first checks for exit by waiting on a handle opened without the right to be waited
        /// on as though it could: on an MTA thread that throws, and on an STA thread, as PowerShell's are, the check is passed
        /// over. Disposed of, the base reports that no process is associated rather than that it was disposed of, and it reports
        /// a process that exits while waited on as idle.</remarks>
        /// <param name="milliseconds">How long to wait, or -1 to wait indefinitely.</param>
        /// <returns><see langword="true"/> if the process is idle; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="milliseconds"/> is less than -1.</exception>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited, or exits while waited on.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process was opened without the right to wait on it.</exception>
        /// <exception cref="Win32Exception">Thrown if the process has no graphical interface, or the wait fails for any other reason.</exception>
        public new bool WaitForInputIdle(int milliseconds)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, Timeout.Infinite);
            ThrowIfExited();
            ThrowIfCannotBeWaitedOn();
            WAIT_EVENT result;
            try
            {
                result = NativeMethods.WaitForInputIdle(SafeHandle, unchecked((uint)milliseconds));
            }
            catch (Win32Exception ex) when (HasBegunExiting())
            {
                // Windows fails the wait without saying why once the process is exiting, as it can be since the check above.
                throw new InvalidOperationException("The process has exited, so the requested information is not available.", ex);
            }

            // Windows ends the wait as though the process were idle when it begins to exit during it.
            bool idle = result is WAIT_EVENT.WAIT_OBJECT_0;
            return idle && HasBegunExiting() ? throw new InvalidOperationException("The process has exited, so the requested information is not available.") : idle;
        }

#if !NETFRAMEWORK
        /// <summary>
        /// Waits up to the given time for this process to be waiting for user input with none pending.
        /// </summary>
        /// <param name="timeout">How long to wait, or <see cref="Timeout.InfiniteTimeSpan"/> to wait indefinitely.</param>
        /// <returns><see langword="true"/> if the process is idle; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="timeout"/> is less than
        /// <see cref="Timeout.InfiniteTimeSpan"/>, or longer than <see cref="int.MaxValue"/> milliseconds.</exception>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited, or exits while waited on.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process was opened without the right to wait on it.</exception>
        /// <exception cref="Win32Exception">Thrown if the process has no graphical interface, or the wait fails for any other reason.</exception>
        public new bool WaitForInputIdle(TimeSpan timeout)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(timeout, Timeout.InfiniteTimeSpan);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(timeout, TimeSpan.FromMilliseconds(int.MaxValue));
            return WaitForInputIdle((int)timeout.TotalMilliseconds);
        }
#endif

        /// <summary>
        /// Gets the file path of the process's image, which is what the process is.
        /// </summary>
        /// <param name="ntPathLookupTable">An optional lookup table for translating NT paths to Win32 paths. If not provided, a default lookup table will be created.</param>
        /// <returns>The full file system path of the process's executable image.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="AggregateException">Thrown if all available methods for retrieving the process image name fail.</exception>
        public FileInfo GetFilePath(ReadOnlyDictionary<string, string>? ntPathLookupTable = null)
        {
            // We can't get the path for a disposed or exited process.
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            if (HasExited)
            {
                throw new InvalidOperationException("The process has exited, so its path cannot be retrieved.");
            }

            // Get the process image name via a waterfall approach.
            ntPathLookupTable ??= FileSystemUtilities.MakeNtPathLookupTable();
            try
            {
                // Attempt to get the ImageName via a kernel API first as it's reliable for native processes.
                return ProcessUtilities.QuerySystemProcessIdInformationImageName((uint)Id, ntPathLookupTable);
            }
            catch (Exception ex1)
            {
                // Continue trying to get the process's image name using the handle-based methods.
                try
                {
                    return ProcessUtilities.GetProcessImageName(SafeHandle, ntPathLookupTable);
                }
                catch (AggregateException ex2)
                {
                    throw new AggregateException($"Failed to retrieve the process image name for process ID [{Id.ToString(CultureInfo.InvariantCulture)}] via all available methods.", (IList<Exception>)[ex1, .. ex2.InnerExceptions]);
                }
                throw;
            }
        }

        /// <summary>
        /// Gets the command line used to start the process, which is what the process was asked to do.
        /// </summary>
        /// <returns>The command line string used to start the process, or <see langword="null"/> if it has none, or nothing but white space.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process refuses this caller its command line, as one that has begun exiting does.</exception>
        /// <exception cref="BadImageFormatException">Thrown if the process has pointed its command line at an address that cannot be read from at all, such as one out of alignment.</exception>
        /// <exception cref="Win32Exception">Thrown if the command line could not be read for any other reason.</exception>
        public string? GetCommandLine()
        {
            // We can't get the command line for a disposed or exited process.
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            return HasExited
                ? throw new InvalidOperationException("The process has exited, so its command line cannot be retrieved.")
                : ProcessUtilities.GetProcessCommandLine(SafeHandle);
        }

        /// <summary>
        /// Determines whether the given process is this process.
        /// </summary>
        /// <remarks>A process says which one it is by its identifier and when it started, and both are read from the
        /// one given here rather than trusted. A process that says nothing - one standing for nothing at all, one this
        /// caller may not ask about, or one on another machine - is answered no, which is the truthful answer: this is
        /// a process that was opened, so it is none of those.
        /// <para>
        /// A process given here that holds no handle of its own can only say when whatever holds its identifier now
        /// started, which while this is undisposed of is this very process, since the handle held here is what stops
        /// the identifier being given away. So for one of those the identifier is the whole of the answer, and an
        /// object left over from before this process started cannot be told from a freshly made one. Nothing in the
        /// framework can tell them apart either, and holding a handle is what a caller does about it.
        /// </para></remarks>
        /// <param name="process">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the given process is this one; otherwise, <see langword="false"/>.</returns>
        public bool IsSameProcess([NotNullWhen(true)] Process? process)
        {
            // One of these already knows what it is, and says so after it has been disposed of.
            if (process is ValueProcess other)
            {
                return Equals(other);
            }
            if (process is null)
            {
                return false;
            }
            try
            {
                return Id == process.Id && StartTimeUtc == process.StartTime.ToUniversalTime();
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // A process that will not say which one it is, is not this one as far as anything here can tell.
                return false;
                throw;
            }
        }

        /// <summary>
        /// Determines whether this is the same process as another.
        /// </summary>
        /// <param name="other">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process; otherwise, <see langword="false"/>.</returns>
        public bool Equals([NotNullWhen(true)] ValueProcess? other)
        {
            return ReferenceEquals(this, other) || (other is not null && Id == other.Id && StartTimeUtc == other.StartTimeUtc);
        }

        /// <inheritdoc/>
        /// <remarks>Any <see cref="Process"/> is compared, not only one of these, so that the comparison reads the
        /// same from PowerShell - where <c language="text">-eq</c> reaches equality and never an operator - as it does
        /// from here. That makes this one-sided, since a plain <see cref="Process"/> compares by reference and cannot
        /// be taught otherwise: this finds one of those equal where it would not find this equal to it. For the same
        /// reason the two cannot share a hash, as <see cref="Process"/> hashes by reference, so a hashed container
        /// holding both will not match one against the other however they compare.</remarks>
        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return IsSameProcess(obj as Process);
        }

        /// <inheritdoc/>
        /// <remarks>Over the identifier and the start time, which is all of what this compares by. A plain
        /// <see cref="Process"/> that <see cref="IsSameProcess(Process)"/> calls this one cannot hash to the same
        /// value, since it hashes by reference.</remarks>
        public override int GetHashCode()
        {
            return HashCode.Combine(Id, StartTimeUtc);
        }

        /// <inheritdoc/>
        /// <remarks>Named from the snapshot entry it was opened from, where the base class enumerates every process for the
        /// name and, on .NET Framework, throws once the process has exited. One opened any other way gives its type alone.</remarks>
        public override string ToString()
        {
            return ProcessInformation is not null ? $"{typeof(ValueProcess)} ({ProcessInformation.ProcessName})" : typeof(ValueProcess).ToString();
        }

        /// <summary>
        /// Retrieves an enumerable of parent processes for the current process, starting from the immediate parent and
        /// continuing up the hierarchy until no further parent processes are found.
        /// </summary>
        /// <remarks>The walk ends at the first parent that cannot be opened, was already seen, or started after its child, as a
        /// process given the identifier of a parent that has since exited does. Where a parent lets the caller wait on it, its
        /// <see cref="ValueProcess"/> holds a handle to it, which keeps its identifier from being reused and lets it report its
        /// exit code, so dispose of each one when done.</remarks>
        /// <returns>An enumerable of <see cref="ValueProcess"/> objects representing the parent processes of the current process. The enumerable
        /// is ordered from the immediate parent to the top-level ancestor. If no parent processes are found, the enumerable
        /// will be empty.</returns>
        internal IEnumerable<ValueProcess> GetParents()
        {
            // Walk up from this process, stopping at a parent that can't be opened, was seen already, or started after its child.
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            HashSet<uint> processIds = [(uint)Id];
            DateTime childCreationTime = StartTimeUtc;
            uint parentProcessId = (uint)ParentId;
            while (processIds.Add(parentProcessId))
            {
                if (!TryOpenParent(parentProcessId, childCreationTime, out ValueProcess? parentProcess, out DateTime creationTime, out uint grandParentProcessId))
                {
                    break;
                }
                parentProcessId = grandParentProcessId;
                childCreationTime = creationTime;
                yield return parentProcess;
            }
        }

        /// <summary>
        /// Ends the process with the given exit code, leaving one that has exited, or is on its way out, to finish as it is
        /// with the exit code it already has.
        /// </summary>
        /// <remarks>Windows refuses to end a process that has exited or is on its way out, and refuses a handle without the
        /// right to end one in the same way. Only the first has an exit code, which it has before it signals, so this tells
        /// the two apart by that once the attempt fails, as <see cref="Process.Kill()"/> does on .NET, and by
        /// <see cref="HasExited"/> for 259 (STILL_ACTIVE), which a running process reports too; asking whether the
        /// process has exited first would only narrow the window. On .NET Framework that throws for both, and throws without
        /// trying for a process whose handle has signalled or may not be waited on. A refusal is the base's
        /// <see cref="Win32Exception"/> rather than one from ExceptionUtilities, for the reason <see cref="Kill()"/> gives.</remarks>
        /// <param name="exitCode">The exit code to end the process with.</param>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="Win32Exception">Thrown if the process could not be ended and has no exit code, as one opened
        /// without the right to end it cannot be.</exception>
        internal void Kill(uint exitCode)
        {
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            if (!PInvoke.TerminateProcess(SafeHandle, exitCode))
            {
                // Refused alike for a process gone or on its way out, which is what was asked for, and for a handle that may not end one.
                WIN32_ERROR lastWin32Error = ExceptionUtilities.GetLastWin32Error();
                if (lastWin32Error is not WIN32_ERROR.ERROR_ACCESS_DENIED || !PInvoke.GetExitCodeProcess(SafeHandle, out uint lpExitCode) || (lpExitCode == (uint)NTSTATUS.STATUS_PENDING.Value && !HasExited))
                {
                    throw new Win32Exception(unchecked((int)lastWin32Error));
                }
            }
        }

        /// <summary>
        /// Releases the handle this was opened with, as the base does when disposed of, and then the one pinning its identifier.
        /// </summary>
        /// <remarks>The base is marked disposed of from the outset, so that <see cref="Process.Start()"/> refuses rather than
        /// pointing it at another process, which would otherwise make its own disposal pass itself over.</remarks>
        /// <param name="disposing"><see langword="true"/> if this is being disposed of; <see langword="false"/> if it is
        /// being finalized.</param>
        protected override void Dispose(bool disposing)
        {
            // Cleared the first time only, so that the base disposes of itself once, as it would unmarked.
            if (Interlocked.Exchange(ref DisposeCalled, 1) is 0)
            {
                ReflectionCache.DisposedField.SetValue(this, value: false);
            }
            base.Dispose(disposing);

            // Released last, so that the identifier stays pinned until the handle this was opened with has gone too.
            if (disposing)
            {
                IdentifierPin.Dispose();
            }
        }

        /// <summary>
        /// Determines whether two of these are the same process.
        /// </summary>
        /// <remarks>Defined so that the operator cannot quietly disagree with <see cref="Equals(ValueProcess)"/>,
        /// which it would if it were left comparing references as a reference type's operator does by default.</remarks>
        /// <param name="left">The first process, which may be <see langword="null"/>.</param>
        /// <param name="right">The second process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process, or both are <see langword="null"/>; otherwise, <see langword="false"/>.</returns>
        public static bool operator ==(ValueProcess? left, ValueProcess? right)
        {
            return left is not null ? left.Equals(right) : right is null;
        }

        /// <summary>
        /// Determines whether two of these are different processes.
        /// </summary>
        /// <param name="left">The first process, which may be <see langword="null"/>.</param>
        /// <param name="right">The second process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are different processes, or one is <see langword="null"/> and the other is not; otherwise, <see langword="false"/>.</returns>
        public static bool operator !=(ValueProcess? left, ValueProcess? right)
        {
            return !(left == right);
        }

        /// <summary>
        /// Determines whether a process is the same process as one of these.
        /// </summary>
        /// <remarks>Defined in both directions, which the comparison itself cannot be: a plain <see cref="Process"/>
        /// compares by reference whichever side of <see cref="Equals(object)"/> it is on, where the operator is chosen
        /// by what the compiler sees and so can be made to answer the same either way round. It is only the compiler
        /// that sees it: PowerShell reaches equality rather than operators, and so is one-sided there.</remarks>
        /// <param name="left">The process, which may be <see langword="null"/>.</param>
        /// <param name="right">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process, or both are <see langword="null"/>; otherwise, <see langword="false"/>.</returns>
        public static bool operator ==(ValueProcess? left, Process? right)
        {
            return left is not null ? left.IsSameProcess(right) : right is null;
        }

        /// <summary>
        /// Determines whether a process is a different process to one of these.
        /// </summary>
        /// <param name="left">The process, which may be <see langword="null"/>.</param>
        /// <param name="right">The process to compare against, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are different processes, or one is <see langword="null"/> and the other is not; otherwise, <see langword="false"/>.</returns>
        public static bool operator !=(ValueProcess? left, Process? right)
        {
            return !(left == right);
        }

        /// <summary>
        /// Determines whether one of these is the same process as a process.
        /// </summary>
        /// <param name="left">The process to compare against, which may be <see langword="null"/>.</param>
        /// <param name="right">The process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are the same process, or both are <see langword="null"/>; otherwise, <see langword="false"/>.</returns>
        public static bool operator ==(Process? left, ValueProcess? right)
        {
            return right is not null ? right.IsSameProcess(left) : left is null;
        }

        /// <summary>
        /// Determines whether a process is a different process to one of these.
        /// </summary>
        /// <param name="left">The process to compare against, which may be <see langword="null"/>.</param>
        /// <param name="right">The process, which may be <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the two are different processes, or one is <see langword="null"/> and the other is not; otherwise, <see langword="false"/>.</returns>
        public static bool operator !=(Process? left, ValueProcess? right)
        {
            return !(left == right);
        }

        /// <summary>
        /// Reads the processor time this process has used in kernel mode and in user mode.
        /// </summary>
        /// <param name="privilegedProcessorTime">When this returns, the time used in kernel mode.</param>
        /// <param name="userProcessorTime">When this returns, the time used in user mode.</param>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        private void GetProcessorTimes(out TimeSpan privilegedProcessorTime, out TimeSpan userProcessorTime)
        {
            ObjectDisposedException.ThrowIf(ProcessDisposed, this);
            _ = NativeMethods.GetProcessTimes(SafeHandle, out _, out _, out System.Runtime.InteropServices.ComTypes.FILETIME kernelTime, out System.Runtime.InteropServices.ComTypes.FILETIME userTime);
            privilegedProcessorTime = new(kernelTime.ToLong());
            userProcessorTime = new(userTime.ToLong());
        }

        /// <summary>
        /// Reads the minimum and maximum working set sizes of this process.
        /// </summary>
        /// <param name="minWorkingSet">When this returns, the minimum working set size, in bytes.</param>
        /// <param name="maxWorkingSet">When this returns, the maximum working set size, in bytes.</param>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        private void GetWorkingSetLimits(out nint minWorkingSet, out nint maxWorkingSet)
        {
            ThrowIfExited();
            _ = NativeMethods.GetProcessWorkingSetSizeEx(SafeHandle, out nuint minimumWorkingSetSize, out nuint maximumWorkingSetSize, out _);

            // Reinterpreted rather than converted, as the base reads them, so a 32-bit caller gets 2 GB and over back as negative.
            minWorkingSet = Unsafe.As<nuint, nint>(ref minimumWorkingSetSize);
            maxWorkingSet = Unsafe.As<nuint, nint>(ref maximumWorkingSetSize);
        }

        /// <summary>
        /// Sets the minimum and maximum working set sizes of this process without making either a hard limit, as the base does.
        /// </summary>
        /// <param name="minWorkingSet">The minimum working set size, in bytes.</param>
        /// <param name="maxWorkingSet">The maximum working set size, in bytes.</param>
        private void SetWorkingSetLimits(nint minWorkingSet, nint maxWorkingSet)
        {
            // Reinterpreted as the base passes them, leaving Windows to refuse a negative size.
            _ = NativeMethods.SetProcessWorkingSetSizeEx(SafeHandle, Unsafe.As<nint, nuint>(ref minWorkingSet), Unsafe.As<nint, nuint>(ref maxWorkingSet), 0);
        }

        /// <summary>
        /// Determines whether this process has begun to exit, which its exit code shows before its handle is signalled.
        /// </summary>
        /// <remarks>A process exiting with 259 (STILL_ACTIVE) cannot be told this way from one still running.</remarks>
        /// <returns><see langword="true"/> if the process has an exit code; otherwise, <see langword="false"/>.</returns>
        private bool HasBegunExiting()
        {
            _ = NativeMethods.GetExitCodeProcess(SafeHandle, out uint exitCode);
            return exitCode != (uint)NTSTATUS.STATUS_PENDING.Value;
        }

        /// <summary>
        /// Refuses a wait this process was opened without the right to make.
        /// </summary>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process was opened without the right to wait on it.</exception>
        private void ThrowIfCannotBeWaitedOn()
        {
            if ((AccessRights & PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE) is not PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE)
            {
                throw new UnauthorizedAccessException("The process was opened without the right to wait on it.");
            }
        }

        /// <summary>
        /// Refuses what the base refuses to ask of, or set on, a process that has exited.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        private void ThrowIfExited()
        {
            if (HasExited)
            {
                throw new InvalidOperationException("The process has exited, so the requested information is not available.");
            }
        }

        /// <summary>
        /// Gets when the given process started.
        /// </summary>
        /// <remarks>This is the one thing about a process that tells it apart from a later one given its identifier,
        /// since Windows hands an identifier back out once the process holding it has gone.</remarks>
        /// <param name="hProcess">A handle to the process, opened for at least a limited query.</param>
        /// <returns>The process's creation time, in UTC.</returns>
        private static DateTime GetCreationTimeUtc(SafeProcessHandle hProcess)
        {
            _ = NativeMethods.GetProcessTimes(hProcess, out System.Runtime.InteropServices.ComTypes.FILETIME creationTime, out _, out _, out _);
            return creationTime.ToDateTimeUtc();
        }

        /// <summary>
        /// Retrieves the access rights granted to a specified process handle.
        /// </summary>
        /// <param name="hProcess">A safe handle to the process whose access rights are to be retrieved. The handle must be valid and have
        /// appropriate query permissions.</param>
        /// <returns>A value of type PROCESS_ACCESS_RIGHTS that specifies the access rights granted to the process handle.</returns>
        internal static PROCESS_ACCESS_RIGHTS GetProcessAccessRights(SafeProcessHandle hProcess)
        {
            Span<byte> buf = stackalloc byte[NativeMethods.ObjectInfoClassSizes[OBJECT_INFORMATION_CLASS.ObjectBasicInformation]];
            _ = NativeMethods.NtQueryObject(hProcess, OBJECT_INFORMATION_CLASS.ObjectBasicInformation, buf, out _);
            ref readonly PUBLIC_OBJECT_BASIC_INFORMATION pobi = ref buf.AsReadOnlyStructure<PUBLIC_OBJECT_BASIC_INFORMATION>();
            return (PROCESS_ACCESS_RIGHTS)pobi.GrantedAccess;
        }

        /// <summary>
        /// Opens each process the given snapshot entries describe with every right this caller may have over it, which must
        /// include the right to query limited information.
        /// </summary>
        /// <param name="processInfos">The snapshot entries describing the processes to open.</param>
        /// <returns>The processes that were opened, leaving out any this caller may not query or that have gone, which the caller must dispose of.</returns>
        private static ValueProcess[] GetProcessesBySystemProcessInformation(IEnumerable<SystemProcessInformation> processInfos)
        {
            // Selected rather than yielded, as CA2000 reports whatever a local iterator yields as never disposed.
            static ValueProcess? GetProcess(SystemProcessInformation spi)
            {
                try
                {
                    return GetProcessBySystemProcessInformation(spi);
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
            return [.. processInfos.Select(GetProcess).OfType<ValueProcess>()];
        }

        /// <summary>
        /// Opens the parent a walk has reached, or answers <see langword="null"/> where the walk should end there.
        /// </summary>
        /// <remarks>A parent that cannot be opened ends the walk rather than failing it, as does one that started after
        /// its child, which is a process given the identifier of a parent that has since exited.</remarks>
        /// <param name="parentProcessId">The identifier of the parent to open.</param>
        /// <param name="childCreationTime">When the child this parent was named by started, in UTC.</param>
        /// <param name="parentProcess">When this returns <see langword="true"/>, the parent, which the caller must dispose of.</param>
        /// <param name="creationTime">When this returns <see langword="true"/>, when that parent started, in UTC.</param>
        /// <param name="grandParentProcessId">When this returns <see langword="true"/>, the identifier the walk carries on from.</param>
        /// <returns><see langword="true"/> if the parent was opened and belongs to the walk; otherwise, <see langword="false"/>.</returns>
        private static bool TryOpenParent(uint parentProcessId, DateTime childCreationTime, [NotNullWhen(true)] out ValueProcess? parentProcess, out DateTime creationTime, out uint grandParentProcessId)
        {
            ValueProcess? parentProcessLocal = null;
            try
            {
                parentProcessLocal = GetProcessById(parentProcessId);
                creationTime = parentProcessLocal.StartTimeUtc;
                if (creationTime > childCreationTime)
                {
                    parentProcess = null;
                    grandParentProcessId = default;
                    return false;
                }
                grandParentProcessId = (uint)parentProcessLocal.ParentId;
                parentProcess = parentProcessLocal;
                parentProcessLocal = null;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
            {
                parentProcess = null;
                creationTime = default;
                grandParentProcessId = default;
                return false;
            }
            finally
            {
                parentProcessLocal?.Dispose();
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ValueProcess"/> class around the given handle, for the process the
        /// given snapshot entry describes.
        /// </summary>
        /// <param name="processInfo">The snapshot entry describing the process.</param>
        /// <param name="hProcess">The handle to the process, which this takes ownership of.</param>
        /// <exception cref="ArgumentException">Thrown if the process holding the identifier is not the one the entry describes.</exception>
        private ValueProcess(SystemProcessInformation processInfo, SafeProcessHandle hProcess) : this(processInfo.ProcessId, hProcess)
        {
            if (StartTimeUtc != processInfo.CreateTimeUtc)
            {
                // Not the process described, so what this holds of it is let go before refusing.
                using (this)
                {
                    throw new ArgumentException($"The process with ID [{processInfo.ProcessId.ToString(CultureInfo.InvariantCulture)}] has exited and a different process has started with that ID.", nameof(processInfo));
                }
            }
            ProcessInformation = processInfo;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ValueProcess"/> class around the given handle, reading when the
        /// process started and the rights the handle carries from it.
        /// </summary>
        /// <param name="processId">The identifier of the process.</param>
        /// <param name="hProcess">The handle to the process, which this takes ownership of.</param>
        private ValueProcess(uint processId, SafeProcessHandle hProcess) : this((int)processId, hProcess)
        {
            StartTimeUtc = GetCreationTimeUtc(hProcess);
            AccessRights = GetProcessAccessRights(hProcess);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ValueProcess"/> class around the given handle.
        /// </summary>
        /// <remarks>This is the base constructor for all others. Don't directly call this.</remarks>
        /// <param name="processId">The identifier of the process.</param>
        /// <param name="hProcess">The handle to the process, which this takes ownership of.</param>
        [SuppressMessage("Major Code Smell", "S3366:\"this\" should not be exposed from constructors", Justification = "Reflection is used only to initialize private Process state; the instance is not retained or exposed.")]
        private ValueProcess(int processId, SafeProcessHandle hProcess)
        {
            // Update backing fields, marking disposed of from the outset so that Start() refuses rather than pointing the base at another process.
            ReflectionCache.ProcessIdField.SetValue(this, processId); ReflectionCache.HaveProcessIdField.SetValue(this, value: true);
            _ = ReflectionCache.SetProcessHandleMethod.Invoke(this, [hProcess]);
            ReflectionCache.DisposedField.SetValue(this, value: true);

            // A copy without any rights, which pins the identifier however the handle above is closed.
            using (SafeProcessHandle hCurrentProcess = NativeMethods.GetCurrentProcess())
            {
                _ = NativeMethods.DuplicateHandle(hCurrentProcess, hProcess, hCurrentProcess, out IdentifierPin, 0, bInheritHandle: false, 0);
            }

            // Set remaining properties and fields.
#pragma warning disable CS0618 // Kept only for ProcessDisposed.
            ProcessSafeHandle = hProcess;
#pragma warning restore CS0618
            Id = processId;
        }

        /// <summary>
        /// Gets the exit code this process ended with, once it has gone, as <see cref="HasExited"/> reports it.
        /// </summary>
        /// <remarks>Shadows the base's, which answers as soon as there is an exit code, and which cannot tell one that ended
        /// with 259 (STILL_ACTIVE) from one still running without the right to wait on it: on an MTA thread it throws, and
        /// on an STA thread, as PowerShell's are, it says the process has not exited.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has not exited.</exception>
        public new int ExitCode
        {
            get
            {
                if (!HasExited)
                {
                    throw new InvalidOperationException("The process has not exited, so it has no exit code yet.");
                }
                _ = NativeMethods.GetExitCodeProcess(SafeHandle, out uint exitCode);
                return unchecked((int)exitCode);
            }
        }

        /// <summary>
        /// Gets whether this process has exited.
        /// </summary>
        /// <remarks>Waited on where it was opened with the right to be, so that it has exited once it has gone, where the
        /// base says so as soon as it has an exit code; only then is the base asked too, which then agrees, so that it
        /// records the exit code and raises <see cref="Process.Exited"/> as it would. Otherwise any exit code but 259
        /// (STILL_ACTIVE) says it has, and for 259, which a running process reports too, so does its absence from the
        /// process snapshot, which a process leaves when it exits even while handles still hold it.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        [SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper, which asks the base only once the process has signalled.")]
        public new bool HasExited
        {
            get
            {
                ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                if ((AccessRights & PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE) is PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE)
                {
                    // Held open while the base is asked, as on .NET it reads the raw value, which a handle closed meanwhile would free for reuse.
                    SafeProcessHandle hProcess = SafeHandle;
                    bool hProcessAddRef = false;
                    try
                    {
                        hProcess.DangerousAddRef(ref hProcessAddRef);
                        return NativeMethods.WaitForSingleObject(hProcess, 0) is WAIT_EVENT.WAIT_OBJECT_0 && base.HasExited;
                    }
                    finally
                    {
                        if (hProcessAddRef)
                        {
                            hProcess.DangerousRelease();
                        }
                    }
                }
                _ = NativeMethods.GetExitCodeProcess(SafeHandle, out uint exitCode);
                return exitCode != (uint)NTSTATUS.STATUS_PENDING.Value || !SystemProcessInformation.Enumerate().Any(spi => spi.ProcessId == (uint)Id && spi.CreateTimeUtc == StartTimeUtc);
            }
        }

        /// <summary>
        /// Gets when this process exited, once it has gone, as <see cref="HasExited"/> reports it.
        /// </summary>
        /// <remarks>Shadows the base's, for the same reasons as <see cref="ExitCode"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has not exited.</exception>
        public new DateTime ExitTime
        {
            get
            {
                if (!HasExited)
                {
                    throw new InvalidOperationException("The process has not exited, so it has no exit time yet.");
                }
                _ = NativeMethods.GetProcessTimes(SafeHandle, out _, out System.Runtime.InteropServices.ComTypes.FILETIME exitTime, out _, out _);
                return exitTime.ToDateTime();
            }
        }

        /// <summary>
        /// Gets the value of the handle this was opened with.
        /// </summary>
        /// <remarks>Shadows the base's, which gives the value even once the handle has been closed, by which time Windows may
        /// have handed it to something else.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        public new IntPtr Handle
        {
            get
            {
                ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                return SafeHandle.DangerousGetHandle();
            }
        }

        /// <summary>
        /// Gets the identifier of this process, so that this still knows it once disposed of.
        /// </summary>
        public new int Id { get; }

        /// <summary>
        /// Gets or sets the maximum working set size of this process, in bytes.
        /// </summary>
        /// <remarks>Shadows the base's, for the same reasons as <see cref="PriorityClass"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="ArgumentException">Thrown if the value set is less than the minimum working set size.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if it is set where the process was opened without the right to
        /// set its quota.</exception>
        public new IntPtr MaxWorkingSet
        {
            get
            {
                GetWorkingSetLimits(out _, out nint maxWorkingSet);
                return maxWorkingSet;
            }
            set
            {
                GetWorkingSetLimits(out nint minWorkingSet, out _);
                if (minWorkingSet > value)
                {
                    throw new ArgumentException("The maximum working set size must be no less than the minimum.", nameof(value));
                }
                SetWorkingSetLimits(minWorkingSet, value);
            }
        }

        /// <summary>
        /// Gets or sets the minimum working set size of this process, in bytes.
        /// </summary>
        /// <remarks>Shadows the base's, for the same reasons as <see cref="PriorityClass"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="ArgumentException">Thrown if the value set is greater than the maximum working set size.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if it is set where the process was opened without the right to
        /// set its quota.</exception>
        public new IntPtr MinWorkingSet
        {
            get
            {
                GetWorkingSetLimits(out nint minWorkingSet, out _);
                return minWorkingSet;
            }
            set
            {
                GetWorkingSetLimits(out _, out nint maxWorkingSet);
                if (value > maxWorkingSet)
                {
                    throw new ArgumentException("The minimum working set size must be no greater than the maximum.", nameof(value));
                }
                SetWorkingSetLimits(value, maxWorkingSet);
            }
        }

        /// <summary>
        /// Gets or sets whether Windows may temporarily boost the priority of this process's threads.
        /// </summary>
        /// <remarks>Shadows the base's, for the same reasons as <see cref="PriorityClass"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if it is set where the process was opened without the right to
        /// set its information.</exception>
        public new bool PriorityBoostEnabled
        {
            get
            {
                ThrowIfExited();
                _ = NativeMethods.GetProcessPriorityBoost(SafeHandle, out BOOL disablePriorityBoost);
                return !disablePriorityBoost;
            }
            set
            {
                ThrowIfExited();
                _ = NativeMethods.SetProcessPriorityBoost(SafeHandle, !value);
            }
        }

        /// <summary>
        /// Gets or sets the priority class of this process.
        /// </summary>
        /// <remarks>Shadows the base's, which an MTA thread refuses for a process opened without the right to wait on it,
        /// where an STA thread answers. Read from the process each time, where the base keeps what it read until
        /// <see cref="Process.Refresh()"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="InvalidEnumArgumentException">Thrown if the value set is not a priority class.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if it is set where the process was opened without the right to
        /// set its information.</exception>
        public new ProcessPriorityClass PriorityClass
        {
            get
            {
                ThrowIfExited();
                return (ProcessPriorityClass)NativeMethods.GetPriorityClass(SafeHandle);
            }
            set
            {
                if (!Enum.IsDefined(value))
                {
                    throw new InvalidEnumArgumentException(nameof(value), (int)value, typeof(ProcessPriorityClass));
                }
                ThrowIfExited();
                _ = NativeMethods.SetPriorityClass(SafeHandle, (PROCESS_CREATION_FLAGS)value);
            }
        }

        /// <summary>
        /// Gets the processor time this process has used in kernel mode.
        /// </summary>
        /// <remarks>Shadows the base's, for the same reason as <see cref="TotalProcessorTime"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        public new TimeSpan PrivilegedProcessorTime
        {
            get
            {
                GetProcessorTimes(out TimeSpan privilegedProcessorTime, out _);
                return privilegedProcessorTime;
            }
        }

        /// <summary>
        /// Gets the name of this process, being its image's file name without the .exe extension.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of and was opened by identifier, as the
        /// base would answer for whatever process it has been pointed at since; one opened from a snapshot entry answers from that.</exception>
        public new string ProcessName
        {
            get
            {
                if (ProcessInformation is not null)
                {
                    return ProcessInformation.ProcessName;
                }
                ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                return base.ProcessName;
            }
        }

        /// <summary>
        /// Gets or sets the processors this process's threads may run on.
        /// </summary>
        /// <remarks>Shadows the base's, for the same reasons as <see cref="PriorityClass"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if it is set where the process was opened without the right to
        /// set its information.</exception>
        public new IntPtr ProcessorAffinity
        {
            get
            {
                ThrowIfExited();
                _ = NativeMethods.GetProcessAffinityMask(SafeHandle, out nuint processAffinityMask, out _);

                // Reinterpreted rather than converted, as the base reads it, so a mask with its top processor set comes back negative.
                return Unsafe.As<nuint, nint>(ref processAffinityMask);
            }
            set
            {
                ThrowIfExited();
                nint processAffinityMask = value;

                // Reinterpreted as the base passes it, leaving Windows to refuse a processor the machine lacks.
                _ = NativeMethods.SetProcessAffinityMask(SafeHandle, Unsafe.As<nint, nuint>(ref processAffinityMask));
            }
        }

        /// <summary>
        /// Gets the Terminal Services session this process belongs to.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of and was opened by identifier, as the
        /// base would answer for whatever process it has been pointed at since; one opened from a snapshot entry answers from that.</exception>
        public new int SessionId
        {
            get
            {
                if (ProcessInformation is not null)
                {
                    return (int)ProcessInformation.SessionId;
                }
                ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                return base.SessionId;
            }
        }

        /// <summary>
        /// Gets when this process started, in local time, from the creation time read while its identifier was pinned.
        /// </summary>
        /// <remarks>What a caller holds this up against to tell whether it opened the process it meant to, where it
        /// learned of that process somewhere other than by opening it. Converted each time it is read, so that it agrees
        /// with a time converted alongside it after the machine's zone has changed.</remarks>
        public new DateTime StartTime => StartTimeUtc.ToLocalTime();

        /// <summary>
        /// Gets the processor time this process has used, in kernel mode and user mode together.
        /// </summary>
        /// <remarks>Shadows the base's, which on .NET reads the raw handle, so would answer for whatever a handle closed under
        /// it was handed to next.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        public new TimeSpan TotalProcessorTime
        {
            get
            {
                GetProcessorTimes(out TimeSpan privilegedProcessorTime, out TimeSpan userProcessorTime);
                return privilegedProcessorTime + userProcessorTime;
            }
        }

        /// <summary>
        /// Gets the processor time this process has used in user mode.
        /// </summary>
        /// <remarks>Shadows the base's, for the same reason as <see cref="TotalProcessorTime"/>.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        public new TimeSpan UserProcessorTime
        {
            get
            {
                GetProcessorTimes(out _, out TimeSpan userProcessorTime);
                return userProcessorTime;
            }
        }

        /// <summary>
        /// Gets or sets whether <see cref="Process.Exited"/> is raised when this process exits.
        /// </summary>
        /// <remarks>Turning it on is refused where the process was opened without the right to wait on it, as the wait the
        /// base would register cannot be made: on .NET that ends this process from the thread pool, and on .NET Framework
        /// the event is never raised.</remarks>
        /// <exception cref="ObjectDisposedException">Thrown if it is turned on once this has been disposed of.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if it is turned on where the process was opened without the
        /// right to wait on it.</exception>
        [SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper, which refuses what the base cannot do.")]
        public new bool EnableRaisingEvents
        {
            get => base.EnableRaisingEvents;
            set
            {
                if (value)
                {
                    ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                    if ((AccessRights & PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE) is not PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE)
                    {
                        throw new UnauthorizedAccessException("The process was opened without the right to wait on it, so it cannot raise Exited.");
                    }
                }
                base.EnableRaisingEvents = value;
            }
        }

        /// <summary>
        /// Gets the security identifier (SID) of the owner of this process, which can be asked of a process opened with the right to query its information.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the process refuses this caller its token, as some sandboxed processes do.</exception>
        public SecurityIdentifier OwnerSid
        {
            get
            {
                ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                _ = NativeMethods.OpenProcessToken(SafeHandle, TOKEN_ACCESS_MASK.TOKEN_QUERY, out SafeAccessTokenHandle hToken);
                using (hToken)
                {
                    return TokenUtilities.GetTokenSid(hToken);
                }
            }
        }

        /// <summary>
        /// Gets the identifier of the parent process of this process, which can be asked of a process opened with the right to query its information.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if this has been disposed of, unless it was opened from a snapshot entry, which holds the answer.</exception>
        public int ParentId
        {
            get
            {
                if (ProcessInformation is not null)
                {
                    return (int)ProcessInformation.ParentProcessId;
                }
                ObjectDisposedException.ThrowIf(ProcessDisposed, this);
                Span<byte> buffer = stackalloc byte[Unsafe.SizeOf<PROCESS_BASIC_INFORMATION>()];
                _ = NativeMethods.NtQueryInformationProcess(SafeHandle, PROCESSINFOCLASS.ProcessBasicInformation, buffer, out _);
                ref readonly PROCESS_BASIC_INFORMATION pbi = ref buffer.AsReadOnlyStructure<PROCESS_BASIC_INFORMATION>();
                return (int)pbi.InheritedFromUniqueProcessId;
            }
        }

        /// <summary>
        /// Gets whether the handle this was opened with has been closed, which disposing of this does, as do
        /// <see cref="Process.Close()"/> and <see cref="Process.Start()"/>, and disposing of or disowning <see cref="Process.SafeHandle"/>.
        /// </summary>
#pragma warning disable CS0618 // The one reader it is kept for.
        private bool ProcessDisposed => ProcessSafeHandle.IsClosed;
#pragma warning restore CS0618

        /// <summary>
        /// Whether <see cref="Dispose(bool)"/> has run, which the base's own mark cannot say, as it is set from the outset.
        /// </summary>
        private int DisposeCalled;

        /// <summary>
        /// Gets the access rights the process was opened with, so that this still knows them once disposed of.
        /// </summary>
        private readonly PROCESS_ACCESS_RIGHTS AccessRights;

        /// <summary>
        /// When the process started, in UTC, read while its identifier was pinned, which is what this tells it apart by.
        /// </summary>
        /// <remarks>Compared in UTC, as a local time read before the machine's zone changes differs from one read after.</remarks>
        private readonly DateTime StartTimeUtc;

        /// <summary>
        /// Gets the snapshot entry the process was opened from, if it was opened from one.
        /// </summary>
        /// <remarks>Only what never changes for the life of a process is answered from it, leaving <see cref="Process.Refresh()"/>
        /// nothing to update.</remarks>
        private readonly SystemProcessInformation? ProcessInformation;

        /// <summary>
        /// Gets the handle this was opened with, which the base holds too, so that this can tell when it has been closed.
        /// </summary>
        [Obsolete("Only ProcessDisposed reads this; use SafeHandle, which is this same handle until it has been closed.")]
        private readonly SafeProcessHandle ProcessSafeHandle;

        /// <summary>
        /// A second handle to the process, without any rights, which keeps its identifier from being given to another process
        /// while this is held, however the handle this was opened with is closed.
        /// </summary>
        private readonly SafeFileHandle IdentifierPin;

        /// <summary>
        /// The rights a process is opened with by default, in the order they are asked for: every right this caller may have
        /// over it, then the rights to query limited information and to wait on it, then the right to query alone.
        /// </summary>
        /// <remarks>Each includes the right to query limited information, which is the least a process is opened with.</remarks>
        private static readonly IReadOnlyList<PROCESS_ACCESS_RIGHTS> ProcessAccessCandidates = [
            PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | (PROCESS_ACCESS_RIGHTS)PInvoke.MAXIMUM_ALLOWED,
            PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE,
            PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
        ];

        /// <summary>
        /// A wait handle over a copy of a handle to a process, which is signalled once the process has gone.
        /// </summary>
        /// <remarks>A copy of its own, as the base's is, so that the thread pool's reference to it keeps it open however the
        /// original is closed meanwhile.</remarks>
        internal sealed class ProcessWaitHandle : WaitHandle
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="ProcessWaitHandle"/> class over a copy of the given handle.
            /// </summary>
            /// <param name="hProcess">A handle to the process, opened with the right to wait on it.</param>
            internal ProcessWaitHandle(SafeProcessHandle hProcess)
            {
                using SafeProcessHandle hCurrentProcess = NativeMethods.GetCurrentProcess();
                _ = NativeMethods.DuplicateHandle(hCurrentProcess, hProcess, hCurrentProcess, out SafeFileHandle hWait, 0, bInheritHandle: false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
                using (hWait)
                {
                    SafeWaitHandle = new(hWait.DangerousGetHandle(), ownsHandle: true);
                    hWait.SetHandleAsInvalid();
                }
            }
        }

        /// <summary>
        /// A cache of reflection information used to access private members of the <see cref="Process"/> class.
        /// </summary>
        [SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "This is unfortunately necessary as there is no other way to access these private members.")]
        private static class ReflectionCache
        {
            /// <summary>
            /// Gets the binding flags used to access private members of the <see cref="Process"/> class.
            /// </summary>
            private static readonly BindingFlags BindingFlags = BindingFlags.Instance | BindingFlags.NonPublic;

            /// <summary>
            /// The field that holds the identifier of the process, so that this still knows it once disposed of.
            /// </summary>
            internal static readonly FieldInfo ProcessIdField = typeof(Process).GetField("processId", BindingFlags) ?? typeof(Process).GetField("_processId", BindingFlags) ?? throw new InvalidOperationException("Failed to get the Process.processId field.");

            /// <summary>
            /// Gets the field that indicates whether this process has a valid process identifier, so that this still knows it once disposed of.
            /// </summary>
            internal static readonly FieldInfo HaveProcessIdField = typeof(Process).GetField("haveProcessId", BindingFlags) ?? typeof(Process).GetField("_haveProcessId", BindingFlags) ?? throw new InvalidOperationException("Failed to get the Process.haveProcessId field.");

            /// <summary>
            /// The method that gives a <see cref="Process"/> a handle to stand for.
            /// </summary>
            internal static readonly MethodInfo SetProcessHandleMethod = typeof(Process).GetMethod("SetProcessHandle", BindingFlags) ?? throw new InvalidOperationException("Failed to get the Process.SetProcessHandle method.");

            /// <summary>
            /// The field that marks a <see cref="Process"/> disposed of, which <see cref="Process.Start()"/> refuses to start.
            /// </summary>
            internal static readonly FieldInfo DisposedField = typeof(Process).GetField("disposed", BindingFlags) ?? typeof(Process).GetField("_disposed", BindingFlags) ?? throw new InvalidOperationException("Failed to get the Process.disposed field.");
        }
    }
}
