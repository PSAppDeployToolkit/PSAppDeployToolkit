using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Collections;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Interop.Exceptions;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests a process that holds its own handle and compares by which process it is.
    /// </summary>
    /// <remarks>
    /// The test host is the subject wherever opening is all that happens, since it is certain to be running and
    /// certain to let this caller open it. Ending one is tried only on a process started for the purpose, because the
    /// only process a test may end is one it started itself.
    /// </remarks>
    public sealed class ValueProcessTests
    {
        /// <summary>
        /// Verifies that the current process is held through a handle of its own, which disposing of it closes, and that
        /// it goes on saying which process it is once that has happened.
        /// </summary>
        [Fact]
        public void GetCurrentProcess_ClosesItsHandleWhenDisposedOf()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetCurrentProcess();
            SafeProcessHandle handle = opened.SafeHandle;

            // Act
            opened.Dispose();

            // Assert
            Assert.True(handle.IsClosed);
            Assert.Equal(current.Id, opened.Id);
            Assert.Equal(current.StartTime, opened.StartTime);
        }

        /// <summary>
        /// Verifies that the current process is opened with every right, as this caller has every right over it.
        /// </summary>
        [Fact]
        public void GetCurrentProcess_OpensWithEveryRight()
        {
            // Act
            using ValueProcess opened = ValueProcess.GetCurrentProcess();

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, ValueProcess.GetProcessAccessRights(opened.SafeHandle));
        }

        /// <summary>
        /// Verifies that opening a process by its identifier yields that process.
        /// </summary>
        [Fact]
        public void GetProcessById_YieldsTheProcessAsked()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Assert
            Assert.Equal(current.Id, opened.Id);
            Assert.Equal(current.ProcessName, opened.ProcessName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a process opened to be waited on can be waited on.
        /// </summary>
        [Fact]
        public void GetProcessById_YieldsAProcessThatCanBeWaitedOn()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);

            // Act & Assert
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            Assert.True(opened.WaitForExit(30000), "The wait did not complete.");
        }

        /// <summary>
        /// Verifies that a process opened without naming any rights is opened with every right this caller has over it, by
        /// either identifier.
        /// </summary>
        [Fact]
        public void GetProcessById_OpensWithEveryRightUnlessAskedOtherwise()
        {
            // Arrange: this process, over which this caller has every right
            using Process current = Process.GetCurrentProcess();

            // Act
            using ValueProcess bySignedIdentifier = ValueProcess.GetProcessById(current.Id);
            using ValueProcess byUnsignedIdentifier = ValueProcess.GetProcessById((uint)current.Id);

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, ValueProcess.GetProcessAccessRights(bySignedIdentifier.SafeHandle));
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, ValueProcess.GetProcessAccessRights(byUnsignedIdentifier.SafeHandle));
        }

        /// <summary>
        /// Verifies that a process refusing the right to wait on it is still opened, with only what it grants, where no rights
        /// are named, and that naming them asks for exactly those.
        /// </summary>
        [Fact]
        public void GetProcessById_OpensWithOnlyWhatAProcessGrants()
        {
            // Arrange: a process that lets this caller query it and nothing more
            using SuspendedProcess subject = SuspendedProcess.Start();
            ProcessAccessList.GrantOnly(subject.Handle, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Without the debug privilege that opens every process fully.
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act
            using ValueProcess opened = WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessById(subject.Id));

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, ValueProcess.GetProcessAccessRights(opened.SafeHandle));
            _ = Assert.Throws<UnauthorizedAccessException>(() => WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE)));
        }

        /// <summary>
        /// Verifies that a process refusing the right to query it is refused where no rights are named, though it may be
        /// waited on, as the query is the least that is asked for.
        /// </summary>
        [Fact]
        public void GetProcessById_RefusesAProcessThatRefusesTheQuery()
        {
            // Arrange: a process that lets this caller wait on it and nothing more
            using SuspendedProcess subject = SuspendedProcess.Start();
            ProcessAccessList.GrantOnly(subject.Handle, PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Without the debug privilege that opens every process fully.
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();
            WindowsIdentity.RunImpersonated(token, () => NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, subject.Id).Dispose());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessById(subject.Id)));
        }

        /// <summary>
        /// Verifies that a protected process, which refuses a request for every right where its access list grants more than
        /// its protection allows, is opened to be queried and waited on instead where no rights are named.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetProcessById_OpensAProtectedProcessToQueryAndWait()
        {
            // Arrange: services is protected, and refuses this caller every right at once
            uint servicesId = GetServicesProcessId();
            _ = Assert.Throws<UnauthorizedAccessException>(() => ValueProcess.GetProcessById(servicesId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | (PROCESS_ACCESS_RIGHTS)PInvoke.MAXIMUM_ALLOWED));

            // Act
            using ValueProcess opened = ValueProcess.GetProcessById(servicesId);

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, ValueProcess.GetProcessAccessRights(opened.SafeHandle));
        }

        /// <summary>
        /// Verifies that a process opened without naming any rights can be ended, where this caller may end it, without the
        /// right to end it having been asked for.
        /// </summary>
        [Fact]
        public void GetProcessById_YieldsAProcessThatCanBeEndedWithoutAsking()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id);

            // Act
            opened.Kill();

            // Assert
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
        }

        /// <summary>
        /// Verifies that a process opened with the right to end it can be ended through the handle it holds.
        /// </summary>
        [Fact]
        public void GetProcessById_YieldsAProcessThatCanBeEndedWhenAskedTo()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                // Act
                using (ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE))
                {
                    opened.Kill();
                }

                // Assert
                Assert.True(child.WaitForExit(30000), "The process was not ended.");
            }
            finally
            {
                if (!child.WaitForExit(0))
                {
                    child.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a process opened without the right to end it cannot be ended, since the handle it holds is
        /// used as it is rather than the process being opened again with more.
        /// </summary>
        [Fact]
        public void GetProcessById_YieldsAProcessThatCannotBeEndedWithoutTheRight()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

                // Act & Assert
                _ = Assert.Throws<Win32Exception>(opened.Kill);
                Assert.False(child.WaitForExit(1000), "The process was ended without the right to end it.");
            }
            finally
            {
                // Ended without raising, keeping any failed assertion in view.
                _ = PInvoke.TerminateProcess(child.SafeHandle, 1);
                _ = child.WaitForExit(30_000);
            }
        }

        /// <summary>
        /// Verifies that an identifier of zero is refused before anything is opened, since no process has it.
        /// </summary>
        [Fact]
        public void GetProcessById_RefusesAnIdentifierOfZero()
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ValueProcess.GetProcessById(0));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ValueProcess.GetProcessById(0, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE));
        }

        /// <summary>
        /// Verifies that an identifier no process holds is refused rather than opened.
        /// </summary>
        /// <remarks>Nothing but zero is checked before the call. Windows refuses the rest, and the refusal
        /// reaches the caller as an <see cref="ArgumentException"/> from both openings alike.</remarks>
        [Fact]
        public void GetProcessById_RefusesAnIdentifierNoProcessCanHave()
        {
            _ = Assert.Throws<ArgumentException>(static () => ValueProcess.GetProcessById(uint.MaxValue));
            _ = Assert.Throws<ArgumentException>(static () => ValueProcess.GetProcessById(uint.MaxValue, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE));
        }

        /// <summary>
        /// Verifies that a negative identifier is refused as one no process can have, rather than overflowing on its
        /// way to becoming one.
        /// </summary>
        [Fact]
        public void GetProcessById_RefusesANegativeIdentifier()
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ValueProcess.GetProcessById(-1));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ValueProcess.GetProcessById(int.MinValue));
        }

        /// <summary>
        /// Verifies that a process not opened from a snapshot entry reports the name and session the framework reports
        /// for the same process, by asking the framework's own snapshot.
        /// </summary>
        [Fact]
        public void GetProcessById_ReportsWhatTheFrameworkDoes()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Assert
            Assert.Equal(current.ProcessName, opened.ProcessName);
            Assert.Equal(current.SessionId, opened.SessionId);
        }

        /// <summary>
        /// Verifies that every process on the machine includes this one, as the process it is.
        /// </summary>
        [Fact]
        public void GetProcesses_IncludesThisProcess()
        {
            // Arrange: without the debug privilege that opens every process fully
            using Process current = Process.GetCurrentProcess();
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act
            using DisposableList<ValueProcess> processes = DisposableList<ValueProcess>.TakeOwnershipOf(WindowsIdentity.RunImpersonated(token, ValueProcess.GetProcesses));

            // Assert
            ValueProcess host = Assert.Single(processes, process => process.Id == current.Id);
            Assert.Equal(current.StartTime, host.StartTime);
        }

        /// <summary>
        /// Verifies that every process is opened with every right this caller has over it, which is at least the right to
        /// query it.
        /// </summary>
        [Fact]
        public void GetProcesses_OpensEachProcessWithEveryRightItMay()
        {
            // Arrange: without the debug privilege that opens every process fully
            using Process current = Process.GetCurrentProcess();
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act
            using DisposableList<ValueProcess> processes = DisposableList<ValueProcess>.TakeOwnershipOf(WindowsIdentity.RunImpersonated(token, ValueProcess.GetProcesses));

            // Assert: every right over this process, and at least the query over each
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, ValueProcess.GetProcessAccessRights(Assert.Single(processes, process => process.Id == current.Id).SafeHandle));
            Assert.All(processes, static process => Assert.True((ValueProcess.GetProcessAccessRights(process.SafeHandle) & PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION) is PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, $"Process {process.Id.ToString(CultureInfo.InvariantCulture)} was opened without the right to query it."));
        }

        /// <summary>
        /// Verifies that a process this caller cannot open is passed over rather than ending the enumeration.
        /// </summary>
        [Fact]
        public void GetProcesses_LeavesOutAProcessItCannotOpen()
        {
            // Arrange: csrss is always running, and refuses this caller
            using Process current = Process.GetCurrentProcess();
            uint csrssId = GetCsrssProcessId();

            // Without the debug privilege that opens every process fully.
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();
            _ = Assert.Throws<UnauthorizedAccessException>(() => WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessById(csrssId)));

            // Act
            using DisposableList<ValueProcess> processes = DisposableList<ValueProcess>.TakeOwnershipOf(WindowsIdentity.RunImpersonated(token, ValueProcess.GetProcesses));

            // Assert
            Assert.DoesNotContain(processes, process => process.Id == (int)csrssId);
            Assert.Contains(processes, process => process.Id == current.Id);
        }

        /// <summary>
        /// Verifies that every process with the given name is found and nothing else is, matching the name whatever
        /// its case and without the extension the image carries, as the framework does.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task GetProcessesByName_FindsEveryProcessOfThatNameAsync()
        {
            // Arrange: two copies of PING running under a name no other process on the machine has
            using TempDirectory directory = new();
            string name = $"PSADT{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            string image = directory.GetPath($"{name}.exe");
            string source = Path.Join(Environment.SystemDirectory, "PING.EXE");
            File.Copy(source, image); RunningPing.CopyMessageResources(source, image);
            directory.OpenForDeletion(image);
            using RunningPing first = await RunningPing.StartAsync(image).ConfigureAwait(true);
            using RunningPing second = await RunningPing.StartAsync(image).ConfigureAwait(true);

            // Act
            using DisposableList<ValueProcess> found = DisposableList<ValueProcess>.TakeOwnershipOf(ValueProcess.GetProcessesByName(name.ToUpperInvariant()));

            // Assert
            Assert.Equal(2, found.Count);
            Assert.Contains(found, process => process.Id == first.Process.Id);
            Assert.Contains(found, process => process.Id == second.Process.Id);
            Assert.Empty(ValueProcess.GetProcessesByName($"{name}.exe"));
        }

        /// <summary>
        /// Verifies that a name no process has finds nothing.
        /// </summary>
        /// <remarks>A blank name is one of them, where the framework's own lookup on .NET finds every process.</remarks>
        [Fact]
        public void GetProcessesByName_FindsNothingForANameNoProcessHas()
        {
            Assert.Empty(ValueProcess.GetProcessesByName("PSADTNoSuchProcessNameForTesting"));
            Assert.Empty(ValueProcess.GetProcessesByName(string.Empty));
        }

        /// <summary>
        /// Verifies that every process found by name is opened with every right this caller has over it, which is at least
        /// the right to query it.
        /// </summary>
        [Fact]
        public void GetProcessesByName_OpensEachProcessWithEveryRightItMay()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using DisposableList<ValueProcess> found = DisposableList<ValueProcess>.TakeOwnershipOf(ValueProcess.GetProcessesByName(current.ProcessName));

            // Assert: every right over this process, and at least the query over each
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, ValueProcess.GetProcessAccessRights(Assert.Single(found, process => process.Id == current.Id).SafeHandle));
            Assert.All(found, static process => Assert.True((ValueProcess.GetProcessAccessRights(process.SafeHandle) & PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION) is PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, $"Process {process.Id.ToString(CultureInfo.InvariantCulture)} was opened without the right to query it."));
        }

        /// <summary>
        /// Verifies that a process of the given name this caller cannot open is passed over rather than ending the
        /// search.
        /// </summary>
        [Fact]
        public void GetProcessesByName_LeavesOutAProcessItCannotOpen()
        {
            // Arrange: csrss is always running, and refuses this caller
            uint csrssId = GetCsrssProcessId();

            // Without the debug privilege that opens every process fully.
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();
            _ = Assert.Throws<UnauthorizedAccessException>(() => WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessById(csrssId)));

            // Act & Assert
            Assert.Empty(WindowsIdentity.RunImpersonated(token, static () => ValueProcess.GetProcessesByName("csrss")));
        }

        /// <summary>
        /// Verifies that a process built around a handle holds that very handle, and closes it when disposed of.
        /// </summary>
        [Fact]
        public void GetProcessByIdAndHandle_TakesOwnershipOfTheHandleItIsGiven()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using SafeProcessHandle handle = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)current.Id);
            ValueProcess opened = ValueProcess.GetProcessByIdAndHandle((uint)current.Id, handle);

            // Act & Assert: the process the handle is for, held through that handle
            Assert.Same(handle, opened.SafeHandle);
            Assert.Equal(current.Id, opened.Id);
            Assert.Equal(current.StartTime, opened.StartTime);

            // ... which disposing of it closes
            opened.Dispose();
            Assert.True(handle.IsClosed);
        }

        /// <summary>
        /// Verifies that a process built around a handle answers for the rights that handle was opened with, since
        /// nothing else says what it may do.
        /// </summary>
        /// <remarks>Shown by a process that ended with 259, the exit code a running process reports too: the handle that
        /// may be waited on is waited on, and the other, which would refuse a wait, finds it gone from the process snapshot.</remarks>
        [Fact]
        public void GetProcessByIdAndHandle_ReadsTheRightsFromTheHandle()
        {
            // Arrange: a process that has ended with 259, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 259") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");
            using SafeProcessHandle toQuery = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)child.Id);
            using SafeProcessHandle toWaitOn = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, (uint)child.Id);

            // Act
            using ValueProcess queried = ValueProcess.GetProcessByIdAndHandle((uint)child.Id, toQuery);
            using ValueProcess waitable = ValueProcess.GetProcessByIdAndHandle((uint)child.Id, toWaitOn);

            // Assert: each says that it has ended, without trying a wait it may not make
            Assert.True(queried.HasExited);
            Assert.True(waitable.HasExited);
        }

        /// <summary>
        /// Verifies that a handle that cannot stand for a process is refused rather than built around.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void GetProcessByIdAndHandle_RefusesAHandleThatCannotBeUsed()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            SafeProcessHandle closed = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)current.Id);
            closed.Dispose();

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => ValueProcess.GetProcessByIdAndHandle((uint)current.Id, invalid));
            _ = Assert.Throws<ArgumentException>(() => ValueProcess.GetProcessByIdAndHandle((uint)current.Id, closed));
            _ = Assert.Throws<ArgumentException>(() => ValueProcess.GetProcessByIdAndHandle((uint)current.Id, null!));
        }

        /// <summary>
        /// Verifies that a handle to a process other than the one named is refused, rather than taken for it.
        /// </summary>
        [Fact]
        public void GetProcessByIdAndHandle_RefusesAHandleToAnotherProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using SuspendedProcess other = SuspendedProcess.Start();

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => ValueProcess.GetProcessByIdAndHandle((uint)current.Id, other.Handle));
        }

        /// <summary>
        /// Verifies that opening the process a snapshot entry describes yields that process, carrying the
        /// identifier and start time the entry recorded.
        /// </summary>
        [Fact]
        public void GetProcessBySystemProcessInformation_YieldsTheProcessTheSnapshotDescribes()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);

            // Act
            using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Assert
            Assert.Equal((int)subject.Id, opened.Id);
            Assert.Equal(entry.CreateTime, opened.StartTime);
        }

        /// <summary>
        /// Verifies that a snapshot entry whose identifier Windows has since given to another process is refused,
        /// rather than opening whichever process holds that identifier by the time the open happens.
        /// </summary>
        /// <remarks>
        /// This is what the creation time recorded beside the identifier is for, and the whole reason the snapshot
        /// carries one. An identifier alone cannot tell a process from its successor, and the window between the
        /// snapshot being taken and being acted on is exactly where that matters.
        /// </remarks>
        [Fact]
        public void GetProcessBySystemProcessInformation_RefusesASnapshotEntryWhoseIdentifierWasReused()
        {
            // Arrange: a running process, as the snapshot describes it
            using SuspendedProcess subject = SuspendedProcess.Start();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);

            // The process exits, and one started afterwards is given the identifier the entry names
            subject.Dispose();
            using SuspendedProcess? reuser = SuspendedProcess.StartWithId(entry.ProcessId, TimeSpan.FromMinutes(2));
            Assert.SkipWhen(reuser is null, "Windows did not give the exited process's identifier to another process in time.");

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => ValueProcess.GetProcessBySystemProcessInformation(entry));
        }

        /// <summary>
        /// Verifies that opening the process a snapshot entry describes is refused once that process has gone.
        /// </summary>
        /// <remarks>An exited process still opens for a moment after its creator lets it go, while something else holds it,
        /// so this waits until its identifier no longer opens.</remarks>
        [Fact]
        public void GetProcessBySystemProcessInformation_RefusesAnEntryWhoseProcessHasGone()
        {
            // Arrange: an entry for a process that has since exited, with nothing left holding it
            SystemProcessInformation entry;
            using (SuspendedProcess subject = SuspendedProcess.Start())
            {
                entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);
            }
            Assert.SkipUnless(SpinWait.SpinUntil(() => !CanOpen(entry.ProcessId), TimeSpan.FromSeconds(30)), "Something else held the exited process throughout.");

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => ValueProcess.GetProcessBySystemProcessInformation(entry));
        }

        /// <summary>
        /// Verifies that opening the process a snapshot entry describes, without naming any rights, opens it with every
        /// right this caller has over it.
        /// </summary>
        [Fact]
        public void GetProcessBySystemProcessInformation_OpensWithEveryRightUnlessAskedOtherwise()
        {
            // Arrange: a process this host started, over which it has every right
            using SuspendedProcess subject = SuspendedProcess.Start();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);

            // Act
            using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_ALL_ACCESS, ValueProcess.GetProcessAccessRights(opened.SafeHandle));
        }

        /// <summary>
        /// Verifies that the process a snapshot entry describes, refusing the right to wait on it, is still opened, with only
        /// what it grants, where no rights are named, and that naming them asks for exactly those.
        /// </summary>
        [Fact]
        public void GetProcessBySystemProcessInformation_OpensWithOnlyWhatAProcessGrants()
        {
            // Arrange: a process that lets this caller query it and nothing more
            using SuspendedProcess subject = SuspendedProcess.Start();
            ProcessAccessList.GrantOnly(subject.Handle, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);

            // Without the debug privilege that opens every process fully.
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act
            using ValueProcess opened = WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessBySystemProcessInformation(entry));

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, ValueProcess.GetProcessAccessRights(opened.SafeHandle));
            _ = Assert.Throws<UnauthorizedAccessException>(() => WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessBySystemProcessInformation(entry, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE)));
        }

        /// <summary>
        /// Verifies that the process a snapshot entry describes, refusing the right to query it, is refused where no rights
        /// are named, though it may be waited on, as the query is the least that is asked for.
        /// </summary>
        [Fact]
        public void GetProcessBySystemProcessInformation_RefusesAProcessThatRefusesTheQuery()
        {
            // Arrange: a process that lets this caller wait on it and nothing more
            using SuspendedProcess subject = SuspendedProcess.Start();
            ProcessAccessList.GrantOnly(subject.Handle, PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);

            // Without the debug privilege that opens every process fully.
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();
            WindowsIdentity.RunImpersonated(token, () => NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, subject.Id).Dispose());

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => WindowsIdentity.RunImpersonated(token, () => ValueProcess.GetProcessBySystemProcessInformation(entry)));
        }

        /// <summary>
        /// Verifies that the protected process a snapshot entry describes, which refuses a request for every right where its
        /// access list grants more than its protection allows, is opened to be queried and waited on instead where no rights
        /// are named.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetProcessBySystemProcessInformation_OpensAProtectedProcessToQueryAndWait()
        {
            // Arrange: services is protected, and refuses this caller every right at once
            uint servicesId = GetServicesProcessId();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == servicesId);
            _ = Assert.Throws<UnauthorizedAccessException>(() => ValueProcess.GetProcessBySystemProcessInformation(entry, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | (PROCESS_ACCESS_RIGHTS)PInvoke.MAXIMUM_ALLOWED));

            // Act
            using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Assert
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, ValueProcess.GetProcessAccessRights(opened.SafeHandle));
        }

        /// <summary>
        /// Verifies that opening the process a snapshot entry describes with the rights to wait on it and end it
        /// yields a process that can be ended and waited on.
        /// </summary>
        [Fact]
        public void GetProcessBySystemProcessInformation_OpensWithTheRightsAskedFor()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)child.Id);
                using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

                // Act
                opened.Kill();

                // Assert
                Assert.True(opened.WaitForExit(30000), "The process was not ended.");
                Assert.True(opened.HasExited);
            }
            finally
            {
                if (!child.WaitForExit(0))
                {
                    child.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a process opened from a snapshot entry answers its name and session from that entry, so they
        /// cost nothing to read and still answer once it is disposed of.
        /// </summary>
        /// <remarks>
        /// Read after disposal on purpose: the members inherited from <see cref="Process"/> stop answering then, so only
        /// the entry can be answering.
        /// </remarks>
        [Fact]
        public void GetProcessBySystemProcessInformation_AnswersFromTheEntryItWasOpenedFrom()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)current.Id);
            ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Act
            opened.Dispose();

            // Assert
            Assert.Equal(entry.ProcessName, opened.ProcessName);
            Assert.Equal((int)entry.SessionId, opened.SessionId);
        }

        /// <summary>
        /// Verifies that a process opened from a snapshot entry reports the name and session the framework reports for
        /// the same process.
        /// </summary>
        [Fact]
        public void GetProcessBySystemProcessInformation_ReportsWhatTheFrameworkDoes()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)current.Id);

            // Act
            using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Assert
            Assert.Equal(current.ProcessName, opened.ProcessName);
            Assert.Equal(current.SessionId, opened.SessionId);
        }

        /// <summary>
        /// Verifies that ending a process with an exit code ends it with that exit code, a negative one such as the
        /// toolkit's own timeout exit code included.
        /// </summary>
        /// <param name="exitCode">The exit code to end it with.</param>
        [Theory]
        [InlineData(42)]
        [InlineData(ProcessManager.TimeoutExitCode)]
        public void Kill_EndsTheProcessWithTheExitCodeGiven(int exitCode)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Kill(exitCode);

            // Assert: read back as Process.ExitCode reads it
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
            _ = NativeMethods.GetExitCodeProcess(subject.Handle, out uint actual);
            Assert.Equal(exitCode, unchecked((int)actual));
        }

        /// <summary>
        /// Verifies that ending a process without an exit code ends it with -1, as <see cref="Process.Kill()"/> does.
        /// </summary>
        [Fact]
        public void Kill_EndsTheProcessWithTheExitCodeTheFrameworkDoes()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Kill();

            // Assert
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
            _ = NativeMethods.GetExitCodeProcess(subject.Handle, out uint exitCode);
            Assert.Equal(uint.MaxValue, exitCode);
        }

        /// <summary>
        /// Verifies that a process opened with the right to end it, but not to wait on it, can be ended, where .NET
        /// Framework's own <see cref="Process.Kill()"/> waits on the handle first and is refused.
        /// </summary>
        [Fact]
        public void Kill_EndsAProcessThatMayNotBeWaitedOn()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Kill();

            // Assert
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
        }

        /// <summary>
        /// Verifies that ending a process that has exited while held leaves it as it is, rather than refusing as .NET
        /// Framework's own <see cref="Process.Kill()"/> does once the handle has signalled.
        /// </summary>
        [Fact]
        public void Kill_PassesOverAProcessThatHasExited()
        {
            // Arrange: a process held here, ended with an exit code of its own and gone
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
            _ = NativeMethods.TerminateProcess(subject.Handle, 1);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act
            Exception? failure = Record.Exception(opened.Kill);

            // Assert: nothing raised, and the exit code is still the one given here
            Assert.Null(failure);
            _ = NativeMethods.GetExitCodeProcess(subject.Handle, out uint exitCode);
            Assert.Equal(1u, exitCode);
        }

        /// <summary>
        /// Verifies that ending a process that has exited with 259, the exit code a running process reports too, leaves it as
        /// it is rather than refusing as if it were running, whether or not it may be waited on.
        /// </summary>
        /// <param name="mayBeWaitedOn">Whether the process is opened with the right to wait on it.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Kill_PassesOverAProcessThatHasExitedWith259(bool mayBeWaitedOn)
        {
            // Arrange: a process held here, ended with 259 and gone
            PROCESS_ACCESS_RIGHTS rights = PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE;
            if (mayBeWaitedOn)
            {
                rights |= PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE;
            }
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, rights);
            _ = NativeMethods.TerminateProcess(subject.Handle, 259);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act
            Exception? failure = Record.Exception(opened.Kill);

            // Assert: nothing raised, and the exit code is still 259
            Assert.Null(failure);
            _ = NativeMethods.GetExitCodeProcess(subject.Handle, out uint exitCode);
            Assert.Equal(259u, exitCode);
        }

        /// <summary>
        /// Verifies that ending a process on its way out, which has its exit code but has not yet signalled, leaves it to
        /// finish rather than refusing, as Windows refuses to end it again.
        /// </summary>
        /// <remarks>This is the window a process exiting on its own falls into between being found and being ended, held
        /// open here by debugging the process.</remarks>
        [Fact]
        public void Kill_PassesOverAProcessOnItsWayOut()
        {
            // Arrange: a process ended with an exit code of its own, which Windows refuses to end again
            using ExitingProcess subject = ExitingProcess.Start(7);
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(subject.Handle, 0));
            _ = Assert.Throws<UnauthorizedAccessException>(() => NativeMethods.TerminateProcess(subject.Handle, 9));

            // Act
            Exception? failure = Record.Exception(opened.Kill);

            // Assert: nothing raised, and the exit code is still the one it was ended with
            Assert.Null(failure);
            _ = NativeMethods.GetExitCodeProcess(subject.Handle, out uint exitCode);
            Assert.Equal(7u, exitCode);
        }

        /// <summary>
        /// Verifies that ending one that has been disposed of is refused, since the handle that would end it has been
        /// closed.
        /// </summary>
        [Fact]
        public void Kill_RefusesADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(opened.Kill);
        }

        /// <summary>
        /// Verifies that ending one whose handle was closed without disposing of it, however that was done, is refused
        /// too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void Kill_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(opened.Kill);
        }

        /// <summary>
        /// Verifies that ending one that has been disposed of with an exit code of its own is refused too, as
        /// <see cref="ValueProcess.Kill(int)"/> is a way of reaching the handle in its own right.
        /// </summary>
        [Fact]
        public void Kill_RefusesADisposedProcessGivenAnExitCode()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.Kill(42));
        }

        /// <summary>
        /// Verifies that ending one with an exit code of its own, whose handle was closed without disposing of it, however
        /// that was done, is refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void Kill_RefusesAProcessWhoseHandleWasClosedOtherwiseGivenAnExitCode(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.Kill(42));
        }

        /// <summary>
        /// Verifies that ending one with an exit code of its own through a handle without the right to end it is refused
        /// rather than passed over, as the process is still running and has no exit code.
        /// </summary>
        [Fact]
        public void Kill_RefusesWithoutTheRightToEndGivenAnExitCode()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act & Assert: refused, and the process left running
            _ = Assert.Throws<Win32Exception>(() => opened.Kill(42));
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(subject.Handle, 1000));
        }

        /// <summary>
        /// Verifies that ending one on its way out with an exit code of its own leaves it to finish with the exit code it
        /// already has, rather than refusing, as Windows refuses to end it again.
        /// </summary>
        /// <remarks>Held there by debugging the process, whose events reach only the thread that started it, so this stays
        /// synchronous.</remarks>
        [Fact]
        public void Kill_PassesOverAProcessOnItsWayOutGivenAnExitCode()
        {
            // Arrange: a process ended with an exit code of its own, which Windows refuses to end again
            using ExitingProcess subject = ExitingProcess.Start(7);
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(subject.Handle, 0));

            // Act
            Exception? failure = Record.Exception(() => opened.Kill(9));

            // Assert: nothing raised, and the exit code is still the one it was ended with
            Assert.Null(failure);
            _ = NativeMethods.GetExitCodeProcess(subject.Handle, out uint exitCode);
            Assert.Equal(7u, exitCode);
        }

