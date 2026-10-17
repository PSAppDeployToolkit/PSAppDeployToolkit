using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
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
    /// 32-bit process is needed: a copy of the 32-bit PING to read, or 32-bit Windows PowerShell to read from.
    /// A process whose loader has listed nothing, or ntdll first, is a second test host held suspended, or a
    /// Windows PowerShell that has edited its loader's data, read against a copy of its image.
    /// </para>
    /// </remarks>
    public sealed class ProcessVersionInfoTests
    {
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

            // Assert: the strings, trimmed as this type trims them, and blank as null, since FileVersionInfo reports a field
            // the resource does not carry as an empty string for some builds and null for others, where this type reports null.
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

            // Assert: the language, which VerLanguageName names rather than the resource, so is left as named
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
        /// Verifies that an image path supplied by the caller is used as given, which is how the running
        /// process enumeration avoids resolving the same path twice.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_UsesAnImagePathItIsGiven()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            string? imagePath = current.MainModule?.FileName;
            Assert.NotNull(imagePath);

            // Act & Assert
            Assert.Equal(ProcessVersionInfo.GetVersionInfo((uint)current.Id), ProcessVersionInfo.GetVersionInfo((uint)current.Id, imagePath));
        }

        /// <summary>
        /// Verifies that a blank image path is refused rather than being taken for "work it out yourself",
        /// which is what a null means to the same parameter.
        /// </summary>
        /// <param name="filePath">The blank path to refuse.</param>
        [Theory(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        [InlineData("")]
        [InlineData("   ")]
        public void GetVersionInfo_RefusesABlankImagePath(string filePath)
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => ProcessVersionInfo.GetVersionInfo((uint)current.Id, filePath));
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
        /// Verifies that a process that has yet to run is read from the image base its PEB records, though its loader has listed
        /// no module yet.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_ReadsAProcessThatHasYetToRun()
        {
            // Arrange: a second test host, suspended before its loader starts
            FileVersionInfo expected = FileVersionInfo.GetVersionInfo(TestEnvironment.TestHostExecutable.FullName);
            using SuspendedProcess process = SuspendedProcess.Start(TestEnvironment.TestHostExecutable.FullName);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo(process.Id);

            // Assert
            AssertDescribes(expected, actual);
        }

        /// <summary>
        /// Verifies that a process whose loader lists no modules, as a starting process's does at first, is read from the image
        /// base its PEB records.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_ReadsAProcessWhoseLoaderListsNoModulesAsync()
        {
            // Arrange
            using TempDirectory directory = new();
            FileVersionInfo expected = EditedLoaderProcess.GetImageVersionInfo(directory);
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.NoModulesListed).ConfigureAwait(true);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo((uint)process.Process.Id);

            // Assert
            AssertDescribes(expected, actual);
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
        /// Verifies that a process that has cleared the image base its PEB records still names its image, but describes nothing,
        /// as there is no image left to read.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public async Task GetVersionInfo_DescribesNothingForAProcessThatClearedItsImageBaseAsync()
        {
            // Arrange
            using EditedLoaderProcess process = await EditedLoaderProcess.StartAsync(LoaderEdit.ImageBaseCleared).ConfigureAwait(true);

            // Act
            ProcessVersionInfo actual = ProcessVersionInfo.GetVersionInfo((uint)process.Process.Id);

            // Assert
            Assert.Equal(EditedLoaderProcess.ImagePath, actual.FileName.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.Null(actual.FileDescription);
            Assert.Null(actual.OriginalFilename);
            Assert.Equal(new Version(0, 0, 0, 0), actual.FileVersionRaw);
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
        public async Task GetVersionInfo_DescribesNothingForAMisshapenVersionResourceAsync(VersionResourceEdit edit)
        {
            // Arrange: a copy with the edit, created suspended so that it never runs
            using TempDirectory directory = new();
            using SuspendedProcess process = SuspendedProcess.Start(EditedVersionResourceImage.Write(directory, edit));

            // Act: on a task of its own, so that a walk that never ends fails this test rather than stalling the run
            Task<ProcessVersionInfo> reading = Task.Run(() => ProcessVersionInfo.GetVersionInfo(process.Id), TestContext.Current.CancellationToken);
            Task finished = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.True(ReferenceEquals(finished, reading), "The version resource was still being read after thirty seconds.");
            ProcessVersionInfo actual = await reading.ConfigureAwait(true);

            // Assert
            Assert.Null(actual.FileDescription);
            Assert.Equal(new Version(0, 0, 0, 0), actual.FileVersionRaw);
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
            using SuspendedProcess process = SuspendedProcess.Start(image);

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
            using SuspendedProcess process = SuspendedProcess.Start(image);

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
            using SuspendedProcess process = SuspendedProcess.Start(image);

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
            using SuspendedProcess process = SuspendedProcess.Start(image);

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
            string described = ProcessVersionInfo.GetVersionInfo((uint)current.Id).ToString();

            // Assert
            Assert.False(string.IsNullOrWhiteSpace(described));
            Assert.Contains(current.ProcessName, described, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that an identifier no process is using is reported rather than described, with every way of
        /// asking for its image name having refused it.
        /// </summary>
        [Fact(Skip = SkipReason, SkipUnless = nameof(TestEnvironment.HasDebugPrivilege), SkipType = typeof(TestEnvironment))]
        public void GetVersionInfo_RefusesAnIdentifierThatIsNotAProcess()
        {
            AggregateException ex = Assert.Throws<AggregateException>(static () => ProcessVersionInfo.GetVersionInfo(int.MaxValue));
            Assert.All(ex.InnerExceptions, static inner => Assert.IsType<ArgumentException>(inner));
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
