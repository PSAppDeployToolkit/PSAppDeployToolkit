using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Security;
using PSADT.Tests.TestHelpers;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Storage.FileSystem;
using Xunit;

namespace PSADT.Tests.FileSystem
{
    /// <summary>
    /// Tests the file system helpers that read rather than modify.
    /// </summary>
    /// <remarks>
    /// The path recogniser is the part with the most reach: the command line parser calls it to decide
    /// whether what it is looking at is a path it should take whole or a run of arguments it should split,
    /// so its answers decide how an unquoted installer command line is understood. The rest of the file
    /// covers the size walk and the effective access checks, both of which are read-only.
    /// <para>
    /// The members that write access control are covered too. Everything they touch is created for the
    /// test inside a temporary directory that is removed afterwards, so nothing on the machine is
    /// altered; the ones that reassign ownership are gated on the privilege Windows requires for it,
    /// which an ordinary caller does not hold, and the refusal is gated the other way.
    /// </para>
    /// </remarks>
    public sealed class FileSystemUtilitiesTests
    {
        /// <summary>
        /// Verifies which strings are recognised as a path, across the three forms the recogniser accepts
        /// and the near misses that must be rejected.
        /// </summary>
        /// <param name="path">The candidate.</param>
        /// <param name="expected">Whether it should be recognised.</param>
        [Theory]
        // Drive-qualified paths, with either separator.
        [InlineData(@"C:\", true)]
        [InlineData(@"C:\Windows", true)]
        [InlineData(@"C:\Program Files\App\app.exe", true)]
        [InlineData("C:/Windows", true)]
        [InlineData(@"z:\lower", true)]
        // A drive letter with no separator after the colon is not a path.
        [InlineData("C:", false)]
        [InlineData("C:Windows", false)]
        // The character before the colon has to be a letter.
        [InlineData(@"1:\dir", false)]
        [InlineData(@"::\dir", false)]
        // Universal naming convention paths.
        [InlineData(@"\\server\share", true)]
        [InlineData(@"\\server\share\file.txt", true)]
        [InlineData(@"\\?\C:\Windows", true)]
        // A single leading separator is not one.
        [InlineData(@"\server\share", false)]
        // Forward-slash form, as a shell would write it.
        [InlineData("/c/Windows", true)]
        [InlineData("/C/", true)]
        [InlineData("/notadrive/", false)]
        [InlineData("/c", false)]
        // Plainly not paths.
        [InlineData("notapath", false)]
        [InlineData("--switch", false)]
        [InlineData("/quiet", false)]
        public void IsValidFilePath_RecognisesThePathForms(string path, bool expected)
        {
            Assert.Equal(expected, FileSystemUtilities.IsValidFilePath(path));
            Assert.Equal(expected, FileSystemUtilities.IsValidFilePath(path.AsSpan()));
        }

        /// <summary>
        /// Verifies that both public overloads reject blank input as an absent argument, while the
        /// positional overload answers for it.
        /// </summary>
        /// <remarks>
        /// The split is deliberate. Both public entry points validate what they are given, so a caller
        /// asking about nothing gets told so rather than receiving a plausible false. The positional
        /// overload is the one the command line parser walks a whole command line with, and it is reached
        /// with a position past the end on every pass, so for that one an answer is the useful response.
        /// </remarks>
        /// <param name="path">The blank input.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void IsValidFilePath_RejectsBlankInputThroughBothPublicOverloads(string path)
        {
            _ = Assert.Throws<ArgumentException>(() => FileSystemUtilities.IsValidFilePath(path));
            _ = Assert.Throws<ArgumentException>(() => FileSystemUtilities.IsValidFilePath(path.AsSpan()));
            Assert.False(FileSystemUtilities.IsValidFilePath(path.AsSpan(), 0));
        }

        /// <summary>
        /// Verifies that a run of separators followed by a quote is not taken for a network path.
        /// </summary>
        /// <remarks>
        /// This is the case the recogniser exists to get right. A command line argument ending in a
        /// backslash is escaped by doubling it before the closing quote, so a run of backslashes followed
        /// by a quote is the tail of an argument rather than the head of a path. Reading it as a path
        /// would make the parser swallow the rest of the command line.
        /// </remarks>
        /// <param name="input">The candidate.</param>
        /// <param name="expected">Whether it should be recognised as a path.</param>
        [Theory]
        [InlineData(@"\\""", false)]
        [InlineData(@"\\\""", false)]
        [InlineData(@"\\\\""", false)]
        [InlineData(@"\\server""", true)]
        [InlineData(@"\\\server", true)]
        public void IsValidFilePath_DoesNotMistakeAnEscapedArgumentForANetworkPath(string input, bool expected)
        {
            Assert.Equal(expected, FileSystemUtilities.IsValidFilePath(input));
        }

        /// <summary>
        /// Verifies that the recogniser can start part way through a string, which is how the command line
        /// parser uses it, and that a position past the end is answered rather than throwing.
        /// </summary>
        /// <param name="input">The whole string.</param>
        /// <param name="position">Where to start looking.</param>
        /// <param name="expected">Whether a path starts there.</param>
        [Theory]
        [InlineData(@"/log C:\temp\log.txt", 5, true)]
        [InlineData(@"/log C:\temp\log.txt", 0, false)]
        [InlineData(@"app.exe \\server\share", 8, true)]
        [InlineData("short", 99, false)]
        [InlineData("short", 5, false)]
        public void IsValidFilePath_StartsAtTheGivenPosition(string input, int position, bool expected)
        {
            Assert.Equal(expected, FileSystemUtilities.IsValidFilePath(input.AsSpan(), position));
        }

        /// <summary>
        /// Verifies that the fully qualified test agrees with the framework's own, since it forwards to it
        /// and exists only to be reachable from PowerShell.
        /// </summary>
        /// <param name="path">The path to classify.</param>
        [Theory]
        [InlineData(@"C:\Windows")]
        [InlineData(@"\\server\share")]
        [InlineData("relative")]
        [InlineData(@".\relative")]
        [InlineData(@"\rooted-but-not-qualified")]
        public void IsPathFullyQualified_AgreesWithTheFramework(string path)
        {
            Assert.Equal(Path.IsPathFullyQualified(path), FileSystemUtilities.IsPathFullyQualified(path));
            Assert.Equal(Path.IsPathFullyQualified(path.AsSpan()), FileSystemUtilities.IsPathFullyQualified(path.AsSpan()));
        }

        /// <summary>
        /// Verifies that the size walk totals every file beneath a directory, including those in nested
        /// subdirectories.
        /// </summary>
        [Fact]
        public void GetLogicalSizeBytes_TotalsEveryFileInTheTree()
        {
            // Arrange
            using TempDirectory temp = new();
            WriteFileOfSize(temp.GetPath("root-a.bin"), 100);
            WriteFileOfSize(temp.GetPath("root-b.bin"), 200);
            DirectoryInfo child = temp.CreateSubdirectory("child");
            WriteFileOfSize(Path.Join(child.FullName, "child.bin"), 300);
            DirectoryInfo grandchild = child.CreateSubdirectory("grandchild");
            WriteFileOfSize(Path.Join(grandchild.FullName, "grandchild.bin"), 400);

            // Act & Assert
            Assert.Equal(1_000, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName));
        }

        /// <summary>
        /// Verifies that the size walk counts a file in a directory past MAX_PATH.
        /// </summary>
        /// <remarks>A host that isn't long-path aware can't open that directory by its plain path.</remarks>
        [Fact]
        public void GetLogicalSizeBytes_CountsAFileInADirectoryPastMaxPath()
        {
            // Arrange: a file at the root and one in a directory over 300 characters long
            using TempDirectory temp = new();
            WriteFileOfSize(temp.GetPath("root.bin"), 1_000);
            string deep = temp.FullName + string.Concat(Enumerable.Repeat(@"\" + new string('d', 50), 5));
            _ = Directory.CreateDirectory(@"\\?\" + deep);
            try
            {
                WriteFileOfSize(@"\\?\" + Path.Join(deep, "deep.bin"), 5_000);

                // Act & Assert
                Assert.Equal(6_000, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName));
            }
            finally
            {
                // .NET Framework can't delete past MAX_PATH by the plain path.
                try
                {
                    Directory.Delete(@"\\?\" + Path.Join(temp.FullName, new string('d', 50)), recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
                {
                    // A handle something else holds mustn't fail a passing test.
                }
            }
        }

        /// <summary>
        /// Verifies that the size walk does not follow a junction inside the tree, so what it points at is left
        /// out rather than counted as though it were beneath the directory.
        /// </summary>
        /// <remarks>The target is outside the tree, so following the junction would add its file rather than loop.</remarks>
        [Fact]
        public void GetLogicalSizeBytes_LeavesOutWhatAJunctionPointsAt()
        {
            // Arrange
            using TempDirectory elsewhere = new();
            using TempDirectory temp = new();
            WriteFileOfSize(elsewhere.GetPath("target.bin"), 900);
            WriteFileOfSize(temp.GetPath("root.bin"), 100);
            _ = temp.CreateJunction("junction", elsewhere.FullName);

            // Act & Assert
            Assert.Equal(100, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName));
        }

        /// <summary>
        /// Verifies that an empty directory totals nothing rather than failing.
        /// </summary>
        [Fact]
        public void GetLogicalSizeBytes_TotalsNothingForAnEmptyDirectory()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            Assert.Equal(0, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName));
        }

        /// <summary>
        /// Verifies that a directory holding only empty files still totals nothing, which exercises the
        /// branch that skips a zero-length file rather than adding it.
        /// </summary>
        [Fact]
        public void GetLogicalSizeBytes_TotalsNothingForEmptyFiles()
        {
            // Arrange
            using TempDirectory temp = new();
            _ = temp.WriteFile("empty-a.bin", string.Empty);
            _ = temp.WriteFile("empty-b.bin", string.Empty);

            // Act & Assert
            Assert.Equal(0, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName));
        }

        /// <summary>
        /// Verifies that trailing separators are trimmed before the walk starts, so the same directory
        /// written three ways totals the same.
        /// </summary>
        [Fact]
        public void GetLogicalSizeBytes_IgnoresTrailingSeparators()
        {
            // Arrange
            using TempDirectory temp = new();
            WriteFileOfSize(temp.GetPath("file.bin"), 512);

            // Act & Assert
            Assert.Equal(512, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName));
            Assert.Equal(512, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName + @"\"));
            Assert.Equal(512, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName + @"\\"));
            Assert.Equal(512, FileSystemUtilities.GetLogicalSizeBytes(temp.FullName + "/"));
        }

        /// <summary>
        /// Verifies that a directory that is not there is reported rather than totalling nothing, since a
        /// silent zero would read as an empty directory.
        /// </summary>
        [Fact]
        public void GetLogicalSizeBytes_ReportsAMissingDirectory()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            _ = Assert.Throws<DirectoryNotFoundException>(() => FileSystemUtilities.GetLogicalSizeBytes(temp.GetPath("absent")));
        }

        /// <summary>
        /// Verifies that a blank root is rejected as an absent argument.
        /// </summary>
        /// <param name="rootPath">The blank root to reject.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void GetLogicalSizeBytes_RejectsABlankRoot(string rootPath)
        {
            _ = Assert.Throws<ArgumentException>(() => FileSystemUtilities.GetLogicalSizeBytes(rootPath));
        }

        /// <summary>
        /// Verifies that the device lookup table maps the system drive, which is what turns an NT path
        /// reported by the kernel back into something a caller can open.
        /// </summary>
        [Fact]
        public void MakeNtPathLookupTable_MapsTheSystemDrive()
        {
            // Arrange: through a local, because the two target frameworks disagree on whether GetPathRoot
            // can return null, so a null-forgiving operator is needed on one and redundant on the other
            string? systemRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
            Assert.NotNull(systemRoot);
            string systemDrive = systemRoot.TrimEnd('\\');

            // Act
            ReadOnlyDictionary<string, string> table = FileSystemUtilities.MakeNtPathLookupTable();

            // Assert: every entry maps a device name to a drive, and the system drive is among them
            Assert.NotEmpty(table);
            Assert.Contains(systemDrive, table.Values, StringComparer.OrdinalIgnoreCase);
            Assert.All(table.Keys, static key => Assert.False(string.IsNullOrWhiteSpace(key)));
        }

        /// <summary>
        /// Verifies that the table carries the multiple universal naming convention provider, which is the
        /// one entry it adds itself rather than reading from the system.
        /// </summary>
        [Fact]
        public void MakeNtPathLookupTable_CarriesTheNetworkProvider()
        {
            // Act
            ReadOnlyDictionary<string, string> table = FileSystemUtilities.MakeNtPathLookupTable();

            // Assert
            Assert.True(table.TryGetValue(@"\Device\Mup", out string? mapped));
            Assert.Equal(@"\", mapped);
        }

        /// <summary>
        /// Verifies that device names are matched without regard to case, since the kernel and the drive
        /// query do not agree on it.
        /// </summary>
        [Fact]
        public void MakeNtPathLookupTable_MatchesDeviceNamesWithoutRegardToCase()
        {
            // Act
            ReadOnlyDictionary<string, string> table = FileSystemUtilities.MakeNtPathLookupTable();

            // Assert
            Assert.True(table.ContainsKey(@"\device\mup"));
            Assert.True(table.ContainsKey(@"\DEVICE\MUP"));
        }

        /// <summary>
        /// Verifies that the file open on a handle is moved to the new path, contents and all.
        /// </summary>
        [Fact]
        public void RenameFile_MovesTheFileOpenOnTheHandle()
        {
            // Arrange
            using TempDirectory temp = new();
            string source = temp.WriteFile("source.txt", "contents");
            string target = temp.GetPath("target.txt");

            // Act
            using (SafeFileHandle file = OpenForRename(source))
            {
                RenameFile(file, target);
            }

            // Assert
            Assert.False(File.Exists(source));
            Assert.Equal("contents", File.ReadAllText(target));
        }

        /// <summary>
        /// Verifies that a file already at the new path is left alone when replacing it was not asked for.
        /// </summary>
        [Fact]
        public void RenameFile_RefusesAnExistingTarget()
        {
            // Arrange
            using TempDirectory temp = new();
            string source = temp.WriteFile("source.txt", "source");
            string target = temp.WriteFile("target.txt", "target");

            // Act
            Win32Exception exception;
            using (SafeFileHandle file = OpenForRename(source))
            {
                exception = Assert.Throws<Win32Exception>(() => RenameFile(file, target));
            }

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_ALREADY_EXISTS, exception.NativeErrorCode);
            Assert.Equal("source", File.ReadAllText(source));
            Assert.Equal("target", File.ReadAllText(target));
        }

        /// <summary>
        /// Verifies that a file already at the new path is replaced when that was asked for.
        /// </summary>
        [Fact]
        public void RenameFile_ReplacesAnExistingTargetWhenToldTo()
        {
            // Arrange
            using TempDirectory temp = new();
            string source = temp.WriteFile("source.txt", "source");
            string target = temp.WriteFile("target.txt", "target");

            // Act
            using (SafeFileHandle file = OpenForRename(source))
            {
                RenameFile(file, target, replaceIfExists: true);
            }

            // Assert
            Assert.False(File.Exists(source));
            Assert.Equal("source", File.ReadAllText(target));
        }

        /// <summary>
        /// Verifies that a blank new path is refused before the call is made.
        /// </summary>
        /// <param name="destinationPath">The blank path to refuse.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void RenameFile_RefusesABlankDestination(string destinationPath)
        {
            // Arrange
            using TempDirectory temp = new();
            using SafeFileHandle file = OpenForRename(temp.WriteFile("source.txt", "contents"));

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => RenameFile(file, destinationPath));
        }

        /// <summary>
        /// Verifies that the access control for a file is readable and names an owner, which is the
        /// minimum the remediation code needs before it can decide whether to change anything.
        /// </summary>
        [Fact]
        public void GetAccessControl_ReadsTheOwnerOfAFile()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("acl.txt", "content"));