#if !NETFRAMEWORK
        /// <summary>
        /// Verifies that ending the whole tree ends the process and the processes descended from it.
        /// </summary>
        [Fact]
        public void Kill_EndsTheProcessAndItsDescendantsGivenTheWholeTree()
        {
            // Arrange
            using SuspendedProcess parent = SuspendedProcess.Start();
            using SuspendedProcess child = SuspendedProcess.Start(parent);
            using ValueProcess opened = ValueProcess.GetProcessById(parent.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Kill(entireProcessTree: true);

            // Assert
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(parent.Handle, 30_000));
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(child.Handle, 30_000));
        }

        /// <summary>
        /// Verifies that ending the process alone leaves the processes descended from it running.
        /// </summary>
        [Fact]
        public void Kill_EndsOnlyTheProcessGivenNotTheWholeTree()
        {
            // Arrange
            using SuspendedProcess parent = SuspendedProcess.Start();
            using SuspendedProcess child = SuspendedProcess.Start(parent);
            using ValueProcess opened = ValueProcess.GetProcessById(parent.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Kill(entireProcessTree: false);

            // Assert
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(parent.Handle, 30_000));
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(child.Handle, 1000));
        }

        /// <summary>
        /// Verifies that ending the whole tree of a running process opened without the right to end it is refused before
        /// anything is ended, where the base ends the processes descended from it first.
        /// </summary>
        [Fact]
        public void Kill_RefusesTheWholeTreeOfARunningProcessItMayNotEnd()
        {
            // Arrange
            using SuspendedProcess parent = SuspendedProcess.Start();
            using SuspendedProcess child = SuspendedProcess.Start(parent);
            using ValueProcess opened = ValueProcess.GetProcessById(parent.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act & Assert: refused from the rights it holds, with both left running
            _ = Assert.Throws<UnauthorizedAccessException>(() => opened.Kill(entireProcessTree: true));
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(parent.Handle, 0));
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(child.Handle, 1000));
        }

        /// <summary>
        /// Verifies that ending the whole tree of a process that has gone still ends the processes descended from it, as the
        /// base does, though this may not end the process itself.
        /// </summary>
        [Fact]
        public void Kill_EndsTheDescendantsOfAProcessThatHasGoneGivenTheWholeTree()
        {
            // Arrange: a parent that has gone, opened without the right to end it, with its child still running
            using SuspendedProcess parent = SuspendedProcess.Start();
            using SuspendedProcess child = SuspendedProcess.Start(parent);
            _ = NativeMethods.TerminateProcess(parent.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(parent.Handle, 30_000));
            using ValueProcess opened = ValueProcess.GetProcessById(parent.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Kill(entireProcessTree: true);

            // Assert
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(child.Handle, 30_000));
        }

        /// <summary>
        /// Verifies that ending one that has been disposed of is refused whether or not the whole tree is asked for, since
        /// the handle the base would read has been closed.
        /// </summary>
        /// <param name="entireProcessTree">Whether the whole tree is asked for.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Kill_RefusesADisposedProcessWhicheverTheTree(bool entireProcessTree)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.Kill(entireProcessTree));
        }

        /// <summary>
        /// Verifies that ending one whose handle was closed without disposing of it, however that was done, is refused whether
        /// or not the whole tree is asked for.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        /// <param name="entireProcessTree">Whether the whole tree is asked for.</param>
        [Theory]
        [InlineData("Close", true)]
        [InlineData("Start", true)]
        [InlineData("SafeHandle.Dispose", true)]
        [InlineData("SafeHandle.SetHandleAsInvalid", true)]
        [InlineData("Close", false)]
        [InlineData("Start", false)]
        [InlineData("SafeHandle.Dispose", false)]
        [InlineData("SafeHandle.SetHandleAsInvalid", false)]
        public void Kill_RefusesAProcessWhoseHandleWasClosedOtherwiseWhicheverTheTree(string route, bool entireProcessTree)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.Kill(entireProcessTree));
        }
