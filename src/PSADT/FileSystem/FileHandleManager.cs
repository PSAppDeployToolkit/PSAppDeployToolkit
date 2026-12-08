using System;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.Interop.Utilities;
using PSADT.ProcessManagement;
using PSADT.Utilities;
using Windows.Wdk.Foundation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Memory;
using Windows.Win32.System.Threading;

namespace PSADT.FileSystem
{
    /// <summary>
    /// Provides methods to manage file handles.
    /// </summary>
    public static class FileHandleManager
    {
        /// <summary>
        /// Static constructor to set up the necessary function pointers.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1810:Initialize reference type static fields inline", Justification = "The static constructor is required here.")]
        static FileHandleManager()
        {
            // Internal helper to get the required buffer size for object types information.
            static int GetObjectTypesBufferSize(int queryBufferSize)
            {
                _ = NativeMethods.NtQueryObject(Handle: null, Interop.OBJECT_INFORMATION_CLASS.ObjectTypesInformation, stackalloc byte[queryBufferSize], out uint requiredLength, retrievingLength: true);
                return (int)requiredLength;
            }

            // Build the StartRoutine template once during static initialization.
            using (FreeLibrarySafeHandle hKernel32Ptr = NativeMethods.LoadLibraryEx("kernel32.dll"))
            using (FreeLibrarySafeHandle hNtdllPtr = NativeMethods.LoadLibraryEx("ntdll.dll"))
            {
                // Find GetFileType, which a thread starts at to ask a handle's type.
                GetFileTypeRoutine = NativeMethods.GetProcAddress(hKernel32Ptr, "GetFileType");

                // Build the start routine stub to call NtQueryObject and exit the thread once done.
                FARPROC ntQueryObject = NativeMethods.GetProcAddress(hNtdllPtr, "NtQueryObject");
                FARPROC exitThread = NativeMethods.GetProcAddress(hKernel32Ptr, "ExitThread");
                int handleOffset, bufferOffset, bufferLengthOffset; List<byte> startRoutine = [];
                Architecture processArchitecture = RuntimeInformation.ProcessArchitecture;
                if (processArchitecture is Architecture.X64)
                {
                    // mov rcx, handle (placeholder)
                    startRoutine.Add(0x48); startRoutine.Add(0xB9);
                    handleOffset = startRoutine.Count; startRoutine.AddRange(new byte[8]); // placeholder for handle

                    // mov rdx, infoClass (ObjectNameInformation = 1)
                    startRoutine.Add(0x48); startRoutine.Add(0xBA);
                    startRoutine.AddRange(BitConverter.GetBytes((ulong)(uint)Interop.OBJECT_INFORMATION_CLASS.ObjectNameInformation));

                    // mov r8, buffer (placeholder)
                    startRoutine.Add(0x49); startRoutine.Add(0xB8);
                    bufferOffset = startRoutine.Count; startRoutine.AddRange(new byte[8]); // placeholder for buffer

                    // mov r9, bufferSize (placeholder)
                    startRoutine.Add(0x49); startRoutine.Add(0xB9);
                    bufferLengthOffset = startRoutine.Count; startRoutine.AddRange(new byte[8]); // placeholder for buffer length

                    // sub rsp, 0x28 — shadow space + ReturnLength
                    startRoutine.Add(0x48); startRoutine.Add(0x83); startRoutine.Add(0xEC); startRoutine.Add(0x28);

                    // mov qword [rsp + 0x20], 0  (null for PULONG ReturnLength)
                    startRoutine.Add(0x48); startRoutine.Add(0xC7); startRoutine.Add(0x44); startRoutine.Add(0x24); startRoutine.Add(0x20);
                    startRoutine.AddRange(new byte[4]); // 0

                    // mov rax, NtQueryObject
                    startRoutine.Add(0x48); startRoutine.Add(0xB8);
                    startRoutine.AddRange(BitConverter.GetBytes((ulong)ntQueryObject.Value));

                    // call rax
                    startRoutine.Add(0xFF); startRoutine.Add(0xD0);

                    // mov ecx, eax (exit code)
                    startRoutine.Add(0x89); startRoutine.Add(0xC1);

                    // mov rax, ExitThread
                    startRoutine.Add(0x48); startRoutine.Add(0xB8);
                    startRoutine.AddRange(BitConverter.GetBytes((ulong)exitThread.Value));

                    // call rax
                    startRoutine.Add(0xFF); startRoutine.Add(0xD0);
                    NtQueryObjectStartRoutineTemplate = new([.. startRoutine], handleOffset, bufferOffset, bufferLengthOffset);
                }
                else if (processArchitecture is Architecture.X86)
                {
                    // push NULL (ReturnLength)
                    startRoutine.Add(0x6A);
                    startRoutine.Add(0x00);

                    // push bufferSize (placeholder)
                    startRoutine.Add(0x68);
                    bufferLengthOffset = startRoutine.Count; startRoutine.AddRange(new byte[4]); // placeholder

                    // push buffer (placeholder)
                    startRoutine.Add(0x68);
                    bufferOffset = startRoutine.Count; startRoutine.AddRange(new byte[4]); // placeholder

                    // push infoClass (ObjectNameInformation = 1)
                    startRoutine.Add(0x68);
                    startRoutine.AddRange(BitConverter.GetBytes((int)Interop.OBJECT_INFORMATION_CLASS.ObjectNameInformation));

                    // push handle (placeholder)
                    startRoutine.Add(0x68);
                    handleOffset = startRoutine.Count; startRoutine.AddRange(new byte[4]); // placeholder

                    // mov eax, NtQueryObject
                    startRoutine.Add(0xB8);
                    startRoutine.AddRange(BitConverter.GetBytes(ntQueryObject.Value.ToInt32()));

                    // call eax
                    startRoutine.Add(0xFF); startRoutine.Add(0xD0);

                    // push eax (NTSTATUS)
                    startRoutine.Add(0x50);

                    // mov eax, ExitThread
                    startRoutine.Add(0xB8);
                    startRoutine.AddRange(BitConverter.GetBytes(exitThread.Value.ToInt32()));

                    // call eax
                    startRoutine.Add(0xFF); startRoutine.Add(0xD0);
                    NtQueryObjectStartRoutineTemplate = new([.. startRoutine], handleOffset, bufferOffset, bufferLengthOffset);
                }
                else if (processArchitecture is Architecture.Arm64)
                {
                    // x0 = handle (placeholder - 4 instructions)
                    List<uint> code = [];
                    handleOffset = code.Count * 4; code.AddRange(NativeUtilities.Load64(0, 0)); // placeholder

                    // x1 = infoClass (ObjectNameInformation = 1)
                    code.AddRange(NativeUtilities.Load64(1, (ulong)Interop.OBJECT_INFORMATION_CLASS.ObjectNameInformation));

                    // x2 = buffer (placeholder - 4 instructions)
                    bufferOffset = code.Count * 4; code.AddRange(NativeUtilities.Load64(2, 0)); // placeholder

                    // x3 = bufferSize (placeholder - 4 instructions)
                    bufferLengthOffset = code.Count * 4; code.AddRange(NativeUtilities.Load64(3, 0)); // placeholder

                    // x4 = NULL (for ReturnLength)
                    code.AddRange(NativeUtilities.Load64(4, 0));

                    // x16 = NtQueryObject
                    code.AddRange(NativeUtilities.Load64(16, (ulong)ntQueryObject.Value.ToInt64()));

                    // blr x16 (branch with link to x16)
                    code.Add(NativeUtilities.EncodeBlr(16));

                    // x16 = ExitThread (x0 already contains result, move to x0 for ExitThread (no-op, already there))
                    code.AddRange(NativeUtilities.Load64(16, (ulong)exitThread.Value.ToInt64()));

                    // br x16
                    code.Add(NativeUtilities.EncodeBr(16));

                    // Convert instruction list to byte array
                    foreach (uint instr in code)
                    {
                        startRoutine.AddRange(BitConverter.GetBytes(instr));
                    }
                    NtQueryObjectStartRoutineTemplate = new([.. startRoutine], handleOffset, bufferOffset, bufferLengthOffset);
                }
                else
                {
                    HandleUnsupportedArchitecture();
                }
            }

            // Allocate an appropriately sized buffer and query the system for object types information.
            int objectTypesSize = NativeMethods.ObjectInfoClassSizes[Interop.OBJECT_INFORMATION_CLASS.ObjectTypesInformation];
            int objectTypeSize = NativeMethods.ObjectInfoClassSizes[Interop.OBJECT_INFORMATION_CLASS.ObjectTypeInformation];
            Span<byte> typesBufferPtr = stackalloc byte[GetObjectTypesBufferSize(objectTypesSize)];
            _ = NativeMethods.NtQueryObject(Handle: null, Interop.OBJECT_INFORMATION_CLASS.ObjectTypesInformation, typesBufferPtr, out _);

            // Read the number of types from the buffer and store the built-out dictionary.
            ref readonly OBJECT_TYPES_INFORMATION typesInfo = ref typesBufferPtr.AsReadOnlyStructure<OBJECT_TYPES_INFORMATION>();
            uint typesCount = typesInfo.NumberOfTypes; Dictionary<ushort, string> typeTable = new((int)typesCount);
            int ptrOffset = (int)NativeMethods.ALIGN_UP_POINTER<nint>(objectTypesSize);
            for (uint i = 0; i < typesCount; i++)
            {
                // Marshal the data into our structure and add the necessary values to the dictionary.
                ref readonly OBJECT_TYPE_INFORMATION typeInfo = ref typesBufferPtr[ptrOffset..].AsReadOnlyStructure<OBJECT_TYPE_INFORMATION>();
                typeTable.Add(typeInfo.TypeIndex, typeInfo.TypeName.ToManagedString());
                ptrOffset += objectTypeSize + (int)NativeMethods.ALIGN_UP_POINTER<nint>(typeInfo.TypeName.MaximumLength);
            }
            ObjectTypeLookupTable = typeTable.ToFrozenDictionary();
        }

