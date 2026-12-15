using System;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using PSADT.FileSystem;
using PSADT.Tests.TestHelpers;
using PSADT.Utilities;
using Xunit;

namespace PSADT.Tests.Utilities
{
    /// <summary>
    /// Tests reading and writing INI files.
    /// </summary>
    /// <remarks>
    /// These wrap the profile string APIs, which are old and have several behaviours worth pinning: a path
    /// that isn't fully qualified is refused, absent values come back as null
    /// rather than as an error, and a section is stored as one buffer of null-separated entries. Every file
    /// written here goes into a temporary directory that is removed with the test.
    /// </remarks>
    public sealed class IniUtilitiesTests
    {
        /// <summary>
        /// Verifies that a written value is read back unchanged.
        /// </summary>
        /// <param name="value">The value to write and read back.</param>
        [Theory]
        [InlineData("plain")]
        [InlineData("with spaces")]
        [InlineData("with=equals")]
        [InlineData(@"C:\Program Files\App")]
        [InlineData("123")]
        [InlineData("with;semicolon")]
        public void WriteSectionKeyValue_RoundTripsAValue(string value)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("round.ini");

            // Act
            IniUtilities.WriteSectionKeyValue(path, "Section", "Key", value);

            // Assert
            Assert.Equal(value, IniUtilities.GetSectionKeyValue(path, "Section", "Key"));
        }

        /// <summary>
        /// Verifies that surrounding whitespace is stripped on the way back out, which is what the trim in
        /// the reader is for and what makes a hand-edited file usable.
        /// </summary>
        [Fact]
        public void GetSectionKeyValue_TrimsSurroundingWhitespace()
        {
            // Arrange: Windows strips spaces itself but keeps ideographic ones, in a Unicode file
            using TempDirectory temp = new();
            string path = temp.GetPath("spaced.ini");
            File.WriteAllText(path, "[Section]\r\nKey =\u3000spaced value\u3000\r\n", Encoding.Unicode);

            // Act & Assert
            Assert.Equal("spaced value", IniUtilities.GetSectionKeyValue(path, "Section", "Key"));
        }

