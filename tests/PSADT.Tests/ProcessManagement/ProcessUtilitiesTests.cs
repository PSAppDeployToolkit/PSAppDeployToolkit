using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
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
    /// Tests the process queries against the process running the tests.
    /// </summary>
    /// <remarks>
    /// Every one of these is a kernel query wrapped in a fallback chain, and the test host is the one
    /// process this assembly can always open, so it is the subject throughout. Where the framework can
    /// answer the same question by another route - the current process identifier, the module file name,
    /// the current identity - that answer is the oracle rather than a value written into the test.
    /// <para>
    /// Queries against processes belonging to other accounts need elevation and are covered separately. The
    /// exception is the kernel query that names a process by its identifier, which needs no handle: it is
    /// tested against csrss, and from 32-bit Windows PowerShell for its WOW64 branch. A command line that is
    /// blank, or emptied or pointed somewhere unreadable by its own process, needs a process of its own to have one,
    /// as does a loader's path that differs from the kernel's, or that has yet to be set up, or that is read from
    /// 32-bit Windows PowerShell for its WOW64 branch, and a process that refuses to be queried.
    /// </para>
    /// </remarks>
    public sealed class ProcessUtilitiesTests
    {
        /// <summary>
        /// Verifies that the parent identifier names a process that is really there, which is what makes
        /// it usable for anything.
        /// </summary>
        [Fact]
        public void GetParentProcess_ResolvesToALiveProcess()
        {
            // Arrange
            using ValueProcess current = ValueProcess.GetCurrentProcess();

            // Act
            using ValueProcess? parent = ProcessUtilities.GetParentProcess();

            // Assert
            Assert.NotNull(parent);
            Assert.Equal(current.ParentId, parent.Id);
            Assert.False(string.IsNullOrWhiteSpace(parent.ProcessName));
            Assert.False(parent.HasExited);
        }

        /// <summary>
        /// Verifies that zero, which no process this can open has, is refused as out of range before anything is opened.
        /// </summary>
        [Fact]
        public void GetParentProcess_RefusesZero()
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ProcessUtilities.GetParentProcess(0));
        }

        /// <summary>
        /// Verifies that the parent of a process this caller may not query is refused, as the process has to be opened to be
        /// asked for it.
        /// </summary>
        /// <remarks>A suspended process stands in, granting only the right to wait on it to a token whose privileges are
        /// disabled, so SeDebugPrivilege cannot see past that.</remarks>
        [Fact]
        public void GetParentProcess_RefusesAProcessTheCallerMayNotQuery()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ProcessAccessList.GrantOnly(subject.Handle, PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act & Assert: there to be waited on, but not queried
            _ = WindowsIdentity.RunImpersonated(token, () =>
            {
                NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, subject.Id).Dispose();
                return Assert.Throws<UnauthorizedAccessException>(() => ProcessUtilities.GetParentProcess(subject.Id));
            });
        }

        /// <summary>
        /// Verifies that walking up the parent chain terminates and never repeats a process.
        /// </summary>
        /// <remarks>
        /// Identifiers are reused by the operating system, so a chain walked without a guard can close
        /// into a loop. The walk keeps the ones it has seen for exactly that reason. A real chain never reaches
        /// that guard. The age check ends any loop first. This checks only that the walk ends without repeating.
        /// </remarks>
        [Fact]
        public void GetParentProcesses_TerminatesWithoutRepeating()
        {
            // Arrange
            using ValueProcess current = ValueProcess.GetCurrentProcess();

            // Act
            IReadOnlyList<int> ancestorIds = [.. ProcessUtilities.GetParentProcesses().Select(static p =>
            {
                using (p)
                {
                    return p.Id;
                }
            })];

            // Assert
            HashSet<int> seen = [];
            foreach (int ancestorId in ancestorIds)
            {
                Assert.True(seen.Add(ancestorId), $"Process {ancestorId.ToString(System.Globalization.CultureInfo.InvariantCulture)} appears twice in the chain.");
            }

            // The immediate parent heads the chain, so whatever else is on it, that much is known
            Assert.NotEmpty(ancestorIds);
            Assert.Equal(current.ParentId, ancestorIds[0]);
        }

        /// <summary>
        /// Verifies that each process in the parent chain is the parent of the one before it.
        /// </summary>
        [Fact]
        public void GetParentProcesses_ReturnsEachParentInTurn()
        {
            // Act
            IReadOnlyList<int> ancestorIds = [.. ProcessUtilities.GetParentProcesses().Select(static p =>
            {
                using (p)
                {
                    return p.Id;
                }
            })];

            // Assert
            for (int i = 1; i < ancestorIds.Count; i++)
            {
                using ValueProcess? parent = ProcessUtilities.GetParentProcess((uint)ancestorIds[i - 1]);
                Assert.Equal(parent?.Id, ancestorIds[i]);
            }
        }

        /// <summary>
        /// Verifies that the walk stops at a parent whose identifier Windows has given to a process younger than the
        /// child, rather than taking that process for the parent.
        /// </summary>
        [Fact]
        public void GetParentProcesses_StopsAtAParentWhoseIdentifierWasReused()
        {
            // Arrange: a child of a process started for it, which the walk goes through while that process exists
            using SuspendedProcess parent = SuspendedProcess.Start();
            using SuspendedProcess child = SuspendedProcess.Start(parent);
            int[] expectedIds = [(int)parent.Id, (int)PInvoke.GetCurrentProcessId()];
            Assert.Equal(expectedIds, GetAncestorIds(child.Id).Take(2));

            // The parent exits, and a process started after the child is given its identifier
            parent.Dispose();
            using SuspendedProcess? reuser = SuspendedProcess.StartWithId(parent.Id, TimeSpan.FromMinutes(2));
            Assert.SkipWhen(reuser is null, "Windows did not give the exited parent's identifier to another process in time.");

            // Act & Assert
            Assert.Empty(GetAncestorIds(child.Id));
        }

        /// <summary>
        /// Verifies that a parent the walk returns holds a handle to its process, so it can still give its exit code
        /// once every other handle to that process has closed.
        /// </summary>
        [Fact]
        public void GetParentProcesses_ReturnsParentsThatHoldTheirOwnHandle()
        {
            // Arrange: a child of a process started for it, walked up to that process
            using SuspendedProcess parent = SuspendedProcess.Start();
            using SuspendedProcess child = SuspendedProcess.Start(parent);
            using ValueProcess? walked = ProcessUtilities.GetParentProcesses(child.Id).FirstOrDefault();
            Assert.NotNull(walked);
            Assert.Equal((int)parent.Id, walked.Id);

            // Act: the parent exits with 1, and the test's own handle to it closes
            parent.Dispose();

            // Assert: a Process gives an exit code only through a handle it holds
            Assert.Equal(1, walked.ExitCode);
        }

        /// <summary>
        /// Verifies that the walk up from a process this host starts goes through this host to this host's own parent,
        /// so the walk carries on past the immediate parent.
        /// </summary>
        [Fact]
        public void GetParentProcesses_WalksPastTheImmediateParent()
        {
            // Arrange: a child of this host, whose first two ancestors are this host and its parent
            using ValueProcess current = ValueProcess.GetCurrentProcess();
            using SuspendedProcess child = SuspendedProcess.Start();
            int[] expectedIds = [(int)PInvoke.GetCurrentProcessId(), current.ParentId];

            // Act & Assert
            Assert.Equal(expectedIds, GetAncestorIds(child.Id).Take(2));
        }

        /// <summary>
        /// Verifies that walking up from an identifier no process can have is refused as a bad argument, as opening
        /// that identifier is.
        /// </summary>
        [Fact]
        public void GetParentProcesses_RefusesAnIdentifierNoProcessCanHave()
        {
            _ = Assert.Throws<ArgumentException>(static () => ProcessUtilities.GetParentProcess(uint.MaxValue));
            _ = Assert.Throws<ArgumentException>(static () => ProcessUtilities.GetParentProcesses(uint.MaxValue).FirstOrDefault());
        }

        /// <summary>
        /// Verifies that an identifier that cannot name a process is rejected as a bad argument rather
        /// than answered, so a caller passing a default value is told about it.
        /// </summary>
        /// <remarks>The walk is refused as it is asked for rather than as it is enumerated, which an iterator
        /// would otherwise defer until the first result was wanted.</remarks>
        [Fact]
        public void TheIdentifierOverloads_RejectAnUnusableIdentifier()
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ProcessUtilities.GetParentProcess(0));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ProcessUtilities.GetParentProcesses(0));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ProcessUtilities.GetProcessCommandLine(0));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => ProcessUtilities.GetProcessImageName(0));
        }

        /// <summary>
        /// Verifies that a 64-bit caller is told it can enumerate the modules of any process, whatever that
        /// process was built for.
        /// </summary>
        /// <remarks>The architecture only limits a caller running under WOW64, so this answers without asking
        /// the kernel at all. The test hosts are 64-bit, which is what makes this the branch they reach.</remarks>
        [Fact]
        public void CanEnumerateProcessModules_AllowsAnyProcessForA64BitCaller()
        {
            // Arrange
            Assert.SkipUnless(Environment.Is64BitProcess, "Requires a 64-bit test host.");
            using Process current = Process.GetCurrentProcess();

            // Act & Assert
            Assert.True(ProcessUtilities.CanEnumerateProcessModules(current.SafeHandle));
        }

        /// <summary>
        /// Verifies that a caller running under WOW64 is told it cannot enumerate the modules of a native
        /// 64-bit process, which is the refusal the version resource reader turns into a fallback.
        /// </summary>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task CanEnumerateProcessModules_RefusesANative64BitProcessFromA32BitCallerAsync()
        {
            // Arrange: this test host, which is native 64-bit
            using Process current = Process.GetCurrentProcess();

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($"[PSADT.ProcessManagement.ProcessUtilities].GetMethod('CanEnumerateProcessModules', [System.Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @([System.Diagnostics.Process]::GetProcessById({current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}).SafeHandle))").ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(bool.FalseString, result.Value);
        }

        /// <summary>
        /// Verifies that a caller running under WOW64 is told it can enumerate the modules of a process sharing
        /// its architecture, so the refusal above is about the architecture rather than about WOW64 itself.
        /// </summary>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task CanEnumerateProcessModules_AllowsA32BitProcessFromA32BitCallerAsync()
        {
            // Act: the 32-bit host asks about itself
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync("[PSADT.ProcessManagement.ProcessUtilities].GetMethod('CanEnumerateProcessModules', [System.Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @([System.Diagnostics.Process]::GetCurrentProcess().SafeHandle))").ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(bool.TrueString, result.Value);
        }

        /// <summary>
        /// Verifies that a process started through a junction is named by the path it was started through, which its loader
        /// keeps where the kernel follows the junction.
        /// </summary>
        [Fact]
        public async Task GetMainModuleFileName_NamesThePathAProcessWasStartedThroughAsync()
        {
            // Arrange: a copy of PING under a name no other process has, started through a junction to its directory
            using TempDirectory directory = new();
            string name = $"PSADT{Guid.NewGuid().ToString("N", System.Globalization.CultureInfo.InvariantCulture)}.exe";
            string target = directory.CreateSubdirectory("Target").FullName;
            string image = System.IO.Path.Join(target, name);
            string source = System.IO.Path.Join(Environment.SystemDirectory, "PING.EXE");
            System.IO.File.Copy(source, image); RunningPing.CopyMessageResources(source, image);
            directory.OpenForDeletion(image);
            string junctionImage = System.IO.Path.Join(directory.CreateJunction("Junction", target), name);
            using RunningPing ping = await RunningPing.StartAsync(junctionImage).ConfigureAwait(true);

            // Act
            string? fileName = ProcessUtilities.GetMainModuleFileName(ping.Process.SafeHandle);

            // Assert: the kernel follows the junction
            Assert.Equal(junctionImage, fileName, ignoreCase: true);
            Assert.Equal(image, ProcessUtilities.GetProcessImageName((uint)ping.Process.Id).FullName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a 64-bit caller names a 32-bit process by its loader's path, which the native loader in it lists too.
        /// </summary>
        [Fact]
        public async Task GetMainModuleFileName_NamesA32BitProcessFromA64BitCallerAsync()
        {
            // Arrange: a 32-bit PING
            Assert.SkipUnless(Environment.Is64BitProcess && TestEnvironment.Wow64PingExecutable.Exists, "Requires a 64-bit test host on 64-bit Windows.");
            using RunningPing ping = await RunningPing.StartAsync(TestEnvironment.Wow64PingExecutable.FullName).ConfigureAwait(true);

            // Act & Assert
            Assert.Equal(TestEnvironment.Wow64PingExecutable.FullName, ProcessUtilities.GetMainModuleFileName(ping.Process.SafeHandle), ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a caller running under WOW64 names a 32-bit process by its loader's path, read from the PEB laid out as
        /// a 32-bit caller reads it.
        /// </summary>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task GetMainModuleFileName_NamesA32BitProcessFromA32BitCallerAsync()
        {
            // Arrange: a 32-bit PING
            using RunningPing ping = await RunningPing.StartAsync(TestEnvironment.Wow64PingExecutable.FullName).ConfigureAwait(true);

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($"[PSADT.ProcessManagement.ProcessUtilities].GetMethod('GetMainModuleFileName', [System.Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @([System.Diagnostics.Process]::GetProcessById({ping.Process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}).SafeHandle))").ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(TestEnvironment.Wow64PingExecutable.FullName, result.Value, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a caller running under WOW64 is refused the loader's path of a native 64-bit process, whose modules it
        /// cannot read, as it is refused their version resource.
        /// </summary>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task GetMainModuleFileName_RefusesANative64BitProcessFromA32BitCallerAsync()
        {
            // Arrange: this test host, which is native 64-bit
            using Process current = Process.GetCurrentProcess();

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($"[PSADT.ProcessManagement.ProcessUtilities].GetMethod('GetMainModuleFileName', [System.Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @([System.Diagnostics.Process]::GetProcessById({current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}).SafeHandle))").ConfigureAwait(true);

            // Assert
            Assert.True(result.ExceptionType is not null, result.Describe());
            Assert.Equal(typeof(NotSupportedException).FullName, result.ExceptionType);
        }

        /// <summary>
        /// Verifies that a process yet to load its image gives no loader's path, which is what tells a caller to fall back on
        /// the kernel's, and that finding there is no loader's data raises nothing.
        /// </summary>
        [Fact]
        public void GetMainModuleFileName_ReportsNoneForAProcessThatHasNotStarted()
        {
            // Arrange: created suspended, the process never loads anything
            using SuspendedProcess process = SuspendedProcess.Start();
            List<string> thrown = [];

            // Act
            string? fileName = FirstChanceExceptions.Record(() => ProcessUtilities.GetMainModuleFileName(process.Handle), thrown);

            // Assert
            Assert.Null(fileName);
            Assert.Empty(thrown);
        }

        /// <summary>
        /// Verifies that a process whose loader lists no modules, as a starting process's does at first, gives no loader's path
        /// rather than failing.
        /// </summary>
        /// <remarks>For some tens of microseconds after a process starts, its loader's data is there but does not list the image
        /// yet. This one's loader's data is pointed at a copy that lists nothing, which holds it there.</remarks>
        [Fact]
        public async Task GetMainModuleFileName_ReportsNoneForAProcessWhoseLoaderListsNoModulesAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NoModulesListed).ConfigureAwait(true);

            // Act & Assert
            Assert.Null(ProcessUtilities.GetMainModuleFileName(process.Process.SafeHandle));
        }

        /// <summary>
        /// Verifies that a process that has exited refuses its loader's path with ERROR_PARTIAL_COPY, as its memory has gone.
        /// </summary>
        [Fact]
        public void GetMainModuleFileName_RefusesAProcessThatHasExited()
        {
            // Arrange: ended, but still held open
            using SuspendedProcess process = SuspendedProcess.Start();
            Assert.True(PInvoke.TerminateProcess(process.Handle, 1));
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(process.Handle, 30_000));

            // Act & Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_PARTIAL_COPY, Assert.Throws<Win32Exception>(() => ProcessUtilities.GetMainModuleFileName(process.Handle)).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a process that has cleared the image base its PEB records gives no loader's path, as there is no image
        /// left to name, rather than failing.
        /// </summary>
        [Fact]
        public async Task GetMainModuleFileName_ReportsNoneForAProcessThatClearedItsImageBaseAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.ImageBaseCleared).ConfigureAwait(true);

            // Act & Assert
            Assert.Null(ProcessUtilities.GetMainModuleFileName(process.Process.SafeHandle));
        }

        /// <summary>
        /// Verifies that a process that has pointed its loader's name for its image at memory nothing has mapped refuses it with
        /// ERROR_PARTIAL_COPY, as one that has begun exiting does.
        /// </summary>
        [Fact]
        public async Task GetMainModuleFileName_RefusesANameInUnmappedMemoryAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NameUnmapped).ConfigureAwait(true);

            // Act & Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_PARTIAL_COPY, Assert.Throws<Win32Exception>(() => ProcessUtilities.GetMainModuleFileName(process.Process.SafeHandle)).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a process that has pointed its loader's name for its image above any memory user code may read refuses it
        /// as a bad image, which is what the runtime makes of the error the read comes to.
        /// </summary>
        [Fact]
        public async Task GetMainModuleFileName_RefusesANameOutOfUserSpaceAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NameOutOfUserSpace).ConfigureAwait(true);

            // Act
            BadImageFormatException refusal = Assert.Throws<BadImageFormatException>(() => ProcessUtilities.GetMainModuleFileName(process.Process.SafeHandle));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_NOACCESS, Assert.IsType<Win32Exception>(refusal.InnerException).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that this process's image base is where the framework has its main module, with its loader's data found too.
        /// </summary>
        [Fact]
        public void GetImageBaseAddress_FindsTheImageOfThisProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_VM_READ, bInheritHandle: false, (uint)current.Id);

            // Act
            nint imageBase = ProcessUtilities.GetImageBaseAddress(hProcess, out nint loaderData);

            // Assert
            Assert.Equal(current.MainModule?.BaseAddress, imageBase);
            Assert.NotEqual(0, loaderData);
        }

        /// <summary>
        /// Verifies that a process that has yet to run already has the image base its PEB records, where its image's headers are,
        /// though its loader has yet to start.
        /// </summary>
        [Fact]
        public void GetImageBaseAddress_FindsTheImageOfAProcessThatHasYetToRun()
        {
            // Arrange
            using SuspendedProcess process = SuspendedProcess.Start();

            // Act
            nint imageBase = ProcessUtilities.GetImageBaseAddress(process.Handle, out nint loaderData);

            // Assert: the image's DOS header is there, while the loader's data is not
            Span<byte> signature = stackalloc byte[2];
            _ = NativeMethods.ReadProcessMemory(process.Handle, imageBase, signature, out _);
            Assert.Equal((byte)'M', signature[0]);
            Assert.Equal((byte)'Z', signature[1]);
            Assert.Equal(0, loaderData);
        }

        /// <summary>
        /// Verifies that a process that has cleared the image base its PEB records gives zero for it, while its loader's data is
        /// still found.
        /// </summary>
        [Fact]
        public async Task GetImageBaseAddress_ReportsZeroForAProcessThatClearedItAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.ImageBaseCleared).ConfigureAwait(true);

            // Act
            nint imageBase = ProcessUtilities.GetImageBaseAddress(process.Process.SafeHandle, out nint loaderData);

            // Assert
            Assert.Equal(0, imageBase);
            Assert.NotEqual(0, loaderData);
        }

        /// <summary>
        /// Verifies that a process that has exited refuses its image base with ERROR_PARTIAL_COPY, as its memory has gone.
        /// </summary>
        [Fact]
        public void GetImageBaseAddress_RefusesAProcessThatHasExited()
        {
            // Arrange: ended, but still held open
            using SuspendedProcess process = SuspendedProcess.Start();
            Assert.True(PInvoke.TerminateProcess(process.Handle, 1));
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(process.Handle, 30_000));

            // Act & Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_PARTIAL_COPY, Assert.Throws<Win32Exception>(() => ProcessUtilities.GetImageBaseAddress(process.Handle, out _)).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that the command line read out of this process names the host that is running.
        /// </summary>
        /// <remarks>
        /// Read from the process block rather than from the framework, which cannot report another
        /// process's command line at all. That is the reason this wrapper exists, so the assertion is that
        /// what comes back matches what the framework can see for this process specifically.
        /// </remarks>
        [Fact]
        public void GetProcessCommandLine_ReportsTheCommandLineOfThisProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            string? moduleName = current.MainModule?.ModuleName;
            Assert.NotNull(moduleName);

            // Act
            string? commandLine = ProcessUtilities.GetProcessCommandLine((uint)current.Id);

            // Assert
            Assert.False(string.IsNullOrWhiteSpace(commandLine));
            Assert.Contains(moduleName, commandLine, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a process that has emptied its own command line, as a program hiding a secret may, is reported as
        /// having none rather than failing.
        /// </summary>
        /// <remarks>The kernel answers that there is none, as it does for its own processes.</remarks>
        [Fact]
        public async Task GetProcessCommandLine_ReportsNoneForAProcessThatEmptiedItsOwnAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Emptied).ConfigureAwait(true);

            // Act & Assert
            Assert.Null(ProcessUtilities.GetProcessCommandLine((uint)process.Process.Id));
        }

        /// <summary>
        /// Verifies that a process started with nothing but spaces for a command line is reported as having none rather than
        /// failing.
        /// </summary>
        [Fact]
        public void GetProcessCommandLine_ReportsNoneForABlankCommandLine()
        {
            // Arrange
            using SuspendedProcess process = SuspendedProcess.Start(System.IO.Path.Join(Environment.SystemDirectory, "PING.EXE"), "   ");

            // Act & Assert
            Assert.Null(ProcessUtilities.GetProcessCommandLine(process.Id));
        }

        /// <summary>
        /// Verifies that an identifier no process can have is refused as a bad argument, as opening it is.
        /// </summary>
        [Fact]
        public void GetProcessCommandLine_RefusesAnIdentifierNoProcessCanHave()
        {
            _ = Assert.Throws<ArgumentException>(static () => ProcessUtilities.GetProcessCommandLine(uint.MaxValue));
        }

        /// <summary>
        /// Verifies that the command line of a process this caller may not query is refused, as the process has to be opened to
        /// be asked for it.
        /// </summary>
        /// <remarks>A suspended process stands in, granting only the right to wait on it to a token whose privileges are
        /// disabled, so SeDebugPrivilege cannot see past that.</remarks>
        [Fact]
        public void GetProcessCommandLine_RefusesAProcessTheCallerMayNotQuery()
        {
            // Arrange
            using SuspendedProcess subject = SuspendedProcess.Start();
            ProcessAccessList.GrantOnly(subject.Handle, PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE);
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();

            // Act & Assert: there to be waited on, but not queried
            _ = WindowsIdentity.RunImpersonated(token, () =>
            {
                NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, bInheritHandle: false, subject.Id).Dispose();
                return Assert.Throws<UnauthorizedAccessException>(() => ProcessUtilities.GetProcessCommandLine(subject.Id));
            });
        }

        /// <summary>
        /// Verifies that the command line of a process that has pointed it at memory nothing has mapped is refused with the status
        /// the kernel answered with, as an isolated process's is.
        /// </summary>
        [Fact]
        public async Task GetProcessCommandLine_RefusesACommandLineInUnmappedMemoryAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.Unmapped).ConfigureAwait(true);

            // Act
            Win32Exception refusal = Assert.Throws<Win32Exception>(() => ProcessUtilities.GetProcessCommandLine((uint)process.Process.Id));

            // Assert
            Assert.Equal(NTSTATUS.STATUS_PARTIAL_COPY, Assert.IsType<NtStatusException>(refusal.InnerException).NtStatus);
        }

        /// <summary>
        /// Verifies that the command line of a process that has pointed it above any memory user code may read is refused as a
        /// bad image, which is what the runtime makes of the error the kernel's answer comes to.
        /// </summary>
        [Fact]
        public async Task GetProcessCommandLine_RefusesACommandLineOutOfUserSpaceAsync()
        {
            // Arrange
            using EditedCommandLineProcess process = await EditedCommandLineProcess.StartAsync(CommandLineEdit.OutOfUserSpace).ConfigureAwait(true);

            // Act
            BadImageFormatException refusal = Assert.Throws<BadImageFormatException>(() => ProcessUtilities.GetProcessCommandLine((uint)process.Process.Id));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_NOACCESS, Assert.IsType<Win32Exception>(refusal.InnerException).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a handle that cannot name a process is rejected as a bad argument before any way of asking is tried.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void GetProcessImageName_RejectsAnUnusableHandle()
        {
            // Arrange
            using SafeProcessHandle invalid = new(IntPtr.Zero, ownsHandle: false);
            SafeProcessHandle closed = NativeMethods.GetCurrentProcess();
            closed.Dispose();

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(static () => ProcessUtilities.GetProcessImageName(null!));
            _ = Assert.Throws<ObjectDisposedException>(() => ProcessUtilities.GetProcessImageName(closed));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => ProcessUtilities.GetProcessImageName(invalid));
        }

        /// <summary>
        /// Verifies that the image name read for this process matches the module the framework reports.
        /// </summary>
        /// <remarks>
        /// This is what the fallback chain exists to produce. The query is tried five ways in turn - a
        /// kernel information class, the standard process API, a Windows XP era API, and two more
        /// information classes - because each fails in a different situation, and any of them landing on
        /// the wrong answer would be invisible without comparing against a known one.
        /// </remarks>
        [Fact]
        public void GetProcessImageName_MatchesTheModuleTheFrameworkReports()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            System.IO.FileInfo fromProcess = ProcessUtilities.GetProcessImageName((uint)current.Id);

            // Assert
            Assert.Equal(TestEnvironment.TestHostExecutable.FullName, fromProcess.FullName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that an image named with white space alone is named in full rather than by its folder.
        /// </summary>
        [Fact]
        public void GetProcessImageName_FindsAnImageNamedWithWhiteSpaceAlone()
        {
            // Arrange: a copy of PING named with a no-break space alone
            using TempDirectory temp = new();
            string image = temp.GetPath("\u00A0");

            // The prefix stops .NET Framework trimming the no-break space.
            System.IO.File.Copy(System.IO.Path.Join(Environment.SystemDirectory, "PING.EXE"), @"\\?\" + image);
            temp.OpenForDeletion(@"\\?\" + image);
            using SuspendedProcess process = SuspendedProcess.Start(image);

            // Act
            System.IO.FileInfo found = ProcessUtilities.GetProcessImageName(process.Id);

            // Assert
            Assert.Equal("\u00A0", found.Name);
            Assert.Equal(temp.Directory.Name, found.Directory?.Name);
            Assert.EndsWith(@"\" + System.IO.Path.Join(temp.Directory.Name, "\u00A0"), found.FullName, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that the handle-based kernel queries name an image named with white space alone in full.
        /// </summary>
        /// <param name="informationClass">The information class to query, by name.</param>
        /// <exception cref="InvalidOperationException">Thrown if the method this calls has been renamed.</exception>
        [Theory]
        [InlineData("ProcessImageFileName")]
        [InlineData("ProcessImageFileNameWin32")]
        public void QueryProcessImageFileNameCommon_KeepsAnImageNamedWithWhiteSpaceAlone(string informationClass)
        {
            // Arrange: a copy of PING named with a no-break space alone
            using TempDirectory temp = new();
            string image = temp.GetPath("\u00A0");

            // The prefix stops .NET Framework trimming the no-break space.
            System.IO.File.Copy(System.IO.Path.Join(Environment.SystemDirectory, "PING.EXE"), @"\\?\" + image);
            temp.OpenForDeletion(@"\\?\" + image);
            using SuspendedProcess process = SuspendedProcess.Start(image);
            MethodInfo query = typeof(ProcessUtilities).GetMethod("QueryProcessImageFileNameCommon", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("ProcessUtilities no longer carries QueryProcessImageFileNameCommon for the test to call.");

            // Act
            string name = Assert.IsType<string>(query.Invoke(null, [process.Handle, Enum.Parse(query.GetParameters()[1].ParameterType, informationClass)]));

            // Assert
            Assert.EndsWith("\\" + temp.Directory.Name + "\\\u00A0", name, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that each route the handle overload takes names an image named with white space alone in full.
        /// </summary>
        /// <param name="route">The route to call, by name.</param>
        /// <exception cref="InvalidOperationException">Thrown if the route has been renamed.</exception>
        [Theory]
        [InlineData("QueryFullProcessImageName")]
        [InlineData("GetProcessImageFileName")]
        [InlineData("QueryProcessImageFileNameWin32")]
        [InlineData("QueryProcessImageFileName")]
        public void GetProcessImageName_NamesAnImageNamedWithWhiteSpaceAloneByEveryHandleRoute(string route)
        {
            // Arrange: a copy of PING named with a no-break space alone
            using TempDirectory temp = new();
            string image = temp.GetPath("\u00A0");

            // The prefix stops .NET Framework trimming the no-break space.
            System.IO.File.Copy(System.IO.Path.Join(Environment.SystemDirectory, "PING.EXE"), @"\\?\" + image);
            temp.OpenForDeletion(@"\\?\" + image);
            using SuspendedProcess process = SuspendedProcess.Start(image);
            MethodInfo method = typeof(ProcessUtilities).GetMethod(route, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException($"ProcessUtilities no longer carries {route} for the test to call.");
            object?[] arguments = method.GetParameters().Length is 1 ? [process.Handle] : [process.Handle, FileSystemUtilities.MakeNtPathLookupTable()];

            // Act
            System.IO.FileInfo found = Assert.IsType<System.IO.FileInfo>(method.Invoke(null, arguments));

            // Assert
            Assert.Equal("\u00A0", found.Name);
            Assert.Equal(temp.Directory.Name, found.Directory?.Name);
            Assert.EndsWith(@"\" + System.IO.Path.Join(temp.Directory.Name, "\u00A0"), found.FullName, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a process the caller cannot open is still named, since the kernel query needs no handle and
        /// every route after it does.
        /// </summary>
        [Fact(Skip = WithoutDebugPrivilegeSkipReason, SkipWhen = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetProcessImageName_NamesAProcessTheCallerCannotOpen()
        {
            // Arrange: csrss runs as the system account, so only the kernel query can name it
            int processId = GetCsrssProcessId();
            Assert.False(CanOpen(processId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION), "This account can open csrss, so the routes after the kernel query could answer instead.");

            // Act
            System.IO.FileInfo imageName = ProcessUtilities.GetProcessImageName((uint)processId);

            // Assert
            Assert.Equal(CsrssImage, imageName.FullName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a 32-bit caller names a process it cannot open, which only the WOW64 branch of the kernel
        /// query makes possible.
        /// </summary>
        [Fact(Skip = Wow64WithoutDebugPrivilegeSkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64WithoutDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task GetProcessImageName_NamesAProcessA32BitCallerCannotOpenAsync()
        {
            // Arrange: csrss runs as the system account, so only the kernel query can name it
            int processId = GetCsrssProcessId();
            Assert.False(CanOpen(processId, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION), "This account can open csrss, so the routes after the kernel query could answer instead.");

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($"[PSADT.ProcessManagement.ProcessUtilities]::GetProcessImageName([int]{processId.ToString(System.Globalization.CultureInfo.InvariantCulture)}).FullName").ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(CsrssImage, result.Value, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that the kernel query names the test host by itself, in one call with a buffer large enough for
        /// any name.
        /// </summary>
        [Fact]
        public void QuerySystemProcessIdInformationImageName_NamesTheTestHost()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            System.IO.FileInfo imageName = QuerySystemProcessIdInformationImageName((uint)current.Id);

            // Assert
            Assert.Equal(TestEnvironment.TestHostExecutable.FullName, imageName.FullName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that the kernel query refuses the system process, which has no image file, rather than inventing a
        /// path for it.
        /// </summary>
        /// <remarks>For it, the kernel answers with success and an empty name (undocumented, measured). The empty name fails
        /// the check for an NT path.</remarks>
        [Fact]
        public void QuerySystemProcessIdInformationImageName_RefusesTheSystemProcess()
        {
            _ = Assert.Throws<FormatException>(static () => QuerySystemProcessIdInformationImageName(SystemProcessId));
        }

        /// <summary>
        /// Verifies that a 32-bit caller names a native 64-bit process through the kernel query, which under WOW64
        /// never reports how long the name is.
        /// </summary>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task QuerySystemProcessIdInformationImageName_NamesANative64BitProcessFromA32BitCallerAsync()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync(QuerySystemProcessIdInformationImageNameScript(current.Id)).ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(TestEnvironment.TestHostExecutable.FullName, result.Value, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a 32-bit caller names another 32-bit process through the kernel query.
        /// </summary>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task QuerySystemProcessIdInformationImageName_NamesA32BitProcessFromA32BitCallerAsync()
        {
            // Arrange
            using RunningPing ping = await RunningPing.StartAsync(TestEnvironment.Wow64PingExecutable.FullName).ConfigureAwait(true);

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync(QuerySystemProcessIdInformationImageNameScript(ping.Process.Id)).ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(TestEnvironment.Wow64PingExecutable.FullName, result.Value, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a process started from under folders named like its volume's device is named at its real path, as
        /// only the leading device name stands for the drive.
        /// </summary>
        [Fact]
        public async Task QuerySystemProcessIdInformationImageName_SwapsOnlyTheLeadingDeviceNameForTheDriveAsync()
        {
            // Arrange: a copy of PING under folders spelling out the device name of the volume it is on
            using TempDirectory directory = new();
            string drive = directory.FullName[..2];
            string device = FileSystemUtilities.MakeNtPathLookupTable().First(pair => pair.Value.Equals(drive, StringComparison.OrdinalIgnoreCase)).Key;
            string folder = directory.CreateSubdirectory(device.TrimStart('\\')).FullName;
            string image = System.IO.Path.Join(folder, $"PSADT{Guid.NewGuid().ToString("N", System.Globalization.CultureInfo.InvariantCulture)}.exe");
            string source = System.IO.Path.Join(Environment.SystemDirectory, "PING.EXE");
            System.IO.File.Copy(source, image); RunningPing.CopyMessageResources(source, image);
            directory.OpenForDeletion(image);
            using RunningPing ping = await RunningPing.StartAsync(image).ConfigureAwait(true);

            // Act
            System.IO.FileInfo imageName = QuerySystemProcessIdInformationImageName((uint)ping.Process.Id);

            // Assert
            Assert.Equal(image, imageName.FullName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that the process behind a running service is found, and is a process that exists.
        /// </summary>
        /// <remarks>
        /// The event log service is used because it runs on every Windows installation and cannot be
        /// stopped in normal operation, so the test needs nothing set up and starts nothing itself.
        /// <para>
        /// Whether the host has exited is deliberately not asked. A service runs as the local system
        /// account, which an unelevated caller cannot open at all. Resolving the identifier
        /// through the framework is the stronger check regardless: it throws for an identifier no live
        /// process holds, so it succeeding is the proof the lookup found a real one.
        /// </para>
        /// </remarks>
        [Fact]
        public void GetServiceProcessId_FindsTheProcessBehindARunningService()
        {
            // Arrange
            using ServiceController service = new("EventLog");

            // Act
            uint processId = ProcessUtilities.GetServiceProcessId(service);

            // Assert: the event log service runs in svchost, unlike the System process
            Assert.True(processId > 0, "The event log service reported no process.");
            using Process host = Process.GetProcessById((int)processId);
            Assert.Equal("svchost", host.ProcessName, ignoreCase: true);
        }

        /// <summary>
        /// Walks up from a process, disposing of each parent found.
        /// </summary>
        /// <param name="processId">The identifier of the process to walk up from.</param>
        /// <returns>The identifier of each parent, nearest first.</returns>
        private static List<int> GetAncestorIds(uint processId)
        {
            return [.. ProcessUtilities.GetParentProcesses(processId).Select(static p =>
            {
                using (p)
                {
                    return p.Id;
                }
            })];
        }

        /// <summary>
        /// Determines whether this account can open a process with the given right.
        /// </summary>
        /// <param name="processId">The identifier of the process to open.</param>
        /// <param name="access">The right to open it with.</param>
        /// <returns><see langword="true"/> if the process opened; <see langword="false"/> if access was denied.</returns>
        private static bool CanOpen(int processId, PROCESS_ACCESS_RIGHTS access)
        {
            try
            {
                NativeMethods.OpenProcess(access, bInheritHandle: false, (uint)processId).Dispose();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Calls the kernel query directly, since the routes after it in <see cref="ProcessUtilities.GetProcessImageName(uint)"/>
        /// would hide it failing.
        /// </summary>
        /// <param name="processId">The identifier of the process to name.</param>
        /// <returns>The image the query names.</returns>
        private static System.IO.FileInfo QuerySystemProcessIdInformationImageName(uint processId)
        {
            return ProcessUtilities.QuerySystemProcessIdInformationImageName(processId, FileSystemUtilities.MakeNtPathLookupTable());
        }

        /// <summary>
        /// Builds the PowerShell that calls the kernel query directly for the given process.
        /// </summary>
        /// <param name="processId">The identifier of the process to name.</param>
        /// <returns>A script whose output is the image the query names.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        private static string QuerySystemProcessIdInformationImageNameScript(int processId)
        {
            return $$"""
                $flags = [System.Reflection.BindingFlags]'NonPublic, Static'
                $table = [PSADT.FileSystem.FileSystemUtilities].GetMethod('{{nameof(FileSystemUtilities.MakeNtPathLookupTable)}}', $flags).Invoke($null, $null)
                $arguments = [object[]]::new(2)
                $arguments[0] = [uint32]{{processId.ToString(System.Globalization.CultureInfo.InvariantCulture)}}
                $arguments[1] = $table.psobject.BaseObject
                [PSADT.ProcessManagement.ProcessUtilities].GetMethod('{{QuerySystemProcessIdInformationImageNameMethod}}', $flags).Invoke($null, $arguments).FullName
                """;
        }

        /// <summary>
        /// Finds a csrss process, which every session has and no unprivileged account can open.
        /// </summary>
        /// <returns>The identifier of the first one found.</returns>
        private static int GetCsrssProcessId()
        {
            Process[] processes = Process.GetProcessesByName("csrss");
            try
            {
                Assert.NotEmpty(processes);
                return processes[0].Id;
            }
            finally
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }
        }

        /// <summary>
        /// The kernel query's name, by which Windows PowerShell reaches it, as it is internal.
        /// </summary>
        private const string QuerySystemProcessIdInformationImageNameMethod = nameof(ProcessUtilities.QuerySystemProcessIdInformationImageName);

        /// <summary>
        /// The identifier the system process always has.
        /// </summary>
        private const uint SystemProcessId = 4;

        /// <summary>
        /// The reason the WOW64 tests are gated, spelled once.
        /// </summary>
        private const string Wow64SkipReason = "Requires the net472 test host on 64-bit Windows, which runs the code under test in 32-bit Windows PowerShell.";

        /// <summary>
        /// The reason the WOW64 test needing an unprivileged caller is gated, spelled once.
        /// </summary>
        private const string Wow64WithoutDebugPrivilegeSkipReason = "Requires the net472 test host on 64-bit Windows, and a caller without the privilege to open every process.";

        /// <summary>
        /// The reason the test needing an unprivileged caller is gated, spelled once.
        /// </summary>
        private const string WithoutDebugPrivilegeSkipReason = "Requires a caller without the privilege to open every process.";

        /// <summary>
        /// The image every csrss process runs.
        /// </summary>
        private static readonly string CsrssImage = System.IO.Path.Join(Environment.SystemDirectory, "csrss.exe");
    }
}