            // Act
            FileSecurity security = FileSystemUtilities.GetAccessControl(file);

            // Assert
            Assert.NotNull(security.GetOwner(typeof(SecurityIdentifier)));
            Assert.NotEmpty(security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)));
        }

        /// <summary>
        /// Verifies that the same is true of a directory, since the two overloads take different types and
        /// call different APIs.
        /// </summary>
        [Fact]
        public void GetAccessControl_ReadsTheOwnerOfADirectory()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act
            DirectorySecurity security = FileSystemUtilities.GetAccessControl(temp.Directory);

            // Assert
            Assert.NotNull(security.GetOwner(typeof(SecurityIdentifier)));
            Assert.NotEmpty(security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)));
        }

        /// <summary>
        /// Verifies that asking for only part of the security descriptor returns that part, so a caller
        /// reading access rules does not pay for the owner and group as well.
        /// </summary>
        [Fact]
        public void GetAccessControl_HonoursTheRequestedSections()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("sections.txt", "content"));

            // Act
            FileSecurity security = FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access);

            // Assert
            Assert.NotEmpty(security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)));
        }

        /// <summary>
        /// Verifies that a file the caller just created answers as open to it for reading and for writing.
        /// </summary>
        [Fact]
        public void TestFileAccess_AnswersForAFileTheCallerOwns()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("access.txt", "content"));

            // Act & Assert
            Assert.True(FileSystemUtilities.TestFileAccess(file));
            Assert.True(FileSystemUtilities.TestFileAccess(file, FileSystemRights.Read));
            Assert.True(FileSystemUtilities.TestFileAccess(file, FileSystemRights.Write));
        }

        /// <summary>
        /// Verifies that a file held open without sharing reports as inaccessible rather than throwing,
        /// which is the case the wrapper's own error handling exists for.
        /// </summary>
        [Fact]
        public void TestFileAccess_ReportsAFileThatCannotBeOpened()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("locked.txt", "content"));

            // Act & Assert: hold it exclusively, so the check cannot open it
            using (FileStream exclusive = new(file.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(FileSystemUtilities.TestFileAccess(file));
            }

            // Assert: and once released, it can be opened again
            Assert.True(FileSystemUtilities.TestFileAccess(file));
        }

        /// <summary>
        /// Verifies that asking for delete access shares delete, so a file another handle holds open for deleting
        /// still opens, where asking only to read it does not.
        /// </summary>
        [Fact]
        public void TestFileAccess_SharesDeleteWhenAskedForIt()
        {
            // Arrange: held open with delete access, sharing everything
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("held.txt", "content"));
            using SafeFileHandle held = OpenForRename(file.FullName);

            // Act & Assert
            Assert.True(FileSystemUtilities.TestFileAccess(file, FileSystemRights.Delete));
            Assert.False(FileSystemUtilities.TestFileAccess(file, FileSystemRights.Read));
        }

        /// <summary>
        /// Verifies that a file that is not there is reported as missing rather than as inaccessible, so a
        /// caller can tell the two apart.
        /// </summary>
        [Fact]
        public void TestFileAccess_ReportsAMissingFile()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(() => FileSystemUtilities.TestFileAccess(new FileInfo(temp.GetPath("absent.txt"))));
        }

        /// <summary>
        /// Verifies that the caller's own token is granted the rights it needs on a file it just created.
        /// </summary>
        /// <remarks>
        /// Asked through the token rather than through the caller's identifier, because the identifier
        /// overload cannot answer for every account - see the next two tests - and the token is what the
        /// client and server permission check uses whenever it has one.
        /// </remarks>
        [Fact]
        public void GetEffectiveAccess_GrantsTheCallersOwnTokenAccessToItsOwnFile()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("effective.txt", "content"));
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();

            // Act
            FileSystemRights granted = FileSystemUtilities.GetEffectiveAccess(file, identity.AccessToken, FileSystemRights.ReadAndExecute);

            // Assert
            Assert.Equal(FileSystemRights.ReadAndExecute, granted & FileSystemRights.ReadAndExecute);
            Assert.True(FileSystemUtilities.TestEffectiveAccess(file, identity.AccessToken, FileSystemRights.ReadAndExecute));
        }

        /// <summary>
        /// Verifies that the identifier overload answers for a well-known account, which is the form the
        /// client and server permission check falls back to when it has no token.
        /// </summary>
        /// <remarks>
        /// The local system account is used rather than the caller's own on purpose. The underlying
        /// authorisation call resolves an identifier through its domain and cannot resolve one belonging
        /// to a cloud account: on an Entra joined device the caller's identifier has the form
        /// S-1-12-1-..., and asking about it fails with ERROR_NO_SUCH_DOMAIN. The classic identifiers
        /// resolve on any machine, so the test says the same thing everywhere.
        /// </remarks>
        [Fact]
        public void GetEffectiveAccess_AnswersForAWellKnownAccount()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("wellknown.txt", "content"));
            SecurityIdentifier localSystem = new(WellKnownSidType.LocalSystemSid, domainSid: null);

            // Act
            FileSystemRights granted = FileSystemUtilities.GetEffectiveAccess(file, localSystem, FileSystemRights.ReadAndExecute);

            // Assert
            Assert.Equal(FileSystemRights.ReadAndExecute, granted & FileSystemRights.ReadAndExecute);
            Assert.True(FileSystemUtilities.TestEffectiveAccess(file, localSystem, FileSystemRights.ReadAndExecute));
        }

        /// <summary>
        /// Verifies that an account the file grants nothing to is reported as having nothing, rather than
        /// the check failing or falling back to a grant.
        /// </summary>
        [Fact]
        public void GetEffectiveAccess_ReportsNoAccessForAnAccountTheFileDoesNotGrant()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("denied.txt", "content"));
            SecurityIdentifier everyone = new(WellKnownSidType.WorldSid, domainSid: null);

            // Act & Assert: a file in the caller's own temporary directory grants nothing to everyone
            Assert.Equal(default, FileSystemUtilities.GetEffectiveAccess(file, everyone, FileSystemRights.ReadAndExecute));
            Assert.False(FileSystemUtilities.TestEffectiveAccess(file, everyone, FileSystemRights.ReadAndExecute));
        }

        /// <summary>
        /// Verifies that an account granted part of what was asked about is answered with that part.
        /// </summary>
        [Fact]
        public void GetEffectiveAccess_AnswersThePartOfTheMaskAnAccountIsGranted()
        {
            // Arrange: everyone may read the file, and nothing more
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("partial.txt", "content"));
            SecurityIdentifier everyone = new(WellKnownSidType.WorldSid, domainSid: null);
            FileSecurity security = FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access);
            security.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.Read, AccessControlType.Allow));
            FileSystemUtilities.SetAccessControl(file, security);

            // Act
            FileSystemRights granted = FileSystemUtilities.GetEffectiveAccess(file, everyone, FileSystemRights.Read | FileSystemRights.Write);

            // Assert
            Assert.Equal(FileSystemRights.Read, granted);
            Assert.False(FileSystemUtilities.TestEffectiveAccess(file, everyone, FileSystemRights.Read | FileSystemRights.Write));
        }

        /// <summary>
        /// Verifies that a directory is answered as readily as a file, since the check takes the base type
        /// and the two are distinguished only when reporting that one is missing.
        /// </summary>
        [Fact]
        public void GetEffectiveAccess_AnswersForADirectory()
        {
            // Arrange
            using TempDirectory temp = new();
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();

            // Act & Assert
            Assert.True(FileSystemUtilities.TestEffectiveAccess(temp.Directory, identity.AccessToken, FileSystemRights.ReadAndExecute));
        }

        /// <summary>
        /// Verifies that a missing path is reported with the exception matching what was asked about, so a
        /// caller passing a directory does not receive a file error.
        /// </summary>
        [Fact]
        public void GetEffectiveAccess_ReportsAMissingPathByItsKind()
        {
            // Arrange
            using TempDirectory temp = new();
            SecurityIdentifier localSystem = new(WellKnownSidType.LocalSystemSid, domainSid: null);

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(() => FileSystemUtilities.GetEffectiveAccess(new FileInfo(temp.GetPath("absent.txt")), localSystem, FileSystemRights.Read));
            _ = Assert.Throws<DirectoryNotFoundException>(() => FileSystemUtilities.GetEffectiveAccess(new DirectoryInfo(temp.GetPath("absent")), localSystem, FileSystemRights.Read));
        }

        /// <summary>
        /// Verifies that a file with no embedded signature is reported as untrusted.
        /// </summary>
        [Fact]
        public void IsAuthenticodeTrusted_ReportsAnUnsignedFileAsUntrusted()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("unsigned.txt", "not a signed binary");

            // Act & Assert
            Assert.False(FileSystemUtilities.IsAuthenticodeTrusted(path));
        }

        /// <summary>
        /// Verifies that a file that is not there is reported rather than answered, which is deliberate:
        /// the client and server paths depend on a missing executable failing loudly rather than being
        /// quietly treated as untrusted.
        /// </summary>
        [Fact]
        public void IsAuthenticodeTrusted_ReportsAMissingFile()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            _ = Assert.Throws<FileNotFoundException>(() => FileSystemUtilities.IsAuthenticodeTrusted(temp.GetPath("absent.exe")));
        }

        /// <summary>
        /// Verifies that a binary carrying an embedded signature is reported as trusted.
        /// </summary>
        /// <remarks>
        /// Skipped when the machine has none of the candidates. The fixture deliberately excludes operating
        /// system binaries: they are signed through the system catalogues rather than in the image, and the
        /// check under test asks for a file-based verification that does not consult those, so
        /// <c language="text">notepad.exe</c> reports as untrusted despite being signed.
        /// </remarks>
        [Fact(Skip = "No binary with an embedded Authenticode signature was found on this machine.", SkipUnless = nameof(TestEnvironment.HasEmbeddedSignedExecutable), SkipType = typeof(TestEnvironment))]
        public void IsAuthenticodeTrusted_ReportsASignedBinaryAsTrusted()
        {
            // Arrange
            FileInfo? signed = TestEnvironment.EmbeddedSignedExecutable;
            Assert.NotNull(signed);

            // Act & Assert
            Assert.True(FileSystemUtilities.IsAuthenticodeTrusted(signed.FullName));
        }

        /// <summary>
        /// Verifies that a rule added to a file's access control is there when it is read back, which is
        /// how a deployment grants a user access to something it has just laid down.
        /// </summary>
        /// <remarks>
        /// Written to a file created for the test inside a temporary directory that is removed
        /// afterwards, so nothing on the machine is altered. The rule granted is to the caller's own
        /// account, which needs no privilege beyond ownership of the file.
        /// </remarks>
        [Fact]
        public void SetAccessControl_AppliesARuleToAFile()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("acl.txt", "contents"));
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            // Act
            FileSecurity security = FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access);
            security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl, AccessControlType.Allow));
            FileSystemUtilities.SetAccessControl(file, security);

            // Assert
            Assert.Contains(
                FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access).GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(),
                rule => rule.IdentityReference.Equals(identity.User) && (rule.FileSystemRights & FileSystemRights.FullControl) is FileSystemRights.FullControl && rule.AccessControlType is AccessControlType.Allow);
        }

        /// <summary>
        /// Verifies that a rule added to a directory's access control is there when it is read back.
        /// </summary>
        [Fact]
        public void SetAccessControl_AppliesARuleToADirectory()
        {
            // Arrange
            using TempDirectory temp = new();
            DirectoryInfo directory = temp.CreateSubdirectory("acl");
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            // Act
            DirectorySecurity security = FileSystemUtilities.GetAccessControl(directory, AccessControlSections.Access);
            security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl, AccessControlType.Allow));
            FileSystemUtilities.SetAccessControl(directory, security);

            // Assert
            Assert.Contains(
                FileSystemUtilities.GetAccessControl(directory, AccessControlSections.Access).GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(),
                rule => rule.IdentityReference.Equals(identity.User) && (rule.FileSystemRights & FileSystemRights.FullControl) is FileSystemRights.FullControl);
        }

        /// <summary>
        /// Verifies that changing an owner is refused outright without the privilege Windows requires for
        /// it, rather than being attempted and failing part-way through.
        /// </summary>
        /// <remarks>
        /// The refusal is the library's rather than Windows'. It matters because a caller reassigning
        /// ownership is usually doing so to regain access to something another account created, and an
        /// attempt that half-succeeded would leave the item in a worse state than before.
        /// </remarks>
        [Fact(Skip = "Requires a caller without the privilege to take ownership.", SkipWhen = nameof(TestEnvironment.HasTakeOwnershipPrivilege), SkipType = typeof(TestEnvironment))]
        public void SetOwner_RefusesACallerWithoutTheTakeOwnershipPrivilege()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("owner.txt", "contents"));
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => FileSystemUtilities.SetOwner(file, identity.User));
            _ = Assert.Throws<UnauthorizedAccessException>(() => FileSystemUtilities.SetOwner(temp.Directory, identity.User));
        }

        /// <summary>
        /// Verifies that a null argument is refused by both owner overloads.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void SetOwner_RefusesNullArguments()
        {
            // Arrange
            using TempDirectory temp = new();
            FileInfo file = new(temp.WriteFile("owner.txt", "contents"));
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => FileSystemUtilities.SetOwner((FileInfo)null!, identity.User));
            _ = Assert.Throws<ArgumentNullException>(() => FileSystemUtilities.SetOwner((DirectoryInfo)null!, identity.User));
            _ = Assert.Throws<ArgumentNullException>(() => FileSystemUtilities.SetOwner(file, null!));
            _ = Assert.Throws<ArgumentNullException>(() => FileSystemUtilities.SetOwner(temp.Directory, null!));
        }

        /// <summary>
        /// Verifies that a new directory gets exactly the security it was created with.
        /// </summary>
        [Fact]
        public void CreateNewDirectory_AppliesTheGivenSecurity()
        {
            // Arrange: a protected rule set open only to the caller
            using TempDirectory temp = new();
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);
            DirectorySecurity security = new();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));

            // Act
            DirectoryInfo directory = FileSystemUtilities.CreateNewDirectory(temp.GetPath("private"), security);

            // Assert
            DirectorySecurity applied = FileSystemUtilities.GetAccessControl(directory, AccessControlSections.Access);
            Assert.True(directory.Exists);
            Assert.True(applied.AreAccessRulesProtected);
            FileSystemAccessRule rule = Assert.IsType<FileSystemAccessRule>(Assert.Single(applied.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))));
            Assert.Equal(identity.User, rule.IdentityReference);
        }

        /// <summary>
        /// Verifies that a directory or junction already at the path is refused rather than taken over.
        /// </summary>
        /// <param name="asJunction">Whether what is already there is a junction.</param>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CreateNewDirectory_RefusesWhatIsAlreadyThere(bool asJunction)
        {
            // Arrange
            using TempDirectory elsewhere = new();
            using TempDirectory temp = new();
            string path = asJunction ? temp.CreateJunction("taken", elsewhere.FullName) : temp.CreateSubdirectory("taken").FullName;

            // Act
            Win32Exception thrown = Assert.Throws<Win32Exception>(() => FileSystemUtilities.CreateNewDirectory(path, new DirectorySecurity()));

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_ALREADY_EXISTS, thrown.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a blank path or missing security is refused before anything is created.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void CreateNewDirectory_RefusesBlankArguments()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(static () => FileSystemUtilities.CreateNewDirectory(" ", new DirectorySecurity()));
            _ = Assert.Throws<ArgumentNullException>(() => FileSystemUtilities.CreateNewDirectory(temp.GetPath("unused"), null!));
        }

        /// <summary>
        /// Verifies that the archive holds every file in the tree, each under its path within the directory.
        /// </summary>
        [Fact]
        public void CreateZipFromDirectory_ArchivesEveryFileInTheTree()
        {
            // Arrange
            using TempDirectory source = new();
            using TempDirectory destination = new();
            _ = source.WriteFile("top.log", "top");
            _ = source.CreateSubdirectory("nested");
            _ = source.WriteFile(Path.Join("nested", "inner.log"), "inner");
            string archivePath = destination.GetPath("logs.zip");

            // Act
            FileSystemUtilities.CreateZipFromDirectory(source.Directory, archivePath);

            // Assert
            using ZipArchive archive = ZipFile.OpenRead(archivePath);
            string[] names = [.. archive.Entries.Select(static entry => entry.FullName)];
            Array.Sort(names, StringComparer.Ordinal);
            Assert.Equal(["nested/inner.log", "top.log"], names, StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that the archive leaves out what a junction inside the tree points at.
        /// </summary>
        [Fact]
        public void CreateZipFromDirectory_LeavesOutWhatAJunctionPointsAt()
        {
            // Arrange
            using TempDirectory elsewhere = new();
            using TempDirectory source = new();
            using TempDirectory destination = new();
            _ = elsewhere.WriteFile("secret.txt", "not for the archive");
            _ = source.WriteFile("top.log", "top");
            _ = source.CreateJunction("planted", elsewhere.FullName);
            string archivePath = destination.GetPath("logs.zip");

            // Act
            FileSystemUtilities.CreateZipFromDirectory(source.Directory, archivePath);

            // Assert
            using ZipArchive archive = ZipFile.OpenRead(archivePath);
            Assert.Equal("top.log", Assert.Single(archive.Entries).FullName);
        }

        /// <summary>
        /// Verifies that a null directory or blank archive path is refused before anything is created.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void CreateZipFromDirectory_RefusesBlankArguments()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => FileSystemUtilities.CreateZipFromDirectory(null!, temp.GetPath("logs.zip")));
            _ = Assert.Throws<ArgumentException>(() => FileSystemUtilities.CreateZipFromDirectory(temp.Directory, " "));
            Assert.False(File.Exists(temp.GetPath("logs.zip")));
        }

        /// <summary>
        /// Verifies that a directory that isn't there is refused.
        /// </summary>
        [Fact]
        public void CreateZipFromDirectory_RefusesAMissingDirectory()
        {
            // Arrange
            using TempDirectory temp = new();

            // Act & Assert
            _ = Assert.Throws<DirectoryNotFoundException>(() => FileSystemUtilities.CreateZipFromDirectory(new(temp.GetPath("missing")), temp.GetPath("logs.zip")));
        }

        /// <summary>
        /// Verifies that resetting a directory's permissions removes the explicit rules from it and from
        /// what it contains, leaving only what is inherited.
        /// </summary>
        /// <remarks>
        /// This is the equivalent of the checkbox that replaces every child's permissions with the ones
        /// inherited from the parent, so a rule placed on a file underneath is the thing to watch: it has
        /// to be gone afterwards, not merely gone from the directory it sat in.
        /// <para>
        /// Performed on a directory created for the test and removed afterwards.
        /// </para>
        /// </remarks>
        [Fact]
        public void ResetPermissionsForPath_RemovesExplicitRulesFromTheTree()
        {
            // Arrange
            using TempDirectory temp = new();
            DirectoryInfo directory = temp.CreateSubdirectory("reset");
            FileInfo file = new(Path.Join(directory.FullName, "child.txt"));
            File.WriteAllText(file.FullName, "contents");
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            // Arrange: an explicit rule on the file underneath, which is what should be swept away
            FileSecurity security = FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
            security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl, AccessControlType.Allow));
            FileSystemUtilities.SetAccessControl(file, security);
            Assert.NotEmpty(ExplicitRules(file));

            // Act
            FileSystemUtilities.ResetPermissionsForPath(directory.FullName);

            // Assert
            Assert.Empty(ExplicitRules(file));
            Assert.False(FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access).AreAccessRulesProtected);
        }

        /// <summary>
        /// Verifies that resetting the permissions of a directory that is not there is reported rather
        /// than quietly doing nothing.
        /// </summary>
        [Fact]
        public void ResetPermissionsForPath_ReportsAMissingDirectory()
        {
            using TempDirectory temp = new();
            _ = Assert.Throws<DirectoryNotFoundException>(() => FileSystemUtilities.ResetPermissionsForPath(temp.GetPath("absent")));
        }

        /// <summary>
        /// Verifies that resetting the permissions of nothing at all is refused.
        /// </summary>
        /// <param name="path">The blank path to refuse.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void ResetPermissionsForPath_RefusesABlankPath(string path)
        {
            _ = Assert.Throws<ArgumentException>(() => FileSystemUtilities.ResetPermissionsForPath(path));
        }

        /// <summary>
        /// The access rules set directly on a file, ignoring anything it inherits.
        /// </summary>
        /// <param name="file">The file to read.</param>
        /// <returns>Its explicit rules.</returns>
        private static FileSystemAccessRule[] ExplicitRules(FileInfo file)
        {
            return [.. FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access).GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()];
        }

        /// <summary>
        /// Writes a file of exactly the given length.
        /// </summary>
        /// <param name="path">Where to write it.</param>
        /// <param name="length">How many bytes it should hold.</param>
        private static void WriteFileOfSize(string path, int length)
        {
            File.WriteAllBytes(path, new byte[length]);
        }

        /// <summary>
        /// Opens a file with the access a rename through its handle needs, sharing everything.
        /// </summary>
        /// <param name="path">The file to open.</param>
        /// <returns>The open handle.</returns>
        private static SafeFileHandle OpenForRename(string path)
        {
            return NativeMethods.CreateFile(path, FileSystemRights.Delete, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
        }

        /// <summary>
        /// Renames the file open on a handle through the private <c language="csharp">FileSystemUtilities.RenameFile</c>, raising what it raises.
        /// </summary>
        /// <param name="fileHandle">A handle to the file, opened with the DELETE access right.</param>
        /// <param name="destinationPath">The full path to give the file.</param>
        /// <param name="replaceIfExists">Whether a file already at the new path is replaced.</param>
        /// <exception cref="InvalidOperationException">Thrown when FileSystemUtilities no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, as only the tests call it.")]
        private static void RenameFile(SafeFileHandle fileHandle, string destinationPath, bool replaceIfExists = false)
        {
            MethodInfo method = typeof(FileSystemUtilities).GetMethod("RenameFile", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("FileSystemUtilities no longer carries RenameFile for the tests to call.");
            try
            {
                _ = method.Invoke(obj: null, [fileHandle, destinationPath, replaceIfExists]);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Tests that disable a privilege on this process's own token, kept from running beside the rest.
        /// </summary>
        /// <remarks>
        /// The token is the whole test host's. A test reading its privileges while one of these disables the restore
        /// privilege would see it change between two reads.
        /// </remarks>
        [Collection(ProcessTokenCollection.Name)]
        public sealed class WithARestorePrivilegeDisabled
        {
            /// <summary>
            /// Verifies that an account outside the caller's own groups can be made the owner of a file.
            /// </summary>
            /// <remarks>
            /// Windows refuses such an owner unless the restore privilege is enabled. The test disables it first, so the
            /// method has to enable it itself.
            /// </remarks>
            [Fact(Skip = "Requires the privileges to take ownership and to restore files.", SkipUnless = nameof(TestEnvironment.CanAssignAnyOwner), SkipType = typeof(TestEnvironment))]
            public void SetOwner_MakesAnotherAccountTheOwnerOfAFile()
            {
                // Arrange: LocalService is never one of the caller's own groups
                using TempDirectory temp = new();
                FileInfo file = new(temp.WriteFile("owner.txt", "contents"));
                SecurityIdentifier localService = new(WellKnownSidType.LocalServiceSid, domainSid: null);
                DisableRestorePrivilege();

                // Act
                FileSystemUtilities.SetOwner(file, localService);

                // Assert
                Assert.Equal(localService, FileSystemUtilities.GetAccessControl(file, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            }

            /// <summary>
            /// Verifies that an account outside the caller's own groups can be made the owner of a directory.
            /// </summary>
            /// <remarks>
            /// Windows refuses such an owner unless the restore privilege is enabled. The test disables it first, so the
            /// method has to enable it itself.
            /// </remarks>
            [Fact(Skip = "Requires the privileges to take ownership and to restore files.", SkipUnless = nameof(TestEnvironment.CanAssignAnyOwner), SkipType = typeof(TestEnvironment))]
            public void SetOwner_MakesAnotherAccountTheOwnerOfADirectory()
            {
                // Arrange: LocalService is never one of the caller's own groups
                using TempDirectory temp = new();
                DirectoryInfo directory = temp.CreateSubdirectory("owner");
                SecurityIdentifier localService = new(WellKnownSidType.LocalServiceSid, domainSid: null);
                DisableRestorePrivilege();

                // Act
                FileSystemUtilities.SetOwner(directory, localService);

                // Assert
                Assert.Equal(localService, FileSystemUtilities.GetAccessControl(directory, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            }

            /// <summary>
            /// Disables the restore privilege in this process's token, so only the code under test can enable it.
            /// </summary>
            private static void DisableRestorePrivilege()
            {
                using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_ADJUST_PRIVILEGES);
                _ = NativeMethods.LookupPrivilegeValue(SE_PRIVILEGE.SeRestorePrivilege, out LUID luid);
                TOKEN_PRIVILEGES privileges = new() { PrivilegeCount = 1, Privileges = new() { e0 = new() { Luid = luid } } };
                _ = NativeMethods.AdjustTokenPrivileges(token, in privileges);
                Assert.DoesNotContain(SE_PRIVILEGE.SeRestorePrivilege, PrivilegeManager.GetPrivileges(TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED));
            }
        }

        /// <summary>
        /// Tests that set an owner, kept from running beside the rest.
        /// </summary>
        /// <remarks>
        /// Setting an owner enables the take-ownership and restore privileges on this process's own token. They stay enabled
        /// for the rest of the run.
        /// </remarks>
        [Collection(ProcessTokenCollection.Name)]
        public sealed class SettingAnOwner
        {
            /// <summary>
            /// Verifies that an owner set on a file is the owner read back from it.
            /// </summary>
            /// <remarks>
            /// The caller's own account is used as the new owner rather than a well-known one, so the file is
            /// left owned by whoever created it and the temporary directory can still be removed afterwards.
            /// </remarks>
            [Fact(Skip = "Requires the privilege to take ownership of a file.", SkipUnless = nameof(TestEnvironment.HasTakeOwnershipPrivilege), SkipType = typeof(TestEnvironment))]
            public void SetOwner_AppliesTheOwnerToAFile()
            {
                // Arrange
                using TempDirectory temp = new();
                FileInfo file = new(temp.WriteFile("owner.txt", "contents"));
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                Assert.NotNull(identity.User);

                // Act
                FileSystemUtilities.SetOwner(file, identity.User);

                // Assert
                Assert.Equal(identity.User, FileSystemUtilities.GetAccessControl(file, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            }

            /// <summary>
            /// Verifies that an owner set on a directory is the owner read back from it.
            /// </summary>
            [Fact(Skip = "Requires the privilege to take ownership of a directory.", SkipUnless = nameof(TestEnvironment.HasTakeOwnershipPrivilege), SkipType = typeof(TestEnvironment))]
            public void SetOwner_AppliesTheOwnerToADirectory()
            {
                // Arrange
                using TempDirectory temp = new();
                DirectoryInfo directory = temp.CreateSubdirectory("owner");
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                Assert.NotNull(identity.User);

                // Act
                FileSystemUtilities.SetOwner(directory, identity.User);

                // Assert
                Assert.Equal(identity.User, FileSystemUtilities.GetAccessControl(directory, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            }
        }
    }
}