#endif

        /// <summary>
        /// Verifies that being asked to start is refused without closing the handle this was opened with, so that it goes on
        /// answering for the process it was opened for.
        /// </summary>
        [Fact]
        public void Start_RefusesWithoutClosingTheHandle()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            _ = Assert.Throws<InvalidOperationException>(() => opened.Start());

            // Assert
            Assert.False(opened.SafeHandle.IsClosed);
            Assert.False(opened.HasExited);
        }

        /// <summary>
        /// Verifies that being asked to start once disposed of is refused as disposed of.
        /// </summary>
        [Fact]
        public void Start_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.Start());
        }

        /// <summary>
        /// Verifies that being asked to start once the handle was closed without disposing of it, however that was done, is
        /// refused as disposed of too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void Start_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.Start());
        }

        /// <summary>
        /// Verifies that the base, asked to start once closed, refuses rather than starting another process and answering
        /// for it, as a <see cref="Process"/> of its own would.
        /// </summary>
        [Fact]
        public void Start_CannotPointTheBaseAtAnotherProcess()
        {
            // Arrange: closed, and given a process to start, through the base as any Process may be
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);
            Process asTheBase = opened;
            asTheBase.Close();
            asTheBase.StartInfo = new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true };

            // Act & Assert: refused, leaving the base standing for no process at all
            _ = Assert.Throws<ObjectDisposedException>(() => asTheBase.Start());
            _ = Assert.Throws<InvalidOperationException>(() => asTheBase.Id);
            AssertRefusedAsDisposed(() => _ = opened.ProcessName);
        }

        /// <summary>
        /// Verifies that waiting a given number of milliseconds on a process that can be waited on times out while it runs,
        /// and returns once it has gone.
        /// </summary>
        [Fact]
        public void WaitForExit_WaitsTheTimeGivenForTheProcessToGo()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act & Assert
            Assert.False(opened.WaitForExit(100));
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.True(opened.WaitForExit(30_000));
        }

        /// <summary>
        /// Verifies that waiting a given number of milliseconds on a process until it has gone raises
        /// <see cref="Process.Exited"/> before returning, as the base's wait does when raising it is turned on.
        /// </summary>
        /// <remarks>Left off here, so that nothing else can have raised it.</remarks>
        [Fact]
        public void WaitForExit_RaisesExitedOnceTheProcessHasGone()
        {
            // Arrange: a process that ends by itself after about a second, so goes while it is waited on
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            int raised = 0;
            opened.Exited += (_, _) => raised++;

            // Act
            bool exited = opened.WaitForExit(30_000);

            // Assert
            Assert.True(exited);
            Assert.Equal(1, raised);
        }

        /// <summary>
        /// Verifies that waiting on a running process opened only to be queried is refused on an STA thread, as PowerShell's
        /// are, where the base would return at once without waiting.
        /// </summary>
        [Fact]
        public void WaitForExit_RefusesToWaitOnARunningProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.WaitForExit(100)));
        }

        /// <summary>
        /// Verifies that waiting on a process opened only to be queried that has already gone returns at once, as there is
        /// nothing to wait for.
        /// </summary>
        [Fact]
        public void WaitForExit_ReturnsAtOnceForAProcessOpenedOnlyToQueryThatHasGone()
        {
            // Arrange: a process that has ended, kept from going by the handle the helper holds to it
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            Assert.True(opened.WaitForExit(0));
        }

        /// <summary>
        /// Verifies that a time below -1, which means waiting indefinitely, is refused before anything is asked of the
        /// process, even one that has gone.
        /// </summary>
        [Fact]
        public void WaitForExit_RefusesATimeBelowInfinite()
        {
            // Arrange: a process that has ended, which would otherwise answer at once
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => opened.WaitForExit(-2));
        }

        /// <summary>
        /// Verifies that a process disposed of is not waited on, since the handle that would be waited on has been closed.
        /// </summary>
        [Fact]
        public void WaitForExit_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.WaitForExit(100));
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not waited on
        /// either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void WaitForExit_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.WaitForExit(100));
        }

        /// <summary>
        /// Verifies that waiting indefinitely on a process that can be waited on returns once it has gone.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls in a sync method (need to make calling method async)", Justification = "The blocking overload is what is under test.")]
        [Fact]
        public async Task WaitForExit_WaitsIndefinitelyForTheProcessToGoAsync()
        {
            // Arrange: a process that ends by itself after about a second
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            // Act: on a task of its own, bounding a wait that never returns
            await Task.Run(opened.WaitForExit, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(true);

            // Assert
            Assert.True(opened.HasExited);
        }

        /// <summary>
        /// Verifies that waiting indefinitely on a process until it has gone raises <see cref="Process.Exited"/> before
        /// returning, as the base's wait does when raising it is turned on.
        /// </summary>
        /// <remarks>Left off here, so that nothing else can have raised it.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls in a sync method (need to make calling method async)", Justification = "The blocking overload is what is under test.")]
        [Fact]
        public async Task WaitForExit_RaisesExitedOnceTheProcessHasGoneWhenWaitingIndefinitelyAsync()
        {
            // Arrange: a process that ends by itself after about a second, so goes while it is waited on
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            int raised = 0;
            opened.Exited += (_, _) => raised++;
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            // Act: on a task of its own, bounding a wait that never returns
            await Task.Run(opened.WaitForExit, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(true);

            // Assert
            Assert.Equal(1, raised);
        }

        /// <summary>
        /// Verifies that waiting indefinitely on a running process opened only to be queried is refused on an STA thread, as
        /// PowerShell's are, where the base would return at once without waiting.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls in a sync method (need to make calling method async)", Justification = "The blocking overload is what is under test.")]
        [Fact]
        public void WaitForExit_RefusesToWaitIndefinitelyOnARunningProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(opened.WaitForExit));
        }

        /// <summary>
        /// Verifies that waiting indefinitely on a process opened only to be queried that has already gone returns at once,
        /// as there is nothing to wait for.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls in a sync method (need to make calling method async)", Justification = "The blocking overload is what is under test.")]
        [Fact]
        public void WaitForExit_ReturnsAtOnceWhenWaitingIndefinitelyForAProcessOpenedOnlyToQueryThatHasGone()
        {
            // Arrange: a process that has ended, kept from going by the handle the helper holds to it
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act
            Exception? failure = Record.Exception(opened.WaitForExit);

            // Assert
            Assert.Null(failure);
        }

        /// <summary>
        /// Verifies that a process disposed of is not waited on indefinitely either.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls in a sync method (need to make calling method async)", Justification = "The blocking overload is what is under test.")]
        [Fact]
        public void WaitForExit_RefusesADisposedProcessWhenWaitingIndefinitely()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(opened.WaitForExit);
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not waited on
        /// indefinitely either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls in a sync method (need to make calling method async)", Justification = "The blocking overload is what is under test.")]
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void WaitForExit_RefusesAProcessWhoseHandleWasClosedOtherwiseWhenWaitingIndefinitely(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(opened.WaitForExit);
        }

#if !NETFRAMEWORK
        /// <summary>
        /// Verifies that waiting a given time on a process that can be waited on times out while it runs, and returns once it
        /// has gone.
        /// </summary>
        [Fact]
        public void WaitForExit_WaitsTheTimeSpanGivenForTheProcessToGo()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act & Assert
            Assert.False(opened.WaitForExit(TimeSpan.FromMilliseconds(100)));
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.True(opened.WaitForExit(TimeSpan.FromSeconds(30)));
        }

        /// <summary>
        /// Verifies that waiting a given time on a process until it has gone raises <see cref="Process.Exited"/> before
        /// returning, as the base's wait does when raising it is turned on.
        /// </summary>
        /// <remarks>Left off here, so that nothing else can have raised it.</remarks>
        [Fact]
        public void WaitForExit_RaisesExitedOnceTheProcessHasGoneGivenATimeSpan()
        {
            // Arrange: a process that ends by itself after about a second, so goes while it is waited on
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            int raised = 0;
            opened.Exited += (_, _) => raised++;

            // Act
            bool exited = opened.WaitForExit(TimeSpan.FromSeconds(30));

            // Assert
            Assert.True(exited);
            Assert.Equal(1, raised);
        }

        /// <summary>
        /// Verifies that waiting a given time on a running process opened only to be queried is refused on an STA thread, as
        /// PowerShell's are, where the base would return at once without waiting.
        /// </summary>
        [Fact]
        public void WaitForExit_RefusesToWaitATimeSpanOnARunningProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.WaitForExit(TimeSpan.FromMilliseconds(100))));
        }

        /// <summary>
        /// Verifies that waiting a given time on a process opened only to be queried that has already gone returns at once,
        /// as there is nothing to wait for.
        /// </summary>
        [Fact]
        public void WaitForExit_ReturnsAtOnceGivenATimeSpanForAProcessOpenedOnlyToQueryThatHasGone()
        {
            // Arrange: a process that has ended, kept from going by the handle the helper holds to it
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            Assert.True(opened.WaitForExit(TimeSpan.Zero));
        }

        /// <summary>
        /// Verifies that a time below <see cref="Timeout.InfiniteTimeSpan"/>, or beyond the milliseconds an
        /// <see cref="int"/> holds, is refused as the time given, before anything is asked of the process, even one that has
        /// gone.
        /// </summary>
        /// <param name="milliseconds">The time to give, in milliseconds.</param>
        [Theory]
        [InlineData(-2d)]
        [InlineData(2_147_483_648d)]
        public void WaitForExit_RefusesATimeSpanOutOfRange(double milliseconds)
        {
            // Arrange: a process that has ended, which would otherwise answer at once
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act
            ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => opened.WaitForExit(TimeSpan.FromMilliseconds(milliseconds)));

            // Assert
            Assert.Equal("timeout", exception.ParamName);
        }

        /// <summary>
        /// Verifies that a process disposed of is not waited on for a given time either.
        /// </summary>
        [Fact]
        public void WaitForExit_RefusesADisposedProcessGivenATimeSpan()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.WaitForExit(TimeSpan.FromMilliseconds(100)));
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not waited on
        /// for a given time either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void WaitForExit_RefusesAProcessWhoseHandleWasClosedOtherwiseGivenATimeSpan(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.WaitForExit(TimeSpan.FromMilliseconds(100)));
        }
