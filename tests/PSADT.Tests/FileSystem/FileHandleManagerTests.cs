using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.Interop.Utilities;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Windows.Wdk.Foundation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Memory;
using Windows.Win32.System.Threading;
using Windows.Win32.System.WindowsProgramming;
using Xunit;

namespace PSADT.Tests.FileSystem
{
    /// <summary>
    /// Tests the system-wide open handle enumeration.
    /// </summary>
    /// <remarks>
    /// This is what answers "which process is holding this file open", so what matters is that a handle
    /// the test itself is holding is found, described correctly, and filtered on properly. The enumeration
    /// walks every handle on the machine and resolves each name by duplicating the handle into this
    /// process, so it also has to cope with the processes an ordinary caller cannot open at all; that it
    /// returns rather than throwing is asserted here too, since an unelevated run is the normal case.
    /// <para>
    /// Closing a handle reaches into another process and takes something away from it, so a test may only do
    /// that to a suspended one it started, as the call leaves this process's own handles alone. So the only
    /// handle ever closed for real is a duplicate the test gave to such a process for the purpose; everywhere
    /// else, what is asserted is that the handle is left alone.
    /// </para>
    /// </remarks>
    [Collection(FileHandleSweepCollection.Name)]
    public sealed class FileHandleManagerTests
    {
        /// <summary>
        /// Verifies that a file this process is holding open is found, and attributed to this process.
        /// </summary>
        [Fact]
        public void GetOpenHandles_FindsAFileHeldByThisProcess()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("held.txt", "content");
            using Process current = Process.GetCurrentProcess();

            // Act
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(path);

