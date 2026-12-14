using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Xunit;

namespace PSADT.Interop.Tests.Extensions
{
    /// <summary>
    /// Tests the path validation guards. Each returns the path it was given so it can be used inline in
    /// an expression, which is the property that makes them worth having over a bare if statement.
    /// </summary>
    /// <remarks>
    /// Most query the filesystem but never modify it, using the test assembly's own file and directory. The tests of a
    /// name ending in white space make a scratch directory and remove it.
    /// </remarks>
    public sealed class StringExtensionsTests
    {
        /// <summary>
        /// The test assembly's own file, which is guaranteed to exist while the tests are running.
        /// </summary>
        private static readonly string ExistingFile = typeof(StringExtensionsTests).Assembly.Location;

        /// <summary>
        /// The directory holding the test assembly, which is guaranteed to exist.
        /// </summary>
        private static readonly string ExistingDirectory = AppContext.BaseDirectory;

        /// <summary>
        /// A directory that does not exist, formed by appending a name no real directory would carry.
        /// </summary>
        private static readonly string MissingDirectory = Path.Join(ExistingDirectory, "a-directory-that-does-not-exist");

        /// <summary>
        /// Verifies that an existing directory is accepted and handed straight back, so the guard can sit
        /// inline in an assignment.
        /// </summary>
        [Fact]
        public void ThrowIfDirectoryDoesNotExist_ReturnsTheDirectoryItWasGiven()
        {
            // Act
            string result = ExistingDirectory.ThrowIfDirectoryDoesNotExist();

            // Assert
            Assert.Same(ExistingDirectory, result);
        }