        /// <summary>
        /// Retrieves a collection of open file handles on the system, optionally filtered by a specified directory
        /// path.
        /// </summary>
        /// <remarks>This method queries the system for extended handle information and may require
        /// elevated permissions to access certain handles. It is designed to efficiently gather information about file
        /// handles, potentially using parallel processing to improve performance.</remarks>
        /// <param name="path">The optional path filter for the open file handles, matching that path and anything within it.
        /// If null, all open file handles are returned.</param>
        /// <returns>A read-only list of FileHandleInfo objects representing the open file handles that match the specified
        /// path.</returns>
        /// <exception cref="ArgumentException">Thrown if <paramref name="path"/> is empty or consists only of white space.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There is no zero value for the enums in question.")]
        public static IReadOnlyList<FileHandleInfo> GetOpenHandles(string? path = null)
        {
            // Internal helper to get the required buffer size for extended handle information.
            static int GetExtendedHandleBufferSize(int queryBufferSize)
            {
                _ = NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemExtendedHandleInformation, stackalloc byte[queryBufferSize], out uint requiredLength, retrievingLength: true);
                return (int)requiredLength;
            }

            // Internal helper to tell whether a handle's path is the one asked for or within it, not a sibling merely sharing its start.
            static bool IsPathOrWithin(string dosPath, string path)
            {
                return dosPath.StartsWith(path, StringComparison.OrdinalIgnoreCase) && (dosPath.Length == path.Length || dosPath[path.Length] == '\\');
            }

