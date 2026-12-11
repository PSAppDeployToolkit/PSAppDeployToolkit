using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PSADT.Interop.Exceptions;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32.Foundation;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests the single kernel snapshot of every process on the machine.
    /// </summary>
    /// <remarks>
    /// The snapshot is walked by an offset from one entry to the next rather than by a fixed stride, and each
    /// entry's name points back into the buffer the answer was read into. A wrong stride or a buffer left free to
    /// move would both still produce entries, so what is asserted here is that the entries describe the machine
    /// the framework describes rather than merely that there are some.
    /// </remarks>
    public sealed class SystemProcessInformationTests
    {
        /// <summary>
        /// Verifies that the snapshot describes this process as the framework does, which is the whole of what the
        /// hand-typed entry is read for.
        /// </summary>
        /// <remarks>
        /// The creation time is the field the framework reads and throws away, and the reason for asking the kernel
        /// directly rather than going through <c language="csharp">Process.GetProcesses()</c>. Holding it up against
        /// <c language="csharp">Process.StartTime</c> for a process whose identity is not in doubt is what proves the
        /// field is being read from where it actually sits rather than from somewhere that happens to look sensible.
        /// </remarks>
        [Fact]
        public void Get_DescribesThisProcessAsTheFrameworkDoes()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            SystemProcessInformation? host = SystemProcessInformation.Enumerate().FirstOrDefault(entry => entry.ProcessId == (uint)current.Id);

            // Assert
            Assert.NotNull(host);
            Assert.Equal(current.ProcessName, host.ProcessName, ignoreCase: true);
            Assert.Equal(current.StartTime, host.CreateTime);
        }

        /// <summary>
        /// Verifies that the whole chain of entries is walked rather than a prefix of it, and that each one is
        /// described rather than left blank, which is what a wrong stride through the answer would produce.
        /// </summary>
        /// <remarks>The idle process is dropped as the entries are read, having an identifier of zero and no image
        /// at all, so every entry that survives to a caller is expected to describe something.</remarks>
        [Fact]
        public void Get_DescribesEveryProcessOnTheMachine()
        {
            // Act
            IReadOnlyList<SystemProcessInformation> entries = SystemProcessInformation.Get();

            // Assert: a machine running these has many processes, and no identifier is reported twice
            Assert.True(entries.Count > 10, $"Only {entries.Count} processes were reported.");
            Assert.Equal(entries.Count, entries.Select(static entry => entry.ProcessId).Distinct().Count());
            Assert.All(entries, static entry =>
            {
                Assert.True(entry.ProcessId > 0, "The idle process was reported, which has no image to describe.");
                Assert.False(entry.ProcessName.Length is 0, $"Process {entry.ProcessId.ToString(CultureInfo.InvariantCulture)} was reported with no name.");
                Assert.True(entry.CreateTimeUtc > DateTime.FromFileTimeUtc(0), $"Process {entry.ProcessId.ToString(CultureInfo.InvariantCulture)} was reported with no creation time.");
            });
        }

        /// <summary>
        /// Verifies that the snapshot and the framework agree about what is running, which they would not if the
        /// entries were being stepped through with the wrong stride.
        /// </summary>
        [Fact]
        public void Get_AgreesWithTheFrameworkOnWhatIsRunning()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            Process[] framework = Process.GetProcesses();
            try
            {
                // Act
                IReadOnlyList<SystemProcessInformation> entries = SystemProcessInformation.Get();

                // Assert: only on the processes both lists hold
                HashSet<uint> reported = [.. entries.Select(static entry => entry.ProcessId)];
                uint[] common = [.. framework.Select(static process => (uint)process.Id).Where(reported.Contains)];
                Assert.True(common.Length > 10, $"Only {common.Length} processes were common to both.");
                Assert.Contains((uint)current.Id, common);
            }
            finally
            {
                foreach (Process process in framework)
                {
                    process.Dispose();
                }
            }
        }

        /// <summary>
        /// Verifies that a 32-bit caller's snapshot describes this process as this one's does.
        /// </summary>
        /// <remarks>Each entry is laid out differently in a 32-bit process, which no test host is, so only a 32-bit caller reads it that way.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task Get_DescribesThisProcessAlikeToA32BitCallerAsync()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            SystemProcessInformation host = GetEntry(current);
            string processId = current.Id.ToString(CultureInfo.InvariantCulture);

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($$"""$entry = [PSADT.ProcessManagement.SystemProcessInformation]::Get() | Where-Object ProcessId -EQ {{processId}}; '{0}|{1}|{2}|{3}' -f $entry.ProcessName, $entry.ParentProcessId, $entry.SessionId, $entry.CreateTime.ToFileTimeUtc()""").ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"{host.ProcessName}|{host.ParentProcessId}|{host.SessionId}|{host.CreateTime.ToFileTimeUtc()}"), result.Value);
        }

        /// <summary>
        /// Verifies that the snapshot handed to a caller is theirs to read but not to change.
        /// </summary>
        [Fact]
        public void Get_CannotBeChangedByItsCaller()
        {
            // Arrange
            IList<SystemProcessInformation> entries = (IList<SystemProcessInformation>)SystemProcessInformation.Get();

            // Act & Assert: an array would let an entry be replaced
            Assert.True(entries.IsReadOnly);
            _ = Assert.Throws<NotSupportedException>(() => entries.RemoveAt(0));
            _ = Assert.Throws<NotSupportedException>(() => entries[0] = entries[1]);
        }

        /// <summary>
        /// Verifies that a process named with white space alone is described rather than stopping the snapshot.
        /// </summary>
        [Fact]
        public void Get_DescribesAProcessNamedWithWhiteSpaceAlone()
        {
            // Arrange: a copy of PING named with a no-break space alone
            using TempDirectory temp = new();
            string image = temp.GetPath("\u00A0");

            // The prefix stops .NET Framework trimming the no-break space.
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), @"\\?\" + image);
            temp.OpenForDeletion(@"\\?\" + image);
            using SuspendedProcess process = SuspendedProcess.Start(image);

            // Act
            IReadOnlyList<SystemProcessInformation> entries = SystemProcessInformation.Get();

            // Assert
            Assert.Equal("\u00A0", Assert.Single(entries, entry => entry.ProcessId == process.Id).ProcessName);
        }

        /// <summary>
        /// Verifies that the command line read is the one the process was started with.
        /// </summary>
        [Fact]
        public void GetCommandLine_ReadsTheCommandLineTheProcessWasStartedWith()
        {
            // Arrange
            using Process child = StartPing();
            try
            {
                SystemProcessInformation entry = GetEntry(child);

                // Act & Assert
                Assert.Contains("-n 120 127.0.0.1", entry.GetCommandLine(), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that a process that has no command line, as the kernel's own processes have not, is reported as having none.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetCommandLine_ReportsNoneForAProcessWithNoCommandLine()
        {
            Assert.Null(GetKernelProcess().GetCommandLine());
        }

        /// <summary>
        /// Verifies that a process started with nothing but spaces for a command line is reported as having none.
        /// </summary>
        [Fact]
        public void GetCommandLine_ReportsNoneForABlankCommandLine()
        {
            // Arrange
            using SuspendedProcess process = SuspendedProcess.Start(Path.Join(Environment.SystemDirectory, "PING.EXE"), "   ");
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == process.Id);

            // Act & Assert
            Assert.Null(entry.GetCommandLine());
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

            // Act & Assert
            Assert.Null(GetEntry(process.Process).GetCommandLine());
        }

        /// <summary>
        /// Verifies that the command line of an isolated process, whose memory nothing outside it can read, is refused
        /// with the status the kernel answered with.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetCommandLine_RefusesAnIsolatedProcess()
        {
            // Arrange
            SystemProcessInformation? isolated = GetIsolatedProcess();
            Assert.SkipUnless(isolated is not null, IsolatedProcessSkipReason);

            // Act
            Win32Exception refusal = Assert.Throws<Win32Exception>(isolated.GetCommandLine);

            // Assert
            Assert.Equal(NTSTATUS.STATUS_PARTIAL_COPY, Assert.IsType<NtStatusException>(refusal.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that the command line of a process that has pointed it at an address above any user code may read is refused
        /// as a bad image, which is what the runtime makes of the access violation the kernel answers with.
        /// </summary>
        [Fact]
        public async Task GetCommandLine_RefusesACommandLineOutOfUserSpaceAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.OutOfUserSpace).ConfigureAwait(true);
            SystemProcessInformation entry = GetEntry(process.Process);

            // Act
            BadImageFormatException refusal = Assert.Throws<BadImageFormatException>(entry.GetCommandLine);

            // Assert
            Win32Exception noAccess = Assert.IsType<Win32Exception>(refusal.InnerException);
            Assert.Equal((int)WIN32_ERROR.ERROR_NOACCESS, noAccess.NativeErrorCode);
            Assert.Equal(NTSTATUS.STATUS_ACCESS_VIOLATION, Assert.IsType<NtStatusException>(noAccess.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that trying for the command line reads the one the process was started with.
        /// </summary>
        [Fact]
        public void TryGetCommandLine_ReadsTheCommandLineTheProcessWasStartedWith()
        {
            // Arrange
            using Process child = StartPing();
            try
            {
                SystemProcessInformation entry = GetEntry(child);

                // Act
                bool read = entry.TryGetCommandLine(out string? commandLine);

                // Assert
                Assert.True(read);
                Assert.Contains("-n 120 127.0.0.1", commandLine, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that trying for the command line of a process started with nothing but spaces declines rather than hands back
        /// the spaces.
        /// </summary>
        [Fact]
        public void TryGetCommandLine_DeclinesABlankCommandLine()
        {
            // Arrange
            using SuspendedProcess process = SuspendedProcess.Start(Path.Join(Environment.SystemDirectory, "PING.EXE"), "   ");
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == process.Id);

            // Act
            bool read = entry.TryGetCommandLine(out string? commandLine);

            // Assert
            Assert.False(read);
            Assert.Null(commandLine);
        }

        /// <summary>
        /// Verifies that trying for the command line of a process that has emptied its own declines rather than throws.
        /// </summary>
        [Fact]
        public async Task TryGetCommandLine_DeclinesAProcessThatEmptiedItsOwnAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Emptied).ConfigureAwait(true);

            // Act
            bool read = GetEntry(process.Process).TryGetCommandLine(out string? commandLine);

            // Assert
            Assert.False(read);
            Assert.Null(commandLine);
        }

        /// <summary>
        /// Verifies that trying for the command line of a process that has none declines rather than throws.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void TryGetCommandLine_DeclinesAProcessWithNoCommandLine()
        {
            // Act
            bool read = GetKernelProcess().TryGetCommandLine(out string? commandLine);

            // Assert
            Assert.False(read);
            Assert.Null(commandLine);
        }

        /// <summary>
        /// Verifies that trying for the command line of an isolated process declines rather than throws.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void TryGetCommandLine_DeclinesAnIsolatedProcess()
        {
            // Arrange
            SystemProcessInformation? isolated = GetIsolatedProcess();
            Assert.SkipUnless(isolated is not null, IsolatedProcessSkipReason);

            // Act
            bool read = isolated.TryGetCommandLine(out string? commandLine);

            // Assert
            Assert.False(read);
            Assert.Null(commandLine);
        }

        /// <summary>
        /// Verifies that trying for the command line of a process that has pointed it at memory nothing has mapped declines rather
        /// than throws, as for an isolated process.
        /// </summary>
        [Fact]
        public async Task TryGetCommandLine_DeclinesACommandLineInUnmappedMemoryAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Unmapped).ConfigureAwait(true);

            // Act
            bool read = GetEntry(process.Process).TryGetCommandLine(out string? commandLine);

            // Assert
            Assert.False(read);
            Assert.Null(commandLine);
        }

        /// <summary>
        /// Verifies that trying for the command line of a process that has pointed it at an address above any user code may read
        /// declines rather than throws.
        /// </summary>
        [Fact]
        public async Task TryGetCommandLine_DeclinesACommandLineOutOfUserSpaceAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.OutOfUserSpace).ConfigureAwait(true);

            // Act
            bool read = GetEntry(process.Process).TryGetCommandLine(out string? commandLine);

            // Assert
            Assert.False(read);
            Assert.Null(commandLine);
        }

        /// <summary>
        /// Verifies that trying for the command line of a process that has moved it out of alignment declines rather than throws,
        /// as the kernel answers it with another status that comes to the same error.
        /// </summary>
        [Fact]
        public async Task TryGetCommandLine_DeclinesAMisalignedCommandLineAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Misaligned).ConfigureAwait(true);

            // Act
            bool read = GetEntry(process.Process).TryGetCommandLine(out string? commandLine);

            // Assert
            Assert.False(read);
            Assert.Null(commandLine);
        }

        /// <summary>
        /// Verifies that the file path read is that of the image the process is running.
        /// </summary>
        [Fact]
        public void GetFilePath_NamesTheImageTheProcessIsRunning()
        {
            // Arrange
            using Process child = StartPing();
            try
            {
                SystemProcessInformation entry = GetEntry(child);

                // Act & Assert
                Assert.Equal(Path.Join(Environment.SystemDirectory, "PING.EXE"), entry.GetFilePath().FullName, ignoreCase: true);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that the file path of a process with no image, as the kernel's own processes have not, is refused.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetFilePath_RefusesAProcessWithNoImage()
        {
            _ = Assert.Throws<AggregateException>(GetKernelProcess().GetFilePath);
        }

        /// <summary>
        /// Verifies that trying for the file path reads that of the image the process is running.
        /// </summary>
        [Fact]
        public void TryGetFilePath_NamesTheImageTheProcessIsRunning()
        {
            // Arrange
            using Process child = StartPing();
            try
            {
                SystemProcessInformation entry = GetEntry(child);

                // Act
                bool read = entry.TryGetFilePath(out FileInfo? filePath);

                // Assert
                Assert.True(read);
                Assert.Equal(Path.Join(Environment.SystemDirectory, "PING.EXE"), filePath?.FullName, ignoreCase: true);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that trying for the file path of a process with no image declines rather than throws.
        /// </summary>
        [Fact(Skip = WithDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void TryGetFilePath_DeclinesAProcessWithNoImage()
        {
            // Act
            bool read = GetKernelProcess().TryGetFilePath(out FileInfo? filePath);

            // Assert
            Assert.False(read);
            Assert.Null(filePath);
        }

        /// <summary>
        /// Verifies that every read of a process that has exited is refused, and declined by the methods that try, though
        /// something still holds the process open.
        /// </summary>
        [Fact]
        public void Reads_RefuseAProcessThatHasExited()
        {
            // Arrange: the child's own handle keeps the exited process, and so its identifier, from going
            using Process child = StartPing();
            SystemProcessInformation entry;
            try
            {
                entry = GetEntry(child);
            }
            finally
            {
                child.Kill();
            }
            Assert.True(child.WaitForExit(30000), "The process did not end.");

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(entry.GetCommandLine);
            Assert.False(entry.TryGetCommandLine(out _));
            _ = Assert.Throws<InvalidOperationException>(entry.GetFilePath);
            Assert.False(entry.TryGetFilePath(out _));
        }

        /// <summary>
        /// Verifies that every read of an entry whose identifier Windows has since given to another process is refused, and
        /// declined by the methods that try, rather than reading whichever process holds the identifier by then.
        /// </summary>
        /// <remarks>
        /// Windows gives an exited process's identifier out again only after thousands of others, so this takes seconds,
        /// and is skipped where it does not happen in time.
        /// </remarks>
        [Fact]
        public void Reads_RefuseAnEntryWhoseIdentifierWasReused()
        {
            // Arrange: a process as the snapshot describes it, which exits, and a later one given its identifier
            using SuspendedProcess subject = SuspendedProcess.Start();
            SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);
            subject.Dispose();
            using SuspendedProcess? reuser = SuspendedProcess.StartWithId(entry.ProcessId, TimeSpan.FromMinutes(2));
            Assert.SkipWhen(reuser is null, "Windows did not give the exited process's identifier to another process in time.");

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(entry.GetCommandLine);
            Assert.False(entry.TryGetCommandLine(out _));
            _ = Assert.Throws<ArgumentException>(entry.GetFilePath);
            Assert.False(entry.TryGetFilePath(out _));
        }

        /// <summary>
        /// Verifies that every read of a process this caller may not open is refused, and declined by the methods that try.
        /// </summary>
        [Fact(Skip = WithoutDebugPrivilegeSkipReason, SkipWhen = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void Reads_RefuseAProcessThisCallerCannotOpen()
        {
            // Arrange: csrss lets no caller without the privilege open it
            SystemProcessInformation entry = SystemProcessInformation.Get().First(static candidate => candidate.ProcessName.Equals("csrss", StringComparison.OrdinalIgnoreCase));

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(entry.GetCommandLine);
            Assert.False(entry.TryGetCommandLine(out _));
            _ = Assert.Throws<UnauthorizedAccessException>(entry.GetFilePath);
            Assert.False(entry.TryGetFilePath(out _));
        }

        /// <summary>
        /// Starts a ping that outlives any test, for a test to read and then kill.
        /// </summary>
        /// <returns>The ping's process, which the caller must kill and dispose of.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the ping did not start.</exception>
        private static Process StartPing()
        {
            Process? ping = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("The ping did not start.");
            try
            {
                HelperProcessJob.Add(ping.SafeHandle);
                Process started = ping;
                ping = null;
                return started;
            }
            finally
            {
                ping?.Dispose();
            }
        }

        /// <summary>
        /// Finds the snapshot's entry for the given process.
        /// </summary>
        /// <param name="process">The process to find.</param>
        /// <returns>The entry describing it.</returns>
        private static SystemProcessInformation GetEntry(Process process)
        {
            return SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == (uint)process.Id);
        }

        /// <summary>
        /// Finds the kernel's own process, which has neither a command line nor an image, and is always identifier 4.
        /// </summary>
        /// <returns>The entry describing it.</returns>
        private static SystemProcessInformation GetKernelProcess()
        {
            return SystemProcessInformation.Get().Single(static entry => entry.ProcessId == 4);
        }

        /// <summary>
        /// Finds the isolated half of LSA, which runs only where Credential Guard does.
        /// </summary>
        /// <returns>The entry describing it, or <see langword="null"/> where it is not running.</returns>
        private static SystemProcessInformation? GetIsolatedProcess()
        {
            return SystemProcessInformation.Get().FirstOrDefault(static entry => entry.ProcessName.Equals("LsaIso", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The reason the tests needing an isolated process are skipped where there is none, spelled once.
        /// </summary>
        private const string IsolatedProcessSkipReason = "Credential Guard is not running, so there is no isolated process to read.";

        /// <summary>
        /// The reason the tests needing an unprivileged caller are gated, spelled once.
        /// </summary>
        private const string WithoutDebugPrivilegeSkipReason = "Requires a caller without the privilege to open every process.";

        /// <summary>
        /// The reason the tests reading the kernel's own or an isolated process are gated, spelled once.
        /// </summary>
        /// <remarks>Both refuse an unprivileged caller outright, so without the privilege the read under test is never reached.</remarks>
        private const string WithDebugPrivilegeSkipReason = "Requires the privilege to open every process.";

        /// <summary>
        /// The reason the test reading the snapshot from 32-bit Windows PowerShell is gated, spelled once.
        /// </summary>
        private const string Wow64SkipReason = "Requires the net472 test host on 64-bit Windows, which runs the code under test in 32-bit Windows PowerShell.";

        /// <summary>
        /// Tests that an entry still describes its process faithfully once the machine's zone has changed.
        /// </summary>
        /// <remarks>
        /// Each test takes an entry with the zone half a day behind UTC, and moves it fourteen hours ahead before reading or
        /// comparing it, as clearing the cache once the machine's zone has changed does. They are nested to keep the class's
        /// tests in its file, and in a collection of their own because every other test would see the zone move.
        /// </remarks>
        [Collection(LocalTimeZoneCollection.Name)]
        public sealed class AcrossAZoneChange
        {
            /// <summary>
            /// Verifies that the creation time is given in the zone in force when it is read, as the framework's start time
            /// is, rather than in the one in force when the entry was taken.
            /// </summary>
            [Fact]
            public void CreateTime_IsGivenInTheZoneInForceWhenRead()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                SystemProcessInformation entry = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);
                using Process plain = Process.GetProcessById((int)subject.Id);

                // Act
                DateTime createTime = entry.CreateTime;

                // Assert
                Assert.Equal(plain.StartTime, createTime);
            }

            /// <summary>
            /// Verifies that entries for the same process taken either side of the change are equal.
            /// </summary>
            [Fact]
            public void Equals_FindsTheSameProcessDescribedEitherSide()
            {
                // Arrange
                using SuspendedProcess subject = SuspendedProcess.Start();
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);
                SystemProcessInformation before = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);
                zone.MoveTo(CachedLocalTimeZone.Ahead);

                // Act
                SystemProcessInformation after = SystemProcessInformation.Get().Single(candidate => candidate.ProcessId == subject.Id);

                // Assert
                Assert.Equal(before, after);
            }
        }
    }
}
