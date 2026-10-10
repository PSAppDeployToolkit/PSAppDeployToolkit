using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.Collections;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Interop.Exceptions;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Security.Authorization;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests matching the machine's running processes against a set of definitions.
    /// </summary>
    /// <remarks>
    /// The test host is the subject wherever it will do: it is certain to be running, its name and image path
    /// are known, and it is owned by the caller - which is what the matching needs in order to report an owner
    /// at all. The exceptions start copies of PING under names no other process has, renaming the image where a
    /// test has to show where a description was read from. Three start Windows PowerShell: one as a 32-bit caller,
    /// one to be ended while it is described and one that has emptied its own command line, the last two describing
    /// every other Windows PowerShell running too.
    /// One names csrss, which no caller may end.
    /// </remarks>
    public sealed class RunningProcessInfoTests
    {
        /// <summary>
        /// Verifies that the test host is found by its bare process name.
        /// </summary>
        [Fact]
        public void Get_FindsTheTestHostByName()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(current.ProcessName)]);

            // Assert
            Assert.NotNull(running);
            Assert.Contains(running, info => info.Process.Id == current.Id);
        }

        /// <summary>
        /// Verifies that the test host is found by its fully qualified image path, which is the branch
        /// that compares the resolved path rather than only the name.
        /// </summary>
        [Fact]
        public void Get_FindsTheTestHostByFullPath()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            string? imagePath = current.MainModule?.FileName;
            Assert.NotNull(imagePath);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(imagePath)]);

            // Assert
            Assert.NotNull(running);
            Assert.Contains(running, info => info.Process.Id == current.Id);
        }

        /// <summary>
        /// Verifies that a path that is not the test host's does not match it, so the path comparison is
        /// doing work rather than the name alone deciding.
        /// </summary>
        [Fact]
        public void Get_DoesNotMatchADifferentPathWithTheSameName()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act: the host's own file name, but somewhere it certainly is not
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new($@"C:\PSADTNoSuchDirectory\{current.ProcessName}.exe")]);

            // Assert
            Assert.Null(running);
        }

        /// <summary>
        /// Verifies that a wildcard name matches, which is the branch that compiles the definition into a
        /// pattern instead of comparing it directly.
        /// </summary>
        [Fact]
        public void Get_FindsTheTestHostByWildcard()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act: the leading portion of the host's own name, wildcarded
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new($"{current.ProcessName[..3]}*")]);

            // Assert
            Assert.NotNull(running);
            Assert.Contains(running, info => info.Process.Id == current.Id);
        }

        /// <summary>
        /// Verifies that a definition nothing can match gives no list at all rather than failing, so there is nothing to dispose of.
        /// </summary>
        [Fact]
        public void Get_ReportsNothingForADefinitionThatCannotMatch()
        {
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new("PSADTNoSuchProcessNameForTesting")]);
            Assert.Null(running);
        }

        /// <summary>
        /// Verifies that a matched process is fully described: a description, an image path that exists,
        /// and the account it belongs to.
        /// </summary>
        [Fact]
        public void Get_DescribesEveryProcessItMatches()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(current.ProcessName)]);
            Assert.NotNull(running);
            RunningProcessInfo? host = running.FirstOrDefault(info => info.Process.Id == current.Id);

            // Assert
            Assert.NotNull(host);
            Assert.False(string.IsNullOrWhiteSpace(host.Description));
            Assert.True(host.FileName.Exists, $"The reported image {host.FileName.FullName} does not exist.");
            Assert.Equal(identity.User, host.SID);
        }

        /// <summary>
        /// Verifies that the arguments reported are the process's own, with the image path stripped off
        /// the front, since a caller showing them to a user does not want the path repeated.
        /// </summary>
        [Fact]
        public void Get_ReportsTheArgumentsWithoutTheImagePath()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(current.ProcessName)]);
            Assert.NotNull(running);
            RunningProcessInfo? host = running.FirstOrDefault(info => info.Process.Id == current.Id);

            // Assert
            Assert.NotNull(host);
            Assert.DoesNotContain(host.ArgumentList, argument => argument.Equals(host.FileName.FullName, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(host.ArgumentList, static argument => string.IsNullOrWhiteSpace(argument));
        }

        /// <summary>
        /// Verifies that a description supplied on the definition is preferred over anything read from the
        /// image, since a caller naming a process for a user to see wants its own wording used.
        /// </summary>
        [Fact]
        public void Get_PrefersTheDescriptionOnTheDefinition()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(current.ProcessName, "A supplied description")]);
            Assert.NotNull(running);
            RunningProcessInfo? host = running.FirstOrDefault(info => info.Process.Id == current.Id);

            // Assert
            Assert.NotNull(host);
            Assert.Equal("A supplied description", host.Description);
        }

        /// <summary>
        /// Verifies that a process whose image has been renamed since it started is described from its memory,
        /// the one place its version resource is left.
        /// </summary>
        [Fact(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task Get_DescribesAProcessWhoseImageWasRenamedFromItsMemoryAsync()
        {
            // Arrange
            using TempDirectory directory = new();
            string name = NewProcessName();
            using RunningPing ping = await StartRenamedPingAsync(directory, name).ConfigureAwait(true);
            string? expected = FileVersionInfo.GetVersionInfo(directory.GetPath($"{name}.renamed")).FileDescription;
            Assert.False(string.IsNullOrWhiteSpace(expected), "PING carries no description to read back.");

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(name)]);
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running);

            // Assert: nothing is left at the reported path, so the description came out of the process
            Assert.False(info.FileName.Exists, $"The reported image {info.FileName.FullName} still exists.");
            Assert.Equal(expected, info.Description);
        }

        /// <summary>
        /// Verifies that a 32-bit caller describes a native process whose image has been renamed by its name,
        /// since neither the file nor the process's memory can be read, rather than failing to describe it.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanReadProcessMemoryUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task Get_DescribesARenamedNativeProcessByItsNameFromA32BitCallerAsync()
        {
            // Arrange
            using TempDirectory directory = new();
            string name = NewProcessName();
            using RunningPing ping = await StartRenamedPingAsync(directory, name).ConfigureAwait(true);

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($$"""
                $running = [PSADT.ProcessManagement.RunningProcessInfo]::Get([PSADT.ProcessManagement.ProcessDefinition[]]@([PSADT.ProcessManagement.ProcessDefinition]::new('{{name}}')))
                "$($running.Count)|$($running[0].Description)"
                $running.Dispose()
                """).ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal($"1|{name}", result.Value);
        }

        /// <summary>
        /// Verifies that results are ordered by description, so a list shown to a user is stable rather
        /// than following whatever order the machine enumerated processes in.
        /// </summary>
        /// <remarks>Two processes of its own are matched in one order and described in the other, so only sorting puts them in order.</remarks>
        [Fact]
        public void Get_OrdersResultsByDescription()
        {
            // Arrange: two copies of PING under names no other process has
            using TempDirectory directory = new();
            string first = NewProcessName();
            string second = NewProcessName();
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), directory.GetPath($"{first}.exe"));
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), directory.GetPath($"{second}.exe"));
            using SuspendedProcess firstProcess = SuspendedProcess.Start(directory.GetPath($"{first}.exe"));
            using SuspendedProcess secondProcess = SuspendedProcess.Start(directory.GetPath($"{second}.exe"));

            // Act: the one matched first is described to sort last
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(first, "PSADT Test B"), new(second, "PSADT Test A")]);

            // Assert
            Assert.NotNull(running);
            Assert.Equal(["PSADT Test A", "PSADT Test B"], running.Select(static info => info.Description), StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that an empty definition list is refused, since a caller passing one has lost its
        /// contents rather than meaning "match everything".
        /// </summary>
        /// <remarks>One guard covers both an absent list and an empty one, so both are refused alike.</remarks>
        [Fact]
        public void Get_RefusesAnEmptyDefinitionList()
        {
            _ = Assert.Throws<ArgumentException>(static () => RunningProcessInfo.Get([]));
        }

        /// <summary>
        /// Verifies that a null definition list is refused.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void Get_RefusesANullDefinitionList()
        {
            _ = Assert.Throws<ArgumentException>(static () => RunningProcessInfo.Get(null!));
        }

        /// <summary>
        /// Verifies that a process several definitions match is described once, by the first of them.
        /// </summary>
        /// <remarks>Each description holds a handle to the process it describes, so a second one would open the
        /// process again and show the user the same application twice.</remarks>
        [Fact]
        public void Get_DescribesAProcessOnceWhenSeveralDefinitionsMatchIt()
        {
            // Arrange: two definitions that both match the test host, the second naming what it is to be called
            using Process current = Process.GetCurrentProcess();

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(current.ProcessName), new($"{current.ProcessName}*", "PSADT Test Host")]);

            // Assert: described once, and by the definition that matched first
            Assert.NotNull(running);
            RunningProcessInfo host = Assert.Single(running, info => info.Process.Id == current.Id);
            Assert.NotEqual("PSADT Test Host", host.Description, StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that a definition declining a process does not stop a later one describing it.
        /// </summary>
        /// <remarks>A definition naming a full path matches on the name before the path is known, so it can take
        /// a process as far as being opened and then decline it. Recording that as described would lose the
        /// process altogether.</remarks>
        [Fact]
        public void Get_LetsALaterDefinitionDescribeWhatAnEarlierOneDeclined()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act: the host's own file name somewhere it is not, and then the plain name
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new($@"C:\PSADTNoSuchDirectory\{current.ProcessName}.exe"), new(current.ProcessName)]);

            // Assert
            Assert.NotNull(running);
            _ = Assert.Single(running, info => info.Process.Id == current.Id);
        }

        /// <summary>
        /// Verifies that a process this caller cannot end is left out of the results rather than ending the
        /// enumeration, which is what the refusal being passed over is for.
        /// </summary>
        /// <remarks>
        /// The client session runs this to offer the user a list of applications to close, and to close them on
        /// request, so a process nobody can end has no place in it. The Client/Server subsystem is a protected
        /// process on every supported version of Windows and refuses the right to terminate it even to an
        /// elevated caller, which makes it the one process guaranteed to exercise this.
        /// </remarks>
        [Fact]
        public void Get_SkipsAProcessItCannotEnd()
        {
            // Arrange: the subsystem is always running, so a definition naming it always matches the snapshot
            Assert.Contains(SystemProcessInformation.Get(), static entry => entry.ProcessName.Equals("csrss", StringComparison.OrdinalIgnoreCase));

            // Act & Assert: matched, refused, and passed over rather than thrown out of
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new("csrss")]);
            Assert.Null(running);
        }

        /// <summary>
        /// Verifies that what is matched is opened to be waited on and ended, since the list exists so that what is in
        /// it can be closed.
        /// </summary>
        [Fact]
        public void Get_OpensWhatItMatchesToWaitOnAndToEnd()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(current.ProcessName)]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo host = Assert.Single(running, info => info.Process.Id == current.Id);
            Assert.Equal(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE, ValueProcess.GetProcessAccessRights(host.Process.SafeHandle));
        }

        /// <summary>
        /// Verifies that a process that has yet to load its image is described from its file rather than failing the whole
        /// call, as its memory holds no image to read yet.
        /// </summary>
        /// <remarks>Created suspended, the process never loads anything. Only a caller able to read another process's memory
        /// tries its memory first, which is what makes this worth running.</remarks>
        [Fact(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void Get_DescribesAProcessThatHasNotStartedFromItsFile()
        {
            // Arrange: a copy of PING under a name no other process has
            using TempDirectory directory = new();
            string name = NewProcessName();
            string image = directory.GetPath($"{name}.exe");
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            string? expected = FileVersionInfo.GetVersionInfo(image).FileDescription;
            Assert.False(string.IsNullOrWhiteSpace(expected), "PING carries no description to read back.");
            using SuspendedProcess process = SuspendedProcess.Start(image);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(name)]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running);
            Assert.Equal(process.Id, (uint)info.Process.Id);
            Assert.Equal(expected, info.Description);
        }

        /// <summary>
        /// Verifies that a process refusing this caller its token is described with no owner, rather than failing the whole call.
        /// </summary>
        /// <remarks>Some sandboxed processes let their user end them while refusing them their token. A suspended copy of PING
        /// stands in, its token given an access list that refuses this caller the right to query it.</remarks>
        [Fact]
        public void Get_DescribesAProcessThatRefusesItsTokenWithNoOwner()
        {
            // Arrange: a copy of PING under a name no other process has, whose token refuses this caller
            using TempDirectory directory = new();
            string name = NewProcessName();
            string image = directory.GetPath($"{name}.exe");
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            using SuspendedProcess process = SuspendedProcess.Start(image);
            RefuseTokenQuery(process.Handle);
            using (ValueProcess opened = ValueProcess.GetProcessById(process.Id))
            {
                _ = Assert.Throws<UnauthorizedAccessException>(() => opened.OwnerSid);
            }

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(name)]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running);
            Assert.Equal(process.Id, (uint)info.Process.Id);
            Assert.Null(info.SID);
        }

        /// <summary>
        /// Verifies that a process started with nothing but spaces for a command line is described by its image alone, rather
        /// than failing the whole call.
        /// </summary>
        [Fact]
        public void Get_DescribesAProcessWithABlankCommandLineByItsImageAlone()
        {
            // Arrange: a copy of PING under a name no other process has, started with nothing but spaces for a command line
            using TempDirectory directory = new();
            string name = NewProcessName();
            string image = directory.GetPath($"{name}.exe");
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            using SuspendedProcess process = SuspendedProcess.Start(image, "   ");

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(name)]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running);
            Assert.Equal(process.Id, (uint)info.Process.Id);
            Assert.Equal($"{name}.exe", info.FileName.Name, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(info.ArgumentList);
        }

        /// <summary>
        /// Verifies that a process that has emptied its own command line, as a program hiding a secret may, is described by its
        /// image alone, rather than failing the whole call.
        /// </summary>
        [Fact]
        public async Task Get_DescribesAProcessThatEmptiedItsCommandLineByItsImageAloneAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Emptied).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new("powershell")]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running, candidate => candidate.Process.Id == process.Process.Id);
            Assert.Equal("powershell.exe", info.FileName.Name, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(info.ArgumentList);
        }

        /// <summary>
        /// Verifies that a process a wildcard matches is passed over where it cannot be read, rather than failing the whole call.
        /// </summary>
        /// <remarks>A protected process that may be ended refuses an elevated caller its memory. A suspended copy of PING stands in,
        /// granting only what the call opens it with to a token whose privileges are disabled, so SeDebugPrivilege cannot see past that.</remarks>
        [Fact(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void Get_PassesOverAProcessItCannotReadWhenMatchedByAWildcard()
        {
            // Arrange: a copy of PING under a name no other process has, which this caller may end but not read
            using TempDirectory directory = new();
            string name = NewProcessName();
            string image = directory.GetPath($"{name}.exe");
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            using SuspendedProcess process = SuspendedProcess.Start(image);
            GrantOnlyTheRightsToWaitOnAndEnd(process.Handle);
            using SafeAccessTokenHandle token = GetPrivilegeFreeImpersonationToken();

            // Act: described by its definition, its memory is never read
            (int? described, int? undescribed) = WindowsIdentity.RunImpersonated(token, () =>
            {
                using DisposableList<RunningProcessInfo>? withDescription = RunningProcessInfo.Get([new($"{name}*", "PSADT Test")]);
                using DisposableList<RunningProcessInfo>? withoutDescription = RunningProcessInfo.Get([new($"{name}*")]);
                return (withDescription?.Count, withoutDescription?.Count);
            });

            // Assert: opened and read up to its memory, so it is the failed read that is passed over
            Assert.Equal(1, described);
            Assert.Null(undescribed);
        }

        /// <summary>
        /// Verifies that a process named without a wildcard fails the call where it cannot be read, as only a wildcard passes it over.
        /// </summary>
        [Fact(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void Get_FailsOnAProcessItCannotReadWhenNamedWithoutAWildcard()
        {
            // Arrange: a copy of PING under a name no other process has, which this caller may end but not read
            using TempDirectory directory = new();
            string name = NewProcessName();
            string image = directory.GetPath($"{name}.exe");
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            using SuspendedProcess process = SuspendedProcess.Start(image);
            GrantOnlyTheRightsToWaitOnAndEnd(process.Handle);
            using SafeAccessTokenHandle token = GetPrivilegeFreeImpersonationToken();

            // Act & Assert
            _ = WindowsIdentity.RunImpersonated(token, () => Assert.Throws<UnauthorizedAccessException>(() => RunningProcessInfo.Get([new(name)])));
        }

        /// <summary>
        /// Verifies that a process that has begun exiting is passed over rather than failing the whole call, though it reads
        /// as running until it has finished.
        /// </summary>
        /// <remarks>
        /// A process is not signalled until its address space has gone, which for a large one takes tens of milliseconds, and
        /// in that time it has no command line left to give. Windows decides how long that takes, so each attempt ends a fresh
        /// Windows PowerShell holding a large working set and looks for a call made wholly while it was exiting, and the test
        /// is skipped where none was.
        /// </remarks>
        [Fact]
        public async Task Get_PassesOverAProcessThatHasBegunExitingAsync()
        {
            // Act
            bool observed = false;
            for (int attempt = 0; attempt < 5 && !observed; attempt++)
            {
                observed = await CallUntilAProcessHasExitedAsync().ConfigureAwait(true);
            }

            // Assert
            Assert.SkipUnless(observed, "Windows finished ending the process before a call landed while it was exiting.");
        }

        /// <summary>
        /// Verifies that two descriptions of the same running process are equal, which is what the type
        /// being a record promises anything comparing one reading against the next.
        /// </summary>
        /// <remarks>
        /// The two are taken by separate calls, so nothing is shared between them: each holds its own
        /// <see cref="Process"/>, its own path and its own argument list. That is the case worth pinning.
        /// A <see cref="Process"/> is a live handle rather than a value - each one is opened separately
        /// and holds a different handle value - and a collection compares by reference, so a record
        /// holding either directly never equalled another describing the same process.
        /// </remarks>
        [Fact]
        public void Equality_IsByValue()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act: two separate readings of the same process
            using DisposableList<RunningProcessInfo>? firstReading = RunningProcessInfo.Get([new(current.ProcessName)]);
            using DisposableList<RunningProcessInfo>? secondReading = RunningProcessInfo.Get([new(current.ProcessName)]);
            Assert.NotNull(firstReading);
            Assert.NotNull(secondReading);
            RunningProcessInfo? first = firstReading.FirstOrDefault(info => info.Process.Id == current.Id);
            RunningProcessInfo? second = secondReading.FirstOrDefault(info => info.Process.Id == current.Id);
            Assert.NotNull(first);
            Assert.NotNull(second);

            // Assert: nothing is shared between them, and they are equal all the same
            Assert.NotSame(first.Process, second.Process);
            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
        }

        /// <summary>
        /// Verifies that descriptions of two different processes are not equal, so the comparison is
        /// doing work rather than matching everything.
        /// </summary>
        /// <remarks>Both are started from one copy of PING, so they differ in nothing but which process each is.</remarks>
        [Fact]
        public void Equality_DistinguishesDifferentProcesses()
        {
            // Arrange: two processes from one copy of PING, under a name no other process has
            using TempDirectory directory = new();
            string name = NewProcessName();
            string image = directory.GetPath($"{name}.exe");
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            using SuspendedProcess firstProcess = SuspendedProcess.Start(image);
            using SuspendedProcess secondProcess = SuspendedProcess.Start(image);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(name)]);

            // Assert: alike in everything but the process, and not equal
            Assert.NotNull(running);
            Assert.Equal(2, running.Count);
            Assert.Equal(running[0].FileName.FullName, running[1].FileName.FullName);
            Assert.Equal(running[0].Description, running[1].Description);
            Assert.Equal(running[0].ArgumentList, running[1].ArgumentList);
            Assert.Equal(running[0].SID, running[1].SID);
            Assert.NotEqual(running[0], running[1]);
        }

        /// <summary>
        /// Starts a copy of the native PING under the given name, then renames its image so nothing is left at the
        /// path it was started from.
        /// </summary>
        /// <param name="directory">The directory to put the copy in.</param>
        /// <param name="name">The name to start it under, which becomes its process name.</param>
        /// <returns>The running copy.</returns>
        private static async Task<RunningPing> StartRenamedPingAsync(TempDirectory directory, string name)
        {
            string image = directory.GetPath($"{name}.exe");
            string source = Path.Join(Environment.SystemDirectory, "PING.EXE");
            File.Copy(source, image); RunningPing.CopyMessageResources(source, image);

            // Opened before the launch: a new image's first run can be held briefly without sharing deletion.
            using SafeFileHandle imageHandle = NativeMethods.CreateFile(image, FileSystemRights.Delete, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
            RunningPing ping = await RunningPing.StartAsync(image).ConfigureAwait(true);
            try
            {
                FileSystemUtilities.RenameFile(imageHandle, directory.GetPath($"{name}.renamed"));
                return ping;
            }
            catch
            {
                ping.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Makes a process name no other process on the machine has.
        /// </summary>
        /// <returns>The name.</returns>
        private static string NewProcessName()
        {
            return $"PSADT{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
        }

        /// <summary>
        /// The reason the test reading process memory is gated, spelled once.
        /// </summary>
        private const string DebugPrivilegeSkipReason = "Requires the privilege to read another process's memory.";

        /// <summary>
        /// The reason the test describing from 32-bit Windows PowerShell is gated, spelled once.
        /// </summary>
        private const string Wow64SkipReason = "Requires the net472 test host on 64-bit Windows, and the privilege to read another process's memory.";

        /// <summary>
        /// Ends a Windows PowerShell holding a large working set, and describes every Windows PowerShell until it has gone.
        /// </summary>
        /// <returns><see langword="true"/> if a call was made wholly while the process was exiting; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="InvalidOperationException">Thrown if Windows PowerShell could not be started.</exception>
        private static async Task<bool> CallUntilAProcessHasExitedAsync()
        {
            ProcessStartInfo startInfo = new(Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(WorkingSetScript))}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // Module paths inherited from PowerShell 7 can break Windows PowerShell, and nothing here needs a module.
            startInfo.EnvironmentVariables.Remove("PSModulePath");
            using Process child = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start [{startInfo.FileName}].");
            try
            {
                // Arrange: in the job that ends it with the host, and held open with the right to wait on it, which is what tells exiting from exited
                HelperProcessJob.Add(child.SafeHandle);
                Assert.Equal("ready", await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).ConfigureAwait(true));
                using ValueProcess exiting = ValueProcess.GetProcessById(child.Id);
                bool observed = false;

                // Act
                child.Kill();
                Stopwatch ending = Stopwatch.StartNew();
                while (!exiting.HasExited)
                {
                    Assert.True(ending.Elapsed < TimeSpan.FromSeconds(30), "The process had not gone 30 seconds after it was ended.");
                    bool begunExiting = HasBegunExiting(exiting);
                    using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new("powershell")]);

                    // Assert: a call made wholly while it was exiting passed over it
                    if (begunExiting && !exiting.HasExited)
                    {
                        if (running is not null)
                        {
                            Assert.DoesNotContain(running, info => info.Process.Id == child.Id);
                        }
                        observed = true;
                    }
                }
                return observed;
            }
            finally
            {
                // Ended without raising, as one already on its way out refuses it, and that would replace a failed assertion.
                _ = PInvoke.TerminateProcess(child.SafeHandle, 1);
                _ = child.WaitForExit(30_000);
            }
        }

        /// <summary>
        /// Determines whether a process has begun exiting, which it shows by refusing its command line.
        /// </summary>
        /// <param name="process">The process to ask.</param>
        /// <returns><see langword="true"/> if the process has begun exiting but not finished; otherwise, <see langword="false"/>.</returns>
        private static bool HasBegunExiting(ValueProcess process)
        {
            try
            {
                _ = process.GetCommandLine();
                return false;
            }
            catch (InvalidOperationException)
            {
                // It has finished exiting.
                return false;
            }
            catch (UnauthorizedAccessException ex) when (ex.InnerException is Win32Exception { InnerException: NtStatusException ntStatusException } && ntStatusException.NtStatus == NTSTATUS.STATUS_PROCESS_IS_TERMINATING)
            {
                return true;
            }
        }

        /// <summary>
        /// Replaces the access list of a process's token with one refusing this caller the right to query it.
        /// </summary>
        /// <param name="hProcess">A handle to the process, opened with the right to query it.</param>
        private static void RefuseTokenQuery(SafeProcessHandle hProcess)
        {
            _ = NativeMethods.OpenProcessToken(hProcess, TOKEN_ACCESS_MASK.TOKEN_WRITE_DAC, out SafeAccessTokenHandle hToken);
            using (hToken)
            {
                ReplaceAccessList(hToken, AceQualifier.AccessDenied, (int)TOKEN_ACCESS_MASK.TOKEN_QUERY);
            }
        }

        /// <summary>
        /// Replaces the access list of a process with one granting this caller only the rights to query it, wait on it and end it.
        /// </summary>
        /// <param name="hProcess">A handle to the process, opened with the right to change its access list.</param>
        private static void GrantOnlyTheRightsToWaitOnAndEnd(SafeProcessHandle hProcess)
        {
            ReplaceAccessList(hProcess, AceQualifier.AccessAllowed, (int)(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE));
        }

        /// <summary>
        /// Replaces the access list of an object with a single entry allowing or refusing this caller the given rights.
        /// </summary>
        /// <param name="handle">A handle to the object, opened with the right to change its access list.</param>
        /// <param name="qualifier">Whether the entry allows the rights or refuses them.</param>
        /// <param name="accessMask">The rights the entry covers.</param>
        private static void ReplaceAccessList(SafeHandle handle, AceQualifier qualifier, int accessMask)
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);
            RawAcl acl = new(GenericAcl.AclRevision, 1);
            acl.InsertAce(0, new CommonAce(AceFlags.None, qualifier, accessMask, identity.User, isCallback: false, opaque: null));
            byte[] binaryForm = new byte[acl.BinaryLength];
            acl.GetBinaryForm(binaryForm, 0);
            unsafe
            {
                fixed (byte* pAcl = binaryForm)
                {
                    Assert.Equal(WIN32_ERROR.ERROR_SUCCESS, PInvoke.SetSecurityInfo((HANDLE)handle.DangerousGetHandle(), SE_OBJECT_TYPE.SE_KERNEL_OBJECT, OBJECT_SECURITY_INFORMATION.DACL_SECURITY_INFORMATION, psidOwner: default, psidGroup: default, pDacl: (ACL*)pAcl, pSacl: null));
                }
            }
        }

        /// <summary>
        /// Makes an impersonation token from this process's own with its privileges disabled, so that SeDebugPrivilege does not
        /// open a process regardless of its access list.
        /// </summary>
        /// <returns>The token, which the caller must dispose of.</returns>
        private static SafeAccessTokenHandle GetPrivilegeFreeImpersonationToken()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate | TokenAccessLevels.Query);
            _ = NativeMethods.DuplicateTokenEx(identity.AccessToken, TOKEN_ACCESS_MASK.TOKEN_ALL_ACCESS, lpTokenAttributes: null, SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation, TOKEN_TYPE.TokenImpersonation, out SafeAccessTokenHandle? token);
            try
            {
                _ = NativeMethods.AdjustTokenPrivileges(token, DisableAllPrivileges: true, NewState: default, PreviousState: default, out _);
                SafeAccessTokenHandle privilegeFree = token;
                token = null;
                return privilegeFree;
            }
            finally
            {
                token?.Dispose();
            }
        }

        /// <summary>
        /// Holds a large working set and then says so, so that ending the process takes long enough to be seen.
        /// </summary>
        private const string WorkingSetScript = "$b = New-Object byte[] (512MB); for ($i = 0; $i -lt $b.Length; $i += 4096) { $b[$i] = 1 }; [Console]::Out.WriteLine('ready'); Start-Sleep -Seconds 120";
    }
}