        /// <summary>
        /// Verifies that a blank key is refused rather than read as a request for every key name.
        /// </summary>
        /// <param name="key">The blank key.</param>
        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        public void GetSectionKeyValue_RefusesABlankKey(string key)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("blank.ini", "[Section]\r\nKey=value\r\n");

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.GetSectionKeyValue(path, "Section", key));
        }

        /// <summary>
        /// Verifies that a null key is refused rather than read as a request for every key name.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void GetSectionKeyValue_RefusesANullKey()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("null.ini", "[Section]\r\nKey=value\r\n");

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => IniUtilities.GetSectionKeyValue(path, "Section", null!));
        }

        /// <summary>
        /// Verifies that section and key names are matched without regard to case, as the profile APIs do.
        /// </summary>
        /// <param name="section">The section name to look up.</param>
        /// <param name="key">The key name to look up.</param>
        [Theory]
        [InlineData("Section", "Key")]
        [InlineData("SECTION", "KEY")]
        [InlineData("section", "key")]
        [InlineData("SeCtIoN", "kEy")]
        public void GetSectionKeyValue_MatchesNamesWithoutRegardToCase(string section, string key)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("case.ini", "[Section]\r\nKey=value\r\n");

            // Act & Assert
            Assert.Equal("value", IniUtilities.GetSectionKeyValue(path, section, key));
        }

        /// <summary>
        /// Verifies that anything the file does not hold reads back as absent rather than as empty, so a
        /// caller can tell "not set" from "set to nothing".
        /// </summary>
        /// <remarks>
        /// The profile API reports a missing section, key or file by setting the last error to
        /// ERROR_FILE_NOT_FOUND while still returning successfully, and the wrapper turns that into a
        /// null. Worth pinning: it is a better contract than the empty string the raw API hands back, and
        /// one that would be lost by a rewrite that read the returned length instead.
        /// </remarks>
        [Fact]
        public void GetSectionKeyValue_ReturnsNullForAnythingTheFileDoesNotHold()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("missing.ini", "[Section]\r\nKey=value\r\n");

            // Assert: a key that is not in a section that is
            Assert.Null(IniUtilities.GetSectionKeyValue(path, "Section", "Absent"));

            // Assert: a section that is not in the file
            Assert.Null(IniUtilities.GetSectionKeyValue(path, "Absent", "Key"));

            // Assert: a file that is not there at all
            Assert.Null(IniUtilities.GetSectionKeyValue(temp.GetPath("absent.ini"), "Section", "Key"));
        }

        /// <summary>
        /// Verifies that the longest value the read's buffer holds whole is returned, rather than raised as cut short.
        /// </summary>
        [Fact]
        public void GetSectionKeyValue_ReturnsTheLongestValueItsBufferHolds()
        {
            // Arrange: 4,094 characters, two short of the 4,096-character buffer
            using TempDirectory temp = new();
            string value = new('x', 4094);
            string path = temp.WriteFile("long.ini", $"[Section]\r\nKey={value}\r\n");

            // Act & Assert
            Assert.Equal(value, IniUtilities.GetSectionKeyValue(path, "Section", "Key"));
        }

        /// <summary>
        /// Verifies that a value can be removed by writing nothing in its place.
        /// </summary>
        [Fact]
        public void WriteSectionKeyValue_RemovesAKeyWhenGivenNoValue()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("remove.ini");
            IniUtilities.WriteSectionKeyValue(path, "Section", "Key", "value");
            IniUtilities.WriteSectionKeyValue(path, "Section", "Other", "kept");

            // Act
            IniUtilities.WriteSectionKeyValue(path, "Section", "Key", value: null);

            // Assert
            Assert.Null(IniUtilities.GetSectionKeyValue(path, "Section", "Key"));
            Assert.Equal("kept", IniUtilities.GetSectionKeyValue(path, "Section", "Other"));
        }

        /// <summary>
        /// Verifies that a whole section can be removed by writing no key at all.
        /// </summary>
        [Fact]
        public void WriteSectionKeyValue_RemovesASectionWhenGivenNoKey()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("removesection.ini");
            IniUtilities.WriteSectionKeyValue(path, "Doomed", "Key", "value");
            IniUtilities.WriteSectionKeyValue(path, "Kept", "Key", "value");

            // Act
            IniUtilities.WriteSectionKeyValue(path, "Doomed", key: null, value: null);

            // Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => IniUtilities.GetSection(path, "Doomed"));
            Assert.NotNull(IniUtilities.GetSection(path, "Kept"));
        }

        /// <summary>
        /// Verifies that a whole section is read back with its entries in the order the file holds them,
        /// since the section is returned as an ordered dictionary and callers rely on that order.
        /// </summary>
        [Fact]
        public void GetSection_PreservesTheOrderOfTheEntries()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("ordered.ini", "[Section]\r\nThird=3\r\nFirst=1\r\nSecond=2\r\n");

            // Act
            OrderedDictionary? section = IniUtilities.GetSection(path, "Section");

            // Assert
            Assert.NotNull(section);
            Assert.Equal(["Third", "First", "Second"], section.Keys.Cast<string>(), StringComparer.Ordinal);
            Assert.Equal(["3", "1", "2"], section.Values.Cast<string>(), StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that a key appearing twice in a section, in any case, keeps its first position and its first value,
        /// which is the one Windows reads.
        /// </summary>
        [Fact]
        public void GetSection_TakesTheFirstValueOfADuplicatedKey()
        {
            // Arrange: the key again, spelled in other case
            using TempDirectory temp = new();
            string path = temp.WriteFile("duplicate.ini", "[Section]\r\nKey=first\r\nOther=x\r\nKEY=second\r\n");

            // Act
            OrderedDictionary? section = IniUtilities.GetSection(path, "Section");

            // Assert
            Assert.NotNull(section);
            Assert.Equal("first", section["Key"]);
            Assert.Equal(IniUtilities.GetSectionKeyValue(path, "Section", "Key"), section["Key"]);
            Assert.Equal(["Key", "Other"], section.Keys.Cast<string>(), StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that a key is found without regard to case, as Windows matches it.
        /// </summary>
        [Fact]
        public void GetSection_MatchesAKeyWithoutRegardToCase()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("keycase.ini", "[Section]\r\nKey=value\r\n");

            // Act
            OrderedDictionary? section = IniUtilities.GetSection(path, "Section");

            // Assert
            Assert.NotNull(section);
            Assert.Equal("value", section["KEY"]);
        }

        /// <summary>
        /// Verifies that an entry with no equals sign is skipped rather than becoming a key with no value.
        /// </summary>
        [Fact]
        public void GetSection_SkipsAnEntryWithNoSeparator()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("malformed.ini", "[Section]\r\nKey=value\r\nJustAName\r\nOther=second\r\n");

            // Act
            OrderedDictionary? section = IniUtilities.GetSection(path, "Section");

            // Assert
            Assert.NotNull(section);
            Assert.Equal(["Key", "Other"], section.Keys.Cast<string>(), StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that asking for a section that is not in the file names the sections that are, since
        /// the caller cannot otherwise tell a typo from an empty file.
        /// </summary>
        [Fact]
        public void GetSection_NamesTheSectionsItDidFind()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("sections.ini", "[Alpha]\r\nKey=1\r\n[Beta]\r\nKey=2\r\n");

            // Act
            ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => IniUtilities.GetSection(path, "Gamma"));

            // Assert
            Assert.Contains("Alpha", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Beta", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a section is matched without regard to case, so a caller need not know how the
        /// file spells it.
        /// </summary>
        [Fact]
        public void GetSection_MatchesTheSectionWithoutRegardToCase()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("sectioncase.ini", "[Section]\r\nKey=value\r\n");

            // Act & Assert
            Assert.NotNull(IniUtilities.GetSection(path, "SECTION"));
            Assert.NotNull(IniUtilities.GetSection(path, "section"));
        }

        /// <summary>
        /// Verifies that a blank section name is rejected as a bad argument.
        /// </summary>
        /// <param name="section">The blank section name to reject.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void GetSection_RejectsABlankSectionName(string section)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("blank.ini", "[Section]\r\nKey=value\r\n");

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.GetSection(path, section));
        }

        /// <summary>
        /// Verifies that a file with no sections at all, such as one just created, is reported as not holding the
        /// section, as a file holding others is, so that a caller can tell a missing section from a failed read.
        /// </summary>
        /// <param name="content">The content of a file holding no sections.</param>
        [Theory]
        [InlineData("not an ini file\r\n")]
        [InlineData("")]
        public void GetSection_ReportsAFileWithNoSectionsAsNotHoldingTheSection(string content)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("nosections.ini", content);

            // Act
            ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => IniUtilities.GetSection(path, "Section"));

            // Assert
            Assert.Contains("holds no sections", exception.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a file another handle holds open without sharing is raised as the failed read it is, rather than
        /// reported as not holding the section.
        /// </summary>
        [Fact]
        public void GetSection_RaisesAFileHeldOpenWithoutSharing()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("locked.ini", "[Section]\r\nKey=Value\r\n");
            using FileStream holder = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            // Act & Assert
            _ = Assert.Throws<FileLoadException>(() => IniUtilities.GetSection(path, "Section"));
        }

        /// <summary>
        /// Verifies that a file the caller may not read is raised as such, rather than reported as holding no sections,
        /// which is how Windows answers it without its error.
        /// </summary>
        [Fact]
        public void GetSection_RaisesAFileTheCallerMayNotRead()
        {
            // Arrange: a file the caller is denied reading
            using TempDirectory temp = new();
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);
            FileInfo file = new(temp.WriteFile("denied.ini", "[Section]\r\nKey=Value\r\n"));
            FileSecurity security = FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access);
            security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.ReadData, AccessControlType.Deny));
            FileSystemUtilities.SetAccessControl(file, security);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => IniUtilities.GetSection(file.FullName, "Section"));
        }

        /// <summary>
        /// Verifies that a section with nothing in it reads as empty rather than failing.
        /// </summary>
        [Fact]
        public void GetSection_ReadsAnEmptySectionAsEmpty()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("empty.ini", "[Empty]\r\n[Section]\r\nKey=Value\r\n");

            // Act
            OrderedDictionary section = IniUtilities.GetSection(path, "Empty");

            // Assert
            Assert.Empty(section);
        }

        /// <summary>
        /// Verifies that a whole section is written and read back with its entries intact.
        /// </summary>
        [Fact]
        public void WriteSection_RoundTripsAWholeSection()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("wholesection.ini");
            OrderedDictionary content = new() { { "First", "1" }, { "Second", "two" }, { "Third", @"C:\path with spaces" } };

            // Act
            IniUtilities.WriteSection(path, "Section", content);

            // Assert
            OrderedDictionary? section = IniUtilities.GetSection(path, "Section");
            Assert.NotNull(section);
            Assert.Equal(["First", "Second", "Third"], section.Keys.Cast<string>(), StringComparer.Ordinal);
            Assert.Equal(["1", "two", @"C:\path with spaces"], section.Values.Cast<string>(), StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that numeric and boolean values are accepted and written as their text, since a
        /// caller supplying a hashtable from PowerShell will not have converted them.
        /// </summary>
        [Fact]
        public void WriteSection_AcceptsValueTypesAndWritesThemAsText()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("valuetypes.ini");
            OrderedDictionary content = new() { { "Number", 42 }, { "Flag", true }, { "Decimal", 1.5 } };

            // Act
            IniUtilities.WriteSection(path, "Section", content);

            // Assert
            OrderedDictionary? section = IniUtilities.GetSection(path, "Section");
            Assert.NotNull(section);
            Assert.Equal("42", section["Number"]);
            Assert.Equal("True", section["Flag"]);
        }

        /// <summary>
        /// Verifies that numbers are written in the invariant culture, so a file written under a culture with a decimal
        /// comma reads back the same anywhere.
        /// </summary>
        [Fact]
        public void WriteSection_WritesNumbersInTheInvariantCulture()
        {
            // Arrange: a culture whose decimal separator is a comma, and a number as a value and as a key
            using TempDirectory temp = new();
            string path = temp.GetPath("culture.ini");
            OrderedDictionary content = new() { { "Decimal", 1.5 }, { 2.5, "key" } };
            CultureInfo original = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            try
            {
                // Act
                IniUtilities.WriteSection(path, "Section", content);
            }
            finally
            {
                CultureInfo.CurrentCulture = original;
            }

            // Assert
            OrderedDictionary? section = IniUtilities.GetSection(path, "Section");
            Assert.NotNull(section);
            Assert.Equal("1.5", section["Decimal"]);
            Assert.Equal("key", section["2.5"]);
        }

        /// <summary>
        /// Verifies that writing no content removes the section outright.
        /// </summary>
        [Fact]
        public void WriteSection_RemovesTheSectionWhenGivenNoContent()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("delete.ini");
            IniUtilities.WriteSection(path, "Doomed", new OrderedDictionary { { "Key", "value" } });
            IniUtilities.WriteSection(path, "Kept", new OrderedDictionary { { "Key", "value" } });

            // Act
            IniUtilities.WriteSection(path, "Doomed", content: null);

            // Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => IniUtilities.GetSection(path, "Doomed"));
            Assert.NotNull(IniUtilities.GetSection(path, "Kept"));
        }

        /// <summary>
        /// Verifies that a key of an unusable type is rejected, naming the type so the caller can see what
        /// it passed.
        /// </summary>
        [Fact]
        public void WriteSection_RejectsAKeyThatIsNotAStringOrValueType()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("badkey.ini");
            OrderedDictionary content = new() { { new object(), "value" } };

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSection(path, "Section", content));
        }

        /// <summary>
        /// Verifies that a value of an unusable type is rejected rather than written as whatever its type
        /// name happens to be.
        /// </summary>
        [Fact]
        public void WriteSection_RejectsAValueThatIsNotAStringOrValueType()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("badvalue.ini");
            OrderedDictionary content = new() { { "Key", new object() } };

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSection(path, "Section", content));
        }

        /// <summary>
        /// Verifies that each reader and writer refuses a path that isn't fully qualified.
        /// </summary>
        /// <remarks>Windows would look for such a file in its own directory, not the current one.</remarks>
        /// <param name="method">The method to call.</param>
        [Theory]
        [InlineData(nameof(IniUtilities.GetSectionKeyValue))]
        [InlineData(nameof(IniUtilities.GetSection))]
        [InlineData(nameof(IniUtilities.WriteSectionKeyValue))]
        [InlineData(nameof(IniUtilities.WriteSectionKeyUnverifiedValue))]
        [InlineData(nameof(IniUtilities.WriteSection))]
        [InlineData(nameof(IniUtilities.WriteSectionKeyValues))]
        public void EveryMethod_RefusesAPathThatIsNotFullyQualified(string method)
        {
            // Arrange: a path in a folder that doesn't exist
            const string path = @"PSADT.Tests.NoSuchFolder\Section.ini";
            OrderedDictionary content = new() { { "Key", "Value" } };
            Action call = method switch
            {
                nameof(IniUtilities.GetSectionKeyValue) => static () => _ = IniUtilities.GetSectionKeyValue(path, "Section", "Key"),
                nameof(IniUtilities.GetSection) => static () => _ = IniUtilities.GetSection(path, "Section"),
                nameof(IniUtilities.WriteSectionKeyValue) => static () => IniUtilities.WriteSectionKeyValue(path, "Section", "Key", "Value"),
                nameof(IniUtilities.WriteSectionKeyUnverifiedValue) => static () => IniUtilities.WriteSectionKeyUnverifiedValue(path, "Section", "Key", "Value"),
                nameof(IniUtilities.WriteSection) => () => IniUtilities.WriteSection(path, "Section", content),
                _ => () => IniUtilities.WriteSectionKeyValues(path, "Section", content),
            };

            // Act & Assert
            _ = Assert.Throws<DriveNotFoundException>(call);
        }

        /// <summary>
        /// Verifies that writing keys into a section leaves its comments, bare lines and duplicates alone.
        /// </summary>
        [Fact]
        public void WriteSectionKeyValues_KeepsTheSectionsOtherLines()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("merge.ini");
            File.WriteAllText(path, "[Section]\r\n; shipped list, set Foo=1 to enable foo\r\nalpha.dll\r\nKey=1\r\nkey=dup\r\n");
            OrderedDictionary content = new() { { "KEY", 2 }, { "New", null } };

            // Act
            IniUtilities.WriteSectionKeyValues(path, "Section", content);

            // Assert: the file's spelling stays, and a new key goes at the end
            Assert.Equal("[Section]\r\n; shipped list, set Foo=1 to enable foo\r\nalpha.dll\r\nKey=2\r\nkey=dup\r\nNew=\r\n", File.ReadAllText(path));
        }

        /// <summary>
        /// Verifies that one refused entry stops the others being written.
        /// </summary>
        [Fact]
        public void WriteSectionKeyValues_WritesNothingWhenAnEntryIsRefused()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("refused.ini");
            File.WriteAllText(path, "[Section]\r\nKey=1\r\n");
            OrderedDictionary content = new() { { "Good", "1" }, { "Bad", "two\nlines" } };

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSectionKeyValues(path, "Section", content));
            Assert.Equal("[Section]\r\nKey=1\r\n", File.ReadAllText(path));
        }

        /// <summary>
        /// Verifies that no content at all is refused, since there is nothing to write.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void WriteSectionKeyValues_RefusesNoContent()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("nocontent.ini");

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => IniUtilities.WriteSectionKeyValues(path, "Section", null!));
        }

        /// <summary>
        /// Verifies that a key with no content is rejected, since an entry with no name cannot be read
        /// back.
        /// </summary>
        /// <param name="key">The unusable key.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void WriteSection_RejectsABlankKey(string key)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("blankkey.ini");
            OrderedDictionary content = new() { { key, "value" } };

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSection(path, "Section", content));
        }

        /// <summary>
        /// Verifies that a key or value that would write more than itself into the file is refused, and nothing is written.
        /// </summary>
        /// <param name="key">The key to write, with control characters spelled out.</param>
        /// <param name="value">The value to write, with control characters spelled out.</param>
        [Theory]
        [InlineData("Path", "C:\\One<NUL>Injected=1")]
        [InlineData("Note", "line1<CR><LF>[Other]<CR><LF>Evil=2")]
        [InlineData("Note", "line1<LF>Evil=2")]
        [InlineData("Bad=Key", "value")]
        [InlineData("Bad<CR><LF>Key", "value")]
        [InlineData("[Other]", "value")]
        [InlineData(" ;Comment", "value")]
        public void WriteSection_RejectsAKeyOrValueThatWouldWriteMore(string key, string value)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("injected.ini");
            OrderedDictionary content = new() { { Unescape(key), Unescape(value) } };

            // Act
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSection(path, "Section", content));

            // Assert
            Assert.False(File.Exists(path));
        }

        /// <summary>
        /// Verifies that a single key or value that would write more than itself into the file is refused, through both writers.
        /// </summary>
        /// <param name="key">The key to write, with control characters spelled out.</param>
        /// <param name="value">The value to write, with control characters spelled out.</param>
        [Theory]
        [InlineData("Path", "C:\\One<NUL>Injected=1")]
        [InlineData("Note", "line1<CR><LF>[Other]<CR><LF>Evil=2")]
        [InlineData("Bad=Key", "value")]
        [InlineData("Bad<LF>Key", "value")]
        [InlineData(" [Other]", "value")]
        [InlineData(";Comment", "value")]
        public void WriteSectionKeyValue_RejectsAKeyOrValueThatWouldWriteMore(string key, string value)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("injected.ini");

            // Act
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSectionKeyValue(path, "Section", Unescape(key), Unescape(value)));
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSectionKeyUnverifiedValue(path, "Section", Unescape(key), Unescape(value)));

            // Assert
            Assert.False(File.Exists(path));
        }

        /// <summary>
        /// Verifies that a section name that would write more than its own section is refused, and nothing is written.
        /// </summary>
        /// <param name="section">The section to write, with control characters spelled out.</param>
        [Theory]
        [InlineData("Section]Other")]
        [InlineData("Section]<CR><LF>Injected=1<CR><LF>[Other")]
        [InlineData("Section<NUL>Other")]
        [InlineData("Section<LF>Other")]
        public void WriteSection_RejectsASectionThatWouldWriteMore(string section)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("injected.ini");
            OrderedDictionary content = new() { { "Key", "value" } };

            // Act
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSection(path, Unescape(section), content));

            // Assert
            Assert.False(File.Exists(path));
        }

        /// <summary>
        /// Verifies that a section name that would write more than its own section is refused, through both writers.
        /// </summary>
        /// <param name="section">The section to write, with control characters spelled out.</param>
        [Theory]
        [InlineData("Section]Other")]
        [InlineData("Section]<CR><LF>Injected=1<CR><LF>[Other")]
        [InlineData("Section<NUL>Other")]
        [InlineData("Section<LF>Other")]
        public void WriteSectionKeyValue_RejectsASectionThatWouldWriteMore(string section)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("injected.ini");

            // Act
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSectionKeyValue(path, Unescape(section), "Key", "value"));
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSectionKeyUnverifiedValue(path, Unescape(section), "Key", "value"));

            // Assert
            Assert.False(File.Exists(path));
        }

        /// <summary>
        /// Verifies that a bracket or semicolon Windows reads back as written is kept.
        /// </summary>
        /// <param name="section">The section to write.</param>
        /// <param name="key">The key to write.</param>
        [Theory]
        [InlineData("[Section", "Key[1]")]
        [InlineData(";Section", "Key;1")]
        public void WriteSectionKeyValue_KeepsABracketOrSemicolonWindowsReadsBack(string section, string key)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("kept.ini");

            // Act
            IniUtilities.WriteSectionKeyValue(path, section, key, "value");

            // Assert
            Assert.Equal("value", IniUtilities.GetSectionKeyValue(path, section, key));
        }

        /// <summary>
        /// Turns the control characters spelled out in test data back into themselves.
        /// </summary>
        /// <remarks>Spelled out so that the test names stay printable.</remarks>
        /// <param name="text">The text with control characters spelled out.</param>
        /// <returns>The text with them in place.</returns>
        private static string Unescape(string text)
        {
            return text.Replace("<NUL>", "\0", StringComparison.Ordinal).Replace("<CR>", "\r", StringComparison.Ordinal).Replace("<LF>", "\n", StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that the verified write reports a directory that does not exist, rather than silently
        /// writing nothing as the profile API would.
        /// </summary>
        [Fact]
        public void WriteSectionKeyUnverifiedValue_ReportsAMissingDirectory()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = Path.Join(temp.FullName, "absent", "file.ini");

            // Act & Assert
            _ = Assert.Throws<DirectoryNotFoundException>(() => IniUtilities.WriteSectionKeyUnverifiedValue(path, "Section", "Key", "value"));
        }

        /// <summary>
        /// Verifies that the verified write rejects a blank section name.
        /// </summary>
        /// <param name="section">The blank section name to reject.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void WriteSectionKeyUnverifiedValue_RejectsABlankSectionName(string section)
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.GetPath("unverified.ini");

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => IniUtilities.WriteSectionKeyUnverifiedValue(path, section, "Key", "value"));
        }

        /// <summary>
        /// Verifies that the verified write puts a value where the ordinary reader can find it, so the two
        /// halves of the class agree.
        /// </summary>
        [Fact]
        public void WriteSectionKeyUnverifiedValue_WritesAValueTheReaderCanFind()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("unverified.ini", string.Empty);

            // Act
            IniUtilities.WriteSectionKeyUnverifiedValue(path, "Section", "Key", "value");

            // Assert
            Assert.Equal("value", IniUtilities.GetSectionKeyValue(path, "Section", "Key"));
        }

        /// <summary>
        /// Verifies that a file it creates is written as Unicode, so text outside the ANSI code page reads back whole.
        /// </summary>
        [Fact]
        public void CreateFile_MakesAFileWindowsWritesAsUnicode()
        {
            // Arrange: a check mark no ANSI code page holds
            using TempDirectory temp = new();
            string path = temp.GetPath("unicode.ini");
            const string value = "Checked ✓";
            byte[] byteOrderMark = [0xFF, 0xFE];

            // Act
            IniUtilities.CreateFile(path);
            IniUtilities.WriteSectionKeyValue(path, "Section", "Key", value);

            // Assert
            Assert.Equal(byteOrderMark, File.ReadAllBytes(path).AsSpan()[..2].ToArray());
            Assert.Equal(value, IniUtilities.GetSectionKeyValue(path, "Section", "Key"));
        }

        /// <summary>
        /// Verifies that a file already there is refused rather than emptied.
        /// </summary>
        [Fact]
        public void CreateFile_RefusesAFileThatExists()
        {
            // Arrange
            using TempDirectory temp = new();
            string path = temp.WriteFile("exists.ini", "[Section]\r\nKey=value\r\n");

            // Act & Assert
            _ = Assert.Throws<IOException>(() => IniUtilities.CreateFile(path));
            Assert.Equal("value", IniUtilities.GetSectionKeyValue(path, "Section", "Key"));
        }

        /// <summary>
        /// Verifies that only a UTF-8 byte order mark is reported, not a UTF-16 one, no mark at all, or a file too short to
        /// hold one.
        /// </summary>
        [Fact]
        public void HasUtf8ByteOrderMark_ReportsOnlyAUtf8Mark()
        {
            // Arrange
            using TempDirectory temp = new();
            string Write(string name, byte[] contents)
            {
                string path = temp.GetPath(name);
                File.WriteAllBytes(path, contents);
                return path;
            }

            // Act & Assert
            Assert.True(IniUtilities.HasUtf8ByteOrderMark(Write("utf8.ini", [0xEF, 0xBB, 0xBF, 0x5B])));
            Assert.False(IniUtilities.HasUtf8ByteOrderMark(Write("utf16.ini", [0xFF, 0xFE, 0x5B, 0x00])));
            Assert.False(IniUtilities.HasUtf8ByteOrderMark(Write("none.ini", [0x5B, 0x53, 0x5D])));
            Assert.False(IniUtilities.HasUtf8ByteOrderMark(Write("short.ini", [0xEF, 0xBB])));
        }

        /// <summary>
        /// Verifies that a file that can't be opened answers false, leaving the INI call that follows to report it.
        /// </summary>
        [Fact]
        public void HasUtf8ByteOrderMark_AnswersFalseForAFileItCannotOpen()
        {
            // Arrange: a marked file held open without sharing, and one that isn't there
            using TempDirectory temp = new();
            string held = temp.GetPath("held.ini");
            File.WriteAllBytes(held, [0xEF, 0xBB, 0xBF, 0x5B]);
            using FileStream holder = new(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            // Act & Assert
            Assert.False(IniUtilities.HasUtf8ByteOrderMark(held));
            Assert.False(IniUtilities.HasUtf8ByteOrderMark(temp.GetPath("missing.ini")));
        }
    }
}