            // Assert
            FileHandleInfo? found = handles.FirstOrDefault(h => h.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(found);
            Assert.Equal(current.ProcessName, found.ProcessName, ignoreCase: true);
            Assert.Equal("File", found.HandleType);
            Assert.StartsWith(@"\Device\", found.NtPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a file whose name ends in white space is reported by its own path.
        /// </summary>
        [Fact]
        public void GetOpenHandles_KeepsWhiteSpaceAtTheEndOfAFileName()
        {
            // Arrange: a file whose name ends in a no-break space
            using TempDirectory temp = new();
            string path = temp.GetPath("held\u00A0");

            // The prefix stops .NET Framework trimming the no-break space.
            File.WriteAllText(@"\\?\" + path, "content");

            // Act
            using FileStream held = new(@"\\?\" + path, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(path);

            // Assert
            Assert.Contains(handles, static handle => handle.FilePath.EndsWith("\\held\u00A0", StringComparison.Ordinal));
        }

        /// <summary>
        /// Verifies that every file one process holds open is found, as all of them are named through the one handle to that
        /// process.
        /// </summary>
        [Fact]
        public void GetOpenHandles_FindsEveryFileOneProcessHolds()
        {
            // Arrange
            using TempDirectory temp = new();
            string[] paths = [temp.WriteFile("first.txt", "content"), temp.WriteFile("second.txt", "content"), temp.WriteFile("third.txt", "content")];

            // Act
            using FileStream heldFirst = new(paths[0], FileMode.Open, FileAccess.Read, FileShare.Read);
            using FileStream heldSecond = new(paths[1], FileMode.Open, FileAccess.Read, FileShare.Read);
            using FileStream heldThird = new(paths[2], FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(temp.FullName);

            // Assert
            string[] found = [.. handles.Where(static h => h.HandleInfo.UniqueProcessId == PInvoke.GetCurrentProcessId()).Select(static h => h.FilePath)];
            Array.Sort(paths, StringComparer.OrdinalIgnoreCase);
            Array.Sort(found, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(paths, found, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that the same file is no longer reported once the handle is released, so the result
        /// reflects the machine now rather than a cached view.
        /// </summary>
        [Fact]
        public void GetOpenHandles_StopsReportingAFileOnceItIsReleased()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("released.txt", "content");

            // Act: held
            using (FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.NotEmpty(FileHandleManager.GetOpenHandles(path));
            }

            // Assert: released
            Assert.Empty(FileHandleManager.GetOpenHandles(path));
        }

        /// <summary>
        /// Verifies that filtering by path returns only that path, since the unfiltered enumeration covers
        /// the whole machine and a caller asking about one file should not have to sift it.
        /// </summary>
        [Fact]
        public void GetOpenHandles_FiltersToTheRequestedPath()
        {
            // Arrange
            using TempDirectory temp = new();
            string wanted = temp.WriteFile("wanted.txt", "content");
            string other = temp.WriteFile("other.txt", "content");

            // Act
            using FileStream heldWanted = new(wanted, FileMode.Open, FileAccess.Read, FileShare.Read);
            using FileStream heldOther = new(other, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(wanted);

            // Assert
            Assert.NotEmpty(handles);
            Assert.All(handles, h => Assert.Equal(wanted, h.FilePath, ignoreCase: true));
        }

        /// <summary>
        /// Verifies that filtering by a directory leaves out a sibling whose name merely starts with it, since closing
        /// what was found would otherwise reach into that sibling too.
        /// </summary>
        [Fact]
        public void GetOpenHandles_LeavesOutADirectoryThatOnlySharesThePathsStart()
        {
            // Arrange
            using TempDirectory temp = new();
            _ = temp.CreateSubdirectory("Wim1");
            _ = temp.CreateSubdirectory("Wim10");
            string wanted = temp.WriteFile(@"Wim1\wanted.txt", "content");
            string sibling = temp.WriteFile(@"Wim10\sibling.txt", "content");

            // Act
            using FileStream heldWanted = new(wanted, FileMode.Open, FileAccess.Read, FileShare.Read);
            using FileStream heldSibling = new(sibling, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(temp.GetPath("Wim1"));

            // Assert
            Assert.Contains(handles, h => h.FilePath.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(handles, h => h.FilePath.Equals(sibling, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that filtering by a file leaves out another whose name merely starts with that file's.
        /// </summary>
        [Fact]
        public void GetOpenHandles_LeavesOutAFileThatOnlySharesThePathsStart()
        {
            // Arrange
            using TempDirectory temp = new();
            string wanted = temp.WriteFile("wanted.txt", "content");
            string longer = temp.WriteFile("wanted.txt.bak", "content");

            // Act
            using FileStream heldWanted = new(wanted, FileMode.Open, FileAccess.Read, FileShare.Read);
            using FileStream heldLonger = new(longer, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(wanted);

            // Assert
            Assert.Contains(handles, h => h.FilePath.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(handles, h => h.FilePath.Equals(longer, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that a directory given with a trailing separator still finds what is held within it.
        /// </summary>
        [Fact]
        public void GetOpenHandles_FindsAFileWithinADirectoryGivenWithATrailingSeparator()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("held.txt", "content");

            // Act
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(temp.FullName + @"\");

            // Assert
            Assert.Contains(handles, h => h.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that a file nothing is holding open is reported as such rather than as an error.
        /// </summary>
        [Fact]
        public void GetOpenHandles_ReturnsNothingForAFileNobodyHolds()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("unheld.txt", "content");

            // Act & Assert
            Assert.Empty(FileHandleManager.GetOpenHandles(path));
        }

        /// <summary>
        /// Verifies that a file deleted while held open doesn't fail the sweep.
        /// </summary>
        /// <remarks>Windows takes the name away at once (undocumented, measured).</remarks>
        [Fact]
        public void GetOpenHandles_LeavesOutAFileDeletedWhileItIsHeldOpen()
        {
            // Arrange: a file deleted while this test holds it open
            using TempDirectory temp = new();
            string path = temp.WriteFile("deleted.txt", "content");
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            File.Delete(path);

            // Act & Assert
            Assert.Empty(FileHandleManager.GetOpenHandles(path));
        }

        /// <summary>
        /// Verifies that a path that does not exist is reported as holding nothing, rather than failing.
        /// </summary>
        [Fact]
        public void GetOpenHandles_ReturnsNothingForAPathThatDoesNotExist()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            Assert.Empty(FileHandleManager.GetOpenHandles(temp.GetPath("absent.txt")));
        }

        /// <summary>
        /// Verifies that a blank path is rejected as an absent argument rather than treated as "no filter",
        /// which would silently enumerate the whole machine.
        /// </summary>
        /// <param name="path">The blank path to reject.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void GetOpenHandles_RejectsABlankPath(string path)
        {
            _ = Assert.Throws<ArgumentException>(() => FileHandleManager.GetOpenHandles(path));
        }

        /// <summary>
        /// Verifies that the unfiltered enumeration completes and describes every handle it reports, which
        /// is the path that has to survive the processes this caller cannot open.
        /// </summary>
        /// <remarks>
        /// Run unelevated, most of the machine's processes refuse to be opened for handle duplication. The
        /// enumeration is expected to skip those rather than fail, so reaching the assertions at all is
        /// most of what this test checks.
        /// </remarks>
        [Fact]
        public void GetOpenHandles_EnumeratesTheWholeMachineWithoutFailing()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("amongst-many.txt", "content");

            // Act
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles();

            // Assert: the machine has handles, ours is among them, and each is fully described
            Assert.NotEmpty(handles);
            Assert.Contains(handles, h => h.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            Assert.All(handles, static h =>
            {
                Assert.False(string.IsNullOrWhiteSpace(h.FilePath));
                Assert.False(string.IsNullOrWhiteSpace(h.NtPath));
                Assert.NotNull(h.ProcessName);
                Assert.Equal("File", h.HandleType);
            });
        }

        /// <summary>
        /// Verifies that a process named with white space alone, or with nothing, is reported with its handle.
        /// </summary>
        /// <param name="imageName">The name the copy of PING runs under.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(" .exe")]
        [InlineData(".exe")]
        public async Task GetOpenHandles_ReportsAProcessWhoseNameIsBlankAsync(string imageName)
        {
            // Arrange: a copy of PING working in a folder of its own
            using TempDirectory temp = new();
            string folder = temp.CreateSubdirectory("held").FullName;
            string image = temp.GetPath(imageName);
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            temp.OpenForDeletion(image);
            RunningPing.CopyMessageResources(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            using RunningPing ping = await RunningPing.StartAsync(image, folder).ConfigureAwait(true);

            // Act
            FileHandleInfo found = Assert.Single(FileHandleManager.GetOpenHandles(folder));

            // Assert
            Assert.Equal(Path.GetFileNameWithoutExtension(imageName), found.ProcessName);
            Assert.Equal(folder, found.FilePath, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a file held open at a path far longer than most is found, since every handle on the machine
        /// is named, and one name that did not fit would fail the whole enumeration.
        /// </summary>
        [Fact]
        public void GetOpenHandles_FindsAFileHeldOpenAtALongPath()
        {
            // Arrange: a file about 800 characters deep, made through the \\?\ prefix so no path limit applies
            using TempDirectory temp = new();
            string firstDirectory = Path.Join(temp.FullName, new string('d', 40));
            string directory = firstDirectory;
            while (directory.Length < 800)
            {
                directory = Path.Join(directory, new string('d', 40));
            }
            string path = Path.Join(directory, "held.txt");
            _ = Directory.CreateDirectory(@"\\?\" + directory);
            try
            {
                // Act
                using FileStream held = new(@"\\?\" + path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(path);

                // Assert
                _ = Assert.Single(handles, h => h.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                try
                {
                    Directory.Delete(@"\\?\" + firstDirectory, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
                {
                    // A handle something else holds mustn't fail a passing test.
                }
            }
        }

        /// <summary>
        /// Verifies that a file under folders named like its own volume's device is found at its real path, as only the
        /// leading device name stands for the drive.
        /// </summary>
        [Fact]
        public void GetOpenHandles_SwapsOnlyTheLeadingDeviceNameForTheDrive()
        {
            // Arrange: folders spelling out the device name of the volume the temporary folder is on
            using TempDirectory temp = new();
            string drive = temp.FullName[..2];
            string device = FileSystemUtilities.MakeNtPathLookupTable().First(pair => pair.Value.Equals(drive, StringComparison.OrdinalIgnoreCase)).Key;
            string directory = Path.Join(temp.FullName, device);
            _ = Directory.CreateDirectory(directory);
            string path = Path.Join(directory, "held.txt");
            File.WriteAllText(path, "content");

            // Act
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            IReadOnlyList<FileHandleInfo> handles = FileHandleManager.GetOpenHandles(temp.FullName);

            // Assert
            _ = Assert.Single(handles, h => h.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that a name query given up on returns only once the thread it terminated has gone, since
        /// the kernel can write the name into the buffer until then.
        /// </summary>
        /// <remarks>
        /// The thread is found by its start address while it waits behind a synchronous request for a lock
        /// another handle holds, and held there by <see cref="ProcessorHold"/>, so that once terminated it cannot
        /// run its own exit until the hold is released a moment later. A call that did not wait for it returns
        /// in that moment, and finds it still there.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The name query is deliberately private, so the tests reach it by reflection rather than widening it.")]
        [Fact]
        public async Task GetHandleNtPath_ReturnsOnlyOnceTheThreadItTerminatedHasGoneAsync()
        {
            // Arrange: a synchronous lock request waits on the file, so asking it its name waits on the request
            Assert.SkipUnless(ProcessorHold.IsPossible, "Requires a second processor, as the thread is held on one.");
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int LockFileEx(SafeFileHandle hFile, uint dwFlags, uint dwReserved, uint nNumberOfBytesToLockLow, uint nNumberOfBytesToLockHigh, ref NativeOverlapped lpOverlapped);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern SafeWaitHandle OpenThread(THREAD_ACCESS_RIGHTS dwDesiredAccess, int bInheritHandle, uint dwThreadId);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetThreadIOPendingFlag(SafeWaitHandle hThread, out int lpIOIsPending);
            [DllImport("ntdll.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int NtGetNextThread(SafeProcessHandle ProcessHandle, IntPtr ThreadHandle, THREAD_ACCESS_RIGHTS DesiredAccess, uint HandleAttributes, uint Flags, out IntPtr NewThreadHandle);
            [DllImport("ntdll.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int NtQueryInformationThread(SafeWaitHandle ThreadHandle, int ThreadInformationClass, out IntPtr ThreadInformation, int ThreadInformationLength, IntPtr ReturnLength);
            [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationThread", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int NtQueryInformationThreadFlag(SafeWaitHandle ThreadHandle, int ThreadInformationClass, out uint ThreadInformation, int ThreadInformationLength, IntPtr ReturnLength);
            static bool IsIoPending(SafeWaitHandle thread)
            {
                Assert.NotEqual(0, GetThreadIOPendingFlag(thread, out int pending));
                return pending is not 0;
            }
            static bool IsTerminating(SafeWaitHandle thread)
            {
                const int ThreadIsTerminated = 20;
                Assert.Equal(0, NtQueryInformationThreadFlag(thread, ThreadIsTerminated, out uint terminated, sizeof(uint), IntPtr.Zero));
                return terminated is not 0;
            }
            static SafeWaitHandle? FindRunningThreadStartedAt(SafeProcessHandle process, IntPtr startAddress)
            {
                const int ThreadQuerySetWin32StartAddress = 9;
                SafeWaitHandle? thread = null;
                try
                {
                    while (NtGetNextThread(process, thread?.DangerousGetHandle() ?? IntPtr.Zero, THREAD_ACCESS_RIGHTS.THREAD_SYNCHRONIZE | THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION | THREAD_ACCESS_RIGHTS.THREAD_SET_INFORMATION, 0, 0, out IntPtr next) is 0)
                    {
                        thread?.Dispose();
                        thread = new(next, ownsHandle: true);
                        if (NtQueryInformationThread(thread, ThreadQuerySetWin32StartAddress, out IntPtr address, IntPtr.Size, IntPtr.Zero) is 0 && address == startAddress && NativeMethods.WaitForSingleObject(thread, 0) is WAIT_EVENT.WAIT_TIMEOUT)
                        {
                            SafeWaitHandle found = thread;
                            thread = null;
                            return found;
                        }
                    }
                    return null;
                }
                finally
                {
                    thread?.Dispose();
                }
            }
            static SafeWaitHandle? FindQueryThread(IntPtr startAddress, CancellationToken cancellationToken)
            {
                using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
                Stopwatch searching = Stopwatch.StartNew();
                while (searching.Elapsed < TimeSpan.FromMilliseconds(400))
                {
                    if (FindRunningThreadStartedAt(process, startAddress) is SafeWaitHandle thread)
                    {
                        return thread;
                    }
                    _ = cancellationToken.WaitHandle.WaitOne(5);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                return null;
            }
            static void HoldQueryThread(IntPtr startAddress, TaskCompletionSource<(SafeWaitHandle? Thread, bool HeldInTime)> found, CancellationToken cancellationToken)
            {
                SafeWaitHandle? owned = FindQueryThread(startAddress, cancellationToken);
                try
                {
                    if (owned is null)
                    {
                        return;
                    }

                    // Handed over once held, and held from before the terminate until a moment after it.
                    SafeWaitHandle thread = owned;
                    using ProcessorHold hold = ProcessorHold.Begin(thread);
                    _ = found.TrySetResult((thread, !IsTerminating(thread)));
                    owned = null;
                    if (SpinWait.SpinUntil(() => IsTerminating(thread), TimeSpan.FromSeconds(10)))
                    {
                        _ = cancellationToken.WaitHandle.WaitOne(100);
                    }
                }
                finally
                {
                    owned?.Dispose();
                    _ = found.TrySetResult((null, false));
                }
            }
            const uint LOCKFILE_EXCLUSIVE_LOCK = 0x00000002;
            using TempDirectory temp = new();
            string path = temp.WriteFile("locked.txt", "content");
            using SafeFileHandle owner = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(owner.IsInvalid, "The file could not be opened.");
            NativeOverlapped ownedRange = default;
            Assert.NotEqual(0, LockFileEx(owner, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref ownedRange));
            using SafeFileHandle file = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(file.IsInvalid, "The file could not be opened.");
            FieldInfo? startRoutineTemplate = typeof(FileHandleManager).GetField("NtQueryObjectStartRoutineTemplate", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo? getHandleNtPath = typeof(FileHandleManager).GetMethod("GetHandleNtPath", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(startRoutineTemplate);
            Assert.NotNull(getHandleNtPath);
            byte[] startRoutine = Assert.IsType<(byte[] Bytes, int HandleOffset, int BufferOffset, int BufferLengthOffset)>(startRoutineTemplate.GetValue(null)).Bytes;
            using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
            using SafePinnedGCHandle objectBuffer = SafePinnedGCHandle.Alloc(new byte[Unsafe.SizeOf<OBJECT_NAME_INFORMATION>() + ushort.MaxValue]);
            using SafeVirtualAllocHandle startRoutineBuffer = SafeVirtualAllocHandle.Alloc(startRoutine.Length, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);
            _ = startRoutineBuffer.Write(startRoutine);
            TaskCompletionSource<uint> waiterId = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread waiter = new(() =>
            {
                waiterId.SetResult(PInvoke.GetCurrentThreadId());
                NativeOverlapped range = default;
                _ = LockFileEx(file, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref range);
            })
            {
                IsBackground = true,
            };
            waiter.Start();
            try
            {
                using SafeWaitHandle waiterThread = OpenThread(THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION, bInheritHandle: 0, await waiterId.Task.ConfigureAwait(true));
                Assert.False(waiterThread.IsInvalid, "The waiting thread could not be opened.");
                Stopwatch waited = Stopwatch.StartNew();
                while (!IsIoPending(waiterThread) && waited.Elapsed < TimeSpan.FromSeconds(10))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken).ConfigureAwait(true);
                }
                Assert.True(IsIoPending(waiterThread), "The lock request was not pending within ten seconds.");

                // Act: the thread is found and held while it waits, on a thread of its own
                CancellationToken cancellationToken = TestContext.Current.CancellationToken;
                TaskCompletionSource<(SafeWaitHandle? Thread, bool HeldInTime)> found = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task holding = Task.Factory.StartNew(() => HoldQueryThread(startRoutineBuffer.DangerousGetHandle(), found, cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                try
                {
                    object? named = getHandleNtPath.Invoke(null, [file, currentProcess, (objectBuffer, startRoutineBuffer)]);
                    (SafeWaitHandle? queryThread, bool heldInTime) = await found.Task.ConfigureAwait(true);
                    bool goneOnReturn = queryThread is not null && NativeMethods.WaitForSingleObject(queryThread, 0) is WAIT_EVENT.WAIT_OBJECT_0;

                    // Assert
                    Assert.NotNull(queryThread);
                    Assert.True(heldInTime, "The thread was terminated before it could be held.");
                    Assert.True(goneOnReturn, "The name query returned before the thread it terminated had gone.");
                    Assert.Null(named);
                }
                finally
                {
                    // The hold ends a moment after the thread is terminated, and its handle is this test's to dispose of.
                    await holding.ConfigureAwait(true);
                    (await found.Task.ConfigureAwait(true)).Thread?.Dispose();
                }
            }
            finally
            {
                // Closing the lock's owner grants the request however late it began.
                owner.Dispose();
                _ = waiter.Join(TimeSpan.FromSeconds(30));
            }
        }

        /// <summary>
        /// Verifies that a handle whose type isn't given in time is passed over, rather than holding up the caller.
        /// </summary>
        /// <remarks>
        /// Asking a file reached through a redirector its type waits behind a synchronous request pending on it, here a lock
        /// another handle holds, reached through this machine's administrative share. Releasing the lock afterwards frees
        /// anything still waiting.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The name query is deliberately private, so the tests reach it by reflection rather than widening it.")]
        [Fact]
        public async Task GetHandleNtPath_PassesOverAHandleWhoseTypeIsNotGivenInTimeAsync()
        {
            // Arrange: asking the file's type waits behind a synchronous lock request
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int LockFileEx(SafeFileHandle hFile, uint dwFlags, uint dwReserved, uint nNumberOfBytesToLockLow, uint nNumberOfBytesToLockHigh, ref NativeOverlapped lpOverlapped);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern SafeWaitHandle OpenThread(THREAD_ACCESS_RIGHTS dwDesiredAccess, int bInheritHandle, uint dwThreadId);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetThreadIOPendingFlag(SafeWaitHandle hThread, out int lpIOIsPending);
            static bool IsIoPending(SafeWaitHandle thread)
            {
                Assert.NotEqual(0, GetThreadIOPendingFlag(thread, out int pending));
                return pending is not 0;
            }
            static SafeFileHandle Open(string path)
            {
                return PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            }
            const uint LOCKFILE_EXCLUSIVE_LOCK = 0x00000002;
            using TempDirectory temp = new();
            string local = temp.WriteFile("locked.txt", "content");
            string redirected = $@"\\localhost\{local[0]}$\{local[3..]}";
            using SafeFileHandle owner = Open(redirected);
            Assert.SkipWhen(owner.IsInvalid, "Requires this drive's administrative share, which only an elevated administrator can open.");
            NativeOverlapped ownedRange = default;
            Assert.NotEqual(0, LockFileEx(owner, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref ownedRange));
            using SafeFileHandle file = Open(redirected);
            Assert.False(file.IsInvalid, "The file could not be opened a second time.");
            FieldInfo? startRoutineTemplate = typeof(FileHandleManager).GetField("NtQueryObjectStartRoutineTemplate", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo? getHandleNtPath = typeof(FileHandleManager).GetMethod("GetHandleNtPath", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(startRoutineTemplate);
            Assert.NotNull(getHandleNtPath);
            byte[] startRoutine = Assert.IsType<(byte[] Bytes, int HandleOffset, int BufferOffset, int BufferLengthOffset)>(startRoutineTemplate.GetValue(null)).Bytes;
            using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
            using SafePinnedGCHandle objectBuffer = SafePinnedGCHandle.Alloc(new byte[Unsafe.SizeOf<OBJECT_NAME_INFORMATION>() + ushort.MaxValue]);
            using SafeVirtualAllocHandle startRoutineBuffer = SafeVirtualAllocHandle.Alloc(startRoutine.Length, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);
            _ = startRoutineBuffer.Write(startRoutine);
            TaskCompletionSource<uint> waiterId = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread waiter = new(() =>
            {
                waiterId.SetResult(PInvoke.GetCurrentThreadId());
                NativeOverlapped range = default;
                _ = LockFileEx(file, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref range);
            })
            {
                IsBackground = true,
            };
            waiter.Start();
            Task<object?>? naming = null;
            try
            {
                using SafeWaitHandle waiterThread = OpenThread(THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION, bInheritHandle: 0, await waiterId.Task.ConfigureAwait(true));
                Assert.False(waiterThread.IsInvalid, "The waiting thread could not be opened.");
                Stopwatch waited = Stopwatch.StartNew();
                while (!IsIoPending(waiterThread) && waited.Elapsed < TimeSpan.FromSeconds(10))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken).ConfigureAwait(true);
                }
                Assert.True(IsIoPending(waiterThread), "The lock request was not pending within ten seconds.");

                // Act: on a thread of its own, away from the waiting request
                naming = Task.Factory.StartNew(object? () => getHandleNtPath.Invoke(null, [file, currentProcess, (objectBuffer, startRoutineBuffer)]), TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Task finished = await Task.WhenAny(naming, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);

                // Assert
                Assert.Same(naming, finished);
                Assert.Null(await naming.ConfigureAwait(true));
            }
            finally
            {
                // Releasing the lock grants the request and frees anything still asking.
                owner.Dispose();
                _ = waiter.Join(TimeSpan.FromSeconds(30));
                if (naming is not null)
                {
                    _ = await Task.WhenAny(naming, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
                }
            }
        }

        /// <summary>
        /// Verifies that the process a snapshot entry describes is opened only while it is still that process, so
        /// handles are never taken from a later process given its identifier.
        /// </summary>
        /// <remarks>
        /// Windows gives an exited process's identifier out again only after thousands of others, so this takes
        /// seconds, and is skipped where it does not happen in time.
        /// </remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The process open is deliberately private, so the tests reach it by reflection rather than widening it.")]
        [Fact]
        public void OpenProcessForDuplication_RefusesALaterProcessGivenTheSameIdentifier()
        {
            // Arrange: a snapshot entry for a process that then exits, and a later process given its identifier
            MethodInfo? openProcessForDuplication = typeof(FileHandleManager).GetMethod("OpenProcessForDuplication", BindingFlags.Static | BindingFlags.NonPublic, binder: null, [typeof(SystemProcessInformation)], modifiers: null);
            Assert.NotNull(openProcessForDuplication);
            using SuspendedProcess exited = SuspendedProcess.Start();
            SystemProcessInformation described = Assert.Single(SystemProcessInformation.Get(), p => p.ProcessId == exited.Id);
            exited.Dispose();
            using SuspendedProcess? reuser = SuspendedProcess.StartWithId(exited.Id, TimeSpan.FromMinutes(2));
            Assert.SkipWhen(reuser is null, "Windows did not give the exited process's identifier to another process in time.");
            SystemProcessInformation current = Assert.Single(SystemProcessInformation.Get(), p => p.ProcessId == exited.Id);

            // Act
            using SafeProcessHandle? refused = (SafeProcessHandle?)openProcessForDuplication.Invoke(null, [described]);
            using SafeProcessHandle? opened = (SafeProcessHandle?)openProcessForDuplication.Invoke(null, [current]);

            // Assert
            Assert.Null(refused);
            Assert.NotNull(opened);
        }

        /// <summary>
        /// Verifies that a handle that still names what it was recorded against is closed, and that the
        /// file stays open through the handle it was opened with.
        /// </summary>
        /// <remarks>
        /// The handle closed is a duplicate given to a suspended process the test starts, as this process's own
        /// handles are left alone.
        /// </remarks>
        [Fact]
        public void CloseHandles_ClosesAHandleThatStillNamesWhatItWasRecordedAgainst()
        {
            // Arrange: a suspended process holds a duplicate of the handle the file was opened with
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DuplicateHandle(SafeProcessHandle hSourceProcessHandle, IntPtr hSourceHandle, SafeProcessHandle hTargetProcessHandle, out IntPtr lpTargetHandle, uint dwDesiredAccess, int bInheritHandle, DUPLICATE_HANDLE_OPTIONS dwOptions);
            using TempDirectory temp = new();
            string path = temp.WriteFile("closed.txt", "content");
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using SuspendedProcess holder = SuspendedProcess.Start();
            using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
            Assert.NotEqual(0, DuplicateHandle(currentProcess, held.SafeFileHandle.DangerousGetHandle(), holder.Handle, out IntPtr given, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
            FileHandleInfo found = Assert.Single(FileHandleManager.GetOpenHandles(path), h => h.HandleInfo.UniqueProcessId == holder.Id && h.HandleInfo.HandleValue == (nuint)given.ToInt64());

            // Act
            FileHandleManager.CloseHandles([found]);

            // Assert: the holder's value names nothing now, and the file is still open through the original
            Assert.Equal(0, DuplicateHandle(holder.Handle, given, currentProcess, out _, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
            Assert.NotEqual(-1, held.ReadByte());
        }

        /// <summary>
        /// Verifies that a handle this process holds is left alone even though it still names what it was recorded
        /// against, as closing it would pull it from under the code using it.
        /// </summary>
        /// <remarks>
        /// The handle is a duplicate made for the purpose, so a call that closes it anyway closes nothing else. The
        /// duplicate is disowned if that happens, as its value may by then belong to something else.
        /// </remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There is no zero value for the enums in question.")]
        [Fact]
        public void CloseHandles_LeavesAHandleThisProcessHolds()
        {
            // Arrange: the sweep records a duplicate of the handle the file was opened with
            [DllImport("kernelbase.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CompareObjectHandles(SafeHandle hFirstObjectHandle, SafeHandle hSecondObjectHandle);
            static SafeFileHandle Duplicate(SafeFileHandle handle)
            {
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                _ = NativeMethods.DuplicateHandle(currentProcess, handle, currentProcess, out SafeFileHandle duplicate, 0, bInheritHandle: false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
                return duplicate;
            }
            using TempDirectory temp = new();
            string path = temp.WriteFile("kept.txt", "content");
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using SafeFileHandle recorded = Duplicate(held.SafeFileHandle);
            nuint recordedValue = (nuint)recorded.DangerousGetHandle().ToInt64();
            FileHandleInfo found = Assert.Single(FileHandleManager.GetOpenHandles(path), h => h.HandleInfo.UniqueProcessId == PInvoke.GetCurrentProcessId() && h.HandleInfo.HandleValue == recordedValue);

            // Act
            int stillNamesTheFile;
            try
            {
                FileHandleManager.CloseHandles([found]);
            }
            finally
            {
                // Disown the duplicate if the call closed it.
                stillNamesTheFile = CompareObjectHandles(held.SafeFileHandle, recorded);
                if (stillNamesTheFile is 0)
                {
                    recorded.SetHandleAsInvalid();
                }
            }

            // Assert: the duplicate still names the file
            Assert.NotEqual(0, stillNamesTheFile);
        }

        /// <summary>
        /// Verifies that a handle naming something other than what it was recorded against is left alone,
        /// which is what stops a handle value given back out since being closed in its place.
        /// </summary>
        /// <remarks>
        /// The record is built by hand from a real handle a suspended process the test starts holds, with the path it
        /// was recorded against changed to one it does not name. That is what a handle whose value has been freed and
        /// given back out looks like to this call.
        /// </remarks>
        [Fact]
        public void CloseHandles_LeavesAHandleThatNamesSomethingOtherThanWhatItWasRecordedAgainst()
        {
            // Arrange: a suspended process holds a duplicate of the handle the file was opened with
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DuplicateHandle(SafeProcessHandle hSourceProcessHandle, IntPtr hSourceHandle, SafeProcessHandle hTargetProcessHandle, out IntPtr lpTargetHandle, uint dwDesiredAccess, int bInheritHandle, DUPLICATE_HANDLE_OPTIONS dwOptions);
            [DllImport("kernelbase.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CompareObjectHandles(SafeHandle hFirstObjectHandle, SafeHandle hSecondObjectHandle);
            using TempDirectory temp = new();
            string path = temp.WriteFile("kept.txt", "content");
            using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using SuspendedProcess holder = SuspendedProcess.Start();
            using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
            Assert.NotEqual(0, DuplicateHandle(currentProcess, held.SafeFileHandle.DangerousGetHandle(), holder.Handle, out IntPtr given, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
            FileHandleInfo found = Assert.Single(FileHandleManager.GetOpenHandles(path), h => h.HandleInfo.UniqueProcessId == holder.Id && h.HandleInfo.HandleValue == (nuint)given.ToInt64());

            // Act
            FileHandleManager.CloseHandles([new FileHandleInfo(found.HandleInfo, found.ProcessName, found.FilePath, found.NtPath + ".elsewhere", found.HandleType)]);

            // Assert: the holder's value still names the file
            Assert.NotEqual(0, DuplicateHandle(holder.Handle, given, currentProcess, out IntPtr taken, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
            using SafeFileHandle stillHeld = new(taken, ownsHandle: true);
            Assert.NotEqual(0, CompareObjectHandles(held.SafeFileHandle, stillHeld));
        }

        /// <summary>
        /// Verifies that a handle that has gone since it was recorded is passed over rather than failing
        /// the call, since it no longer holds the file open either way.
        /// </summary>
        [Fact]
        public void CloseHandles_PassesOverAHandleThatHasAlreadyGone()
        {
            // Arrange: a suspended process held a duplicate of the handle, closed again once it was recorded
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DuplicateHandle(SafeProcessHandle hSourceProcessHandle, IntPtr hSourceHandle, SafeProcessHandle hTargetProcessHandle, out IntPtr lpTargetHandle, uint dwDesiredAccess, int bInheritHandle, DUPLICATE_HANDLE_OPTIONS dwOptions);
            using TempDirectory temp = new();
            string path = temp.WriteFile("gone.txt", "content");
            using SuspendedProcess holder = SuspendedProcess.Start();
            using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
            FileHandleInfo found;
            using (FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.NotEqual(0, DuplicateHandle(currentProcess, held.SafeFileHandle.DangerousGetHandle(), holder.Handle, out IntPtr given, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
                found = Assert.Single(FileHandleManager.GetOpenHandles(path), h => h.HandleInfo.UniqueProcessId == holder.Id && h.HandleInfo.HandleValue == (nuint)given.ToInt64());
                Assert.NotEqual(0, DuplicateHandle(holder.Handle, given, currentProcess, out IntPtr taken, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_CLOSE_SOURCE));
                new SafeFileHandle(taken, ownsHandle: true).Dispose();
            }

            // Act & Assert
            FileHandleManager.CloseHandles([found]);
            Assert.DoesNotContain(FileHandleManager.GetOpenHandles(path), h => h.HandleInfo.UniqueProcessId == holder.Id);
        }

        /// <summary>
        /// Verifies that a handle value now naming something that refuses to be duplicated is left alone rather
        /// than failing the call, since the file it was recorded against did not refuse when it was recorded.
        /// </summary>
        /// <remarks>
        /// The record is built by hand around a handle a running ping holds that refuses as unsupported, which an
        /// event tracing registration does and ping always holds some of.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task CloseHandles_LeavesAHandleThatRefusesToBeDuplicatedAsync()
        {
            // Arrange: a record whose value has since been given out to something that refuses duplication
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DuplicateHandle(SafeProcessHandle hSourceProcessHandle, IntPtr hSourceHandle, SafeProcessHandle hTargetProcessHandle, out SafeFileHandle lpTargetHandle, uint dwDesiredAccess, int bInheritHandle, DUPLICATE_HANDLE_OPTIONS dwOptions);
            static WIN32_ERROR DuplicateHandleError(SafeProcessHandle process, nuint value)
            {
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                int duplicated = DuplicateHandle(process, new IntPtr((long)value), currentProcess, out SafeFileHandle duplicate, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
                WIN32_ERROR error = duplicated is 0 ? ExceptionUtilities.GetLastWin32Error() : WIN32_ERROR.NO_ERROR;
                duplicate.Dispose();
                return error;
            }
            using RunningPing ping = await RunningPing.StartAsync(Path.Join(Environment.SystemDirectory, "PING.EXE")).ConfigureAwait(true);
            using SafeProcessHandle pingProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_DUP_HANDLE, bInheritHandle: false, (uint)ping.Process.Id);
            nuint refusing = 0;
            for (nuint value = 4; value < 0x10000 && refusing is 0; value += 4)
            {
                if (DuplicateHandleError(pingProcess, value) is WIN32_ERROR.ERROR_NOT_SUPPORTED)
                {
                    refusing = value;
                }
            }
            Assert.True(refusing is not 0, "No handle in the ping refuses to be duplicated.");
            byte[] entry = new byte[Unsafe.SizeOf<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>()];
            Unsafe.WriteUnaligned(ref entry[Marshal.OffsetOf<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(nameof(SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX.UniqueProcessId)).ToInt32()], (nuint)ping.Process.Id);
            Unsafe.WriteUnaligned(ref entry[Marshal.OffsetOf<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(nameof(SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX.HandleValue)).ToInt32()], refusing);
            using TempDirectory temp = new();
            string path = temp.WriteFile("refused.txt", "content");
            FileHandleInfo record = new(Unsafe.ReadUnaligned<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(ref entry[0]), "PING", path, @"\Device\HarddiskVolume1\refused.txt", "File");

            // Act
            FileHandleManager.CloseHandles([record]);

            // Assert: the value still names what refused, rather than nothing
            Assert.Equal(WIN32_ERROR.ERROR_NOT_SUPPORTED, DuplicateHandleError(pingProcess, refusing));
        }

        /// <summary>
        /// Verifies that a handle a synchronous operation is pending on is left alone, without waiting for
        /// the operation to end, which it need never do.
        /// </summary>
        /// <remarks>
        /// The handle is a duplicate, given to a suspended process the test starts, of one a synchronous lock request is
        /// waiting on, so the two share the file object the request holds until the lock it waits for is released.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task CloseHandles_LeavesAHandleASynchronousOperationIsPendingOnAsync()
        {
            // Arrange: the sweep records the duplicate before the request begins
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int LockFileEx(SafeFileHandle hFile, uint dwFlags, uint dwReserved, uint nNumberOfBytesToLockLow, uint nNumberOfBytesToLockHigh, ref NativeOverlapped lpOverlapped);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern SafeWaitHandle OpenThread(THREAD_ACCESS_RIGHTS dwDesiredAccess, int bInheritHandle, uint dwThreadId);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetThreadIOPendingFlag(SafeWaitHandle hThread, out int lpIOIsPending);
            [DllImport("kernelbase.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CompareObjectHandles(SafeHandle hFirstObjectHandle, SafeHandle hSecondObjectHandle);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DuplicateHandle(SafeProcessHandle hSourceProcessHandle, IntPtr hSourceHandle, SafeProcessHandle hTargetProcessHandle, out IntPtr lpTargetHandle, uint dwDesiredAccess, int bInheritHandle, DUPLICATE_HANDLE_OPTIONS dwOptions);
            static bool IsIoPending(SafeWaitHandle thread)
            {
                Assert.NotEqual(0, GetThreadIOPendingFlag(thread, out int pending));
                return pending is not 0;
            }
            const uint LOCKFILE_EXCLUSIVE_LOCK = 0x00000002;
            using TempDirectory temp = new();
            string path = temp.WriteFile("locked.txt", "content");
            using SafeFileHandle owner = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(owner.IsInvalid, "The file could not be opened.");
            NativeOverlapped ownedRange = default;
            Assert.NotEqual(0, LockFileEx(owner, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref ownedRange));
            using SafeFileHandle file = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(file.IsInvalid, "The file could not be opened.");
            using SuspendedProcess holder = SuspendedProcess.Start();
            using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
            Assert.NotEqual(0, DuplicateHandle(currentProcess, file.DangerousGetHandle(), holder.Handle, out IntPtr given, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
            FileHandleInfo found = Assert.Single(FileHandleManager.GetOpenHandles(temp.FullName), h => h.HandleInfo.UniqueProcessId == holder.Id && h.HandleInfo.HandleValue == (nuint)given.ToInt64());

            // Arrange: the request is on a thread of its own, and pending before anything is asked of the duplicate
            TaskCompletionSource<uint> waiterId = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread waiter = new(() =>
            {
                waiterId.SetResult(PInvoke.GetCurrentThreadId());
                NativeOverlapped range = default;
                _ = LockFileEx(file, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref range);
            })
            {
                IsBackground = true,
            };
            waiter.Start();
            Task close = Task.CompletedTask;
            try
            {
                using SafeWaitHandle waiterThread = OpenThread(THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION, bInheritHandle: 0, await waiterId.Task.ConfigureAwait(true));
                Assert.False(waiterThread.IsInvalid, "The waiting thread could not be opened.");
                Stopwatch waited = Stopwatch.StartNew();
                while (!IsIoPending(waiterThread) && waited.Elapsed < TimeSpan.FromSeconds(10))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken).ConfigureAwait(true);
                }
                Assert.True(IsIoPending(waiterThread), "The lock request was not pending within ten seconds.");

                // Act
                close = Task.Run(() => FileHandleManager.CloseHandles([found]), TestContext.Current.CancellationToken);
                Task finished = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);
                Assert.True(ReferenceEquals(finished, close), "The handle was waited on rather than left alone.");
                await close.ConfigureAwait(true);

                // Assert: the holder's value still names the file
                Assert.NotEqual(0, DuplicateHandle(holder.Handle, given, currentProcess, out IntPtr taken, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
                using SafeFileHandle stillHeld = new(taken, ownsHandle: true);
                Assert.NotEqual(0, CompareObjectHandles(file, stillHeld));
            }
            finally
            {
                // Closing the lock's owner grants the request and lets the waiting close finish.
                owner.Dispose();
                _ = waiter.Join(TimeSpan.FromSeconds(30));
                _ = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Verifies that a handle whose value is closed and given out again while its name is being asked for is left
        /// alone, rather than whatever the value has come to name by the time the name comes back.
        /// </summary>
        /// <remarks>
        /// The handle is held by a suspended process the test starts, where nothing but the test makes or frees a
        /// handle, so a value freed there is the next one given out on the processor that freed it. A synchronous lock
        /// request waiting on the file object holds the name back until the value has been given to a duplicate of
        /// another file's handle, and is then granted, so the name comes back in time to be acted on.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task CloseHandles_LeavesAHandleWhoseValueIsGivenOutAgainWhileItIsNamedAsync()
        {
            // Arrange: a suspended process holds a duplicate of the file handle a synchronous lock request will wait on
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int LockFileEx(SafeFileHandle hFile, uint dwFlags, uint dwReserved, uint nNumberOfBytesToLockLow, uint nNumberOfBytesToLockHigh, ref NativeOverlapped lpOverlapped);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern SafeWaitHandle OpenThread(THREAD_ACCESS_RIGHTS dwDesiredAccess, int bInheritHandle, uint dwThreadId);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetThreadIOPendingFlag(SafeWaitHandle hThread, out int lpIOIsPending);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DuplicateHandle(SafeProcessHandle hSourceProcessHandle, IntPtr hSourceHandle, SafeProcessHandle hTargetProcessHandle, out IntPtr lpTargetHandle, uint dwDesiredAccess, int bInheritHandle, DUPLICATE_HANDLE_OPTIONS dwOptions);
            [DllImport("kernelbase.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CompareObjectHandles(SafeHandle hFirstObjectHandle, SafeHandle hSecondObjectHandle);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern UIntPtr SetThreadAffinityMask(SafeWaitHandle hThread, UIntPtr dwThreadAffinityMask);
            [DllImport("kernel32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern uint GetCurrentProcessorNumber();
            static bool IsIoPending(SafeWaitHandle thread)
            {
                Assert.NotEqual(0, GetThreadIOPendingFlag(thread, out int pending));
                return pending is not 0;
            }
            static IntPtr Give(SafeProcessHandle process, SafeHandle handle)
            {
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                Assert.NotEqual(0, DuplicateHandle(currentProcess, handle.DangerousGetHandle(), process, out IntPtr given, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
                return given;
            }
            static SafeFileHandle? Take(SafeProcessHandle process, IntPtr value, DUPLICATE_HANDLE_OPTIONS options)
            {
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                return DuplicateHandle(process, value, currentProcess, out IntPtr taken, 0, bInheritHandle: 0, options) is not 0 ? new(taken, ownsHandle: true) : null;
            }
            static uint HandleCount(SafeHandle handle)
            {
                Span<byte> information = stackalloc byte[NativeMethods.ObjectInfoClassSizes[Interop.OBJECT_INFORMATION_CLASS.ObjectBasicInformation]];
                _ = NativeMethods.NtQueryObject(handle, Interop.OBJECT_INFORMATION_CLASS.ObjectBasicInformation, information, out _);
                return Unsafe.As<byte, PUBLIC_OBJECT_BASIC_INFORMATION>(ref information[0]).HandleCount;
            }
            const uint LOCKFILE_EXCLUSIVE_LOCK = 0x00000002;
            using TempDirectory temp = new();
            using FileStream other = new(temp.WriteFile("other.txt", "content"), FileMode.Open, FileAccess.Read, FileShare.Read);
            string path = temp.WriteFile("locked.txt", "content");
            using SafeFileHandle owner = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(owner.IsInvalid, "The file could not be opened.");
            NativeOverlapped ownedRange = default;
            Assert.NotEqual(0, LockFileEx(owner, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref ownedRange));
            using SafeFileHandle file = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(file.IsInvalid, "The file could not be opened.");
            using SuspendedProcess holder = SuspendedProcess.Start();
            IntPtr held = Give(holder.Handle, file);
            FileHandleInfo found = Assert.Single(FileHandleManager.GetOpenHandles(temp.FullName), h => h.HandleInfo.UniqueProcessId == holder.Id && h.HandleInfo.HandleValue == (nuint)held.ToInt64());

            // Arrange: the request is on a thread of its own, and pending before anything is asked of the duplicate
            TaskCompletionSource<uint> waiterId = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread waiter = new(() =>
            {
                waiterId.SetResult(PInvoke.GetCurrentThreadId());
                NativeOverlapped range = default;
                _ = LockFileEx(file, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref range);
            })
            {
                IsBackground = true,
            };
            waiter.Start();
            Task close = Task.CompletedTask;
            try
            {
                using SafeWaitHandle waiterThread = OpenThread(THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION, bInheritHandle: 0, await waiterId.Task.ConfigureAwait(true));
                Assert.False(waiterThread.IsInvalid, "The waiting thread could not be opened.");
                Stopwatch waited = Stopwatch.StartNew();
                while (!IsIoPending(waiterThread) && waited.Elapsed < TimeSpan.FromSeconds(10))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken).ConfigureAwait(true);
                }
                Assert.True(IsIoPending(waiterThread), "The lock request was not pending within ten seconds.");

                // Act: once the call holds its copy, the value is closed and given out again, and the request is then granted
                uint uncopied = HandleCount(file);
                close = Task.Run(() => FileHandleManager.CloseHandles([found]), TestContext.Current.CancellationToken);
                Assert.True(SpinWait.SpinUntil(() => HandleCount(file) != uncopied, TimeSpan.FromSeconds(10)), "The call took no copy of the handle within ten seconds.");
                using (SafeWaitHandle thisThread = OpenThread(THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION | THREAD_ACCESS_RIGHTS.THREAD_SET_INFORMATION, bInheritHandle: 0, PInvoke.GetCurrentThreadId()))
                {
                    // Stay on one processor until its freed value is given out again.
                    UIntPtr affinity = SetThreadAffinityMask(thisThread, (UIntPtr)(1UL << (int)GetCurrentProcessorNumber()));
                    Assert.NotEqual(UIntPtr.Zero, affinity);
                    try
                    {
                        Take(holder.Handle, held, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_CLOSE_SOURCE)?.Dispose();
                        Assert.Equal(held, Give(holder.Handle, other.SafeFileHandle));
                    }
                    finally
                    {
                        _ = SetThreadAffinityMask(thisThread, affinity);
                    }
                }
                Assert.False(close.IsCompleted, "The name was given up on before the value was given out again.");
                owner.Dispose();
                Task finished = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);
                Assert.True(ReferenceEquals(finished, close), "The call did not return once the request had been granted.");
                await close.ConfigureAwait(true);

                // Assert: the value still names what it was given out to
                using SafeFileHandle? stillHeld = Take(holder.Handle, held, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
                Assert.NotNull(stillHeld);
                Assert.NotEqual(0, CompareObjectHandles(other.SafeFileHandle, stillHeld));
            }
            finally
            {
                // Closing the lock's owner grants the request and lets the waiting close finish.
                owner.Dispose();
                _ = waiter.Join(TimeSpan.FromSeconds(30));
                _ = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Verifies that a handle whose value is closed while its name is being asked for is left alone, rather than the call
        /// failing when it looks again and finds the value names nothing.
        /// </summary>
        /// <remarks>As above, but the value is not given out again once it has been closed.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task CloseHandles_LeavesAHandleWhoseValueIsClosedWhileItIsNamedAsync()
        {
            // Arrange: a suspended process holds a duplicate of the file handle a synchronous lock request will wait on
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int LockFileEx(SafeFileHandle hFile, uint dwFlags, uint dwReserved, uint nNumberOfBytesToLockLow, uint nNumberOfBytesToLockHigh, ref NativeOverlapped lpOverlapped);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern SafeWaitHandle OpenThread(THREAD_ACCESS_RIGHTS dwDesiredAccess, int bInheritHandle, uint dwThreadId);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetThreadIOPendingFlag(SafeWaitHandle hThread, out int lpIOIsPending);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DuplicateHandle(SafeProcessHandle hSourceProcessHandle, IntPtr hSourceHandle, SafeProcessHandle hTargetProcessHandle, out IntPtr lpTargetHandle, uint dwDesiredAccess, int bInheritHandle, DUPLICATE_HANDLE_OPTIONS dwOptions);
            static bool IsIoPending(SafeWaitHandle thread)
            {
                Assert.NotEqual(0, GetThreadIOPendingFlag(thread, out int pending));
                return pending is not 0;
            }
            static IntPtr Give(SafeProcessHandle process, SafeHandle handle)
            {
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                Assert.NotEqual(0, DuplicateHandle(currentProcess, handle.DangerousGetHandle(), process, out IntPtr given, 0, bInheritHandle: 0, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
                return given;
            }
            static SafeFileHandle? Take(SafeProcessHandle process, IntPtr value, DUPLICATE_HANDLE_OPTIONS options)
            {
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                return DuplicateHandle(process, value, currentProcess, out IntPtr taken, 0, bInheritHandle: 0, options) is not 0 ? new(taken, ownsHandle: true) : null;
            }
            static uint HandleCount(SafeHandle handle)
            {
                Span<byte> information = stackalloc byte[NativeMethods.ObjectInfoClassSizes[Interop.OBJECT_INFORMATION_CLASS.ObjectBasicInformation]];
                _ = NativeMethods.NtQueryObject(handle, Interop.OBJECT_INFORMATION_CLASS.ObjectBasicInformation, information, out _);
                return Unsafe.As<byte, PUBLIC_OBJECT_BASIC_INFORMATION>(ref information[0]).HandleCount;
            }
            const uint LOCKFILE_EXCLUSIVE_LOCK = 0x00000002;
            using TempDirectory temp = new();
            string path = temp.WriteFile("locked.txt", "content");
            using SafeFileHandle owner = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(owner.IsInvalid, "The file could not be opened.");
            NativeOverlapped ownedRange = default;
            Assert.NotEqual(0, LockFileEx(owner, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref ownedRange));
            using SafeFileHandle file = PInvoke.CreateFile(path, (uint)FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, hTemplateFile: null);
            Assert.False(file.IsInvalid, "The file could not be opened.");
            using SuspendedProcess holder = SuspendedProcess.Start();
            IntPtr held = Give(holder.Handle, file);
            FileHandleInfo found = Assert.Single(FileHandleManager.GetOpenHandles(temp.FullName), h => h.HandleInfo.UniqueProcessId == holder.Id && h.HandleInfo.HandleValue == (nuint)held.ToInt64());

            // Arrange: the request is on a thread of its own, and pending before anything is asked of the duplicate
            TaskCompletionSource<uint> waiterId = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread waiter = new(() =>
            {
                waiterId.SetResult(PInvoke.GetCurrentThreadId());
                NativeOverlapped range = default;
                _ = LockFileEx(file, LOCKFILE_EXCLUSIVE_LOCK, dwReserved: 0, nNumberOfBytesToLockLow: 1, nNumberOfBytesToLockHigh: 0, ref range);
            })
            {
                IsBackground = true,
            };
            waiter.Start();
            Task close = Task.CompletedTask;
            try
            {
                using SafeWaitHandle waiterThread = OpenThread(THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION, bInheritHandle: 0, await waiterId.Task.ConfigureAwait(true));
                Assert.False(waiterThread.IsInvalid, "The waiting thread could not be opened.");
                Stopwatch waited = Stopwatch.StartNew();
                while (!IsIoPending(waiterThread) && waited.Elapsed < TimeSpan.FromSeconds(10))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken).ConfigureAwait(true);
                }
                Assert.True(IsIoPending(waiterThread), "The lock request was not pending within ten seconds.");

                // Act: once the call holds its copy, the value is closed, and the request is then granted
                uint uncopied = HandleCount(file);
                close = Task.Run(() => FileHandleManager.CloseHandles([found]), TestContext.Current.CancellationToken);
                Assert.True(SpinWait.SpinUntil(() => HandleCount(file) != uncopied, TimeSpan.FromSeconds(10)), "The call took no copy of the handle within ten seconds.");
                Take(holder.Handle, held, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_CLOSE_SOURCE)?.Dispose();
                Assert.False(close.IsCompleted, "The name was given up on before the value was closed.");
                owner.Dispose();
                Task finished = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);
                Assert.True(ReferenceEquals(finished, close), "The call did not return once the request had been granted.");

                // Assert
                Assert.Null(close.Exception);
            }
            finally
            {
                // Closing the lock's owner grants the request and lets the waiting close finish.
                owner.Dispose();
                _ = waiter.Join(TimeSpan.FromSeconds(30));
                _ = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Verifies that an absent list is rejected rather than treated as nothing to close.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void CloseHandles_RejectsAnAbsentList()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => FileHandleManager.CloseHandles(null!));
        }

        /// <summary>
        /// Tests that a process is still recognised by when it started once the machine's zone has changed.
        /// </summary>
        /// <remarks>
        /// The entry is taken with the zone half a day behind UTC, and the process opened with it fourteen hours ahead, as
        /// clearing the cache once the machine's zone has changed does. This is nested to keep the class's tests in its file,
        /// and in a collection of its own because every other test would see the zone move.
        /// </remarks>
        [Collection(LocalTimeZoneCollection.Name)]
        public sealed class AcrossAZoneChange
        {
            /// <summary>
            /// Verifies that the process a snapshot entry taken before the change describes is still opened for duplicating
            /// handles out of, rather than being taken for a later process given its identifier.
            /// </summary>
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The process open is deliberately private, so the tests reach it by reflection rather than widening it.")]
            [Fact]
            public void OpenProcessForDuplication_OpensFromAnEntryTakenBefore()
            {
                // Arrange
                MethodInfo? openProcessForDuplication = typeof(FileHandleManager).GetMethod("OpenProcessForDuplication", BindingFlags.Static | BindingFlags.NonPublic, binder: null, [typeof(SystemProcessInformation)], modifiers: null);
                Assert.NotNull(openProcessForDuplication);
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                SystemProcessInformation entry = Assert.Single(SystemProcessInformation.Get(), candidate => candidate.ProcessId == subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);

                // Act
                using SafeProcessHandle? opened = (SafeProcessHandle?)openProcessForDuplication.Invoke(null, [entry]);

                // Assert
                Assert.NotNull(opened);
            }
        }
    }
}