#endif

        /// <summary>
        /// Verifies that waiting on a running process opened only to be queried is refused, rather than leaving the base to
        /// register a wait it cannot make.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForExitAsync_RefusesToWaitOnARunningProcessOpenedOnlyToQueryAsync()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            // Act & Assert
            _ = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => opened.WaitForExitAsync(timeout.Token)).ConfigureAwait(true);
            Assert.False(opened.EnableRaisingEvents);
        }

        /// <summary>
        /// Verifies that waiting on a process opened only to be queried that has already gone completes at once, as there is
        /// nothing to wait for.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForExitAsync_CompletesAtOnceForAProcessOpenedOnlyToQueryThatHasGoneAsync()
        {
            // Arrange: a process that has ended, kept from going by the handle the helper holds to it
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act
            Exception? failure = await Record.ExceptionAsync(() => opened.WaitForExitAsync(TestContext.Current.CancellationToken)).ConfigureAwait(true);

            // Assert
            Assert.Null(failure);
        }

        /// <summary>
        /// Verifies that waiting on a process that can be waited on goes on while it runs, and completes once it has gone.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForExitAsync_CompletesOnceTheProcessHasGoneAsync()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            Task waiting = opened.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.False(waiting.IsCompleted);

            // Act
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);

            // Assert
            Task finished = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.Same(waiting, finished);
            Assert.Equal(TaskStatus.RanToCompletion, waiting.Status);
            Assert.True(opened.HasExited);
        }

        /// <summary>
        /// Verifies that waiting on a process until it has gone raises <see cref="Process.Exited"/> before completing, as the
        /// base's does, which completes from it.
        /// </summary>
        /// <remarks>Raising it is left off here, so that nothing else can have raised it.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForExitAsync_RaisesExitedOnceTheProcessHasGoneAsync()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            int raised = 0;
            opened.Exited += (_, _) => _ = Interlocked.Increment(ref raised);
            Task waiting = opened.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.False(waiting.IsCompleted);

            // Act
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Task finished = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);

            // Assert
            Assert.Same(waiting, finished);
            Assert.Equal(TaskStatus.RanToCompletion, waiting.Status);
            Assert.Equal(1, Volatile.Read(ref raised));
        }

        /// <summary>
        /// Verifies that waiting on a process on its way out, which has its exit code but has not yet signalled, goes on until
        /// it has gone, where the base would stop at the exit code.
        /// </summary>
        /// <remarks>Held there by debugging the process, whose events reach only the thread that started it, so everything up
        /// to letting it go is done before the first await, on the thread the test starts on.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForExitAsync_WaitsForAProcessOnItsWayOutToSignalAsync()
        {
            ValueProcess? opened = null;
            try
            {
                // Arrange: a process ended with an exit code of its own that has not yet signalled
                Task waiting;
                using (ExitingProcess subject = ExitingProcess.Start(7))
                {
                    opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

                    // Act & Assert: still waiting while it is held on its way out, then let go
                    waiting = opened.WaitForExitAsync(TestContext.Current.CancellationToken);
                    Assert.False(waiting.IsCompleted);
                }
                Task finished = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
                Assert.Same(waiting, finished);
                Assert.Equal(TaskStatus.RanToCompletion, waiting.Status);
            }
            finally
            {
                opened?.Dispose();
            }
        }

        /// <summary>
        /// Verifies that waiting completes once the process has gone even where <see cref="Process.Exited"/> was already
        /// raised, which the base does only once, and early for a process on its way out when it is the one asked.
        /// </summary>
        /// <remarks>Held there by debugging the process, whose events reach only the thread that started it, so everything up
        /// to letting it go is done before the first await, on the thread the test starts on.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "The base being asked first is the situation under test.")]
        [Fact]
        public async Task WaitForExitAsync_CompletesOnceGoneThoughExitedWasRaisedOnItsWayOutAsync()
        {
            ValueProcess? opened = null;
            try
            {
                // Arrange: an exiting process the base has already raised Exited for
                Task waiting;
                using (ExitingProcess subject = ExitingProcess.Start(7))
                {
                    opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
                    Process asTheBase = opened;
                    Assert.True(asTheBase.HasExited);

                    // Act & Assert: still waiting while it is held on its way out, then let go
                    waiting = opened.WaitForExitAsync(TestContext.Current.CancellationToken);
                    Assert.False(waiting.IsCompleted);
                }
                Task finished = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
                Assert.Same(waiting, finished);
                Assert.Equal(TaskStatus.RanToCompletion, waiting.Status);
            }
            finally
            {
                opened?.Dispose();
            }
        }

        /// <summary>
        /// Verifies that waiting is given up once cancelled, while the process goes on running.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForExitAsync_StopsWaitingOnceCancelledAsync()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            Task waiting = opened.WaitForExitAsync(cancellation.Token);

            // Act
            await cancellation.CancelAsync().ConfigureAwait(true);

            // Assert: given up rather than left waiting, with the process still running
            Task finished = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.Same(waiting, finished);
            Assert.True(waiting.IsCanceled);
            Assert.False(opened.HasExited);
        }

        /// <summary>
        /// Verifies that a process disposed of is not waited on, since the handle that would be waited on has been closed.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForExitAsync_RefusesADisposedProcessAsync()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            await AssertRefusedAsDisposedAsync(() => opened.WaitForExitAsync(TestContext.Current.CancellationToken)).ConfigureAwait(true);
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not waited on
        /// either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public async Task WaitForExitAsync_RefusesAProcessWhoseHandleWasClosedOtherwiseAsync(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            await AssertRefusedAsDisposedAsync(() => opened.WaitForExitAsync(TestContext.Current.CancellationToken)).ConfigureAwait(true);
        }

        /// <summary>
        /// Verifies that a wait given no time goes on until something ends it, rather than giving up at once.
        /// </summary>
        /// <remarks>The process is ended once the wait has run for half a second, so the wait is refused for its exit, which a
        /// wait that gave up at once would have returned before.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The wait is started by this test.")]
        [Fact]
        public async Task WaitForInputIdle_WaitsUntilSomethingEndsItWhenGivenNoTimeAsync()
        {
            // Arrange: a graphical program that never runs and is never idle
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            using ManualResetEventSlim begun = new();

            // Act: the process ends while the wait still runs on its own task
            Task<bool> waiting = Task.Run(() =>
            {
                begun.Set();
                return opened.WaitForInputIdle();
            }, TestContext.Current.CancellationToken);
            Assert.True(begun.Wait(30_000, TestContext.Current.CancellationToken), "The wait never began.");
            Task early = await Task.WhenAny(waiting, Task.Delay(500, TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.False(ReferenceEquals(early, waiting), "The wait gave up before anything ended it.");
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Task late = await Task.WhenAny(waiting, Task.Delay(30_000, TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.True(ReferenceEquals(late, waiting), "The wait went on after the process had been ended.");

            // Assert: the exit is refused though Windows reports it like idleness
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => waiting).ConfigureAwait(true);
        }

        /// <summary>
        /// Verifies that a graphical process that has started up is reported idle.
        /// </summary>
        /// <remarks>The session's shell stands in, as the test host starts no graphical process of its own. It is only asked about,
        /// never changed.</remarks>
        [Fact]
        public void WaitForInputIdle_ReportsAGraphicalProcessThatHasStartedUp()
        {
            // Arrange
            SystemProcessInformation? shell = SystemProcessInformation.Get().FirstOrDefault(static p => p.SessionId == AccountUtilities.CallerSessionId && p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase));
            Assert.SkipWhen(shell is null, "This session has no shell to ask about.");
            using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(shell);

            // Act & Assert
            Assert.True(opened.WaitForInputIdle(30_000));
        }

        /// <summary>
        /// Verifies that a graphical process that has yet to start up is reported not idle once the time given has passed.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_ReportsAGraphicalProcessThatHasYetToStartUpAsNotIdle()
        {
            // Arrange: a graphical program that never runs and is never idle
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act & Assert
            Assert.False(opened.WaitForInputIdle(0));
        }

        /// <summary>
        /// Verifies that a process with no graphical interface is refused for that, as Windows reports it, rather than as an
        /// error it cannot explain.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_RefusesAProcessWithNoGraphicalInterface()
        {
            // Arrange: a console program, which Windows knows for one from its image even before it runs
            using SuspendedProcess subject = SuspendedProcess.Start(Path.Join(Environment.SystemDirectory, "PING.EXE"));
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act & Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_NOT_GUI_PROCESS, Assert.Throws<Win32Exception>(() => opened.WaitForInputIdle(0)).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that waiting on a running process opened only to be queried is refused on an STA thread, as PowerShell's
        /// are, where the base would pass over its check for exit.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_RefusesToWaitOnARunningProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.WaitForInputIdle(0)));
        }

        /// <summary>
        /// Verifies that a process that has exited is refused for that before Windows is asked, as the base refuses it.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_RefusesAProcessThatHasExited()
        {
            // Arrange: a process that has ended, kept from going by the handle the helper holds to it
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => opened.WaitForInputIdle(0));

            // Assert: with no failure from Windows inside, as it was never asked
            Assert.Null(exception.InnerException);
        }

        /// <summary>
        /// Verifies that a process that exits while waited on is refused for that, where Windows ends the wait as though it were idle.
        /// </summary>
        /// <remarks>Should this thread be held up until the process has been ended, the refusal comes before the wait instead:
        /// from the check for exit, which asks the base and so raises <see cref="Process.Exited"/>, or from the wait failing,
        /// which comes as the inner exception. The test is then skipped, as the wait under test never ran.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WaitForInputIdle_RefusesAProcessThatExitsWhileWaitedOnAsync()
        {
            // Arrange: a graphical program that never runs, so is never idle, ended once the wait has begun
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            int raised = 0;
            opened.Exited += (_, _) => raised++;
            Task ending = Task.Run(async () =>
            {
                await Task.Delay(500, TestContext.Current.CancellationToken).ConfigureAwait(false);
                _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            }, TestContext.Current.CancellationToken);

            // Act & Assert
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => opened.WaitForInputIdle(30_000));
            await ending.ConfigureAwait(true);
            Assert.SkipWhen(raised is not 0 || exception.InnerException is not null, "This thread was held up until the process had been ended, so the wait never ran.");
        }

        /// <summary>
        /// Verifies that a time below -1, which means waiting indefinitely, is refused before anything is asked of the process.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_RefusesATimeBelowInfinite()
        {
            // Arrange: a process that has ended, which would otherwise be refused for that
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => opened.WaitForInputIdle(-2));
        }

        /// <summary>
        /// Verifies that a process disposed of is not waited on, since the handle that would be waited on has been closed.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.WaitForInputIdle(0));
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not waited on
        /// either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void WaitForInputIdle_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.WaitForInputIdle(0));
        }

#if !NETFRAMEWORK
        /// <summary>
        /// Verifies that a graphical process that has started up is reported idle within the time given.
        /// </summary>
        [Fact]
        public void WaitForInputIdle_ReportsAGraphicalProcessThatHasStartedUpGivenATimeSpan()
        {
            // Arrange
            SystemProcessInformation? shell = SystemProcessInformation.Get().FirstOrDefault(static p => p.SessionId == AccountUtilities.CallerSessionId && p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase));
            Assert.SkipWhen(shell is null, "This session has no shell to ask about.");
            using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(shell);

            // Act & Assert
            Assert.True(opened.WaitForInputIdle(TimeSpan.FromSeconds(30)));
        }

        /// <summary>
        /// Verifies that a time that is negative other than -1 millisecond, or longer than an <see cref="int"/> holds, is refused
        /// as the time given, before anything is asked of the process.
        /// </summary>
        /// <param name="milliseconds">The time to give, in milliseconds.</param>
        [Theory]
        [InlineData(-2d)]
        [InlineData(2_147_483_648d)]
        public void WaitForInputIdle_RefusesATimeSpanOutOfRange(double milliseconds)
        {
            // Arrange: a process that has ended, which would otherwise be refused for that
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act
            ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => opened.WaitForInputIdle(TimeSpan.FromMilliseconds(milliseconds)));

            // Assert
            Assert.Equal("timeout", exception.ParamName);
        }
