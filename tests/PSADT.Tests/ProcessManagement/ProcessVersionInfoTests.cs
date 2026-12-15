using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Windows.Win32.System.Memory;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests reading version information out of a running process.
    /// </summary>
    /// <remarks>
    /// The point of this type is that it reads the version resource out of the process's memory rather
    /// than off the image on disk, which is what lets it describe a process whose file has since been
    /// replaced or deleted. That also makes the framework's own reader an excellent oracle: for a process
    /// whose image is untouched the two arrive at the same answer by entirely different routes, so any
    /// mistake in walking the resource in memory shows up as a disagreement.
    /// <para>
    /// Reading another process's memory needs a privilege that an ordinary account does not hold, so the
    /// reading tests are gated on it. The refusal is gated the other way, and between them one set or the
    /// other runs on any machine.
    /// </para>
    /// <para>
    /// The subject is the test host, which is certain to be running and whose image is known, except where a
    /// 32-bit process is needed: a copy of the 32-bit PING to read, or 32-bit Windows PowerShell to read from. A copy of
    /// PING started through a junction gives the path its loader was given.
    /// A second test host held suspended has yet to run, and is refused. A process whose loader has listed
    /// nothing or ntdll first, or that has cleared its image base, is a Windows PowerShell that has edited its
    /// loader's data, read against a copy of its image. An edited version resource is read from a copy of
    /// rundll32 held once its loader has listed it, before any of its own code runs.
    /// </para>
    /// </remarks>
    public sealed class ProcessVersionInfoTests
    {
        /// <summary>
        /// Verifies that the caller is said to be able to read version information exactly when it holds the privilege the reading
        /// needs, which the gates on the tests below ask about too.
        /// </summary>
        [Fact]
        public void CanGet_IsWhetherTheCallerHoldsTheDebugPrivilege()
        {
            Assert.Equal(TestEnvironment.HasDebugPrivilege, ProcessVersionInfo.CanGet);
        }

        /// <summary>
        /// Verifies that a caller without the privilege to read process memory is refused, rather than
        /// being handed an empty description it would take for a process with no version resource.
        /// </summary>
        [Fact(Skip = "Requires a caller without the privilege to read process memory.", SkipWhen = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_RefusesACallerThatCannotReadProcessMemory()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => ProcessVersionInfo.GetVersionInfo((uint)current.Id));
        }

        /// <summary>
        /// Verifies that the version information read out of the test host's memory is the same as the
        /// version information the framework reads off its image, its strings trimmed.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_MatchesWhatTheFrameworkReadsFromTheImage()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            string? imagePath = current.MainModule?.FileName;
            Assert.NotNull(imagePath);
            FileVersionInfo expected = FileVersionInfo.GetVersionInfo(imagePath);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo((uint)current.Id);

            // Assert: the strings, trimmed and with blanks read as null
            static string? Trimmed(string? value)
            {
                return value?.Trim() is { Length: > 0 } trimmed ? trimmed : null;
            }
            Assert.Equal(Trimmed(expected.CompanyName), actual.CompanyName);
            Assert.Equal(Trimmed(expected.FileDescription), actual.FileDescription);
            Assert.Equal(Trimmed(expected.FileVersion), actual.FileVersion);
            Assert.Equal(Trimmed(expected.InternalName), actual.InternalName);
            Assert.Equal(Trimmed(expected.LegalCopyright), actual.LegalCopyright);
            Assert.Equal(Trimmed(expected.OriginalFilename), actual.OriginalFilename);
            Assert.Equal(Trimmed(expected.ProductName), actual.ProductName);
            Assert.Equal(Trimmed(expected.ProductVersion), actual.ProductVersion);

            // Assert: the numbers
            Assert.Equal(expected.FileMajorPart, actual.FileMajorPart);
            Assert.Equal(expected.FileMinorPart, actual.FileMinorPart);
            Assert.Equal(expected.FileBuildPart, actual.FileBuildPart);
            Assert.Equal(expected.FilePrivatePart, actual.FilePrivatePart);
            Assert.Equal(expected.ProductMajorPart, actual.ProductMajorPart);
            Assert.Equal(expected.ProductMinorPart, actual.ProductMinorPart);
            Assert.Equal(expected.ProductBuildPart, actual.ProductBuildPart);
            Assert.Equal(expected.ProductPrivatePart, actual.ProductPrivatePart);

            // Assert: the strings a build only sometimes carries
            Assert.Equal(Trimmed(expected.Comments), actual.Comments);
            Assert.Equal(Trimmed(expected.LegalTrademarks), actual.LegalTrademarks);
            Assert.Equal(Trimmed(expected.PrivateBuild), actual.PrivateBuild);
            Assert.Equal(Trimmed(expected.SpecialBuild), actual.SpecialBuild);

            // Assert: the language, as VerLanguageName names it
            Assert.Equal(!string.IsNullOrWhiteSpace(expected.Language) ? expected.Language : null, actual.Language);

            // Assert: the flags
            Assert.Equal(expected.IsDebug, actual.IsDebug);
            Assert.Equal(expected.IsPatched, actual.IsPatched);
            Assert.Equal(expected.IsPrivateBuild, actual.IsPrivateBuild);
            Assert.Equal(expected.IsPreRelease, actual.IsPreRelease);
            Assert.Equal(expected.IsSpecialBuild, actual.IsSpecialBuild);
        }

        /// <summary>
        /// Verifies that the raw versions agree with the four parts they are assembled from, since a
        /// caller comparing versions uses the assembled one and a caller logging them uses the parts.
        /// </summary>
        /// <remarks>
        /// The raw version is the one worth having: the version string in a resource is free text and is
        /// routinely something like "10.0.19041.1 (WinBuild.160101.0800)", which does not parse, whereas
        /// the four numeric parts always do.
        /// </remarks>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_RawVersionsAgreeWithTheirParts()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            ProcessVersionInfo info = ProcessVersionInfo.GetVersionInfo((uint)current.Id);

            // Assert
            Assert.Equal(new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart), info.FileVersionRaw);
            Assert.Equal(new Version(info.ProductMajorPart, info.ProductMinorPart, info.ProductBuildPart, info.ProductPrivatePart), info.ProductVersionRaw);
        }

        /// <summary>
        /// Verifies that the image reported is the one the process is running, since everything else is
        /// read relative to it.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_ReportsTheProcessImage()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            ProcessVersionInfo info = ProcessVersionInfo.GetVersionInfo((uint)current.Id);

            // Assert
            Assert.Equal(TestEnvironment.TestHostExecutable.FullName, info.FileName.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.True(info.FileName.Exists, $"The reported image {info.FileName.FullName} does not exist.");
        }

        /// <summary>
        /// Verifies that a process started through a junction is named by the path it was started through, as its loader has
        /// it, rather than the one the kernel follows the junction to.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_NamesThePathAProcessWasStartedThroughAsync()
        {
            // Arrange: a copy of PING under a name no other process has, started through a junction to its directory
            using TempDirectory directory = new();
            string name = $"PSADT{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}.exe";
            string target = directory.CreateSubdirectory("Target").FullName;
            string image = Path.Join(target, name);
            string source = Path.Join(Environment.SystemDirectory, "PING.EXE");
            File.Copy(source, image); RunningPing.CopyMessageResources(source, image);
            directory.OpenForDeletion(image);
            string junctionImage = Path.Join(directory.CreateJunction("Junction", target), name);
            using RunningPing ping = await RunningPing.StartAsync(junctionImage).ConfigureAwait(true);

            // Act
            ProcessVersionInfo info = ProcessVersionInfo.GetVersionInfo((uint)ping.Process.Id);

            // Assert: the kernel follows the junction
            Assert.Equal(junctionImage, info.FileName.FullName, ignoreCase: true);
            Assert.Equal(image, ProcessUtilities.GetProcessImageName((uint)ping.Process.Id).FullName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a 64-bit caller reads a 32-bit process, whose image is laid out differently from its own.
        /// </summary>
        [Fact(Skip = Wow64ProcessSkipReason, SkipUnless = nameof(TestEnvironment.CanRead32BitProcessMemory), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_ReadsA32BitProcessFromA64BitCallerAsync()
        {
            // Arrange: a copy, so the framework reads the very image the process runs
            using TempDirectory directory = new();
            FileVersionInfo expected = CopyWow64Ping(directory);
            using RunningPing ping = await RunningPing.StartAsync(expected.FileName).ConfigureAwait(true);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo((uint)ping.Process.Id);

            // Assert
            Assert.Equal(expected.FileDescription, actual.FileDescription);
            Assert.Equal(expected.FileVersion, actual.FileVersion);
            Assert.Equal(new Version(expected.FileMajorPart, expected.FileMinorPart, expected.FileBuildPart, expected.FilePrivatePart), actual.FileVersionRaw);
        }

        /// <summary>
        /// Verifies that a 32-bit caller is refused a native 64-bit process before it tries to enumerate the
        /// process's modules, which WOW64 cannot do.
        /// </summary>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanReadProcessMemoryUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_RefusesANative64BitProcessFromA32BitCallerAsync()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($"[PSADT.ProcessManagement.ProcessVersionInfo]::GetVersionInfo([int]{current.Id.ToString(CultureInfo.InvariantCulture)}).FileDescription").ConfigureAwait(true);

            // Assert
            Assert.True(result.ExceptionType is not null, result.Describe());
            Assert.Equal(typeof(NotSupportedException).FullName, result.ExceptionType);
        }

        /// <summary>
        /// Verifies that a 32-bit caller still reads a 32-bit process, so the refusal is confined to the
        /// architecture WOW64 cannot read.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanReadProcessMemoryUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_ReadsA32BitProcessFromA32BitCallerAsync()
        {
            // Arrange: a copy, so the framework reads the very image the process runs
            using TempDirectory directory = new();
            FileVersionInfo expected = CopyWow64Ping(directory);
            using RunningPing ping = await RunningPing.StartAsync(expected.FileName).ConfigureAwait(true);

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($$"""
                $info = [PSADT.ProcessManagement.ProcessVersionInfo]::GetVersionInfo([int]{{ping.Process.Id.ToString(CultureInfo.InvariantCulture)}})
                "$($info.FileDescription)|$($info.FileVersionRaw)"
                """).ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal($"{expected.FileDescription}|{new Version(expected.FileMajorPart, expected.FileMinorPart, expected.FileBuildPart, expected.FilePrivatePart)}", result.Value);
        }

        /// <summary>
        /// Verifies that a 32-bit caller given a header offset that runs past the end of its address space fails as any read of
        /// such an address does, rather than with an overflow.
        /// </summary>
        /// <remarks>
        /// The process is a copy of the 32-bit PING, suspended once its loader has named its image, with the offset of its NT
        /// headers rewritten in memory to the largest a DOS header can hold.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = Wow64SkipReason, SkipUnless = nameof(TestEnvironment.CanReadProcessMemoryUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_FailsAsAReadWhereTheHeaderOffsetOverflowsFromA32BitCallerAsync()
        {
            // Arrange: the header offset rewritten once the process is held still
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int WriteProcessMemory(SafeProcessHandle hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesWritten);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int VirtualProtectEx(SafeProcessHandle hProcess, IntPtr lpAddress, nuint dwSize, PAGE_PROTECTION_FLAGS flNewProtect, out PAGE_PROTECTION_FLAGS lpflOldProtect);
            [DllImport("ntdll.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int NtSuspendProcess(SafeProcessHandle ProcessHandle);
            const int ELfanewOffset = 0x3C;
            using TempDirectory directory = new();
            FileVersionInfo copy = CopyWow64Ping(directory);
            using RunningPing ping = await RunningPing.StartAsync(copy.FileName).ConfigureAwait(true);
            using SafeProcessHandle process = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_VM_READ | PROCESS_ACCESS_RIGHTS.PROCESS_VM_WRITE | PROCESS_ACCESS_RIGHTS.PROCESS_VM_OPERATION | PROCESS_ACCESS_RIGHTS.PROCESS_SUSPEND_RESUME, bInheritHandle: false, (uint)ping.Process.Id);
            Assert.Equal(0, NtSuspendProcess(process));
            nint imageBase = ProcessUtilities.GetImageBaseAddress(process, out _);

            // Make the read-only header page copy-on-write before writing it.
            Assert.NotEqual(0, VirtualProtectEx(process, imageBase + ELfanewOffset, sizeof(int), PAGE_PROTECTION_FLAGS.PAGE_WRITECOPY, out _));
            Assert.NotEqual(0, WriteProcessMemory(process, imageBase + ELfanewOffset, BitConverter.GetBytes(int.MaxValue), sizeof(int), out _));

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($"[PSADT.ProcessManagement.ProcessVersionInfo]::GetVersionInfo([int]{ping.Process.Id.ToString(CultureInfo.InvariantCulture)}).FileDescription").ConfigureAwait(true);

            // Assert: some answer, or the read failure for an address that can't be copied from
            Assert.True(result.Value is not null || string.Equals(result.ExceptionType, typeof(Win32Exception).FullName, StringComparison.Ordinal), result.Describe());
        }

        /// <summary>
        /// Verifies that a process that has yet to run is refused, as its loader has yet to name the image there is to describe.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_RefusesAProcessThatHasYetToRun()
        {
            // Arrange: a second test host, suspended before its loader starts
            using SuspendedProcess process = SuspendedProcess.Start(TestEnvironment.TestHostExecutable.FullName);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => ProcessVersionInfo.GetVersionInfo(process.Id));
        }

        /// <summary>
        /// Verifies that a process whose loader lists no modules, as a starting process's does at first, is refused, as its loader
        /// has yet to name the image.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_RefusesAProcessWhoseLoaderListsNoModulesAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NoModulesListed).ConfigureAwait(true);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => ProcessVersionInfo.GetVersionInfo((uint)process.Process.Id));
        }

        /// <summary>
        /// Verifies that a process whose loader lists ntdll ahead of the image, as a starting process's can, is described by its
        /// image rather than by ntdll.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_ReadsTheImageOfAProcessWhoseLoaderListsNtdllFirstAsync()
        {
            // Arrange
            using TempDirectory directory = new();
            FileVersionInfo expected = EditedLoaderProcess.GetImageVersionInfo(directory);
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NtdllListedFirst).ConfigureAwait(true);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo((uint)process.Process.Id);

            // Assert
            AssertDescribes(expected, actual);
        }

        /// <summary>
        /// Verifies that a process that has cleared the image base its PEB records is refused, as it has no module left to describe.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_RefusesAProcessThatClearedItsImageBaseAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.ImageBaseCleared).ConfigureAwait(true);

            // Act & Assert
            _ = Assert.Throws<InvalidOperationException>(() => ProcessVersionInfo.GetVersionInfo((uint)process.Process.Id));
        }

        /// <summary>
        /// Verifies that each flag a version resource sets is read as set, as Windows' own reader reads it.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_ReadsEveryFlagTheResourceSets()
        {
            // Arrange: a copy whose flags are all set, held once its loader has listed it
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, VersionResourceEdit.FlagsAllSet);
            using LoadedProcess process = LoadedProcess.Start(image);
            FileVersionInfo expected = FileVersionInfo.GetVersionInfo(image);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo(process.Id);

            // Assert: Windows reads every flag as set, and so does this
            Assert.True(expected.IsDebug && expected.IsPreRelease && expected.IsPatched && expected.IsPrivateBuild && expected.IsSpecialBuild);
            Assert.True(actual.IsDebug);
            Assert.True(actual.IsPreRelease);
            Assert.True(actual.IsPatched);
            Assert.True(actual.IsPrivateBuild);
            Assert.True(actual.IsSpecialBuild);
        }

        /// <summary>
        /// Verifies that an image whose version resource strays from the layout Windows' own lookup needs, or holds no block that
        /// can be read, is described by nothing, rather than its directories being followed wherever they lead, its data read at
        /// whatever size it claims, or its block's failure escaping.
        /// </summary>
        /// <param name="edit">How the image's version resource strays.</param>
        [Theory(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        [InlineData(VersionResourceEdit.NameLeadsBackToItself)]
        [InlineData(VersionResourceEdit.SizeOverflowsAnInt)]
        [InlineData(VersionResourceEdit.SizeBeyondAWord)]
        [InlineData(VersionResourceEdit.TypeIsNotADirectory)]
        [InlineData(VersionResourceEdit.NameIsNotADirectory)]
        [InlineData(VersionResourceEdit.NamesDirectoryIsEmpty)]
        [InlineData(VersionResourceEdit.VersionTypeNamed)]
        [InlineData(VersionResourceEdit.DataIsNotAVersionBlock)]
        [InlineData(VersionResourceEdit.FixedInfoEmpty)]
        [InlineData(VersionResourceEdit.BlockReachesPastItsData)]
        [InlineData(VersionResourceEdit.TypeReadsAsA16BitKey)]
        public async Task GetVersionInfo_DescribesNothingForAMisshapenVersionResourceAsync(VersionResourceEdit edit)
        {
            // Arrange: a copy with the edit, held once its loader has listed it
            using TempDirectory directory = new();
            using LoadedProcess process = LoadedProcess.Start(EditedVersionResourceImage.Write(directory, edit));

            // Act: on a task of its own, bounding a walk that never ends
            Task<ProcessVersionInfo> reading = Task.Run(() => ProcessVersionInfo.GetVersionInfo(process.Id), TestContext.Current.CancellationToken);
            Task finished = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.True(ReferenceEquals(finished, reading), "The version resource was still being read after thirty seconds.");
            ProcessVersionInfo actual = await reading.ConfigureAwait(true);

            // Assert
            Assert.Null(actual.FileDescription);
            Assert.Equal(new Version(0, 0, 0, 0), actual.FileVersionRaw);
        }

        /// <summary>
        /// Verifies that an image named with white space alone is named in full.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void FileName_NamesAnImageNamedWithWhiteSpaceAlone()
        {
            // Arrange: a copy of PING named with a no-break space alone
            using TempDirectory directory = new();
            string image = directory.GetPath("\u00A0");

            // The prefix stops .NET Framework trimming the no-break space.
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), @"\\?\" + image);
            directory.OpenForDeletion(@"\\?\" + image);
            using LoadedProcess process = LoadedProcess.Start(image);

            // Act
            FileInfo found = ProcessVersionInfo.GetVersionInfo(process.Id).FileName;

            // Assert
            Assert.Equal("\u00A0", found.Name);
            Assert.Equal(directory.Directory.Name, found.Directory?.Name);
            Assert.EndsWith(@"\" + Path.Join(directory.Directory.Name, "\u00A0"), found.FullName, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a version resource with no translation table is still read in full, through the language and code page
        /// pairs most version resources use, as the framework reads it.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_ReadsAVersionResourceWithoutATranslationTable()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, VersionResourceEdit.TranslationMissing);
            FileVersionInfo expected = FileVersionInfo.GetVersionInfo(image);
            Assert.False(string.IsNullOrWhiteSpace(expected.FileDescription), "The framework found no description to compare against.");
            using LoadedProcess process = LoadedProcess.Start(image);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo(process.Id);

            // Assert
            AssertDescribes(expected, actual);
        }

        /// <summary>
        /// Verifies that a string is read to its terminator, as the framework reads it, whatever length it claims: some resource
        /// compilers count it in bytes, and VerQueryValue checks it as though it did, so allows a claim of twice the room the
        /// string has, past the resource for the last string in it.
        /// </summary>
        /// <param name="edit">The length the string claims.</param>
        [Theory(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        [InlineData(VersionResourceEdit.StringClaimsPastTheData)]
        [InlineData(VersionResourceEdit.StringClaimedInBytes)]
        [InlineData(VersionResourceEdit.StringClaimedWithoutItsTerminator)]
        public void GetVersionInfo_ReadsAStringToItsTerminatorWhateverLengthItClaims(VersionResourceEdit edit)
        {
            // Arrange
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, edit);
            FileVersionInfo expected = FileVersionInfo.GetVersionInfo(image);
            Assert.False(string.IsNullOrWhiteSpace(expected.ProductVersion), "The framework found no product version to compare against.");
            using LoadedProcess process = LoadedProcess.Start(image);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo(process.Id);

            // Assert
            Assert.Equal(expected.ProductVersion?.Trim(), actual.ProductVersion);
            AssertDescribes(expected, actual);
        }

        /// <summary>
        /// Verifies that a string is read without the white space around it, which the framework leaves in place.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_TrimsTheWhiteSpaceAroundAString()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, VersionResourceEdit.DescriptionPadded);
            FileVersionInfo expected = FileVersionInfo.GetVersionInfo(image);
            Assert.True(expected.FileDescription is [' ', .., ' '], $"The framework read [{expected.FileDescription}], which is not padded at both ends.");
            using LoadedProcess process = LoadedProcess.Start(image);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo(process.Id);

            // Assert
            AssertDescribes(expected, actual);
        }

        /// <summary>
        /// Verifies that an unedited copy of the image the misshapen ones are made from is read in full, so that what they lack
        /// is down to their edits.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_ReadsTheImageTheMisshapenOnesAreMadeFrom()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = EditedVersionResourceImage.Write(directory, edit: null);
            FileVersionInfo expected = FileVersionInfo.GetVersionInfo(image);
            using LoadedProcess process = LoadedProcess.Start(image);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo(process.Id);

            // Assert
            AssertDescribes(expected, actual);
        }

        /// <summary>
        /// Verifies that the description put in a log names the image and its version, since that is what
        /// it is read for.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void ToString_NamesTheImageAndItsVersion()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            ProcessVersionInfo info = ProcessVersionInfo.GetVersionInfo((uint)current.Id);
            string described = info.ToString();

            // Assert: the version on its own line, apart from the product version
            Assert.False(string.IsNullOrWhiteSpace(described));
            Assert.Equal(current.ProcessName, Path.GetFileNameWithoutExtension(info.FileName.Name), ignoreCase: true);
            Assert.Contains($"File:             {info.FileName}", described, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(info.FileVersion));
            Assert.Contains($"FileVersion:      {info.FileVersion}", described, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that an identifier no process is using is refused rather than described.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_RefusesAnIdentifierThatIsNotAProcess()
        {
            _ = Assert.Throws<ArgumentException>(static () => ProcessVersionInfo.GetVersionInfo(int.MaxValue));
        }

        /// <summary>
        /// Copies the 32-bit PING into the given directory, reading its version before the native MUI file it needs is put beside it.
        /// </summary>
        /// <param name="directory">The directory to copy it into.</param>
        /// <returns>The copy's own version information, which names its path.</returns>
        private static FileVersionInfo CopyWow64Ping(TempDirectory directory)
        {
            string image = directory.GetPath(TestEnvironment.Wow64PingExecutable.Name);
            File.Copy(TestEnvironment.Wow64PingExecutable.FullName, image);
            directory.OpenForDeletion(image);
            FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(image);
            RunningPing.CopyMessageResources(TestEnvironment.Wow64PingExecutable.FullName, image);
            return versionInfo;
        }

        /// <summary>
        /// Asserts that what was read out of a process describes the image the framework read: its description and original
        /// name, trimmed as this type trims them, and its version.
        /// </summary>
        /// <param name="expected">The image's version information, as the framework reads it.</param>
        /// <param name="actual">The version information read out of the process.</param>
        private static void AssertDescribes(FileVersionInfo expected, ProcessVersionInfo actual)
        {
            Assert.Equal(expected.FileDescription?.Trim(), actual.FileDescription);
            Assert.Equal(expected.OriginalFilename?.Trim(), actual.OriginalFilename);
            Assert.Equal(new Version(expected.FileMajorPart, expected.FileMinorPart, expected.FileBuildPart, expected.FilePrivatePart), actual.FileVersionRaw);
        }

        /// <summary>
        /// The reason the reading tests are gated, spelled once.
        /// </summary>
        private const string SkipReason = "Requires the privilege to read another process's memory.";

        /// <summary>
        /// The reason the tests reading from 32-bit Windows PowerShell are gated, spelled once.
        /// </summary>
        private const string Wow64SkipReason = "Requires the net472 test host on 64-bit Windows, and the privilege to read another process's memory.";

        /// <summary>
        /// The reason the test reading a 32-bit process is gated, spelled once.
        /// </summary>
        private const string Wow64ProcessSkipReason = "Requires a 64-bit test host with WOW64, and the privilege to read another process's memory.";
    }
}
