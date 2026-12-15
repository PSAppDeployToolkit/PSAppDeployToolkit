using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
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
    /// test has to show where a description was read from, and starting it through a junction or by a short path
    /// where one has to show which path it was matched by. Some hold a copy suspended, where a process has to stay
    /// still or must not run, and copies of rundll32 whose version resource is edited are held once their loader has
    /// listed them. Fourteen start Windows PowerShell: three as a 32-bit caller, two to be ended while they are
    /// described, four that have edited their own command lines and five that have edited their loader's data, the
    /// last eleven describing every other Windows PowerShell running too. One names csrss, which no caller may end.
    /// </remarks>
    public sealed class RunningProcessInfoTests
    {
        /// <summary>
        /// Verifies that a process nothing else describes is described by its name, or by its image's file name for a blank one.
        /// </summary>
        /// <param name="processName">The process's name.</param>
        /// <param name="expected">The description expected.</param>
        /// <exception cref="InvalidOperationException">Thrown if RunningProcessInfo no longer has GetFallbackDescription.</exception>
        [Theory]
        [InlineData("setup", "setup")]
        [InlineData(" ", " .exe")]
        [InlineData("", " .exe")]
        public void GetFallbackDescription_UsesTheFileNameForABlankName(string processName, string expected)
        {
            // Arrange
            MethodInfo method = typeof(RunningProcessInfo).GetMethod("GetFallbackDescription", BindingFlags.NonPublic | BindingFlags.Static) ?? throw new InvalidOperationException("RunningProcessInfo no longer has GetFallbackDescription.");

            // Act & Assert
            Assert.Equal(expected, method.Invoke(null, [processName, @"C:\Program Files\Vendor\ .exe"]));
        }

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
        /// Verifies that a process started through a junction is found by that path, which only its loader keeps, as well as by
        /// the one the kernel follows it to, and is reported by the latter either way.
        /// </summary>
        [Fact]
        public async Task Get_FindsAProcessStartedThroughAJunctionByEitherPathAsync()
        {
            // Arrange: a copy of PING under a name no other process has, started through a junction to its directory
            using TempDirectory directory = new();
            (string image, string junctionImage) = CopyPingBehindAJunction(directory, NewProcessName());
            using RunningPing ping = await RunningPing.StartAsync(junctionImage).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? byJunction = RunningProcessInfo.Get([new(junctionImage)]);
            using DisposableList<RunningProcessInfo>? byTarget = RunningProcessInfo.Get([new(image)]);

            // Assert
            Assert.NotNull(byJunction);
            RunningProcessInfo matched = Assert.Single(byJunction);
            Assert.Equal(ping.Process.Id, matched.Process.Id);
            Assert.Equal(image, matched.FileName.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.NotNull(byTarget);
            Assert.Equal(ping.Process.Id, Assert.Single(byTarget).Process.Id);
        }

        /// <summary>
        /// Verifies that a process started by a short path is found by that path, which only its loader keeps, as well as by
        /// the long one the kernel's path expands to, and is reported by the latter either way.
        /// </summary>
        /// <remarks>The copy's own name is already short, so that it finds its message resources under the name it was started
        /// by; the directory it is in has a short name of its own.</remarks>
        [Fact]
        public async Task Get_FindsAProcessStartedByAShortPathByEitherPathAsync()
        {
            // Arrange: a copy of PING under a short name no other process has, in a directory with a long one
            using TempDirectory directory = new();
            string image = Path.Join(directory.CreateSubdirectory("A Long Directory Name").FullName, $"{NewShortProcessName()}.EXE");
            string source = Path.Join(Environment.SystemDirectory, "PING.EXE");
            File.Copy(source, image); RunningPing.CopyMessageResources(source, image);
            directory.OpenForDeletion(image);
            string shortImage = GetShortPath(image);
            Assert.SkipWhen(shortImage.Equals(image, StringComparison.OrdinalIgnoreCase), "The volume makes no short names.");
            Assert.Equal(Path.GetFileName(image), Path.GetFileName(shortImage), StringComparer.OrdinalIgnoreCase);
            using RunningPing ping = await RunningPing.StartAsync(shortImage).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? byShortPath = RunningProcessInfo.Get([new(shortImage)]);
            using DisposableList<RunningProcessInfo>? byLongPath = RunningProcessInfo.Get([new(image)]);

            // Assert
            Assert.NotNull(byShortPath);
            RunningProcessInfo matched = Assert.Single(byShortPath);
            Assert.Equal(ping.Process.Id, matched.Process.Id);
            Assert.Equal(image, matched.FileName.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.NotNull(byLongPath);
            Assert.Equal(ping.Process.Id, Assert.Single(byLongPath).Process.Id);
        }

        /// <summary>
        /// Verifies that the path a process's loader has for its image is read once in a call and kept, so that a later
        /// definition is matched by it although the process has refused its memory since.
        /// </summary>
        /// <remarks>The first definition names the copy somewhere it is not, so that the loader's path is read and matches
        /// neither. The memory is then refused to a token whose privileges are disabled, so SeDebugPrivilege cannot see past
        /// that, before the second definition, which only the loader's path matches.</remarks>
        [Fact]
        public async Task Get_KeepsALoaderPathForTheDefinitionsAfterTheOneThatReadItAsync()
        {
            // Arrange: a uniquely named PING copy started through a junction
            using TempDirectory directory = new();
            string junctionImage = CopyPingBehindAJunction(directory, NewProcessName()).JunctionImage;
            using RunningPing ping = await RunningPing.StartAsync(junctionImage).ConfigureAwait(true);
            ProcessDefinition throughJunction = new(junctionImage, "PSADT Test");
            DefinitionsWithAStepBetween definitions = new(new($@"C:\PSADTNoSuchDirectory\{Path.GetFileName(junctionImage)}", "PSADT Test"), () => GrantOnlyTheRightsToWaitOnAndEnd(ping.Process.SafeHandle), throughJunction);
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act: the junction's definition after the other in one call, then alone once the memory is refused
            (int? together, int? alone) = WindowsIdentity.RunImpersonated(token, () =>
            {
                using DisposableList<RunningProcessInfo>? togetherMatches = RunningProcessInfo.Get(definitions);
                using DisposableList<RunningProcessInfo>? aloneMatches = RunningProcessInfo.Get([throughJunction]);
                return (togetherMatches?.Count, aloneMatches?.Count);
            });

            // Assert: matched by the path read for the first definition, where reading it afresh is refused
            Assert.Equal(1, together);
            Assert.Null(alone);
        }

        /// <summary>
        /// Verifies that a process yet to load its image is matched by the kernel's path for it alone, rather than failing the
        /// whole call, and that finding it has no loader's path to give raises nothing.
        /// </summary>
        /// <remarks>Created suspended, the process never loads anything, so its loader has no path to give.</remarks>
        [Fact]
        public void Get_MatchesAProcessThatHasNotStartedByItsKernelPathAlone()
        {
            // Arrange: a copy of PING under a name no other process has, started suspended through a junction
            using TempDirectory directory = new();
            (string image, string junctionImage) = CopyPingBehindAJunction(directory, NewProcessName());
            using SuspendedProcess process = SuspendedProcess.Start(junctionImage);
            List<string> thrown = [];

            // Act: described by their definitions, so that only matching could read its memory
            using DisposableList<RunningProcessInfo>? byJunction = FirstChanceExceptions.Record(() => RunningProcessInfo.Get([new(junctionImage, "PSADT Test")]), thrown);
            using DisposableList<RunningProcessInfo>? byTarget = RunningProcessInfo.Get([new(image, "PSADT Test")]);

            // Assert
            Assert.Null(byJunction);
            Assert.Empty(thrown);
            Assert.NotNull(byTarget);
            Assert.Equal(process.Id, (uint)Assert.Single(byTarget).Process.Id);
        }

        /// <summary>
        /// Verifies that a process refusing this caller its memory is matched by the kernel's path for it alone, rather than
        /// failing the whole call, as its loader's cannot be read, and that its loader is not asked where the kernel's path
        /// already matches.
        /// </summary>
        /// <remarks>A protected process refuses even an elevated caller its memory. A suspended copy of PING stands in, granting
        /// only what the call opens it with to a token whose privileges are disabled, so SeDebugPrivilege cannot see past that.</remarks>
        [Fact]
        public void Get_MatchesAProcessThatRefusesItsMemoryByItsKernelPathAlone()
        {
            // Arrange: a uniquely named PING copy this caller may end but not read
            using TempDirectory directory = new();
            (string image, string junctionImage) = CopyPingBehindAJunction(directory, NewProcessName());
            using SuspendedProcess process = SuspendedProcess.Start(junctionImage);
            GrantOnlyTheRightsToWaitOnAndEnd(process.Handle);
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();
            List<string> thrown = [];

            // Act: described by their definitions, so that only matching could read its memory
            (int? byJunction, int? byTarget) = WindowsIdentity.RunImpersonated(token, () =>
            {
                using DisposableList<RunningProcessInfo>? junctionMatches = RunningProcessInfo.Get([new(junctionImage, "PSADT Test")]);
                using DisposableList<RunningProcessInfo>? targetMatches = FirstChanceExceptions.Record(() => RunningProcessInfo.Get([new(image, "PSADT Test")]), thrown);
                return (junctionMatches?.Count, targetMatches?.Count);
            });

            // Assert: where the kernel's path matched, the refusal was never met
            Assert.Null(byJunction);
            Assert.Equal(1, byTarget);
            Assert.Empty(thrown);
        }

        /// <summary>
        /// Verifies that a 32-bit caller matches a native process by the kernel's path for it alone, rather than failing the
        /// whole call, as it cannot read a 64-bit process's loader.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        [Fact(Skip = Wow64CallerSkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task Get_MatchesANativeProcessByItsKernelPathAloneFromA32BitCallerAsync()
        {
            // Arrange: a native copy of PING under a name no other process has, started suspended through a junction
            using TempDirectory directory = new();
            (string image, string junctionImage) = CopyPingBehindAJunction(directory, NewProcessName());
            using SuspendedProcess process = SuspendedProcess.Start(junctionImage);

            // Act: described by their definitions, so that only matching could read its memory
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($$"""
                $matched = foreach ($path in {{Wow64PowerShell.ToLiteral(junctionImage)}}, {{Wow64PowerShell.ToLiteral(image)}})
                {
                    $running = [PSADT.ProcessManagement.RunningProcessInfo]::Get([PSADT.ProcessManagement.ProcessDefinition[]]@([PSADT.ProcessManagement.ProcessDefinition]::new($path, 'PSADT Test')))
                    if ($running)
                    {
                        $running.Count
                        $running.Dispose()
                    }
                    else
                    {
                        0
                    }
                }
                $matched -join '|'
                """).ConfigureAwait(true);

            // Assert: matched by the target alone
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal("0|1", result.Value);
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
            directory.OpenForDeletion(directory.GetPath($"{first}.exe"));
            directory.OpenForDeletion(directory.GetPath($"{second}.exe"));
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
            directory.OpenForDeletion(image);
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
            directory.OpenForDeletion(image);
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
            directory.OpenForDeletion(image);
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
        /// Verifies that a process that has pointed its own command line at memory nothing has mapped is described by its image
        /// alone, rather than failing the whole call, as the kernel can copy only part of it.
        /// </summary>
        [Fact]
        public async Task Get_DescribesAProcessWhoseCommandLineIsInUnmappedMemoryByItsImageAloneAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Unmapped).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new("powershell")]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running, candidate => candidate.Process.Id == process.Process.Id);
            Assert.Equal("powershell.exe", info.FileName.Name, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(info.ArgumentList);
        }

        /// <summary>
        /// Verifies that a process that has pointed its own command line above any memory user code may read is described by its
        /// image alone, rather than failing the whole call, as the kernel refuses to read it.
        /// </summary>
        [Fact]
        public async Task Get_DescribesAProcessWhoseCommandLineIsOutOfUserSpaceByItsImageAloneAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.OutOfUserSpace).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new("powershell")]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running, candidate => candidate.Process.Id == process.Process.Id);
            Assert.Equal("powershell.exe", info.FileName.Name, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(info.ArgumentList);
        }

        /// <summary>
        /// Verifies that a process that has moved its own command line out of alignment is described by its image alone, rather
        /// than failing the whole call, as the kernel refuses to read it.
        /// </summary>
        [Fact]
        public async Task Get_DescribesAProcessWhoseCommandLineIsMisalignedByItsImageAloneAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Misaligned).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new("powershell")]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running, candidate => candidate.Process.Id == process.Process.Id);
            Assert.Equal("powershell.exe", info.FileName.Name, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(info.ArgumentList);
        }

        /// <summary>
        /// Verifies that a process that has cleared the image base its PEB records is matched by the kernel's path for its image
        /// alone, and a path only its loader could give matches nothing rather than failing the whole call.
        /// </summary>
        [Fact]
        public async Task Get_MatchesAProcessThatClearedItsImageBaseByTheKernelsPathAloneAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.ImageBaseCleared).ConfigureAwait(true);

            // Act: by the kernel's path, then by one only its loader could give
            using DisposableList<RunningProcessInfo>? byKernelPath = RunningProcessInfo.Get([new(Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))]);
            using DisposableList<RunningProcessInfo>? byLoaderPath = RunningProcessInfo.Get([new(@"C:\PSADTNoSuchDirectory\powershell.exe")]);

            // Assert
            Assert.NotNull(byKernelPath);
            Assert.Contains(byKernelPath, info => info.Process.Id == process.Process.Id);
            Assert.Null(byLoaderPath);
        }

        /// <summary>
        /// Verifies that a process that has pointed its loader's name for its image at memory nothing has mapped is matched by the
        /// kernel's path for its image alone, and a path only its loader could give matches nothing rather than failing the whole call.
        /// </summary>
        [Fact]
        public async Task Get_MatchesAProcessWhoseLoaderNameIsInUnmappedMemoryByTheKernelsPathAloneAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NameUnmapped).ConfigureAwait(true);

            // Act: by the kernel's path, then by one only its loader could give
            using DisposableList<RunningProcessInfo>? byKernelPath = RunningProcessInfo.Get([new(Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))]);
            using DisposableList<RunningProcessInfo>? byLoaderPath = RunningProcessInfo.Get([new(@"C:\PSADTNoSuchDirectory\powershell.exe")]);

            // Assert
            Assert.NotNull(byKernelPath);
            Assert.Contains(byKernelPath, info => info.Process.Id == process.Process.Id);
            Assert.Null(byLoaderPath);
        }

        /// <summary>
        /// Verifies that a process that has pointed its loader's name for its image above any memory user code may read is matched
        /// by the kernel's path for its image alone, and a path only its loader could give matches nothing rather than failing the
        /// whole call.
        /// </summary>
        [Fact]
        public async Task Get_MatchesAProcessWhoseLoaderNameIsOutOfUserSpaceByTheKernelsPathAloneAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NameOutOfUserSpace).ConfigureAwait(true);

            // Act: by the kernel's path, then by one only its loader could give
            using DisposableList<RunningProcessInfo>? byKernelPath = RunningProcessInfo.Get([new(Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))]);
            using DisposableList<RunningProcessInfo>? byLoaderPath = RunningProcessInfo.Get([new(@"C:\PSADTNoSuchDirectory\powershell.exe")]);

            // Assert
            Assert.NotNull(byKernelPath);
            Assert.Contains(byKernelPath, info => info.Process.Id == process.Process.Id);
            Assert.Null(byLoaderPath);
        }

        /// <summary>
        /// Verifies that a process whose loader lists no modules, as a starting process's does at first, is described by its image
        /// rather than failing the whole call.
        /// </summary>
        [Fact(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task Get_DescribesAProcessWhoseLoaderListsNoModulesAsync()
        {
            // Arrange
            using TempDirectory directory = new();
            string? expected = EditedLoaderProcess.GetImageVersionInfo(directory).FileDescription;
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NoModulesListed).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(EditedLoaderProcess.ImagePath)]);

            // Assert
            Assert.NotNull(running);
            Assert.Equal(expected, Assert.Single(running, info => info.Process.Id == process.Process.Id).Description);
        }

        /// <summary>
        /// Verifies that a process whose loader lists ntdll ahead of the image, as a starting process's can, is described by its
        /// image rather than by ntdll.
        /// </summary>
        [Fact(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task Get_DescribesTheImageOfAProcessWhoseLoaderListsNtdllFirstAsync()
        {
            // Arrange
            using TempDirectory directory = new();
            string? expected = EditedLoaderProcess.GetImageVersionInfo(directory).FileDescription;
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NtdllListedFirst).ConfigureAwait(true);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(EditedLoaderProcess.ImagePath)]);

            // Assert
            Assert.NotNull(running);
            Assert.Equal(expected, Assert.Single(running, info => info.Process.Id == process.Process.Id).Description);
        }

        /// <summary>
        /// Verifies that a process whose image's version resource leads back to itself, claims more data than an int can hold, or
        /// holds no block that can be read, is described by its name, as Windows' own reader finds no description there either,
        /// rather than the whole call never returning or failing.
        /// </summary>
        /// <param name="edit">How the image's version resource strays.</param>
        [Theory(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        [InlineData(VersionResourceEdit.NameLeadsBackToItself)]
        [InlineData(VersionResourceEdit.SizeOverflowsAnInt)]
        [InlineData(VersionResourceEdit.DataIsNotAVersionBlock)]
        [InlineData(VersionResourceEdit.FixedInfoEmpty)]
        public async Task Get_DescribesAProcessWithAMisshapenVersionResourceByItsNameAsync(VersionResourceEdit edit)
        {
            // Arrange: a copy with the edit, held once its loader has listed it
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, edit);
            using LoadedProcess process = LoadedProcess.Start(image);

            // Act: on a task of its own, failing the test if the walk never ends
            Task<DisposableList<RunningProcessInfo>?> getting = Task.Run(() => RunningProcessInfo.Get([new(image)]), TestContext.Current.CancellationToken);
            Task finished = await Task.WhenAny(getting, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.True(ReferenceEquals(finished, getting), "The call was still running after thirty seconds.");
            using DisposableList<RunningProcessInfo>? running = await getting.ConfigureAwait(true);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running);
            Assert.Equal(process.Id, (uint)info.Process.Id);
            Assert.Equal(Path.GetFileNameWithoutExtension(image), info.Description);
        }

        /// <summary>
        /// Verifies that a process whose description is padded with white space is described without it, as read from its memory.
        /// </summary>
        [Fact(Skip = DebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void Get_TrimsTheWhiteSpaceAroundADescriptionReadFromMemory()
        {
            // Arrange: a copy with its description padded, held once its loader has listed it
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, VersionResourceEdit.DescriptionPadded);
            string? padded = FileVersionInfo.GetVersionInfo(image).FileDescription;
            Assert.True(padded is [' ', .., ' '], $"The framework read [{padded}], which is not padded at both ends.");
            using LoadedProcess process = LoadedProcess.Start(image);

            // Act
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(image)]);

            // Assert
            Assert.NotNull(running);
            RunningProcessInfo info = Assert.Single(running);
            Assert.Equal(process.Id, (uint)info.Process.Id);
            Assert.Equal(padded.Trim(), info.Description);
        }

        /// <summary>
        /// Verifies that a 32-bit caller, which reads a native process's description from its file, describes it without the
        /// white space around it, as one read from the process's memory is.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanReadProcessMemoryUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task Get_TrimsTheWhiteSpaceAroundADescriptionReadFromItsFileFromA32BitCallerAsync()
        {
            // Arrange: a copy with its description padded, created suspended so that it never runs
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, VersionResourceEdit.DescriptionPadded);
            string? padded = FileVersionInfo.GetVersionInfo(image).FileDescription;
            Assert.True(padded is [' ', .., ' '], $"The framework read [{padded}], which is not padded at both ends.");
            using SuspendedProcess process = SuspendedProcess.Start(image);

            // Act: the description between bars, so that white space at either end shows
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($$"""
                $running = [PSADT.ProcessManagement.RunningProcessInfo]::Get([PSADT.ProcessManagement.ProcessDefinition[]]@([PSADT.ProcessManagement.ProcessDefinition]::new({{Wow64PowerShell.ToLiteral(image)}})))
                "$($running.Count)|$($running[0].Description)|"
                $running.Dispose()
                """).ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal($"1|{padded.Trim()}|", result.Value);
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
            directory.OpenForDeletion(image);
            using SuspendedProcess process = SuspendedProcess.Start(image);
            GrantOnlyTheRightsToWaitOnAndEnd(process.Handle);
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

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
            directory.OpenForDeletion(image);
            using SuspendedProcess process = SuspendedProcess.Start(image);
            GrantOnlyTheRightsToWaitOnAndEnd(process.Handle);
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act & Assert
            _ = WindowsIdentity.RunImpersonated(token, () => Assert.Throws<UnauthorizedAccessException>(() => RunningProcessInfo.Get([new(name)])));
        }

        /// <summary>
        /// Verifies that a process that has begun exiting is passed over rather than failing the whole call, though it reads
        /// as running until it has finished.
        /// </summary>
        /// <remarks>
        /// A process is not signalled until its address space has gone, which for a large one takes tens of milliseconds, and
        /// in that time it has no command line left to give. Windows decides how long that takes, and nothing can hold it, so
        /// the test ends a Windows PowerShell holding a large working set and describes it until it has gone. A call met it
        /// exiting where the call raised the refusal it gives and passed over it, and the test is skipped where none did.
        /// </remarks>
        [Fact]
        public async Task Get_PassesOverAProcessThatHasBegunExitingAsync()
        {
            // Act
            bool observed = await CallUntilAProcessHasExitedAsync(new("powershell"), static ex => ex is UnauthorizedAccessException { InnerException: Win32Exception { InnerException: NtStatusException ntStatusException } } && ntStatusException.NtStatus == NTSTATUS.STATUS_PROCESS_IS_TERMINATING).ConfigureAwait(true);

            // Assert
            Assert.SkipUnless(observed, "Windows finished ending the process before a call met it exiting.");
        }

        /// <summary>
        /// Verifies that a process that has begun exiting is passed over rather than failing the whole call where its loader's
        /// path is read, as it is for a definition its kernel path does not match.
        /// </summary>
        /// <remarks>As above, with the image named somewhere it is not, so that every call reads the loader's path from memory
        /// that is going, which is refused with ERROR_PARTIAL_COPY.</remarks>
        [Fact]
        public async Task Get_PassesOverAProcessThatHasBegunExitingWhileReadingItsLoaderPathAsync()
        {
            // Act
            bool observed = await CallUntilAProcessHasExitedAsync(new(@"C:\PSADTNoSuchDirectory\powershell.exe"), static ex => ex is Win32Exception { NativeErrorCode: (int)WIN32_ERROR.ERROR_PARTIAL_COPY }).ConfigureAwait(true);

            // Assert
            Assert.SkipUnless(observed, "Windows finished ending the process before a call met it exiting.");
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
            directory.OpenForDeletion(image);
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
            directory.OpenForDeletion(image);

            // Opened before the launch: a new image's first run can be held briefly without sharing deletion.
            using SafeFileHandle imageHandle = NativeMethods.CreateFile(image, FileSystemRights.Delete, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
            RunningPing? ping = await RunningPing.StartAsync(image).ConfigureAwait(true);
            try
            {
                RenameFile(imageHandle, directory.GetPath($"{name}.renamed"));
                RunningPing renamed = ping;
                ping = null;
                return renamed;
            }
            finally
            {
                ping?.Dispose();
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
        /// Makes a process name no other process on the machine has, short enough to be its own short name.
        /// </summary>
        /// <returns>The name.</returns>
        private static string NewShortProcessName()
        {
            return $"PS{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..6].ToUpperInvariant()}";
        }

        /// <summary>
        /// Copies the native PING under the given name into a directory of its own, and makes a junction to that directory.
        /// </summary>
        /// <param name="directory">The directory to put the copy's directory and the junction in.</param>
        /// <param name="name">The name to give the copy, which becomes its process name.</param>
        /// <returns>The copy's path, and its path through the junction.</returns>
        private static (string Image, string JunctionImage) CopyPingBehindAJunction(TempDirectory directory, string name)
        {
            string target = directory.CreateSubdirectory("Target").FullName;
            string image = Path.Join(target, $"{name}.exe");
            string source = Path.Join(Environment.SystemDirectory, "PING.EXE");
            File.Copy(source, image); RunningPing.CopyMessageResources(source, image);
            directory.OpenForDeletion(image);
            return (image, Path.Join(directory.CreateJunction("Junction", target), $"{name}.exe"));
        }

        /// <summary>
        /// Gets the given path with each part that has a short name given by it.
        /// </summary>
        /// <param name="path">The path, which must exist.</param>
        /// <returns>The short path.</returns>
        /// <exception cref="Win32Exception">Thrown if the short path could not be read.</exception>
        private static string GetShortPath(string path)
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern uint GetShortPathNameW(string lpszLongPath, char[] lpszShortPath, uint cchBuffer);

            char[] buffer = new char[1024];
            uint length = GetShortPathNameW(path, buffer, (uint)buffer.Length);
            return length is 0 || length >= buffer.Length ? throw new Win32Exception() : new(buffer, 0, (int)length);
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
        /// The reason the test matching from 32-bit Windows PowerShell is gated, spelled once.
        /// </summary>
        private const string Wow64CallerSkipReason = "Requires the net472 test host on 64-bit Windows, which runs the code under test in 32-bit Windows PowerShell.";

        /// <summary>
        /// Ends a Windows PowerShell holding a large working set, and describes the processes the given definition names until it has gone.
        /// </summary>
        /// <param name="definition">The definition to describe by, which names Windows PowerShell.</param>
        /// <param name="isExitingRefusal">Whether an exception a call raised is the refusal the process gives once it has begun exiting.</param>
        /// <returns><see langword="true"/> if a call made once the process had begun exiting raised that refusal and passed over it; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="InvalidOperationException">Thrown if Windows PowerShell could not be started.</exception>
        private static async Task<bool> CallUntilAProcessHasExitedAsync(ProcessDefinition definition, Predicate<Exception> isExitingRefusal)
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
                // Arrange: in the host's job, held open with the right to wait on it
                HelperProcessJob.Add(child.SafeHandle);
                Assert.Equal("ready", await BoundedRead.LineAsync(child.StandardOutput).ConfigureAwait(true));
                using ValueProcess exiting = ValueProcess.GetProcessById(child.Id);
                bool observed = false;

                // Arrange: a slow first call made beforehand
                RunningProcessInfo.Get([definition])?.Dispose();

                // Act
                child.Kill();
                Stopwatch ending = Stopwatch.StartNew();
                while (!exiting.HasExited)
                {
                    Assert.True(ending.Elapsed < TimeSpan.FromSeconds(30), "The process had not gone 30 seconds after it was ended.");
                    bool begunExiting = HasBegunExiting(exiting);
                    List<Exception> thrown = [];
                    using DisposableList<RunningProcessInfo>? running = FirstChanceExceptions.Record(() => RunningProcessInfo.Get([definition]), thrown);

                    // Assert: once it has begun exiting it is passed over, and a call that met its refusal returned all the same
                    if (begunExiting && running is not null)
                    {
                        Assert.DoesNotContain(running, info => info.Process.Id == child.Id);
                    }

                    // Count a refusal only once this child has begun exiting.
                    observed |= begunExiting && thrown.Exists(isExitingRefusal);
                }
                return observed;
            }
            finally
            {
                // Ended without raising, keeping any failed assertion in view.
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
        /// Renames the file open on a handle through the private <c language="csharp">FileSystemUtilities.RenameFile</c>, raising what it raises.
        /// </summary>
        /// <param name="fileHandle">A handle to the file, opened with the DELETE access right.</param>
        /// <param name="destinationPath">The full path to give the file.</param>
        /// <exception cref="InvalidOperationException">Thrown when FileSystemUtilities no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, as only the tests call it.")]
        private static void RenameFile(SafeFileHandle fileHandle, string destinationPath)
        {
            MethodInfo method = typeof(FileSystemUtilities).GetMethod("RenameFile", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("FileSystemUtilities no longer carries RenameFile for the tests to call.");
            try
            {
                _ = method.Invoke(obj: null, [fileHandle, destinationPath, false]);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Holds a large working set and then says so, so that ending the process takes long enough to be seen.
        /// </summary>
        private const string WorkingSetScript = "$b = New-Object byte[] (512MB); for ($i = 0; $i -lt $b.Length; $i += 4096) { $b[$i] = 1 }; [Console]::Out.WriteLine('ready'); Start-Sleep -Seconds 120";

        /// <summary>
        /// Two definitions given in turn, with a step taken between them that a call taking them cannot tell from any other list.
        /// </summary>
        /// <param name="first">The definition given first.</param>
        /// <param name="between">The step to take once the first has been taken, before the second is.</param>
        /// <param name="second">The definition given second.</param>
        private sealed class DefinitionsWithAStepBetween(ProcessDefinition first, Action between, ProcessDefinition second) : IReadOnlyList<ProcessDefinition>
        {
            /// <inheritdoc/>
            public int Count => 2;

            /// <inheritdoc/>
            public ProcessDefinition this[int index] => index switch
            {
                0 => first,
                1 => second,
                _ => throw new ArgumentOutOfRangeException(nameof(index)),
            };

            /// <inheritdoc/>
            public IEnumerator<ProcessDefinition> GetEnumerator()
            {
                yield return first;
                between();
                yield return second;
            }

            /// <inheritdoc/>
            IEnumerator IEnumerable.GetEnumerator()
            {
                return GetEnumerator();
            }
        }
    }
}
