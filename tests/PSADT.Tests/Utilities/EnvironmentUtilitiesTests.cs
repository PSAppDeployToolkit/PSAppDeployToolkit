using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using PSADT.Utilities;
using Xunit;

namespace PSADT.Tests.Utilities
{
    /// <summary>
    /// Tests the environment variable helpers.
    /// </summary>
    /// <remarks>
    /// The process scope is what is written to almost throughout. A process-scoped variable lives and dies
    /// with the test host, so setting one changes nothing that outlasts the run, and the machine scope is
    /// never written to at all.
    /// <para>
    /// The exception is the tests that need the user scope itself, such as which scope an append or a remove
    /// reads from. Reading the process is right by definition within the process scope. These tests write a
    /// uniquely named variable to the user scope and take it away again in a finally. They need no elevation,
    /// and a name no machine would carry means a run that died between the two would leave nothing that could
    /// be mistaken for real configuration.
    /// Each name also carries the process that wrote it and when that process started. The first name a host
    /// asks for sweeps away what ended runs left, and leaves a live run's alone.
    /// </para>
    /// <para>
    /// The validation the user and machine scopes perform is still covered, because every one of those
    /// checks runs before anything is written. Each of those tests confirms afterwards that nothing was
    /// left behind. A reordering that let a write slip through fails the test, and a later run sweeps the
    /// value away.
    /// </para>
    /// <para>
    /// This repository bans the framework's environment accessors in favour of the wrapper, and this class
    /// suppresses that ban wholesale. It has to: what is under test is the wrapper itself, so arranging,
    /// asserting and cleaning up through it would let a fault shared between reading and writing hide
    /// itself, and a test would pass against the very defect it exists to catch. Where the framework is
    /// used to confirm a variable's absence the name is one generated for the test, so the two runtimes
    /// disagreeing about how they compare names cannot affect the answer.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Every arrangement, assertion and cleanup here has to reach the environment without going through the wrapper under test, so that a fault shared between the two cannot hide itself.")]
    public sealed class EnvironmentUtilitiesTests
    {
        /// <summary>
        /// Verifies that a variable set in this process is readable again, and agrees with what the
        /// framework reports for the same process.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RoundTripsThroughTheProcessScope()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "a value");

                // Assert
                Assert.Equal("a value", EnvironmentUtilities.GetEnvironmentVariable(name));
                Assert.Equal("a value", Environment.GetEnvironmentVariables()[name]);
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that the environment block carries a value exactly, with the names sorted without regard to case.
        /// </summary>
        [Fact]
        public void GetEnvironmentBlock_CarriesEveryValueSortedWithoutRegardToCase()
        {
            // Arrange: a value of white space alone the wrapper reads as absent
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, "  ");

                // Act
                char[] block = EnvironmentUtilities.GetEnvironmentBlock();

                // Assert
                string[] entries = new string(block, 0, block.Length - 2).Split('\0');
                Assert.Contains($"{name}=  ", entries, StringComparer.Ordinal);
                string[] names = [.. entries.Select(static entry => entry[..entry.IndexOf('=', 1)])];
                for (int i = 1; i < names.Length; i++)
                {
                    Assert.True(StringComparer.OrdinalIgnoreCase.Compare(names[i - 1], names[i]) < 0, $"{names[i - 1]} comes before {names[i]}.");
                }
                Assert.Equal("\0\0", new string(block, block.Length - 2, 2));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that a variable that was never set reads back as absent rather than as empty.
        /// </summary>
        [Fact]
        public void GetEnvironmentVariable_ReturnsNullForAVariableThatIsNotSet()
        {
            Assert.Null(EnvironmentUtilities.GetEnvironmentVariable(NewVariableName()));
        }

        /// <summary>
        /// Verifies that a variable holding nothing but whitespace reads back as absent, so a caller
        /// cannot mistake a blank value for a real one.
        /// </summary>
        /// <remarks>
        /// The wrapper exists for this. The framework reports a whitespace-valued variable as a string of
        /// spaces, which reads as set; the wrapper reports it as absent, which is what a caller deciding
        /// whether a variable is configured actually wants to know.
        /// <para>
        /// The bulk read is asserted alongside the single one, since a caller may reach a variable either
        /// way and the two answering differently about the same variable would be worse than either
        /// answer on its own.
        /// </para>
        /// </remarks>
        [Fact]
        public void GetEnvironmentVariable_TreatsABlankValueAsAbsent()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                // Act: set through the framework, since the wrapper refuses to write a blank value
                Environment.SetEnvironmentVariable(name, "   ");

