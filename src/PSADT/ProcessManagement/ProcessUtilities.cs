using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32.SafeHandles;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Security;
using Windows.Wdk.System.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Services;
using Windows.Win32.System.Threading;
using Windows.Win32.System.WindowsProgramming;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Provides functionality to manage and retrieve information about running processes.
    /// </summary>
    /// <remarks>The <see cref="ProcessUtilities"/> class offers methods to identify and retrieve details about processes running on the system. It allows filtering and matching processes based on user-defined criteria, such as process names, command-line arguments, and custom filters. Processes that cannot be accessed due to insufficient privileges are automatically skipped.</remarks>
    public static class ProcessUtilities
    {
        /// <summary>
        /// Retrieves the parent process of the specified process.
        /// </summary>
        /// <remarks>This method uses system-level information to identify the parent process. The caller
        /// must ensure that the provided process is valid and accessible.</remarks>
        /// <param name="process">The process for which to retrieve the parent process. Must not be null.</param>
        /// <returns>A <see cref="Process"/> object representing the parent process of the specified process.</returns>
        public static Process? GetParentProcess(Process process)
        {
            ArgumentNullException.ThrowIfNull(process);
            return GetParentProcesses(process.SafeHandle).FirstOrDefault();
        }

        /// <summary>
        /// Retrieves the parent process of the specified process by its process identifier.
        /// </summary>
        /// <param name="processId">The identifier of the process whose parent process is to be retrieved. Must correspond to a running process.</param>
        /// <returns>A <see cref="Process"/> object representing the parent process of the specified process. Returns <see langword="null"/>
        /// if the parent process cannot be determined.</returns>
        public static Process? GetParentProcess(int processId)
        {
            using Process process = Process.GetProcessById(processId);
            return GetParentProcesses(process.SafeHandle).FirstOrDefault();
        }

        /// <summary>
        /// Retrieves the parent process of the current process.
        /// </summary>
        /// <remarks>The parent is validated the same way GetParentProcesses validates the chain, so a
        /// process given the identifier of a parent that has since exited is not mistaken for it. The returned
        /// <see cref="Process"/> object should be disposed of by the caller when it is no longer needed.</remarks>
        /// <returns>A <see cref="Process"/> object representing the parent process of the current process, or
        /// <see langword="null"/> if no parent can be determined.</returns>
        public static Process? GetParentProcess()
        {
            return GetParentProcesses().FirstOrDefault();
        }

        /// <summary>
        /// Retrieves an enumerable of parent processes for the current process, starting from the immediate parent and
        /// continuing up the hierarchy until no further parent processes are found.
        /// </summary>
        /// <remarks>The walk ends at the first parent that cannot be opened, was already seen, or started after its child, as a
        /// process given the identifier of a parent that has since exited does. Where a parent lets the caller wait on it, its
        /// <see cref="Process"/> holds a handle to it, which keeps its identifier from being reused and lets it report its
        /// exit code, so dispose of each one when done.</remarks>
        /// <returns>An enumerable of <see cref="Process"/> objects representing the parent processes of the current process. The enumerable
        /// is ordered from the immediate parent to the top-level ancestor. If no parent processes are found, the enumerable
        /// will be empty.</returns>
        public static IEnumerable<Process> GetParentProcesses()
        {
            // Yield through so the handle is held open for the duration of the walk, not disposed before it starts.
            using SafeProcessHandle hProcess = NativeMethods.GetCurrentProcess();
            foreach (Process parentProcess in GetParentProcesses(hProcess))
            {
                yield return parentProcess;
            }
        }

        /// <summary>
        /// Retrieves an enumerable of parent processes for the current process, starting from the immediate parent and
        /// continuing up the hierarchy until no further parent processes are found.
        /// </summary>
        /// <param name="hProcess">A SafeProcessHandle for the process to walk up from. The handle must have the necessary access rights to query process information.</param>
        /// <remarks>The walk ends at the first parent that cannot be opened, was already seen, or started after its child, as a
        /// process given the identifier of a parent that has since exited does. Where a parent lets the caller wait on it, its
        /// <see cref="Process"/> holds a handle to it, which keeps its identifier from being reused and lets it report its
        /// exit code, so dispose of each one when done.</remarks>
        /// <returns>An enumerable of <see cref="Process"/> objects representing the parent processes of the current process. The enumerable
        /// is ordered from the immediate parent to the top-level ancestor. If no parent processes are found, the enumerable
        /// will be empty.</returns>
        internal static IEnumerable<Process> GetParentProcesses(SafeProcessHandle hProcess)
        {
            // Internal method to open a parent, with the right to wait on it too where the parent allows that.
            static SafeProcessHandle OpenParentProcess(uint processId, out bool canWait)
            {
                SafeProcessHandle hParent;
                try
                {
                    hParent = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, processId);
                    canWait = true;
                }
                catch (UnauthorizedAccessException)
                {
                    hParent = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, processId);
                    canWait = false;
                }
                return hParent;
            }

            // Walk up from this process, stopping at a parent that can't be opened, was seen already, or started after its child.
            uint parentProcessId = GetParentProcessId(hProcess); DateTime childCreationTime = GetCreationTime(hProcess);
            HashSet<uint> processIds = [NativeMethods.GetProcessId(hProcess)];
            while (processIds.Add(parentProcessId))
            {
                Process parentProcess; DateTime creationTime;
                SafeProcessHandle? hParent = null;
                uint nextParentProcessId;
                try
                {
                    hParent = OpenParentProcess(parentProcessId, out bool canWait);
                    creationTime = GetCreationTime(hParent);
                    if (creationTime > childCreationTime)
                    {
                        break;
                    }
                    nextParentProcessId = GetParentProcessId(hParent);
                    if (canWait)
                    {
                        // The Process keeps the handle, so the parent's identifier can't be reused while the caller holds it.
                        parentProcess = GetProcessByIdAndHandle(parentProcessId, hParent); hParent = null;
                    }
                    else
                    {
                        // A Process waits on the handle it holds, so a parent that refuses a wait is looked up by identifier
                        // instead, while hParent still holds it open so its identifier can't be reused in between.
                        parentProcess = Process.GetProcessById((int)parentProcessId);
                    }
                }
                catch
                {
                    break;
                    throw;
                }
                finally
                {
                    hParent?.Dispose();
                }
                yield return parentProcess;
                parentProcessId = nextParentProcessId;
                childCreationTime = creationTime;
            }
        }

        /// <summary>
        /// Retrieves the process ID of the parent process for the specified process.
        /// </summary>
        /// <param name="process">The process for which to obtain the parent process ID. Cannot be null.</param>
        /// <returns>The process ID of the parent process, or 0 if the parent process cannot be determined.</returns>
        public static int GetParentProcessId(Process process)
        {
            ArgumentNullException.ThrowIfNull(process);
            return GetParentProcessId(process.Id);
        }

        /// <summary>
        /// Retrieves the process ID of the parent process for the specified process.
        /// </summary>
        /// <param name="processId">The process ID of the target process. Must be a positive integer.</param>
        /// <returns>The process ID of the parent process, or 0 if the parent process cannot be determined.</returns>
        public static int GetParentProcessId(int processId)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)processId);
            return (int)GetParentProcessId(hProcess);
        }

        /// <summary>
        /// Retrieves the process identifier (PID) of the parent process for the current process.
        /// </summary>
        /// <remarks>This method obtains the parent process ID of the currently executing process. Use
        /// this to determine which process launched the current process, which can be useful for diagnostics or process
        /// management scenarios.</remarks>
        /// <returns>The process identifier of the parent process as an integer.</returns>
        public static int GetParentProcessId()
        {
            using SafeProcessHandle hProcess = NativeMethods.GetCurrentProcess();
            return (int)GetParentProcessId(hProcess);
        }

        /// <summary>
        /// Retrieves the parent process of the specified process handle.
        /// </summary>
        /// <remarks>This method uses the NtQueryInformationProcess function to retrieve information about
        /// the specified process. Ensure that the provided process handle is valid and has the required
        /// permissions.</remarks>
        /// <param name="hProcess">A SafeProcessHandle representing the handle to the process whose parent process is to be retrieved.
        /// The handle must have the necessary access rights to query process information.</param>
        /// <returns>The process Id representing the parent process of the specified process.</returns>
        internal static uint GetParentProcessId(SafeProcessHandle hProcess)
        {
            Span<byte> buffer = stackalloc byte[Unsafe.SizeOf<PROCESS_BASIC_INFORMATION>()];
            _ = NativeMethods.NtQueryInformationProcess(hProcess, PROCESSINFOCLASS.ProcessBasicInformation, buffer, out _);
            ref readonly PROCESS_BASIC_INFORMATION pbi = ref buffer.AsReadOnlyStructure<PROCESS_BASIC_INFORMATION>();
            return (uint)pbi.InheritedFromUniqueProcessId;
        }

        /// <summary>
        /// Gets when the given process started.
        /// </summary>
        /// <remarks>This is the one thing about a process that tells it apart from a later one given its identifier,
        /// since Windows hands an identifier back out once the process holding it has gone.</remarks>
        /// <param name="hProcess">A handle to the process, opened for at least a limited query.</param>
        /// <returns>The process's creation time, as a file time.</returns>
        internal static DateTime GetCreationTime(SafeProcessHandle hProcess)
        {
            _ = NativeMethods.GetProcessTimes(hProcess, out System.Runtime.InteropServices.ComTypes.FILETIME creationTime, out _, out _, out _);
            return creationTime.ToDateTime();
        }

        /// <summary>
        /// Creates a Process object from an existing process ID and handle.
        /// </summary>
        /// <param name="dwProcessId">The ID of the existing process.</param>
        /// <param name="hProcess">The handle of the existing process.</param>
        /// <returns>A Process object representing the existing process.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the Process object cannot be created or the handle cannot be set.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "This is unfortunately deliberate as the CLR does not provide a way to instantiate a Process object using an existing handle.")]
        internal static Process GetProcessByIdAndHandle(uint dwProcessId, SafeProcessHandle hProcess)
        {
            // Use reflection to create a Process instance using its private constructor, then set the handle via its private `SetProcessHandle` method.
            Process process = (Process?)Activator.CreateInstance(typeof(Process), BindingFlags.Instance | BindingFlags.NonPublic, binder: null, [".", false, (int)dwProcessId, null], culture: null, activationAttributes: null) ?? throw new InvalidOperationException($"Failed to create process with ID {dwProcessId}.");
            try
            {
                _ = (typeof(Process).GetMethod("SetProcessHandle", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Failed to get SetProcessHandle method.")).Invoke(process, [hProcess]);
                return process;
            }
            catch (Exception ex)
            {
                using (process)
                {
                    ExceptionDispatchInfo.Capture(ex).Throw();
                    throw;
                }
            }
        }

        /// <summary>
        /// Determines whether the specified process has exited using minimal privileges.
        /// </summary>
        /// <remarks>This method opens the process with <c language="csharp">SYNCHRONIZE</c> access and checks whether
        /// it has been signaled, falling back to its exit code when that access is refused. This is more reliable than
        /// using <see cref="Process.HasExited"/> which relies on a cached handle that may have been opened
        /// with broader access rights that could fail on protected processes.</remarks>
        /// <param name="process">The process to check. Must not be null.</param>
        /// <returns><see langword="true"/> if the process has exited; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="process"/> is <see langword="null"/>.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "We need this to be able to refer to it in the document comments.")]
        public static bool HasProcessExited(Process process)
        {
            ArgumentNullException.ThrowIfNull(process);
            return HasProcessExited(process.Id);
        }

        /// <summary>
        /// Determines whether the process with the specified identifier has exited.
        /// </summary>
        /// <remarks>This method checks the exit status of the process identified by the given process ID.
        /// It is important to ensure that the process ID is valid before calling this method to avoid unexpected
        /// results. A process that refuses <c language="csharp">SYNCHRONIZE</c> access can only be judged by its exit
        /// code, so one of those that exited with 259 (<c language="csharp">STILL_ACTIVE</c>) is reported as running.</remarks>
        /// <param name="processId">The identifier of the process to check. Must be a valid process ID.</param>
        /// <returns>true if the process has exited; otherwise, false.</returns>
        public static bool HasProcessExited(int processId)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            try
            {
                // Only a wait can tell an exit code of 259 from STILL_ACTIVE.
                using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, (uint)processId);
                return NativeMethods.WaitForSingleObject(hProcess, 0) is WAIT_EVENT.WAIT_OBJECT_0;
            }
            catch (UnauthorizedAccessException)
            {
                // Some processes refuse SYNCHRONIZE but still allow a limited query.
            }
            catch
            {
                return true;
                throw;
            }
            try
            {
                using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)processId);
                return NativeMethods.GetExitCodeProcess(hProcess, out uint exitCode) && exitCode != NTSTATUS.STATUS_PENDING;
            }
            catch
            {
                return true;
                throw;
            }
        }

        /// <summary>
        /// Determines whether this caller can enumerate the modules of the process behind the specified handle.
        /// </summary>
        /// <remarks>A 32-bit caller can only enumerate the modules of a process sharing its architecture. Asking
        /// first lets a caller skip the attempt rather than having to field the refusal as an exception.</remarks>
        /// <param name="hProcess">A handle to the process. The handle must have the PROCESS_QUERY_LIMITED_INFORMATION access right.</param>
        /// <returns><see langword="true"/> if this caller can enumerate the process's modules; otherwise, <see langword="false"/>.</returns>
        internal static bool CanEnumerateProcessModules(SafeProcessHandle hProcess)
        {
            if (Environment.Is64BitProcess)
            {
                return true;
            }
            _ = NativeMethods.IsWow64Process2(hProcess, out Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE processMachine, out _);
            return processMachine == CallerProcessInfo.Wow64Machine;
        }

        /// <summary>
        /// Retrieves the security identifier (SID) of the user associated with the specified process.
        /// </summary>
        /// <remarks>This method opens the process with <c language="csharp">PROCESS_QUERY_LIMITED_INFORMATION</c> access
        /// and queries the process token to retrieve the user SID. This is more reliable than using
        /// <see cref="Process.SafeHandle"/> which may have been opened with broader access rights that
        /// could fail on protected processes.</remarks>
        /// <param name="process">The process for which to retrieve the SID. Must not be null.</param>
        /// <returns>A <see cref="SecurityIdentifier"/> representing the user SID of the process owner.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="process"/> is <see langword="null"/>.</exception>
        public static SecurityIdentifier GetProcessSid(Process process)
        {
            ArgumentNullException.ThrowIfNull(process);
            return GetProcessSid(process.Id);
        }

        /// <summary>
        /// Retrieves the security identifier (SID) of the user associated with the specified process.
        /// </summary>
        /// <remarks>This method opens the process with <c language="csharp">PROCESS_QUERY_LIMITED_INFORMATION</c> access
        /// and queries the process token to retrieve the user SID.</remarks>
        /// <param name="processId">The identifier of the process for which to retrieve the SID. Must be a valid process ID.</param>
        /// <returns>A <see cref="SecurityIdentifier"/> representing the user SID of the process owner.</returns>
        public static SecurityIdentifier GetProcessSid(int processId)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)processId);
            return GetProcessSid(hProcess);
        }

        /// <summary>
        /// Retrieves the security identifier (SID) of the user associated with the specified process handle.
        /// </summary>
        /// <param name="hProcess">The handle to the process for which to retrieve the SID. Must not be null.</param>
        /// <returns>A <see cref="SecurityIdentifier"/> representing the user SID of the process owner.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="hProcess"/> is <see langword="null"/>.</exception>
        internal static SecurityIdentifier GetProcessSid(SafeProcessHandle hProcess)
        {
            _ = NativeMethods.OpenProcessToken(hProcess, TOKEN_ACCESS_MASK.TOKEN_QUERY, out SafeAccessTokenHandle hToken);
            using (hToken)
            {
                return TokenUtilities.GetTokenSid(hToken);
            }
        }

        /// <summary>
        /// Retrieves the command-line string used to start the process with the specified process ID.
        /// </summary>
        /// <remarks>This method may require elevated permissions to access information about certain
        /// processes. If the process has already exited or access is denied, the result may be null.</remarks>
        /// <param name="process">The process whose command-line arguments are to be retrieved. Must not be null.</param>
        /// <returns>A string containing the full command-line used to start the specified process, or null if the command-line
        /// cannot be determined.</returns>
        public static string GetProcessCommandLine(Process process)
        {
            ArgumentNullException.ThrowIfNull(process);
            return GetProcessCommandLine(process.Id);
        }

        /// <summary>
        /// Retrieves the command-line string used to start the process with the specified process ID.
        /// </summary>
        /// <remarks>This method may require elevated permissions to access information about certain
        /// processes. If the process has already exited or access is denied, the result may be null.</remarks>
        /// <param name="processId">The unique identifier of the process whose command-line arguments are to be retrieved. Must refer to a
        /// currently running process.</param>
        /// <returns>A string containing the full command-line used to start the specified process, or null if the command-line
        /// cannot be determined.</returns>
        public static string GetProcessCommandLine(int processId)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)processId);
            return GetProcessCommandLine(hProcess);
        }

        /// <summary>
        /// Retrieves the full command-line string used to start the specified process.
        /// </summary>
        /// <remarks>This method requires that the caller has sufficient permissions to query information
        /// about the target process. If the process has already exited or access is denied, the returned string may be
        /// empty.</remarks>
        /// <param name="hProcess">A SafeProcessHandle representing the handle to the process whose command-line arguments are to be retrieved.</param>
        /// <returns>A string containing the complete command-line used to launch the specified process. Returns an empty string
        /// if the command-line cannot be retrieved.</returns>
        internal static string GetProcessCommandLine(SafeProcessHandle hProcess)
        {
            // Get the required length we need for the buffer.
            _ = NativeMethods.NtQueryInformationProcess(hProcess, PROCESSINFOCLASS.ProcessCommandLineInformation, ProcessInformation: null, out uint requiredLength);

            // Allocate the buffer, then retrieve the actual command line string.
            Span<byte> buffer = stackalloc byte[(int)requiredLength];
            _ = NativeMethods.NtQueryInformationProcess(hProcess, PROCESSINFOCLASS.ProcessCommandLineInformation, buffer, out _);
            ref readonly UNICODE_STRING unicodeString = ref buffer.AsReadOnlyStructure<UNICODE_STRING>();
            return unicodeString.ToManagedString();
        }

        /// <summary>
        /// Retrieves the full file system path of the executable image for the specified process.
        /// </summary>
        /// <param name="process">The process for which to obtain the image file path. Must not be null.</param>
        /// <returns>A string containing the full path to the process's executable image. Returns an empty string if the image
        /// name cannot be determined.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="process"/> is null.</exception>
        public static FileInfo GetProcessImageName(Process process)
        {
            ArgumentNullException.ThrowIfNull(process);
            return GetProcessImageName((uint)process.Id);
        }

        /// <summary>
        /// Retrieves the file name of the main executable module for the process specified by its identifier.
        /// </summary>
        /// <remarks>If the process has already exited or the identifier does not correspond to an
        /// existing process, an exception will be thrown. This method accesses process information and may require
        /// appropriate permissions.</remarks>
        /// <param name="processId">The unique identifier of the process whose image file name is to be retrieved. Must refer to a running
        /// process.</param>
        /// <returns>A string containing the full path to the executable file of the specified process.</returns>
        public static FileInfo GetProcessImageName(int processId)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            return GetProcessImageName((uint)processId);
        }

        /// <summary>
        /// Retrieves the full image file name of a process specified by its process identifier (PID), using multiple
        /// fallback methods to maximize compatibility across Windows versions and process types.
        /// </summary>
        /// <remarks>This method attempts several approaches to obtain the process image name, including
        /// kernel and user-mode APIs, to ensure compatibility with different Windows versions and process
        /// architectures. The returned path may be in NT device format or DOS drive letter format, depending on which
        /// method succeeds. Callers should be prepared to handle either format.</remarks>
        /// <param name="processId">The identifier of the process whose image file name is to be retrieved.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary used to translate NT device paths to DOS drive letter paths, if applicable. Can be
        /// empty if no translation is required.</param>
        /// <returns>A string containing the full path to the process's executable image. The path format may vary depending on
        /// the method used and system configuration.</returns>
        /// <exception cref="AggregateException">Thrown if all available methods for retrieving the process image name fail. The exception contains details
        /// of each failure encountered during the retrieval attempts.</exception>
        internal static FileInfo GetProcessImageName(int processId, ReadOnlyDictionary<string, string>? ntPathLookupTable)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
            return GetProcessImageName((uint)processId, ntPathLookupTable);
        }

        /// <summary>
        /// Retrieves the full image file name of a process specified by its process identifier (PID), using multiple
        /// fallback methods to maximize compatibility across Windows versions and process types.
        /// </summary>
        /// <remarks>This method attempts several approaches to obtain the process image name, including
        /// kernel and user-mode APIs, to ensure compatibility with different Windows versions and process
        /// architectures. The returned path may be in NT device format or DOS drive letter format, depending on which
        /// method succeeds. Callers should be prepared to handle either format.</remarks>
        /// <param name="processId">The identifier of the process whose image file name is to be retrieved.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary used to translate NT device paths to DOS drive letter paths, if applicable. Can be
        /// empty if no translation is required.</param>
        /// <returns>A string containing the full path to the process's executable image. The path format may vary depending on
        /// the method used and system configuration.</returns>
        /// <exception cref="AggregateException">Thrown if all available methods for retrieving the process image name fail. The exception contains details
        /// of each failure encountered during the retrieval attempts.</exception>
        internal static FileInfo GetProcessImageName(uint processId, ReadOnlyDictionary<string, string>? ntPathLookupTable = null)
        {
            // Get the process image name via a waterfall approach.
            ntPathLookupTable ??= FileSystemUtilities.MakeNtPathLookupTable();
            try
            {
                // Attempt to get the ImageName via a kernel API first as it's reliable for native processes.
                return QuerySystemProcessIdInformationImageName(processId, ntPathLookupTable);
            }
            catch (Exception ex1)
            {
                // The kernel API call failed. Open a handle to the target process. If this fails, something is seriously wrong and we cannot continue.
                SafeProcessHandle hProcess;
                try
                {
                    hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, processId);
                }
                catch (Exception ex2)
                {
                    throw new AggregateException($"Failed to open process ID [{processId}] for querying the image name after the kernel API call failed.", ex1, ex2);
                }

                // Continue trying to get the process's image name using the handle-based methods.
                using (hProcess)
                {
                    try
                    {
                        return GetProcessImageName(hProcess, ntPathLookupTable);
                    }
                    catch (AggregateException ex3)
                    {
                        throw new AggregateException($"Failed to retrieve the process image name for process ID [{processId}] via all available methods.", (IList<Exception>)[ex1, .. ex3.InnerExceptions]);
                    }
                }
                throw;
            }
        }

        /// <summary>
        /// Retrieves the full image file name of a process from an already-open handle to it.
        /// </summary>
        /// <remarks>An open handle keeps the process object alive for the duration of the query, so unlike the
        /// process identifier overloads this cannot fail because the process has since exited. Only the
        /// handle-based methods are attempted, as the kernel API used by those overloads takes an identifier.</remarks>
        /// <param name="hProcess">A handle to the process. The handle must have the PROCESS_QUERY_LIMITED_INFORMATION access right.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary used to translate NT device paths to DOS drive letter paths. Built on demand when
        /// not supplied.</param>
        /// <returns>The full path to the process's executable image.</returns>
        /// <exception cref="AggregateException">Thrown if all available methods for retrieving the process image name fail. The exception contains details
        /// of each failure encountered during the retrieval attempts.</exception>
        internal static FileInfo GetProcessImageName(SafeProcessHandle hProcess, ReadOnlyDictionary<string, string>? ntPathLookupTable = null)
        {
            // Get the process image name via the same waterfall the identifier overloads use once they have a handle.
            ArgumentException.ThrowIfNullOrInvalid(hProcess);
            ntPathLookupTable ??= FileSystemUtilities.MakeNtPathLookupTable();
            try
            {
                // QueryFullProcessImageName is the standard API for this purpose.
                return QueryFullProcessImageName(hProcess);
            }
            catch (Exception ex1)
            {
                try
                {
                    // Unlike the above, this provides the path in NT device format.
                    return GetProcessImageFileName(hProcess, ntPathLookupTable);
                }
                catch (Exception ex2)
                {
                    // That failed too. Go back down to the kernel API level and see how we go.
                    try
                    {
                        // This leverages the documented ProcessImageFileNameWin32 info class.
                        return QueryProcessImageFileNameWin32(hProcess);
                    }
                    catch (Exception ex3)
                    {
                        // The Win32 API call failed. Try the NT API directly as the last resort.
                        try
                        {
                            // The NT device path will get translated internally for us.
                            return QueryProcessImageFileName(hProcess, ntPathLookupTable);
                        }
                        catch (Exception ex4)
                        {
                            throw new AggregateException("Failed to retrieve the process image name from the supplied handle via all available methods.", ex1, ex2, ex3, ex4);
                        }
                        throw;
                    }
                    throw;
                }
                throw;
            }
        }

        /// <summary>
        /// Retrieves the image file path of the process associated with the specified process ID, returning the path in
        /// Win32 format.
        /// </summary>
        /// <remarks>This method uses the NtQuerySystemInformation API with the SystemProcessIdInformation
        /// class to obtain the process image path. The returned path is translated from the NT device path to a Win32
        /// path using the provided lookup table.</remarks>
        /// <param name="processId">The identifier of the process whose image file path is to be retrieved.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary used to translate NT device paths to Win32 file system paths.</param>
        /// <returns>The Win32-formatted image file path of the specified process.</returns>
        /// <exception cref="FormatException">Thrown if the retrieved image name does not start with "\Device\", indicating an invalid NT path.</exception>
        internal static FileInfo QuerySystemProcessIdInformationImageName(uint processId, ReadOnlyDictionary<string, string> ntPathLookupTable)
        {
            // Query into the most a UNICODE_STRING can hold, so any name fits without the sizing call WOW64 can't answer.
            const int imageNameLength = ushort.MaxValue / sizeof(char);
            char[] imageNameBuffer = ArrayPool<char>.Shared.Rent(imageNameLength);
            string imageName;
            try
            {
                unsafe
                {
                    fixed (char* pImageName = imageNameBuffer)
                    {
                        Span<byte> processIdInfoPtr = stackalloc byte[NativeMethods.SystemInfoClassSizes[SYSTEM_INFORMATION_CLASS.SystemProcessIdInformation]];
                        ref SYSTEM_PROCESS_ID_INFORMATION processIdInfo = ref Unsafe.As<byte, SYSTEM_PROCESS_ID_INFORMATION>(ref MemoryMarshal.GetReference(processIdInfoPtr));
                        processIdInfo = new() { ProcessId = (nint)processId, ImageName = new() { Length = 0, MaximumLength = imageNameLength * sizeof(char), Buffer = pImageName }, };
                        _ = NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessIdInformation, processIdInfoPtr, out _);
                        imageName = processIdInfo.ImageName.ToManagedString();
                    }
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(imageNameBuffer);
            }

            // Throw if the value doesn't start with \Device\ (indicating an NT path).
            if (!imageName.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException($"The image name [{imageName}] for process ID [{processId}] is not a valid NT path.");
            }

            // Return the path in the Win32 path format as the NT device path is inappropriate for most uses.
            return new(TranslateNtPathToWin32Path(imageName, ntPathLookupTable));
        }

        /// <summary>
        /// Retrieves the full path of the executable file for the specified process.
        /// </summary>
        /// <param name="hProcess">A handle to the process. The handle must have the PROCESS_QUERY_LIMITED_INFORMATION access right.</param>
        /// <returns>A string containing the full path to the executable file of the process.</returns>
        /// <exception cref="InvalidProgramException">Thrown if the process image name cannot be retrieved or the result is null or empty.</exception>
        private static FileInfo QueryFullProcessImageName(SafeProcessHandle hProcess)
        {
            Span<char> buffer = stackalloc char[1024];
            _ = NativeMethods.QueryFullProcessImageName(hProcess, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, out uint requiredLength);
            string result = buffer[..(int)requiredLength].ToString();
            return string.IsNullOrWhiteSpace(result)
                ? throw new InvalidProgramException("The QueryFullProcessImageName() call returned a null or empty result.")
                : new(result);
        }

        /// <summary>
        /// Retrieves the full Win32 file system path of the executable image for the specified process.
        /// </summary>
        /// <remarks>The returned path is translated from the native NT device path to a Win32 file system
        /// path using the provided lookup table. This method does not validate whether the process is still running or
        /// whether the returned path points to an existing file.</remarks>
        /// <param name="hProcess">A handle to the process whose image file name is to be retrieved. The handle must have the required access
        /// rights to query information about the process.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary used to translate NT device paths to Win32 file system paths. The method uses this
        /// table to convert the native NT path returned by the system to a standard Win32 path.</param>
        /// <returns>A string containing the full Win32 file system path of the process's executable image.</returns>
        /// <exception cref="InvalidProgramException">Thrown if the underlying system call does not return a valid image file name.</exception>
        private static FileInfo GetProcessImageFileName(SafeProcessHandle hProcess, ReadOnlyDictionary<string, string> ntPathLookupTable)
        {
            Span<char> buffer = stackalloc char[1024];
            string result = buffer[..(int)NativeMethods.GetProcessImageFileName(hProcess, buffer)].ToString();
            return string.IsNullOrWhiteSpace(result)
                ? throw new InvalidProgramException("The GetProcessImageFileName() call returned a null or empty result.")
                : new(TranslateNtPathToWin32Path(result, ntPathLookupTable));
        }

        /// <summary>
        /// Retrieves the Win32 path of the executable image for the specified process.
        /// </summary>
        /// <param name="hProcess">A handle to the process whose image file name is to be retrieved. The handle must have the required access
        /// rights to query information about the process.</param>
        /// <returns>A string containing the Win32 path of the process's executable image, or null if the path cannot be
        /// determined.</returns>
        private static FileInfo QueryProcessImageFileNameWin32(SafeProcessHandle hProcess)
        {
            return new(QueryProcessImageFileNameCommon(hProcess, PROCESSINFOCLASS.ProcessImageFileNameWin32));
        }

        /// <summary>
        /// Retrieves the full Win32 file system path of the executable image for the specified process.
        /// </summary>
        /// <remarks>If the process is running under a different user context or with restricted
        /// permissions, the returned path may be inaccessible or incomplete depending on the caller's
        /// privileges.</remarks>
        /// <param name="hProcess">A handle to the process whose image file name is to be queried. The handle must have the required access
        /// rights to query process information.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary used to map NT device paths to Win32 file system paths. This table is applied to
        /// translate the native path format returned by the system.</param>
        /// <returns>A string containing the full Win32 path to the executable image of the specified process.</returns>
        private static FileInfo QueryProcessImageFileName(SafeProcessHandle hProcess, ReadOnlyDictionary<string, string> ntPathLookupTable)
        {
            return new(TranslateNtPathToWin32Path(QueryProcessImageFileNameCommon(hProcess, PROCESSINFOCLASS.ProcessImageFileName), ntPathLookupTable));
        }

        /// <summary>
        /// Retrieves the image file name of a process using the specified process information class.
        /// </summary>
        /// <param name="hProcess">A handle to the process for which to query the image file name. The handle must have appropriate access
        /// rights for the requested information.</param>
        /// <param name="processInfoClass">The type of process information to query, specifying how the image file name should be retrieved.</param>
        /// <returns>A string containing the image file name of the specified process.</returns>
        private static string QueryProcessImageFileNameCommon(SafeProcessHandle hProcess, PROCESSINFOCLASS processInfoClass)
        {
            // Determine required buffer size.
            _ = NativeMethods.NtQueryInformationProcess(hProcess, processInfoClass, ProcessInformation: null, out uint requiredLength);
            Span<byte> buffer = stackalloc byte[(int)requiredLength];

            // Perform the query.
            _ = NativeMethods.NtQueryInformationProcess(hProcess, processInfoClass, buffer, out _);
            ref readonly UNICODE_STRING unicodeString = ref buffer.AsReadOnlyStructure<UNICODE_STRING>();
            return unicodeString.ToManagedString();
        }

        /// <summary>
        /// Translates an NT device path to its corresponding Win32 path using the specified lookup table.
        /// </summary>
        /// <remarks>This method is intended for scenarios where conversion between NT device paths and
        /// standard Win32 paths is required, such as when working with low-level system APIs or logs. The lookup table
        /// must contain all NT device names that may appear in the input paths.</remarks>
        /// <param name="ntPath">The NT device path to translate. This should be a fully qualified NT path, such as
        /// "\Device\HarddiskVolume1\Windows\System32".</param>
        /// <param name="ntPathLookupTable">A read-only dictionary that maps NT device names (e.g., "\Device\HarddiskVolume1") to their corresponding
        /// Win32 drive letters (e.g., "C:").</param>
        /// <returns>A string containing the Win32 path equivalent of the specified NT device path.</returns>
        /// <exception cref="FormatException">Thrown if the NT device name derived from the specified path does not exist in the lookup table.</exception>
        private static string TranslateNtPathToWin32Path(string ntPath, ReadOnlyDictionary<string, string> ntPathLookupTable)
        {
            string ntDeviceName = $@"\{string.Join('\\', ntPath.Split(['\\'], StringSplitOptions.RemoveEmptyEntries).Take(2))}";
            return !ntPathLookupTable.TryGetValue(ntDeviceName, out string? driveLetter)
                ? throw new FormatException($"Unable to find drive letter for NT device [{ntDeviceName}], derived from NT path [{ntPath}].")
                : ntPath.Replace(ntDeviceName, driveLetter, StringComparison.OrdinalIgnoreCase);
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
        /// Retrieves the process identifier (PID) of the specified service.
        /// </summary>
        /// <remarks>This method queries the service control manager to obtain the process ID of the
        /// service. Ensure that the service is running before calling this method, as it will only return a valid
        /// process ID for active services.</remarks>
        /// <param name="service">The <see cref="ServiceController"/> representing the service for which to obtain the process ID.</param>
        /// <returns>The process ID of the specified service.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the service is not running or does not have a valid process ID.</exception>
        internal static uint GetServiceProcessId(ServiceController service)
        {
            using CloseServiceHandleSafeHandle scm = NativeMethods.OpenSCManager(SC_MANAGER_ACCESS.SC_MANAGER_CONNECT);
            using CloseServiceHandleSafeHandle svc = NativeMethods.OpenService(scm, service.ServiceName, SERVICE_ACCESS_RIGHTS.SERVICE_QUERY_STATUS);
            Span<byte> buffer = stackalloc byte[Unsafe.SizeOf<SERVICE_STATUS_PROCESS>()];
            _ = NativeMethods.QueryServiceStatusEx(svc, SC_STATUS_TYPE.SC_STATUS_PROCESS_INFO, buffer, out _);
            ref readonly SERVICE_STATUS_PROCESS serviceStatus = ref buffer.AsReadOnlyStructure<SERVICE_STATUS_PROCESS>();
            return serviceStatus.dwProcessId == 0
                ? throw new InvalidOperationException($"The service [{service.ServiceName}] is not running or does not have a valid process ID.")
                : serviceStatus.dwProcessId;
        }
    }
}