            // Allocate an appropriately sized buffer and query the system for extended handle information. We increase
            // the size slightly to account for new handles being created between the size check and the actual query.
            if (path is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(path);
            }
            string? pathToMatch = path?.TrimEnd('\\');
            int handleInfoExSize = Unsafe.SizeOf<SYSTEM_HANDLE_INFORMATION_EX>();
            int handleEntryExSize = Unsafe.SizeOf<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>();
            byte[] handleBuffer = new byte[GetExtendedHandleBufferSize(handleInfoExSize + handleEntryExSize) * 5 / 4];
            _ = NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemExtendedHandleInformation, handleBuffer, out _);

            // Use thread-local storage for both the object buffer and the reusable StartRoutine buffer.
            using ThreadLocal<(SafePinnedGCHandle ObjectBuffer, SafeVirtualAllocHandle StartRoutineBuffer)> threadBuffers = new
            (
                static () => (SafePinnedGCHandle.Alloc(new byte[ObjectNameBufferLength]), SafeVirtualAllocHandle.Alloc(NtQueryObjectStartRoutineTemplate.Bytes.Length, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE).Write(NtQueryObjectStartRoutineTemplate.Bytes)),
                trackAllValues: true
            );

            // Each process holding a file handle is opened once, however many it holds, and kept open until they are all named.
            Dictionary<uint, SafeProcessHandle?> fileProcessHandles = [];
            try
            {
                ref readonly SYSTEM_HANDLE_INFORMATION_EX handleInfo = ref handleBuffer.AsReadOnlyStructure<SYSTEM_HANDLE_INFORMATION_EX>();
                Dictionary<uint, SystemProcessInformation> runningProcesses = SystemProcessInformation.Enumerate().ToDictionary(static p => p.ProcessId);
                ReadOnlyDictionary<string, string> ntPathLookupTable = FileSystemUtilities.MakeNtPathLookupTable();
                using SafeProcessHandle currentProcessHandle = NativeMethods.GetCurrentProcess();
                List<(int Index, SafeProcessHandle FileProcessHandle, string ProcessName)> fileHandles = [];
                for (int i = 0; i < (int)handleInfo.NumberOfHandles; i++)
                {
                    // Read the handle information into a structure, skipping over if the handle's value is not valid or it's not a file handle.
                    ref readonly SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX sysHandle = ref handleBuffer.AsSpan(handleInfoExSize + (handleEntryExSize * i)).AsReadOnlyStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>();
                    if (sysHandle.HandleValue is 0 || !ObjectTypeLookupTable.TryGetValue(sysHandle.ObjectTypeIndex, out string? objectType) || !"File".Equals(objectType, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // Retrieve the owning process as the snapshot describes it, skipping to the next iteration if it has exited since the handles were read.
                    uint processId = (uint)sysHandle.UniqueProcessId;
                    if (!runningProcesses.TryGetValue(processId, out SystemProcessInformation? processInfo) || processInfo.ProcessName.Length is 0)
                    {
                        continue;
                    }

                    // Open the process at its first file handle, skipping all of them if it cannot be opened, or is no longer the one the snapshot describes.
                    if (!fileProcessHandles.TryGetValue(processId, out SafeProcessHandle? fileProcessHandle))
                    {
                        fileProcessHandles.Add(processId, fileProcessHandle = OpenProcessForDuplication(processInfo));
                    }
                    if (fileProcessHandle is not null)
                    {
                        fileHandles.Add((i, fileProcessHandle, processInfo.ProcessName));
                    }
                }

                // Name each file handle through the handle to its process.
                ConcurrentBag<FileHandleInfo> openFileHandleInfoList = [];
                _ = Parallel.ForEach(fileHandles, fileHandle =>
                {
                    // Duplicate the handle into our process, and get its name to check if it's a disk handle and a hard drive path.
                    ref readonly SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX sysHandle = ref handleBuffer.AsSpan(handleInfoExSize + (handleEntryExSize * fileHandle.Index)).AsReadOnlyStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>();
                    string objectName;
                    using (SafeFileHandle fileOpenHandle = new((HANDLE)sysHandle.HandleValue, ownsHandle: false))
                    using (SafeFileHandle? fileDupHandle = DuplicateHandle(fileHandle.FileProcessHandle, fileOpenHandle, currentProcessHandle, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS))
                    {
                        if (fileDupHandle is null || (objectName = GetHandleNtPath(fileDupHandle, currentProcessHandle, threadBuffers.Value) ?? string.Empty).Length is 0)
                        {
                            return;
                        }
                    }

                    // Skip to next iteration if the handle doesn't meet our criteria.
                    if (!objectName.StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    // Add the handle information to the list if it is the specified path or within it.
                    int objectNameKeyEnd = objectName.IndexOf('\\', objectName.IndexOf('\\', 1) + 1);
                    string objectNameKey = objectNameKeyEnd < 0 ? objectName : objectName[..objectNameKeyEnd];
                    if (ntPathLookupTable.TryGetValue(objectNameKey, out string? driveLetter) && string.Concat(driveLetter.AsSpan(), objectName.AsSpan(objectNameKey.Length)) is string dosPath && (pathToMatch is null || IsPathOrWithin(dosPath, pathToMatch)))
                    {
                        openFileHandleInfoList.Add(new(in sysHandle, fileHandle.ProcessName, dosPath, objectName, "File"));
                    }
                });

                // Copied once; spreading the bag would copy it twice, as its enumerator works from a snapshot of its own.
                return Array.AsReadOnly(openFileHandleInfoList.ToArray());
            }
            finally
            {
                foreach (SafeProcessHandle? fileProcessHandle in fileProcessHandles.Values)
                {
                    fileProcessHandle?.Dispose();
                }
                foreach ((SafePinnedGCHandle objectBuffer, SafeVirtualAllocHandle startRoutineBuffer) in threadBuffers.Values)
                {
                    using (startRoutineBuffer)
                    using (objectBuffer)
                    {
                        continue;
                    }
                }
            }
        }

        /// <summary>
        /// Closes the specified open file handles in the processes holding them.
        /// </summary>
        /// <remarks>Each handle is closed by duplicating it with the flag that closes the source, which releases the
        /// original. A handle is named only by the process holding it and its value within that process, and Windows
        /// gives both of those out again as soon as they are freed, so a handle recorded a moment ago can by then be
        /// anything at all. Each one is confirmed to still name the file it was recorded against before it is closed,
        /// which is why these have to be the records <see cref="GetOpenHandles(string?)"/> returned rather than the
        /// handle values out of them. One that cannot be confirmed is left alone: it has either gone already, which is
        /// what closing it was for, or it is not the handle that was recorded. That includes one a synchronous operation
        /// is pending on, which is not named until the operation ends, and could not be closed before then either. A
        /// handle this process holds is left alone too, as closing it would pull it from under the code using it.</remarks>
        /// <param name="handles">The open file handles to close, as returned by <see cref="GetOpenHandles(string?)"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="handles"/> is null.</exception>
        public static void CloseHandles(IReadOnlyList<FileHandleInfo> handles)
        {
            ArgumentNullException.ThrowIfNull(handles);
            using SafeProcessHandle currentProcessHandle = NativeMethods.GetCurrentProcess();
            using SafePinnedGCHandle objectBuffer = SafePinnedGCHandle.Alloc(new byte[ObjectNameBufferLength]);
            using SafeVirtualAllocHandle startRoutineBuffer = SafeVirtualAllocHandle.Alloc(NtQueryObjectStartRoutineTemplate.Bytes.Length, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);
            _ = startRoutineBuffer.Write(NtQueryObjectStartRoutineTemplate.Bytes);
            foreach (FileHandleInfo handle in handles)
            {
                CloseHandle(handle, currentProcessHandle, (objectBuffer, startRoutineBuffer));
            }
        }

        /// <summary>
        /// Closes one open file handle in the process holding it, where it still names the file it was recorded against.
        /// </summary>
        /// <param name="handle">The open file handle to close.</param>
        /// <param name="currentProcessHandle">A handle to this process, which each duplicate is made into.</param>
        /// <param name="buffers">The buffers the handle's name is written to and the executable copy of the routine that asks the handle its name.</param>
        private static void CloseHandle(FileHandleInfo handle, SafeProcessHandle currentProcessHandle, (SafePinnedGCHandle, SafeVirtualAllocHandle) buffers)
        {
            // This process's own handles are left alone, as closing one pulls it from under the code using it.
            if (handle.HandleInfo.UniqueProcessId == AccountUtilities.CallerProcessId)
            {
                return;
            }

            // The process holding the handle may have exited since it was recorded, taking the handle with it.
            using SafeProcessHandle? fileProcessHandle = OpenProcessForDuplication((uint)handle.HandleInfo.UniqueProcessId);
            if (fileProcessHandle is null)
            {
                return;
            }

            // Take a copy that leaves the original in place and ask it what it names now.
            using SafeFileHandle fileOpenHandle = new((HANDLE)handle.HandleInfo.HandleValue, ownsHandle: false);
            using SafeFileHandle? fileDupHandle = DuplicateHandle(fileProcessHandle, fileOpenHandle, currentProcessHandle, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
            if (fileDupHandle is null || !handle.NtPath.Equals(GetHandleNtPath(fileDupHandle, currentProcessHandle, buffers), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Naming it can take half a second, in which the value can be given out again, so check it still names that object.
            using SafeFileHandle? fileRecheckHandle = DuplicateHandle(fileProcessHandle, fileOpenHandle, currentProcessHandle, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
            if (fileRecheckHandle is null || !NativeMethods.CompareObjectHandles(fileDupHandle, fileRecheckHandle))
            {
                return;
            }

            // The handle is the one that was recorded, so take the copy that closes the original.
            DuplicateHandle(fileProcessHandle, fileOpenHandle, currentProcessHandle, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_CLOSE_SOURCE)?.Dispose();
        }

        /// <summary>
        /// Opens the process holding a handle, for duplicating that handle out of it.
        /// </summary>
        /// <remarks>A process that has exited, or that will not be opened by this caller, is reported rather than
        /// raised: its handle is not closed either way, and a sweep of the whole machine returns plenty of both. The
        /// answer is returned rather than handed back through an out parameter because only a using declaration
        /// satisfies CA2000 here, and that needs the handle to be the value of an expression.</remarks>
        /// <param name="processId">The process to open.</param>
        /// <returns>A handle to the process, which the caller owns, or null where it has exited or will not be opened.</returns>
        private static SafeProcessHandle? OpenProcessForDuplication(uint processId)
        {
            // The private function is here mostly to suppress CA2000 reports from the analyser.
            try
            {
                return NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_DUP_HANDLE, bInheritHandle: false, processId);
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

        /// <summary>
        /// Opens the process a snapshot entry describes, for duplicating handles out of it.
        /// </summary>
        /// <remarks>The process is opened by its identifier, which Windows gives out again once the process holding it has
        /// gone, so it is only kept where it started when the entry says it did.</remarks>
        /// <param name="processInfo">The snapshot entry describing the process.</param>
        /// <returns>A handle to the process, which the caller owns, or null where it has exited, will not be opened by this
        /// caller, or is a later process given the same identifier.</returns>
        private static SafeProcessHandle? OpenProcessForDuplication(SystemProcessInformation processInfo)
        {
            SafeProcessHandle? hProcess = null;
            try
            {
                hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_DUP_HANDLE, bInheritHandle: false, processInfo.ProcessId);
                _ = NativeMethods.GetProcessTimes(hProcess, out System.Runtime.InteropServices.ComTypes.FILETIME creationTime, out _, out _, out _);
                if (creationTime.ToDateTimeUtc() != processInfo.CreateTimeUtc)
                {
                    return null;
                }
                SafeProcessHandle openedProcess = hProcess;
                hProcess = null;
                return openedProcess;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            catch (ArgumentException)
            {
                return null;
            }
            finally
            {
                hProcess?.Dispose();
            }
        }

        /// <summary>
        /// Duplicates a handle held by another process into this one.
        /// </summary>
        /// <remarks>Opening the process says nothing about the handle: the process is free to have closed it since it
        /// was recorded, and Windows gives the freed value straight back out. A value naming nothing is reported as
        /// such, since the file it was recorded against is no longer held by it either way, and so is one naming
        /// something that refuses to be duplicated, since that file did not refuse when it was recorded. Every other
        /// failure is raised.</remarks>
        /// <param name="sourceProcessHandle">The process holding the handle.</param>
        /// <param name="sourceHandle">The handle to duplicate, as held by that process.</param>
        /// <param name="targetProcessHandle">A handle to this process, which the duplicate is made into.</param>
        /// <param name="options">What to do with the source handle, which is left alone unless told otherwise.</param>
        /// <returns>The duplicate, which the caller owns, or null where that process has no handle by that value, or
        /// one that refuses to be duplicated.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There is no zero value for the enums in question.")]
        private static SafeFileHandle? DuplicateHandle(SafeProcessHandle sourceProcessHandle, SafeFileHandle sourceHandle, SafeProcessHandle targetProcessHandle, DUPLICATE_HANDLE_OPTIONS options)
        {
            try
            {
                _ = NativeMethods.DuplicateHandle(sourceProcessHandle, sourceHandle, targetProcessHandle, out SafeFileHandle duplicateHandle, 0, bInheritHandle: false, options);
                return duplicateHandle;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is ((int)WIN32_ERROR.ERROR_NOT_SUPPORTED) or ((int)WIN32_ERROR.ERROR_INVALID_HANDLE))
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the NT path named by a handle held by this process, where it names a file on disk.
        /// </summary>
        /// <remarks>Asking a synchronous file object its name waits until any synchronous operation pending on it has
        /// ended, which can be never, so the name is asked for on a thread of its own that is terminated if it has not
        /// answered within half a second. Termination only starts that thread on its way out, and the kernel can still
        /// write the name until it has gone, so that is waited for. The thread is started without the DLL thread attach
        /// notifications, which keeps it off the loader lock: one terminated while holding that lock orphans it and
        /// hangs every later load. Its routine reaches everything through addresses baked into it. Asking a redirected
        /// file its type can wait the same way, so the type is asked for first on a thread of the same kind, started at
        /// GetFileType itself and read from its exit code. A handle whose type isn't given in time, or at all, is passed
        /// over.</remarks>
        /// <param name="handle">The handle to name. Must be held by this process.</param>
        /// <param name="currentProcessHandle">A handle to this process, which the thread is created in.</param>
        /// <param name="buffers">The buffers the name is written to and the executable copy of the routine the thread runs.</param>
        /// <returns>The NT path the handle names, or null where it names none, does not name a file on disk, or was not typed or named in time.</returns>
        private static string? GetHandleNtPath(SafeFileHandle handle, SafeProcessHandle currentProcessHandle, (SafePinnedGCHandle Object, SafeVirtualAllocHandle StartRoutine) buffers)
        {
            // Internal helper to wait for a query thread, terminating it if it hasn't answered in time.
            static uint WaitForQueryThread(SafeWaitHandle hThread)
            {
                // Terminate the thread if it's taking longer than our timeout (the query has hung), then wait for it to have gone; otherwise just get the exit code.
                if (NativeMethods.WaitForSingleObject(hThread, 500) is not WAIT_EVENT.WAIT_OBJECT_0)
                {
                    _ = NativeMethods.NtTerminateThread(hThread, NTSTATUS.STATUS_TIMEOUT);
                    _ = NativeMethods.WaitForSingleObject(hThread, PInvoke.INFINITE);
                }
                _ = NativeMethods.GetExitCodeThread(hThread, out uint exitCode);
                return exitCode;
            }

            // Ask on threads of their own, keeping the handle and buffer alive until each has gone.
            bool handleAddRef = false; bool objectBufferAddRef = false;
            try
            {
                // Only a file on disk is named, as nothing else is looked for.
                handle.DangerousAddRef(ref handleAddRef);
                _ = NativeMethods.NtCreateThreadEx(out SafeWaitHandle hTypeThread, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, currentProcessHandle, GetFileTypeRoutine, handle.DangerousGetHandle(), THREAD_CREATE_FLAGS.THREAD_CREATE_FLAGS_SKIP_THREAD_ATTACH);
                using (hTypeThread)
                {
                    if (WaitForQueryThread(hTypeThread) is not (uint)FILE_TYPE.FILE_TYPE_DISK)
                    {
                        return null;
                    }
                }

                // Ask for its name, through the patched routine.
                buffers.Object.DangerousAddRef(ref objectBufferAddRef);
                PatchStartRoutineBuffer(buffers.StartRoutine, handle.DangerousGetHandle(), buffers.Object.DangerousGetHandle(), buffers.Object.Length);
                _ = NativeMethods.FlushInstructionCache(currentProcessHandle, buffers.StartRoutine, (nuint)buffers.StartRoutine.Length);
                _ = NativeMethods.NtCreateThreadEx(out SafeWaitHandle hThread, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, currentProcessHandle, buffers.StartRoutine, CreateFlags: THREAD_CREATE_FLAGS.THREAD_CREATE_FLAGS_SKIP_THREAD_ATTACH);
                NTSTATUS res;
                using (hThread)
                {
                    res = unchecked((NTSTATUS)(int)WaitForQueryThread(hThread));
                }

                // Handle the result of the NtQueryObject call; returning early on certain expected failure codes.
                if (res == NTSTATUS.STATUS_TIMEOUT || res == NTSTATUS.STATUS_NOT_SUPPORTED || res == NTSTATUS.STATUS_OBJECT_PATH_INVALID || res == NTSTATUS.STATUS_ACCESS_DENIED || res == NTSTATUS.STATUS_PIPE_DISCONNECTED)
                {
                    return null;
                }
                if (res != NTSTATUS.STATUS_SUCCESS)
                {
                    throw ExceptionUtilities.GetException(res);
                }
                ref readonly OBJECT_NAME_INFORMATION objectBufferData = ref buffers.Object.AsReadOnlyStructure<OBJECT_NAME_INFORMATION>();
                return objectBufferData.Name.Length is not 0 ? objectBufferData.Name.ToManagedString() : null;
            }
            finally
            {
                if (handleAddRef)
                {
                    handle.DangerousRelease();
                }
                if (objectBufferAddRef)
                {
                    buffers.Object.DangerousRelease();
                }
            }
        }

        /// <summary>
        /// Patches the StartRoutine buffer with the variable values (handle and buffer pointers).
        /// </summary>
        /// <param name="startRoutineBuffer">The pre-allocated startRoutine buffer.</param>
        /// <param name="fileHandle">The file handle to query.</param>
        /// <param name="infoBuffer">The buffer to receive the object name.</param>
        /// <param name="infoBufferLength">The length of the info buffer.</param>
        private static void PatchStartRoutineBuffer(SafeVirtualAllocHandle startRoutineBuffer, nint fileHandle, nint infoBuffer, int infoBufferLength)
        {
            // Patch the handle and buffer pointers into the StartRoutine template.
            Architecture processArchitecture = RuntimeInformation.ProcessArchitecture;
            if (processArchitecture is Architecture.X64)
            {
                // Patch handle at offset (mov rcx, handle -> 2 bytes opcode + 8 bytes value)
                // Patch buffer at offset (mov r8, buffer -> 3 bytes opcode + 8 bytes value)
                // Patch buffer length at offset (mov r9, bufferSize -> 3 bytes opcode + 8 bytes value)
                _ = startRoutineBuffer.WriteInt64(fileHandle, NtQueryObjectStartRoutineTemplate.HandleOffset);
                _ = startRoutineBuffer.WriteInt64(infoBuffer, NtQueryObjectStartRoutineTemplate.BufferOffset);
                _ = startRoutineBuffer.WriteInt64(infoBufferLength, NtQueryObjectStartRoutineTemplate.BufferLengthOffset);
            }
            else if (processArchitecture is Architecture.X86)
            {
                // Patch buffer length (push bufferSize)
                // Patch buffer (push buffer)
                // Patch handle (push handle)
                _ = startRoutineBuffer.WriteInt32(infoBufferLength, NtQueryObjectStartRoutineTemplate.BufferLengthOffset);
                _ = startRoutineBuffer.WriteInt32((int)infoBuffer, NtQueryObjectStartRoutineTemplate.BufferOffset);
                _ = startRoutineBuffer.WriteInt32((int)fileHandle, NtQueryObjectStartRoutineTemplate.HandleOffset);
            }
            else if (processArchitecture is Architecture.Arm64)
            {
                // For ARM64, we need to regenerate the MOVZ/MOVK sequences for each 64-bit value. Each instruction is 4 bytes, patch in place.
                // Handle is at x0 (instructions 0-3), buffer is at x2 (instructions 8-11), length is at x3 (instructions 12-15).
                uint[] handleInstrs = [.. NativeUtilities.Load64(0, (ulong)fileHandle)];
                uint[] bufferInstrs = [.. NativeUtilities.Load64(2, (ulong)infoBuffer)];
                uint[] lengthInstrs = [.. NativeUtilities.Load64(3, (ulong)infoBufferLength)];
                for (int j = 0; j < 4; j++)
                {
                    _ = startRoutineBuffer.WriteInt32(unchecked((int)handleInstrs[j]), NtQueryObjectStartRoutineTemplate.HandleOffset + (j * 4));
                    _ = startRoutineBuffer.WriteInt32(unchecked((int)bufferInstrs[j]), NtQueryObjectStartRoutineTemplate.BufferOffset + (j * 4));
                    _ = startRoutineBuffer.WriteInt32(unchecked((int)lengthInstrs[j]), NtQueryObjectStartRoutineTemplate.BufferLengthOffset + (j * 4));
                }
            }
            else
            {
                HandleUnsupportedArchitecture();
            }
        }

        /// <summary>
        /// Throws a PlatformNotSupportedException to indicate that the current processor architecture is not supported.
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown when the method is called on an unsupported processor architecture.</exception>
        private static void HandleUnsupportedArchitecture()
        {
            throw new PlatformNotSupportedException("Unsupported architecture: " + RuntimeInformation.ProcessArchitecture);
        }

        /// <summary>
        /// The lookup table of object types.
        /// </summary>
        private static readonly FrozenDictionary<ushort, string> ObjectTypeLookupTable;

        /// <summary>
        /// The pre-built StartRoutine template.
        /// </summary>
        private static readonly (byte[] Bytes, int HandleOffset, int BufferOffset, int BufferLengthOffset) NtQueryObjectStartRoutineTemplate;

        /// <summary>
        /// The address of GetFileType, which a thread starts at to ask a handle's type.
        /// </summary>
        private static readonly FARPROC GetFileTypeRoutine;

        /// <summary>
        /// The length of the buffer a handle's name is written to, which holds the longest a UNICODE_STRING can be, so no
        /// name is refused for its length.
        /// </summary>
        private static readonly int ObjectNameBufferLength = Unsafe.SizeOf<OBJECT_NAME_INFORMATION>() + ushort.MaxValue;
    }
}