                // Assert: the framework sees it, the wrapper reports it as unset
                Assert.Equal("   ", Environment.GetEnvironmentVariables()[name]);
                Assert.Null(EnvironmentUtilities.GetEnvironmentVariable(name));
                Assert.Null(EnvironmentUtilities.GetEnvironmentVariables()[name]);
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that removing a variable leaves it unset.
        /// </summary>
        [Fact]
        public void RemoveEnvironmentVariable_UnsetsTheVariable()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                EnvironmentUtilities.SetEnvironmentVariable(name, "a value");
                Assert.NotNull(EnvironmentUtilities.GetEnvironmentVariable(name));

                // Act
                EnvironmentUtilities.RemoveEnvironmentVariable(name);

                // Assert
                Assert.Null(EnvironmentUtilities.GetEnvironmentVariable(name));
                Assert.False(Environment.GetEnvironmentVariables().Contains(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that setting a variable to nothing removes it, which is how the framework's own
        /// accessor behaves and what a caller clearing a value expects.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RemovesTheVariableWhenGivenNoValue()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                EnvironmentUtilities.SetEnvironmentVariable(name, "a value");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, value: null);

                // Assert
                Assert.Null(EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that a value with no content is refused, since writing one produces a variable that
        /// reads back as unset and is therefore never what the caller meant.
        /// </summary>
        /// <param name="value">The blank value to refuse.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("\t")]
        public void SetEnvironmentVariable_RefusesABlankValue(string value)
        {
            _ = Assert.Throws<ArgumentException>(() => EnvironmentUtilities.SetEnvironmentVariable(NewVariableName(), value));
        }

        /// <summary>
        /// Verifies that a variable with no name is refused.
        /// </summary>
        /// <param name="name">The blank name to refuse.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void SetEnvironmentVariable_RefusesABlankName(string name)
        {
            _ = Assert.Throws<ArgumentException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, "a value"));
            _ = Assert.Throws<ArgumentException>(() => EnvironmentUtilities.RemoveEnvironmentVariable(name));
        }

        /// <summary>
        /// Verifies that appending applies to the process scope the same way it does to a persisted one,
        /// rather than replacing what was there.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendsWithinTheProcessScope()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, "first");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "second", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($"first{Path.PathSeparator}second", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that appending an entry the list already holds leaves the whole list untouched, rather
        /// than replacing it with the entry being appended.
        /// </summary>
        /// <remarks>
        /// A single-entry list can't catch this, since replacing "first" with "first" looks the same as
        /// leaving it alone. It takes a list with other entries in it to see them disappear.
        /// </remarks>
        /// <param name="appended">The entry to append, matching one already in the list but for case or surrounding whitespace.</param>
        [Theory]
        [InlineData(@"C:\c")]
        [InlineData(@"c:\C")]
        [InlineData(@" C:\c ")]
        public void SetEnvironmentVariable_AppendLeavesTheListAloneWhenTheEntryIsAlreadyPresent(string appended)
        {
            // Arrange
            string name = NewVariableName();
            string existing = $@"C:\a{Path.PathSeparator}C:\b{Path.PathSeparator}C:\c";
            try
            {
                Environment.SetEnvironmentVariable(name, existing);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, appended, EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal(existing, EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that an entry which only occurs inside a longer entry is still appended, rather than being
        /// mistaken for one already present.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendComparesWholeEntriesRatherThanSubstrings()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, $@"C:\Windows{Path.PathSeparator}C:\Tools\bin64");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\Tools\bin", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\Windows{Path.PathSeparator}C:\Tools\bin64{Path.PathSeparator}C:\Tools\bin", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that spacing around an existing entry doesn't stop it matching.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendIgnoresSpacingAroundExistingEntries()
        {
            // Arrange
            string name = NewVariableName();
            string existing = $@"C:\a {Path.PathSeparator} C:\b";
            try
            {
                Environment.SetEnvironmentVariable(name, existing);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\b", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal(existing, EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that appending several entries at once adds only the ones the list doesn't already hold.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendAddsOnlyTheMissingEntriesOfAMultiEntryValue()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, @"C:\a");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, $@"C:\a{Path.PathSeparator}C:\b{Path.PathSeparator}C:\b", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\a{Path.PathSeparator}C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that entries of the appended value differing only in case are added once.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendDeduplicatesTheAppendedValueWithoutRegardToCase()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, @"C:\a");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, $@"C:\b{Path.PathSeparator}c:\B", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\a{Path.PathSeparator}C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that a blank entry in the appended value adds nothing.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendSkipsABlankEntryInTheAppendedValue()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, @"C:\a");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, $@"C:\b{Path.PathSeparator} ", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\a{Path.PathSeparator}C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that appending to a list ending in a separator doesn't leave an empty entry behind.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendDoesNotDoubleATrailingSeparator()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, $@"C:\a{Path.PathSeparator}");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\b", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\a{Path.PathSeparator}C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that whitespace after a trailing separator doesn't leave a blank entry behind.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendDropsWhitespaceAfterATrailingSeparator()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, $@"C:\a{Path.PathSeparator} ");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\b", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\a{Path.PathSeparator}C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that a trailing run mixing separators and whitespace leaves no blank entry behind.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendDropsATrailingRunOfSeparatorsAndWhitespace()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, $@"C:\a{Path.PathSeparator} {Path.PathSeparator} ");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\b", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\a{Path.PathSeparator}C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that appending to a value holding no entries leaves no blank entry in front.
        /// </summary>
        /// <param name="existing">A value made only of separators and whitespace.</param>
        [Theory]
        [MemberData(nameof(ValuesHoldingNoEntries))]
        public void SetEnvironmentVariable_AppendReplacesAValueHoldingNoEntries(string existing)
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, existing);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\b", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal(@"C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Values made only of separators and whitespace.
        /// </summary>
        public static TheoryData<string> ValuesHoldingNoEntries => [$"{Path.PathSeparator}", $"{Path.PathSeparator}{Path.PathSeparator}", $" {Path.PathSeparator} "];

        /// <summary>
        /// Verifies that an unset variable gets the same entry cleanup as an existing list.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendTidiesTheValueForAnUnsetVariable()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, $@"C:\a{Path.PathSeparator} c:\A {Path.PathSeparator}{Path.PathSeparator}C:\b ", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\a{Path.PathSeparator}C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that appending no entries to an unset variable leaves it unset.
        /// </summary>
        /// <param name="appended">A value made only of separators and whitespace.</param>
        [Theory]
        [MemberData(nameof(ValuesHoldingNoEntries))]
        public void SetEnvironmentVariable_AppendOfNoEntriesLeavesAnUnsetVariableUnset(string appended)
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, appended, EnvironmentVariableTarget.Process, expandable: false, append: true, remove: false);

                // Assert
                Assert.False(Environment.GetEnvironmentVariables().Contains(name), $"Appending no entries left '{name}' behind in the process environment.");
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that appending an entry a persisted list already holds leaves the stored value, and the
        /// kind it is stored as, exactly as they were.
        /// </summary>
        /// <remarks>
        /// This is the case that wipes a real machine PATH: re-running an install that appends its own folder
        /// would otherwise replace the whole hive value with that one folder.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_AppendLeavesAPersistedListAloneWhenTheEntryIsAlreadyPresent()
        {
            // Arrange
            string name = NewVariableName();
            string existing = $@"%SystemRoot%\A{Path.PathSeparator}C:\B";
            try
            {
                WriteUserValue(name, existing, RegistryValueKind.ExpandString);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\B", EnvironmentVariableTarget.User, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal(existing, ReadUserValue(name, out RegistryValueKind kind));
                Assert.Equal(RegistryValueKind.ExpandString, kind);
            }
            finally
            {
                RemoveUserValue(name);
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that asking for an expandable value promotes a plain list already holding the entry.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_AppendPromotesAPlainListAlreadyHoldingTheEntry()
        {
            // Arrange
            string name = NewVariableName();
            string existing = $@"C:\A{Path.PathSeparator}%SystemRoot%\B";
            try
            {
                WriteUserValue(name, existing, RegistryValueKind.String);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"%SystemRoot%\B", EnvironmentVariableTarget.User, expandable: true, append: true, remove: false);

                // Assert
                Assert.Equal(existing, ReadUserValue(name, out RegistryValueKind kind));
                Assert.Equal(RegistryValueKind.ExpandString, kind);
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Verifies that removing takes the named entry out of a process-scoped list, rather than setting
        /// the variable to the very entry that was to be removed.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RemovesWithinTheProcessScope()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, $"first{Path.PathSeparator}second");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "first", EnvironmentVariableTarget.Process, expandable: false, append: false, remove: true);

                // Assert
                Assert.Equal("second", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that removing takes out every entry of a multi-entry value, without regard to case or spacing.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RemovesEveryEntryOfAMultiEntryValue()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, $@"C:\a{Path.PathSeparator}C:\b{Path.PathSeparator}C:\c");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, $@" c:\A {Path.PathSeparator}C:\c", EnvironmentVariableTarget.Process, expandable: false, append: false, remove: true);

                // Assert
                Assert.Equal(@"C:\b", EnvironmentUtilities.GetEnvironmentVariable(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that the process scope refuses appending and removing at once for the same reason the
        /// persisted scopes do, now that both options mean something to it.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RefusesToAppendAndRemoveAtOnceInTheProcessScope()
        {
            // Arrange
            string name = NewVariableName();

            // Act & Assert
            _ = Assert.Throws<NotSupportedException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, "a value", EnvironmentVariableTarget.Process, expandable: false, append: true, remove: true));
            Assert.False(Environment.GetEnvironmentVariables().Contains(name), $"A refused write left '{name}' behind in the process environment.");
        }

        /// <summary>
        /// Verifies that appending and removing at once is refused for a persisted scope, since the two
        /// ask for opposite things.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RefusesToAppendAndRemoveAtOnce()
        {
            // Arrange
            string name = NewVariableName();

            // Act & Assert
            _ = Assert.Throws<NotSupportedException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, "a value", EnvironmentVariableTarget.User, expandable: false, append: true, remove: true));
            AssertNothingWasPersisted(name);
        }

        /// <summary>
        /// Verifies that a name longer than the environment block allows is refused before anything is
        /// written.
        /// </summary>
        /// <remarks>The process scope has no shorter limit of its own to refuse it first.</remarks>
        [Fact]
        public void SetEnvironmentVariable_RefusesAnOverlongName()
        {
            // Arrange
            string name = new('X', 1_025);

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, "a value", EnvironmentVariableTarget.Process, expandable: false, append: false, remove: false));
            Assert.Null(Environment.GetEnvironmentVariable(name));
        }

        /// <summary>
        /// Verifies that a User name past its 255-character limit is refused, even when appending or removing
        /// would have nothing to do.
        /// </summary>
        /// <param name="append">Whether to append.</param>
        /// <param name="remove">Whether to remove.</param>
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void SetEnvironmentVariable_RefusesAnOverlongUserName(bool append, bool remove)
        {
            // Arrange
            string name = NewVariableName().PadRight(256, 'X');

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, $"{Path.PathSeparator}", EnvironmentVariableTarget.User, expandable: false, append, remove));
            AssertNothingWasPersisted(name);
        }

