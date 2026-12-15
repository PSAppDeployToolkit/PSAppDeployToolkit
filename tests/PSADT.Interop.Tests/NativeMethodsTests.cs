using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop.Exceptions;
using PSADT.Interop.SafeHandles;
using PSADT.Interop.Tests.TestHelpers;
using Windows.Wdk.System.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Security.Authentication.Identity;
using Windows.Win32.Security.Authorization;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Memory;
using Windows.Win32.System.Power;
using Windows.Win32.System.Registry;
using Windows.Win32.System.RemoteDesktop;
using Windows.Win32.System.Rpc;
using Windows.Win32.System.Services;
using Windows.Win32.System.SystemInformation;
using Windows.Win32.System.Threading;
using Windows.Win32.System.WindowsProgramming;
using Windows.Win32.UI.Controls;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using Xunit;

namespace PSADT.Interop.Tests
{
    /// <summary>
    /// Tests the native wrappers against the state the operating system reports through other means. The
    /// wrappers themselves do four things worth checking: they marshal arguments, they size buffers with
    /// the two-call pattern, they turn a native failure into the matching managed exception, and they hand
    /// back safe handles. Each test here targets one of those.
    /// </summary>
    /// <remarks>
    /// The tests change only state of their own: hidden windows and the desktops they make for them, threads and
    /// short-lived processes they start, a job, files in a temporary directory, an impersonation they revert, a debug
    /// object they clear, and this host's settings set to the values they already have.
    /// Where a wrapper can only be exercised with elevation the test is written but skipped, so an unelevated
    /// run reports what it could not cover rather than silently omitting it.
    /// </remarks>
    public sealed class NativeMethodsTests
    {
        /// <summary>
        /// Whether the caller is running elevated, which gates the tests that cannot succeed otherwise.
        /// </summary>
        public static bool IsElevated { get; } = GetIsElevated();

        /// <summary>
        /// Verifies that the current process is given as a real handle rather than the pseudo-handle, which reports
        /// itself invalid because negative one is the invalid sentinel for the handle type it is wrapped in. A real
        /// handle is what lets every wrapper guard for validity rather than merely for a closed handle.
        /// </summary>
        [Fact]
        public void GetCurrentProcess_IsARealHandleToThisProcess()
        {
            // Act
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Assert
            Assert.NotEqual(-1L, process.DangerousGetHandle().ToInt64());
            Assert.False(process.IsInvalid);
            Assert.False(process.IsClosed);
            Assert.Equal(PInvoke.GetCurrentProcessId(), NativeMethods.GetProcessId(process));
        }

