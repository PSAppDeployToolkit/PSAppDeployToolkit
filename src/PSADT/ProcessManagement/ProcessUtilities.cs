using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32.SafeHandles;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Interop.Exceptions;
using Windows.Wdk.System.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Services;
using Windows.Win32.System.Threading;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Provides functionality to manage and retrieve information about running processes.
    /// </summary>
    /// <remarks>The <see cref="ProcessUtilities"/> class offers methods to identify and retrieve details about processes running on the system.</remarks>
    public static class ProcessUtilities
    {
        /// <summary>
        /// Retrieves the parent process of the current process.
        /// </summary>
        /// <remarks>The parent is validated the same way GetParentProcesses validates the chain, so a
        /// process given the identifier of a parent that has since exited is not mistaken for it. The returned
        /// <see cref="ValueProcess"/> object should be disposed of by the caller when it is no longer needed.</remarks>
        /// <returns>A <see cref="ValueProcess"/> object representing the parent process of the current process, or
        /// <see langword="null"/> if no parent can be determined.</returns>
        public static ValueProcess? GetParentProcess()
        {
            return GetParentProcesses().FirstOrDefault();
        }

        /// <summary>
        /// Retrieves the parent process of the specified process by its process identifier.
        /// </summary>
        /// <param name="processId">The identifier of the process whose parent process is to be retrieved. Must correspond to a running process.</param>
        /// <returns>A <see cref="ValueProcess"/> object representing the parent process of the specified process. Returns <see langword="null"/>
        /// if the parent process cannot be determined.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is zero.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not query that process.</exception>
        public static ValueProcess? GetParentProcess(uint processId)
        {
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            return GetParentProcesses(processId).FirstOrDefault();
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
        internal static IEnumerable<ValueProcess> GetParentProcesses()
        {
            // Yield through so the handle is held open for the duration of the walk, not disposed before it starts.
            using ValueProcess process = ValueProcess.GetCurrentProcess();
            foreach (ValueProcess parentProcess in process.GetParents())
            {
                yield return parentProcess;
            }
        }

        /// <summary>
        /// Retrieves an enumerable of parent processes for the current process, starting from the immediate parent and
        /// continuing up the hierarchy until no further parent processes are found.
        /// </summary>
        /// <param name="processId">The identifier of the process whose parent processes are to be retrieved. Must correspond to a running process.</param>
        /// <remarks>The walk ends at the first parent that cannot be opened, was already seen, or started after its child, as a
        /// process given the identifier of a parent that has since exited does. Where a parent lets the caller wait on it, its
        /// <see cref="ValueProcess"/> holds a handle to it, which keeps its identifier from being reused and lets it report its
        /// exit code, so dispose of each one when done.</remarks>
        /// <returns>An enumerable of <see cref="ValueProcess"/> objects representing the parent processes of the current process. The enumerable
        /// is ordered from the immediate parent to the top-level ancestor. If no parent processes are found, the enumerable
        /// will be empty.</returns>
        internal static IEnumerable<ValueProcess> GetParentProcesses(uint processId)
        {
            // Checked out here, so that a bad identifier is refused when asked for and not when enumerated.
            static IEnumerable<ValueProcess> GetParentProcessesImpl(uint processId)
            {
                // Yield through so the handle is held open for the duration of the walk, not disposed before it starts.
                using ValueProcess process = ValueProcess.GetProcessById(processId);
                foreach (ValueProcess parentProcess in process.GetParents())
                {
                    yield return parentProcess;
                }
            }
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            return GetParentProcessesImpl(processId);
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
        /// Retrieves the path of the specified process's executable as its loader has it, which keeps the junction, short name
        /// or drive it was started through where the kernel's path does not.
        /// </summary>
        /// <remarks>Read from the process's memory rather than from the file, so a file this caller may not reach does not stop it.
        /// The executable is found by the image base its PEB records, as enumerating the modules reads every one of them.</remarks>
        /// <param name="hProcess">A handle to the process. The handle must have the PROCESS_QUERY_LIMITED_INFORMATION and PROCESS_VM_READ access rights.</param>
        /// <returns>The path, as the loader has it, or <see langword="null"/> if the process has yet to load its image, or has cleared
        /// the image base its PEB records.</returns>
        /// <exception cref="NotSupportedException">Thrown if this caller is 32-bit and the process is not.</exception>
        /// <exception cref="BadImageFormatException">Thrown if the process has pointed its loader's name for the image at an address that
        /// cannot be read from at all, such as one above user space.</exception>
        /// <exception cref="Win32Exception">Thrown with ERROR_PARTIAL_COPY if the process has begun exiting, or has pointed its loader's
        /// name for the image somewhere this caller cannot copy from.</exception>
        internal static string? GetMainModuleFileName(SafeProcessHandle hProcess)
        {
            // A 32-bit caller can only read the modules of a process with the same architecture.
            if (!CanEnumerateProcessModules(hProcess))
            {
                throw new NotSupportedException("A 32-bit process cannot enumerate the modules of a process with a different architecture.");
            }

            // Nothing to name before the loader has started, or where the process has cleared its own image base.
            nint imageBase = GetImageBaseAddress(hProcess, out nint loaderData);
            if (imageBase == 0 || loaderData == 0)
            {
                return null;
            }
            HMODULE hModule = (HMODULE)imageBase;

            // Read into the most the loader's name for it can hold, so it is never cut short.
            const int fileNameLength = (ushort.MaxValue + 1) / sizeof(char);
            char[] fileNameBuffer = ArrayPool<char>.Shared.Rent(fileNameLength);
            try
            {
                uint length = NativeMethods.GetModuleFileNameEx(hProcess, in hModule, fileNameBuffer);
                return new(fileNameBuffer, 0, (int)length);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_INVALID_HANDLE)
            {
                // For some tens of microseconds after it starts, the loader's data is there but does not list the image yet.
                return null;
            }
            finally
            {
                ArrayPool<char>.Shared.Return(fileNameBuffer);
            }
        }

        /// <summary>
        /// Retrieves the address the specified process's image is mapped at, and where its loader's data is, as its PEB records them.
        /// </summary>
        /// <remarks>The kernel records the image base as it maps the image, before the process first runs, so it is there before the
        /// loader has listed any module. A caller under WOW64 is given the 32-bit PEB, laid out as it reads it.</remarks>
        /// <param name="hProcess">A handle to the process. The handle must have the PROCESS_QUERY_LIMITED_INFORMATION and PROCESS_VM_READ access rights.</param>
        /// <param name="loaderData">The address of the loader's data, or zero if the loader has yet to start.</param>
        /// <returns>The image base, or zero if the process has cleared it.</returns>
        /// <exception cref="Win32Exception">Thrown with ERROR_PARTIAL_COPY if the process has begun exiting.</exception>
        internal static nint GetImageBaseAddress(SafeProcessHandle hProcess, out nint loaderData)
        {
            Span<byte> basicInformationBuffer = stackalloc byte[Unsafe.SizeOf<PROCESS_BASIC_INFORMATION>()];
            _ = NativeMethods.NtQueryInformationProcess(hProcess, PROCESSINFOCLASS.ProcessBasicInformation, basicInformationBuffer, out _);
            nint pebAddress;
            unsafe
            {
                pebAddress = (nint)basicInformationBuffer.AsReadOnlyStructure<PROCESS_BASIC_INFORMATION>().PebBaseAddress;
            }

            // The image base and the loader's data are the third and fourth pointers in, after the flags and Mutant. They are
            // read by offset, as .NET Framework lays PEB_unmanaged out in an order of its own.
            Span<byte> pebFields = stackalloc byte[2 * IntPtr.Size];
            _ = NativeMethods.ReadProcessMemory(hProcess, pebAddress + (2 * IntPtr.Size), pebFields, out _);
            loaderData = pebFields[IntPtr.Size..].AsReadOnlyStructure<nint>();
            return pebFields.AsReadOnlyStructure<nint>();
        }

        /// <summary>
        /// Retrieves the command-line string used to start the process with the specified process ID.
        /// </summary>
        /// <param name="processId">The unique identifier of the process whose command-line arguments are to be retrieved. Must refer to a
        /// currently running process.</param>
        /// <returns>A string containing the full command-line used to start the specified process, or <see langword="null"/> if it has
        /// none, or nothing but white space.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="processId"/> is zero.</exception>
        /// <exception cref="ArgumentException">Thrown if no process has that identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not query the process, or it has begun exiting.</exception>
        /// <exception cref="BadImageFormatException">Thrown if the process has pointed its command line at an address that cannot be read from at all, such as one out of alignment.</exception>
        /// <exception cref="Win32Exception">Thrown if the command line cannot be read for any other reason, as an isolated process's cannot.</exception>
        public static string? GetProcessCommandLine(uint processId)
        {
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, processId);
            return GetProcessCommandLine(hProcess);
        }

        /// <summary>
        /// Retrieves the full command-line string used to start the specified process.
        /// </summary>
        /// <remarks>The kernel's own processes have no command line, and a process can empty or blank its own.</remarks>
        /// <param name="hProcess">A SafeProcessHandle representing the handle to the process whose command-line arguments are to be retrieved.</param>
        /// <returns>A string containing the complete command-line used to launch the specified process, or <see langword="null"/> if it
        /// has none, or nothing but white space.</returns>
        internal static string? GetProcessCommandLine(SafeProcessHandle hProcess)
        {
            try
            {
                // Get the required buffer size and allocate it.
                _ = NativeMethods.NtQueryInformationProcess(hProcess, PROCESSINFOCLASS.ProcessCommandLineInformation, ProcessInformation: null, out uint requiredLength);
                Span<byte> buffer = stackalloc byte[(int)requiredLength];

                // Return a managed string from the filled buffer.
                _ = NativeMethods.NtQueryInformationProcess(hProcess, PROCESSINFOCLASS.ProcessCommandLineInformation, buffer, out _);
                ref readonly UNICODE_STRING unicodeString = ref buffer.AsReadOnlyStructure<UNICODE_STRING>();
                return unicodeString.ToManagedString();
            }
            catch (Win32Exception ex) when (ex.InnerException is NtStatusException ntStatusException && ntStatusException.NtStatus == NTSTATUS.STATUS_NOT_FOUND)
            {
                // The kernel answers that there is none, whatever the buffer.
                return null;
            }
            catch (FormatException)
            {
                // What ToManagedString() throws for nothing but white space.
                return null;
            }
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
        public static FileInfo GetProcessImageName(uint processId)
        {
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            return GetProcessImageName(processId, ntPathLookupTable: null);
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
        internal static FileInfo GetProcessImageName(uint processId, ReadOnlyDictionary<string, string>? ntPathLookupTable)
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
            try
            {
                // QueryFullProcessImageName is the standard API for this purpose.
                return QueryFullProcessImageName(hProcess);
            }
            catch (Exception ex1)
            {
                // Built here rather than up front, as the call above answers for everything bar the kernel's own processes.
                ntPathLookupTable ??= FileSystemUtilities.MakeNtPathLookupTable();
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
            string imageName;
            unsafe
            {
                const ushort imageNameLength = ushort.MaxValue / sizeof(char);
                char[] imageNameBuffer = ArrayPool<char>.Shared.Rent(imageNameLength);
                try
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
                finally
                {
                    ArrayPool<char>.Shared.Return(imageNameBuffer);
                }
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
            // The device name runs to the separator after its second component, as in \Device\HarddiskVolume1.
            int ntDeviceNameEnd = ntPath.IndexOf('\\', ntPath.IndexOf('\\', 1) + 1);
            string ntDeviceName = ntDeviceNameEnd < 0 ? ntPath : ntPath[..ntDeviceNameEnd];
            return !ntPathLookupTable.TryGetValue(ntDeviceName, out string? driveLetter)
                ? throw new FormatException($"Unable to find drive letter for NT device [{ntDeviceName}], derived from NT path [{ntPath}].")
                : ntPath.Replace(ntDeviceName, driveLetter, StringComparison.OrdinalIgnoreCase);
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