        /// <summary>
        /// Verifies that a name containing the separator between name and value is refused, since it
        /// could not be read back.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RefusesANameContainingAnEqualsSign()
        {
            // Arrange
            string name = $"{NewVariableName()}=EMBEDDED";

            // Act & Assert
            _ = Assert.Throws<FormatException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, "a value", EnvironmentVariableTarget.User, expandable: false, append: false, remove: false));
            AssertNothingWasPersisted(name);
        }

        /// <summary>
        /// Verifies that a blank value is refused for a persisted scope too, before anything is written.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RefusesABlankValueForAPersistedScope()
        {
            // Arrange
            string name = NewVariableName();

            // Act & Assert
            _ = Assert.Throws<ArgumentException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, "   ", EnvironmentVariableTarget.User, expandable: false, append: false, remove: false));
            AssertNothingWasPersisted(name);
        }

        /// <summary>
        /// Verifies that a scope outside the defined set is refused rather than quietly treated as one of
        /// them, even when appending or removing would have nothing to do.
        /// </summary>
        /// <param name="append">Whether to append.</param>
        /// <param name="remove">Whether to remove.</param>
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void SetEnvironmentVariable_RefusesAnUndefinedScope(bool append, bool remove)
        {
            // Arrange
            string name = NewVariableName();

            // Act & Assert
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, $"{Path.PathSeparator}", (EnvironmentVariableTarget)99, expandable: false, append, remove));
            AssertNothingWasPersisted(name);
        }

        /// <summary>
        /// Verifies that a variable reference is expanded against the current process.
        /// </summary>
        [Fact]
        public void ExpandEnvironmentVariables_ExpandsAReference()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                EnvironmentUtilities.SetEnvironmentVariable(name, "expanded");

                // Act & Assert
                Assert.Equal("before expanded after", EnvironmentUtilities.ExpandEnvironmentVariables($"before %{name}% after"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that a reference to a variable that is not set is left alone rather than removed,
        /// which is the expander's own behaviour and matters to a caller passing a path through.
        /// </summary>
        [Fact]
        public void ExpandEnvironmentVariables_LeavesAnUnsetReferenceAlone()
        {
            // Arrange
            string name = NewVariableName();

            // Act & Assert
            Assert.Equal($"%{name}%", EnvironmentUtilities.ExpandEnvironmentVariables($"%{name}%"));
        }

        /// <summary>
        /// Verifies that text with nothing to expand comes back unchanged.
        /// </summary>
        [Fact]
        public void ExpandEnvironmentVariables_LeavesPlainTextAlone()
        {
            Assert.Equal(@"C:\Program Files\App", EnvironmentUtilities.ExpandEnvironmentVariables(@"C:\Program Files\App"));
        }

        /// <summary>
        /// Verifies that blank input is refused rather than expanded to nothing.
        /// </summary>
        /// <param name="name">The blank input to refuse.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void ExpandEnvironmentVariables_RefusesBlankInput(string name)
        {
            _ = Assert.Throws<ArgumentException>(() => EnvironmentUtilities.ExpandEnvironmentVariables(name));
        }

        /// <summary>
        /// Verifies that the whole environment is readable, and holds the variables every process has.
        /// </summary>
        [Fact]
        public void GetEnvironmentVariables_ReadsTheProcessEnvironment()
        {
            // Act
            IReadOnlyDictionary<string, string?> variables = EnvironmentUtilities.GetEnvironmentVariables();

            // Assert
            Assert.NotEmpty(variables);
            Assert.Contains(variables.Keys, static name => name.Equals("SystemRoot", StringComparison.OrdinalIgnoreCase));

            // Assert: and every entry is either a real value or nothing, never blank
            Assert.All(variables, static variable =>
            {
                Assert.False(string.IsNullOrWhiteSpace(variable.Key));
                if (variable.Value is string value)
                {
                    Assert.False(string.IsNullOrWhiteSpace(value));
                }
            });
        }

        /// <summary>
        /// Verifies that a variable can be found by name whatever case it was stored under, which is how
        /// Windows itself treats environment variable names.
        /// </summary>
        /// <remarks>
        /// This is the whole reason the wrapper rebuilds the dictionary rather than handing back the one
        /// the runtime supplies. The two runtimes disagree: .NET Framework compares names without regard
        /// to case and .NET compares them exactly, and a process inherits whatever casing its parent used
        /// - a shell that spells it <c language="text">SYSTEMROOT</c> passes that on. Without this, the same lookup would
        /// find a variable under Windows PowerShell and miss it under PowerShell 7.
        /// </remarks>
        [Fact]
        public void GetEnvironmentVariables_MatchesNamesWithoutRegardToCase()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                EnvironmentUtilities.SetEnvironmentVariable(name, "a value");

                // Act
                IReadOnlyDictionary<string, string?> variables = EnvironmentUtilities.GetEnvironmentVariables();

                // Assert: found under the casing it was set with, and under any other
                Assert.Equal("a value", variables[name]);
                Assert.Equal("a value", variables[name.ToUpperInvariant()]);
                Assert.Equal("a value", variables[name.ToLowerInvariant()]);
                Assert.True(variables.ContainsKey(name.ToUpperInvariant()));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that the dictionary handed back is a snapshot rather than a live view, so a caller
        /// holding one is not silently reading a moving target.
        /// </summary>
        [Fact]
        public void GetEnvironmentVariables_IsASnapshot()
        {
            // Arrange
            string name = NewVariableName();
            IReadOnlyDictionary<string, string?> before = EnvironmentUtilities.GetEnvironmentVariables();
            try
            {
                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "a value");

                // Assert: the dictionary taken beforehand does not gain the variable, but a fresh one has it
                Assert.False(before.ContainsKey(name));
                Assert.True(EnvironmentUtilities.GetEnvironmentVariables().ContainsKey(name));
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that a name that is not set is reported as absent rather than as an empty value, and
        /// that reading it through the indexer fails loudly the way any typed dictionary's does.
        /// </summary>
        /// <remarks>
        /// Worth stating because the previous shape of this - an untyped dictionary - answered a missing
        /// name with null. A caller that had come to rely on that gets an exception now instead, and the
        /// single-variable accessor is what it should be using.
        /// </remarks>
        [Fact]
        public void GetEnvironmentVariables_ReportsAnUnsetNameAsAbsent()
        {
            // Arrange
            string name = NewVariableName();

            // Act
            IReadOnlyDictionary<string, string?> variables = EnvironmentUtilities.GetEnvironmentVariables();

            // Assert
            Assert.False(variables.ContainsKey(name));
            _ = Assert.Throws<KeyNotFoundException>(() => variables[name]);
            Assert.Null(EnvironmentUtilities.GetEnvironmentVariable(name));
        }

        /// <summary>
        /// Confirms that a refused write left nothing behind in the persisted scope.
        /// </summary>
        /// <remarks>
        /// Reads the one value rather than enumerating the key, which .NET Framework cannot do while another
        /// process - such as this class running under the other target framework - is changing it.
        /// </remarks>
        /// <param name="name">The variable that was refused.</param>
        private static void AssertNothingWasPersisted(string name)
        {
            Assert.True(
                Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) is null,
                $"A refused write left '{name}' behind in the user environment.");
        }

        /// <summary>
        /// Verifies that the scoped setter writes the persisted scope and leaves this process alone.
        /// </summary>
        /// <remarks>
        /// This overload forwards to the full one rather than calling the framework, so this is what
        /// confirms the forwarding lands where it should: the value in the hive, stored plainly, and
        /// nothing in the process scope, which a registry write never touches.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_WithATargetWritesOnlyThePersistedScope()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "a value", EnvironmentVariableTarget.User);

                // Assert
                Assert.Equal("a value", ReadUserValue(name, out RegistryValueKind kind));
                Assert.Equal(RegistryValueKind.String, kind);
                Assert.False(Environment.GetEnvironmentVariables().Contains(name), $"A persisted write left '{name}' behind in the process environment.");
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Verifies that the scoped setter still reaches the process scope when that is what is asked for.
        /// </summary>
        /// <remarks>
        /// A process variable has no registry behind it, so the full overload hands this case back to the
        /// process-scoped setter that forwarded to it. That hand-back is the one path where the forwarding
        /// could close into a loop, and this is what walks it.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_WithAProcessTargetSetsTheProcessScope()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "a value", EnvironmentVariableTarget.Process);

                // Assert
                Assert.Equal("a value", Environment.GetEnvironmentVariables()[name]);
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that the scoped removal takes the variable out of the persisted scope.
        /// </summary>
        [Fact]
        public void RemoveEnvironmentVariable_WithATargetClearsThePersistedScope()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                WriteUserValue(name, "a value", RegistryValueKind.String);

                // Act
                EnvironmentUtilities.RemoveEnvironmentVariable(name, EnvironmentVariableTarget.User);

                // Assert
                Assert.True(
                    Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) is null,
                    $"The removal left '{name}' behind in the user environment.");
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Verifies that the scoped removal still reaches the process scope, the other half of the
        /// hand-back the setter above walks.
        /// </summary>
        [Fact]
        public void RemoveEnvironmentVariable_WithAProcessTargetClearsTheProcessScope()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                Environment.SetEnvironmentVariable(name, "a value");

                // Act
                EnvironmentUtilities.RemoveEnvironmentVariable(name, EnvironmentVariableTarget.Process);

                // Assert
                Assert.False(Environment.GetEnvironmentVariables().Contains(name), $"The removal left '{name}' behind in the process environment.");
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that the scoped setter refuses a name that could not be read back.
        /// </summary>
        /// <remarks>
        /// Neither scoped overload checked anything beyond the name being present while it called the
        /// framework, and forwarding brings the full overload's validation with it. A caller that was
        /// getting such a name past this one now gets an exception, so it is asserted here rather than
        /// left to be discovered.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_WithATargetRefusesANameContainingAnEqualsSign()
        {
            // Arrange
            string name = $"{NewVariableName()}=EMBEDDED";

            // Act & Assert
            _ = Assert.Throws<FormatException>(() => EnvironmentUtilities.SetEnvironmentVariable(name, "a value", EnvironmentVariableTarget.User));
            AssertNothingWasPersisted(name);
        }

        /// <summary>
        /// Verifies that the scoped removal refuses the same name the setter above does, since it inherits
        /// the same validation by the same route.
        /// </summary>
        [Fact]
        public void RemoveEnvironmentVariable_WithATargetRefusesANameContainingAnEqualsSign()
        {
            // Arrange
            string name = $"{NewVariableName()}=EMBEDDED";

            // Act & Assert
            _ = Assert.Throws<FormatException>(() => EnvironmentUtilities.RemoveEnvironmentVariable(name, EnvironmentVariableTarget.User));
            AssertNothingWasPersisted(name);
        }

        /// <summary>
        /// Verifies that appending reads what the target scope holds rather than what this process holds.
        /// </summary>
        /// <remarks>
        /// The two differ constantly in practice: a process inherits the machine and user scopes already
        /// merged and expanded, and anything the session has since added sits on top. Appending to that
        /// and writing the result back to a hive replaces what the hive held with the merge, which on a
        /// machine PATH means every user entry and every session addition is persisted into it.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_AppendsToTheTargetScopeRatherThanTheProcess()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                WriteUserValue(name, "target", RegistryValueKind.String);
                Environment.SetEnvironmentVariable(name, "process");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "added", EnvironmentVariableTarget.User, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($"target{Path.PathSeparator}added", Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User));
            }
            finally
            {
                RemoveUserValue(name);
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that removing takes the entry out of what the target scope holds rather than out of
        /// what this process holds.
        /// </summary>
        /// <remarks>
        /// The same read, and the worse half of it: an entry present only in the process would be found,
        /// reported as removed, and the hive overwritten with the remainder of the merge, leaving the
        /// entry itself exactly where it was.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_RemovesFromTheTargetScopeRatherThanTheProcess()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                WriteUserValue(name, $"keep{Path.PathSeparator}drop", RegistryValueKind.String);
                Environment.SetEnvironmentVariable(name, $"process{Path.PathSeparator}drop");

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, "drop", EnvironmentVariableTarget.User, expandable: false, append: false, remove: true);

                // Assert
                Assert.Equal("keep", Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User));
            }
            finally
            {
                RemoveUserValue(name);
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }

        /// <summary>
        /// Verifies that appending to an expandable value leaves the references in it unexpanded.
        /// </summary>
        /// <remarks>
        /// The framework's scoped read expands a REG_EXPAND_SZ value on the way out, so appending to what
        /// it returns writes the expansion back and the indirection is gone for good. A user PATH holding
        /// %USERPROFILE% would be rewritten with one account's profile directory baked into it, which is
        /// wrong for a roaming or redirected profile and wrong again for anyone else reading it.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_AppendsWithoutExpandingWhatIsAlreadyThere()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                WriteUserValue(name, @"%SystemRoot%\A", RegistryValueKind.ExpandString);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\B", EnvironmentVariableTarget.User, expandable: false, append: true, remove: false);

                // Assert
                Assert.Equal($@"%SystemRoot%\A{Path.PathSeparator}C:\B", ReadUserValue(name, out RegistryValueKind kind));
                Assert.Equal(RegistryValueKind.ExpandString, kind);
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Verifies that removing from an expandable value leaves the references in it unexpanded.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RemovesWithoutExpandingWhatIsLeft()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                WriteUserValue(name, $@"%SystemRoot%\A{Path.PathSeparator}C:\B", RegistryValueKind.ExpandString);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\B", EnvironmentVariableTarget.User, expandable: false, append: false, remove: true);

                // Assert
                Assert.Equal(@"%SystemRoot%\A", ReadUserValue(name, out RegistryValueKind kind));
                Assert.Equal(RegistryValueKind.ExpandString, kind);
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Verifies that removing a persisted list's last entry deletes the variable rather than emptying it.
        /// </summary>
        [Fact]
        public void SetEnvironmentVariable_RemovingTheLastEntryDeletesAPersistedVariable()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                WriteUserValue(name, @"C:\A", RegistryValueKind.String);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"C:\A", EnvironmentVariableTarget.User, expandable: false, append: false, remove: true);

                // Assert
                Assert.True(
                    Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) is null,
                    $"Removing the last entry left '{name}' behind in the user environment.");
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Verifies that a caller asking for an expandable value gets one even where the value it is being
        /// appended to was plain.
        /// </summary>
        /// <remarks>
        /// The counterpart to the two above, and the reason the rule is not simply "keep the kind it had".
        /// Only demotion loses something: it turns every reference the value holds into literal text.
        /// Promotion is what the caller asked for, and is the only way the reference just appended is ever
        /// expanded - left plain it would sit in the value as characters forever.
        /// </remarks>
        [Fact]
        public void SetEnvironmentVariable_AppendsAsExpandableWhenAskedEvenOntoAPlainValue()
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                WriteUserValue(name, @"C:\A", RegistryValueKind.String);

                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"%SystemRoot%\B", EnvironmentVariableTarget.User, expandable: true, append: true, remove: false);

                // Assert
                Assert.Equal($@"C:\A{Path.PathSeparator}%SystemRoot%\B", ReadUserValue(name, out RegistryValueKind kind));
                Assert.Equal(RegistryValueKind.ExpandString, kind);
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Verifies that the caller's choice still decides the kind of a value being written for the
        /// first time, since there is nothing there whose kind could be preserved instead.
        /// </summary>
        /// <param name="expandable">Whether the caller asked for an expandable value.</param>
        /// <param name="expected">The kind that should be written.</param>
        [Theory]
        [InlineData(true, RegistryValueKind.ExpandString)]
        [InlineData(false, RegistryValueKind.String)]
        public void SetEnvironmentVariable_WritesTheRequestedKindForANewValue(bool expandable, RegistryValueKind expected)
        {
            // Arrange
            string name = NewVariableName();
            try
            {
                // Act
                EnvironmentUtilities.SetEnvironmentVariable(name, @"%SystemRoot%\A", EnvironmentVariableTarget.User, expandable, append: false, remove: false);

                // Assert
                _ = ReadUserValue(name, out RegistryValueKind kind);
                Assert.Equal(expected, kind);
            }
            finally
            {
                RemoveUserValue(name);
            }
        }

        /// <summary>
        /// Writes a value into the user's environment key with a kind of the test's choosing, which the
        /// framework's own setter does not allow.
        /// </summary>
        /// <param name="name">The variable to write.</param>
        /// <param name="value">The value to write.</param>
        /// <param name="kind">The kind to write it as.</param>
        /// <exception cref="InvalidOperationException">Thrown when the user's environment key is not there.</exception>
        private static void WriteUserValue(string name, string value, RegistryValueKind kind)
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
                ?? throw new InvalidOperationException("The user's environment key is not there to write to.");
            key.SetValue(name, value, kind);
        }

        /// <summary>
        /// Takes a value back out of the user's environment key, whether or not it is there.
        /// </summary>
        /// <remarks>
        /// The framework's scoped setter would do this too, but it broadcasts the change with a call that
        /// waits on every top-level window that is slow to answer - seconds per call on an ordinary desktop,
        /// and this file would pay it once or twice per test. Nothing here is listening for the broadcast,
        /// so the write is made where the wrapper makes it and the notification is left out.
        /// </remarks>
        /// <param name="name">The variable to take away.</param>
        /// <exception cref="InvalidOperationException">Thrown when the user's environment key is not there.</exception>
        private static void RemoveUserValue(string name)
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey("Environment", writable: true) ?? throw new InvalidOperationException("The user's environment key is not there to write to.");
            key.DeleteValue(name, throwOnMissingValue: false);
        }

        /// <summary>
        /// Reads a value out of the user's environment key exactly as it is stored.
        /// </summary>
        /// <param name="name">The variable to read.</param>
        /// <param name="kind">The kind it is stored as.</param>
        /// <returns>The unexpanded value.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the user's environment key is not there.</exception>
        private static string? ReadUserValue(string name, out RegistryValueKind kind)
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey("Environment")
                ?? throw new InvalidOperationException("The user's environment key is not there to read from.");
            kind = key.GetValueKind(name);
            return (string?)key.GetValue(name, defaultValue: null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        /// <summary>
        /// Produces a variable name nothing else on the machine will be using.
        /// </summary>
        /// <returns>A unique variable name.</returns>
        private static string NewVariableName()
        {
            return RunPrefix + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Gets the text this run's variable names start with, once ended runs' user-scope variables are swept away.
        /// </summary>
        /// <remarks>A host that dies mid-test leaves its user-scope variables behind.</remarks>
        /// <returns>The text, naming this process and when it started.</returns>
        private static string GetRunPrefix()
        {
            string runPrefix;
            using (Process current = Process.GetCurrentProcess())
            {
                runPrefix = string.Create(CultureInfo.InvariantCulture, $"{VariablePrefix}{current.Id}_{current.StartTime.ToFileTimeUtc():x}_");
            }
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey("Environment", writable: true);
            if (key is not null)
            {
                foreach (string name in RegistryUtilities.GetValueNames(key))
                {
                    if (name.StartsWith(VariablePrefix, StringComparison.OrdinalIgnoreCase) && !name.StartsWith(runPrefix, StringComparison.OrdinalIgnoreCase) && !IsWriterRunning(name))
                    {
                        key.DeleteValue(name, throwOnMissingValue: false);
                    }
                }
            }
            return runPrefix;
        }

        /// <summary>
        /// Determines whether the run that named a variable is still going.
        /// </summary>
        /// <param name="name">The variable's name, holding its writer's identifier and start time after the prefix.</param>
        /// <returns>True if the writer is still running or can't be read; otherwise, false.</returns>
        private static bool IsWriterRunning(string name)
        {
            string[] parts = name[VariablePrefix.Length..].Split('_');
            if (parts.Length < 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int processId) || !long.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long startTime))
            {
                return false;
            }
            try
            {
                using Process writer = Process.GetProcessById(processId);
                return writer.StartTime.ToFileTimeUtc() == startTime;
            }
            catch (ArgumentException)
            {
                // Nothing runs under that identifier now.
                return false;
            }
            catch (InvalidOperationException)
            {
                // It ended while being read.
                return false;
            }
            catch (Win32Exception)
            {
                // A start time this run can't read keeps the variable.
                return true;
            }
        }

        /// <summary>
        /// The text every variable name these tests invent starts with.
        /// </summary>
        private const string VariablePrefix = "PSADT_TESTS_";

        /// <summary>
        /// The text this run's variable names start with, naming this process and when it started.
        /// </summary>
        private static readonly string RunPrefix = GetRunPrefix();
    }
}
