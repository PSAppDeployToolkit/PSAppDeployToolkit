using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Foundation;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.Security;
using PSADT.ShortcutManagement;
using PSADT.Utilities;
using Windows.Win32.Foundation;
using Windows.Win32.System.JobObjects;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Shell;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Provides methods for launching processes with more control over input/output.
    /// </summary>
    public static class ProcessManager
    {
        /// <summary>
        /// Special exit code used to signal when we're terminating a process due to timeout.
        /// The value is `'PSAppDeployToolkit'.GetHashCode()` under Windows PowerShell 5.1.
        /// </summary>
        public const int TimeoutExitCode = -443_991_205;

        /// <summary>
        /// Launches a new process asynchronously using the specified launch configuration and returns a handle for
        /// process management and monitoring.
        /// </summary>
        /// <remarks>This method supports advanced process launching scenarios, such as running as a
        /// different user, redirecting standard input/output streams, setting process priority, and managing child
        /// processes. It also allows for process cancellation and custom access control. The returned ProcessHandle
        /// enables monitoring process completion and retrieving output streams asynchronously.</remarks>
        /// <param name="launchInfo">An object that specifies the parameters for launching the process, including command line arguments, window
        /// style, user context, input/output redirection, process priority, and other process control options. Cannot
        /// be null.</param>
        /// <returns>A ProcessHandle object that provides access to the launched process and its associated asynchronous task, or
        /// null if the launch was a pure shell action that created no process, such as a document handed to a running
        /// application. A launch that fails throws rather than returning null.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="launchInfo"/> is null.</exception>
        /// <exception cref="FileNotFoundException">Thrown if the file to launch isn't there.</exception>
        /// <exception cref="NotSupportedException">Thrown if no route can get the user's token, or the shell is asked for something it can't do.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process can't be started with the token asked for, or the shell's launch goes
        /// wrong.</exception>
        /// <exception cref="Win32Exception">Thrown if Windows can't start the process, or a more specific exception for its
        /// error.</exception>
        public static ProcessHandle? LaunchAsync(ProcessLaunchInfo launchInfo)
        {
            // Use the shell for any verb, and for anything we needn't capture.
            ArgumentNullException.ThrowIfNull(launchInfo);
            return launchInfo.UseShellExecute && (launchInfo.Verb is not null || !launchInfo.IsCliApplication() || !launchInfo.CreateNoWindow)
                ? LaunchWithShellExecuteExAsync(launchInfo)
                : LaunchWithCreateProcessAsync(launchInfo);
        }

        /// <summary>
        /// Launches a new process asynchronously using the Windows CreateProcess API, applying the specified launch
        /// options and user context.
        /// </summary>
        /// <remarks>This method supports advanced process launch scenarios, such as running under a
        /// different user token, customizing standard input/output/error streams, and controlling window and console
        /// behavior. The process is initially created in a suspended state and then resumed after setup. The process is
        /// released by disposing of the ProcessResult the returned handle's task gives.</remarks>
        /// <param name="launchInfo">An object containing the configuration and parameters for the process to be launched, including file path,
        /// arguments, user context, environment variables, and standard stream handling.</param>
        /// <returns>A handle to the launched process, encapsulated in a ProcessHandle object, which provides access to process
        /// state and standard streams as configured.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the process cannot be started.</exception>
        /// <exception cref="NotSupportedException">Thrown if the specified user context is not supported for process creation.</exception>
        private static ProcessHandle LaunchWithCreateProcessAsync(ProcessLaunchInfo launchInfo)
        {
            // Launch the process using the CreateProcess API and return a handle to the caller.
            ReadOnlyCollection<SE_PRIVILEGE> callerPrivileges = PrivilegeManager.GetPrivileges();
            (SafeProcessHandle hProcess, SafeWaitHandle hThread, uint dwProcessId, string commandLine, bool ownsDebugObject) = CreateProcessApi.CreateProcess(launchInfo, callerPrivileges, out (ProcessReadStream StdOut, ProcessReadStream StdErr, IReadOnlyCollection<string> InterleavedBuffer)? stdOutErrHandles, out ProcessWriteStream? stdInHandle);
            ValueProcess? process = null; bool resumed = false;
            try
            {
                // The debug flag has bypassed IFEO by now, and the process can't run while it remains a debuggee of this thread.
                if (launchInfo.BypassIfeo)
                {
                    try
                    {
                        _ = NativeMethods.DebugActiveProcessStop(dwProcessId);
                    }
                    finally
                    {
                        if (ownsDebugObject)
                        {
                            ReleaseDebugObject();
                        }
                    }
                }

                // Until the handle owns it, a failure ends the process here.
                process = ValueProcess.GetProcessByIdAndHandle(dwProcessId, hProcess);
                ProcessHandle handle = new(launchInfo, process, commandLine, callerPrivileges, stdOutErrHandles, stdInHandle, () =>
                {
                    using (hThread)
                    {
                        _ = NativeMethods.ResumeThread(hThread);
                        resumed = true;
                    }
                });
                process = null;
                return handle;
            }
            catch (Exception ex)
            {
                using (stdOutErrHandles?.StdOut)
                using (stdOutErrHandles?.StdErr)
                using (stdInHandle)
                using (hProcess)
                using (hThread)
                {
                    if (!resumed)
                    {
                        TerminateFailedLaunch(hProcess);
                    }
                    ExceptionDispatchInfo.Capture(ex).Throw();
                    throw;
                }
            }
            finally
            {
                process?.Dispose();
            }
        }

        /// <summary>
        /// Starts a new process using ShellExecuteEx with the specified launch parameters and returns a handle to the
        /// created process, or null if the operation is a pure shell action.
        /// </summary>
        /// <remarks>Where a job object or access control is wanted and the shell creates the process itself, it is held
        /// suspended until they are in place, so nothing it starts can escape them. The process is released by disposing of
        /// the ProcessResult the returned handle's task gives.</remarks>
        /// <param name="launchInfo">An object containing the parameters required to launch the process, including file path, arguments, working
        /// directory, window style, and other process options.</param>
        /// <returns>A handle to the started process if the process was successfully created; otherwise, null if the operation
        /// was a pure shell action and no process was started.</returns>
        /// <exception cref="NotSupportedException">Thrown if the RunAsActiveUser property of launchInfo is set, as running as a different user is not supported
        /// with ShellExecuteEx.</exception>
        private static ProcessHandle? LaunchWithShellExecuteExAsync(ProcessLaunchInfo launchInfo)
        {
            // Throw if RunAsActiveUser is populated as it's not supported.
            if (!(launchInfo.RunAsActiveUser is null || launchInfo.RunAsActiveUser == AccountUtilities.CallerRunAsActiveUser))
            {
                throw new NotSupportedException("Running as a different user is not supported with ShellExecuteEx.");
            }

            // Launch through the shell. A pure shell action, such as a document handed to a running application, yields no process.
            (SafeProcessHandle? hProcess, bool suspended) = ShellExecuteExApi.ShellExecuteEx(launchInfo);
            if (hProcess is null)
            {
                ClientServerUtilities.SetOperationSuccessFlag();
                return null;
            }

            // Finalise the process creation. A failure ends the process only while it's still suspended.
            ValueProcess? process = null;
            try
            {
                process = ValueProcess.GetProcessByIdAndHandle(NativeMethods.GetProcessId(hProcess), hProcess);
                ProcessHandle handle = new(launchInfo, process, launchInfo.MakeCommandLine(), () =>
                {
                    if (suspended)
                    {
                        _ = NativeMethods.NtResumeProcess(hProcess);
                        suspended = false;
                    }
                });
                process = null;
                return handle;
            }
            catch (Exception ex)
            {
                using (hProcess)
                {
                    if (suspended)
                    {
                        TerminateFailedLaunch(hProcess);
                    }
                    ExceptionDispatchInfo.Capture(ex).Throw();
                    throw;
                }
            }
            finally
            {
                process?.Dispose();
            }
        }

        /// <summary>
        /// Ends the process of a launch that failed after creating it, so the failure never leaves it running or suspended.
        /// </summary>
        /// <param name="hProcess">The process to end.</param>
        private static void TerminateFailedLaunch(SafeProcessHandle hProcess)
        {
            try
            {
                _ = NativeMethods.TerminateProcess(hProcess, uint.MaxValue);
            }
            catch
            {
                return;
                throw;
            }
        }

        /// <summary>
        /// Releases the calling thread's debug object once a launch that bypassed image file execution options is over,
        /// which also ends a process still attached to it, as the object was created to kill what it holds when closed.
        /// </summary>
        /// <remarks>CreateProcess leaves the object in the creating thread's environment block, where it would otherwise stay for the life of the
        /// thread. It is only for an object the launch created: CreateProcess attaches to one the thread already has, and closing that would end
        /// everything else attached to it.</remarks>
        private static void ReleaseDebugObject()
        {
            HANDLE debugObject = NativeMethods.DbgUiGetThreadDebugObject();
            if (!debugObject.IsNull)
            {
                NativeMethods.DbgUiSetThreadDebugObject(HANDLE.Null);
                using SafeFileHandle handle = new(debugObject, ownsHandle: true);
            }
        }

        /// <summary>
        /// Contains helper methods for creating processes using the Windows CreateProcess API.
        /// </summary>
        private static class CreateProcessApi
        {
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD002:Avoid problematic synchronous waits", Justification = "We cannot refactor this method to be async at this stage.")]
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Critical Code Smell", "S5034:\"ValueTask\" should be consumed correctly", Justification = "https://github.com/SonarSource/sonar-dotnet/issues/6779")]
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls, even when the calling method must become async", Justification = "VSTHRD002")]
            internal static (SafeProcessHandle, SafeWaitHandle, uint, string, bool) CreateProcess(ProcessLaunchInfo launchInfo, ReadOnlyCollection<SE_PRIVILEGE> callerPrivileges, out (ProcessReadStream StdOut, ProcessReadStream StdErr, IReadOnlyCollection<string> InterleavedBuffer)? stdOutErrHandles, out ProcessWriteStream? stdInHandle)
            {
                // Perform initial setup and get started with the process creation. Only a debug object this launch creates is released
                // afterwards, by the caller or here on failure, as CreateProcess attaches the process to one the thread already has.
                bool ownsDebugObject = launchInfo.BypassIfeo && NativeMethods.DbgUiGetThreadDebugObject().IsNull;
                stdOutErrHandles = null; stdInHandle = null; ProcessReadStream? stdOutHandle = null;
                try
                {
                    // Set up the startup information for the process.
                    PROCESS_INFORMATION pi; STARTUPINFOW startupInfo = new()
                    {
                        cb = (uint)Unsafe.SizeOf<STARTUPINFOW>(),
                    };
                    // A command line taken as given stays in our process group.
                    PROCESS_CREATION_FLAGS creationFlags = ((PROCESS_CREATION_FLAGS?)launchInfo.PriorityClass ?? 0) |
                        (launchInfo.BypassIfeo ? PROCESS_CREATION_FLAGS.DEBUG_ONLY_THIS_PROCESS : 0) |
                        PROCESS_CREATION_FLAGS.CREATE_UNICODE_ENVIRONMENT |
                        (launchInfo.HasCommandLine ? 0 : PROCESS_CREATION_FLAGS.CREATE_NEW_PROCESS_GROUP) |
                        PROCESS_CREATION_FLAGS.CREATE_SEPARATE_WOW_VDM |
                        PROCESS_CREATION_FLAGS.CREATE_SUSPENDED;

                    // Set up the window style if the caller's provided a value.
                    if (launchInfo.WindowStyle?.ToShowWindowCmd() is SHOW_WINDOW_CMD wShowWindow)
                    {
                        startupInfo.wShowWindow = (ushort)wShowWindow;
                        startupInfo.dwFlags |= STARTUPINFOW_FLAGS.STARTF_USESHOWWINDOW;
                    }

                    // We must create a console window for console apps when the window is shown.
                    // A command line taken as given passes through on our own console instead.
                    if (launchInfo.IsCliApplication())
                    {
                        if (launchInfo.CreateNoWindow)
                        {
                            // If STARTF_USESHOWWINDOW is set, a console app showing UI elements
                            // won't appear. Because we have CREATE_NO_WINDOW, the console window
                            // (aka. the window we actually want hidden) will be hidden as expected.
                            startupInfo.dwFlags |= STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES;
                            startupInfo.dwFlags &= ~STARTUPINFOW_FLAGS.STARTF_USESHOWWINDOW;
                            creationFlags |= PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW;
                        }
                        else if (!launchInfo.HasCommandLine)
                        {
                            creationFlags |= PROCESS_CREATION_FLAGS.CREATE_NEW_CONSOLE;
                        }
                    }

                    // Input given to a windowed image goes through pipes as well.
                    if (launchInfo.StandardInput.Count > 0)
                    {
                        startupInfo.dwFlags |= STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES;
                    }

                    // Set up required stdio stuff if we're configured to capture these streams.
                    List<nint> handlesToInherit = [.. launchInfo.HandlesToInherit]; bool hasExternalHandles = handlesToInherit.Count > 0;
                    if ((startupInfo.dwFlags & STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES) is STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES)
                    {
                        ConcurrentQueue<string> interleavedData = [];
                        if (launchInfo.StandardInput.Count > 0)
                        {
                            (startupInfo.hStdInput, stdInHandle) = CreateWritePipe(launchInfo.StandardInput, launchInfo.StreamEncoding);
                            handlesToInherit.Add(startupInfo.hStdInput);
                        }
                        (startupInfo.hStdOutput, stdOutHandle) = CreateReadPipe(interleavedData, launchInfo.StreamEncoding);
                        (startupInfo.hStdError, ProcessReadStream stdErrHandle) = CreateReadPipe(interleavedData, launchInfo.StreamEncoding);
                        handlesToInherit.Add(startupInfo.hStdOutput); handlesToInherit.Add(startupInfo.hStdError);
                        stdOutErrHandles = (stdOutHandle, stdErrHandle, interleavedData);
                    }

                    // Attempt to launch the process with the specified user's token if the necessary information was provided, otherwise just directly create the process.
                    Span<char> commandSpan = launchInfo.MakeCommandLine(nullTerminated: true).ToCharArray();
                    if (launchInfo.RunAsActiveUser?.Equals(AccountUtilities.CallerRunAsActiveUser) is false)
                    {
                        // Start the process with the user's token. Without creating an environment block, the process will take on the environment of the SYSTEM account.
                        if (!TokenManager.CanGetUserPrimaryToken(launchInfo.RunAsActiveUser.SessionId))
                        {
                            throw new NotSupportedException("Cannot retrieve the necessary user token as no acquisition route is available in this execution context.");
                        }
                        using SafeAccessTokenHandle hPrimaryToken = TokenManager.GetUserPrimaryTokenAsync(launchInfo.RunAsActiveUser, launchInfo.ElevatedTokenType ?? ElevatedTokenType.None, launchInfo.UIAccess).AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
                        _ = NativeMethods.CreateEnvironmentBlock(out SafeEnvironmentBlockHandle lpEnvironment, hPrimaryToken, launchInfo.InheritEnvironmentVariables);
                        using (lpEnvironment)
                        {
                            // Pin a copy without the loader variables, under a handle that frees nothing.
                            using SafePinnedGCHandle? pinnedEnvironment = launchInfo.RemoveClrLoaderVariables ? SafePinnedGCHandle.Alloc(RemoveClrLoaderVariables(lpEnvironment)) : null;
                            using SafeEnvironmentBlockHandle? strippedEnvironment = pinnedEnvironment is not null ? new(pinnedEnvironment.DangerousGetHandle(), ownsHandle: false) : null;
                            unsafe
                            {
                                fixed (char* pDesktop = @"winsta0\default")
                                {
                                    startupInfo.lpDesktop = new(pDesktop);
                                    _ = CreateProcessUsingToken(hPrimaryToken, callerPrivileges, launchInfo.FilePath, ref commandSpan, handlesToInherit, hasExternalHandles, creationFlags, strippedEnvironment ?? lpEnvironment, launchInfo.WorkingDirectory?.FullName, launchInfo.RunAsInvoker, in startupInfo, out pi);
                                }
                            }
                        }
                    }
                    else if (AccountUtilities.CallerIsAdmin && (launchInfo.ElevatedTokenType is ElevatedTokenType.None || (launchInfo.UIAccess && AccountUtilities.CallerIsLoggedOnUser && TokenManager.CanGetUserPrimaryToken(AccountUtilities.CallerSessionId) && ((!hasExternalHandles && CanUseCreateProcessWithToken(isCallerToken: true, callerPrivileges, commandSpan) is CreateProcessUsingTokenStatus.OK) || CanUseCreateProcessAsUser(isCallerToken: true, callerPrivileges) is CreateProcessUsingTokenStatus.OK))))
                    {
                        // We're running elevated but have been asked to de-elevate.
                        if (!AccountUtilities.CallerIsLoggedOnUser)
                        {
                            throw new InvalidOperationException("Cannot create process using unelevated token when running in a different user's session.");
                        }
                        if (!TokenManager.CanGetUserPrimaryToken(AccountUtilities.CallerSessionId))
                        {
                            throw new NotSupportedException("Cannot retrieve the necessary user token as no acquisition route is available in this execution context.");
                        }
                        using SafeAccessTokenHandle hPrimaryToken = TokenManager.GetUserPrimaryTokenAsync(AccountUtilities.CallerRunAsActiveUser, launchInfo.ElevatedTokenType ?? ElevatedTokenType.HighestMandatory, launchInfo.UIAccess).AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
                        // CreateProcessWithToken would give the profile's environment without it.
                        using SafePinnedGCHandle pinnedEnvironment = SafePinnedGCHandle.Alloc(EnvironmentUtilities.GetEnvironmentBlock());
                        using SafeEnvironmentBlockHandle callerEnvironment = new(pinnedEnvironment.DangerousGetHandle(), ownsHandle: false);
                        _ = CreateProcessUsingToken(hPrimaryToken, callerPrivileges, launchInfo.FilePath, ref commandSpan, handlesToInherit, hasExternalHandles, creationFlags, callerEnvironment, launchInfo.WorkingDirectory?.FullName, launchInfo.RunAsInvoker, in startupInfo, out pi);
                    }
                    else
                    {
                        // No username was specified and we weren't asked to de-elevate, so we're just creating the process as this current user as-is.
                        if (launchInfo.RunAsInvoker || handlesToInherit.Count > 0)
                        {
                            (STARTUPINFOEXW startupInfoEx, SafeProcThreadAttributeListHandle hAttributeList) = CreateStartupInfoEx(in startupInfo, handlesToInherit, forceBreakaway: false, launchInfo.RunAsInvoker || launchInfo.UIAccess, out SafePinnedGCHandle pinnedValues);
                            using (hAttributeList)
                            using (pinnedValues)
                            {
                                _ = NativeMethods.CreateProcess(launchInfo.ApplicationName, ref commandSpan, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: true, creationFlags | PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT, lpEnvironment: null, launchInfo.WorkingDirectory?.FullName, in startupInfoEx, out pi);
                            }
                        }
                        else
                        {
                            _ = NativeMethods.CreateProcess(launchInfo.ApplicationName, ref commandSpan, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, creationFlags, lpEnvironment: null, launchInfo.WorkingDirectory?.FullName, in startupInfo, out pi);
                        }
                    }
                    return (new(pi.hProcess, ownsHandle: true), new(pi.hThread, ownsHandle: true), pi.dwProcessId, commandSpan.ToString(), ownsDebugObject);
                }
                catch (Exception ex)
                {
                    using (stdOutHandle)
                    using (stdOutErrHandles?.StdErr)
                    using (stdInHandle)
                    {
                        if (ownsDebugObject)
                        {
                            ReleaseDebugObject();
                        }
                        ExceptionDispatchInfo.Capture(ex).Throw();
                        throw;
                    }
                }
                finally
                {
                    stdOutHandle?.DisposeLocalCopyOfClientHandle();
                    stdOutErrHandles?.StdErr.DisposeLocalCopyOfClientHandle();
                    stdInHandle?.DisposeLocalCopyOfClientHandle();
                }
            }

            /// <summary>
            /// Copies an environment block without the variables that have .NET load code into the process.
            /// </summary>
            /// <remarks>COR_*, COMPlus_*, APPDOMAIN_MANAGER_*, CORECLR_* and DOTNET_* can name a profiler, a startup hook or an
            /// application domain manager, which an elevated client would load from values its user can set.</remarks>
            /// <param name="environment">The environment block to copy, a run of null-terminated strings ending at an empty one.</param>
            /// <returns>The copy, ending at an empty string as the original does.</returns>
            private static char[] RemoveClrLoaderVariables(SafeEnvironmentBlockHandle environment)
            {
                // Internal helper to tell a variable that has .NET load code into the process.
                static bool IsClrLoaderVariable(ReadOnlySpan<char> entry)
                {
                    return entry.StartsWith("COR_", StringComparison.OrdinalIgnoreCase)
                        || entry.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase)
                        || entry.StartsWith("APPDOMAIN_MANAGER_", StringComparison.OrdinalIgnoreCase)
                        || entry.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase)
                        || entry.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase);
                }

                bool environmentAddRef = false;
                try
                {
                    environment.DangerousAddRef(ref environmentAddRef);
                    unsafe
                    {
                        // Measure the block up to the empty string that ends it.
                        char* start = (char*)environment.DangerousGetHandle();
                        int length = 0;
                        while (start[length] is not '\0' || start[length + 1] is not '\0')
                        {
                            length++;
                        }

                        // Copy every string but the loader variables, leaving the rest of the copy as the terminators.
                        ReadOnlySpan<char> block = new(start, length + 1);
                        char[] copy = new char[length + 2];
                        int written = 0;
                        while (!block.IsEmpty)
                        {
                            int end = block.IndexOf('\0');
                            if (!IsClrLoaderVariable(block[..end]))
                            {
                                block[..end].CopyTo(copy.AsSpan(written));
                                written += end + 1;
                            }
                            block = block[(end + 1)..];
                        }
                        return copy;
                    }
                }
                finally
                {
                    if (environmentAddRef)
                    {
                        environment.DangerousRelease();
                    }
                }
            }

            /// <summary>
            /// Creates a read pipe server stream and a task, run on a thread of its own, that consumes output from the child process.
            /// </summary>
            /// <remarks>An anonymous pipe has no overlapped mode, so an asynchronous read would only park a thread-pool thread
            /// in ReadFile for the life of the process. A dedicated thread costs the same and starves nothing.</remarks>
            /// <param name="interleaved">The shared interleaved output buffer.</param>
            /// <param name="encoding">The text encoding for the stream.</param>
            /// <returns>The client handle for the process to write to, and the stream reading what it writes.</returns>
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls, even when the calling method must become async", Justification = "The read is meant to block: an anonymous pipe has no overlapped mode, so the asynchronous read would only block a thread-pool thread, and this thread is the pipe's own.")]
            private static (HANDLE, ProcessReadStream) CreateReadPipe(ConcurrentQueue<string> interleaved, Encoding encoding)
            {
                AnonymousPipeServerStream stream = new(PipeDirection.In, HandleInheritability.Inheritable);
                ConcurrentQueue<string> output = [];
                async Task ReadToEndAsync()
                {
                    using (stream)
                    {
                        await Task.Factory.StartNew(() =>
                        {
                            using StreamReader reader = new(new EndOfStreamLatchingStream(stream), encoding);
                            while (reader.ReadLine()?.TrimEnd() is string line)
                            {
                                interleaved.Enqueue(line);
                                output.Enqueue(line);
                            }
                        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
                    }
                }
                try
                {
                    return ((HANDLE)stream.ClientSafePipeHandle.DangerousGetHandle(), new(stream, ReadToEndAsync(), output));
                }
                catch (Exception ex)
                {
                    using (stream)
                    {
                        ExceptionDispatchInfo.Capture(ex).Throw();
                        throw;
                    }
                }
            }

            /// <summary>
            /// Creates a write pipe server stream and a task, run on a thread of its own, that writes stdin data to the child process.
            /// </summary>
            /// <remarks>A write blocks whenever the pipe is full and the process is slow to read, so it is kept off the thread pool for the same reason as a read.</remarks>
            /// <param name="input">The input lines to write.</param>
            /// <param name="encoding">The text encoding for the stream.</param>
            /// <returns>The client handle for the process to read from, and the stream writing to it.</returns>
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls, even when the calling method must become async", Justification = "The write is meant to block: it waits on the process reading a full pipe, and this thread is the pipe's own rather than one of the pool's.")]
            private static (HANDLE, ProcessWriteStream) CreateWritePipe(IReadOnlyList<string> input, Encoding encoding)
            {
                AnonymousPipeServerStream stream = new(PipeDirection.Out, HandleInheritability.Inheritable);
                async Task WriteToEndAsync()
                {
                    using (stream)
                    {
                        await Task.Factory.StartNew(() =>
                        {
                            try
                            {
                                using StreamWriter writer = new(stream, encoding.GetPreamble().Length is 0 ? encoding : encoding switch
                                {
                                    UnicodeEncoding => new UnicodeEncoding(bigEndian: encoding.CodePage is 1201, byteOrderMark: false),
                                    UTF32Encoding => new UTF32Encoding(bigEndian: encoding.CodePage is 12001, byteOrderMark: false),
                                    UTF8Encoding => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                                    _ => encoding,
                                });
                                foreach (string line in input)
                                {
                                    writer.WriteLine(line);
                                }
                            }
                            catch (IOException)
                            {
                                // The child process didn't read all input before exiting.
                            }
                            catch (OperationCanceledException)
                            {
                                // The write was stopped once the process had ended.
                            }
                        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
                    }
                }
                try
                {
                    return ((HANDLE)stream.ClientSafePipeHandle.DangerousGetHandle(), new(stream, WriteToEndAsync()));
                }
                catch (Exception ex)
                {
                    using (stream)
                    {
                        ExceptionDispatchInfo.Capture(ex).Throw();
                        throw;
                    }
                }
            }

            /// <summary>
            /// Creates a STARTUPINFOEX structure with the specified process thread attributes.
            /// </summary>
            /// <remarks>This method allocates and initializes a STARTUPINFOEX structure with the specified
            /// attributes. The attribute list can include handle inheritance lists and extended process creation flags.
            /// The caller is responsible for disposing of the returned attribute list handle and the pinned values.</remarks>
            /// <param name="startupInfo">The base STARTUPINFOW structure to extend.</param>
            /// <param name="handlesToInherit">An array of handles that the child process should inherit.</param>
            /// <param name="forceBreakaway">If true, adds the EXTENDED_PROCESS_CREATION_FLAG_FORCE_BREAKAWAY attribute.</param>
            /// <param name="runAsInvoker">If true, adds the EXTENDED_PROCESS_CREATION_FLAG_FORCELUA attribute.</param>
            /// <param name="pinnedValues">When this method returns, contains the pinned handles and extended flags the attributes point at.
            /// Dispose of it once the process is created.</param>
            /// <returns>A tuple containing the STARTUPINFOEXW structure and the SafeProcThreadAttributeListHandle.</returns>
            /// <exception cref="InvalidOperationException">Thrown if no attributes are specified.</exception>
            /// <exception cref="Win32Exception">Thrown if the attribute list can't be made or updated, or a more specific exception for its error.</exception>
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There is no zero value for the enums in question.")]
            private static (STARTUPINFOEXW, SafeProcThreadAttributeListHandle) CreateStartupInfoEx(in STARTUPINFOW startupInfo, List<nint> handlesToInherit, bool forceBreakaway, bool runAsInvoker, out SafePinnedGCHandle pinnedValues)
            {
                // Calculate the number of attributes needed.
                bool hasHandleInheritance = handlesToInherit.Count > 0;
                uint attributeCount = 0;
                if (hasHandleInheritance)
                {
                    attributeCount++;
                }
                if (forceBreakaway || runAsInvoker)
                {
                    attributeCount++;
                }

                // Validate that at least one attribute is specified.
                if (attributeCount == 0)
                {
                    throw new InvalidOperationException("At least one attribute must be specified.");
                }

                // Allocate the attribute list.
                SafeProcThreadAttributeListHandle hAttributeList = SafeProcThreadAttributeListHandle.Alloc(attributeCount);
                try
                {
                    // Windows reads what the attributes point at until the list is gone.
                    bool hasExtendedFlags = forceBreakaway || runAsInvoker;
                    nint[] values = new nint[handlesToInherit.Count + (hasExtendedFlags ? 1 : 0)];
                    handlesToInherit.CopyTo(values);
                    pinnedValues = SafePinnedGCHandle.Alloc(values);
                    try
                    {
                        // Add the handle list attribute if handles to inherit were specified.
                        nint valuesPtr = pinnedValues.DangerousGetHandle();
                        if (hasHandleInheritance)
                        {
                            // The handle list needs to be passed as a pointer to an array of handles.
                            int handleListSize = handlesToInherit.Count * IntPtr.Size;
                            unsafe
                            {
                                _ = hAttributeList.Update(PROC_THREAD_ATTRIBUTE.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, new(NativeMethods.ToPointer(valuesPtr), handleListSize));
                            }
                        }

                        // Add extended flags attribute if force breakaway is requested.
                        if (hasExtendedFlags)
                        {
                            EXTENDED_PROCESS_CREATION_FLAG extendedFlags = runAsInvoker ? EXTENDED_PROCESS_CREATION_FLAG.EXTENDED_PROCESS_CREATION_FLAG_FORCELUA : 0;
                            if (forceBreakaway)
                            {
                                PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeTcbPrivilege);
                                extendedFlags |= EXTENDED_PROCESS_CREATION_FLAG.EXTENDED_PROCESS_CREATION_FLAG_FORCE_BREAKAWAY;
                            }

                            // The flags fill the first four bytes of the last slot.
                            values[^1] = (nint)(uint)extendedFlags;
                            unsafe
                            {
                                _ = hAttributeList.Update(PROC_THREAD_ATTRIBUTE.PROC_THREAD_ATTRIBUTE_EXTENDED_FLAGS, new((byte*)NativeMethods.ToPointer(valuesPtr) + (handlesToInherit.Count * IntPtr.Size), sizeof(uint)));
                            }
                        }

                        // Create the STARTUPINFOEXW structure.
                        STARTUPINFOEXW startupInfoEx = new() { StartupInfo = startupInfo };
                        startupInfoEx.StartupInfo.cb = (uint)Unsafe.SizeOf<STARTUPINFOEXW>();
                        startupInfoEx.lpAttributeList = (LPPROC_THREAD_ATTRIBUTE_LIST)hAttributeList.DangerousGetHandle();
                        return (startupInfoEx, hAttributeList);
                    }
                    catch (Exception ex)
                    {
                        using (pinnedValues)
                        {
                            ExceptionDispatchInfo.Capture(ex).Throw();
                            throw;
                        }
                    }
                }
                catch (Exception ex)
                {
                    using (hAttributeList)
                    {
                        ExceptionDispatchInfo.Capture(ex).Throw();
                        throw;
                    }
                }
            }

            /// <summary>
            /// Determines whether the current process can use the CreateProcessAsUser function.
            /// </summary>
            /// <param name="isCallerToken">true if the token being evaluated represents the current caller; false if it represents a different user or security context.</param>
            /// <param name="callerPrivilges">The privileges of the caller.</param>
            /// <remarks>This method checks if the current process has the necessary privileges and conditions
            /// to use the CreateProcessAsUser function. It verifies the presence of specific privileges and evaluates
            /// whether the process is part of a job object that allows breakaway.</remarks>
            /// <returns><see langword="true"/> if the process can use CreateProcessAsUser; otherwise, <see langword="false"/>.</returns>
            private static CreateProcessUsingTokenStatus CanUseCreateProcessAsUser(bool isCallerToken, ReadOnlyCollection<SE_PRIVILEGE> callerPrivilges)
            {
                // Test whether the caller has the required privileges to use CreateProcessAsUser.
                if (!callerPrivilges.Contains(SE_PRIVILEGE.SeIncreaseQuotaPrivilege))
                {
                    return CreateProcessUsingTokenStatus.SeIncreaseQuotaPrivilege;
                }
                if (!callerPrivilges.Contains(SE_PRIVILEGE.SeAssignPrimaryTokenPrivilege))
                {
                    return CreateProcessUsingTokenStatus.SeAssignPrimaryTokenPrivilege;
                }

                // Perform common job object checks.
                return CanCreateProcessUsingToken(isCallerToken, callerPrivilges);
            }

            /// <summary>
            /// Determines whether the current process has the necessary privileges to use the CreateProcessWithToken
            /// function.
            /// </summary>
            /// <param name="isCallerToken">true if the token being evaluated represents the current caller; false if it represents a different user or security context.</param>
            /// <param name="callerPrivilges">The privileges of the caller.</param>
            /// <param name="commandLine">The command line to be executed.</param>
            /// <returns><see langword="true"/> if the current process has the SeImpersonatePrivilege; otherwise, <see
            /// langword="false"/>.</returns>
            private static CreateProcessUsingTokenStatus CanUseCreateProcessWithToken(bool isCallerToken, ReadOnlyCollection<SE_PRIVILEGE> callerPrivilges, ReadOnlySpan<char> commandLine)
            {
                // If the command line exceeds 1024 characters, we can't use CreateProcessWithToken at all.
                if (commandLine.Length > 1024)
                {
                    return CreateProcessUsingTokenStatus.CommandLineTooLong;
                }

                // Test whether the caller has the required privileges to use CreateProcessWithToken.
                if (!callerPrivilges.Contains(SE_PRIVILEGE.SeImpersonatePrivilege))
                {
                    return CreateProcessUsingTokenStatus.SeImpersonatePrivilege;
                }

                // If the service is disabled, we cannot use CreateProcessWithToken. This
                // property will fail if the service is not found, so catch that as well.
                using ServiceController serviceController = new("seclogon");
                try
                {
                    if (serviceController.StartType is ServiceStartMode.Disabled)
                    {
                        return CreateProcessUsingTokenStatus.SecLogonServiceDisabled;
                    }
                }
                catch
                {
                    return CreateProcessUsingTokenStatus.SecLogonServiceNotFound;
                    throw;
                }

                // Perform common job object checks.
                return CanCreateProcessUsingToken(isCallerToken, callerPrivilges);
            }

            /// <summary>
            /// Determines whether the current process can create a new process using a specified security token, based on
            /// job object and privilege constraints.
            /// </summary>
            /// <remarks>This method checks whether the process is running within a job object and whether the
            /// necessary job object limits and privileges are present to allow process creation using a different token. If
            /// the process is restricted by job object settings or lacks the required privileges, the returned status will
            /// indicate the specific limitation.</remarks>
            /// <param name="isCallerToken">true to indicate that the token represents the current caller; false if the token represents a different
            /// user or security context.</param>
            /// <param name="callerPrivilges">A read-only collection of the privileges held by the caller, used to determine if specific
            /// privileges are present that may allow process creation even when job object restrictions are in place.</param>
            /// <returns>A CreateProcessUsingTokenStatus value indicating whether process creation is permitted, or the reason it is
            /// not allowed.</returns>
            private static CreateProcessUsingTokenStatus CanCreateProcessUsingToken(bool isCallerToken, ReadOnlyCollection<SE_PRIVILEGE> callerPrivilges)
            {
                // Test whether the token's SID is the same as the caller's SID.
                // If it is, the following job object checks are not necessary.
                if (isCallerToken)
                {
                    return CreateProcessUsingTokenStatus.OK;
                }

                // Test whether the process is part of an existing job object.
                using (SafeProcessHandle hProcess = NativeMethods.GetCurrentProcess())
                {
                    _ = NativeMethods.IsProcessInJob(hProcess, out BOOL inJob);
                    if (!inJob)
                    {
                        return CreateProcessUsingTokenStatus.OK;
                    }
                }

                // Since we're part of a job object, we need to check if the job has the JOB_OBJECT_LIMIT_BREAKAWAY_OK flag set.
                Span<byte> lpJobObjectInformation = stackalloc byte[Unsafe.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()];
                _ = NativeMethods.QueryInformationJobObject(JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, lpJobObjectInformation, out _);
                ref readonly JOBOBJECT_EXTENDED_LIMIT_INFORMATION jobObjectInfo = ref lpJobObjectInformation.AsReadOnlyStructure<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                if (!((jobObjectInfo.BasicLimitInformation.LimitFlags & JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK) is JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK || (jobObjectInfo.BasicLimitInformation.LimitFlags & JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_BREAKAWAY_OK) is JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_BREAKAWAY_OK))
                {
                    return !callerPrivilges.Contains(SE_PRIVILEGE.SeTcbPrivilege) ? CreateProcessUsingTokenStatus.SeTcbPrivilege : CreateProcessUsingTokenStatus.JobBreakawayNotPermitted;
                }

                // If we're here, everything we need to be able to use CreateProcessAsUser() is available.
                return CreateProcessUsingTokenStatus.OK;
            }

            /// <summary>
            /// Creates a new process using the specified primary token and command line.
            /// </summary>
            /// <remarks>This method attempts to create a process using <c language="csharp">CreateProcessAsUser</c> if
            /// possible, falling back to <c language="csharp">CreateProcessWithToken</c> if necessary. It requires specific privileges to be
            /// enabled, such as <c language="csharp">SeIncreaseQuotaPrivilege</c> and <c language="csharp">SeAssignPrimaryTokenPrivilege</c>.</remarks>
            /// <param name="hPrimaryToken">The primary token representing the user context under which the process will be created.</param>
            /// <param name="callerPrivilges">A read-only collection of the privileges held by the caller, used to determine if specific
            /// privileges are present that may allow process creation even when job object restrictions are in place.</param>
            /// <param name="filePath">The fully qualified path to the executable file for the new process.</param>
            /// <param name="commandLine">The command line to be executed by the new process.</param>
            /// <param name="handlesToInherit">An array of specific handles that the child process should inherit. When specified,
            /// a STARTUPINFOEX with PROC_THREAD_ATTRIBUTE_HANDLE_LIST is used to limit inheritance to these handles only.</param>
            /// <param name="hasExternalHandles">Indicates whether there are any external handles to inherit, which would require
            /// the use of CreateProcessAsUser even if the caller token is the same as the current process token.</param>
            /// <param name="creationFlags">Flags that control the priority class and the creation of the process.</param>
            /// <param name="lpEnvironment">A handle to the environment block for the new process. Can be <see langword="null"/> to use the environment
            /// of the calling process.</param>
            /// <param name="workingDirectory">The full path to the current directory for the process. Can be <see langword="null"/> to use the current
            /// directory of the calling process.</param>
            /// <param name="runAsInvoker">Indicates that the process must be created with the EXTENDED_PROCESS_CREATION_FLAG_FORCELUA flag.</param>
            /// <param name="startupInfo">A reference to a <see cref="STARTUPINFOW"/> structure that specifies the window station, desktop, standard
            /// handles, and appearance of the main window for the new process.</param>
            /// <param name="pi">When this method returns, contains a <see cref="PROCESS_INFORMATION"/> structure with information about the
            /// newly created process and its primary thread.</param>
            /// <exception cref="InvalidOperationException">Thrown if the process cannot be started.</exception>
            private static BOOL CreateProcessUsingToken(SafeAccessTokenHandle hPrimaryToken, ReadOnlyCollection<SE_PRIVILEGE> callerPrivilges, string filePath, ref Span<char> commandLine, List<nint> handlesToInherit, bool hasExternalHandles, PROCESS_CREATION_FLAGS creationFlags, SafeEnvironmentBlockHandle? lpEnvironment, string? workingDirectory, bool runAsInvoker, in STARTUPINFOW startupInfo, out PROCESS_INFORMATION pi)
            {
                // If the parent process is associated with an existing job object, using the CREATE_BREAKAWAY_FROM_JOB flag can help
                // with E_ACCESSDENIED errors from CreateProcessWithToken() as processes in a job all need to be in the same session.
                // The use of this flag has effect if the parent is part of a job and that job has JOB_OBJECT_LIMIT_BREAKAWAY_OK set.
                bool isCallerToken = TokenUtilities.GetTokenSid(hPrimaryToken) == AccountUtilities.CallerSid;
                if (!isCallerToken)
                {
                    creationFlags |= PROCESS_CREATION_FLAGS.CREATE_BREAKAWAY_FROM_JOB;
                }

                // Attempt to use CreateProcessAsUser() first as it's gold standard, otherwise fall back to CreateProcessWithToken().
                // When the caller provides handles to inherit, we need to use CreateProcessAsUser() since it has bInheritHandles.
                CreateProcessUsingTokenStatus createProcessAsUserAbility = CanUseCreateProcessAsUser(isCallerToken, callerPrivilges);
                bool forceBreakaway = createProcessAsUserAbility is CreateProcessUsingTokenStatus.JobBreakawayNotPermitted;
                if (createProcessAsUserAbility is CreateProcessUsingTokenStatus.OK || forceBreakaway || runAsInvoker)
                {
                    // Use STARTUPINFOEX when we need to specify handle inheritance or force breakaway.
                    if (forceBreakaway || runAsInvoker || handlesToInherit.Count > 0)
                    {
                        // Create the extended startup info with the necessary attributes.
                        (STARTUPINFOEXW startupInfoEx, SafeProcThreadAttributeListHandle hAttributeList) = CreateStartupInfoEx(in startupInfo, handlesToInherit, forceBreakaway, runAsInvoker, out SafePinnedGCHandle pinnedValues);
                        using (hAttributeList)
                        using (pinnedValues)
                        {
                            return NativeMethods.CreateProcessAsUser(hPrimaryToken, filePath, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: true, creationFlags | PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT, lpEnvironment, workingDirectory, in startupInfoEx, out pi);
                        }
                    }
                    return NativeMethods.CreateProcessAsUser(hPrimaryToken, filePath, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, creationFlags, lpEnvironment, workingDirectory, in startupInfo, out pi);
                }
                if (hasExternalHandles)
                {
                    throw new InvalidOperationException($"Unable to create a new process using CreateProcessAsUser(): {createProcessAsUserAbility.GetDescription()}");
                }

                // Using CreateProcessAsUser() is not possible, so fall back to CreateProcessWithToken().
                CreateProcessUsingTokenStatus createProcessWithTokenAbility = CanUseCreateProcessWithToken(isCallerToken, callerPrivilges, commandLine);
                if (createProcessWithTokenAbility is not CreateProcessUsingTokenStatus.OK)
                {
                    throw new InvalidOperationException($"Unable to create a new process using CreateProcessWithToken(): {createProcessWithTokenAbility.GetDescription()}");
                }
                PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeImpersonatePrivilege);
                return NativeMethods.CreateProcessWithToken(hPrimaryToken, CREATE_PROCESS_LOGON_FLAGS.LOGON_WITH_PROFILE, filePath, ref commandLine, creationFlags, lpEnvironment, workingDirectory, in startupInfo, out pi);
            }

            /// <summary>
            /// Represents the status codes returned by the process creation operation using a token.
            /// </summary>
            /// <remarks>This enumeration provides specific status codes that indicate the result of
            /// attempting to create a process using a token. Each value corresponds to a particular condition or
            /// requirement related to privilege or service availability necessary for the operation.</remarks>
            private enum CreateProcessUsingTokenStatus
            {
                // This deliberately doesn't have a description as we should never need it/be asking for it.
                OK = 0,

                [Description("The calling process does not have the necessary SeIncreaseQuotaPrivilege privilege.")]
                SeIncreaseQuotaPrivilege = 1,

                [Description("The calling process does not have the necessary SeAssignPrimaryTokenPrivilege privilege.")]
                SeAssignPrimaryTokenPrivilege = 2,

                [Description("The calling process is part of a job that does not allow breakaway.")]
                JobBreakawayNotPermitted = 3,

                [Description("The calling process does not have the necessary SeTcbPrivilege privilege.")]
                SeTcbPrivilege = 4,

                [Description("The process command line exceeds the API limitation of 1024 characters.")]
                CommandLineTooLong = 5,

                [Description("The calling process does not have the necessary SeImpersonatePrivilege privilege.")]
                SeImpersonatePrivilege = 6,

                [Description("The system's Secondary Log-on service (seclogon) could not be found.")]
                SecLogonServiceNotFound = 7,

                [Description("The system's Secondary Log-on service (seclogon) is disabled.")]
                SecLogonServiceDisabled = 8,
            }
        }

        /// <summary>
        /// Contains helper methods for creating processes using the Windows ShellExecuteEx API.
        /// </summary>
        private static class ShellExecuteExApi
        {
            /// <summary>
            /// Calls ShellExecuteEx on a single-threaded apartment, which the shell requires, hopping onto a new one when the
            /// caller is not already on one.
            /// </summary>
            /// <param name="launchInfo">The launch to perform.</param>
            /// <returns>The process handle the shell returned, or null for a pure shell action, and whether the process was held suspended.</returns>
            internal static (SafeProcessHandle?, bool) ShellExecuteEx(ProcessLaunchInfo launchInfo)
            {
                if (Thread.CurrentThread.GetApartmentState() is ApartmentState.STA)
                {
                    return ShellExecuteExImpl(launchInfo);
                }
                (SafeProcessHandle? hProcess, bool suspended) result = default;
                ExceptionDispatchInfo? failure = null;
                Thread thread = new(() =>
                {
                    try
                    {
                        result = ShellExecuteExImpl(launchInfo);
                    }
                    catch (Exception ex)
                    {
                        failure = ExceptionDispatchInfo.Capture(ex);
                        return;
                        throw;
                    }
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                thread.Join();
                failure?.Throw();
                return result;
            }

            /// <summary>
            /// Launches through the shell with the flags Process.Start uses, and a site that gives the new process the
            /// creation flags the CreateProcess path would, holding it suspended wherever the shell creates it itself.
            /// </summary>
            /// <param name="launchInfo">The launch to perform.</param>
            /// <returns>The process handle the shell returned, or null for a pure shell action, and whether the process was held suspended.</returns>
            /// <exception cref="NotSupportedException">Thrown if image file execution options are to be bypassed for a launch the shell performs through DDE, which cannot be held for the debugger to be detached.</exception>
            /// <exception cref="InvalidOperationException">Thrown if the shell created its process without the flags it was asked to add, or held it suspended but returned no handle to resume it with.</exception>
            private static (SafeProcessHandle?, bool) ShellExecuteExImpl(ProcessLaunchInfo launchInfo)
            {
                // The shell waits inside the call for a DDE conversation, which a process that is suspended or debugged
                // can never answer, so the question is only asked when the launch would hold or debug the process.
                bool dde = (launchInfo.BypassIfeo || launchInfo.RequiresJobObject || launchInfo.DenyUserTermination) && HasDdeCommand(launchInfo);
                if (dde && launchInfo.BypassIfeo)
                {
                    throw new NotSupportedException("Cannot bypass image file execution options for a launch the shell performs through DDE.");
                }

                // Set up the specific process creation flags and create the underlying process. The process is only held when
                // something must be applied before it runs, as a launch the shell hands to AppInfo can be ended but never resumed.
                PROCESS_CREATION_FLAGS creationFlags = ((PROCESS_CREATION_FLAGS?)launchInfo.PriorityClass ?? 0) |
                    (!dde && (launchInfo.RequiresJobObject || launchInfo.DenyUserTermination) ? PROCESS_CREATION_FLAGS.CREATE_SUSPENDED : 0) |
                    (launchInfo.BypassIfeo ? PROCESS_CREATION_FLAGS.DEBUG_ONLY_THIS_PROCESS : 0) |
                    PROCESS_CREATION_FLAGS.CREATE_SEPARATE_WOW_VDM;
                CreatingProcessSite site = new(creationFlags); nint siteUnknown = Marshal.GetIUnknownForObject(site);
                bool ownsDebugObject = launchInfo.BypassIfeo && NativeMethods.DbgUiGetThreadDebugObject().IsNull;
                SHELLEXECUTEINFOW execInfo = new()
                {
                    fMask = SEE_MASK_FLAGS.SEE_MASK_NOCLOSEPROCESS | SEE_MASK_FLAGS.SEE_MASK_FLAG_NO_UI | SEE_MASK_FLAGS.SEE_MASK_FLAG_DDEWAIT | SEE_MASK_FLAGS.SEE_MASK_FLAG_HINST_IS_SITE,
                    nShow = !launchInfo.CreateNoWindow ? launchInfo.WindowStyle?.ToShowWindowCmd() ?? SHOW_WINDOW_CMD.SW_NORMAL : SHOW_WINDOW_CMD.SW_HIDE,
                    hInstApp = (HINSTANCE)siteUnknown,
                };
                try
                {
                    unsafe
                    {
                        fixed (char* pVerb = launchInfo.Verb, pFile = launchInfo.FilePath, pParameters = !string.IsNullOrWhiteSpace(launchInfo.Arguments) ? launchInfo.Arguments : null, pDirectory = launchInfo.WorkingDirectory?.FullName)
                        {
                            execInfo.lpVerb = pVerb;
                            execInfo.lpFile = pFile;
                            execInfo.lpParameters = pParameters;
                            execInfo.lpDirectory = pDirectory;
                            _ = NativeMethods.ShellExecuteEx(ref execInfo);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // A call that failed can still have created the thread's debug object, as the shell tries CreateProcess itself first.
                    if (ownsDebugObject)
                    {
                        ReleaseDebugObject();
                    }
                    ExceptionDispatchInfo.Capture(ex).Throw();
                    throw;
                }
                finally
                {
                    _ = Marshal.Release(siteUnknown);
                }

                // Verify the state of the handle we received back and ensure it's valid. A debug object the launch created is released
                // however the launch ends from here, as the shell's own attempt leaves one behind even when AppInfo took over.
                SafeProcessHandle? hProcess = !execInfo.hProcess.IsNull ? new(execInfo.hProcess, ownsHandle: true) : null;
                try
                {
                    if (site.Invoked)
                    {
                        if (!site.Applied)
                        {
                            using (hProcess)
                            {
                                if (hProcess is not null)
                                {
                                    TerminateFailedLaunch(hProcess);
                                }
                                throw new InvalidOperationException("The shell created the process without the flags it was asked to add.", site.Failure);
                            }
                        }
                        if (site.Suspended && hProcess is null)
                        {
                            throw new InvalidOperationException("The shell created a suspended process but returned no handle to it.");
                        }

                        // The debug flag has bypassed IFEO by now, and the process can't run while it remains a debuggee of this thread.
                        if (launchInfo.BypassIfeo)
                        {
                            if (hProcess is null)
                            {
                                throw new InvalidOperationException("The shell created a process to bypass IFEO for but returned no handle to detach from it.");
                            }
                            try
                            {
                                _ = NativeMethods.DebugActiveProcessStop(NativeMethods.GetProcessId(hProcess));
                            }
                            catch (Exception ex)
                            {
                                using (hProcess)
                                {
                                    TerminateFailedLaunch(hProcess);
                                    ExceptionDispatchInfo.Capture(ex).Throw();
                                    throw;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (ownsDebugObject)
                    {
                        ReleaseDebugObject();
                    }
                }
                return (hProcess, site.Suspended);
            }

            /// <summary>
            /// Determines whether the shell would perform the launch through a DDE conversation, which it waits on inside
            /// ShellExecuteEx and so cannot be held suspended.
            /// </summary>
            /// <param name="launchInfo">The launch to inspect.</param>
            /// <returns><see langword="true"/> if a DDE command is registered for the launch; otherwise, <see langword="false"/>.</returns>
            private static bool HasDdeCommand(ProcessLaunchInfo launchInfo)
            {
                // The shell resolves a URL by its scheme and anything else by its extension, under the verb it will run. With no verb given it picks the type's default verb, as the shell itself would.
                (ASSOCF flags, string association) = GetAssociation(launchInfo.FilePath, launchInfo.WorkingDirectory);
                return !string.IsNullOrWhiteSpace(association) && NativeMethods.AssocQueryString(flags, ASSOCSTR.ASSOCSTR_DDECOMMAND, association, launchInfo.Verb, default, out _) == HRESULT.S_FALSE;
            }

            /// <summary>
            /// Gets the association the shell would launch a target under, following a shortcut to what it points at.
            /// </summary>
            /// <param name="target">The file, URL or shortcut to be launched.</param>
            /// <param name="workingDirectory">The launch's working directory, where the shell looks for a relative target.</param>
            /// <returns>Whether the association is a protocol, and its scheme or extension.</returns>
            private static (ASSOCF, string) GetAssociation(string target, DirectoryInfo? workingDirectory)
            {
                // The shell launches a shortcut as its target, and collapses a shortcut to a shortcut when it saves one, so one level is all there is.
                if (".lnk".Equals(Path.GetExtension(target), StringComparison.OrdinalIgnoreCase))
                {
                    string shortcutPath = Path.IsPathRooted(target) || workingDirectory is null ? target : Path.Join(workingDirectory.FullName, target);
                    if (File.Exists(shortcutPath))
                    {
                        using ShellLinkFile shortcut = ShellLinkFile.Load(shortcutPath);
                        target = shortcut.TargetPath;
                    }
                }
                return Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) && !uri.IsFile ? (ASSOCF.ASSOCF_IS_PROTOCOL, uri.Scheme) : (ASSOCF.ASSOCF_NONE, Path.GetExtension(target) ?? string.Empty);
            }
        }
    }
}