        /// <summary>
        /// Verifies that a missing directory is reported as such rather than as a generic failure.
        /// </summary>
        [Fact]
        public void ThrowIfDirectoryDoesNotExist_ThrowsForAMissingDirectory()
        {
            // Act & Assert
            DirectoryNotFoundException exception = Assert.Throws<DirectoryNotFoundException>(static () => MissingDirectory.ThrowIfDirectoryDoesNotExist());
            Assert.Contains(MissingDirectory, exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that an existing file is accepted and handed straight back.
        /// </summary>
        [Fact]
        public void ThrowIfFileDoesNotExist_ReturnsTheFileItWasGiven()
        {
            // Act
            string result = ExistingFile.ThrowIfFileDoesNotExist();

            // Assert
            Assert.Same(ExistingFile, result);
        }

        /// <summary>
        /// Verifies that a file and a directory whose names end in a no-break space are found.
        /// </summary>
        /// <remarks>.NET Framework would otherwise look for the names without it.</remarks>
        [Fact]
        public void ThrowIfFileDoesNotExist_FindsAFileWhoseNameEndsInWhiteSpace()
        {
            // Arrange: made through \\?\ to keep the no-break space on .NET Framework
            string directory = Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}\u00A0");
            string file = Path.Join(directory, "file\u00A0");
            _ = Directory.CreateDirectory(@"\\?\" + directory);
            try
            {
                File.WriteAllText(@"\\?\" + file, "a file");

                // Act & Assert
                Assert.Same(file, file.ThrowIfFileDoesNotExist());
                Assert.Same(directory, directory.ThrowIfDirectoryDoesNotExist());
                Assert.Same(file, file.ThrowIfFileDirectoryDoesNotExist());
            }
            finally
            {
                Directory.Delete(@"\\?\" + directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that only a fully qualified path ending in white space is given the \\?\ form, and only on .NET Framework.
        /// </summary>
        [Fact]
        public void KeepTrailingWhiteSpace_GivesTheExtendedFormOnlyWhereNetFrameworkWouldTrim()
        {
            // Arrange
            bool netFramework = RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

            // Act & Assert
            Assert.Equal(netFramework ? "\\\\?\\C:\\Folder\\Name\u00A0" : "C:\\Folder\\Name\u00A0", "C:\\Folder\\Name\u00A0".KeepTrailingWhiteSpace());
            Assert.Equal(netFramework ? @"\\?\UNC\Server\Share\Name " : "\\\\Server\\Share\\Name ", "\\\\Server\\Share\\Name ".KeepTrailingWhiteSpace());
            Assert.Equal("C:\\Folder\\Name", "C:\\Folder\\Name".KeepTrailingWhiteSpace());
            Assert.Equal("Name\u00A0", "Name\u00A0".KeepTrailingWhiteSpace());
            Assert.Equal("\\\\?\\C:\\Name\u00A0", "\\\\?\\C:\\Name\u00A0".KeepTrailingWhiteSpace());
        }

        /// <summary>
        /// Verifies that a file given with the trailing spaces and periods Windows ignores is found.
        /// </summary>
        [Fact]
        public void ThrowIfFileDoesNotExist_FindsAFileGivenWithWhatWindowsIgnores()
        {
            // Arrange
            string directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}")).FullName;
            try
            {
                File.WriteAllText(Path.Join(directory, "setup.exe"), "a file");
                string spaced = Path.Join(directory, "setup.exe ");
                string dotted = Path.Join(directory, "setup.exe . ");

                // Act & Assert
                Assert.Same(spaced, spaced.ThrowIfFileDoesNotExist());
                Assert.Same(dotted, dotted.ThrowIfFileDoesNotExist());
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a file named with a trailing space is refused, since Windows can't open it by that plain path.
        /// </summary>
        [Fact]
        public void ThrowIfFileDoesNotExist_RefusesWhatThePlainPathCannotOpen()
        {
            // Arrange: made through \\?\ to keep the space
            string directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}")).FullName;
            try
            {
                string named = Path.Join(directory, "named ");
                File.WriteAllText(@"\\?\" + named, "a file");

                // Act & Assert
                _ = Assert.Throws<FileNotFoundException>(named.ThrowIfFileDoesNotExist);
            }
            finally
            {
                Directory.Delete(@"\\?\" + directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a name ending in a no-break space is found through relative segments, slashes and a device path.
        /// </summary>
        [Fact]
        public void ThrowIfFileDoesNotExist_FindsAWhiteSpaceNameHoweverItsPathIsWritten()
        {
            // Arrange: made through \\?\ to keep the no-break space on .NET Framework
            string directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}")).FullName;
            try
            {
                _ = Directory.CreateDirectory(Path.Join(directory, "sub"));
                File.WriteAllText(@"\\?\" + Path.Join(directory, "file\u00A0"), "a file");
                // Act & Assert
                foreach (string path in new[] { Path.Join(directory, "sub", "..", "file\u00A0"), directory.Replace('\\', '/') + "/file\u00A0", @"\\.\" + Path.Join(directory, "file\u00A0") })
                {
                    Assert.Same(path, path.ThrowIfFileDoesNotExist());
                }
            }
            finally
            {
                Directory.Delete(@"\\?\" + directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a directory given with the trailing spaces and periods Windows ignores is found.
        /// </summary>
        [Fact]
        public void ThrowIfDirectoryDoesNotExist_FindsADirectoryGivenWithWhatWindowsIgnores()
        {
            // Arrange
            string directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}")).FullName;
            try
            {
                string spaced = directory + " ";
                string dotted = directory + " . ";

                // Act & Assert
                Assert.Same(spaced, spaced.ThrowIfDirectoryDoesNotExist());
                Assert.Same(dotted, dotted.ThrowIfDirectoryDoesNotExist());
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that the plain path of a directory named with a trailing space is refused.
        /// </summary>
        [Fact]
        public void ThrowIfDirectoryDoesNotExist_RefusesWhatThePlainPathCannotOpen()
        {
            // Arrange: made through \\?\ to keep the space
            string directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}")).FullName;
            try
            {
                string named = Path.Join(directory, "named ");
                _ = Directory.CreateDirectory(@"\\?\" + named);

                // Act & Assert
                _ = Assert.Throws<DirectoryNotFoundException>(named.ThrowIfDirectoryDoesNotExist);
            }
            finally
            {
                Directory.Delete(@"\\?\" + directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a directory ending in a no-break space is found through relative segments, slashes and a device path.
        /// </summary>
        [Fact]
        public void ThrowIfDirectoryDoesNotExist_FindsAWhiteSpaceNameHoweverItsPathIsWritten()
        {
            // Arrange: made through \\?\ to keep the no-break space on .NET Framework
            string directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}")).FullName;
            try
            {
                _ = Directory.CreateDirectory(Path.Join(directory, "sub"));
                _ = Directory.CreateDirectory(@"\\?\" + Path.Join(directory, "dir\u00A0"));

                // Act & Assert: the folder itself, and a new file in it
                foreach (string path in new[] { Path.Join(directory, "sub", "..", "dir\u00A0"), directory.Replace('\\', '/') + "/dir\u00A0", @"\\.\" + Path.Join(directory, "dir\u00A0") })
                {
                    Assert.Same(path, path.ThrowIfDirectoryDoesNotExist());
                    string planned = Path.Join(path, "planned.txt");
                    Assert.Same(planned, planned.ThrowIfFileDirectoryDoesNotExist());
                }
            }
            finally
            {
                Directory.Delete(@"\\?\" + directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that a null path is reported as a missing file, as it was before the \\?\ form.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void ThrowIfFileDoesNotExist_ReportsANullPathAsMissing()
        {
            _ = Assert.Throws<FileNotFoundException>(static () => ((string)null!).ThrowIfFileDoesNotExist());
        }

        /// <summary>
        /// Verifies that a null path is reported as a missing directory.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void ThrowIfDirectoryDoesNotExist_ReportsANullPathAsMissing()
        {
            _ = Assert.Throws<DirectoryNotFoundException>(static () => ((string)null!).ThrowIfDirectoryDoesNotExist());
        }

        /// <summary>
        /// Verifies that a null path is reported as having no directory.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void ThrowIfFileDirectoryDoesNotExist_ReportsANullPathAsMissing()
        {
            _ = Assert.Throws<DirectoryNotFoundException>(static () => ((string)null!).ThrowIfFileDirectoryDoesNotExist());
        }

        /// <summary>
        /// Verifies that the exact form hands a null path back.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void KeepTrailingWhiteSpace_GivesANullPathBack()
        {
            Assert.Null(((string)null!).KeepTrailingWhiteSpace());
        }

        /// <summary>
        /// Verifies that a missing file is reported as a file problem and names the file, which is what a
        /// caller needs to act on it.
        /// </summary>
        [Fact]
        public void ThrowIfFileDoesNotExist_ThrowsForAMissingFileAndNamesIt()
        {
            // Arrange
            string missingFile = Path.Join(ExistingDirectory, "a-file-that-does-not-exist.txt");

            // Act & Assert
            FileNotFoundException exception = Assert.Throws<FileNotFoundException>(missingFile.ThrowIfFileDoesNotExist);
            Assert.Equal(missingFile, exception.FileName);
        }

        /// <summary>
        /// Verifies that the directory guard accepts a path whose file does not exist yet, as long as the
        /// directory does. That is the case a caller about to create a file needs.
        /// </summary>
        [Fact]
        public void ThrowIfFileDirectoryDoesNotExist_AcceptsAPathWhoseDirectoryExists()
        {
            // Arrange
            string plannedFile = Path.Join(ExistingDirectory, "a-file-not-yet-written.txt");

            // Act & Assert
            Assert.Same(plannedFile, plannedFile.ThrowIfFileDirectoryDoesNotExist());
            Assert.Same(ExistingFile, ExistingFile.ThrowIfFileDirectoryDoesNotExist());
        }

        /// <summary>
        /// Verifies that a path whose directory is missing is rejected, since writing to it could not
        /// succeed.
        /// </summary>
        [Fact]
        public void ThrowIfFileDirectoryDoesNotExist_ThrowsWhenTheDirectoryIsMissing()
        {
            // Arrange
            string unreachableFile = Path.Join(MissingDirectory, "file.txt");

            // Act & Assert
            _ = Assert.Throws<DirectoryNotFoundException>(unreachableFile.ThrowIfFileDirectoryDoesNotExist);
        }

        /// <summary>
        /// Verifies that a path too long for Windows to resolve is reported as missing.
        /// </summary>
        /// <remarks>.NET Framework would otherwise ask Windows to resolve a path ending in white space.</remarks>
        [Fact]
        public void ThrowIfFileDoesNotExist_ReportsAPathTooLongToResolveAsMissing()
        {
            // Arrange
            string path = @"C:\" + new string('a', 32800) + " ";

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(path.ThrowIfFileDoesNotExist);
        }

        /// <summary>
        /// Verifies that a new file in a folder whose name ends in white space is accepted.
        /// </summary>
        /// <remarks>Windows keeps the white space ending a folder's name inside a path.</remarks>
        /// <param name="tail">The white space ending the folder's name.</param>
        [Theory]
        [InlineData(" ")]
        [InlineData("\u00A0")]
        public void ThrowIfFileDirectoryDoesNotExist_AcceptsANewFileInAFolderEndingInWhiteSpace(string tail)
        {
            // Arrange: made through \\?\ to keep the white space
            string directory = Path.Join(Path.GetTempPath(), $"PSADT.Interop.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}{tail}");
            string plannedFile = Path.Join(directory, "a-file-not-yet-written.txt");
            _ = Directory.CreateDirectory(@"\\?\" + directory);
            try
            {
                // Act & Assert
                Assert.Same(plannedFile, plannedFile.ThrowIfFileDirectoryDoesNotExist());
            }
            finally
            {
                Directory.Delete(@"\\?\" + directory);
            }
        }

        /// <summary>
        /// Verifies that a bare file name is refused, as it names no directory.
        /// </summary>
        [Fact]
        public void ThrowIfFileDirectoryDoesNotExist_ThrowsForABareFileName()
        {
            _ = Assert.Throws<DirectoryNotFoundException>("a-file-not-yet-written.txt".ThrowIfFileDirectoryDoesNotExist);
        }

        /// <summary>
        /// Verifies that a fully qualified path is accepted and handed back.
        /// </summary>
        /// <param name="path">The path expected to be accepted.</param>
        [Theory]
        [InlineData(@"C:\dir\file.txt")]
        [InlineData(@"\\server\share\file.txt")]
        [InlineData(@"\\?\C:\dir")]
        public void ThrowIfPathIsNotFullyQualified_ReturnsAQualifiedPath(string path)
        {
            // Act & Assert
            Assert.Same(path, path.ThrowIfPathIsNotFullyQualified());
        }

        /// <summary>
        /// Verifies that a relative or drive-relative path is rejected as a drive problem, which is the
        /// exception type the guard chose to signal "this path has no root I can resolve".
        /// </summary>
        /// <param name="path">The path expected to be rejected.</param>
        [Theory]
        [InlineData("file.txt")]
        [InlineData(@"dir\file.txt")]
        [InlineData(@"\dir\file.txt")]
        [InlineData("C:dir")]
        [InlineData(".")]
        public void ThrowIfPathIsNotFullyQualified_ThrowsForAnUnqualifiedPath(string path)
        {
            // Act & Assert
            DriveNotFoundException exception = Assert.Throws<DriveNotFoundException>(path.ThrowIfPathIsNotFullyQualified);
            Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Texts holding unpaired surrogates, each with the text expected back.
        /// </summary>
        /// <remarks>Built in code. An attribute stores its text as UTF-8, which can't hold a lone surrogate.</remarks>
        public static TheoryData<string, string> UnpairedSurrogateTexts => new()
        {
            { "Report \uD83D draft", "Report \uFFFD draft" },
            { "\uDE00 draft", "\uFFFD draft" },
            { "draft \uD83D", "draft \uFFFD" },
            { "\uDE00\uD83D", "\uFFFD\uFFFD" },
            { "\uD83D\uDE00 \uD83D", "\uD83D\uDE00 \uFFFD" },
        };

        /// <summary>
        /// Verifies that each unpaired surrogate becomes U+FFFD and a pair stays whole.
        /// </summary>
        /// <remarks>The rows are read when the test runs. Nothing serializes the text first.</remarks>
        /// <param name="value">The text to check.</param>
        /// <param name="expected">The text expected back.</param>
        [Theory(DisableDiscoveryEnumeration = true)]
        [MemberData(nameof(UnpairedSurrogateTexts))]
        public void ReplaceUnpairedSurrogates_ReplacesEachUnpairedSurrogate(string value, string expected)
        {
            // Act & Assert
            Assert.Equal(expected, value.ReplaceUnpairedSurrogates());
        }

        /// <summary>
        /// Verifies that text without an unpaired surrogate comes back as the same string.
        /// </summary>
        /// <param name="value">The text to check.</param>
        [Theory]
        [InlineData("Report draft")]
        [InlineData("Report \uD83D\uDE00 draft")]
        [InlineData("")]
        public void ReplaceUnpairedSurrogates_GivesTextWithoutOneBackAsItIs(string value)
        {
            // Act & Assert
            Assert.Same(value, value.ReplaceUnpairedSurrogates());
        }
    }
}