        /// <summary>
        /// Verifies that the current process is given with every right even to a caller its own security descriptor refuses
        /// them, as the client's lockdown refuses its user. Opening it by identifier is checked against that descriptor, and
        /// duplicating the pseudo-handle is not.
        /// </summary>
        /// <remarks>The refusal is had without touching this process's descriptor, which every other test shares: the calls
        /// are made while impersonating a low integrity copy of this process's token, which integrity alone stops opening
        /// this process for much more than a limited query.</remarks>
        [Fact]
        public void GetCurrentProcess_GivesEveryRightToACallerItsOwnProcessRefuses()
        {
            // Arrange
            using SafeAccessTokenHandle token = GetLowIntegrityImpersonationToken();

            // Act: the refusal is confirmed before the duplicate gets past it
            PROCESS_ACCESS_RIGHTS grantedAccess = WindowsIdentity.RunImpersonated(token, static () =>
            {
                _ = Assert.Throws<UnauthorizedAccessException>(static () => { using SafeProcessHandle refused = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, bInheritHandle: false, PInvoke.GetCurrentProcessId()); });
                using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
                return GetGrantedAccess(process);
            });

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, grantedAccess);
        }

        /// <summary>
        /// Verifies that the identity of the running process reads back through the wrappers as the same
        /// process the framework reports, which covers the argument marshalling in both directions.
        /// </summary>
        [Fact]
        public void ProcessIdentity_MatchesWhatTheFrameworkReports()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Act
            uint processId = NativeMethods.GetProcessId(process);
            _ = NativeMethods.ProcessIdToSessionId(processId, out uint sessionId);

            // Assert
            Assert.Equal((uint)current.Id, processId);
            Assert.Equal((uint)current.SessionId, sessionId);
        }

        /// <summary>
        /// Verifies that the image path of the running process reads back as the executable the framework
        /// reports. The wrapper seeds the size from the span it is given and returns the length written, so
        /// this covers the whole span-and-length convention rather than just the call succeeding.
        /// </summary>
        [Fact]
        public void QueryFullProcessImageName_ReturnsTheRunningExecutable()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            Assert.NotNull(current.MainModule);
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            char[] buffer = new char[1024];

            // Act
            _ = NativeMethods.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, out uint length);

            // Assert
            Assert.True(length is > 0 and < 1024);
            Assert.Equal(current.MainModule.FileName, new string(buffer, 0, (int)length), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its image name is refused as a bad argument.
        /// </summary>
        [Fact]
        public void QueryFullProcessImageName_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            char[] buffer = new char[260];

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.QueryFullProcessImageName(invalid, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, out _));
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its image's device path is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetProcessImageFileName_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            char[] buffer = new char[260];

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetProcessImageFileName(invalid, buffer));
        }

        /// <summary>
        /// Verifies that the path of the running executable reads back from its loader as the framework reports it, which reads
        /// the same loader, and that the length returned is the length written.
        /// </summary>
        [Fact]
        public void GetModuleFileNameEx_ReturnsTheRunningExecutable()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            Assert.NotNull(current.MainModule);
            HMODULE module = (HMODULE)current.MainModule.BaseAddress;
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            char[] buffer = new char[1024];

            // Act
            uint length = NativeMethods.GetModuleFileNameEx(process, in module, buffer);

            // Assert
            Assert.Equal(current.MainModule.FileName, new string(buffer, 0, (int)length), StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that a null module is refused rather than read as the executable, which the native function names by the
        /// kernel's path rather than the loader's.
        /// </summary>
        [Fact]
        public void GetModuleFileNameEx_RefusesANullModule()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            char[] buffer = new char[1024];

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => NativeMethods.GetModuleFileNameEx(process, default, buffer));
        }

        /// <summary>
        /// Verifies that reading a module's path through a handle without the right to read memory is refused.
        /// </summary>
        [Fact]
        public void GetModuleFileNameEx_RefusesAHandleThatMayNotRead()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            Assert.NotNull(current.MainModule);
            HMODULE module = (HMODULE)current.MainModule.BaseAddress;
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());
            char[] buffer = new char[1024];

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.GetModuleFileNameEx(process, in module, buffer));
        }

        /// <summary>
        /// Verifies that reading a module's path through an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetModuleFileNameEx_RefusesAnInvalidHandle()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            Assert.NotNull(current.MainModule);
            HMODULE module = (HMODULE)current.MainModule.BaseAddress;
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            char[] buffer = new char[1024];

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetModuleFileNameEx(invalid, in module, buffer));
        }

        /// <summary>
        /// Verifies that opening the token of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void OpenProcessToken_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.OpenProcessToken(invalid, TOKEN_ACCESS_MASK.TOKEN_QUERY, out _));
        }

        /// <summary>
        /// Verifies that a closed old ACL is refused before its freed memory reaches the API.
        /// </summary>
        [Fact]
        public void SetEntriesInAcl_RefusesAClosedOldAcl()
        {
            // Arrange
            LocalFreeSafeHandle closed = new();
            closed.Dispose();

            // Act & Assert
            _ = Assert.Throws<ObjectDisposedException>(() => NativeMethods.SetEntriesInAcl([], closed, out _));
        }

        /// <summary>
        /// Verifies that the token of the running process names the running user. The buffer is sized by
        /// asking with nothing, which the wrapper deliberately does not treat as a failure, and the user
        /// identifier is read straight out of the returned block.
        /// </summary>
        [Fact]
        public void GetTokenInformation_NamesTheRunningUser()
        {
            // Arrange
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, out SafeAccessTokenHandle token);

            using (token)
            {
                // Act: the sizing call reports the length without the buffer, then the buffer is filled
                _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenUser, default, out uint length);
                byte[] buffer = new byte[length];
                _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenUser, buffer, out uint written);

                // Assert: a TOKEN_USER opens with a pointer to the identifier, which is all this needs
                SecurityIdentifier user;
                unsafe
                {
                    fixed (byte* block = buffer)
                    {
                        user = new((nint)(*(void**)block));
                    }
                }
                Assert.Equal(length, written);
                Assert.Equal(identity.User, user);
            }
        }

        /// <summary>
        /// Verifies that a sizing call through a token that may not be queried is raised as the refusal it is, rather than
        /// as a return length of zero, since a buffer too small is all a sizing call expects.
        /// </summary>
        [Fact]
        public void GetTokenInformation_RaisesATokenItMayNotQueryWhenSizing()
        {
            // Arrange: this process's token, opened only to be duplicated
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_DUPLICATE, out SafeAccessTokenHandle token);

            using (token)
            {
                // Act & Assert
                _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenUser, default, out _));
            }
        }

        /// <summary>
        /// Verifies that a token without restricting SIDs is reported as such rather than raised, even when an earlier call
        /// left an error behind. The API answers that and a failure alike, so the wrapper has to tell them apart by the
        /// error it clears beforehand.
        /// </summary>
        [Fact]
        public void IsTokenRestricted_ReportsATokenWithoutRestrictingSidsWithoutRaising()
        {
            // Arrange: this process's own unrestricted token
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, out SafeAccessTokenHandle token);

            using (token)
            {
                // Act
                PInvoke.SetLastError(WIN32_ERROR.ERROR_ACCESS_DENIED);
                BOOL restricted = NativeMethods.IsTokenRestricted(token);

                // Assert
                Assert.False(restricted);
            }
        }

        /// <summary>
        /// Verifies that a token that may not be queried is raised as the refusal it is, rather than read as a token
        /// without restricting SIDs.
        /// </summary>
        [Fact]
        public void IsTokenRestricted_RaisesATokenItMayNotQuery()
        {
            // Arrange: this process's token, opened only to be duplicated
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_DUPLICATE, out SafeAccessTokenHandle token);

            using (token)
            {
                // Act & Assert
                _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.IsTokenRestricted(token));
            }
        }

        /// <summary>
        /// Verifies that the version the kernel reports matches the build the system records for itself.
        /// The wrapper fills in the structure size on the caller's behalf, which the call fails without.
        /// </summary>
        [Fact]
        public void RtlGetVersion_MatchesTheRecordedBuildNumber()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            Assert.NotNull(key);
            string? recorded = key.GetValue("CurrentBuildNumber") as string;
            Assert.NotNull(recorded);

            // Act
            _ = NativeMethods.RtlGetVersion(out OSVERSIONINFOEXW version);

            // Assert
            Assert.Equal(uint.Parse(recorded, System.Globalization.CultureInfo.InvariantCulture), version.dwBuildNumber);
            Assert.True(version.dwMajorVersion >= 10);
        }

        /// <summary>
        /// Verifies that a read of our own memory returns what is there. This is the only wrapper taking a
        /// raw address alongside a span, so the two have to agree about how much was read.
        /// </summary>
        [Fact]
        public void ReadProcessMemory_ReadsBackOurOwnBuffer()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            byte[] source = [1, 2, 3, 5, 8, 13, 21, 34];
            byte[] destination = new byte[source.Length];
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_VM_READ, bInheritHandle: false, (uint)current.Id);

            // Act
            unsafe
            {
                fixed (byte* address = source)
                {
                    _ = NativeMethods.ReadProcessMemory(process, (nint)address, destination, out nuint read);
                    Assert.Equal(source.Length, (int)read);
                }
            }

            // Assert
            Assert.Equal(source, destination);
        }

        /// <summary>
        /// Verifies that reading the memory of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void ReadProcessMemory_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            byte[] buffer = new byte[8];

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.ReadProcessMemory(invalid, 0, buffer, out _));
        }

        /// <summary>
        /// Verifies that waiting on a live process reports a timeout rather than a failure. Every value the
        /// wait can return other than the failure sentinel is a legitimate result, so treating a non-zero
        /// return as an error would break every caller polling a process.
        /// </summary>
        [Fact]
        public void WaitForSingleObject_ReportsATimeoutRatherThanAFailure()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, (uint)current.Id);

            // Act & Assert
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(process, 0));
        }

        /// <summary>
        /// Verifies that waiting through an invalid handle for a process to go idle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.WaitForInputIdle(invalid, 0));
        }

        /// <summary>
        /// Verifies that a wait Windows fails without giving a reason, as it does for a process that has exited, is reported as such
        /// rather than as whatever error the thread last recorded.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_ReportsAFailureWithNoReasonAsSuch()
        {
            // Arrange: an exited process and a leftover error
            using Process? child = Process.Start(new ProcessStartInfo(Path.Join(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 7") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30_000));
            SafeProcessHandle process = child.SafeHandle;
            PInvoke.SetLastError(WIN32_ERROR.ERROR_FILE_NOT_FOUND);

            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(() => NativeMethods.WaitForInputIdle(process, 0));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_GEN_FAILURE, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that the running process reports itself as still active, which is the sentinel a caller
        /// has to distinguish from a real exit code.
        /// </summary>
        [Fact]
        public void GetExitCodeProcess_ReportsTheRunningProcessAsActive()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Act
            _ = NativeMethods.GetExitCodeProcess(process, out uint exitCode);

            // Assert
            Assert.Equal(259u, exitCode);
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its exit code is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetExitCodeProcess_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetExitCodeProcess(invalid, out _));
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its process identifier is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetProcessId_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetProcessId(invalid));
        }

        /// <summary>
        /// Verifies that the creation time reported for the running process is the one the kernel records, asked for another way,
        /// which no change to the clock since can disturb.
        /// </summary>
        [Fact]
        public void GetProcessTimes_ReportsWhenTheRunningProcessStarted()
        {
            // Arrange: the kernel's four times, the creation time first
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            Span<byte> kernelTimes = stackalloc byte[4 * sizeof(long)];
            _ = NativeMethods.NtQueryInformationProcess(process, PROCESSINFOCLASS.ProcessTimes, kernelTimes, out _);

            // Act
            _ = NativeMethods.GetProcessTimes(process, out System.Runtime.InteropServices.ComTypes.FILETIME creationTime, out _, out _, out _);

            // Assert
            Assert.Equal(MemoryMarshal.Read<long>(kernelTimes), unchecked(((long)creationTime.dwHighDateTime << 32) | (uint)creationTime.dwLowDateTime));
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its process times is refused as a bad argument rather than
        /// handed to the API to fail there.
        /// </summary>
        [Fact]
        public void GetProcessTimes_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetProcessTimes(invalid, out _, out _, out _, out _));
        }

        /// <summary>
        /// Verifies that the priority class reported for the running process is the one the framework reports.
        /// </summary>
        [Fact]
        public void GetPriorityClass_MatchesWhatTheFrameworkReports()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using Process current = Process.GetCurrentProcess();

            // Act
            uint priorityClass = NativeMethods.GetPriorityClass(process);

            // Assert
            Assert.Equal((uint)current.PriorityClass, priorityClass);
        }

        /// <summary>
        /// Verifies that asking for the priority class through a handle without the right to query it is refused.
        /// </summary>
        [Fact]
        public void GetPriorityClass_RefusesAHandleThatMayNotQuery()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, PInvoke.GetCurrentProcessId());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.GetPriorityClass(process));
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its priority class is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetPriorityClass_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetPriorityClass(invalid));
        }

        /// <summary>
        /// Verifies that the running process can be given the priority class it already has.
        /// </summary>
        [Fact]
        public void SetPriorityClass_SetsTheRunningProcessToItsOwnPriorityClass()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            uint priorityClass = NativeMethods.GetPriorityClass(process);

            // Act
            BOOL result = NativeMethods.SetPriorityClass(process, (PROCESS_CREATION_FLAGS)priorityClass);

            // Assert
            Assert.True(result);
            Assert.Equal(priorityClass, NativeMethods.GetPriorityClass(process));
        }

        /// <summary>
        /// Verifies that setting the priority class through a handle without the right to set it is refused.
        /// </summary>
        [Fact]
        public void SetPriorityClass_RefusesAHandleThatMayNotSet()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());
            PROCESS_CREATION_FLAGS priorityClass = (PROCESS_CREATION_FLAGS)NativeMethods.GetPriorityClass(process);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.SetPriorityClass(process, priorityClass));
        }

        /// <summary>
        /// Verifies that setting the priority class of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void SetPriorityClass_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetPriorityClass(invalid, PROCESS_CREATION_FLAGS.NORMAL_PRIORITY_CLASS));
        }

        /// <summary>
        /// Verifies that whether priority boosting is disabled for the running process is what the framework reports.
        /// </summary>
        [Fact]
        public void GetProcessPriorityBoost_MatchesWhatTheFrameworkReports()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using Process current = Process.GetCurrentProcess();

            // Act
            _ = NativeMethods.GetProcessPriorityBoost(process, out BOOL disabled);

            // Assert
            Assert.Equal(current.PriorityBoostEnabled, !disabled);
        }

        /// <summary>
        /// Verifies that asking whether priority boosting is disabled through a handle without the right to query it is refused.
        /// </summary>
        [Fact]
        public void GetProcessPriorityBoost_RefusesAHandleThatMayNotQuery()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, PInvoke.GetCurrentProcessId());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.GetProcessPriorityBoost(process, out _));
        }

        /// <summary>
        /// Verifies that asking an invalid handle whether priority boosting is disabled is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetProcessPriorityBoost_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetProcessPriorityBoost(invalid, out _));
        }

        /// <summary>
        /// Verifies that the running process can be given the priority boosting it already has.
        /// </summary>
        [Fact]
        public void SetProcessPriorityBoost_SetsTheRunningProcessToItsOwnSetting()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.GetProcessPriorityBoost(process, out BOOL disabled);

            // Act
            BOOL result = NativeMethods.SetProcessPriorityBoost(process, disabled);

            // Assert
            Assert.True(result);
            _ = NativeMethods.GetProcessPriorityBoost(process, out BOOL disabledAfter);
            Assert.Equal(disabled, disabledAfter);
        }

        /// <summary>
        /// Verifies that setting priority boosting through a handle without the right to set it is refused.
        /// </summary>
        [Fact]
        public void SetProcessPriorityBoost_RefusesAHandleThatMayNotSet()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());
            _ = NativeMethods.GetProcessPriorityBoost(process, out BOOL disabled);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.SetProcessPriorityBoost(process, disabled));
        }

        /// <summary>
        /// Verifies that setting priority boosting on an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void SetProcessPriorityBoost_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetProcessPriorityBoost(invalid, bDisablePriorityBoost: false));
        }

        /// <summary>
        /// Verifies that the affinity mask reported for the running process is the one the framework reports.
        /// </summary>
        [Fact]
        public unsafe void GetProcessAffinityMask_MatchesWhatTheFrameworkReports()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using Process current = Process.GetCurrentProcess();

            // Act
            _ = NativeMethods.GetProcessAffinityMask(process, out nuint processAffinityMask, out nuint systemAffinityMask);

            // Assert: as addresses, keeping the top processor's bit
            nint expected = current.ProcessorAffinity;
            Assert.Equal(expected, NativeMethods.ToAddress((void*)processAffinityMask));
            Assert.Equal(processAffinityMask, processAffinityMask & systemAffinityMask);
        }

        /// <summary>
        /// Verifies that asking for the affinity mask through a handle without the right to query it is refused.
        /// </summary>
        [Fact]
        public void GetProcessAffinityMask_RefusesAHandleThatMayNotQuery()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, PInvoke.GetCurrentProcessId());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.GetProcessAffinityMask(process, out _, out _));
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its affinity mask is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetProcessAffinityMask_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetProcessAffinityMask(invalid, out _, out _));
        }

        /// <summary>
        /// Verifies that the running process can be given the affinity mask it already has.
        /// </summary>
        [Fact]
        public void SetProcessAffinityMask_SetsTheRunningProcessToItsOwnMask()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.GetProcessAffinityMask(process, out nuint processAffinityMask, out _);

            // Act
            BOOL result = NativeMethods.SetProcessAffinityMask(process, processAffinityMask);

            // Assert
            Assert.True(result);
            _ = NativeMethods.GetProcessAffinityMask(process, out nuint processAffinityMaskAfter, out _);
            Assert.Equal(processAffinityMask, processAffinityMaskAfter);
        }

        /// <summary>
        /// Verifies that setting the affinity mask through a handle without the right to set it is refused.
        /// </summary>
        [Fact]
        public void SetProcessAffinityMask_RefusesAHandleThatMayNotSet()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());
            _ = NativeMethods.GetProcessAffinityMask(process, out nuint processAffinityMask, out _);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.SetProcessAffinityMask(process, processAffinityMask));
        }

        /// <summary>
        /// Verifies that setting the affinity mask of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void SetProcessAffinityMask_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetProcessAffinityMask(invalid, 1));
        }

        /// <summary>
        /// Verifies that the working set sizes reported for the running process are the ones the framework reports.
        /// </summary>
        [Fact]
        public void GetProcessWorkingSetSizeEx_MatchesWhatTheFrameworkReports()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using Process current = Process.GetCurrentProcess();

            // Act
            _ = NativeMethods.GetProcessWorkingSetSizeEx(process, out nuint minimumWorkingSetSize, out nuint maximumWorkingSetSize, out _);

            // Assert
            Assert.Equal(current.MinWorkingSet.ToInt64(), (long)minimumWorkingSetSize);
            Assert.Equal(current.MaxWorkingSet.ToInt64(), (long)maximumWorkingSetSize);
        }

        /// <summary>
        /// Verifies that asking for the working set sizes through a handle without the right to query them is refused.
        /// </summary>
        [Fact]
        public void GetProcessWorkingSetSizeEx_RefusesAHandleThatMayNotQuery()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, PInvoke.GetCurrentProcessId());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.GetProcessWorkingSetSizeEx(process, out _, out _, out _));
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its working set sizes is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetProcessWorkingSetSizeEx_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetProcessWorkingSetSizeEx(invalid, out _, out _, out _));
        }

        /// <summary>
        /// Verifies that the running process can be given the working set sizes it already has.
        /// </summary>
        [Fact]
        public void SetProcessWorkingSetSizeEx_SetsTheRunningProcessToItsOwnSizes()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.GetProcessWorkingSetSizeEx(process, out nuint minimumWorkingSetSize, out nuint maximumWorkingSetSize, out uint flags);

            // Act
            BOOL result = NativeMethods.SetProcessWorkingSetSizeEx(process, minimumWorkingSetSize, maximumWorkingSetSize, (SETPROCESSWORKINGSETSIZEEX_FLAGS)flags);

            // Assert
            Assert.True(result);
            _ = NativeMethods.GetProcessWorkingSetSizeEx(process, out nuint minimumWorkingSetSizeAfter, out nuint maximumWorkingSetSizeAfter, out _);
            Assert.Equal(minimumWorkingSetSize, minimumWorkingSetSizeAfter);
            Assert.Equal(maximumWorkingSetSize, maximumWorkingSetSizeAfter);
        }

        /// <summary>
        /// Verifies that setting the working set sizes through a handle without the right to set them is refused.
        /// </summary>
        [Fact]
        public void SetProcessWorkingSetSizeEx_RefusesAHandleThatMayNotSet()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());
            _ = NativeMethods.GetProcessWorkingSetSizeEx(process, out nuint minimumWorkingSetSize, out nuint maximumWorkingSetSize, out _);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.SetProcessWorkingSetSizeEx(process, minimumWorkingSetSize, maximumWorkingSetSize, 0));
        }

        /// <summary>
        /// Verifies that setting the working set sizes of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void SetProcessWorkingSetSizeEx_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetProcessWorkingSetSizeEx(invalid, 0, 0, 0));
        }

        /// <summary>
        /// Verifies that the running process reports a WOW64 architecture exactly when the framework reports a
        /// 32-bit process on a 64-bit system, and that the system's own architecture is always reported.
        /// </summary>
        [Fact]
        public void IsWow64Process2_MatchesWhatTheFrameworkReports()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Act
            _ = NativeMethods.IsWow64Process2(process, out Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE processMachine, out Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE nativeMachine);

            // Assert
            Assert.Equal(Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess, processMachine is not Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE.IMAGE_FILE_MACHINE_UNKNOWN);
            Assert.NotEqual(Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE.IMAGE_FILE_MACHINE_UNKNOWN, nativeMachine);
        }

        /// <summary>
        /// Verifies that a 32-bit process is reported as x86 running under WOW64, on the same native architecture
        /// as this process.
        /// </summary>
        [Fact]
        public void IsWow64Process2_ReportsA32BitProcessAsRunningUnderWow64()
        {
            // Arrange: a 32-bit ping that outlives the test
            string ping = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "PING.EXE");
            Assert.SkipUnless(Environment.Is64BitOperatingSystem && File.Exists(ping), "Requires 64-bit Windows with WOW64.");
            using SafeProcessHandle current = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.IsWow64Process2(current, out _, out Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE expectedNativeMachine);
            using Process? child = Process.Start(new ProcessStartInfo(ping, "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)child.Id);

                // Act
                _ = NativeMethods.IsWow64Process2(process, out Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE processMachine, out Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE nativeMachine);

                // Assert
                Assert.Equal(Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE.IMAGE_FILE_MACHINE_I386, processMachine);
                Assert.Equal(expectedNativeMachine, nativeMachine);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that asking an invalid handle for its architecture is refused as a bad argument.
        /// </summary>
        [Fact]
        public void IsWow64Process2_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.IsWow64Process2(invalid, out _, out _));
        }

        /// <summary>
        /// Verifies that opening a process that cannot exist is raised as a failure rather than handed back
        /// as an invalid handle. Zero is the idle process, which no caller may open.
        /// </summary>
        [Fact]
        public void OpenProcess_RaisesAFailureForAnUnopenableProcess()
        {
            // Act
            ArgumentException refused = Assert.Throws<ArgumentException>(static () => { using SafeProcessHandle idle = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, 0); });

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_PARAMETER, Assert.IsType<Win32Exception>(refused.InnerException).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a known export resolves and a missing one is raised as the matching Windows error.
        /// A missing export comes back as a null address rather than a failed call, so the wrapper has to
        /// notice it.
        /// </summary>
        [Fact]
        public void GetProcAddress_ResolvesAKnownExportAndRaisesAMissingOne()
        {
            // Arrange
            using FreeLibrarySafeHandle library = NativeMethods.LoadLibraryEx("kernel32.dll");

            // Act
            FARPROC resolved = NativeMethods.GetProcAddress(library, "GetSystemPowerStatus");
            Win32Exception exception = Assert.Throws<Win32Exception>(() => NativeMethods.GetProcAddress(library, "AnExportThatDoesNotExist"));

            // Assert
            Assert.False(resolved.IsNull);
            Assert.Equal((int)WIN32_ERROR.ERROR_PROC_NOT_FOUND, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a module which cannot be found is raised rather than returned as an invalid
        /// handle, and that it arrives as the closest managed exception with the Windows error kept
        /// underneath. A caller catching for a missing file gets what it expects without losing the code.
        /// </summary>
        [Fact]
        public void LoadLibraryEx_RaisesAFailureForAMissingModule()
        {
            // Act
            FileNotFoundException exception = Assert.Throws<FileNotFoundException>(static () => { using FreeLibrarySafeHandle missing = NativeMethods.LoadLibraryEx("a-module-that-does-not-exist.dll"); });

            // Assert
            Win32Exception inner = Assert.IsType<Win32Exception>(exception.InnerException);
            Assert.Equal((int)WIN32_ERROR.ERROR_MOD_NOT_FOUND, inner.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that duplicating through an invalid handle is refused as a bad argument, whichever of the three it is.
        /// </summary>
        [Fact]
        public void DuplicateHandle_RefusesAnInvalidHandle()
        {
            // Arrange: each handle made invalid in turn, the other two being this process
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.DuplicateHandle(invalid, process, process, out _, 0, bInheritHandle: false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.DuplicateHandle(process, invalid, process, out _, 0, bInheritHandle: false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.DuplicateHandle(process, process, invalid, out _, 0, bInheritHandle: false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
        }

        /// <summary>
        /// Verifies that a read another thread is waiting on is cancelled, as stopping a process's output once it has ended needs.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls in a sync method (need to make calling method async)", Justification = "CancelIoEx is tested against a read that blocks its thread.")]
        [Fact]
        public async Task CancelIoEx_CancelsAReadAnotherThreadIsWaitingOnAsync()
        {
            // Arrange: a pipe nothing writes to, read on a thread of its own until the read is waiting
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern SafeWaitHandle OpenThread(THREAD_ACCESS_RIGHTS dwDesiredAccess, int bInheritHandle, uint dwThreadId);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetThreadIOPendingFlag(SafeWaitHandle hThread, out int lpIOIsPending);
            using AnonymousPipeServerStream pipe = new(PipeDirection.In);
            using AnonymousPipeClientStream client = new(PipeDirection.Out, pipe.ClientSafePipeHandle);
            TaskCompletionSource<uint> readerId = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception? outcome = null;
            Thread reader = new(() =>
            {
                readerId.SetResult(PInvoke.GetCurrentThreadId());
                outcome = Record.Exception(() => pipe.Read(new byte[1], 0, 1));
            })
            {
                IsBackground = true,
            };
            reader.Start();
            using SafeWaitHandle readerThread = OpenThread(THREAD_ACCESS_RIGHTS.THREAD_QUERY_INFORMATION, bInheritHandle: 0, await readerId.Task.ConfigureAwait(true));
            Assert.False(readerThread.IsInvalid, "The reading thread could not be opened.");
            Assert.True(SpinWait.SpinUntil(() => GetThreadIOPendingFlag(readerThread, out int pending) is not 0 && pending is not 0, TimeSpan.FromSeconds(10)), "The read was not waiting within ten seconds.");

            // Act
            BOOL result = NativeMethods.CancelIoEx(pipe.SafePipeHandle);

            // Assert
            Assert.True(result);
            Assert.True(reader.Join(TimeSpan.FromSeconds(10)), "The read was still waiting ten seconds after it was cancelled.");
            _ = Assert.IsType<OperationCanceledException>(outcome);
        }

        /// <summary>
        /// Verifies that a handle with nothing pending on it is raised as the failure Windows reports, which callers stopping a
        /// pipe's thread look for.
        /// </summary>
        [Fact]
        public void CancelIoEx_RaisesAHandleWithNothingPending()
        {
            // Arrange
            using AnonymousPipeServerStream pipe = new(PipeDirection.In);

            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(() => NativeMethods.CancelIoEx(pipe.SafePipeHandle));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_NOT_FOUND, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that two handles are compared by the object they refer to. Handles to two different objects come
        /// back from the call the way a failure does, so the wrapper has to report them as different rather than raise them.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There is no zero value for the enums in question.")]
        [Fact]
        public void CompareObjectHandles_TellsTheSameObjectFromAnother()
        {
            // Arrange: a copy of a file handle, and a second handle to the file
            static SafeFileHandle Duplicate(SafeFileHandle handle)
            {
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                _ = NativeMethods.DuplicateHandle(currentProcess, handle, currentProcess, out SafeFileHandle duplicate, 0, bInheritHandle: false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
                return duplicate;
            }
            string path = typeof(NativeMethodsTests).Assembly.Location;
            using SafeFileHandle file = NativeMethods.CreateFile(path, FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
            using SafeFileHandle copy = Duplicate(file);
            using SafeFileHandle reopened = NativeMethods.CreateFile(path, FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);

            // Act & Assert
            Assert.True(NativeMethods.CompareObjectHandles(file, copy));
            Assert.False(NativeMethods.CompareObjectHandles(file, reopened));
        }

        /// <summary>
        /// Verifies that a handle naming nothing is raised as a failure rather than reported as another object, since the
        /// call answers both the same way and only its error tells them apart.
        /// </summary>
        [Fact]
        public void CompareObjectHandles_RaisesAHandleThatNamesNothing()
        {
            // Arrange: a value past every handle table that still passes the guard
            using SafeFileHandle file = NativeMethods.CreateFile(typeof(NativeMethodsTests).Assembly.Location, FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
            using SafeFileHandle nothing = new(new IntPtr(0x7FFFFFFC), ownsHandle: false);

            // Act
            Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.CompareObjectHandles(file, nothing));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_HANDLE, thrown.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that an invalid handle on either side is refused before the call is made.
        /// </summary>
        [Fact]
        public void CompareObjectHandles_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeFileHandle file = NativeMethods.CreateFile(typeof(NativeMethodsTests).Assembly.Location, FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
            using SafeFileHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.CompareObjectHandles(invalid, file));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.CompareObjectHandles(file, invalid));
        }

        /// <summary>
        /// Verifies that a directory the call can create is created.
        /// </summary>
        [Fact]
        public void CreateDirectory_CreatesTheDirectory()
        {
            // Arrange
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "created");

                // Act
                BOOL result = NativeMethods.CreateDirectory(path, lpSecurityAttributes: null);

                // Assert
                Assert.True(result);
                Assert.True(Directory.Exists(path));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a native failure is raised rather than returned. The call refuses a path that already exists.
        /// </summary>
        [Fact]
        public void CreateDirectory_RaisesANativeFailure()
        {
            // Arrange
            string directory = CreateScratchDirectory();
            try
            {
                // Act
                Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.CreateDirectory(directory, lpSecurityAttributes: null));

                // Assert
                Assert.Equal((int)WIN32_ERROR.ERROR_ALREADY_EXISTS, thrown.NativeErrorCode);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a missing file is refused before the call is made. The wrapper only opens existing
        /// files, so the guard is what turns a creation disposition mistake into a clear failure.
        /// </summary>
        [Fact]
        public void CreateFile_RefusesAMissingFileBeforeCalling()
        {
            // Arrange
            string missing = Path.Join(AppContext.BaseDirectory, "a-file-that-does-not-exist.bin");

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(() => { using SafeFileHandle file = NativeMethods.CreateFile(missing, FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal); });
        }

        /// <summary>
        /// Verifies that the full path resolves relative segments and trims what Windows ignores, keeping a no-break space.
        /// </summary>
        [Fact]
        public void GetFullPathName_GivesThePathWindowsOpens()
        {
            // Arrange
            const string given = "C:\\Folder\\Sub\\..\\Name\u00A0 . ";
            const string expected = "C:\\Folder\\Name\u00A0";

            // Act
            uint size = NativeMethods.GetFullPathName(given, []);
            char[] buffer = new char[size];
            uint length = NativeMethods.GetFullPathName(given, buffer);

            // Assert: a size that holds the path, measured as the length given plus one
            Assert.InRange(size, (uint)expected.Length + 1, (uint)given.Length + 1);
            Assert.Equal(expected, new string(buffer, 0, (int)length));
        }

        /// <summary>
        /// Verifies that a blank path is refused before Windows is asked.
        /// </summary>
        /// <param name="path">The blank path.</param>
        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        public void GetFullPathName_RefusesABlankPath(string path)
        {
            _ = Assert.Throws<ArgumentException>(() => NativeMethods.GetFullPathName(path, []));
        }

        /// <summary>
        /// Verifies that a null path is refused before Windows is asked.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void GetFullPathName_RefusesANullPath()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => NativeMethods.GetFullPathName(null!, []));
        }

        /// <summary>
        /// Verifies that a path longer than Windows can resolve is reported as too long.
        /// </summary>
        [Fact]
        public void GetFullPathName_ReportsAPathTooLongToResolve()
        {
            // Arrange
            string path = @"C:\" + new string('a', 32800);

            // Act & Assert
            _ = Assert.Throws<PathTooLongException>(() => NativeMethods.GetFullPathName(path, []));
        }

        /// <summary>
        /// Verifies that information the call accepts is set. Clearing the delete disposition of a file that was
        /// never marked for deletion changes nothing, so it exercises the success path without side effects.
        /// </summary>
        [Fact]
        public void SetFileInformationByHandle_SetsInformationTheCallAccepts()
        {
            // Arrange
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.txt");
                File.WriteAllText(path, "contents");
                using SafeFileHandle file = NativeMethods.CreateFile(path, FileSystemRights.Delete, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
                ReadOnlySpan<byte> keepFile = [0];

                // Act
                BOOL result = NativeMethods.SetFileInformationByHandle(file, FILE_INFO_BY_HANDLE_CLASS.FileDispositionInfo, keepFile);

                // Assert
                Assert.True(result);
                Assert.True(File.Exists(path));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a native failure is raised rather than returned. A handle opened without the DELETE
        /// access right cannot have its delete disposition set.
        /// </summary>
        [Fact]
        public void SetFileInformationByHandle_RaisesANativeFailure()
        {
            // Arrange
            using SafeFileHandle file = NativeMethods.CreateFile(typeof(NativeMethodsTests).Assembly.Location, FileSystemRights.Read, FILE_SHARE_MODE.FILE_SHARE_READ, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
            byte[] keepFile = [0];

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.SetFileInformationByHandle(file, FILE_INFO_BY_HANDLE_CLASS.FileDispositionInfo, keepFile));
        }

        /// <summary>
        /// Verifies that an invalid handle in any of the four optional places is refused as a bad argument before the
        /// call. A zero DACL would otherwise reach Windows as a null DACL, which grants everyone full access.
        /// </summary>
        [Fact]
        public void SetNamedSecurityInfo_RefusesAnInvalidHandle()
        {
            // Arrange: a file of the test's own
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.txt");
                File.WriteAllText(path, "contents");
                using LocalFreeSafeHandle invalid = new(IntPtr.Zero, ownsHandle: false);

                // Act & Assert
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetNamedSecurityInfo(path, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.OWNER_SECURITY_INFORMATION, psidOwner: invalid, psidGroup: null, pDacl: null, pSacl: null));
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetNamedSecurityInfo(path, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.GROUP_SECURITY_INFORMATION, psidOwner: null, psidGroup: invalid, pDacl: null, pSacl: null));
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetNamedSecurityInfo(path, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.DACL_SECURITY_INFORMATION, psidOwner: null, psidGroup: null, pDacl: invalid, pSacl: null));
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.SetNamedSecurityInfo(path, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.SACL_SECURITY_INFORMATION, psidOwner: null, psidGroup: null, pDacl: null, pSacl: invalid));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that an invalid handle in any of the four optional places is refused as a bad argument before the
        /// call, as for the single object.
        /// </summary>
        [Fact]
        public void TreeResetNamedSecurityInfo_RefusesAnInvalidHandle()
        {
            // Arrange: a directory of the test's own
            string directory = CreateScratchDirectory();
            try
            {
                using LocalFreeSafeHandle invalid = new(IntPtr.Zero, ownsHandle: false);

                // Act & Assert
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.TreeResetNamedSecurityInfo(directory, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.OWNER_SECURITY_INFORMATION, pOwner: invalid, pGroup: null, pDacl: null, pSacl: null, KeepExplicit: true));
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.TreeResetNamedSecurityInfo(directory, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.GROUP_SECURITY_INFORMATION, pOwner: null, pGroup: invalid, pDacl: null, pSacl: null, KeepExplicit: true));
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.TreeResetNamedSecurityInfo(directory, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.DACL_SECURITY_INFORMATION, pOwner: null, pGroup: null, pDacl: invalid, pSacl: null, KeepExplicit: true));
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.TreeResetNamedSecurityInfo(directory, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.SACL_SECURITY_INFORMATION, pOwner: null, pGroup: null, pDacl: null, pSacl: invalid, KeepExplicit: true));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that the drive the system lives on resolves to a device path, which is the whole point
        /// of the call and the only part of the result that is not machine specific.
        /// </summary>
        [Fact]
        public void QueryDosDevice_ResolvesTheSystemDriveToADevicePath()
        {
            // Arrange
            string drive = Environment.SystemDirectory[..2];
            char[] buffer = new char[1024];

            // Act
            uint length = NativeMethods.QueryDosDevice(drive, buffer);

            // Assert
            Assert.True(length is > 0 and < 1024);
            Assert.StartsWith(@"\Device\", new string(buffer, 0, (int)length), StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a file the call cannot open is raised, rather than answered as a file with no sections, which is
        /// how the call reports it without its error.
        /// </summary>
        [Fact]
        public void GetPrivateProfileSectionNames_RaisesAFileItCannotOpen()
        {
            // Arrange: a file another handle holds open sharing nothing
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "held.ini");
                File.WriteAllText(path, "[Section]\r\nKey=Value\r\n");
                char[] buffer = new char[256];
                using FileStream held = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

                // Act & Assert
                _ = Assert.ThrowsAny<IOException>(() => NativeMethods.GetPrivateProfileSectionNames(buffer, path));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that section names filling all but two characters of the buffer are returned whole.
        /// </summary>
        [Fact]
        public void GetPrivateProfileSectionNames_ReturnsNamesFillingAllButTwoOfTheBuffer()
        {
            // Arrange: two names taking five characters with their terminators
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[A]\r\nKey=1\r\n[BC]\r\nKey=2\r\n");
                char[] buffer = new char[7];

                // Act
                uint length = NativeMethods.GetPrivateProfileSectionNames(buffer, path);

                // Assert
                Assert.Equal("A\0BC\0", new string(buffer, 0, (int)length));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a file the call cannot open is raised, rather than answered as an empty section.
        /// </summary>
        [Fact]
        public void GetPrivateProfileSection_RaisesAFileItCannotOpen()
        {
            // Arrange: a file another handle holds open sharing nothing
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "held.ini");
                File.WriteAllText(path, "[Section]\r\nKey=Value\r\n");
                char[] buffer = new char[256];
                using FileStream held = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

                // Act & Assert
                _ = Assert.ThrowsAny<IOException>(() => NativeMethods.GetPrivateProfileSection("Section", buffer, path));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a section the file does not hold is raised as a missing file, which is how Windows reports it.
        /// </summary>
        [Fact]
        public void GetPrivateProfileSection_RaisesASectionTheFileDoesNotHold()
        {
            // Arrange
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[Section]\r\nKey=Value\r\n");
                char[] buffer = new char[256];

                // Act & Assert
                _ = Assert.Throws<FileNotFoundException>(() => NativeMethods.GetPrivateProfileSection("Missing", buffer, path));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a section with nothing in it is answered as empty rather than raised, even when an earlier call
        /// left an error behind, since Windows sets no error for it.
        /// </summary>
        [Fact]
        public void GetPrivateProfileSection_ReportsAnEmptySectionWithoutRaising()
        {
            // Arrange: a section with no entries, followed by one with an entry
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[Empty]\r\n[Section]\r\nKey=Value\r\n");
                char[] buffer = new char[256];

                // Act
                PInvoke.SetLastError(WIN32_ERROR.ERROR_ACCESS_DENIED);
                uint length = NativeMethods.GetPrivateProfileSection("Empty", buffer, path);

                // Assert
                Assert.Equal(0u, length);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a section longer than the buffer is raised as a buffer too small.
        /// </summary>
        /// <remarks>Windows sets no error for it, measured rather than documented.</remarks>
        [Fact]
        public void GetPrivateProfileSection_RaisesASectionLongerThanTheBuffer()
        {
            // Arrange: two entries and a buffer with room for one
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[Section]\r\nA=1\r\nB=2\r\n");
                char[] buffer = new char[6];

                // Act
                Win32Exception exception = Assert.Throws<Win32Exception>(() => NativeMethods.GetPrivateProfileSection("Section", buffer, path));

                // Assert
                Assert.Equal((int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER, exception.NativeErrorCode);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a path that isn't fully qualified is refused.
        /// </summary>
        /// <remarks>Windows would look for such a file in its own directory, not the current one.</remarks>
        [Fact]
        public void GetPrivateProfileSection_RefusesAPathThatIsNotFullyQualified()
        {
            // Arrange: a path in a folder that doesn't exist
            const string path = @"PSADT.Interop.Tests.NoSuchFolder\Section.ini";
            char[] buffer = new char[256];

            // Act & Assert
            _ = Assert.Throws<DriveNotFoundException>(() => NativeMethods.GetPrivateProfileSection("Section", buffer, path));
        }

        /// <summary>
        /// Verifies that a value filling all but two characters of the buffer is returned whole. Windows answers that length
        /// for key names cut short, never for one value.
        /// </summary>
        [Fact]
        public void GetPrivateProfileString_ReturnsAValueFillingAllButTwoOfTheBuffer()
        {
            // Arrange
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[Section]\r\nKey=abcdef\r\n");
                char[] buffer = new char[8];

                // Act
                uint length = NativeMethods.GetPrivateProfileString("Section", "Key", lpDefault: null, buffer, path);

                // Assert
                Assert.Equal("abcdef", new string(buffer, 0, (int)length));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a value cut short by the buffer is raised rather than returned in part.
        /// </summary>
        [Fact]
        public void GetPrivateProfileString_RaisesAValueTooLongForTheBuffer()
        {
            // Arrange
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[Section]\r\nKey=abcdefgh\r\n");
                char[] buffer = new char[8];

                // Act
                Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.GetPrivateProfileString("Section", "Key", lpDefault: null, buffer, path));

                // Assert: the error Windows sets for a result it cuts short
                Assert.Equal((int)WIN32_ERROR.ERROR_MORE_DATA, thrown.NativeErrorCode);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that key names too many for the buffer are raised rather than returned in part.
        /// </summary>
        [Fact]
        public void GetPrivateProfileString_RaisesKeyNamesTooManyForTheBuffer()
        {
            // Arrange: two names taking fourteen characters with their terminators
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[Section]\r\nFirst=1\r\nSecond=2\r\n");
                char[] buffer = new char[8];

                // Act
                Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.GetPrivateProfileString("Section", lpKeyName: null, lpDefault: null, buffer, path));

                // Assert: the error Windows sets for a result it cuts short
                Assert.Equal((int)WIN32_ERROR.ERROR_MORE_DATA, thrown.NativeErrorCode);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that key names filling all but two characters of the buffer are returned whole.
        /// </summary>
        [Fact]
        public void GetPrivateProfileString_ReturnsKeyNamesFillingAllButTwoOfTheBuffer()
        {
            // Arrange: two names taking thirteen characters with their terminators
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.ini");
                File.WriteAllText(path, "[Section]\r\nFirst=1\r\nSecond=2\r\n");
                char[] buffer = new char[15];

                // Act
                uint length = NativeMethods.GetPrivateProfileString("Section", lpKeyName: null, lpDefault: null, buffer, path);

                // Assert
                Assert.Equal("First\0Second\0", new string(buffer, 0, (int)length));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a registry key opens for reading and reports a shape consistent with a key that
        /// exists, which covers both wrappers and the handle handed between them.
        /// </summary>
        [Fact]
        public void RegOpenKeyEx_OpensAKeyForReadingAndReportsItsShape()
        {
            // Arrange
            // Each read of the predefined key's handle is a new wrapper that owns it.
            using SafeRegistryHandle root = Registry.LocalMachine.Handle;

            // Act
            _ = NativeMethods.RegOpenKeyEx(root, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", REG_SAM_FLAGS.KEY_READ, out SafeRegistryHandle key);

            using (key)
            {
                _ = NativeMethods.RegQueryInfoKey(key, default, out _, out uint subKeys, out _, out _, out uint values, out _, out _, out _, out _);

                // Assert
                Assert.False(key.IsInvalid);
                Assert.True(subKeys > 0);
                Assert.True(values > 0);
            }
        }

        /// <summary>
        /// Verifies that opening a key that does not exist is raised as a missing-file failure, which is
        /// how Windows reports it and what a caller has to catch.
        /// </summary>
        [Fact]
        public void RegOpenKeyEx_RaisesAFailureForAMissingKey()
        {
            // Arrange
            // Each read of the predefined key's handle is a new wrapper that owns it.
            using SafeRegistryHandle root = Registry.LocalMachine.Handle;

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(() => NativeMethods.RegOpenKeyEx(root, @"SOFTWARE\A-Key-That-Does-Not-Exist", REG_SAM_FLAGS.KEY_READ, out _));
        }

        /// <summary>
        /// Verifies that a null subkey is refused before the call.
        /// </summary>
        /// <remarks>Windows hands back a predefined key's own handle for one, which the result would then own.</remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void RegOpenKeyEx_RefusesANullSubKey()
        {
            // Arrange
            // Each read of the predefined key's handle is a new wrapper that owns it.
            using SafeRegistryHandle root = Registry.LocalMachine.Handle;

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => NativeMethods.RegOpenKeyEx(root, lpSubKey: null!, REG_SAM_FLAGS.KEY_READ, out _));
        }

        /// <summary>
        /// Verifies that a subkey name is read back whole, with a length that matches it, by opening the
        /// subkey it names.
        /// </summary>
        [Fact]
        public void RegEnumKeyEx_ReadsASubKeyName()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            Assert.NotNull(key);
            char[] name = new char[256];

            // Act
            _ = NativeMethods.RegEnumKeyEx(key.Handle, 0, name, out uint length, default, out _, out _);

            // Assert
            Assert.True(length is > 0 and < 256);
            using RegistryKey? subKey = key.OpenSubKey(new string(name, 0, (int)length));
            Assert.NotNull(subKey);
        }

        /// <summary>
        /// Verifies that an index past the last subkey is raised as the end of the subkeys, which is the
        /// failure a caller reading every name has to tell apart from the rest.
        /// </summary>
        [Fact]
        public void RegEnumKeyEx_RaisesAnIndexPastTheEndAsNoMoreItems()
        {
            // Arrange
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            Assert.NotNull(key);
            _ = NativeMethods.RegQueryInfoKey(key.Handle, default, out _, out uint subKeys, out _, out _, out _, out _, out _, out _, out _);

            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(() => NativeMethods.RegEnumKeyEx(key.Handle, subKeys, new char[256], out _, default, out _, out _));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_NO_MORE_ITEMS, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a service status reads back with a documented state. The buffer is sized by asking
        /// with nothing, which the wrapper tolerates only for the insufficient-buffer error, so this covers
        /// that exemption as well as the query itself.
        /// </summary>
        [Fact]
        public void QueryServiceStatusEx_ReportsADocumentedState()
        {
            // Arrange
            using CloseServiceHandleSafeHandle manager = NativeMethods.OpenSCManager(SC_MANAGER_ACCESS.SC_MANAGER_CONNECT);
            using CloseServiceHandleSafeHandle service = NativeMethods.OpenService(manager, "EventLog", SERVICE_ACCESS_RIGHTS.SERVICE_QUERY_STATUS);

            // Act: the sizing call reports the length without the buffer, then the buffer is filled
            _ = NativeMethods.QueryServiceStatusEx(service, SC_STATUS_TYPE.SC_STATUS_PROCESS_INFO, default, out uint needed);
            byte[] buffer = new byte[needed];
            _ = NativeMethods.QueryServiceStatusEx(service, SC_STATUS_TYPE.SC_STATUS_PROCESS_INFO, buffer, out _);

            // Assert: a SERVICE_STATUS_PROCESS opens with the type then the current state
            Assert.Equal(36u, needed);
            Assert.True(BitConverter.ToUInt32(buffer, 4) is >= 1 and <= 7);
        }

        /// <summary>
        /// Verifies that opening a service that does not exist is raised as the matching Windows error,
        /// since the call reports it through an invalid handle rather than a failed return.
        /// </summary>
        [Fact]
        public void OpenService_RaisesAFailureForAMissingService()
        {
            // Arrange
            using CloseServiceHandleSafeHandle manager = NativeMethods.OpenSCManager(SC_MANAGER_ACCESS.SC_MANAGER_CONNECT);

            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(() => { using CloseServiceHandleSafeHandle missing = NativeMethods.OpenService(manager, "AServiceThatDoesNotExist", SERVICE_ACCESS_RIGHTS.SERVICE_QUERY_STATUS); });

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_SERVICE_DOES_NOT_EXIST, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that the firmware table identifier for SMBIOS is the one the RSMB provider accepts. The
        /// FourCC test on the enumeration has to exempt this member because it is a provider-relative zero
        /// rather than a packed signature, and that exemption rests on documentation alone. This checks it
        /// against the provider: asking for table zero returns a table, and the two-call sizing convention
        /// agrees with itself about how large it is.
        /// </summary>
        [Fact]
        public void GetSystemFirmwareTable_AcceptsTheProviderRelativeSmbiosIdentifier()
        {
            // Act: the sizing call reports the length without the buffer, then the buffer is filled
            uint needed = NativeMethods.GetSystemFirmwareTable(FIRMWARE_TABLE_PROVIDER.RSMB, FIRMWARE_TABLE_ID.SMBIOS, default);
            byte[] buffer = new byte[needed];
            uint written = NativeMethods.GetSystemFirmwareTable(FIRMWARE_TABLE_PROVIDER.RSMB, FIRMWARE_TABLE_ID.SMBIOS, buffer);

            // Assert: a RawSMBIOSData opens with a four-byte version stamp then the length of what follows
            Assert.True(needed > 8);
            Assert.Equal(needed, written);
            Assert.Equal(needed - 8, BitConverter.ToUInt32(buffer, 4));
        }

        /// <summary>
        /// Verifies that the power status reads back within its documented ranges. The structure is a
        /// packed set of single bytes where every field has a reserved value for "unknown", so a
        /// marshalling mistake shows up as a field outside its range rather than as a failed call. The
        /// battery flags are read as the set of flags they are rather than as a list of values, since
        /// charging combines with the charge level and only the undefined bits mean anything is wrong.
        /// </summary>
        [Fact]
        public void GetSystemPowerStatus_ReportsValuesWithinTheirDocumentedRanges()
        {
            // Act
            _ = NativeMethods.GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

            // Assert
            Assert.True(status.ACLineStatus is 0 or 1 or 255);
            Assert.True(status.BatteryLifePercent is <= 100 or 255);
            // BatteryFlag is a set of flags rather than one value: charging combines with the charge level, so a
            // battery that is low and charging reports 8 | 2. Only the unknown value stands alone, and 0x70 is
            // what the documentation leaves undefined - which is where a marshalling mistake would show up.
            Assert.True(status.BatteryFlag is 255 || (status.BatteryFlag & 0x70) is 0);
        }

        /// <summary>
        /// Verifies that the product of the running version resolves, and that a version no Windows ever
        /// carried is raised as a failure. The call does not record a reason for its failure, so the
        /// wrapper has to supply one.
        /// </summary>
        [Fact]
        public void GetProductInfo_ResolvesTheRunningVersionAndRejectsAnImpossibleOne()
        {
            // Arrange
            _ = NativeMethods.RtlGetVersion(out OSVERSIONINFOEXW version);

            // Act
            _ = NativeMethods.GetProductInfo(version.dwMajorVersion, version.dwMinorVersion, version.wServicePackMajor, version.wServicePackMinor, out OS_PRODUCT_TYPE product);

            // Assert
            Assert.NotEqual(OS_PRODUCT_TYPE.PRODUCT_UNDEFINED, product);
            _ = Assert.Throws<Win32Exception>(static () => NativeMethods.GetProductInfo(0, 0, 0, 0, out _));
        }

        /// <summary>
        /// Verifies that a product code belonging to nothing is reported as unknown rather than raised.
        /// This wrapper passes the result straight through because "not installed" is an answer, not a
        /// failure, and a caller asking whether something is installed needs to be told no.
        /// </summary>
        [Fact]
        public void MsiQueryProductState_ReportsAnUnknownProductWithoutRaising()
        {
            // Arrange
            Guid nothing = Guid.Empty;

            // Act & Assert
            Assert.Equal(Windows.Win32.System.ApplicationInstallationAndServicing.INSTALLSTATE.INSTALLSTATE_UNKNOWN, NativeMethods.MsiQueryProductState(nothing));
        }

        /// <summary>
        /// Verifies that a policy class the wrapper has no buffer size for is refused before the call is
        /// made. The size cannot be recovered from the call itself, so an unlisted class would otherwise
        /// produce a handle describing the wrong length of memory.
        /// </summary>
        /// <param name="informationClass">The class expected to be refused, as its underlying value since the
        /// enumeration is not visible outside the assembly it belongs to.</param>
        [Theory]
        [InlineData((int)POLICY_INFORMATION_CLASS.PolicyLocalAccountDomainInformation)]
        [InlineData((int)POLICY_INFORMATION_CLASS.PolicyMachineAccountInformation)]
        public void LsaQueryInformationPolicy_RefusesAClassWithNoKnownSize(int informationClass)
        {
            // Arrange
            using LsaCloseSafeHandle policy = new(new IntPtr(1), ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.LsaQueryInformationPolicy(policy, (POLICY_INFORMATION_CLASS)informationClass, out _));
        }

        /// <summary>
        /// Verifies that full control of the service database is refused without elevation, which is the
        /// access denial the wrapper has to translate rather than return.
        /// </summary>
        [Fact(Skip = "Requires an unelevated caller.", SkipWhen = nameof(IsElevated))]
        public void OpenSCManager_IsRefusedWithoutElevation()
        {
            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(static () => { using CloseServiceHandleSafeHandle refused = NativeMethods.OpenSCManager(SC_MANAGER_ACCESS.SC_MANAGER_ALL_ACCESS); });
        }

        /// <summary>
        /// Verifies that full control of the service database is granted with elevation, so the refusal
        /// above is attributable to the caller's rights rather than to the wrapper.
        /// </summary>
        [Fact(Skip = "Requires an elevated caller.", SkipUnless = nameof(IsElevated))]
        public void OpenSCManager_IsGrantedWithElevation()
        {
            // Act
            using CloseServiceHandleSafeHandle manager = NativeMethods.OpenSCManager(SC_MANAGER_ACCESS.SC_MANAGER_ALL_ACCESS);

            // Assert
            Assert.False(manager.IsInvalid);
        }

        /// <summary>
        /// Verifies that the local security authority opens for reading and answers a query about the
        /// machine's own role. This is the one path that produces a real memory handle from the authority,
        /// so it covers the length the wrapper attaches to that handle as well as the query. Reading the
        /// local policy needs no elevation, so this runs for every caller.
        /// </summary>
        [Fact]
        public void LsaQueryInformationPolicy_ReportsTheMachineRole()
        {
            // Act
            _ = NativeMethods.LsaOpenPolicy(default, LSA_POLICY_ACCESS.POLICY_VIEW_LOCAL_INFORMATION, out LsaCloseSafeHandle policy);

            using (policy)
            {
                Assert.False(policy.IsInvalid);
                _ = NativeMethods.LsaQueryInformationPolicy(policy, POLICY_INFORMATION_CLASS.PolicyLsaServerRoleInformation, out SafeLsaFreeMemoryHandle buffer);

                using (buffer)
                {
                    // Assert: the block holds a single role value, which is a backup or a primary
                    Assert.False(buffer.IsInvalid);
                    Assert.Equal(sizeof(uint), buffer.Length);
                    Assert.True(buffer.AsReadOnlySpan<uint>()[0] is 2 or 3);
                }
            }
        }

        /// <summary>
        /// Verifies that a process handle without the right to end the process is refused with the access
        /// denial the wrapper has to translate, tried on the one process it is safe to try it on.
        /// </summary>
        [Fact]
        public void TerminateProcess_RaisesAFailureForAHandleWithoutTheRight()
        {
            // Arrange
            using SafeProcessHandle limited = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.TerminateProcess(limited, 1));
        }

        /// <summary>
        /// Verifies that ending the process of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void TerminateProcess_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.TerminateProcess(invalid, 1));
        }

        /// <summary>
        /// Verifies that a task dialog without an icon is refused before anything is shown.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void TaskDialog_RefusesANullIcon()
        {
            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(static () => NativeMethods.TaskDialog(nameof(TaskDialog_RefusesANullIcon), nameof(NativeMethodsTests), "content", TASKDIALOG_COMMON_BUTTON_FLAGS.TDCBF_OK_BUTTON, null!));
        }

        /// <summary>
        /// Verifies that stopping the debugging of a process this thread is not debugging is raised as a failure,
        /// tried on this process, which nothing here debugs.
        /// </summary>
        [Fact]
        public void DebugActiveProcessStop_RaisesAFailureForAProcessNotBeingDebugged()
        {
            // Act
            UnauthorizedAccessException refused = Assert.Throws<UnauthorizedAccessException>(static () => NativeMethods.DebugActiveProcessStop(PInvoke.GetCurrentProcessId()));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_ACCESS_DENIED, Assert.IsType<Win32Exception>(refused.InnerException).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that attaching to process ID zero is refused before the call.
        /// </summary>
        [Fact]
        public void AttachConsole_RefusesProcessIdZero()
        {
            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => NativeMethods.AttachConsole(0));
        }

        /// <summary>
        /// Verifies that attaching this process to its own console is raised as a failure.
        /// </summary>
        /// <remarks>Windows refuses it whether or not this process has a console.</remarks>
        [Fact]
        public void AttachConsole_RaisesAFailureForThisProcessItself()
        {
            // Act & Assert
            _ = Assert.ThrowsAny<Exception>(static () => NativeMethods.AttachConsole(PInvoke.GetCurrentProcessId()));
        }

        /// <summary>
        /// Verifies that a process handle without the right to resume the process is refused with the access
        /// denial the wrapper has to translate, which is also what keeps the call from touching this process.
        /// </summary>
        [Fact]
        public void NtResumeProcess_RaisesAFailureForAHandleWithoutTheRight()
        {
            // Arrange
            using SafeProcessHandle limited = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.NtResumeProcess(limited));
        }

        /// <summary>
        /// Verifies that resuming the process of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void NtResumeProcess_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.NtResumeProcess(invalid));
        }

        /// <summary>
        /// Verifies that a region of this process's memory is flushed.
        /// </summary>
        /// <remarks>No failure is tested, as Windows on x64 reports success even for a handle that names no process.</remarks>
        [Fact]
        public void FlushInstructionCache_FlushesARegionOfThisProcess()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using SafeVirtualAllocHandle code = SafeVirtualAllocHandle.Alloc(16, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);

            // Act & Assert
            Assert.True(NativeMethods.FlushInstructionCache(process, code, 16));
        }

        /// <summary>
        /// Verifies that flushing memory a closed handle held is refused before the call is made.
        /// </summary>
        [Fact]
        public void FlushInstructionCache_RefusesAClosedBuffer()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            SafeVirtualAllocHandle code = SafeVirtualAllocHandle.Alloc(16, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);
            code.Dispose();

            // Act & Assert
            _ = Assert.Throws<ObjectDisposedException>(() => NativeMethods.FlushInstructionCache(process, code, 16));
        }

        /// <summary>
        /// Verifies that creating a thread in the process of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void NtCreateThreadEx_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            using SafeVirtualAllocHandle startRoutine = SafeVirtualAllocHandle.Alloc(1, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_READWRITE);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.NtCreateThreadEx(out _, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, invalid, startRoutine));
        }

        /// <summary>
        /// Verifies that a maximum stack size of 2 GiB or more reaches Windows whole. Declared 32 bits wide, it reached
        /// Windows from .NET Framework sign-extended, which Windows refused.
        /// </summary>
        [Fact]
        public void NtCreateThreadEx_PassesALargeStackSizeWhole()
        {
            // Arrange: a start routine that only returns
            Assert.SkipUnless(RuntimeInformation.ProcessArchitecture is Architecture.X64, "Requires an x64 process, as the start routine is a single x64 instruction.");
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using SafeVirtualAllocHandle startRoutine = SafeVirtualAllocHandle.Alloc(1, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);
            _ = startRoutine.WriteByte(0xC3);

            // Act: 2 GiB, only reserved by Windows
            _ = NativeMethods.NtCreateThreadEx(out SafeWaitHandle thread, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, process, startRoutine, CreateFlags: THREAD_CREATE_FLAGS.THREAD_CREATE_FLAGS_SKIP_THREAD_ATTACH, MaximumStackSize: 0x8000_0000);

            // Assert: the thread ran and returned
            using (thread)
            {
                Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(thread, 30_000));
            }
        }

        /// <summary>
        /// Verifies that a maximum stack size beyond 4 GiB reaches Windows whole, as the stack Windows reserves shows.
        /// Cut to its low 32 bits, the size asked for here would reserve 1 MiB.
        /// </summary>
        [Fact]
        public void NtCreateThreadEx_PassesAStackSizeBeyond4GiBWhole()
        {
            // Arrange: a start routine that only returns, and a size whose low 32 bits alone are 1 MiB
            Assert.SkipUnless(RuntimeInformation.ProcessArchitecture is Architecture.X64, "Requires an x64 process, as the start routine is a single x64 instruction.");
            [DllImport("ntdll.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern unsafe int NtQueryInformationThread(SafeWaitHandle ThreadHandle, int ThreadInformationClass, nint* ThreadInformation, uint ThreadInformationLength, uint* ReturnLength);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern unsafe nuint VirtualQuery(void* lpAddress, nint* lpBuffer, nuint dwLength);
            const int ThreadBasicInformation = 0;
            const ulong Size = 0x1_0010_0000;
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using SafeVirtualAllocHandle startRoutine = SafeVirtualAllocHandle.Alloc(1, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);
            _ = startRoutine.WriteByte(0xC3);

            // Act: suspended, leaving its stack there to measure
            _ = NativeMethods.NtCreateThreadEx(out SafeWaitHandle thread, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, process, startRoutine, CreateFlags: THREAD_CREATE_FLAGS.THREAD_CREATE_FLAGS_CREATE_SUSPENDED, MaximumStackSize: new UIntPtr(Size));
            ulong reserved;
            WAIT_EVENT exited;
            using (thread)
            {
                try
                {
                    unsafe
                    {
                        // Both structures are six pointers wide on x64, with the TEB's address and the allocation base second.
                        // The stack base is second in the NT_TIB that opens the TEB.
                        nint* basic = stackalloc nint[6];
                        nint* region = stackalloc nint[6];
                        Assert.Equal(0, NtQueryInformationThread(thread, ThreadBasicInformation, basic, 6 * (uint)sizeof(nint), ReturnLength: null));
                        nint stackBase = ((nint*)basic[1])[1];
                        Assert.NotEqual(0u, VirtualQuery((void*)(stackBase - 1), region, 6 * (nuint)sizeof(nint)));
                        reserved = (ulong)(stackBase - region[1]);
                    }
                }
                finally
                {
                    _ = NativeMethods.ResumeThread(thread);
                }
                exited = NativeMethods.WaitForSingleObject(thread, 30_000);
            }

            // Assert: the reservation up to the stack base is the size asked for
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, exited);
            Assert.Equal(Size, reserved);
        }

        /// <summary>
        /// Verifies that a process handle without the right to create threads in it is refused with the access denial the
        /// wrapper has to translate, which is also what keeps the call from starting a thread in this process.
        /// </summary>
        [Fact]
        public void NtCreateThreadEx_RaisesAFailureForAHandleWithoutTheRight()
        {
            // Arrange: a start routine the refused call never runs
            using SafeProcessHandle limited = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());
            using SafeVirtualAllocHandle startRoutine = SafeVirtualAllocHandle.Alloc(1, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_READWRITE);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.NtCreateThreadEx(out _, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, limited, startRoutine));
        }

        /// <summary>
        /// Verifies that a thread started at an exported function runs it with the argument given, and ends with what it
        /// returns.
        /// </summary>
        [Fact]
        public void NtCreateThreadEx_StartsAThreadAtAnExportedFunction()
        {
            // Arrange: GetFileType as a thread routine, asked about a file on disk
            string directory = CreateScratchDirectory();
            try
            {
                string path = Path.Join(directory, "file.txt");
                File.WriteAllText(path, "contents");
                using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using FreeLibrarySafeHandle kernel32 = NativeMethods.LoadLibraryEx("kernel32.dll");
                FARPROC getFileType = NativeMethods.GetProcAddress(kernel32, "GetFileType");
                using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

                // Act
                _ = NativeMethods.NtCreateThreadEx(out SafeWaitHandle thread, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, process, getFileType, file.SafeFileHandle.DangerousGetHandle(), THREAD_CREATE_FLAGS.THREAD_CREATE_FLAGS_SKIP_THREAD_ATTACH);
                uint exitCode;
                using (thread)
                {
                    Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(thread, 30_000));
                    _ = NativeMethods.GetExitCodeThread(thread, out exitCode);
                }

                // Assert
                Assert.Equal((uint)FILE_TYPE.FILE_TYPE_DISK, exitCode);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a thread is refused a start routine that is null.
        /// </summary>
        [Fact]
        public void NtCreateThreadEx_RefusesANullStartRoutine()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => NativeMethods.NtCreateThreadEx(out _, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, process, default(FARPROC)));
        }

        /// <summary>
        /// Verifies that starting a thread at an exported function is refused for a process handle without the right to
        /// create threads in it, with the access denial the wrapper has to translate.
        /// </summary>
        [Fact]
        public void NtCreateThreadEx_RaisesAFailureStartingAnExportedFunctionWithoutTheRight()
        {
            // Arrange: a function the refused call never runs
            using SafeProcessHandle limited = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, PInvoke.GetCurrentProcessId());
            using FreeLibrarySafeHandle kernel32 = NativeMethods.LoadLibraryEx("kernel32.dll");
            FARPROC getFileType = NativeMethods.GetProcAddress(kernel32, "GetFileType");

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.NtCreateThreadEx(out _, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, limited, getFileType));
        }

        /// <summary>
        /// Verifies that a handle to something other than a thread is raised as the failure Windows reports, rather than
        /// handed back as a status for the caller to overlook.
        /// </summary>
        [Fact]
        public void NtTerminateThread_RaisesAFailureForAHandleThatIsNotAThread()
        {
            // Arrange: an event the call refuses without ending anything
            using EventWaitHandle notAThread = new(initialState: false, EventResetMode.ManualReset);

            // Act & Assert
            _ = Assert.Throws<Win32Exception>(() => NativeMethods.NtTerminateThread(notAThread.SafeWaitHandle, NTSTATUS.STATUS_SUCCESS));
        }

        /// <summary>
        /// Verifies that ending the thread of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void NtTerminateThread_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeWaitHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.NtTerminateThread(invalid, NTSTATUS.STATUS_SUCCESS));
        }

        /// <summary>
        /// Verifies that a process is created from its command line alone, with Windows finding the program a bare name gives.
        /// </summary>
        [Fact]
        public void CreateProcess_FindsTheProgramFromTheCommandLineWhenGivenNoApplicationName()
        {
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int TerminateProcess(SafeProcessHandle hProcess, uint uExitCode);

            // Arrange: a bare-named command prompt exiting at once with its own code
            Span<char> commandLine = "cmd /d /c exit 23\0".ToCharArray();
            STARTUPINFOW startupInfo = new() { cb = (uint)Unsafe.SizeOf<STARTUPINFOW>() };

            // Act
            _ = NativeMethods.CreateProcess(lpApplicationName: null, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW, lpEnvironment: null, lpCurrentDirectory: null, in startupInfo, out PROCESS_INFORMATION processInformation);
            using SafeProcessHandle process = new(processInformation.hProcess, ownsHandle: true);
            using SafeWaitHandle thread = new(processInformation.hThread, ownsHandle: true);

            // Assert: one still running when the wait runs out is ended
            WAIT_EVENT waited = NativeMethods.WaitForSingleObject(process, 30_000);
            if (waited is not WAIT_EVENT.WAIT_OBJECT_0)
            {
                _ = TerminateProcess(process, 1);
            }
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, waited);
            _ = NativeMethods.GetExitCodeProcess(process, out uint exitCode);
            Assert.Equal(23u, exitCode);
        }

        /// <summary>
        /// Verifies that assigning through an invalid handle is refused as a bad argument, whichever of the two it is.
        /// </summary>
        [Fact]
        public void AssignProcessToJobObject_RefusesAnInvalidHandle()
        {
            // Arrange: each handle made invalid in turn, the other being a new job or this process
            using SafeFileHandle job = NativeMethods.CreateJobObject();
            using SafeFileHandle invalidJob = new(IntPtr.Zero, ownsHandle: false);
            using SafeProcessHandle invalidProcess = new(IntPtr.Zero, ownsHandle: false);
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.AssignProcessToJobObject(invalidJob, process));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.AssignProcessToJobObject(job, invalidProcess));
        }

        /// <summary>
        /// Verifies that asking whether the process of an invalid handle is in a job is refused as a bad argument.
        /// </summary>
        [Fact]
        public void IsProcessInJob_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.IsProcessInJob(invalid, out _));
        }

        /// <summary>
        /// Verifies that an address becomes a pointer bit for bit, a negative one included, rather than overflowing.
        /// </summary>
        /// <remarks>An x86 address above 2 GB is a negative native integer, as -1 is on any architecture.</remarks>
        [Fact]
        public unsafe void ToPointer_KeepsTheBitsOfANegativeAddress()
        {
            // Act
            void* pointer = NativeMethods.ToPointer(-1);

            // Assert
            Assert.Equal(~(nuint)0, (nuint)pointer);
        }

        /// <summary>
        /// Verifies that a pointer becomes an address bit for bit, the highest one included, rather than overflowing.
        /// </summary>
        /// <remarks>An x86 pointer above 2 GB is too big for a native integer.</remarks>
        [Fact]
        public unsafe void ToAddress_KeepsTheBitsOfAHighPointer()
        {
            // Act
            nint address = NativeMethods.ToAddress((void*)~(nuint)0);

            // Assert
            Assert.Equal(-1, address);
        }

        /// <summary>
        /// Verifies that a negative arguments address reaches the API rather than overflowing.
        /// </summary>
        /// <remarks>An x86 address above 2 GB is a negative native integer.</remarks>
        [Fact]
        public void FormatMessage_PassesANegativeArgumentsAddressThrough()
        {
            // Arrange: a system message with no inserts to read
            Span<char> buffer = stackalloc char[512];
            const Windows.Win32.System.Diagnostics.Debug.FORMAT_MESSAGE_OPTIONS flags = Windows.Win32.System.Diagnostics.Debug.FORMAT_MESSAGE_OPTIONS.FORMAT_MESSAGE_FROM_SYSTEM | Windows.Win32.System.Diagnostics.Debug.FORMAT_MESSAGE_OPTIONS.FORMAT_MESSAGE_IGNORE_INSERTS;

            // Act
            uint length = NativeMethods.FormatMessage(flags, lpSource: null, (uint)WIN32_ERROR.ERROR_ACCESS_DENIED, buffer, Arguments: -1);

            // Assert
            Assert.NotEqual(0u, length);
        }

        /// <summary>
        /// Verifies that asking whether a process is in an invalid job is refused as a bad argument, rather than taken as asking
        /// about any job.
        /// </summary>
        /// <remarks>Reached through the full signature the wrapper keeps private, as its only caller names no job.</remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The full signature is deliberately private, so the test reaches it by reflection rather than widening it.")]
        [Fact]
        public void IsProcessInJob_RefusesAnInvalidJob()
        {
            // Arrange
            MethodInfo? isProcessInJob = typeof(NativeMethods).GetMethod(nameof(NativeMethods.IsProcessInJob), BindingFlags.Static | BindingFlags.NonPublic, binder: null, [typeof(SafeProcessHandle), typeof(SafeFileHandle), typeof(BOOL).MakeByRefType()], modifiers: null);
            Assert.NotNull(isProcessInJob);
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            using SafeFileHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            TargetInvocationException thrown = Assert.Throws<TargetInvocationException>(() => isProcessInJob.Invoke(null, [process, invalid, null]));
            _ = Assert.IsType<ArgumentOutOfRangeException>(thrown.InnerException);
        }

        /// <summary>
        /// Verifies that joining an invalid completion port is refused as a bad argument, rather than taken as making a new one.
        /// </summary>
        /// <remarks>Reached through the full signature the wrapper keeps private, as its only caller always makes a new port.</remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The full signature is deliberately private, so the test reaches it by reflection rather than widening it.")]
        [Fact]
        public void CreateIoCompletionPort_RefusesAnInvalidExistingPort()
        {
            // Arrange
            MethodInfo? createIoCompletionPort = typeof(NativeMethods).GetMethod(nameof(NativeMethods.CreateIoCompletionPort), BindingFlags.Static | BindingFlags.NonPublic, binder: null, [typeof(SafeFileHandle), typeof(SafeFileHandle), typeof(nuint), typeof(uint)], modifiers: null);
            Assert.NotNull(createIoCompletionPort);
            using SafeFileHandle noFile = new(new IntPtr(-1), ownsHandle: false);
            using SafeFileHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            TargetInvocationException thrown = Assert.Throws<TargetInvocationException>(() => createIoCompletionPort.Invoke(null, [noFile, invalid, (nuint)0, 0u]));
            _ = Assert.IsType<ArgumentOutOfRangeException>(thrown.InnerException);
        }

        /// <summary>
        /// Verifies that dequeuing from an invalid completion port is refused as a bad argument.
        /// </summary>
        [Fact]
        public void GetQueuedCompletionStatus_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeFileHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.GetQueuedCompletionStatus(invalid, out _, out _, out _, 0));
        }

        /// <summary>
        /// Verifies that a posted packet's overlapped value comes back as given, and as zero when none is given.
        /// </summary>
        [Fact]
        public void PostQueuedCompletionStatus_HandsBackTheOverlappedValueAsGiven()
        {
            // Arrange
            using SafeFileHandle port = NativeMethods.CreateIoCompletionPort(1);

            // Act
            _ = NativeMethods.PostQueuedCompletionStatus(port, 1, 2);
            _ = NativeMethods.GetQueuedCompletionStatus(port, out uint firstCode, out nuint firstKey, out nuint firstOverlapped, 0);
            _ = NativeMethods.PostQueuedCompletionStatus(port, 3, 4, 0x1234);
            _ = NativeMethods.GetQueuedCompletionStatus(port, out uint secondCode, out nuint secondKey, out nuint secondOverlapped, 0);

            // Assert
            Assert.Equal((1u, (nuint)2, (nuint)0), (firstCode, firstKey, firstOverlapped));
            Assert.Equal((3u, (nuint)4, (nuint)0x1234), (secondCode, secondKey, secondOverlapped));
        }

        /// <summary>
        /// Verifies that the image of the running process is sized and then read with the two-call pattern, the sizing
        /// call's length mismatch coming back as a result because it says it is sizing, and that the name read is the
        /// native path the process reports through another API.
        /// </summary>
        [Fact]
        public void NtQuerySystemInformation_SizesAndReadsTheImageNameOfThisProcess()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            char[] expected = new char[1024];
            _ = NativeMethods.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_NATIVE, expected, out uint expectedLength);
            byte[] buffer = new byte[Unsafe.SizeOf<SYSTEM_PROCESS_ID_INFORMATION>()];
            ref SYSTEM_PROCESS_ID_INFORMATION info = ref Unsafe.As<byte, SYSTEM_PROCESS_ID_INFORMATION>(ref buffer[0]);
            info.ProcessId = (nint)PInvoke.GetCurrentProcessId();

            // Act: size, then read into exactly the size that came back
            NTSTATUS sized = NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessIdInformation, buffer, out _, retrievingLength: true);
            ushort size = info.ImageName.MaximumLength;
            char[] name = new char[size / sizeof(char)];
            NTSTATUS read;
            string imageName;
            unsafe
            {
                fixed (char* pName = name)
                {
                    info.ImageName = new() { Length = 0, MaximumLength = size, Buffer = pName };
                    read = NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessIdInformation, buffer, out _);
                    imageName = new string(pName, 0, info.ImageName.Length / sizeof(char));
                }
            }

            // Assert
            Assert.Equal(NTSTATUS.STATUS_INFO_LENGTH_MISMATCH, sized);
            Assert.Equal(NTSTATUS.STATUS_SUCCESS, read);
            Assert.Equal(new string(expected, 0, (int)expectedLength), imageName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a name buffer too small for the image is raised as the length mismatch when the caller did not
        /// say it was sizing, rather than handed back for the caller to read an empty name from.
        /// </summary>
        [Fact]
        public void NtQuerySystemInformation_RaisesALengthMismatchOutsideASizingCall()
        {
            // Arrange: room for the structure, but not for the name it points at
            byte[] buffer = new byte[Unsafe.SizeOf<SYSTEM_PROCESS_ID_INFORMATION>()];
            ref SYSTEM_PROCESS_ID_INFORMATION info = ref Unsafe.As<byte, SYSTEM_PROCESS_ID_INFORMATION>(ref buffer[0]);
            info.ProcessId = (nint)PInvoke.GetCurrentProcessId();
            char[] name = new char[1];
            Win32Exception thrown;
            unsafe
            {
                fixed (char* pName = name)
                {
                    info.ImageName = new() { Length = 0, MaximumLength = sizeof(char), Buffer = pName };

                    // Act
                    thrown = Assert.Throws<Win32Exception>(() => NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessIdInformation, buffer, out _));
                }
            }

            // Assert
            Assert.Equal(NTSTATUS.STATUS_INFO_LENGTH_MISMATCH, Assert.IsType<NtStatusException>(thrown.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that a pinned buffer that is missing or has been disposed of is refused as a bad argument before the
        /// call, as the other overloads refuse theirs.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void NtQuerySystemInformation_RefusesAPinnedBufferThatIsMissingOrDisposed()
        {
            // Arrange
            SafePinnedGCHandle disposed = SafePinnedGCHandle.Alloc(new byte[64]);
            disposed.Dispose();

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(static () => NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessInformation, (SafePinnedGCHandle)null!, out _));
            _ = Assert.Throws<ObjectDisposedException>(() => NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessInformation, disposed, out _));
        }

        /// <summary>
        /// Verifies that the object types are sized and then read with the two-call pattern, the sizing call's length
        /// mismatch coming back as a result because it says it is sizing.
        /// </summary>
        [Fact]
        public void NtQueryObject_SizesAndReadsTheObjectTypes()
        {
            // Act: size with room for the header alone, then read into the size that came back
            byte[] header = new byte[Unsafe.SizeOf<OBJECT_TYPES_INFORMATION>()];
            NTSTATUS sized = NativeMethods.NtQueryObject(Handle: null, OBJECT_INFORMATION_CLASS.ObjectTypesInformation, header, out uint length, retrievingLength: true);
            byte[] types = new byte[length];
            NTSTATUS read = NativeMethods.NtQueryObject(Handle: null, OBJECT_INFORMATION_CLASS.ObjectTypesInformation, types, out _);

            // Assert
            Assert.Equal(NTSTATUS.STATUS_INFO_LENGTH_MISMATCH, sized);
            Assert.Equal(NTSTATUS.STATUS_SUCCESS, read);
            Assert.True(length > header.Length);
            Assert.True(Unsafe.As<byte, OBJECT_TYPES_INFORMATION>(ref types[0]).NumberOfTypes > 0);
        }

        /// <summary>
        /// Verifies that a buffer with room for the header alone is raised as the length mismatch when the caller did not
        /// say it was sizing, rather than handed back for the caller to read a header with nothing after it.
        /// </summary>
        [Fact]
        public void NtQueryObject_RaisesALengthMismatchOutsideASizingCall()
        {
            // Arrange
            byte[] header = new byte[Unsafe.SizeOf<OBJECT_TYPES_INFORMATION>()];

            // Act
            Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.NtQueryObject(Handle: null, OBJECT_INFORMATION_CLASS.ObjectTypesInformation, header, out _));

            // Assert
            Assert.Equal(NTSTATUS.STATUS_INFO_LENGTH_MISMATCH, Assert.IsType<NtStatusException>(thrown.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that a process query the kernel answers without writing a return length still comes back as the success it was.
        /// </summary>
        /// <remarks>The handle-checking mode is one of several flags the kernel answers with the value alone.</remarks>
        [Fact]
        public void NtQueryInformationProcess_ReturnsASuccessThatWritesNoLength()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            Span<byte> mode = stackalloc byte[sizeof(uint)];

            // Act & Assert
            Assert.Equal(NTSTATUS.STATUS_SUCCESS, NativeMethods.NtQueryInformationProcess(process, PROCESSINFOCLASS.ProcessHandleCheckingMode, mode, out _));
        }

        /// <summary>
        /// Verifies that an empty buffer is a sizing call, which comes back as the length mismatch along with the size to
        /// allocate, rather than being raised.
        /// </summary>
        [Fact]
        public void NtQueryInformationProcess_ReturnsALengthMismatchForASizingCall()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();

            // Act
            NTSTATUS status = NativeMethods.NtQueryInformationProcess(process, PROCESSINFOCLASS.ProcessCommandLineInformation, [], out uint returnLength);

            // Assert
            Assert.Equal(NTSTATUS.STATUS_INFO_LENGTH_MISMATCH, status);
            Assert.True(returnLength > 0);
        }

        /// <summary>
        /// Verifies that a buffer too small for the information is raised as the length mismatch, as only an empty one
        /// asks for the size.
        /// </summary>
        [Fact]
        public void NtQueryInformationProcess_RaisesALengthMismatchForABufferTooSmall()
        {
            // Arrange
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            byte[] buffer = new byte[1];

            // Act
            Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.NtQueryInformationProcess(process, PROCESSINFOCLASS.ProcessCommandLineInformation, buffer, out _));

            // Assert
            Assert.Equal(NTSTATUS.STATUS_INFO_LENGTH_MISMATCH, Assert.IsType<NtStatusException>(thrown.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that querying the process of an invalid handle is refused as a bad argument.
        /// </summary>
        [Fact]
        public void NtQueryInformationProcess_RefusesAnInvalidHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            byte[] buffer = new byte[64];

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.NtQueryInformationProcess(invalid, PROCESSINFOCLASS.ProcessBasicInformation, buffer, out _));
        }

        /// <summary>
        /// Verifies that a thread which has never debugged anything records no debug object, that one set on it is
        /// what is read back, and that clearing it leaves nothing, since only the thread's own record changes.
        /// </summary>
        [Fact]
        public void DbgUiSetThreadDebugObject_IsReadBackByDbgUiGetThreadDebugObjectUntilCleared()
        {
            // Arrange: a fresh thread, so nothing else can have touched its record, and a value nothing will ever use
            HANDLE before = default, set = default, cleared = default;
            Thread thread = new(() =>
            {
                before = NativeMethods.DbgUiGetThreadDebugObject();
                NativeMethods.DbgUiSetThreadDebugObject((HANDLE)(nint)0x1234);
                set = NativeMethods.DbgUiGetThreadDebugObject();
                NativeMethods.DbgUiSetThreadDebugObject(HANDLE.Null);
                cleared = NativeMethods.DbgUiGetThreadDebugObject();
            })
            {
                IsBackground = true,
            };

            // Act
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The thread was still running after thirty seconds.");

            // Assert
            Assert.True(before.IsNull);
            Assert.Equal(0x1234, (nint)set);
            Assert.True(cleared.IsNull);
        }

        /// <summary>
        /// Verifies that the shell's refusal to find a file is raised as the matching error, and that the
        /// wrapper stamps the structure size, which the shell rejects the call without.
        /// </summary>
        [Fact]
        public void ShellExecuteEx_RaisesAFailureForAMissingFileAndStampsTheSize()
        {
            // Arrange
            SHELLEXECUTEINFOW info = new() { fMask = SEE_MASK_FLAGS.SEE_MASK_FLAG_NO_UI };
            unsafe
            {
                fixed (char* file = Path.Join(AppContext.BaseDirectory, "a-file-that-does-not-exist.exe"))
                {
                    info.lpFile = file;

                    // Act & Assert
                    _ = Assert.Throws<FileNotFoundException>(() => NativeMethods.ShellExecuteEx(ref info));
                }
            }
            Assert.Equal((uint)Unsafe.SizeOf<SHELLEXECUTEINFOW>(), info.cbSize);
        }

        /// <summary>
        /// Verifies that an association string is sized with the two-call pattern and then copied, and that
        /// a string that does not exist is reported through the result rather than raised, since a launch
        /// asks that question routinely.
        /// </summary>
        [Fact]
        public void AssocQueryString_SizesAndCopiesAStringAndReportsAMissingAssociation()
        {
            // Act: an executable's open command is the same on every installation, and it has no DDE command
            HRESULT sized = NativeMethods.AssocQueryString(ASSOCF.ASSOCF_NONE, ASSOCSTR.ASSOCSTR_COMMAND, ".exe", "open", default, out uint length);
            char[] buffer = new char[length];
            HRESULT copied = NativeMethods.AssocQueryString(ASSOCF.ASSOCF_NONE, ASSOCSTR.ASSOCSTR_COMMAND, ".exe", "open", buffer, out _);
            HRESULT missing = NativeMethods.AssocQueryString(ASSOCF.ASSOCF_NONE, ASSOCSTR.ASSOCSTR_DDECOMMAND, ".exe", "open", default, out _);

            // Assert
            Assert.Equal(HRESULT.S_FALSE, sized);
            Assert.Equal(HRESULT.S_OK, copied);
            Assert.Equal("\"%1\" %*", new string(buffer).TrimEnd('\0'));
            Assert.Equal(PInvoke.HRESULT_FROM_WIN32(WIN32_ERROR.ERROR_NO_ASSOCIATION), missing);
        }

        /// <summary>
        /// Verifies that a variable is expanded from the environment block given, sized with a first call whose answer that
        /// the buffer is too small is handed back rather than raised, then copied with a second.
        /// </summary>
        [Fact]
        public void RtlExpandEnvironmentStrings_U_SizesAndExpandsAVariableFromTheBlock()
        {
            // Arrange: this process's user, whose block inherits this process's environment
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE, out SafeAccessTokenHandle token);

            // Act: size, then expand into exactly the size that came back
            NTSTATUS sized;
            NTSTATUS expanded;
            string result;
            using (token)
            {
                _ = NativeMethods.CreateEnvironmentBlock(out SafeEnvironmentBlockHandle environment, token, bInherit: true);
                using (environment)
                {
                    unsafe
                    {
                        fixed (char* pSource = @"%SystemRoot%\System32")
                        {
                            UNICODE_STRING source = default;
                            UNICODE_STRING destination = default;
                            PInvoke.RtlInitUnicodeString(&source, pSource);
                            sized = NativeMethods.RtlExpandEnvironmentStrings_U(environment, in source, ref destination, out uint requiredBytes);
                            fixed (char* pDestination = new char[requiredBytes / sizeof(char)])
                            {
                                destination = new() { Buffer = pDestination, Length = 0, MaximumLength = (ushort)requiredBytes };
                                expanded = NativeMethods.RtlExpandEnvironmentStrings_U(environment, in source, ref destination, out _);
                                result = destination.ToManagedString();
                            }
                        }
                    }
                }
            }

            // Assert
            Assert.Equal(NTSTATUS.STATUS_BUFFER_TOO_SMALL, sized);
            Assert.Equal(NTSTATUS.STATUS_SUCCESS, expanded);
            Assert.Equal(Environment.SystemDirectory, result, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a buffer too small to expand into is raised when it isn't empty.
        /// </summary>
        /// <remarks>Only an empty buffer asks the size, so one with room for a character gets the failure.</remarks>
        [Fact]
        public void RtlExpandEnvironmentStrings_U_RaisesABufferTooSmallThatIsNotEmpty()
        {
            // Arrange: this process's user, whose block inherits this process's environment
            using SafeProcessHandle process = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE, out SafeAccessTokenHandle token);

            // Act: expand into room for one character
            Win32Exception thrown;
            using (token)
            {
                _ = NativeMethods.CreateEnvironmentBlock(out SafeEnvironmentBlockHandle environment, token, bInherit: true);
                using (environment)
                {
                    unsafe
                    {
                        fixed (char* pSource = @"%SystemRoot%\System32")
                        {
                            fixed (char* pDestination = new char[1])
                            {
                                UNICODE_STRING initialized = default;
                                PInvoke.RtlInitUnicodeString(&initialized, pSource);
                                UNICODE_STRING source = initialized;
                                UNICODE_STRING destination = new() { Buffer = pDestination, Length = 0, MaximumLength = sizeof(char) };
                                thrown = Assert.Throws<Win32Exception>(() => NativeMethods.RtlExpandEnvironmentStrings_U(environment, in source, ref destination, out _));
                            }
                        }
                    }
                }
            }

            // Assert
            Assert.Equal(NTSTATUS.STATUS_BUFFER_TOO_SMALL, Assert.IsType<NtStatusException>(thrown.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that disposing a window's system menu handle leaves the menu with the window, which owns it.
        /// A destroyed system menu stays dead, because the window keeps handing back the same handle.
        /// </summary>
        [Fact]
        public void GetSystemMenu_LeavesTheMenuWithItsWindow()
        {
            // Arrange: a hidden captioned window of the test's own, with a system menu
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int IsMenu(IntPtr hMenu);
            const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
            IntPtr window = CreateWindowExW(0, "STATIC", nameof(GetSystemMenu_LeavesTheMenuWithItsWindow), WS_OVERLAPPEDWINDOW, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            try
            {
                // Act
                IntPtr menu;
                using (DestroyMenuSafeHandle handle = NativeMethods.GetSystemMenu((HWND)window, bRevert: false))
                {
                    menu = handle.DangerousGetHandle();
                }

                // Assert
                Assert.True(IsMenu(menu) is not 0);
            }
            finally
            {
                _ = DestroyWindow(window);
            }
        }

        /// <summary>
        /// Verifies that an invalid menu handle is refused as a bad argument before the call, rather than reported as a
        /// menu item that does not exist, which is how Windows answers it.
        /// </summary>
        [Fact]
        public void EnableMenuItem_RefusesAnInvalidHandle()
        {
            // Arrange
            using DestroyMenuSafeHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => NativeMethods.EnableMenuItem(invalid, WM_SYSCOMMAND.SC_CLOSE, MENU_ITEM_FLAGS.MF_GRAYED));
        }

        /// <summary>
        /// Verifies that a window with no text is reported as such rather than raised, even when an earlier call left an
        /// error behind. The API answers no text and a failure alike, so the wrapper has to tell them apart by the error
        /// it clears beforehand.
        /// </summary>
        [Fact]
        public void GetWindowText_ReportsAWindowWithNoTextWithoutRaising()
        {
            // Arrange: a hidden window of the test's own, with no text
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            IntPtr window = CreateWindowExW(0, "STATIC", string.Empty, WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            try
            {
                char[] buffer = new char[256];

                // Act
                PInvoke.SetLastError(WIN32_ERROR.ERROR_ACCESS_DENIED);
                int length = NativeMethods.GetWindowText((HWND)window, buffer);

                // Assert
                Assert.Equal(0, length);
            }
            finally
            {
                _ = DestroyWindow(window);
            }
        }

        /// <summary>
        /// Verifies that a handle that names no window is raised as the matching Windows error, rather than read as a
        /// window with no text.
        /// </summary>
        [Fact]
        public void GetWindowText_RaisesAFailureForAHandleThatNamesNoWindow()
        {
            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(static () => NativeMethods.GetWindowText((HWND)(nint)int.MaxValue, new char[256]));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a window's owner is reported, and that a window with no owner is reported as having none even
        /// when an earlier call left an error behind. The API answers both with a handle alone, so the wrapper has to
        /// tell a missing owner from a failure by the error it clears beforehand.
        /// </summary>
        [Fact]
        public void GetWindow_ReportsAnOwnerAndTheLackOfOne()
        {
            // Arrange: two hidden windows of the test's own, the second owned by the first
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            IntPtr owner = CreateWindowExW(0, "STATIC", nameof(GetWindow_ReportsAnOwnerAndTheLackOfOne), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, owner);
            try
            {
                IntPtr owned = CreateWindowExW(0, "STATIC", nameof(GetWindow_ReportsAnOwnerAndTheLackOfOne), WS_POPUP, 0, 0, 100, 100, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, owned);

                // Act
                HWND ownerOfOwned = NativeMethods.GetWindow((HWND)owned, GET_WINDOW_CMD.GW_OWNER);
                PInvoke.SetLastError(WIN32_ERROR.ERROR_ACCESS_DENIED);
                HWND ownerOfOwner = NativeMethods.GetWindow((HWND)owner, GET_WINDOW_CMD.GW_OWNER);

                // Assert
                Assert.Equal((HWND)owner, ownerOfOwned);
                Assert.Equal(HWND.Null, ownerOfOwner);
            }
            finally
            {
                // Destroying the owner destroys the window it owns.
                _ = DestroyWindow(owner);
            }
        }

        /// <summary>
        /// Verifies that a handle that names no window is raised as the matching Windows error, rather than read as a
        /// window with no owner.
        /// </summary>
        [Fact]
        public void GetWindow_RaisesAFailureForAHandleThatNamesNoWindow()
        {
            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(static () => NativeMethods.GetWindow((HWND)(nint)int.MaxValue, GET_WINDOW_CMD.GW_OWNER));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a callback stopping the enumeration is not raised as a failure, even when it leaves an error
        /// behind. The API answers a stop with the same result it fails with, so the wrapper has to know the callback asked.
        /// </summary>
        [Fact]
        public void EnumWindows_StopsWhenTheCallbackAsksWithoutRaising()
        {
            // Arrange: a hidden window of the test's own to enumerate
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            IntPtr window = CreateWindowExW(0, "STATIC", nameof(EnumWindows_StopsWhenTheCallbackAsksWithoutRaising), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            try
            {
                // Act: the callback leaves an error behind, as one that met a closed window would
                int calls = 0;
                BOOL res = NativeMethods.EnumWindows((_, _) =>
                {
                    calls++;
                    PInvoke.SetLastError(WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE);
                    return false;
                });

                // Assert
                Assert.False(res);
                Assert.Equal(1, calls);
            }
            finally
            {
                _ = DestroyWindow(window);
            }
        }

        /// <summary>
        /// Verifies that a desktop with no windows on it is reported as such rather than raised. The API answers it with
        /// the same result it fails with, and sets no error.
        /// </summary>
        [Fact]
        public void EnumWindows_ReportsAnEmptyDesktopWithoutRaising()
        {
            // Arrange: a desktop of the test's own with no windows
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CloseDesktop(IntPtr hDesktop);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetThreadDesktop(IntPtr hDesktop);
            const uint GENERIC_ALL = 0x10000000;
            IntPtr desktop = CreateDesktopW($"PSADT.Interop.Tests.{Guid.NewGuid():N}", IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, desktop);
            try
            {
                // Act: on a windowless thread of its own, free to change desktops
                bool attached = false;
                int calls = 0;
                BOOL res = true;
                Exception? failure = null;
                Thread thread = new(() =>
                {
                    attached = SetThreadDesktop(desktop) is not 0;
                    failure = Record.Exception(() => res = NativeMethods.EnumWindows((_, _) =>
                    {
                        calls++;
                        return true;
                    }));
                })
                {
                    IsBackground = true,
                };
                thread.Start();
                Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The thread was still running after thirty seconds.");

                // Assert
                Assert.True(attached);
                Assert.Null(failure);
                Assert.False(res);
                Assert.Equal(0, calls);
            }
            finally
            {
                _ = CloseDesktop(desktop);
            }
        }

        /// <summary>
        /// Verifies that a disabled window is reported as such rather than raised, even when an earlier call left an error
        /// behind. The API answers a disabled window and a handle that names none alike, so the wrapper has to tell them
        /// apart by the error it clears beforehand.
        /// </summary>
        [Fact]
        public void IsWindowEnabled_ReportsADisabledWindowWithoutRaising()
        {
            // Arrange: two hidden windows of the test's own, the second disabled and owned by the first
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            const uint WS_DISABLED = 0x08000000;
            IntPtr enabled = CreateWindowExW(0, "STATIC", nameof(IsWindowEnabled_ReportsADisabledWindowWithoutRaising), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, enabled);
            try
            {
                IntPtr disabled = CreateWindowExW(0, "STATIC", nameof(IsWindowEnabled_ReportsADisabledWindowWithoutRaising), WS_POPUP | WS_DISABLED, 0, 0, 100, 100, enabled, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, disabled);

                // Act
                BOOL enabledResult = NativeMethods.IsWindowEnabled((HWND)enabled);
                PInvoke.SetLastError(WIN32_ERROR.ERROR_ACCESS_DENIED);
                BOOL disabledResult = NativeMethods.IsWindowEnabled((HWND)disabled);

                // Assert
                Assert.True(enabledResult);
                Assert.False(disabledResult);
            }
            finally
            {
                // Destroying the owner destroys the window it owns.
                _ = DestroyWindow(enabled);
            }
        }

        /// <summary>
        /// Verifies that a handle that names no window is raised as the matching Windows error, rather than read as a
        /// disabled window.
        /// </summary>
        [Fact]
        public void IsWindowEnabled_RaisesAFailureForAHandleThatNamesNoWindow()
        {
            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(static () => NativeMethods.IsWindowEnabled((HWND)(nint)int.MaxValue));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a string sent without waiting reaches the window it was sent to.
        /// </summary>
        /// <remarks>A window of the calling thread handles it before the call returns. Sent to one window, a system message
        /// can't carry a string.</remarks>
        [Fact]
        public void SendNotifyMessage_PassesAStringToItsWindow()
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern nint CallWindowProcW(nint lpPrevWndFunc, nint hWnd, uint Msg, nuint wParam, nint lParam);
            const uint WS_POPUP = 0x80000000;
            const int GWLP_WNDPROC = -4;
            const uint WM_APP = 0x8000;
            Assert.SkipUnless(Environment.Is64BitProcess, "Requires a 64-bit process, as only 64-bit Windows exports SetWindowLongPtrW.");

            // Arrange: a window whose procedure keeps the string a message of its own points to
            IntPtr window = CreateWindowExW(0, "STATIC", string.Empty, WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            nint original = 0;
            string? received = null;
            WindowProcedure procedure = (hWnd, msg, wParam, lParam) =>
            {
                if (msg != WM_APP + 1)
                {
                    return CallWindowProcW(original, hWnd, msg, wParam, lParam);
                }
                received = Marshal.PtrToStringUni(lParam);
                return 0;
            };
            try
            {
                original = SetWindowLongPtrW(window, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(procedure));
                Assert.NotEqual(0, original);

                // Act
                BOOL res = NativeMethods.SendNotifyMessage((HWND)window, (WINDOW_MESSAGE)(WM_APP + 1), lParam: nameof(SendNotifyMessage_PassesAStringToItsWindow));

                // Assert
                Assert.True(res);
                Assert.Equal(nameof(SendNotifyMessage_PassesAStringToItsWindow), received);
            }
            finally
            {
                _ = DestroyWindow(window);
                GC.KeepAlive(procedure);
            }
        }

        /// <summary>
        /// Verifies that a string sent to a window reaches it and the window's answer comes back.
        /// </summary>
        [Fact]
        public void SendMessage_PassesAStringToItsWindow()
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            IntPtr window = CreateWindowExW(0, "STATIC", string.Empty, WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            try
            {
                // Act
                LRESULT res = NativeMethods.SendMessage((HWND)window, WINDOW_MESSAGE.WM_SETTEXT, wParam: null, nameof(SendMessage_PassesAStringToItsWindow));

                // Assert
                Span<char> text = stackalloc char[64];
                Assert.Equal(1, res.Value);
                Assert.Equal(nameof(SendMessage_PassesAStringToItsWindow), text[..NativeMethods.GetWindowText((HWND)window, text)].ToString());
            }
            finally
            {
                _ = DestroyWindow(window);
            }
        }

        /// <summary>
        /// Verifies that a message sent with a timeout reaches its window and the window's answer comes back.
        /// </summary>
        [Fact]
        public void SendMessageTimeout_PassesAMessageToItsWindow()
        {
            // Arrange: a hidden window on this thread, named so its text has a known length
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            IntPtr window = CreateWindowExW(0, "STATIC", nameof(SendMessageTimeout_PassesAMessageToItsWindow), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            try
            {
                // Act
                LRESULT res = NativeMethods.SendMessageTimeout((HWND)window, WINDOW_MESSAGE.WM_GETTEXTLENGTH, default, default, SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 1000, out nuint length);

                // Assert
                Assert.NotEqual(0, res.Value);
                Assert.Equal((nuint)nameof(SendMessageTimeout_PassesAMessageToItsWindow).Length, length);
            }
            finally
            {
                _ = DestroyWindow(window);
            }
        }

        /// <summary>
        /// Verifies that a null window is refused before anything is sent.
        /// </summary>
        [Fact]
        public void SendMessageTimeout_RefusesANullWindow()
        {
            // Act
            ArgumentNullException exception = Assert.Throws<ArgumentNullException>(static () => NativeMethods.SendMessageTimeout(HWND.Null, WINDOW_MESSAGE.WM_NULL, default, default, SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 100, out _));

            // Assert
            Assert.Equal("hWnd", exception.ParamName);
        }

        /// <summary>
        /// Verifies that a window whose thread takes no messages raises a timeout once the wait passes.
        /// </summary>
        [Fact]
        public void SendMessageTimeout_RaisesATimeoutForAWindowThatDoesNotAnswer()
        {
            // Arrange: a hidden window on a thread that never takes its messages
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            const uint WS_POPUP = 0x80000000;
            using ManualResetEventSlim created = new();
            using ManualResetEventSlim release = new();
            IntPtr window = IntPtr.Zero;
            Thread thread = new(() =>
            {
                window = CreateWindowExW(0, "STATIC", string.Empty, WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                created.Set();
                release.Wait(CancellationToken.None);
            });
            thread.Start();
            try
            {
                created.Wait(TestContext.Current.CancellationToken);
                Assert.NotEqual(IntPtr.Zero, window);

                // Act
                Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.SendMessageTimeout((HWND)window, WINDOW_MESSAGE.WM_NULL, default, default, SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 100, out _));

                // Assert
                Assert.Equal((int)WIN32_ERROR.ERROR_TIMEOUT, thrown.NativeErrorCode);
            }
            finally
            {
                // The window goes with its thread.
                release.Set();
                thread.Join();
            }
        }

        /// <summary>
        /// Verifies that a visible window Windows calls hung raises a timeout at once.
        /// </summary>
        /// <remarks>Windows calls a window hung after five seconds without taking messages. The call then sets no error.</remarks>
        [Fact]
        public void SendMessageTimeout_RaisesATimeoutForAWindowWindowsCallsHung()
        {
            // Arrange: a visible window on a desktop of its own, on a thread that never takes its messages
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetThreadDesktop(IntPtr hDesktop);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CloseDesktop(IntPtr hDesktop);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int IsHungAppWindow(IntPtr hwnd);
            const uint WS_POPUP = 0x80000000;
            const uint WS_VISIBLE = 0x10000000;
            const uint GENERIC_ALL = 0x10000000;
            IntPtr desktop = CreateDesktopW($"PSADT.Interop.Tests.{Guid.NewGuid():N}", IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, desktop);
            using ManualResetEventSlim created = new();
            using ManualResetEventSlim release = new();
            IntPtr window = IntPtr.Zero;
            Thread thread = new(() =>
            {
                if (SetThreadDesktop(desktop) is not 0)
                {
                    window = CreateWindowExW(0, "STATIC", string.Empty, WS_POPUP | WS_VISIBLE, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                }
                created.Set();
                release.Wait(CancellationToken.None);
            });
            thread.Start();
            try
            {
                created.Wait(TestContext.Current.CancellationToken);
                Assert.NotEqual(IntPtr.Zero, window);
                _ = TestContext.Current.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(6));
                Assert.NotEqual(0, IsHungAppWindow(window));

                // Act
                Win32Exception thrown = Assert.Throws<Win32Exception>(() => NativeMethods.SendMessageTimeout((HWND)window, WINDOW_MESSAGE.WM_NULL, default, default, SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 5000, out _));

                // Assert
                Assert.Equal((int)WIN32_ERROR.ERROR_TIMEOUT, thrown.NativeErrorCode);
            }
            finally
            {
                // The window goes with its thread.
                release.Set();
                thread.Join();
                _ = CloseDesktop(desktop);
            }
        }

        /// <summary>
        /// Verifies that an error the calling thread's own window procedure leaves behind isn't read as the send failing.
        /// </summary>
        /// <remarks>Windows runs that procedure inside the call, so its error is still set afterwards.</remarks>
        [Fact]
        public void SendMessage_IgnoresAnErrorItsOwnWindowLeavesBehind()
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern nint CallWindowProcW(nint lpPrevWndFunc, nint hWnd, uint Msg, nuint wParam, nint lParam);
            [DllImport("kernel32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern void SetLastError(uint dwErrCode);
            const uint WS_POPUP = 0x80000000;
            const int GWLP_WNDPROC = -4;
            const uint WM_APP = 0x8000;
            Assert.SkipUnless(Environment.Is64BitProcess, "Requires a 64-bit process, as only 64-bit Windows exports SetWindowLongPtrW.");

            // Arrange: a window whose procedure answers a message of its own and leaves an error behind
            IntPtr window = CreateWindowExW(0, "STATIC", nameof(SendMessage_IgnoresAnErrorItsOwnWindowLeavesBehind), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            nint original = 0;
            WindowProcedure procedure = (hWnd, msg, wParam, lParam) =>
            {
                if (msg != WM_APP + 1)
                {
                    return CallWindowProcW(original, hWnd, msg, wParam, lParam);
                }
                SetLastError((uint)WIN32_ERROR.ERROR_ACCESS_DENIED);
                return 42;
            };
            try
            {
                original = SetWindowLongPtrW(window, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(procedure));
                Assert.NotEqual(0, original);

                // Act
                LRESULT res = NativeMethods.SendMessage((HWND)window, (WINDOW_MESSAGE)(WM_APP + 1), default(WPARAM));

                // Assert
                Assert.Equal(42, res.Value);
            }
            finally
            {
                _ = DestroyWindow(window);
                GC.KeepAlive(procedure);
            }
        }

        /// <summary>
        /// Verifies that a message box nobody answers closes itself once its timeout passes.
        /// </summary>
        /// <remarks>It is shown on a desktop nobody sees. A box with only an OK button answers OK when its time runs
        /// out.</remarks>
        [Fact]
        public void MessageBoxTimeout_ClosesItselfOnceItsTimeoutPasses()
        {
            // Act
            MESSAGEBOX_RESULT res = default;
            OwnDesktop.Run(() => res = NativeMethods.MessageBoxTimeout(nameof(MessageBoxTimeout_ClosesItselfOnceItsTimeoutPasses), nameof(NativeMethodsTests), MESSAGEBOX_STYLE.MB_OKCANCEL, 1));

            // Assert
            Assert.Equal(MESSAGEBOX_RESULT.IDTIMEOUT, res);
        }

        /// <summary>
        /// Verifies that a hook sees its thread's events until it is disposed of.
        /// </summary>
        [Fact]
        public void SetWindowsHookEx_WatchesTheThreadUntilDisposedOf()
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            const int HCBT_CREATEWND = 3;
            OwnDesktop.Run(static () =>
            {
                // Arrange
                int created = 0;
                HOOKPROC onHook = (code, wParam, lParam) =>
                {
                    if (code == HCBT_CREATEWND)
                    {
                        created++;
                    }
                    return PInvoke.CallNextHookEx(default(HHOOK), code, wParam, lParam);
                };

                // Act
                using (NativeMethods.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_CBT, onHook, PInvoke.GetCurrentThreadId()))
                {
                    _ = DestroyWindow(CreateWindowExW(0, "STATIC", nameof(SetWindowsHookEx_WatchesTheThreadUntilDisposedOf), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
                }
                int seenWhileHooked = created;
                _ = DestroyWindow(CreateWindowExW(0, "STATIC", nameof(SetWindowsHookEx_WatchesTheThreadUntilDisposedOf), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
                GC.KeepAlive(onHook);

                // Assert
                Assert.NotEqual(0, seenWhileHooked);
                Assert.Equal(seenWhileHooked, created);
            });
        }

        /// <summary>
        /// Verifies that a hook on every thread is refused without a module.
        /// </summary>
        [Fact]
        public void SetWindowsHookEx_RefusesAHookOnEveryThread()
        {
            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(static () => { using UnhookWindowsHookExSafeHandle hook = NativeMethods.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_CBT, static (code, wParam, lParam) => PInvoke.CallNextHookEx(default(HHOOK), code, wParam, lParam), 0); });

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_HOOK_NEEDS_HMOD, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a hook without a procedure is refused before Windows sees it.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void SetWindowsHookEx_RefusesANullProcedure()
        {
            // Act
            ArgumentNullException exception = Assert.Throws<ArgumentNullException>(static () => { using UnhookWindowsHookExSafeHandle hook = NativeMethods.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_CBT, null!, PInvoke.GetCurrentThreadId()); });

            // Assert
            Assert.Equal("lpfn", exception.ParamName);
        }

        /// <summary>
        /// Verifies that activating a window when none was active is reported as success with no previous window.
        /// </summary>
        /// <remarks>Windows answers a null handle both for this and for a failure.</remarks>
        [Fact]
        public void SetActiveWindow_ReportsNoPreviousWindowWithoutRaising()
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr GetActiveWindow();
            const uint WS_POPUP = 0x80000000;
            OwnDesktop.Run(static () =>
            {
                // Arrange: a window on a desktop where none is active
                IntPtr window = CreateWindowExW(0, "STATIC", nameof(SetActiveWindow_ReportsNoPreviousWindowWithoutRaising), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, window);
                try
                {
                    // Act
                    HWND previous = NativeMethods.SetActiveWindow((HWND)window);

                    // Assert
                    Assert.Equal(HWND.Null, previous);
                    Assert.Equal(window, GetActiveWindow());
                }
                finally
                {
                    _ = DestroyWindow(window);
                }
            });
        }

        /// <summary>
        /// Verifies that focusing a window when none had the focus is reported as success with no previous window.
        /// </summary>
        /// <remarks>Windows answers a null handle both for this and for a failure, and sets an error even when it succeeds.</remarks>
        [Fact]
        public void SetFocus_ReportsNoPreviousFocusWithoutRaising()
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr GetFocus();
            [DllImport("user32.dll", EntryPoint = "SetFocus", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr ClearFocus(IntPtr hWnd);
            const uint WS_POPUP = 0x80000000;
            OwnDesktop.Run(static () =>
            {
                // Arrange: an active window whose focus has been taken away
                IntPtr window = CreateWindowExW(0, "STATIC", nameof(SetFocus_ReportsNoPreviousFocusWithoutRaising), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, window);
                try
                {
                    _ = NativeMethods.SetActiveWindow((HWND)window);
                    _ = ClearFocus(IntPtr.Zero);
                    Assert.Equal(IntPtr.Zero, GetFocus());

                    // Act
                    HWND previous = NativeMethods.SetFocus((HWND)window);

                    // Assert
                    Assert.Equal(HWND.Null, previous);
                    Assert.Equal(window, GetFocus());
                }
                finally
                {
                    _ = DestroyWindow(window);
                }
            });
        }

        /// <summary>
        /// Verifies that a posted message is queued for the window it was posted to.
        /// </summary>
        [Fact]
        public void PostMessage_QueuesTheMessageForItsWindow()
        {
            // Arrange: a hidden window of the test's own on this thread
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int PeekMessageW(byte[] lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
            const uint WS_POPUP = 0x80000000;
            const uint PM_REMOVE = 0x0001;
            IntPtr window = CreateWindowExW(0, "STATIC", nameof(PostMessage_QueuesTheMessageForItsWindow), WS_POPUP, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, window);
            try
            {
                // Act
                BOOL res = NativeMethods.PostMessage((HWND)window, WINDOW_MESSAGE.WM_APP, default);

                // Assert: taking it off the queue again means it is never dispatched
                Assert.True(res);
                Assert.True(PeekMessageW(new byte[64], window, (uint)WINDOW_MESSAGE.WM_APP, (uint)WINDOW_MESSAGE.WM_APP, PM_REMOVE) is not 0);
            }
            finally
            {
                _ = DestroyWindow(window);
            }
        }

        /// <summary>
        /// Verifies that a message posted to a handle that names no window is raised as the matching Windows error,
        /// rather than reported as posted.
        /// </summary>
        [Fact]
        public void PostMessage_RaisesAFailureForAHandleThatNamesNoWindow()
        {
            // Act
            Win32Exception exception = Assert.Throws<Win32Exception>(static () => NativeMethods.PostMessage((HWND)(nint)int.MaxValue, WINDOW_MESSAGE.WM_NULL, default));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, exception.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that an address with its top bit set is aligned rather than refused.
        /// </summary>
        /// <remarks>An x86 address above 2 GB is such an address.</remarks>
        [Fact]
        public void ALIGN_UP_POINTER_BY_AlignsAnAddressWithItsTopBitSet()
        {
            // Act
            nint aligned = NativeMethods.ALIGN_UP_POINTER_BY(-4095, 8);

            // Assert
            Assert.Equal(-4088, aligned);
        }

        /// <summary>
        /// Verifies how asking about a session that does not exist fails, which is how a session that has logged off fails.
        /// </summary>
        /// <remarks>SessionInfo passes over a session failing either way, so a change in these errors would stop it doing
        /// so.</remarks>
        [Fact]
        public void WTSQuerySessionInformation_RaisesASessionThatDoesNotExist()
        {
            // Arrange: a session ID far past any this machine will have handed out
            const uint sessionId = 65535;

            // Act
            FileNotFoundException notFound = Assert.Throws<FileNotFoundException>(static () =>
            {
                _ = NativeMethods.WTSQuerySessionInformation(sessionId, WTS_INFO_CLASS.WTSClientProtocolType, out SafeWtsHandle buffer);
                buffer.Dispose();
            });
            Win32Exception invalidTag = Assert.Throws<Win32Exception>(static () =>
            {
                _ = NativeMethods.WTSQuerySessionInformation(sessionId, WTS_INFO_CLASS.WTSSessionInfoEx, out SafeWtsHandle buffer);
                buffer.Dispose();
            });

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_FILE_NOT_FOUND, Assert.IsType<Win32Exception>(notFound.InnerException).NativeErrorCode);
            Assert.Equal((int)RPC_STATUS.RPC_S_INVALID_TAG, invalidTag.NativeErrorCode);
        }

        /// <summary>
        /// Determines whether the caller is running with administrative rights.
        /// </summary>
        /// <returns><see langword="true"/> if the caller is elevated; otherwise, <see langword="false"/>.</returns>
        private static bool GetIsElevated()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// <summary>
        /// Creates an empty directory of this test's own under the temporary directory.
        /// </summary>
        /// <returns>The directory's path.</returns>
        private static string CreateScratchDirectory()
        {
            return Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid():N}")).FullName;
        }

        /// <summary>
        /// A window procedure, for tests that stand one in for a window's own.
        /// </summary>
        /// <param name="hWnd">The window the message is for.</param>
        /// <param name="msg">The message.</param>
        /// <param name="wParam">The message's first parameter.</param>
        /// <param name="lParam">The message's second parameter.</param>
        /// <returns>The message's result.</returns>
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate nint WindowProcedure(nint hWnd, uint msg, nuint wParam, nint lParam);

        /// <summary>
        /// Makes an impersonation token from this process's own, with its privileges disabled and a low integrity level.
        /// </summary>
        /// <remarks>Its holder is refused most rights to this process by integrity alone, with nothing about this process
        /// changed. The privileges are disabled because SeDebugPrivilege would otherwise open the process regardless.</remarks>
        /// <returns>The token, which the caller must dispose of.</returns>
        private static SafeAccessTokenHandle GetLowIntegrityImpersonationToken()
        {
            const uint SE_GROUP_INTEGRITY = 0x00000020;
            using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate | TokenAccessLevels.Query);
            _ = NativeMethods.DuplicateTokenEx(identity.AccessToken, TOKEN_ACCESS_MASK.TOKEN_ALL_ACCESS, lpTokenAttributes: null, SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation, TOKEN_TYPE.TokenImpersonation, out SafeAccessTokenHandle token);
            try
            {
                _ = NativeMethods.AdjustTokenPrivileges(token, DisableAllPrivileges: true, NewState: default, PreviousState: default, out _);
                SecurityIdentifier lowIntegrity = new("S-1-16-4096");
                byte[] label = new byte[Unsafe.SizeOf<TOKEN_MANDATORY_LABEL>() + lowIntegrity.BinaryLength];
                lowIntegrity.GetBinaryForm(label, Unsafe.SizeOf<TOKEN_MANDATORY_LABEL>());
                unsafe
                {
                    // The label points at its identifier, laid out straight after it.
                    fixed (byte* labelPtr = label)
                    {
                        ref TOKEN_MANDATORY_LABEL mandatoryLabel = ref Unsafe.As<byte, TOKEN_MANDATORY_LABEL>(ref label[0]);
                        mandatoryLabel.Label.Sid = (PSID)(labelPtr + Unsafe.SizeOf<TOKEN_MANDATORY_LABEL>());
                        mandatoryLabel.Label.Attributes = SE_GROUP_INTEGRITY;
                        _ = NativeMethods.SetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, label);
                    }
                }
                return token;
            }
            catch
            {
                token.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Reads the rights a process handle was granted.
        /// </summary>
        /// <param name="process">The handle to read.</param>
        /// <returns>The rights the handle carries.</returns>
        private static PROCESS_ACCESS_RIGHTS GetGrantedAccess(SafeProcessHandle process)
        {
            Span<byte> buffer = stackalloc byte[NativeMethods.ObjectInfoClassSizes[OBJECT_INFORMATION_CLASS.ObjectBasicInformation]];
            _ = NativeMethods.NtQueryObject(process, OBJECT_INFORMATION_CLASS.ObjectBasicInformation, buffer, out _);
            return (PROCESS_ACCESS_RIGHTS)Unsafe.As<byte, PUBLIC_OBJECT_BASIC_INFORMATION>(ref buffer[0]).GrantedAccess;
        }
    }
}