#endif

        /// <summary>
        /// Verifies that the path reported is the image the process is running.
        /// </summary>
        [Fact]
        public void GetFilePath_NamesTheProcessImage()
        {
            // Arrange
            string expected = Path.Join(Environment.SystemDirectory, "PING.EXE");
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

                // Act & Assert
                Assert.Equal(expected, opened.GetFilePath().FullName, ignoreCase: true);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that the path of a process opened only to be queried is read all the same.
        /// </summary>
        [Fact]
        public void GetFilePath_NamesTheImageOfAProcessOpenedOnlyToQuery()
        {
            // Arrange
            string expected = Path.Join(Environment.SystemDirectory, "PING.EXE");
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

                // Act & Assert
                Assert.Equal(expected, opened.GetFilePath().FullName, ignoreCase: true);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that the path is translated through the lookup table the caller gives rather than one made afresh,
        /// which is what lets a caller asking of many processes build the table once.
        /// </summary>
        [Fact]
        public void GetFilePath_TranslatesThroughTheLookupTableItIsGiven()
        {
            // Arrange: a table that gives the drive this process's image is on a letter no drive has
            using ValueProcess current = ValueProcess.GetCurrentProcess();
            string path = current.GetFilePath().FullName;
            string drive = path[..2];
            ReadOnlyDictionary<string, string> table = FileSystemUtilities.MakeNtPathLookupTable();
            Assert.Contains(drive, table.Values, StringComparer.OrdinalIgnoreCase);
            string unused = "ZYXWVUTSRQPONMLKJIHGFED".Select(static letter => $"{letter}:").First(letter => !table.Values.Contains(letter, StringComparer.OrdinalIgnoreCase));
            Dictionary<string, string> moved = new(table, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> entry in table.Where(entry => entry.Value.Equals(drive, StringComparison.OrdinalIgnoreCase)))
            {
                moved[entry.Key] = unused;
            }

            // Act
            FileInfo translated = current.GetFilePath(new(moved));

            // Assert: the same path, under the letter the table gave its drive.
            // A short name in it only expands back on the real drive.
            Assert.Equal(unused, translated.FullName[..2], ignoreCase: true);
            Assert.Equal(path, new FileInfo(drive + translated.FullName[2..]).FullName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a process disposed of is refused its path, though the first way of finding it needs only the
        /// identifier.
        /// </summary>
        [Fact]
        public void GetFilePath_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(() => opened.GetFilePath());
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not asked
        /// for its path either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void GetFilePath_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.GetFilePath());
        }

        /// <summary>
        /// Verifies that a process that has gone is not asked for its path, rather than reporting one for a
        /// process that is no longer there.
        /// </summary>
        [Fact]
        public void GetFilePath_RefusesAProcessThatHasGone()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            Assert.True(opened.WaitForExit(30000), "The process did not end.");

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.GetFilePath());
        }

        /// <summary>
        /// Verifies that a process opened only to be queried is not asked for its path once its exit code says it has
        /// gone.
        /// </summary>
        [Fact]
        public void GetFilePath_RefusesAProcessOpenedOnlyToQueryThatHasGone()
        {
            // Arrange: a process that has ended with 0, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.GetFilePath());
        }

        /// <summary>
        /// Verifies that the command line reported is the one the process was started with.
        /// </summary>
        [Fact]
        public void GetCommandLine_ReportsTheCommandLineTheProcessWasStartedWith()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

                // Act & Assert
                Assert.Contains("-n 120 127.0.0.1", opened.GetCommandLine(), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that the command line of a process opened only to be queried is read all the same.
        /// </summary>
        [Fact]
        public void GetCommandLine_ReportsTheCommandLineOfAProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

                // Act & Assert
                Assert.Contains("-n 120 127.0.0.1", opened.GetCommandLine(), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that a process started with nothing but spaces for a command line is reported as having none.
        /// </summary>
        [Fact]
        public void GetCommandLine_ReportsNoneForABlankCommandLine()
        {
            // Arrange
            using SuspendedProcess process = SuspendedProcess.Start(Path.Join(Environment.SystemDirectory, "PING.EXE"), "   ");
            using ValueProcess opened = ValueProcess.GetProcessById(process.Id);

            // Act & Assert
            Assert.Null(opened.GetCommandLine());
        }

        /// <summary>
        /// Verifies that a process that has emptied its own command line, as a program hiding a secret may, is reported as
        /// having none.
        /// </summary>
        [Fact]
        public async Task GetCommandLine_ReportsNoneForAProcessThatEmptiedItsOwnAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Emptied).ConfigureAwait(true);
            using ValueProcess opened = ValueProcess.GetProcessById(process.Process.Id);

            // Act & Assert
            Assert.Null(opened.GetCommandLine());
        }

        /// <summary>
        /// Verifies that a process disposed of is not asked for its command line, which is read out of its memory
        /// through the handle.
        /// </summary>
        [Fact]
        public void GetCommandLine_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(opened.GetCommandLine);
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not asked
        /// for its command line either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void GetCommandLine_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.GetCommandLine());
        }

        /// <summary>
        /// Verifies that a process that has gone is not asked for its command line, which went with it.
        /// </summary>
        [Fact]
        public void GetCommandLine_RefusesAProcessThatHasGone()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            Assert.True(opened.WaitForExit(30000), "The process did not end.");

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(opened.GetCommandLine);
        }

        /// <summary>
        /// Verifies that a process opened only to be queried is not asked for its command line once its exit code says
        /// it has gone.
        /// </summary>
        [Fact]
        public void GetCommandLine_RefusesAProcessOpenedOnlyToQueryThatHasGone()
        {
            // Arrange: a process that has ended with 0, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(opened.GetCommandLine);
        }

        /// <summary>
        /// Verifies that a process whose command line cannot be read, as one that has pointed it at memory nothing can read
        /// cannot, is refused with the status the kernel answered with.
        /// </summary>
        [Fact]
        public async Task GetCommandLine_RefusesAProcessWhoseCommandLineCannotBeReadAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Unmapped).ConfigureAwait(true);
            using ValueProcess opened = ValueProcess.GetProcessById(process.Process.Id);

            // Act
            Win32Exception refusal = Assert.Throws<Win32Exception>(opened.GetCommandLine);

            // Assert
            Assert.Equal(NTSTATUS.STATUS_PARTIAL_COPY, Assert.IsType<NtStatusException>(refusal.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that a process whose command line has been moved out of alignment is refused as a bad image, which is what the
        /// runtime makes of the error the kernel's answer comes to.
        /// </summary>
        [Fact]
        public async Task GetCommandLine_RefusesAMisalignedCommandLineAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Misaligned).ConfigureAwait(true);
            using ValueProcess opened = ValueProcess.GetProcessById(process.Process.Id);

            // Act
            BadImageFormatException refusal = Assert.Throws<BadImageFormatException>(opened.GetCommandLine);

            // Assert
            Win32Exception noAccess = Assert.IsType<Win32Exception>(refusal.InnerException);
            Assert.Equal((int)WIN32_ERROR.ERROR_NOACCESS, noAccess.NativeErrorCode);
            Assert.Equal(NTSTATUS.STATUS_DATATYPE_MISALIGNMENT, Assert.IsType<NtStatusException>(noAccess.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that a process standing for nothing is not this process, rather than being asked about and
        /// throwing: this one was opened, so it is associated with a process by definition.
        /// </summary>
        [Fact]
        public void IsSameProcess_RejectsAProcessStandingForNothing()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);
            using Process unassociated = new();

            // Act & Assert
            Assert.False(opened.IsSameProcess(unassociated));
            Assert.False(opened == unassociated);
        }

        /// <summary>
        /// Verifies that a plain process for a different process is not this one.
        /// </summary>
        [Fact]
        public void IsSameProcess_RejectsADifferentProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

                // Act & Assert
                Assert.False(opened.IsSameProcess(child));
                Assert.True(opened != child);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that two openings of one process are equal, and agree on their hash, since that is what this
        /// type exists to do and a <see cref="Process"/> on its own does not.
        /// </summary>
        [Fact]
        public void Equality_IsByWhichProcessItIs()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act: two separate openings of the same process
            using ValueProcess first = ValueProcess.GetProcessById(current.Id);
            using ValueProcess second = ValueProcess.GetProcessById(current.Id);

            // Assert: separate objects, separate handles, same process
            Assert.NotSame(first, second);
            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
            Assert.True(first == second);
            Assert.False(first != second);
        }

        /// <summary>
        /// Verifies that two openings of one process go on comparing equal once either has been disposed of.
        /// </summary>
        /// <remarks>
        /// This is why what the process is gets read and kept when it is opened rather than asked of the base class
        /// on demand. Everything the base class answers comes from the handle, and it stops answering once that has
        /// been closed, so an equality built on it would throw for anything a hashed container happened to still be
        /// holding. The assertion on the name below is there to show that is not hypothetical.
        /// </remarks>
        [Fact]
        public void Equality_SurvivesDisposal()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess first = ValueProcess.GetProcessById(current.Id);
            ValueProcess second = ValueProcess.GetProcessById(current.Id);

            // Act
            second.Dispose();

            // Assert: the name is refused, and the comparison is not
            AssertRefusedAsDisposed(() => _ = second.ProcessName);
            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
        }

        /// <summary>
        /// Verifies that two different processes are not equal.
        /// </summary>
        [Fact]
        public void Equality_DistinguishesDifferentProcesses()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                // Act
                using ValueProcess host = ValueProcess.GetProcessById(current.Id);
                using ValueProcess other = ValueProcess.GetProcessById(child.Id);

                // Assert
                Assert.NotEqual(host, other);
                Assert.False(host == other);
                Assert.True(host != other);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that nothing is never this process.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Assertions", "xUnit2024:Do not use boolean asserts for simple equality tests", Justification = "The operators are what is under test here, and Assert.NotNull would never reach them.")]
        [Fact]
        public void Equality_RejectsNothing()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act & Assert
            Assert.False(opened.Equals(other: null));
            Assert.False(opened.IsSameProcess(null));
            Assert.False(opened == null);
            Assert.True(opened != null);
        }

        /// <summary>
        /// Verifies that a plain process for the same process is found to be the same process, which is what makes
        /// the comparison usable from PowerShell, where equality is reached and an operator never is.
        /// </summary>
        [Fact]
        public void Equality_FindsAPlainProcessForTheSameProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act & Assert
            Assert.True(opened.IsSameProcess(current));
            Assert.True(opened.Equals(current));
        }

        /// <summary>
        /// Verifies that the comparison against a plain process is one-sided, which is asserted rather than left to
        /// be discovered: a plain process compares by reference and cannot be taught otherwise, so it never finds one
        /// of these equal however this finds it.
        /// </summary>
        [Fact]
        public void Equality_IsOneSidedAgainstAPlainProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act & Assert: this way round yes, that way round no
            Assert.True(opened.Equals(current));
            Assert.False(current.Equals(opened));

            // ... and a plain process hashes by reference
            Assert.Equal(RuntimeHelpers.GetHashCode(current), current.GetHashCode());
        }

        /// <summary>
        /// Verifies that a process opened from a snapshot entry names itself from that entry, as the framework would name it,
        /// both once its process has exited and once it has been disposed of.
        /// </summary>
        /// <remarks>The framework enumerates every process for the name, and on .NET Framework throws if it first does so once
        /// the process has exited.</remarks>
        [Fact]
        public void ToString_NamesAProcessFromTheEntryItWasOpenedFrom()
        {
            // Arrange: a PING opened from the snapshot, ended either way before anything asks its name
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            SystemProcessInformation entry;
            ValueProcess opened;
            try
            {
                entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)child.Id);
                opened = ValueProcess.GetProcessBySystemProcessInformation(entry);
            }
            finally
            {
                child.Kill();
                _ = child.WaitForExit(30_000);
            }

            // Act
            string whileHeld = opened.ToString();
            opened.Dispose();
            string onceDisposed = opened.ToString();

            // Assert
            string expected = $"{typeof(ValueProcess)} ({entry.ProcessName})";
            Assert.Equal(expected, whileHeld);
            Assert.Equal(expected, onceDisposed);
        }

        /// <summary>
        /// Verifies that a process opened by its identifier names its type alone, rather than enumerating every process for
        /// its name.
        /// </summary>
        [Fact]
        public void ToString_NamesOnlyTheTypeOfAProcessOpenedByIdentifier()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act & Assert
            Assert.Equal(typeof(ValueProcess).ToString(), opened.ToString());
        }

        /// <summary>
        /// Verifies that a process refusing every wider set of rights is opened to query limited information alone.
        /// </summary>
        [Fact]
        public void GetProcessWithMaximumAccessRights_FallsBackToQueryingLimitedInformationAlone()
        {
            // Arrange: an opener refusing all but the last set of rights
            using Process current = Process.GetCurrentProcess();
            List<PROCESS_ACCESS_RIGHTS> asked = [];
            ValueProcess Open(uint processId, PROCESS_ACCESS_RIGHTS rights)
            {
                asked.Add(rights);
                return rights is PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION ? ValueProcess.GetProcessById(processId, rights) : throw new UnauthorizedAccessException("Refused by the test's opener.");
            }

            // Act
            using ValueProcess opened = ValueProcess.GetProcessWithMaximumAccessRights<uint>(Open, (uint)current.Id);

            // Assert
            Assert.Equal(current.Id, opened.Id);
            Assert.Equal(3, asked.Count);
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, asked[2]);
        }

        /// <summary>
        /// Verifies that a process refusing every set of rights has the last refusal thrown.
        /// </summary>
        [Fact]
        public void GetProcessWithMaximumAccessRights_ThrowsTheLastRefusal()
        {
            // Act & Assert: an opener refusing everything, naming what it was asked for
            UnauthorizedAccessException thrown = Assert.Throws<UnauthorizedAccessException>(static () => ValueProcess.GetProcessWithMaximumAccessRights<uint>(static (_, rights) => throw new UnauthorizedAccessException(((uint)rights).ToString(CultureInfo.InvariantCulture)), 4));
            Assert.Equal(((uint)PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION).ToString(CultureInfo.InvariantCulture), thrown.Message);
        }

        /// <summary>
        /// Verifies that a process disposed of is not walked up from, even where its parent is known without the handle.
        /// </summary>
        [Fact]
        public void GetParents_RefusesADisposedProcess()
        {
            // Arrange: opened from a snapshot entry that knows the parent
            using Process current = Process.GetCurrentProcess();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)current.Id);
            ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(() => opened.GetParents().FirstOrDefault());
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not walked
        /// up from either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void GetParents_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange: opened from a snapshot entry that knows the parent
            using Process current = Process.GetCurrentProcess();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)current.Id);
            using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.GetParents().FirstOrDefault());
        }

        /// <summary>
        /// Verifies that disposing of one closes the handle it was given, so that nothing has to be closed twice or
        /// is left open by the caller.
        /// </summary>
        [Fact]
        public void Dispose_ClosesTheHandleItWasGiven()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);
            SafeProcessHandle handle = opened.SafeHandle;
            Assert.False(handle.IsClosed);

            // Act
            opened.Dispose();

            // Assert
            Assert.True(handle.IsClosed);
        }

        /// <summary>
        /// Verifies that disposing of one lets the identifier of a process that has ended go, as nothing of it holds the
        /// process then.
        /// </summary>
        /// <remarks>Shown against a control that nothing holds, whose identifier going shows that Windows would have freed
        /// one by then.</remarks>
        [Fact]
        public void Dispose_ReleasesTheIdentifier()
        {
            // Arrange: two processes that have ended, one of them held by this alone
            using SuspendedProcess subject = SuspendedProcess.Start();
            using SuspendedProcess control = SuspendedProcess.Start();
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            _ = NativeMethods.TerminateProcess(control.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(control.Handle, 30_000));
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id);
            subject.Dispose();
            control.Dispose();

            // Act
            opened.Dispose();

            // Assert: once the control's identifier has gone, this one's goes too
            Assert.SkipUnless(SpinWait.SpinUntil(() => !CanOpen(control.Id), TimeSpan.FromSeconds(30)), "Something else held the exited control process throughout.");
            Assert.True(SpinWait.SpinUntil(() => !CanOpen(subject.Id), TimeSpan.FromSeconds(5)), "The identifier was still held once this was disposed of.");
        }

        /// <summary>
        /// Verifies that closing and then disposing of this, twice over, raises <see cref="Component.Disposed"/> as often as
        /// it does for a <see cref="Process"/>, which differs between runtimes.
        /// </summary>
        /// <remarks>The base is marked disposed of from the outset, which would otherwise make it pass over its own disposal,
        /// which on .NET Framework is where the event is raised.</remarks>
        [Fact]
        public void Dispose_RaisesDisposedAsTheBaseDoes()
        {
            // Arrange
            using Process plain = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(plain.Id);
            int plainRaised = 0;
            int openedRaised = 0;
            plain.Disposed += (_, _) => plainRaised++;
            opened.Disposed += (_, _) => openedRaised++;

            // Act
            plain.Close();
            plain.Dispose();
            plain.Dispose();
            opened.Close();
            opened.Dispose();
            opened.Dispose();

            // Assert
            Assert.Equal(plainRaised, openedRaised);
        }

        /// <summary>
        /// Verifies that the identifier of a process that has ended stays its own while this is held, though the handle this
        /// was opened with has been closed under it and nothing else holds the process.
        /// </summary>
        /// <remarks>Shown against a control that nothing holds, whose identifier going shows that Windows would have freed
        /// one by then.</remarks>
        [Fact]
        public void SafeHandle_ClosedUnderItLeavesTheIdentifierPinned()
        {
            // Arrange: two processes that have ended, one of them held by this alone
            using SuspendedProcess subject = SuspendedProcess.Start();
            using SuspendedProcess control = SuspendedProcess.Start();
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            _ = NativeMethods.TerminateProcess(control.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(control.Handle, 30_000));
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id);
            subject.Dispose();
            control.Dispose();

            // Act
            opened.SafeHandle.Dispose();

            // Assert: once the control's identifier has gone, this one's still opens as the same process
            Assert.SkipUnless(SpinWait.SpinUntil(() => !CanOpen(control.Id), TimeSpan.FromSeconds(30)), "Something else held the exited control process throughout.");
            Assert.False(SpinWait.SpinUntil(() => !CanOpen(subject.Id), TimeSpan.FromSeconds(2)), "The identifier was let go while this was held.");
            using ValueProcess reopened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            Assert.Equal(opened.StartTime, reopened.StartTime);
        }

        /// <summary>
        /// Verifies that the operators answer the same either way round, which the comparison itself cannot.
        /// </summary>
        [Fact]
        public void Operators_CompareWithAPlainProcessEitherWayRound()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act & Assert
            Assert.True(opened == current);
            Assert.True(current == opened);
            Assert.False(opened != current);
            Assert.False(current != opened);
        }

        /// <summary>
        /// Verifies that the rights a handle was opened with are the rights reported back for it.
        /// </summary>
        /// <remarks>
        /// Asked of the kernel rather than remembered from the open, which is the point: a caller handed
        /// a handle by somebody else has no other way to find out what it may do with it, and attempting
        /// an operation to find out is the thing this exists to avoid.
        /// </remarks>
        [Fact]
        public void GetProcessAccessRights_ReportsWhatTheHandleWasOpenedWith()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using SafeProcessHandle handle = current.SafeHandle;

            // Act
            PROCESS_ACCESS_RIGHTS rights = ValueProcess.GetProcessAccessRights(handle);

            // Assert: the framework opens its own process handle for everything, so querying is included
            Assert.NotEqual(default, rights);
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, rights & PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
        }

        /// <summary>
        /// Verifies that a process opened only to be queried that ended with 259, the exit code a running process reports
        /// too, gives that exit code, where the base cannot tell it from one still running.
        /// </summary>
        [Fact]
        public void ExitCode_GivesTheExitCodeOfAProcessOpenedOnlyToQueryThatEndedWith259()
        {
            // Arrange: a process that has ended with 259, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 259") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            Assert.Equal(259, opened.ExitCode);
        }

        /// <summary>
        /// Verifies that a running process opened only to be queried gives no exit code, as it has none yet.
        /// </summary>
        [Fact]
        public void ExitCode_RefusesARunningProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => _ = opened.ExitCode);
        }

        /// <summary>
        /// Verifies that a process on its way out, which has its exit code but has not yet signalled, gives no exit code until
        /// it has gone, though the base, which goes by the exit code, gives it.
        /// </summary>
        /// <remarks>Held there by debugging the process, whose events reach only the thread that started it, so this stays
        /// synchronous.</remarks>
        [Fact]
        public void ExitCode_RefusesAProcessOnItsWayOut()
        {
            // Arrange: a process ended with an exit code of its own that has not yet signalled
            using ExitingProcess subject = ExitingProcess.Start(7);
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            Process asTheBase = opened;

            // Act & Assert: not yet, where the base already gives it
            _ = Assert.Throws<InvalidOperationException>(() => _ = opened.ExitCode);
            Assert.Equal(7, asTheBase.ExitCode);
        }

        /// <summary>
        /// Verifies that a process that can be waited on gives the exit code it ended with once it has gone.
        /// </summary>
        [Fact]
        public void ExitCode_GivesTheExitCodeOnceTheProcessHasGone()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            Assert.Equal(7, opened.ExitCode);
        }

        /// <summary>
        /// Verifies that a process disposed of gives no exit code, since the handle it would be read through has been closed.
        /// </summary>
        [Fact]
        public void ExitCode_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ExitCode);
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, gives no exit code
        /// either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void ExitCode_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ExitCode);
        }

        /// <summary>
        /// Verifies that a running process opened only to be queried is told to be running, though its exit code of 259
        /// could also mean it ended with that, since it is still in the process snapshot.
        /// </summary>
        [Fact]
        public void HasExited_AnswersForARunningProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            Assert.False(opened.HasExited);
        }

        /// <summary>
        /// Verifies that a process opened only to be queried that ended with 259, the exit code a running process reports
        /// too, is told to have exited, since it has left the process snapshot though a handle still holds it.
        /// </summary>
        [Fact]
        public void HasExited_TellsAProcessOpenedOnlyToQueryThatEndedWith259HasEnded()
        {
            // Arrange: a process that has ended with 259, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 259") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");

            // Act
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Assert
            Assert.True(opened.HasExited);
        }

        /// <summary>
        /// Verifies that a process opened only to be queried is told to have exited by an exit code other than 259, which
        /// no running process reports.
        /// </summary>
        [Fact]
        public void HasExited_TellsAProcessOpenedOnlyToQueryHasEndedFromItsExitCode()
        {
            // Arrange: a process ended with 7 and held at its exit, still listed among the running ones
            using ExitingProcess subject = ExitingProcess.Start(7);
            Assert.Contains(SystemProcessInformation.Enumerate(), entry => entry.ProcessId == subject.Id);

            // Act
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Assert
            Assert.True(opened.HasExited);
        }

        /// <summary>
        /// Verifies that a process opened to be waited on answers for its state both while it runs and once it has gone.
        /// </summary>
        [Fact]
        public void HasExited_FollowsTheProcessFromRunningToGone()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

                // Act & Assert
                Assert.False(opened.HasExited);
                child.Kill();
                Assert.True(opened.WaitForExit(30000), "The process did not end.");
                Assert.True(opened.HasExited);
            }
            finally
            {
                if (!child.WaitForExit(0))
                {
                    child.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a process on its way out, which has its exit code but has not yet signalled, is not told to have
        /// exited where it can be waited on, though the base, which goes by the exit code, says it has.
        /// </summary>
        /// <remarks>Held there by debugging the process, whose events reach only the thread that started it, so this stays
        /// synchronous.</remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "The base's answer is what this one is compared against.")]
        [Fact]
        public void HasExited_WaitsForAProcessOnItsWayOutToSignal()
        {
            // Arrange: a process ended with an exit code of its own that has not yet signalled
            using ExitingProcess subject = ExitingProcess.Start(7);
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            Process asTheBase = opened;
            Assert.Equal(WAIT_EVENT.WAIT_TIMEOUT, NativeMethods.WaitForSingleObject(subject.Handle, 0));

            // Act
            bool hasExited = opened.HasExited;

            // Assert: not yet, where the base already says it has
            Assert.False(hasExited);
            Assert.True(asTheBase.HasExited);
        }

        /// <summary>
        /// Verifies that a process that has exited raises <see cref="Process.Exited"/> once on being told so, as the base
        /// raises it when it is the one asked.
        /// </summary>
        [Fact]
        public void HasExited_RaisesExitedOnce()
        {
            // Arrange: a process that has ended and signalled, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 7") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            int raised = 0;
            opened.Exited += (_, _) => raised++;

            // Act
            bool first = opened.HasExited;
            bool second = opened.HasExited;

            // Assert
            Assert.True(first);
            Assert.True(second);
            Assert.Equal(1, raised);
        }

        /// <summary>
        /// Verifies that the handle is held open while the base is asked, so that disposing of it meanwhile cannot leave
        /// the base reading a value Windows has handed to something else.
        /// </summary>
        /// <remarks>Disposed of from <see cref="Process.Exited"/>, which the base raises while it is asked.</remarks>
        [Fact]
        public void HasExited_HoldsItsHandleOpenWhileTheBaseIsAsked()
        {
            // Arrange: a process that has ended and signalled, and a handler disposing of the handle while the base is asked
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 7") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            SafeProcessHandle handle = opened.SafeHandle;
            bool? closedWhileAsked = null;
            opened.Exited += (_, _) =>
            {
                handle.Dispose();
                closedWhileAsked = handle.IsClosed;
            };

            // Act
            bool hasExited = opened.HasExited;

            // Assert: still open while asked, closed once done with, and refused from then on
            Assert.True(hasExited);
            Assert.False(closedWhileAsked);
            Assert.True(handle.IsClosed);
            AssertRefusedAsDisposed(() => _ = opened.HasExited);
        }

        /// <summary>
        /// Verifies that a process disposed of is not asked whether it has exited, since the handle that would
        /// answer has been closed.
        /// </summary>
        [Fact]
        public void HasExited_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(() => _ = opened.HasExited);
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not asked
        /// whether it has exited either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void HasExited_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.HasExited);
        }

        /// <summary>
        /// Verifies that a process opened only to be queried that ended with 259 gives when it exited, where the base cannot
        /// tell it from one still running.
        /// </summary>
        [Fact]
        public void ExitTime_GivesTheExitTimeOfAProcessOpenedOnlyToQueryThatEndedWith259()
        {
            // Arrange: a process that has ended with 259, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 259") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(30000), "The process did not end.");
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert: as the framework reads it through the handle it holds
            Assert.Equal(child.ExitTime, opened.ExitTime);
        }

        /// <summary>
        /// Verifies that a running process opened only to be queried gives no exit time, as it has none yet.
        /// </summary>
        [Fact]
        public void ExitTime_RefusesARunningProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => _ = opened.ExitTime);
        }

        /// <summary>
        /// Verifies that a process on its way out, which has its exit code but has not yet signalled, gives no exit time until
        /// it has gone.
        /// </summary>
        /// <remarks>Held there by debugging the process, whose events reach only the thread that started it, so this stays
        /// synchronous.</remarks>
        [Fact]
        public void ExitTime_RefusesAProcessOnItsWayOut()
        {
            // Arrange: a process ended with an exit code of its own that has not yet signalled
            using ExitingProcess subject = ExitingProcess.Start(7);
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => _ = opened.ExitTime);
        }

        /// <summary>
        /// Verifies that a process that can be waited on gives when it exited once it has gone.
        /// </summary>
        [Fact]
        public void ExitTime_GivesTheExitTimeOnceTheProcessHasGone()
        {
            // Arrange: a process ended and waited for, kept from going by the handle the framework holds to it
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            child.Kill();
            Assert.True(child.WaitForExit(30_000), "The process did not end.");

            // Act & Assert: as the framework reads it through the handle it holds
            Assert.Equal(child.ExitTime, opened.ExitTime);
        }

        /// <summary>
        /// Verifies that a process disposed of gives no exit time, since the handle it would be read through has been closed.
        /// </summary>
        [Fact]
        public void ExitTime_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ExitTime);
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, gives no exit time
        /// either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void ExitTime_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ExitTime);
        }

        /// <summary>
        /// Verifies that the handle's value is that of the handle this holds.
        /// </summary>
        [Fact]
        public void Handle_GivesTheValueOfTheHandleItHolds()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act & Assert
            Assert.Equal(opened.SafeHandle.DangerousGetHandle(), opened.Handle);
        }

        /// <summary>
        /// Verifies that the handle's value is refused once disposed of, since by then Windows may have handed it to
        /// something else.
        /// </summary>
        [Fact]
        public void Handle_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.Handle);
        }

        /// <summary>
        /// Verifies that the handle's value is refused once the handle was closed without disposing of it, however that was
        /// done.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void Handle_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.Handle);
        }

        /// <summary>
        /// Verifies that the maximum working set size of a process opened only to be queried is given on an MTA thread, as the framework set it,
        /// where the base refuses it there.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_GivesThatOfAProcessOpenedOnlyToQuery()
        {
            // Arrange: set through the framework, then opened only to be queried
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            using SuspendedProcess subject = SuspendedProcess.Start();
            using (Process asFramework = Process.GetProcessById((int)subject.Id))
            {
                asFramework.MaxWorkingSet = new IntPtr(1_048_576);
            }
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            Assert.Equal(new IntPtr(1_048_576), opened.MaxWorkingSet);
        }

        /// <summary>
        /// Verifies that the maximum working set size of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_RefusesAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.MaxWorkingSet);
        }

        /// <summary>
        /// Verifies that the maximum working set size of a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_RefusesADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.MaxWorkingSet);
        }

        /// <summary>
        /// Verifies that the maximum working set size of a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void MaxWorkingSet_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.MaxWorkingSet);
        }

        /// <summary>
        /// Verifies that the maximum working set size set is the one the framework then reads.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_SetsTheMaximumWorkingSetSize()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.MaxWorkingSet = new IntPtr(1_048_576);

            // Assert
            using Process asFramework = Process.GetProcessById((int)subject.Id);
            Assert.Equal(new IntPtr(1_048_576), asFramework.MaxWorkingSet);
        }

        /// <summary>
        /// Verifies that setting the maximum working set size of a process opened without the right to set its quota is refused alike on an MTA thread and
        /// on an STA thread, where the base refuses it with a different exception on each.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_RefusesToSetWithoutTheRight()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => opened.MaxWorkingSet = new IntPtr(1_048_576));
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.MaxWorkingSet = new IntPtr(1_048_576)));
        }

        /// <summary>
        /// Verifies that setting the maximum working set size of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_RefusesToSetForAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.MaxWorkingSet = new IntPtr(1_048_576));
        }

        /// <summary>
        /// Verifies that setting the maximum working set size of a process disposed of is refused, since the handle it would be set through has
        /// been closed.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_RefusesToSetForADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.MaxWorkingSet = new IntPtr(1_048_576));
        }

        /// <summary>
        /// Verifies that setting the maximum working set size of a process whose handle was closed without disposing of it, however that was done,
        /// is refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void MaxWorkingSet_RefusesToSetForAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.MaxWorkingSet = new IntPtr(1_048_576));
        }

        /// <summary>
        /// Verifies that setting a maximum working set size below the minimum is refused, as the base refuses it.
        /// </summary>
        [Fact]
        public void MaxWorkingSet_RefusesAMaximumBelowTheMinimum()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);
            IntPtr tooSmall = (IntPtr)((long)opened.MinWorkingSet - 4096);

            // Act & Assert
            ArgumentException exception = Assert.Throws<ArgumentException>(() => opened.MaxWorkingSet = tooSmall);
            Assert.Equal("value", exception.ParamName);
        }

        /// <summary>
        /// Verifies that a 32-bit caller is given a maximum working set size of 2 GB or more as the framework gives it, which is
        /// negative once it is held in a 32-bit <see cref="IntPtr"/>.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task MaxWorkingSet_GivesALimitOfTwoGigabytesOrMoreToA32BitCallerAsync()
        {
            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync(WorkingSetLimitsOverTwoGigabytesScript).ConfigureAwait(true);

            // Assert: read as "min|max|framework min|framework max", with 3 GB as the framework holds it
            Assert.True(result.Value is not null, result.Describe());
            string[] limits = result.Value.Split('|');
            Assert.Equal("-1073741824", limits[3]);
            Assert.Equal(limits[3], limits[1]);
        }

        /// <summary>
        /// Verifies that the minimum working set size of a process opened only to be queried is given on an MTA thread, as the framework set it,
        /// where the base refuses it there.
        /// </summary>
        [Fact]
        public void MinWorkingSet_GivesThatOfAProcessOpenedOnlyToQuery()
        {
            // Arrange: set through the framework, then opened only to be queried
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            using SuspendedProcess subject = SuspendedProcess.Start();
            using (Process asFramework = Process.GetProcessById((int)subject.Id))
            {
                asFramework.MinWorkingSet = new IntPtr(102_400);
            }
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            Assert.Equal(new IntPtr(102_400), opened.MinWorkingSet);
        }

        /// <summary>
        /// Verifies that the minimum working set size of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void MinWorkingSet_RefusesAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.MinWorkingSet);
        }

        /// <summary>
        /// Verifies that the minimum working set size of a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void MinWorkingSet_RefusesADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.MinWorkingSet);
        }

        /// <summary>
        /// Verifies that the minimum working set size of a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void MinWorkingSet_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.MinWorkingSet);
        }

        /// <summary>
        /// Verifies that the minimum working set size set is the one the framework then reads.
        /// </summary>
        [Fact]
        public void MinWorkingSet_SetsTheMinimumWorkingSetSize()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.MinWorkingSet = new IntPtr(102_400);

            // Assert
            using Process asFramework = Process.GetProcessById((int)subject.Id);
            Assert.Equal(new IntPtr(102_400), asFramework.MinWorkingSet);
        }

        /// <summary>
        /// Verifies that setting the minimum working set size of a process opened without the right to set its quota is refused alike on an MTA thread and
        /// on an STA thread, where the base refuses it with a different exception on each.
        /// </summary>
        [Fact]
        public void MinWorkingSet_RefusesToSetWithoutTheRight()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => opened.MinWorkingSet = new IntPtr(102_400));
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.MinWorkingSet = new IntPtr(102_400)));
        }

        /// <summary>
        /// Verifies that setting the minimum working set size of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void MinWorkingSet_RefusesToSetForAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.MinWorkingSet = new IntPtr(102_400));
        }

        /// <summary>
        /// Verifies that setting the minimum working set size of a process disposed of is refused, since the handle it would be set through has
        /// been closed.
        /// </summary>
        [Fact]
        public void MinWorkingSet_RefusesToSetForADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.MinWorkingSet = new IntPtr(102_400));
        }

        /// <summary>
        /// Verifies that setting the minimum working set size of a process whose handle was closed without disposing of it, however that was done,
        /// is refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void MinWorkingSet_RefusesToSetForAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.MinWorkingSet = new IntPtr(102_400));
        }

        /// <summary>
        /// Verifies that setting a minimum working set size above the maximum is refused, as the base refuses it.
        /// </summary>
        [Fact]
        public void MinWorkingSet_RefusesAMinimumAboveTheMaximum()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);
            IntPtr tooLarge = (IntPtr)((long)opened.MaxWorkingSet + 4096);

            // Act & Assert
            ArgumentException exception = Assert.Throws<ArgumentException>(() => opened.MinWorkingSet = tooLarge);
            Assert.Equal("value", exception.ParamName);
        }

        /// <summary>
        /// Verifies that a negative minimum working set size is handed to Windows to refuse, as the base hands it, rather
        /// than refused on its way there.
        /// </summary>
        [Fact]
        public void MinWorkingSet_HandsANegativeMinimumToWindowsToRefuse()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act & Assert
            ArgumentException exception = Assert.Throws<ArgumentException>(() => opened.MinWorkingSet = new IntPtr(-1));
            Win32Exception inner = Assert.IsType<Win32Exception>(exception.InnerException);
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_PARAMETER, inner.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a 32-bit caller is given the minimum working set size of a process whose maximum is 2 GB or more, as
        /// the framework gives it, where reading the two together would otherwise fail on the maximum.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task MinWorkingSet_GivesThatOfAProcessWhoseMaximumIsTwoGigabytesOrMoreToA32BitCallerAsync()
        {
            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync(WorkingSetLimitsOverTwoGigabytesScript).ConfigureAwait(true);

            // Assert: read as "min|max|framework min|framework max", with 1 MB as the minimum asked for
            Assert.True(result.Value is not null, result.Describe());
            string[] limits = result.Value.Split('|');
            Assert.Equal("1048576", limits[2]);
            Assert.Equal(limits[2], limits[0]);
        }

        /// <summary>
        /// Verifies that the priority boosting of a process opened only to be queried is given on an MTA thread, as the framework set it,
        /// where the base refuses it there.
        /// </summary>
        [Fact]
        public void PriorityBoostEnabled_GivesThatOfAProcessOpenedOnlyToQuery()
        {
            // Arrange: set through the framework, then opened only to be queried
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            using SuspendedProcess subject = SuspendedProcess.Start();
            using (Process asFramework = Process.GetProcessById((int)subject.Id))
            {
                asFramework.PriorityBoostEnabled = false;
            }
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            Assert.False(opened.PriorityBoostEnabled);
        }

        /// <summary>
        /// Verifies that the priority boosting of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void PriorityBoostEnabled_RefusesAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.PriorityBoostEnabled);
        }

        /// <summary>
        /// Verifies that the priority boosting of a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void PriorityBoostEnabled_RefusesADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.PriorityBoostEnabled);
        }

        /// <summary>
        /// Verifies that the priority boosting of a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void PriorityBoostEnabled_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.PriorityBoostEnabled);
        }

        /// <summary>
        /// Verifies that the priority boosting set is the one the framework then reads.
        /// </summary>
        [Fact]
        public void PriorityBoostEnabled_SetsWhetherPriorityIsBoosted()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);

            // Act
            opened.PriorityBoostEnabled = false;

            // Assert
            using Process asFramework = Process.GetProcessById((int)subject.Id);
            Assert.False(asFramework.PriorityBoostEnabled);
        }

        /// <summary>
        /// Verifies that setting the priority boosting of a process opened without the right to set its information is refused alike on an MTA thread and
        /// on an STA thread, where the base refuses it with a different exception on each.
        /// </summary>
        [Fact]
        public void PriorityBoostEnabled_RefusesToSetWithoutTheRight()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => opened.PriorityBoostEnabled = false);
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.PriorityBoostEnabled = false));
        }

        /// <summary>
        /// Verifies that setting the priority boosting of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void PriorityBoostEnabled_RefusesToSetForAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.PriorityBoostEnabled = false);
        }

        /// <summary>
        /// Verifies that setting the priority boosting of a process disposed of is refused, since the handle it would be set through has
        /// been closed.
        /// </summary>
        [Fact]
        public void PriorityBoostEnabled_RefusesToSetForADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.PriorityBoostEnabled = false);
        }

        /// <summary>
        /// Verifies that setting the priority boosting of a process whose handle was closed without disposing of it, however that was done,
        /// is refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void PriorityBoostEnabled_RefusesToSetForAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.PriorityBoostEnabled = false);
        }

        /// <summary>
        /// Verifies that the priority class of a process opened only to be queried is given on an MTA thread, as the framework set it,
        /// where the base refuses it there.
        /// </summary>
        [Fact]
        public void PriorityClass_GivesThatOfAProcessOpenedOnlyToQuery()
        {
            // Arrange: set through the framework, then opened only to be queried
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            using SuspendedProcess subject = SuspendedProcess.Start();
            using (Process asFramework = Process.GetProcessById((int)subject.Id))
            {
                asFramework.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            Assert.Equal(ProcessPriorityClass.BelowNormal, opened.PriorityClass);
        }

        /// <summary>
        /// Verifies that the priority class of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void PriorityClass_RefusesAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.PriorityClass);
        }

        /// <summary>
        /// Verifies that the priority class of a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void PriorityClass_RefusesADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.PriorityClass);
        }

        /// <summary>
        /// Verifies that the priority class of a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void PriorityClass_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.PriorityClass);
        }

        /// <summary>
        /// Verifies that the priority class set is the one the framework then reads.
        /// </summary>
        [Fact]
        public void PriorityClass_SetsThePriorityClass()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);

            // Act
            opened.PriorityClass = ProcessPriorityClass.BelowNormal;

            // Assert
            using Process asFramework = Process.GetProcessById((int)subject.Id);
            Assert.Equal(ProcessPriorityClass.BelowNormal, asFramework.PriorityClass);
        }

        /// <summary>
        /// Verifies that setting the priority class of a process opened without the right to set its information is refused alike on an MTA thread and
        /// on an STA thread, where the base refuses it with a different exception on each.
        /// </summary>
        [Fact]
        public void PriorityClass_RefusesToSetWithoutTheRight()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => opened.PriorityClass = ProcessPriorityClass.BelowNormal);
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.PriorityClass = ProcessPriorityClass.BelowNormal));
        }

        /// <summary>
        /// Verifies that setting the priority class of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void PriorityClass_RefusesToSetForAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.PriorityClass = ProcessPriorityClass.BelowNormal);
        }

        /// <summary>
        /// Verifies that setting the priority class of a process disposed of is refused, since the handle it would be set through has
        /// been closed.
        /// </summary>
        [Fact]
        public void PriorityClass_RefusesToSetForADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.PriorityClass = ProcessPriorityClass.BelowNormal);
        }

        /// <summary>
        /// Verifies that setting the priority class of a process whose handle was closed without disposing of it, however that was done,
        /// is refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void PriorityClass_RefusesToSetForAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.PriorityClass = ProcessPriorityClass.BelowNormal);
        }

        /// <summary>
        /// Verifies that setting a value that is not a priority class is refused, as the base refuses it.
        /// </summary>
        [Fact]
        public void PriorityClass_RefusesAValueThatIsNotAPriorityClass()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<InvalidEnumArgumentException>(() => opened.PriorityClass = (ProcessPriorityClass)1);
        }

        /// <summary>
        /// Verifies that the processor time used in kernel mode is what the framework reads for the process, for one opened only to be queried.
        /// </summary>
        [Fact]
        public void PrivilegedProcessorTime_GivesWhatTheProcessUsed()
        {
            // Arrange: an exited process that used processor time in both modes
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c (for /l %i in (1,1,100000) do @if %i==0 ver) & (for /l %i in (1,1,15000) do @if not exist %ComSpec% ver)") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(60_000), "The process did not end.");
            Assert.Equal(0, child.ExitCode);
            Assert.NotEqual(TimeSpan.Zero, child.UserProcessorTime);
            Assert.NotEqual(TimeSpan.Zero, child.PrivilegedProcessorTime);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert: as the framework reads it through the handle it holds
            Assert.Equal(child.PrivilegedProcessorTime, opened.PrivilegedProcessorTime);
        }

        /// <summary>
        /// Verifies that the processor time used in kernel mode by a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void PrivilegedProcessorTime_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.PrivilegedProcessorTime);
        }

        /// <summary>
        /// Verifies that the processor time used in kernel mode by a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void PrivilegedProcessorTime_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.PrivilegedProcessorTime);
        }

        /// <summary>
        /// Verifies that a process opened by its identifier refuses to give its name once disposed of, since that would
        /// then be asked of the base class, which has stopped answering for it.
        /// </summary>
        [Fact]
        public void ProcessName_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ProcessName);
        }

        /// <summary>
        /// Verifies that a process opened by its identifier whose handle was closed without disposing of it, however that
        /// was done, refuses to give its name too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void ProcessName_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ProcessName);
        }

        /// <summary>
        /// Verifies that the processor affinity of a process opened only to be queried is given on an MTA thread, as the framework set it,
        /// where the base refuses it there.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_GivesThatOfAProcessOpenedOnlyToQuery()
        {
            // Arrange: set through the framework, then opened only to be queried
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            using SuspendedProcess subject = SuspendedProcess.Start();
            using (Process asFramework = Process.GetProcessById((int)subject.Id))
            {
                asFramework.ProcessorAffinity = new IntPtr(1);
            }
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            Assert.Equal(new IntPtr(1), opened.ProcessorAffinity);
        }

        /// <summary>
        /// Verifies that the processor affinity of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_RefusesAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.ProcessorAffinity);
        }

        /// <summary>
        /// Verifies that the processor affinity of a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_RefusesADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ProcessorAffinity);
        }

        /// <summary>
        /// Verifies that the processor affinity of a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void ProcessorAffinity_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ProcessorAffinity);
        }

        /// <summary>
        /// Verifies that the processor affinity set is the one the framework then reads.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_SetsTheProcessorAffinity()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);

            // Act
            opened.ProcessorAffinity = new IntPtr(1);

            // Assert
            using Process asFramework = Process.GetProcessById((int)subject.Id);
            Assert.Equal(new IntPtr(1), asFramework.ProcessorAffinity);
        }

        /// <summary>
        /// Verifies that setting the processor affinity of a process opened without the right to set its information is refused alike on an MTA thread and
        /// on an STA thread, where the base refuses it with a different exception on each.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_RefusesToSetWithoutTheRight()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => opened.ProcessorAffinity = new IntPtr(1));
            StaThread.Run(() => _ = Assert.Throws<UnauthorizedAccessException>(() => opened.ProcessorAffinity = new IntPtr(1)));
        }

        /// <summary>
        /// Verifies that setting the processor affinity of a process that has exited is refused.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_RefusesToSetForAProcessThatHasExited()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);
            _ = NativeMethods.TerminateProcess(subject.Handle, 7);
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => opened.ProcessorAffinity = new IntPtr(1));
        }

        /// <summary>
        /// Verifies that setting the processor affinity of a process disposed of is refused, since the handle it would be set through has
        /// been closed.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_RefusesToSetForADisposedProcess()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.ProcessorAffinity = new IntPtr(1));
        }

        /// <summary>
        /// Verifies that setting the processor affinity of a process whose handle was closed without disposing of it, however that was done,
        /// is refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void ProcessorAffinity_RefusesToSetForAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.ProcessorAffinity = new IntPtr(1));
        }

        /// <summary>
        /// Verifies that a processor affinity with its top bit set is handed to Windows to refuse, as the base hands it,
        /// rather than refused on its way there.
        /// </summary>
        [Fact]
        public void ProcessorAffinity_HandsAMaskWithItsTopBitSetToWindowsToRefuse()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION);
            _ = NativeMethods.GetProcessAffinityMask(subject.Handle, out _, out nuint systemAffinityMask);
            Assert.SkipWhen(Unsafe.As<nuint, nint>(ref systemAffinityMask) < 0, "Requires a machine without a processor for the mask's top bit, so that Windows refuses the mask.");

            // Act & Assert
            ArgumentException exception = Assert.Throws<ArgumentException>(() => opened.ProcessorAffinity = new IntPtr(-1));
            Win32Exception inner = Assert.IsType<Win32Exception>(exception.InnerException);
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_PARAMETER, inner.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a process opened by its identifier refuses to give its session once disposed of, since that would
        /// then be asked of the base class, which has stopped answering for it.
        /// </summary>
        [Fact]
        public void SessionId_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.SessionId);
        }

        /// <summary>
        /// Verifies that a process opened by its identifier whose handle was closed without disposing of it, however that
        /// was done, refuses to give its session too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void SessionId_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.SessionId);
        }

        /// <summary>
        /// Verifies that the start time kept is the one the framework reports for the same process, since that is
        /// what a caller holds an entry up against to tell that it opened the process it meant to.
        /// </summary>
        [Fact]
        public void StartTime_MatchesWhatTheFrameworkReports()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Assert
            Assert.Equal(current.StartTime, opened.StartTime);
        }

        /// <summary>
        /// Verifies that the processor time used in all is what the framework reads for the process, for one opened only to be queried.
        /// </summary>
        [Fact]
        public void TotalProcessorTime_GivesWhatTheProcessUsed()
        {
            // Arrange: an exited process that used processor time in both modes
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c (for /l %i in (1,1,100000) do @if %i==0 ver) & (for /l %i in (1,1,15000) do @if not exist %ComSpec% ver)") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(60_000), "The process did not end.");
            Assert.Equal(0, child.ExitCode);
            Assert.NotEqual(TimeSpan.Zero, child.UserProcessorTime);
            Assert.NotEqual(TimeSpan.Zero, child.PrivilegedProcessorTime);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert: as the framework reads it through the handle it holds
            Assert.Equal(child.TotalProcessorTime, opened.TotalProcessorTime);
        }

        /// <summary>
        /// Verifies that the processor time used in all by a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void TotalProcessorTime_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.TotalProcessorTime);
        }

        /// <summary>
        /// Verifies that the processor time used in all by a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void TotalProcessorTime_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.TotalProcessorTime);
        }

        /// <summary>
        /// Verifies that the processor time used in user mode is what the framework reads for the process, for one opened only to be queried.
        /// </summary>
        [Fact]
        public void UserProcessorTime_GivesWhatTheProcessUsed()
        {
            // Arrange: an exited process that used processor time in both modes
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c (for /l %i in (1,1,100000) do @if %i==0 ver) & (for /l %i in (1,1,15000) do @if not exist %ComSpec% ver)") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            Assert.True(child.WaitForExit(60_000), "The process did not end.");
            Assert.Equal(0, child.ExitCode);
            Assert.NotEqual(TimeSpan.Zero, child.UserProcessorTime);
            Assert.NotEqual(TimeSpan.Zero, child.PrivilegedProcessorTime);
            using ValueProcess opened = ValueProcess.GetProcessById((uint)child.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert: as the framework reads it through the handle it holds
            Assert.Equal(child.UserProcessorTime, opened.UserProcessorTime);
        }

        /// <summary>
        /// Verifies that the processor time used in user mode by a process disposed of is refused, since the handle it would be read through has been
        /// closed.
        /// </summary>
        [Fact]
        public void UserProcessorTime_RefusesADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.UserProcessorTime);
        }

        /// <summary>
        /// Verifies that the processor time used in user mode by a process whose handle was closed without disposing of it, however that was done, is
        /// refused too.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void UserProcessorTime_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById(current.Id);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.UserProcessorTime);
        }

        /// <summary>
        /// Verifies that raising <see cref="Process.Exited"/> cannot be turned on for a process opened only to be queried,
        /// whose wait the base cannot make, while turning it off is left alone.
        /// </summary>
        /// <remarks>On .NET the wait the base would register fails on the thread pool and ends the test host; on .NET
        /// Framework it never signals.</remarks>
        [Fact]
        public void EnableRaisingEvents_RefusesToTurnOnForAProcessOpenedOnlyToQuery()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

            // Act & Assert
            opened.EnableRaisingEvents = false;
            _ = Assert.Throws<UnauthorizedAccessException>(() => opened.EnableRaisingEvents = true);
            Assert.False(opened.EnableRaisingEvents);
        }

        /// <summary>
        /// Verifies that a process that can be waited on raises <see cref="Process.Exited"/> through the base's own wait once
        /// raising it is turned on, without anything asking whether it has exited.
        /// </summary>
        [Fact]
        public void EnableRaisingEvents_RaisesExitedForAProcessThatCanBeWaitedOn()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            using ManualResetEventSlim raised = new();
            opened.Exited += (_, _) => raised.Set();

            // Act
            opened.EnableRaisingEvents = true;
            _ = NativeMethods.TerminateProcess(subject.Handle, 0);

            // Assert
            Assert.True(opened.EnableRaisingEvents);
            Assert.True(raised.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "Exited was not raised.");
        }

        /// <summary>
        /// Verifies that raising <see cref="Process.Exited"/> cannot be turned on once this has been disposed of, since the
        /// handle the base would wait on has been closed.
        /// </summary>
        [Fact]
        public void EnableRaisingEvents_RefusesToTurnOnForADisposedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            opened.Dispose();

            // Assert
            AssertRefusedAsDisposed(() => opened.EnableRaisingEvents = true);
        }

        /// <summary>
        /// Verifies that raising <see cref="Process.Exited"/> cannot be turned on for a process whose handle was closed
        /// without disposing of it, however that was done.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void EnableRaisingEvents_RefusesToTurnOnForAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.GetProcessById((uint)current.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => opened.EnableRaisingEvents = true);
        }

        /// <summary>
        /// Verifies that the owner reported for this process is the identity it is running as.
        /// </summary>
        [Fact]
        public void OwnerSid_ReportsTheCurrentIdentity()
        {
            // Arrange
            using ValueProcess current = ValueProcess.GetCurrentProcess();
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();

            // Act
            SecurityIdentifier fromProcess = current.OwnerSid;

            // Assert
            Assert.Equal(identity.User, fromProcess);
        }

        /// <summary>
        /// Verifies that a process disposed of is not asked for its owner, which is read from its token through the
        /// handle.
        /// </summary>
        [Fact]
        public void OwnerSid_RefusesADisposedProcess()
        {
            // Arrange
            ValueProcess opened = ValueProcess.GetCurrentProcess();

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(() => _ = opened.OwnerSid);
        }

        /// <summary>
        /// Verifies that a process whose handle was closed without disposing of it, however that was done, is not asked
        /// for its owner either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void OwnerSid_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using ValueProcess opened = ValueProcess.GetCurrentProcess();

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.OwnerSid);
        }

        /// <summary>
        /// Verifies that the parent identifier a process reports agrees with the walk that finds it.
        /// </summary>
        [Fact]
        public void ParentId_AgreesWithTheWalk()
        {
            // Arrange
            using ValueProcess current = ValueProcess.GetCurrentProcess();

            // Act
            int fromProcess = current.ParentId;
            using ValueProcess? fromWalk = ProcessUtilities.GetParentProcess();

            // Assert
            Assert.NotNull(fromWalk);
            Assert.Equal(fromProcess, fromWalk.Id);
            Assert.True(fromProcess > 0, "Expected a parent process identifier.");
        }

        /// <summary>
        /// Verifies that a process opened by its identifier is not asked for its parent once disposed of, since that is
        /// read through the handle.
        /// </summary>
        [Fact]
        public void ParentId_RefusesADisposedProcess()
        {
            // Arrange
            ValueProcess opened = ValueProcess.GetCurrentProcess();

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(() => _ = opened.ParentId);
        }

        /// <summary>
        /// Verifies that a process opened by its identifier whose handle was closed without disposing of it, however that
        /// was done, is not asked for its parent either.
        /// </summary>
        /// <param name="route">How the handle was closed.</param>
        [Theory]
        [InlineData("Close")]
        [InlineData("Start")]
        [InlineData("SafeHandle.Dispose")]
        [InlineData("SafeHandle.SetHandleAsInvalid")]
        public void ParentId_RefusesAProcessWhoseHandleWasClosedOtherwise(string route)
        {
            // Arrange
            using ValueProcess opened = ValueProcess.GetCurrentProcess();

            // Act
            CloseHandleOtherwise(opened, route);

            // Assert
            AssertRefusedAsDisposed(() => _ = opened.ParentId);
        }

        /// <summary>
        /// Verifies that a process opened from a snapshot entry still answers for its parent once disposed of, since the
        /// entry recorded it.
        /// </summary>
        [Fact]
        public void ParentId_AnswersFromTheSnapshotEntryOnceDisposedOf()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)current.Id);
            ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

            // Act
            opened.Dispose();

            // Assert
            Assert.Equal((int)entry.ParentProcessId, opened.ParentId);
        }

        /// <summary>
        /// Determines whether any process has the given identifier, by opening it.
        /// </summary>
        /// <param name="processId">The identifier to open.</param>
        /// <returns><see langword="true"/> if a process with the identifier opened; <see langword="false"/> if none has it.</returns>
        private static bool CanOpen(uint processId)
        {
            try
            {
                NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, processId).Dispose();
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Finds the services process, which is protected, and which only an elevated caller can query.
        /// </summary>
        /// <returns>Its identifier.</returns>
        private static uint GetServicesProcessId()
        {
            return SystemProcessInformation.Get().Single(static entry => entry.ProcessName.Equals("services", StringComparison.OrdinalIgnoreCase)).ProcessId;
        }

        /// <summary>
        /// Finds a csrss process, which every session has and no unprivileged caller can open.
        /// </summary>
        /// <returns>The identifier of the first one the snapshot describes.</returns>
        private static uint GetCsrssProcessId()
        {
            return SystemProcessInformation.Get().First(static entry => entry.ProcessName.Equals("csrss", StringComparison.OrdinalIgnoreCase)).ProcessId;
        }

        /// <summary>
        /// Closes the handle a process holds without disposing of the process: by <see cref="Process.Close()"/>, by
        /// <see cref="Process.Start()"/> asked of the base, which closes it before refusing for want of a file name, or by
        /// disposing of or disowning <see cref="Process.SafeHandle"/>.
        /// </summary>
        /// <param name="process">The process whose handle to close.</param>
        /// <param name="route">Which of those to do: "Close", "Start", "SafeHandle.Dispose" or "SafeHandle.SetHandleAsInvalid".</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown for any other route.</exception>
        private static void CloseHandleOtherwise(ValueProcess process, string route)
        {
            SafeProcessHandle handle = process.SafeHandle;
            switch (route)
            {
                case "Close":
                    {
                        process.Close();
                        break;
                    }
                case "Start":
                    {
                        // Asked of the base, closing the handle before refusing.
                        Process asTheBase = process;
                        _ = Assert.Throws<InvalidOperationException>(() => asTheBase.Start());
                        break;
                    }
                case "SafeHandle.Dispose":
                    {
                        handle.Dispose();
                        break;
                    }
                case "SafeHandle.SetHandleAsInvalid":
                    {
                        // Disowned, which leaves the value open for whoever disowned it to close.
                        using SafeProcessHandle owner = new(handle.DangerousGetHandle(), ownsHandle: true);
                        handle.SetHandleAsInvalid();
                        break;
                    }
                default:
                    throw new ArgumentOutOfRangeException(nameof(route), route, "Not a way of closing the handle.");
            }
            Assert.True(handle.IsClosed);
        }

        /// <summary>
        /// Asserts that something is refused because the process was disposed of, as this refuses it, rather than by the
        /// handle it would have used, as the marshaller refuses a closed one.
        /// </summary>
        /// <param name="action">What to try.</param>
        private static void AssertRefusedAsDisposed(Action action)
        {
            ObjectDisposedException exception = Assert.Throws<ObjectDisposedException>(action);
            Assert.Equal(typeof(ValueProcess).FullName, exception.ObjectName);
        }

        /// <summary>
        /// Asserts that something asynchronous is refused because the process was disposed of, as
        /// <see cref="AssertRefusedAsDisposed(Action)"/> does for something synchronous.
        /// </summary>
        /// <param name="action">What to try.</param>
        /// <returns>A task that represents the asynchronous assertion.</returns>
        private static async Task AssertRefusedAsDisposedAsync(Func<Task> action)
        {
            ObjectDisposedException exception = await Assert.ThrowsAsync<ObjectDisposedException>(action).ConfigureAwait(true);
            Assert.Equal(typeof(ValueProcess).FullName, exception.ObjectName);
        }

        /// <summary>
        /// The reason the tests opening a protected process are gated, spelled once.
        /// </summary>
        private const string WithDebugPrivilegeSkipReason = "Requires an elevated caller, as only one may query a protected process.";

        /// <summary>
        /// The reason the tests run in 32-bit Windows PowerShell are gated, spelled once.
        /// </summary>
        private const string Wow64SkipReason = "Requires the net472 test host on 64-bit Windows, which runs the code under test in 32-bit Windows PowerShell.";

        /// <summary>
        /// A body for <see cref="Wow64PowerShell.InvokeAsync(string, string)"/> that gives its own process working set limits of 1 MB
        /// and 3 GB, then reads them as "min|max|framework min|framework max".
        /// </summary>
        /// <remarks>Read through reflection, as PowerShell turns a getter's exception into nothing.</remarks>
        private const string WorkingSetLimitsOverTwoGigabytesScript = "$type = [AppDomain]::CurrentDomain.DefineDynamicAssembly([Reflection.AssemblyName]::new('PSADTWorkingSet'), 'Run').DefineDynamicModule('PSADTWorkingSet').DefineType('WorkingSet', 'Public, Abstract, Sealed'); $type.DefinePInvokeMethod('SetProcessWorkingSetSizeEx', 'kernel32.dll', 'Public, Static, PinvokeImpl', 'Standard', [bool], [Type[]]@([IntPtr], [UIntPtr], [UIntPtr], [uint32]), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig'); $self = [System.Diagnostics.Process]::GetCurrentProcess(); if (!$type.CreateType()::SetProcessWorkingSetSizeEx($self.Handle, [UIntPtr]::new(1MB), [UIntPtr]::new(3GB), 0)) { throw 'The working set limits could not be set.' }; $opened = [PSADT.ProcessManagement.ValueProcess]::GetCurrentProcess(); try { '{0}|{1}|{2}|{3}' -f [PSADT.ProcessManagement.ValueProcess].GetProperty('MinWorkingSet').GetValue($opened), [PSADT.ProcessManagement.ValueProcess].GetProperty('MaxWorkingSet').GetValue($opened), $self.MinWorkingSet, $self.MaxWorkingSet } finally { $opened.Dispose() }";

        /// <summary>
        /// Tests that a process is still told apart by when it started once the machine's zone has changed, which comparing
        /// that time in local time does not survive.
        /// </summary>
        /// <remarks>
        /// Each test opens or describes the process with the zone half a day behind UTC, and moves it fourteen hours ahead
        /// before comparing, as clearing the cache once the machine's zone has changed does, so that a time converted after
        /// reads later than any converted before. They are nested to keep the class's tests in its file, and in a collection
        /// of their own because every other test would see the zone move.
        /// </remarks>
        [Collection(LocalTimeZoneCollection.Name)]
        public sealed class AcrossAZoneChange
        {
            /// <summary>
            /// Verifies that a snapshot entry taken before the change still opens the process it describes, rather than being
            /// taken for one whose identifier has since been given to another process.
            /// </summary>
            [Fact]
            public void GetProcessBySystemProcessInformation_OpensFromAnEntryTakenBefore()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);

                // Act
                using ValueProcess opened = ValueProcess.GetProcessBySystemProcessInformation(entry);

                // Assert
                Assert.Equal((int)subject.Id, opened.Id);
            }

            /// <summary>
            /// Verifies that a plain process object for the same process, first asked when it started after the change, is
            /// found to be this one.
            /// </summary>
            [Fact]
            public void IsSameProcess_FindsAPlainProcessAskedAfterwards()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                using ValueProcess opened = ValueProcess.GetProcessById(subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);
                using Process plain = Process.GetProcessById((int)subject.Id);

                // Act & Assert
                Assert.True(opened.IsSameProcess(plain));
            }

            /// <summary>
            /// Verifies that the same process opened either side of the change is found to be the same.
            /// </summary>
            [Fact]
            public void Equals_FindsTheSameProcessOpenedEitherSide()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                using ValueProcess before = ValueProcess.GetProcessById(subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);

                // Act
                using ValueProcess after = ValueProcess.GetProcessById(subject.Id);

                // Assert
                Assert.True(before.Equals(after));
            }

            /// <summary>
            /// Verifies that the same process opened either side of the change hashes alike, as two found equal must.
            /// </summary>
            [Fact]
            public void GetHashCode_HashesTheSameProcessOpenedEitherSideAlike()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                using ValueProcess before = ValueProcess.GetProcessById(subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);

                // Act
                using ValueProcess after = ValueProcess.GetProcessById(subject.Id);

                // Assert
                Assert.Equal(before.GetHashCode(), after.GetHashCode());
            }

            /// <summary>
            /// Verifies that the walk up from a process opened before the change goes on to a parent opened after it, rather
            /// than taking that parent for a later process given its identifier.
            /// </summary>
            /// <remarks>The process walked up from is started by the test host, which is its parent.</remarks>
            [Fact]
            public void GetParents_WalksOnToAParentOpenedAfterwards()
            {
                // Arrange
                using Process current = Process.GetCurrentProcess();
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                using ValueProcess opened = ValueProcess.GetProcessById(subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);

                // Act
                using ValueProcess? parent = opened.GetParents().FirstOrDefault();

                // Assert
                Assert.NotNull(parent);
                Assert.Equal(current.Id, parent.Id);
            }

            /// <summary>
            /// Verifies that a running process opened only to be queried is not taken for one that has exited, which it
            /// answers from its exit code and the process snapshot rather than by waiting on it.
            /// </summary>
            [Fact]
            public void HasExited_SaysARunningProcessOpenedOnlyToBeQueriedHasNot()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                using ValueProcess opened = ValueProcess.GetProcessById(subject.Id, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION);

                // Act
                zone.MoveTo(CachedLocalTimeZone.Ahead);

                // Assert
                Assert.False(opened.HasExited);
            }

            /// <summary>
            /// Verifies that the start time is given in the zone in force when it is read, as the framework's is, rather than in
            /// the one in force when the process was opened.
            /// </summary>
            [Fact]
            public void StartTime_IsGivenInTheZoneInForceWhenRead()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                using ValueProcess opened = ValueProcess.GetProcessById(subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);
                using Process plain = Process.GetProcessById((int)subject.Id);

                // Act
                DateTime startTime = opened.StartTime;

                // Assert
                Assert.Equal(plain.StartTime, startTime);
            }
        }
    }
}
