using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using PSADT.ProcessManagement;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Comprehensive unit tests for the CommandLineUtilities class that verify strict adherence
    /// to Microsoft's CommandLineToArgv(), msvcrt pre-2008, msvcrt post-2008, and other Windows
    /// command line parsing standards.
    /// </summary>
    public sealed class CommandLineUtilitiesTests
    {
        /// <summary>
        /// Tests basic argument parsing with simple cases.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program", new[] { "program" })]
        [InlineData("program arg1 arg2", new[] { "program", "arg1", "arg2" })]
        [InlineData("program  arg1   arg2  ", new[] { "program", "arg1", "arg2" })]
        public void CommandLineToArgumentList_BasicCases_ReturnsCorrectArguments(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests argument parsing with quoted strings.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"program\"", new[] { "program" })]
        [InlineData("\"program with spaces\"", new[] { "program with spaces" })]
        [InlineData("program \"arg with spaces\"", new[] { "program", "arg with spaces" })]
        [InlineData("\"program\" \"arg1\" \"arg2\"", new[] { "program", "arg1", "arg2" })]
        [InlineData("\"program\"  \"arg1\"   \"arg2\"  ", new[] { "program", "arg1", "arg2" })]
        public void CommandLineToArgumentList_QuotedArguments_ReturnsCorrectArguments(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests argument parsing with backslash escaping according to Windows rules.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program \\arg", new[] { "program", "\\arg" })]
        [InlineData("program \\\\arg", new[] { "program", "\\\\arg" })]
        [InlineData("program \"\\arg\"", new[] { "program", "\\arg" })]
        [InlineData("program \"\\\\arg\"", new[] { "program", "\\\\arg" })]
        [InlineData("program \\\"arg", new[] { "program", "\"arg" })]
        [InlineData("program \\\\\\\"arg", new[] { "program", "\\\"arg" })]
        [InlineData("program \"\\\"arg\"", new[] { "program", "\"arg" })]
        [InlineData("program \"\\\\\\\"arg\"", new[] { "program", "\\\"arg" })]
        public void CommandLineToArgumentList_BackslashEscaping_ReturnsCorrectArguments(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests complex cases that test the interaction between quotes and backslashes
        /// according to CommandLineToArgv() and msvcrt rules.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program \"a\\\\b\"", new[] { "program", "a\\\\b" })]
        [InlineData("program \"a\\\\\\\"b\"", new[] { "program", "a\\\"b" })]
        [InlineData("program \"a\\\\\\\\\"", new[] { "program", "a\\\\" })] // 4 backslashes followed by a quote -> 2 backslashes, quote is a delimiter
        [InlineData("program a\\\\\\\"b", new[] { "program", "a\\\"b" })]
        [InlineData("program \"a b\\\\\"", new[] { "program", "a b\\" })] // 2 backslashes followed by a quote -> 1 backslash, quote is a delimiter
        [InlineData("program \"a b\\\\\\\"\"", new[] { "program", "a b\\\"" })]
        public void CommandLineToArgumentList_ComplexBackslashQuoteCombinations_ReturnsCorrectArguments(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests edge cases with empty arguments and special characters.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program \"\"", new[] { "program", "" })]
        [InlineData("program \"\" \"\"", new[] { "program", "", "" })]
        [InlineData("program \"\" arg \"\"", new[] { "program", "", "arg", "" })]
        [InlineData("program \t arg", new[] { "program", "arg" })]
        [InlineData("program\targ", new[] { "program", "arg" })]
        public void CommandLineToArgumentList_EdgeCases_ReturnsCorrectArguments(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests null input handling.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void CommandLineToArgumentList_NullInput_ThrowsArgumentNullException()
        {
            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(static () => CommandLineUtilities.CommandLineToArgumentList(null!));
        }

        /// <summary>
        /// Tests basic command line creation from arguments.
        /// </summary>
        /// <param name="args">The list of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "program" }, "program")]
        [InlineData(new[] { "program", "arg1", "arg2" }, "program arg1 arg2")]
        public void ArgumentListToCommandLine_BasicCases_ReturnsCorrectCommandLine(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests command line creation with arguments that need quoting.
        /// </summary>
        /// <param name="args">The list of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "program with spaces" }, "\"program with spaces\"")]
        [InlineData(new[] { "program", "arg with spaces" }, "program \"arg with spaces\"")]
        [InlineData(new[] { "program with spaces", "arg with spaces" }, "\"program with spaces\" \"arg with spaces\"")]
        [InlineData(new[] { "program", "arg" }, "program arg")]
        public void ArgumentListToCommandLine_ArgumentsWithSpaces_ReturnsQuotedCommandLine(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests command line creation with arguments containing special characters.
        /// </summary>
        /// <param name="args">The list of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "program", "arg\"with\"quotes" }, "program \"arg\\\"with\\\"quotes\"")]
        [InlineData(new[] { "program", "arg\\with\\backslashes" }, "program arg\\with\\backslashes")] // No quotes needed
        [InlineData(new[] { "program", "arg\\\"escaped" }, "program \"arg\\\\\\\"escaped\"")]
        [InlineData(new[] { "program", "path\\to\\file\\" }, "program path\\to\\file\\")]
        public void ArgumentListToCommandLine_ArgumentsWithSpecialCharacters_ReturnsEscapedCommandLine(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that ArgumentListToCommandLine with List and Array return the same results.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_ListAndArray_ReturnSameResults()
        {
            // Arrange
            string[] args = ["program", "arg1", "arg2"];
            List<string> argsList = [.. args];

            // Act
            string arrayResult = CommandLineUtilities.ArgumentListToCommandLine(args);
            string listResult = CommandLineUtilities.ArgumentListToCommandLine(argsList);

            // Assert
            Assert.Equal(arrayResult, listResult);
        }

        /// <summary>
        /// Tests that ArgumentListToCommandLine with List and Array return the same results for complex arguments.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_ComplexListAndArray_ReturnSameResults()
        {
            // Arrange
            string[] args = ["program with spaces", "arg with spaces"];
            List<string> argsList = [.. args];

            // Act
            string arrayResult = CommandLineUtilities.ArgumentListToCommandLine(args);
            string listResult = CommandLineUtilities.ArgumentListToCommandLine(argsList);

            // Assert
            Assert.Equal(arrayResult, listResult);
        }

        /// <summary>
        /// Tests that ArgumentListToCommandLine with List and Array return the same results for arguments with quotes.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_QuotedListAndArray_ReturnSameResults()
        {
            // Arrange
            string[] args = ["program", "arg\"with\"quotes"];
            List<string> argsList = [.. args];

            // Act
            string arrayResult = CommandLineUtilities.ArgumentListToCommandLine(args);
            string listResult = CommandLineUtilities.ArgumentListToCommandLine(argsList);

            // Assert
            Assert.Equal(arrayResult, listResult);
        }

        /// <summary>
        /// Tests null input handling for ArgumentListToCommandLine.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void ArgumentListToCommandLine_NullArrayInput_ThrowsArgumentNullException()
        {
            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(static () => CommandLineUtilities.ArgumentListToCommandLine(null!));
        }

        /// <summary>
        /// Tests null input handling for ArgumentListToCommandLine with List.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void ArgumentListToCommandLine_NullListInput_ThrowsArgumentNullException()
        {
            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(static () => CommandLineUtilities.ArgumentListToCommandLine(null!));
        }

        /// <summary>
        /// Verifies that a null argument among others goes out as empty quotes and parses back as empty.
        /// </summary>
        /// <param name="strict">Whether to use the strict escaping rules.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ArgumentListToCommandLine_QuotesANullArgumentAsEmpty(bool strict)
        {
            // Arrange
            string[] arguments = ["a", null!, "b"];

            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(arguments, strict);

            // Assert
            string[] expected = ["a", string.Empty, "b"];
            Assert.Equal("a \"\" b", commandLine);
            Assert.Equal(expected, CommandLineUtilities.CommandLineToArgumentList(commandLine));
        }

        /// <summary>
        /// Tests round-trip parsing: parsing a command line and then recreating it should yield equivalent results.
        /// </summary>
        /// <param name="originalCommandLine">The original command line string to parse.</param>
        [Theory]
        [InlineData("program arg1 arg2")]
        [InlineData("\"program with spaces\" \"arg with spaces\"")]
        [InlineData("program \"arg\\\"with\\\"quotes\"")]
        [InlineData("program \"arg\\\\with\\\\backslashes\"")]
        [InlineData("program \"path\\\\to\\\\file\\\\\"")]
        public void RoundTripParsing_VariousInputs_PreservesArguments(string originalCommandLine)
        {
            // Act
            IReadOnlyList<string> parsed = CommandLineUtilities.CommandLineToArgumentList(originalCommandLine);
            string recreated = CommandLineUtilities.ArgumentListToCommandLine(parsed);
            IReadOnlyList<string> reparsed = CommandLineUtilities.CommandLineToArgumentList(recreated);

            // Assert
            Assert.Equal(parsed, reparsed);
        }

        /// <summary>
        /// Tests round-trip conversion: creating a command line from arguments and parsing it back.
        /// </summary>
        [Fact]
        public void RoundTrip_CreateAndParse_PreservesComplexArguments()
        {
            // Test case 1: Complex arguments with various special characters
            string[] originalArgs1 = ["a", "b c", "d\"e", "f\\g", "h\\\"i", "j\\\\k", "l\\\\"];
            string[] expectedArgs1 = [.. originalArgs1.Select(static a => a ?? string.Empty)];
            string commandLine1 = CommandLineUtilities.ArgumentListToCommandLine(originalArgs1);
            IReadOnlyList<string> parsedArgs1 = CommandLineUtilities.CommandLineToArgumentList(commandLine1);
            Assert.Equal(expectedArgs1, parsedArgs1);

            // Test case 2: Path arguments
            string[] originalArgs2 = ["C:\\Program Files\\My App\\", "data.csv"];
            string[] expectedArgs2 = [.. originalArgs2.Select(static a => a ?? string.Empty)];
            string commandLine2 = CommandLineUtilities.ArgumentListToCommandLine(originalArgs2);
            IReadOnlyList<string> parsedArgs2 = CommandLineUtilities.CommandLineToArgumentList(commandLine2);
            Assert.Equal(expectedArgs2, parsedArgs2);

            // Test case 5: Multiple simple arguments
            string[] originalArgs5 = ["a", "b c", "d", "e"];
            string[] expectedArgs5 = [.. originalArgs5.Select(static a => a ?? string.Empty)];
            string commandLine5 = CommandLineUtilities.ArgumentListToCommandLine(originalArgs5);
            IReadOnlyList<string> parsedArgs5 = CommandLineUtilities.CommandLineToArgumentList(commandLine5);
            Assert.Equal(expectedArgs5, parsedArgs5);
        }

        /// <summary>
        /// Tests known cases that should match CommandLineToArgv() behavior exactly.
        /// These test cases are based on documented Windows behavior.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program a\\\\\\\"b c", new[] { "program", "a\\\"b", "c" })]
        [InlineData("program \"a\\\\\\\"b c\"", new[] { "program", "a\\\"b c" })]
        [InlineData("program a\\\\\\\\\"b c\"", new[] { "program", "a\\\\b c" })]
        [InlineData("program \"a b\\\\\"", new[] { "program", "a b\\" })] // 2 backslashes followed by a quote -> 1 backslash, quote is a delimiter
        [InlineData("program \"a b\\\\\\\\\"", new[] { "program", "a b\\\\" })] // 4 backslashes followed by a quote -> 2 backslashes, quote is a delimiter
        public void CommandLineToArgumentList_CommandLineToArgvCompatibility_MatchesExpectedBehavior(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests the CommandLineToArgvW-specific behavior where characters immediately
        /// following a closing quote are appended to the argument.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"ab\"c", new[] { "abc" })]
        [InlineData("\"a b\"c", new[] { "a bc" })]
        [InlineData("\"a b\" c", new[] { "a b", "c" })]
        [InlineData("x\"a b\"c", new[] { "xa bc" })]
        [InlineData("x\"a b\"c y", new[] { "xa bc", "y" })]
        [InlineData("\"\"c", new[] { "c" })]
        public void CommandLineToArgumentList_AppendedCharsAfterQuotes_ArePartOfArgument(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that unquoted and quoted parts of a single argument are parsed as one.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("arg1\" part2\"arg3", new[] { "arg1 part2arg3" })]
        //[InlineData("arg1\" part2 \"arg3", new[] { "arg1 part2 ", "arg3" })]
        [InlineData("arg1\\\"part2", new[] { "arg1\"part2" })]
        public void CommandLineToArgumentList_MixedQuotedAndUnquoted_ParsesAsSingleArgument(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests tab character handling (tabs should be treated as whitespace).
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program\targ1\targ2", new[] { "program", "arg1", "arg2" })]
        [InlineData("program\t\targ1", new[] { "program", "arg1" })]
        [InlineData("\tprogram arg1\t", new[] { "program", "arg1" })]
        [InlineData("program \"arg\twith\ttabs\"", new[] { "program", "arg\twith\ttabs" })]
        public void CommandLineToArgumentList_TabCharacters_TreatedAsWhitespace(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests performance with large command lines to ensure the parser remains efficient.
        /// </summary>
        [Fact]
        public void CommandLineToArgumentList_LargeCommandLine_ParsesEfficiently()
        {
            // Arrange
            const int argCount = 1000;
            List<string> originalArgs = [];
            for (int i = 0; i < argCount; i++)
            {
                originalArgs.Add($"argument{i.ToString(CultureInfo.InvariantCulture)}");
            }
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(originalArgs);

            // Act
            DateTime start = DateTime.UtcNow;
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);
            TimeSpan elapsed = DateTime.UtcNow - start;

            // Assert
            Assert.Equal(argCount, result.Count);
            Assert.True(elapsed.TotalMilliseconds < 100, $"Parsing took {elapsed.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)}ms, expected < 100ms");
        }

        /// <summary>
        /// Tests special Windows-specific cases that might appear in real-world scenarios.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"C:\\Program Files\\MyApp\\myapp.exe\" --config \"C:\\Users\\User\\Documents\\config.json\"",
                   new[] { "C:\\Program Files\\MyApp\\myapp.exe", "--config", "C:\\Users\\User\\Documents\\config.json" })]
        [InlineData("cmd.exe /c \"echo Hello World\"", new[] { "cmd.exe", "/c", "echo Hello World" })]
        [InlineData("powershell.exe -Command \"Get-Process | Where-Object { $_.Name -eq 'notepad' }\"",
                   new[] { "powershell.exe", "-Command", "Get-Process | Where-Object { $_.Name -eq 'notepad' }" })]
        public void CommandLineToArgumentList_RealWorldScenarios_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests msvcrt-specific edge cases with backslashes at end of arguments.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program arg\\", new[] { "program", "arg\\" })]
        [InlineData("program arg\\\\", new[] { "program", "arg\\\\" })]
        [InlineData("program \"arg\\\"", new[] { "program", "arg\"" })]  // 1 backslash + quote -> literal quote
        [InlineData("program \"arg\\\\\"", new[] { "program", "arg\\" })]  // 2 backslashes + quote -> 1 backslash, quote is delimiter
        [InlineData("program \"arg\\\\\\\"", new[] { "program", "arg\\\"" })] // 3 backslashes + quote -> 1 backslash + literal quote
        public void CommandLineToArgumentList_TrailingBackslashes_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests advanced quote state transitions according to CommandLineToArgv behavior.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("a\"b c\"d", new[] { "ab cd" })]
        [InlineData("a\"\"b", new[] { "ab" })]
        [InlineData("\"\"\"a", new[] { "\"a" })]
        [InlineData("\"\"\"\"", new[] { "\"" })]
        [InlineData("\"a\"\"b\"", new[] { "a\"b" })]
        public void CommandLineToArgumentList_ComplexQuoteStates_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests various msvcrt pre-2008 vs post-2008 differences in backslash handling.
        /// These tests ensure the unified parser handles both standards correctly.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"a\\\\\\\\\\\"b\"", new[] { "a\\\\\"b" })] // 5 backslashes + quote -> 2 backslashes + literal quote
        [InlineData("\"a\\\\\\\\\\\\\"b\"", new[] { "a\\\\\\b" })] // 6 backslashes + quote -> 3 backslashes, quote is delimiter
        [InlineData("a\\\\\\\"b c", new[] { "a\\\"b", "c" })] // 3 backslashes + quote -> 1 backslash + literal quote
        [InlineData("a\\\\\\\\\"b c\"", new[] { "a\\\\b c" })] // 4 backslashes + quote -> 2 backslashes, quote starts string
        public void CommandLineToArgumentList_MsvcrtBackslashRules_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests Windows-specific filename and path parsing scenarios.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"C:\\Program Files\\App\\app.exe\" /flag", new[] { "C:\\Program Files\\App\\app.exe", "/flag" })]
        [InlineData("C:\\path\\file.txt", new[] { "C:\\path\\file.txt" })]
        [InlineData("\"C:\\path with spaces\\file.txt\"", new[] { "C:\\path with spaces\\file.txt" })]
        [InlineData("\"\\\\server\\share\\file.txt\"", new[] { "\\\\server\\share\\file.txt" })]
        [InlineData("\"C:\\temp\\\\\"", new[] { "C:\\temp\\" })]
        public void CommandLineToArgumentList_WindowsPathScenarios_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests edge cases in ArgumentListToCommandLine escaping.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "arg ending with backslash\\" }, "\"arg ending with backslash\\\\\"")]
        [InlineData(new[] { "arg ending with quote\"" }, "\"arg ending with quote\\\"\"")]
        [InlineData(new[] { "arg ending with backslash and quote\\\"" }, "\"arg ending with backslash and quote\\\\\\\"\"")]
        public void ArgumentListToCommandLine_TrailingSpecialChars_EscapedCorrectly(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests handling of unterminated quotes - quotes that are opened but never closed.
        /// In this case, the parser should continue to the end of the command line.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"a b c", new[] { "a b c" })]
        [InlineData("program \"unterminated arg", new[] { "program", "unterminated arg" })]
        [InlineData("\"program with spaces", new[] { "program with spaces" })]
        public void CommandLineToArgumentList_UnterminatedQuote_ParsesToEndOfLine(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests MSVCRT-specific quote escaping using the double quote ("") method within quoted strings.
        /// This is a specific behavior of some Microsoft C Runtime implementations.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"a \"\" b\"", new[] { "a \" b" })]
        [InlineData("\"a \"\"\" b\"", new[] { "a \"", "b" })]  // Complex case: first "" becomes literal ", then third " ends quote
        [InlineData("\"text \"\"with\"\" quotes\"", new[] { "text \"with\" quotes" })]
        [InlineData("\"\"\"\"", new[] { "\"" })]
        [InlineData("\"a\"\"b\"", new[] { "a\"b" })]
        public void CommandLineToArgumentList_MsvcrtDoubleQuoteEscaping_HandledCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests explicit even backslash count handling before quotes in quoted arguments.
        /// Even number of backslashes before a quote means the backslashes are literal and the quote toggles quote mode.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"a\\\\\"b\"", new[] { "a\\b" })]
        [InlineData("\"a\\\\\\\\\"b\"", new[] { "a\\\\b" })]
        [InlineData("\"path\\\\\"end\"", new[] { "path\\end" })]
        public void CommandLineToArgumentList_EvenBackslashesBeforeQuote_EscapesBackslashesAndTogglesQuote(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests explicit odd backslash count handling before quotes in quoted arguments.
        /// Odd number of backslashes before a quote means the last backslash escapes the quote, making it literal.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"a\\\"b\"", new[] { "a\"b" })]
        [InlineData("\"a\\\\\\\"b\"", new[] { "a\\\"b" })]
        [InlineData("\"path\\\\\\\"file\"", new[] { "path\\\"file" })]
        public void CommandLineToArgumentList_OddBackslashesBeforeQuote_EscapesBackslashesAndQuote(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests comprehensive ArgumentListToCommandLine scenarios with Windows path handling
        /// and trailing backslash edge cases that are common in real-world usage.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "C:\\Program Files\\App\\", "arg" }, "\"C:\\Program Files\\App\\\\\" arg")]
        [InlineData(new[] { "C:\\Path\\" }, "C:\\Path\\")]  // Fixed: No quotes needed for simple paths
        [InlineData(new[] { "C:\\Path\\\"" }, "\"C:\\Path\\\\\\\"\"")]
        [InlineData(new[] { "program", "arg\\\\escaped" }, "program arg\\\\escaped")]  // Fixed: No quotes needed
        [InlineData(new[] { "a\\", "b" }, "a\\ b")]
        [InlineData(new[] { "a\\\\", "b" }, "a\\\\ b")]
        public void ArgumentListToCommandLine_WindowsPathsAndTrailingBackslashes_EscapedCorrectly(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Provides comprehensive test data for systematic round-trip testing.
        /// This ensures that ArgumentListToCommandLine followed by CommandLineToArgumentList
        /// preserves the original arguments exactly.
        /// </summary>
        public static TheoryData<string[]> SystematicRoundTripTestData()
        {
            return [
                new[] { "a", "b" },
                new[] { "a b", "c" },
                new[] { "a\tb", "c" },
                new[] { "a\"b" },
                new[] { "a\\b" },
                new[] { "a\\\\b" },
                new[] { "a\\\"b" },
                new[] { "a b", "c d" },
                new[] { "a\\", "b" },
                new[] { "a\\\\", "b" },
                new[] { "a b c" },
                new[] { "a", "b c" },
                new[] { "a", "b\tc" },
                new[] { "a", "b\"c" },
                new[] { "a", "b\\" },
                new[] { "a", "b\\\\" },
                new[] { "a", "b\\c" },
                new[] { "a", "b\\\\c" },
                new[] { "a", "b\\\"c" },
                new[] { "C:\\Program Files\\App\\" },
                new[] { "C:\\Path\\", "arg with space" },
                new[] { "argument with \"quotes\"" },
                new[] { "argument with \"\"escaped quotes\"\"" },
                new[] { "c:\\Path with spaces\\trailing_backslash\\" },
                new[] { "program", "arg1", "arg2" },
                new[] { "complex\"arg", "with\\backslashes", "and spaces" },
            ];
        }

        /// <summary>
        /// Tests systematic round-trip conversion using MemberData for comprehensive coverage.
        /// This test ensures that arguments can be converted to command line and back without loss.
        /// </summary>
        /// <param name="originalArgv">The original array of arguments to test.</param>
        [Theory]
        [MemberData(nameof(SystematicRoundTripTestData))]
        public void SystematicRoundTrip_ArgumentListToCommandLineAndBack_PreservesArguments(IReadOnlyList<string> originalArgv)
        {
            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(originalArgv);
            IReadOnlyList<string> roundTripArgv = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(originalArgv, roundTripArgv);
        }

        /// <summary>
        /// Tests systematic round-trip parsing starting from command line strings.
        /// This verifies that command lines parse correctly and can be reconstructed.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expectedArgv">The expected array of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("a b", new[] { "a", "b" })]
        [InlineData("\"a b\"", new[] { "a b" })]
        [InlineData("a\"\"b", new[] { "ab" })]
        [InlineData("a\"\"\"b", new[] { "a\"b" })]
        [InlineData("\"a b\" c", new[] { "a b", "c" })]
        [InlineData("\"a\\\\b\"", new[] { "a\\\\b" })]
        [InlineData("\"a\\\"b\"", new[] { "a\"b" })]
        [InlineData("\"a\\\\\\\"b\"", new[] { "a\\\"b" })]
        [InlineData("\"a\\\\\\\\\"b\"", new[] { "a\\\\b" })]
        [InlineData("C:\\Windows\\System32", new[] { "C:\\Windows\\System32" })]
        [InlineData("\"C:\\Program Files\\App\"", new[] { "C:\\Program Files\\App" })]
        [InlineData("argument \"with inner\" quotes", new[] { "argument", "with inner", "quotes" })]
        [InlineData("argument with\" inner quotes\"", new[] { "argument", "with inner quotes" })]
        [InlineData("\"C:\\My Dir\\\\\"", new[] { "C:\\My Dir\\" })]
        [InlineData("one two \"three four\"", new[] { "one", "two", "three four" })]
        [InlineData("one \"two three\" four", new[] { "one", "two three", "four" })]
        [InlineData("a\\ b", new[] { "a\\", "b" })]
        [InlineData("a\\\\ b", new[] { "a\\\\", "b" })]
        [InlineData("a\\\"b c", new[] { "a\"b", "c" })]
        [InlineData("a\\\\\"b c", new[] { "a\\b c" })]
        public void SystematicRoundTrip_CommandLineToArgumentListAndBack_PreservesArguments(string commandLine, IReadOnlyList<string> expectedArgv)
        {
            // Act
            IReadOnlyList<string> argv = CommandLineUtilities.CommandLineToArgumentList(commandLine);
            string newCommandLine = CommandLineUtilities.ArgumentListToCommandLine(argv);
            IReadOnlyList<string> newArgv = CommandLineUtilities.CommandLineToArgumentList(newCommandLine);

            // Assert
            Assert.Equal(expectedArgv, argv);
            Assert.Equal(argv, newArgv);
        }

        /// <summary>
        /// Tests real-world UNC path scenarios that might be encountered in enterprise environments.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"\\\\fileserver.domain.com\\shared\\IT\\Software\\Installers\\MyApp v2.1\\setup.exe\" /S /D=\"C:\\Program Files\\MyApp\"",
                   new[] { "\\\\fileserver.domain.com\\shared\\IT\\Software\\Installers\\MyApp v2.1\\setup.exe", "/S", "/D=C:\\Program Files\\MyApp" })]
        [InlineData("msiexec.exe /i \"\\\\server\\msi-packages\\Application Suite.msi\" /qn TARGETDIR=\"\\\\server\\app-installs\\Application\\\\\"",
                   new[] { "msiexec.exe", "/i", "\\\\server\\msi-packages\\Application Suite.msi", "/qn", "TARGETDIR=\\\\server\\app-installs\\Application\\" })]
        [InlineData("powershell.exe -File \"\\\\scripts-server\\powershell\\Deploy-Application.ps1\" -ApplicationPath \"\\\\apps-server\\applications\\MyApp\\\\\"",
                   new[] { "powershell.exe", "-File", "\\\\scripts-server\\powershell\\Deploy-Application.ps1", "-ApplicationPath", "\\\\apps-server\\applications\\MyApp\\" })]
        public void CommandLineToArgumentList_RealWorldUncScenarios_ParsedCorrectlyStrict(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests real-world UNC path scenarios that might be encountered in enterprise environments.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"\\\\fileserver.domain.com\\shared\\IT\\Software\\Installers\\MyApp v2.1\\setup.exe\" /S /D=\"C:\\Program Files\\MyApp\"",
                   new[] { "\\\\fileserver.domain.com\\shared\\IT\\Software\\Installers\\MyApp v2.1\\setup.exe", "/S", "/D=\"C:\\Program Files\\MyApp\"" })]
        [InlineData("msiexec.exe /i \"\\\\server\\msi-packages\\Application Suite.msi\" /qn TARGETDIR=\"\\\\server\\app-installs\\Application\\\\\"",
                   new[] { "msiexec.exe", "/i", "\\\\server\\msi-packages\\Application Suite.msi", "/qn", "TARGETDIR=\"\\\\server\\app-installs\\Application\\\\\"" })]
        public void CommandLineToArgumentList_RealWorldUncScenarios_ParsedCorrectlyCompatible(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests complex real-world scenarios that combine multiple edge cases.
        /// These scenarios are based on actual command lines that might be encountered in Windows environments.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"C:\\Program Files\\\\app.exe\" -arg \"value with \\\"quotes\\\"\"",
                   new[] { "C:\\Program Files\\\\app.exe", "-arg", "value with \"quotes\"" })]
        [InlineData("command -o \"output file.txt\" --path \"C:\\Users\\Test User\\\\\"",
                   new[] { "command", "-o", "output file.txt", "--path", "C:\\Users\\Test User\\" })]
        [InlineData("arg1 \"arg2 with \"\"quotes\"\"\" arg3",
                   new[] { "arg1", "arg2 with \"quotes\"", "arg3" })]
        [InlineData("msiexec.exe /i \"C:\\Temp\\App Installer.msi\" /qn TARGETDIR=\"C:\\Program Files\\My App\\\"",
                   new[] { "msiexec.exe", "/i", "C:\\Temp\\App Installer.msi", "/qn", "TARGETDIR=C:\\Program Files\\My App\"" })]
        public void CommandLineToArgumentList_ComplexRealWorldScenarios_ParsedCorrectlyStrict(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests complex real-world scenarios that combine multiple edge cases.
        /// These scenarios are based on actual command lines that might be encountered in Windows environments.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("msiexec.exe /i \"C:\\Temp\\App Installer.msi\" /qn TARGETDIR=\"C:\\Program Files\\My App\\\"",
                   new[] { "msiexec.exe", "/i", "C:\\Temp\\App Installer.msi", "/qn", "TARGETDIR=\"C:\\Program Files\\My App\\\"" })]
        public void CommandLineToArgumentList_ComplexRealWorldScenarios_ParsedCorrectlyCompatible(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Verifies that a quoted value ends at its closing quote, even right after a backslash.
        /// </summary>
        /// <remarks>Windows Installer reads a property that way, and a folder's path often ends in a backslash.</remarks>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("msiexec.exe /i \"C:\\Temp\\App Installer.msi\" INSTALLDIR=\"C:\\Program Files\\My App\\\" ALLUSERS=1 /qn",
                   new[] { "msiexec.exe", "/i", "C:\\Temp\\App Installer.msi", "INSTALLDIR=\"C:\\Program Files\\My App\\\"", "ALLUSERS=1", "/qn" })]
        [InlineData("INSTALLDIR=\"C:\\App\\\" /qn",
                   new[] { "INSTALLDIR=\"C:\\App\\\"", "/qn" })]
        [InlineData("PROPERTY=\"a \"\"quoted\"\" value\" NEXT=1",
                   new[] { "PROPERTY=\"a \"\"quoted\"\" value\"", "NEXT=1" })]
        public void CommandLineToArgumentList_EndsAQuotedValueAtItsQuoteAfterABackslash(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests ArgumentListToCommandLine with complex real-world scenarios.
        /// These test the reverse operation to ensure proper escaping for complex arguments.
        /// </summary>
        /// <param name="argv">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "C:\\Program Files\\app.exe", "-arg", "value with \"quotes\"" },
                   "\"C:\\Program Files\\app.exe\" -arg \"value with \\\"quotes\\\"\"")]
        [InlineData(new[] { "command", "-o", "output file.txt", "--path", "C:\\Users\\Test User\\" },
                   "command -o \"output file.txt\" --path \"C:\\Users\\Test User\\\\\"")]
        [InlineData(new[] { "a b \" c \\ d e f" },
                   "\"a b \\\" c \\ d e f\"")]
        [InlineData(new[] { "arg1", "arg2 with \"quotes\"", "arg3" },
                   "arg1 \"arg2 with \\\"quotes\\\"\" arg3")]
        [InlineData(new[] { "msiexec.exe", "/i", "C:\\Temp\\App Installer.msi", "/qn", "TARGETDIR=\"C:\\Program Files\\My App\\\"" },
                   "msiexec.exe /i \"C:\\Temp\\App Installer.msi\" /qn TARGETDIR=\"C:\\Program Files\\My App\\\"")]
        public void ArgumentListToCommandLine_ComplexRealWorldScenarios_EscapedCorrectly(IReadOnlyList<string> argv, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(argv);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests backslashes not followed by quotes are treated as literal characters.
        /// This is an important distinction in Windows command line parsing.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("a\\\\b", new[] { "a\\\\b" })]
        [InlineData("a\\\\\\b", new[] { "a\\\\\\b" })]
        [InlineData("path\\to\\file", new[] { "path\\to\\file" })]
        [InlineData("C:\\Windows\\System32\\cmd.exe", new[] { "C:\\Windows\\System32\\cmd.exe" })]
        public void CommandLineToArgumentList_BackslashesNotFollowedByQuote_AreLiteral(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests backslashes in quoted arguments where they're not followed by quotes.
        /// These should be treated as literal backslashes.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"a\\\\b\"", new[] { "a\\\\b" })]
        [InlineData("\"a\\\\\\b\"", new[] { "a\\\\\\b" })]
        [InlineData("\"C:\\Program Files\\App\"", new[] { "C:\\Program Files\\App" })]
        public void CommandLineToArgumentList_BackslashesInQuotedArgumentNotFollowedByQuote_AreLiteral(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests trailing backslashes at the end of command line arguments.
        /// This is important for file path handling in Windows.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("a\\\\", new[] { "a\\\\" })]
        [InlineData("a\\\\\\", new[] { "a\\\\\\" })]
        [InlineData("\"path\\\\\"", new[] { "path\\" })]
        [InlineData("\"path\\\\\\\\\"", new[] { "path\\\\" })]
        public void CommandLineToArgumentList_TrailingBackslashesAtEndOfArgument_AreLiteral(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests performance with moderately sized argument lists to ensure the implementation scales well.
        /// This complements the existing large command line test with a different scenario.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_ModerateArgumentCount_PerformsEfficiently()
        {
            // Arrange
            const int argCount = 100;
            string[] args = new string[argCount];
            for (int i = 0; i < argCount; i++)
            {
                args[i] = $"argument {i.ToString(CultureInfo.InvariantCulture)} with spaces and \"quotes\" and \\backslashes";
            }

            // Both calls run once first, so their compilation isn't timed.
            _ = CommandLineUtilities.CommandLineToArgumentList(CommandLineUtilities.ArgumentListToCommandLine(args));

            // Act
            DateTime start = DateTime.UtcNow;
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(args);
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);
            TimeSpan elapsed = DateTime.UtcNow - start;

            // Assert
            Assert.Equal(args.Length, result.Count);
            Assert.True(elapsed.TotalMilliseconds < 50, $"Parsing took {elapsed.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)}ms, expected < 50ms");
        }

        /// <summary>
        /// Tests comprehensive UNC path scenarios to ensure proper backslash handling and escaping.
        /// UNC paths are critical for Windows environments and present unique challenges for command line parsing.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\\\\server\\share", new[] { "\\\\server\\share" })]
        [InlineData("\\\\server\\share\\file.txt", new[] { "\\\\server\\share\\file.txt" })]
        [InlineData("\"\\\\server\\share\"", new[] { "\\\\server\\share" })]
        [InlineData("\"\\\\server\\share\\file.txt\"", new[] { "\\\\server\\share\\file.txt" })]
        [InlineData("\\\\server\\share\\ arg", new[] { "\\\\server\\share\\", "arg" })]
        [InlineData("\"\\\\server\\share\\\\\"", new[] { "\\\\server\\share\\" })]
        [InlineData("\"\\\\server\\share\\\\\\\\\"", new[] { "\\\\server\\share\\\\" })]
        public void CommandLineToArgumentList_UncPaths_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests UNC paths with spaces that require quoting.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"\\\\server name\\share name\"", new[] { "\\\\server name\\share name" })]
        [InlineData("\"\\\\server\\share with spaces\\file.txt\"", new[] { "\\\\server\\share with spaces\\file.txt" })]
        [InlineData("\"\\\\server\\share\\folder with spaces\\\"", new[] { "\\\\server\\share\\folder with spaces\"" })]
        [InlineData("\"\\\\very long server name\\very long share name\\very long file name.txt\"",
                   new[] { "\\\\very long server name\\very long share name\\very long file name.txt" })]
        public void CommandLineToArgumentList_UncPathsWithSpaces_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests UNC paths with quotes in the path names (rare but possible).
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"\\\\server\\share\\file\"\"name.txt\"", new[] { "\\\\server\\share\\file\"name.txt" })]
        [InlineData("\"\\\\server\\share \"\"with quotes\"\"\\file.txt\"", new[] { "\\\\server\\share \"with quotes\"\\file.txt" })]
        [InlineData("\"\\\\server\\share\\folder\\file\"\"with\"\"quotes.txt\"", new[] { "\\\\server\\share\\folder\\file\"with\"quotes.txt" })]
        public void CommandLineToArgumentList_UncPathsWithQuotes_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests ArgumentListToCommandLine with various UNC path scenarios.
        /// Ensures proper escaping for UNC paths when converting back to command lines.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "\\\\server\\share" }, "\\\\server\\share")]
        [InlineData(new[] { "\\\\server\\share\\file.txt" }, "\\\\server\\share\\file.txt")]
        [InlineData(new[] { "\\\\server name\\share name" }, "\"\\\\server name\\share name\"")]
        [InlineData(new[] { "\\\\server\\share with spaces\\file.txt" }, "\"\\\\server\\share with spaces\\file.txt\"")]
        [InlineData(new[] { "\\\\server\\share\\" }, "\\\\server\\share\\")]
        [InlineData(new[] { "\\\\server\\share\\folder with spaces\\" }, "\"\\\\server\\share\\folder with spaces\\\\\"")]
        [InlineData(new[] { "\\\\server\\share\\file\"name.txt" }, "\"\\\\server\\share\\file\\\"name.txt\"")]
        public void ArgumentListToCommandLine_UncPaths_EscapedCorrectly(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests complex UNC path scenarios with multiple arguments and mixed path types.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("copy \"C:\\Local Folder\\\\\" \"\\\\server\\remote\\\\\" /E /Y",
                   new[] { "copy", "C:\\Local Folder\\", "\\\\server\\remote\\", "/E", "/Y" })]
        [InlineData("robocopy \"D:\\Backup Source\\\\\" \"\\\\backup-server\\daily-backups\\$(date)\\\\\" /MIR",
                   new[] { "robocopy", "D:\\Backup Source\\", "\\\\backup-server\\daily-backups\\$(date)\\", "/MIR" })]
        [InlineData("move \"\\\\temp-server\\uploads\\file.txt\" \"C:\\Processing Queue\\incoming\\\\\"",
                   new[] { "move", "\\\\temp-server\\uploads\\file.txt", "C:\\Processing Queue\\incoming\\" })]
        public void CommandLineToArgumentList_ComplexUncScenarios_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests ArgumentListToCommandLine with complex UNC scenarios to ensure proper escaping.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "copy", "C:\\local file.txt", "\\\\server\\share\\remote file.txt" },
                   "copy \"C:\\local file.txt\" \"\\\\server\\share\\remote file.txt\"")]
        [InlineData(new[] { "robocopy", "C:\\Source Folder\\", "\\\\server\\backup\\Destination\\", "/E", "/Z" },
                   "robocopy \"C:\\Source Folder\\\\\" \\\\server\\backup\\Destination\\ /E /Z")]
        [InlineData(new[] { "net", "use", "Z:", "\\\\server\\share with spaces", "/persistent:yes" },
                   "net use Z: \"\\\\server\\share with spaces\" /persistent:yes")]
        [InlineData(new[] { "\\\\server\\share\\app.exe", "--config", "\\\\config-server\\configs\\app.config" },
                   "\\\\server\\share\\app.exe --config \\\\config-server\\configs\\app.config")]
        public void ArgumentListToCommandLine_ComplexUncScenarios_EscapedCorrectly(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests round-trip scenarios for UNC paths to ensure they are preserved accurately.
        /// </summary>
        public static TheoryData<string[]> UncPathRoundTripTestData()
        {
            return [
                new[] { "\\\\server\\share" },
                new[] { "\\\\server\\share\\file.txt" },
                new[] { "\\\\server name\\share name" },
                new[] { "\\\\server\\share with spaces\\file.txt" },
                new[] { "\\\\server\\share\\" },
                new[] { "\\\\server\\share\\folder with spaces\\" },
                new[] { "\\\\server\\share\\file\"name.txt" },
                new[] { "\\\\server\\share \"with quotes\"\\file.txt" },
                new[] { "\\\\server\\share\\folder\\", "local-file.txt", "\\\\other-server\\other-share\\target.txt" },
                new[] { "\\\\domain.com\\dfs-share\\deep\\folder\\structure\\file.extension" },
            ];
        }

        /// <summary>
        /// Tests UNC path round-trip scenarios to ensure perfect preservation.
        /// These tests verify that UNC paths can be converted to command line and back without any loss.
        /// </summary>
        /// <param name="originalArgs">The original array of arguments to convert to a command line string and back.</param>
        [Theory]
        [MemberData(nameof(UncPathRoundTripTestData))]
        public void UncPaths_RoundTripConversion_PreservesExactArguments(IReadOnlyList<string> originalArgs)
        {
            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(originalArgs);
            IReadOnlyList<string> roundTripArgs = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(originalArgs, roundTripArgs);
        }

        /// <summary>
        /// Tests UNC paths with edge cases involving backslashes at various positions.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"\\\\server\\share\\\\\"end", new[] { "\\\\server\\share\\end" })]
        [InlineData("\\\\server\\share\\\\file", new[] { "\\\\server\\share\\\\file" })]
        [InlineData("\"\\\\server\\share\\\\\\\"file\"", new[] { "\\\\server\\share\\\"file" })]
        [InlineData("\"\\\\server\\share\\folder\\\\\\\\\"", new[] { "\\\\server\\share\\folder\\\\" })]
        [InlineData("\\\\server\\share\\file\\\\ arg", new[] { "\\\\server\\share\\file\\\\", "arg" })]
        public void CommandLineToArgumentList_UncPathsWithComplexBackslashes_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests ArgumentListToCommandLine with UNC paths that have complex backslash patterns.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "\\\\server\\share\\", "end" }, "\\\\server\\share\\ end")]
        [InlineData(new[] { "\\\\server\\share\\\\file" }, "\\\\server\\share\\\\file")]
        [InlineData(new[] { "\\\\server\\share\\\"file" }, "\"\\\\server\\share\\\\\\\"file\"")]
        [InlineData(new[] { "\\\\server\\share\\folder\\\\" }, "\\\\server\\share\\folder\\\\")]
        [InlineData(new[] { "\\\\server\\share\\file\\\\", "arg" }, "\\\\server\\share\\file\\\\ arg")]
        public void ArgumentListToCommandLine_UncPathsWithComplexBackslashes_EscapedCorrectly(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests ArgumentListToCommandLine with real-world UNC scenarios to verify proper escaping.
        /// Key=value arguments are preserved without quotes to support tools like NSIS.
        /// </summary>
        /// <param name="argv">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from the conversion.</param>
        [Theory]
        [InlineData(new[] { "\\\\fileserver.domain.com\\shared\\IT\\Software\\Installers\\MyApp v2.1\\setup.exe", "/S", "/D=C:\\Program Files\\MyApp" },
                   "\"\\\\fileserver.domain.com\\shared\\IT\\Software\\Installers\\MyApp v2.1\\setup.exe\" /S /D=C:\\Program Files\\MyApp")]
        [InlineData(new[] { "msiexec.exe", "/i", "\\\\server\\msi-packages\\Application Suite.msi", "/qn", "TARGETDIR=\\\\server\\app-installs\\Application\\" },
                   "msiexec.exe /i \"\\\\server\\msi-packages\\Application Suite.msi\" /qn TARGETDIR=\\\\server\\app-installs\\Application\\")]
        [InlineData(new[] { "powershell.exe", "-File", "\\\\scripts-server\\powershell\\Deploy-Application.ps1", "-ApplicationPath", "\\\\apps-server\\applications\\MyApp\\" },
                   "powershell.exe -File \\\\scripts-server\\powershell\\Deploy-Application.ps1 -ApplicationPath \\\\apps-server\\applications\\MyApp\\")]
        public void ArgumentListToCommandLine_RealWorldUncScenarios_EscapedCorrectly(IReadOnlyList<string> argv, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(argv);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests the new path detection functionality for unquoted paths with spaces.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("C:\\Program Files\\MyApp\\myapp.exe /flag",
                   new[] { "C:\\Program Files\\MyApp\\myapp.exe", "/flag" })]
        [InlineData("C:\\ProgramData\\Caphyon\\Advanced Installer\\{E928DFCD-4C3A-4301-872C-4655F1B18AC1}\\minitab22.3.1.0setup.x64.exe /i {E928DFCD-4C3A-4301-872C-4655F1B18AC1} AI_UNINSTALLER_CTP=1",
                   new[] { "C:\\ProgramData\\Caphyon\\Advanced Installer\\{E928DFCD-4C3A-4301-872C-4655F1B18AC1}\\minitab22.3.1.0setup.x64.exe", "/i", "{E928DFCD-4C3A-4301-872C-4655F1B18AC1}", "AI_UNINSTALLER_CTP=1" })]
        [InlineData("\\\\server\\share\\My App\\setup.exe /silent",
                   new[] { "\\\\server\\share\\My App\\setup.exe", "/silent" })]
        [InlineData("D:\\Some Folder\\Another Folder\\app.msi PROPERTY=value",
                   new[] { "D:\\Some Folder\\Another Folder\\app.msi", "PROPERTY=value" })]
        [InlineData("C:\\Program Files (x86)\\Company Name\\Product Name\\installer.exe /S /D=C:\\InstallPath",
                   new[] { "C:\\Program Files (x86)\\Company Name\\Product Name\\installer.exe", "/S", "/D=C:\\InstallPath" })]
        [InlineData("C:\\My  App\\app.exe /S",
                   new[] { "C:\\My  App\\app.exe", "/S" })]
        [InlineData("C:\\My\tApp\\app.exe /S",
                   new[] { "C:\\My\tApp\\app.exe", "/S" })]
        [InlineData("C:\\a    b/c\\ /S",
                   new[] { "C:\\a    b/c\\", "/S" })]
        public void CommandLineToArgumentList_UnquotedPathDetection_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that path detection can be disabled and falls back to standard parsing.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("C:\\Program Files\\MyApp\\myapp.exe /flag",
                   new[] { "C:\\Program", "Files\\MyApp\\myapp.exe", "/flag" })]
        [InlineData("\\\\server\\share\\My App\\setup.exe /silent",
                   new[] { "\\\\server\\share\\My", "App\\setup.exe", "/silent" })]
        public void CommandLineToArgumentList_PathDetectionDisabled_UsesStandardParsing(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that quoted paths are still handled correctly with path detection enabled.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"C:\\Program Files\\MyApp\\myapp.exe\" /flag",
                   new[] { "C:\\Program Files\\MyApp\\myapp.exe", "/flag" })]
        [InlineData("\"\\\\server\\share\\My App\\setup.exe\" /silent",
                   new[] { "\\\\server\\share\\My App\\setup.exe", "/silent" })]
        [InlineData("\"C:\\Program Files\\MyApp\\myapp.exe\" \"C:\\Some Other Path\\file.txt\" /option",
                   new[] { "C:\\Program Files\\MyApp\\myapp.exe", "C:\\Some Other Path\\file.txt", "/option" })]
        public void CommandLineToArgumentList_QuotedPathsWithDetection_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests complex scenarios mixing quoted and unquoted paths.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("C:\\Program Files\\App\\app.exe \"C:\\Some Path\\config.txt\" /option",
                   new[] { "C:\\Program Files\\App\\app.exe", "C:\\Some Path\\config.txt", "/option" })]
        [InlineData("\"C:\\Quoted Path\\app.exe\" D:\\Unquoted Path\\data.txt /flag",
                   new[] { "C:\\Quoted Path\\app.exe", "D:\\Unquoted Path\\data.txt", "/flag" })]
        [InlineData("C:\\Program Files\\Autodesk\\DWG TrueView 2021 - English\\Setup\\en-us\\Setup\\Setup.exe /P",
                   new[] { "C:\\Program Files\\Autodesk\\DWG TrueView 2021 - English\\Setup\\en-us\\Setup\\Setup.exe", "/P" })]
        public void CommandLineToArgumentList_MixedQuotedUnquotedPaths_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that strict parsing does not apply unquoted path detection heuristics.
        /// </summary>
        [Fact]
        public void CommandLineToArgumentList_UnquotedPathWithStandaloneHyphen_UsesEnhancedParsingOnly()
        {
            // Arrange
            const string commandLine = "C:\\Program Files\\Autodesk\\DWG TrueView 2021 - English\\Setup\\en-us\\Setup\\Setup.exe /P";

            // Act
            IReadOnlyList<string> compatibleResult = CommandLineUtilities.CommandLineToArgumentList(commandLine);
            IReadOnlyList<string> strictResult = CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true);

            // Assert
            Assert.Equal(["C:\\Program Files\\Autodesk\\DWG TrueView 2021 - English\\Setup\\en-us\\Setup\\Setup.exe", "/P"], compatibleResult);
            Assert.Equal(["C:\\Program", "Files\\Autodesk\\DWG", "TrueView", "2021", "-", "English\\Setup\\en-us\\Setup\\Setup.exe", "/P"], strictResult);
        }

        /// <summary>
        /// Tests edge cases for path detection.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("C: /flag", new[] { "C:", "/flag" })] // Just a drive letter, not a path
        [InlineData("C:\\ /flag", new[] { "C:\\", "/flag" })] // Root directory
        [InlineData("C:\\file.exe", new[] { "C:\\file.exe" })] // Single file, no spaces
        [InlineData("C:\\path\\to\\file /arg", new[] { "C:\\path\\to\\file", "/arg" })] // Path without extension
        public void CommandLineToArgumentList_PathDetectionEdgeCases_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that non-path arguments starting with letters are not mistaken for paths.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("program argument1 argument2", new[] { "program", "argument1", "argument2" })]
        [InlineData("command option=value key=data", new[] { "command", "option=value", "key=data" })]
        [InlineData("app /flag parameter", new[] { "app", "/flag", "parameter" })]
        public void CommandLineToArgumentList_NonPathArguments_NotDetectedAsPaths(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests UNC paths with path detection.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\\\\server\\share\\folder with spaces\\app.exe /option",
                   new[] { "\\\\server\\share\\folder with spaces\\app.exe", "/option" })]
        [InlineData("\\\\file-server\\shared folder\\setup files\\installer.msi /quiet",
                   new[] { "\\\\file-server\\shared folder\\setup files\\installer.msi", "/quiet" })]
        [InlineData("\\\\domain.local\\software distribution\\My Application Suite\\setup.exe TARGETDIR=\"C:\\Program Files\"",
                   new[] { "\\\\domain.local\\software distribution\\My Application Suite\\setup.exe", "TARGETDIR=\"C:\\Program Files\"" })]
        public void CommandLineToArgumentList_UncPathDetection_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests various executable extensions are properly detected as path endpoints.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("C:\\My App\\program.exe /flag", new[] { "C:\\My App\\program.exe", "/flag" })]
        [InlineData("D:\\Setup Files\\installer.msi /quiet", new[] { "D:\\Setup Files\\installer.msi", "/quiet" })]
        [InlineData("E:\\Scripts\\batch file.bat parameter", new[] { "E:\\Scripts\\batch file.bat", "parameter" })]
        [InlineData("F:\\Tools\\command.cmd /option", new[] { "F:\\Tools\\command.cmd", "/option" })]
        [InlineData("G:\\Legacy\\old program.com /legacy", new[] { "G:\\Legacy\\old program.com", "/legacy" })]
        [InlineData("H:\\Screen\\saver.scr /configure", new[] { "H:\\Screen\\saver.scr", "/configure" })]
        public void CommandLineToArgumentList_ExecutableExtensions_DetectedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Verifies that strict parsing splits a command line as Windows does, leaving an unquoted path with spaces in pieces.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The arguments Windows reads from it.</param>
        [Theory]
        [InlineData("program arg1 arg2", new[] { "program", "arg1", "arg2" })]
        [InlineData("\"program with spaces\" \"arg with spaces\"", new[] { "program with spaces", "arg with spaces" })]
        [InlineData("program \"arg\\\"with\\\"quotes\"", new[] { "program", "arg\"with\"quotes" })]
        [InlineData("C:\\Program Files\\App\\app.exe /flag", new[] { "C:\\Program", "Files\\App\\app.exe", "/flag" })]
        public void CommandLineToArgumentList_Strict_SplitsWithoutDetectingPaths(string commandLine, string[] expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Verifies that an empty or white-space command line is refused.
        /// </summary>
        /// <param name="commandLine">The blank command line.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void CommandLineToArgumentList_RefusesABlankCommandLine(string commandLine)
        {
            ArgumentException failure = Assert.Throws<ArgumentException>(() => CommandLineUtilities.CommandLineToArgumentList(commandLine));
            Assert.Equal("commandLine", failure.ParamName);
        }

        /// <summary>
        /// Verifies that an empty argument list is refused.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_RefusesAnEmptyList()
        {
            ArgumentOutOfRangeException failure = Assert.Throws<ArgumentOutOfRangeException>(static () => CommandLineUtilities.ArgumentListToCommandLine([]));
            Assert.Equal("argv", failure.ParamName);
        }

        /// <summary>
        /// Verifies that an argument of white space alone, or one that is just a pair of quotes, is refused.
        /// </summary>
        /// <param name="argument">The refused argument.</param>
        [Theory]
        [InlineData("   ")]
        [InlineData("\"\"")]
        public void ArgumentListToCommandLine_RefusesABlankOrQuotedEmptyArgument(string argument)
        {
            ArgumentException failure = Assert.Throws<ArgumentException>(() => CommandLineUtilities.ArgumentListToCommandLine(["first", argument]));
            Assert.Equal("argv", failure.ParamName);
        }

        /// <summary>
        /// Tests real-world installer command lines that commonly have unquoted paths.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("C:\\ProgramData\\Package Cache\\{guid}\\Microsoft Visual C++ 2019 Redistributable\\vc_redist.x64.exe /install /quiet /norestart",
                   new[] { "C:\\ProgramData\\Package Cache\\{guid}\\Microsoft Visual C++ 2019 Redistributable\\vc_redist.x64.exe", "/install", "/quiet", "/norestart" })]
        [InlineData("D:\\Software Distribution\\Adobe Products\\Adobe Acrobat DC\\setup.exe /sAll /rs /msi EULA_ACCEPT=YES",
                   new[] { "D:\\Software Distribution\\Adobe Products\\Adobe Acrobat DC\\setup.exe", "/sAll", "/rs", "/msi", "EULA_ACCEPT=YES" })]
        [InlineData("\\\\deployment-server\\software\\Microsoft Office 365\\Office 2019\\setup.exe /configure configuration.xml",
                   new[] { "\\\\deployment-server\\software\\Microsoft Office 365\\Office 2019\\setup.exe", "/configure", "configuration.xml" })]
        public void CommandLineToArgumentList_RealWorldInstallerScenarios_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests POSIX path conversion in quoted arguments.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"/C/Program Files/Sublime Text/plugin_host-3.3.exe\" 9112 \"/C/Program Files/Sublime Text/sublime_text.exe\" \\\\.\\pipe\\crashpad_9112_SGAHEOQJOQPLOLLL \"/C/Users/mjr40/AppData/Roaming/Sublime Text\" \"/C/Users/mjr40/AppData/Local/Sublime Text\" \"/C/Program Files/Sublime Text/Packages\"",
                   new[] { "C:\\Program Files\\Sublime Text\\plugin_host-3.3.exe", "9112", "C:\\Program Files\\Sublime Text\\sublime_text.exe", "\\\\.\\pipe\\crashpad_9112_SGAHEOQJOQPLOLLL", "C:\\Users\\mjr40\\AppData\\Roaming\\Sublime Text", "C:\\Users\\mjr40\\AppData\\Local\\Sublime Text", "C:\\Program Files\\Sublime Text\\Packages" })]
        [InlineData("\"/C/Windows/System32/notepad.exe\"", new[] { "C:\\Windows\\System32\\notepad.exe" })]
        [InlineData("/C/Program Files/App/app.exe /flag", new[] { "C:\\Program Files\\App\\app.exe", "/flag" })]
        [InlineData("program \"/C/Users/test/file.txt\" /option", new[] { "program", "C:\\Users\\test\\file.txt", "/option" })]
        [InlineData("key=\"/C/Program Files/Value\"", new[] { "key=\"C:\\Program Files\\Value\"" })]
        public void CommandLineToArgumentList_PosixPathConversion_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests POSIX path conversion with strict parsing (should not convert).
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"/C/Program Files/App/app.exe\"", new[] { "/C/Program Files/App/app.exe" })]
        [InlineData("/C/Windows/notepad.exe", new[] { "/C/Windows/notepad.exe" })]
        public void CommandLineToArgumentList_PosixPathConversion_StrictModeNoConversion(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that non-POSIX paths starting with slash are not converted.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("/flag", new[] { "/flag" })]
        [InlineData("/option=value", new[] { "/option=value" })]
        [InlineData("/12/path", new[] { "/12/path" })] // Not a drive letter
        [InlineData("/C", new[] { "/C" })] // Too short
        public void CommandLineToArgumentList_NonPosixPaths_NotConverted(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that quoted key=value arguments (where the entire argument is wrapped in quotes)
        /// are parsed correctly without double-quoting. This is a regression test for Chrome-style
        /// command lines where arguments like "--user-data-dir=C:\path with spaces" are quoted
        /// as a whole.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"--user-data-dir=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data\"",
                   new[] { "--user-data-dir=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data" })]
        [InlineData("\"--database=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data\\Crashpad\"",
                   new[] { "--database=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data\\Crashpad" })]
        [InlineData("\"--key=value with spaces\"",
                   new[] { "--key=value with spaces" })]
        [InlineData("\"-D=C:\\Program Files\\App\"",
                   new[] { "-D=C:\\Program Files\\App" })]
        [InlineData("\"/D=C:\\Program Files\\App\"",
                   new[] { "/D=C:\\Program Files\\App" })]
        public void CommandLineToArgumentList_QuotedKeyValueArguments_ParsedWithoutDoubleQuoting(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests Chrome-style command lines with multiple quoted key=value arguments.
        /// This is a real-world regression test based on actual Chrome crashpad handler command lines.
        /// </summary>
        [Fact]
        public void CommandLineToArgumentList_ChromeStyleCommandLine_ParsedCorrectly()
        {
            // Arrange - Real Chrome crashpad handler command line
            const string commandLine = "\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\" " +
                "--type=crashpad-handler " +
                "\"--user-data-dir=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data\" " +
                "/prefetch:4 " +
                "--monitor-self-annotation=ptype=crashpad-handler " +
                "\"--database=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data\\Crashpad\" " +
                "--url=https://clients2.google.com/cr/report " +
                "--annotation=channel= " +
                "--annotation=plat=Win64 " +
                "--annotation=prod=Chrome " +
                "--annotation=ver=143.0.7499.42 " +
                "--initial-client-data=0x124,0x128,0x12c,0x100,0x130,0x7ff8afed59e8,0x7ff8afed59f4,0x7ff8afed5a00";

            string[] expected =
            [
                "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
                "--type=crashpad-handler",
                "--user-data-dir=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data",
                "/prefetch:4",
                "--monitor-self-annotation=ptype=crashpad-handler",
                "--database=C:\\Users\\test\\AppData\\Local\\Google\\Chrome\\User Data\\Crashpad",
                "--url=https://clients2.google.com/cr/report",
                "--annotation=channel=",
                "--annotation=plat=Win64",
                "--annotation=prod=Chrome",
                "--annotation=ver=143.0.7499.42",
                "--initial-client-data=0x124,0x128,0x12c,0x100,0x130,0x7ff8afed59e8,0x7ff8afed59f4,0x7ff8afed5a00",
            ];

            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that unquoted key=value arguments with quoted values are still parsed correctly.
        /// This ensures the fix for quoted whole arguments doesn't break the existing key="value" handling.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("--key=\"value with spaces\"",
                   new[] { "--key=\"value with spaces\"" })]
        [InlineData("/D=\"C:\\Program Files\\App\"",
                   new[] { "/D=\"C:\\Program Files\\App\"" })]
        [InlineData("TARGETDIR=\"C:\\Program Files\\My App\"",
                   new[] { "TARGETDIR=\"C:\\Program Files\\My App\"" })]
        [InlineData("program.exe --config=\"C:\\My Config\\file.json\"",
                   new[] { "program.exe", "--config=\"C:\\My Config\\file.json\"" })]
        public void CommandLineToArgumentList_UnquotedKeyWithQuotedValue_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that NSIS-style /D= parameter is preserved without quotes when parsing.
        /// NSIS explicitly requires: "It must be the last parameter used in the command line and must not
        /// contain any quotes, even if the path contains spaces."
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("/D=C:\\Program Files\\NSIS",
                   new[] { "/D=C:\\Program Files\\NSIS" })]
        [InlineData("setup.exe /S /D=C:\\Program Files\\My App",
                   new[] { "setup.exe", "/S", "/D=C:\\Program Files\\My App" })]
        [InlineData("uninstaller.exe /S _?=C:\\Program Files\\NSIS",
                   new[] { "uninstaller.exe", "/S", "_?=C:\\Program Files\\NSIS" })]
        public void CommandLineToArgumentList_NsisStyleParameter_PreservesUnquotedFormat(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that NSIS-style /D= parameter is preserved without quotes when converting back to command line.
        /// NSIS explicitly requires: "It must be the last parameter used in the command line and must not
        /// contain any quotes, even if the path contains spaces."
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from converting the arguments.</param>
        [Theory]
        [InlineData(new[] { "C:\\Windows\\notepad.exe", "/D=C:\\Program Files\\NSIS" },
                   "C:\\Windows\\notepad.exe /D=C:\\Program Files\\NSIS")]
        [InlineData(new[] { "setup.exe", "/S", "/D=C:\\Program Files\\My App" },
                   "setup.exe /S /D=C:\\Program Files\\My App")]
        [InlineData(new[] { "setup.exe", "/S", "/d=C:\\Program Files\\My App" },
                   "setup.exe /S /d=C:\\Program Files\\My App")]
        [InlineData(new[] { "setup.exe", "/S", "-D=C:\\Program Files\\My App" },
                   "setup.exe /S -D=C:\\Program Files\\My App")]
        [InlineData(new[] { "setup.exe", "/D=\\\\server\\share\\My App" },
                   "setup.exe /D=\\\\server\\share\\My App")]
        [InlineData(new[] { "uninstaller.exe", "/S", "_?=C:\\Program Files\\NSIS" },
                   "uninstaller.exe /S _?=C:\\Program Files\\NSIS")]
        public void ArgumentListToCommandLine_NsisStyleKeyValue_PreservesUnquotedFormat(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that key=value arguments whose value contains whitespace are quoted in their entirety.
        /// The NSIS /D= and _?= exception only applies to NSIS's own documented parameters, so every other key=value
        /// pair must be quoted, otherwise the receiving process splits the value across multiple arguments.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from converting the arguments.</param>
        [Theory]
        [InlineData(new[] { "installer.exe", "TARGETDIR=C:\\Program Files\\App" },
                   "installer.exe \"TARGETDIR=C:\\Program Files\\App\"")]
        [InlineData(new[] { "msiexec.exe", "TRANSFORMS=C:\\My Transforms\\a.mst" },
                   "msiexec.exe \"TRANSFORMS=C:\\My Transforms\\a.mst\"")]
        [InlineData(new[] { "-uninstWinFsp=C:\\Program Files (x86)\\Bitvise SSH Client\\BvWinFsp\\BvWinFspMgr.exe" },
                   "\"-uninstWinFsp=C:\\Program Files (x86)\\Bitvise SSH Client\\BvWinFsp\\BvWinFspMgr.exe\"")]
        [InlineData(new[] { "--config=C:\\My Config\\file.json" },
                   "\"--config=C:\\My Config\\file.json\"")]
        [InlineData(new[] { "key=value with spaces" },
                   "\"key=value with spaces\"")]
        [InlineData(new[] { "my key=value" },
                   "\"my key=value\"")]
        [InlineData(new[] { "/DP=C:\\Program Files\\App" },
                   "\"/DP=C:\\Program Files\\App\"")]
        [InlineData(new[] { "/D=Program Files\\App" },
                   "\"/D=Program Files\\App\"")]
        [InlineData(new[] { "_?=Program Files\\App" },
                   "\"_?=Program Files\\App\"")]
        [InlineData(new[] { "_X=C:\\Program Files\\App" },
                   "\"_X=C:\\Program Files\\App\"")]
        public void ArgumentListToCommandLine_KeyValueWithWhitespace_QuotesEntireArgument(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that key=value arguments that don't require quoting are emitted verbatim.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from converting the arguments.</param>
        [Theory]
        [InlineData(new[] { "installer.exe", "TARGETDIR=C:\\Apps\\App" },
                   "installer.exe TARGETDIR=C:\\Apps\\App")]
        [InlineData(new[] { "-delRegKey=HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BvWinFsp" },
                   "-delRegKey=HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BvWinFsp")]
        [InlineData(new[] { "ALLUSERS=1", "REBOOT=ReallySuppress" },
                   "ALLUSERS=1 REBOOT=ReallySuppress")]
        [InlineData(new[] { "TARGETDIR=C:\\Program_Files\\App" },
                   "TARGETDIR=C:\\Program_Files\\App")]
        public void ArgumentListToCommandLine_KeyValueWithoutWhitespace_PreservesUnquotedFormat(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that flag+path arguments (like 7-Zip's -sfx_o parameter) are escaped correctly.
        /// When a flag has a path attached without a space, only the path portion should be quoted.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from converting the arguments.</param>
        [Theory]
        [InlineData(new[] { "-sfx_oC:\\Program Files\\Output" }, "-sfx_o\"C:\\Program Files\\Output\"")]
        [InlineData(new[] { "-sfx_oC:\\My Path\\file.exe" }, "-sfx_o\"C:\\My Path\\file.exe\"")]
        [InlineData(new[] { "/DC:\\Program Files\\App" }, "/D\"C:\\Program Files\\App\"")]
        [InlineData(new[] { "-output\\\\server\\shared folder\\file.txt" }, "-output\"\\\\server\\shared folder\\file.txt\"")]
        [InlineData(new[] { "--pathC:\\Simple\\Path" }, "--pathC:\\Simple\\Path")] // No spaces, no quoting needed
        [InlineData(new[] { "-oC:\\NoSpaces\\file.exe" }, "-oC:\\NoSpaces\\file.exe")] // No spaces, no quoting needed
        public void ArgumentListToCommandLine_FlagWithAttachedPath_EscapesOnlyPathPortion(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that flag+path arguments that are already quoted are returned unchanged.
        /// This handles the case where the caller passes an argument like -sfx_o"C:\Path\To\Output"
        /// with embedded quotes that should be preserved as-is.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from converting the arguments.</param>
        [Theory]
        [InlineData(new[] { "-sfx_o\"C:\\Path\\To\\Output\"" }, "-sfx_o\"C:\\Path\\To\\Output\"")]
        [InlineData(new[] { "/D\"C:\\Program Files\\App\"" }, "/D\"C:\\Program Files\\App\"")]
        [InlineData(new[] { "-output\"\\\\server\\share\\folder\"" }, "-output\"\\\\server\\share\\folder\"")]
        [InlineData(new[] { "--path\"C:\\Already Quoted\\Path\"" }, "--path\"C:\\Already Quoted\\Path\"")]
        public void ArgumentListToCommandLine_FlagWithAlreadyQuotedPath_PreservesQuotes(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests round-trip parsing for flag+path arguments to ensure they are preserved correctly.
        /// This is critical for tools like 7-Zip that require -sfx_o"path" format.
        /// In compatible mode, the quotes are preserved as part of the argument.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("-sfx_o\"C:\\Program Files\\Output\"", new[] { "-sfx_o\"C:\\Program Files\\Output\"" })]
        [InlineData("-sfx_o\"C:\\My Path\\file.exe\"", new[] { "-sfx_o\"C:\\My Path\\file.exe\"" })]
        [InlineData("/D\"C:\\Program Files\\App\"", new[] { "/D\"C:\\Program Files\\App\"" })]
        [InlineData("-output\"\\\\server\\share\\folder\"", new[] { "-output\"\\\\server\\share\\folder\"" })]
        public void CommandLineToArgumentList_FlagWithQuotedPath_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests full round-trip for 7-Zip style flag+path arguments.
        /// Parses the command line, converts back, and verifies the format is correct.
        /// In compatible mode, quotes are preserved as part of the argument.
        /// </summary>
        [Fact]
        public void FlagWithAttachedPath_RoundTrip_PreservesFormat()
        {
            // Arrange - Original command line with 7-Zip style flag+path
            const string original = "-sfx_o\"C:\\Program Files\\Adobe Acrobat Reader install\"";

            // Act - Parse to arguments
            IReadOnlyList<string> parsed = CommandLineUtilities.CommandLineToArgumentList(original);

            // Assert - Should parse to single argument with quotes preserved
            _ = Assert.Single(parsed);
            Assert.Equal("-sfx_o\"C:\\Program Files\\Adobe Acrobat Reader install\"", parsed[0]);

            // Act - Convert back to command line
            string recreated = CommandLineUtilities.ArgumentListToCommandLine(parsed);

            // Assert - Should be identical to original (quotes already present, preserved as-is)
            Assert.Equal(original, recreated);

            // Act - Parse again to verify round-trip
            IReadOnlyList<string> reparsed = CommandLineUtilities.CommandLineToArgumentList(recreated);

            // Assert - Should match original parsed arguments
            Assert.Equal(parsed, reparsed);
        }

        /// <summary>
        /// Tests that regular arguments starting with - or / are not incorrectly treated as flag+path.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from converting the arguments.</param>
        [Theory]
        [InlineData(new[] { "-flag" }, "-flag")]
        [InlineData(new[] { "/option" }, "/option")]
        [InlineData(new[] { "-flag", "value" }, "-flag value")]
        [InlineData(new[] { "--long-flag=value" }, "--long-flag=value")]
        [InlineData(new[] { "-D=value" }, "-D=value")]
        public void ArgumentListToCommandLine_RegularFlags_NotTreatedAsFlagWithPath(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that PowerShell-style flag:value arguments quote only the value portion when needed.
        /// </summary>
        /// <param name="args">The array of arguments to convert to a command line string.</param>
        /// <param name="expected">The expected command line string resulting from converting the arguments.</param>
        [Theory]
        [InlineData(new[] { "-Key1:this is my string", "-Key2:System.Collections.Hashtable" },
                   "-Key1:\"this is my string\" -Key2:System.Collections.Hashtable")]
        [InlineData(new[] { "-Path:C:\\Program Files\\App" },
                   "-Path:\"C:\\Program Files\\App\"")]
        [InlineData(new[] { "-Key:value" }, "-Key:value")]
        [InlineData(new[] { "-Key:a\"b" }, "-Key:\"a\\\"b\"")]
        public void ArgumentListToCommandLine_PowerShellStyleFlagValues_EscapesOnlyValuePortion(IReadOnlyList<string> args, string expected)
        {
            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Verifies that Windows reads a flag:value argument holding quotes back as it was given.
        /// </summary>
        /// <param name="argument">The argument to write out and read back.</param>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows can't parse the command line.</exception>
        [Theory]
        [InlineData("/msg:say \"hi\" now")]
        [InlineData("Message:say \"hi\" now")]
        [InlineData("-k:a b\\\"c")]
        [InlineData("-k:a \"\"b")]
        [InlineData("-Key:a\"b")]
        public void ArgumentListToCommandLine_PowerShellStyleFlagValues_SurviveWindowsParsing(string argument)
        {
            [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern nint CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern nint LocalFree(nint hMem);

            // Arrange: a program name before the argument
            string commandLine = "program.exe " + CommandLineUtilities.ArgumentListToCommandLine([argument, "next"]);
            string[] expected = ["program.exe", argument, "next"];

            // Act
            nint argv = CommandLineToArgvW(commandLine, out int count);
            if (argv is 0)
            {
                throw new System.ComponentModel.Win32Exception();
            }
            string[] parsed;
            try
            {
                parsed = [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? string.Empty)];
            }
            finally
            {
                _ = LocalFree(argv);
            }

            // Assert
            Assert.Equal(expected, parsed);
        }

        /// <summary>
        /// Tests round-trip conversion for PowerShell-style flag:value arguments.
        /// </summary>
        [Fact]
        public void PowerShellStyleFlagValues_RoundTrip_PreservesArguments()
        {
            // Arrange
            string[] originalArgs = ["-Key1:this is my string", "-Key2:System.Collections.Hashtable"];

            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(originalArgs);
            IReadOnlyList<string> roundTripArgs = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal("-Key1:\"this is my string\" -Key2:System.Collections.Hashtable", commandLine);
            Assert.Equal(originalArgs, roundTripArgs);
        }

        /// <summary>
        /// Tests parsing for PowerShell-style hashtable arguments where a key contains spaces remains token-based.
        /// </summary>
        [Fact]
        public void CommandLineToArgumentList_PowerShellHashtableKeyWithSpaces_PreservesTokenizedArguments()
        {
            // Arrange
            const string commandLine = "-Key Five:5 -Key1:\"this is my string\" -Key2:System.Collections.Hashtable";
            string[] expectedArgs = ["-Key", "Five:5", "-Key1:this is my string", "-Key2:System.Collections.Hashtable"];

            // Act
            IReadOnlyList<string> args = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expectedArgs, args);
        }

        /// <summary>
        /// Tests parsing for PowerShell-style hashtable arguments where quoted values contain embedded quotes.
        /// </summary>
        [Fact]
        public void CommandLineToArgumentList_PowerShellHashtableValuesWithEmbeddedQuotes_PreservesInnerQuotes()
        {
            // Arrange
            const string commandLine = "-Key Five:\"This is also \"my\" string\" -Key1:\"this is \"my\" string\" -Key2:System.Collections.Hashtable";
            string[] expectedArgs = ["-Key", "Five:This is also \"my\" string", "-Key1:this is \"my\" string", "-Key2:System.Collections.Hashtable"];

            // Act
            IReadOnlyList<string> args = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expectedArgs, args);
        }

        /// <summary>
        /// Verifies that a name:"value" ends at its closing quote when a plain argument follows it.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("\"C:\\Program Files\\App\\uninst.exe\" /LOG:\"C:\\Logs\\uninst.log\" remove /S",
                   new[] { "C:\\Program Files\\App\\uninst.exe", "/LOG:C:\\Logs\\uninst.log", "remove", "/S" })]
        [InlineData("xcopy /EXCLUDE:\"C:\\Lists\\skip.txt\" source target",
                   new[] { "xcopy", "/EXCLUDE:C:\\Lists\\skip.txt", "source", "target" })]
        public void CommandLineToArgumentList_EndsAColonQuotedValueBeforeAPlainArgument(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests command-line creation from tokenized PowerShell-style hashtable arguments where a key contains spaces.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_PowerShellHashtableKeyWithSpaces_PreservesCommandLine()
        {
            // Arrange
            string[] args = ["-Key", "Five:5", "-Key1:this is my string", "-Key2:System.Collections.Hashtable"];

            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal("-Key Five:5 -Key1:\"this is my string\" -Key2:System.Collections.Hashtable", commandLine);
        }

        /// <summary>
        /// Tests command-line creation from tokenized PowerShell-style hashtable arguments where a spaced key has a value that requires quoting.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_PowerShellHashtableKeyWithSpacesAndQuotedValue_QuotesValuePortion()
        {
            // Arrange
            string[] args = ["-Key", "Five:This is also \"my\" string", "-Key1:this is \"my\" string", "-Key2:System.Collections.Hashtable"];

            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(args);

            // Assert
            Assert.Equal("-Key Five:\"This is also \\\"my\\\" string\" -Key1:\"this is \\\"my\\\" string\" -Key2:System.Collections.Hashtable", commandLine);
        }

        /// <summary>
        /// Tests exact command-line round-trip for PowerShell-style hashtable arguments where quoted values contain embedded quotes.
        /// </summary>
        [Fact]
        public void PowerShellHashtableValuesWithEmbeddedQuotes_RoundTrip_PreservesCommandLine()
        {
            // Arrange
            const string originalCommandLine = "-Key Five:\"This is also \\\"my\\\" string\" -Key1:\"this is \\\"my\\\" string\" -Key2:System.Collections.Hashtable";

            // Act
            IReadOnlyList<string> args = CommandLineUtilities.CommandLineToArgumentList(originalCommandLine);
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(args);
            IReadOnlyList<string> roundTripArgs = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(originalCommandLine, commandLine);
            Assert.Equal(args, roundTripArgs);
        }

        /// <summary>
        /// Tests round-trip conversion for PowerShell-style hashtable arguments where a key contains spaces.
        /// </summary>
        [Fact]
        public void PowerShellHashtableKeyWithSpaces_RoundTrip_PreservesCommandLine()
        {
            // Arrange
            const string originalCommandLine = "-Key Five:5 -Key1:\"this is my string\" -Key2:System.Collections.Hashtable";

            // Act
            IReadOnlyList<string> args = CommandLineUtilities.CommandLineToArgumentList(originalCommandLine);
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(args);
            IReadOnlyList<string> roundTripArgs = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(originalCommandLine, commandLine);
            Assert.Equal(args, roundTripArgs);
        }

        /// <summary>
        /// Tests real-world 7-Zip command line scenario with multiple arguments.
        /// </summary>
        [Fact]
        public void ArgumentListToCommandLine_SevenZipScenario_EscapedCorrectly()
        {
            // Arrange - Test the specific flag+path argument
            const string sfxArg = "-sfx_oC:\\Program Files\\My App\\";
            string[] testArgs = [sfxArg];

            // Act
            string result = CommandLineUtilities.ArgumentListToCommandLine(testArgs);

            // Assert - The path portion should be quoted, not the entire argument
            Assert.Equal("-sfx_o\"C:\\Program Files\\My App\\\\\"", result);
        }

        /// <summary>
        /// Tests InstallShield-style /v"..." arguments where the quoted portion contains MSI properties.
        /// Issue 1: Simple properties without embedded flags.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("/s /v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO\"",
                   new[] { "/s", "/v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO\"" })]
        [InlineData("/s /v\"ALLUSERS=1\"",
                   new[] { "/s", "/v\"ALLUSERS=1\"" })]
        [InlineData("/v\"PROPERTY=VALUE ANOTHER=DATA\"",
                   new[] { "/v\"PROPERTY=VALUE ANOTHER=DATA\"" })]
        [InlineData("-v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO\"",
                   new[] { "-v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO\"" })]
        public void CommandLineToArgumentList_InstallShieldSimpleProperties_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests InstallShield-style /v"..." arguments where the quoted portion contains msiexec switches.
        /// Issue 2: Properties with embedded msiexec flags like /qb.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("/s /v\"ALLUSERS=1 /qb\"",
                   new[] { "/s", "/v\"ALLUSERS=1 /qb\"" })]
        [InlineData("/s /v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO /qb\"",
                   new[] { "/s", "/v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO /qb\"" })]
        [InlineData("/s /v\"/qn ALLUSERS=1\"",
                   new[] { "/s", "/v\"/qn ALLUSERS=1\"" })]
        [InlineData("/v\"PROPERTY=VALUE /quiet /norestart\"",
                   new[] { "/v\"PROPERTY=VALUE /quiet /norestart\"" })]
        public void CommandLineToArgumentList_InstallShieldWithMsiExecFlags_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests InstallShield-style /v"..." arguments with nested quotes for paths.
        /// Issue 3: Properties with embedded quoted paths like /log "C:\path\file.log".
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("/s /v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO /qn /log \"\"C:\\Windows\\Logs\\logfile.log\"\"\"",
                   new[] { "/s", "/v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO /qn /log \"\"C:\\Windows\\Logs\\logfile.log\"\"\"" })]
        [InlineData("/s /v\"ALLUSERS=1 /log \"\"C:\\Logs\\install.log\"\"\"",
                   new[] { "/s", "/v\"ALLUSERS=1 /log \"\"C:\\Logs\\install.log\"\"\"" })]
        public void CommandLineToArgumentList_InstallShieldWithNestedQuotedPaths_EscapedQuotes_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests InstallShield-style /v"..." arguments with nested quotes using space-before-quote pattern.
        /// This pattern: /v"PROP=1 /log "C:\path"" where there's a space before the inner quote.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("/s /v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO /qn /log \"C:\\Windows\\Logs\\logfile.log\"\"",
                   new[] { "/s", "/v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO /qn /log \"C:\\Windows\\Logs\\logfile.log\"\"" })]
        [InlineData("/s /v\"ALLUSERS=1 /log \"C:\\Logs\\install.log\"\"",
                   new[] { "/s", "/v\"ALLUSERS=1 /log \"C:\\Logs\\install.log\"\"" })]
        public void CommandLineToArgumentList_InstallShieldWithNestedQuotedPaths_SpacePattern_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that InstallShield-style arguments rebuild the command line they came from.
        /// </summary>
        /// <param name="originalCommandLine">The original command line string to parse and recreate.</param>
        [Theory]
        [InlineData("/s /v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO\"")]
        [InlineData("/s /v\"ALLUSERS=1 /qb\"")]
        [InlineData("/s /v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO /qn /log \"C:\\Windows\\Logs\\logfile.log\"\"")]
        public void InstallShieldArguments_RoundTrip_PreservesFormat(string originalCommandLine)
        {
            // Act - Parse to arguments
            IReadOnlyList<string> parsed = CommandLineUtilities.CommandLineToArgumentList(originalCommandLine);

            // Act - Convert back to command line
            string recreated = CommandLineUtilities.ArgumentListToCommandLine(parsed);

            // Act - Parse again
            IReadOnlyList<string> reparsed = CommandLineUtilities.CommandLineToArgumentList(recreated);

            // Assert - Should round-trip correctly, text and all
            Assert.Equal(parsed, reparsed);
            Assert.Equal(originalCommandLine, recreated);
        }

        /// <summary>
        /// Tests real-world InstallShield command lines.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("setup.exe /s /v\"ALLUSERS=1 INSTALLDIR=C:\\Program Files\\MyApp /qn\"",
                   new[] { "setup.exe", "/s", "/v\"ALLUSERS=1 INSTALLDIR=C:\\Program Files\\MyApp /qn\"" })]
        [InlineData("C:\\Temp\\Setup\\setup.exe /s /v\"/qn REBOOT=ReallySuppress\"",
                   new[] { "C:\\Temp\\Setup\\setup.exe", "/s", "/v\"/qn REBOOT=ReallySuppress\"" })]
        [InlineData("setup.exe /s /f1\"C:\\setup.iss\" /f2\"C:\\setup.log\" /v\"ALLUSERS=1\"",
                   new[] { "setup.exe", "/s", "/f1\"C:\\setup.iss\"", "/f2\"C:\\setup.log\"", "/v\"ALLUSERS=1\"" })]
        public void CommandLineToArgumentList_RealWorldInstallShieldScenarios_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests that regular arguments are not incorrectly matched as InstallShield patterns.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="expected">The expected list of arguments resulting from parsing the command line.</param>
        [Theory]
        [InlineData("/flag \"value with spaces\"", new[] { "/flag", "value with spaces" })]
        [InlineData("-option \"argument\"", new[] { "-option", "argument" })]
        [InlineData("/s /silent", new[] { "/s", "/silent" })]
        public void CommandLineToArgumentList_RegularFlagsNotMatchedAsInstallShield_ParsedCorrectly(string commandLine, IReadOnlyList<string> expected)
        {
            // Act
            IReadOnlyList<string> result = CommandLineUtilities.CommandLineToArgumentList(commandLine);

            // Assert
            Assert.Equal(expected, result);
        }

        /// <summary>
        /// Tests the real-world UninstallParam value of Bitvise SSH Client, where each argument is a key=value
        /// pair that has been quoted in its entirety by the vendor. The first value contains spaces, so its
        /// quoting must survive the trip back out to a command line string.
        /// </summary>
        [Fact]
        public void BitviseUninstallParam_RoundTrip_PreservesQuotingOfValuesWithSpaces()
        {
            // Arrange - HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\BvSshClient.
            const string commandLine = " \"-uninstWinFsp=C:\\Program Files (x86)\\Bitvise SSH Client\\BvWinFsp\\BvWinFspMgr.exe\" \"-delRegKey=HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BvWinFsp\"";
            string[] expectedArgs =
            [
                "-uninstWinFsp=C:\\Program Files (x86)\\Bitvise SSH Client\\BvWinFsp\\BvWinFspMgr.exe",
                "-delRegKey=HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BvWinFsp",
            ];
            const string expectedCommandLine = "\"-uninstWinFsp=C:\\Program Files (x86)\\Bitvise SSH Client\\BvWinFsp\\BvWinFspMgr.exe\" -delRegKey=HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BvWinFsp";

            // Act
            IReadOnlyList<string> parsedArgs = CommandLineUtilities.CommandLineToArgumentList(commandLine);
            string recreatedCommandLine = CommandLineUtilities.ArgumentListToCommandLine(parsedArgs);
            IReadOnlyList<string> reparsedArgs = CommandLineUtilities.CommandLineToArgumentList(recreatedCommandLine);

            // Assert - the value with spaces stays quoted, and the argument list survives the round trip.
            Assert.Equal(expectedArgs, parsedArgs);
            Assert.Equal(expectedCommandLine, recreatedCommandLine);
            Assert.Equal(parsedArgs, reparsedArgs);
        }

        /// <summary>
        /// Tests that the Bitvise SSH Client UninstallParam value round-trips identically under strict rules,
        /// which is what the receiving process itself uses to parse the command line it's given.
        /// </summary>
        [Fact]
        public void BitviseUninstallParam_StrictRoundTrip_PreservesArguments()
        {
            // Arrange
            string[] args =
            [
                "-uninstWinFsp=C:\\Program Files (x86)\\Bitvise SSH Client\\BvWinFsp\\BvWinFspMgr.exe",
                "-delRegKey=HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BvWinFsp",
            ];

            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(args);
            IReadOnlyList<string> strictArgs = CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true);

            // Assert
            Assert.Equal(args, strictArgs);
        }

        /// <summary>
        /// Verifies that one element of an argument list stays one argument on the child's command line.
        /// </summary>
        /// <remarks>
        /// An already-quoted value is written out as it stands, which is what lets an installer property
        /// carrying spaces or doubled quotes reach the child in the form it expects. Whether something is
        /// already quoted used to be decided by its first and last character, and a value that merely begins
        /// and ends with a quote can be several arguments in the middle: the element below carries a switch
        /// and a second property that the child would have seen as its own, which is the whole of what
        /// passing an array rather than a string is for.
        /// <para>
        /// How many arguments come back is what is asserted rather than what they say. Several of these go
        /// through paths that consume the caller's own quotes on the way, the quoting being the caller's way
        /// of saying where the value ends rather than part of the value, so the text on the far side is not
        /// always the text that went in. Staying one argument is the part that matters here.
        /// </para>
        /// </remarks>
        /// <param name="argument">The argument that has to survive as one.</param>
        [Theory]
        [InlineData("TRANSFORMS=\"a.mst\" /qn EXTRA=\"b\"")]
        [InlineData("PROPERTY=\"value\" ANOTHER=\"value\"")]
        [InlineData("-Key:\"value\" -Other:\"value\"")]
        [InlineData("-sfx_o\"C:\\Path\" /S")]
        public void ArgumentListToCommandLine_KeepsAnArgumentWhole(string argument)
        {
            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(["program", argument]);

            // Assert
            Assert.Equal(2, CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true).Count);
        }

        /// <summary>
        /// Verifies that an argument carrying quotes of its own reaches the executable with them intact.
        /// </summary>
        /// <remarks>
        /// 7-Zip's self-extractor takes its output directory attached to the flag, quotes and all, so the
        /// quotes here are part of what the executable is being told rather than the caller saying where the
        /// argument ends. The rule for that shape used to join the flag, which ends on one of those quotes,
        /// onto a separately escaped value, leaving the quoting unbalanced and the argument in three pieces.
        /// Escaping the whole thing keeps it one argument and keeps every character of it.
        /// </remarks>
        [Fact]
        public void ArgumentListToCommandLine_KeepsAFlagsOwnQuotes()
        {
            // Arrange
            const string Argument = "-sfx_o\"C:\\Path\" /S";

            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(["program", Argument]);

            // Assert
            Assert.Equal(["program", Argument], CommandLineUtilities.CommandLineToArgumentList(commandLine, strict: true));
        }

        /// <summary>
        /// Verifies that a value which genuinely is one quoted token is still written out as it stands.
        /// </summary>
        /// <remarks>These are why the verbatim path exists. Counting quotes would not separate them from the
        /// ones above, the third carrying six of them and still being a single argument, so what decides it is
        /// whether the argument reads back as one rather than how it is punctuated.</remarks>
        /// <param name="argument">The argument to write out unchanged.</param>
        [Theory]
        [InlineData("TRANSFORMS=\"a.mst\"")]
        [InlineData("TRANSFORMS=\"a file.mst\"")]
        [InlineData("PROPERTY=\"a \"\"quoted\"\" value\"")]
        [InlineData("DIR=\"C:\\Program Files\\App\"")]
        [InlineData("/v\"/qn\"")]
        [InlineData("/v\"ALLUSERS=1 INSTALLDIR=C:\\ZEDPRO\"")]
        [InlineData("-f2\"setup.log\"")]
        [InlineData("-sfx_o\"Output Dir\"")]
        public void ArgumentListToCommandLine_LeavesAnAlreadyQuotedValueAlone(string argument)
        {
            // Act
            string commandLine = CommandLineUtilities.ArgumentListToCommandLine(["program", argument]);

            // Assert
            Assert.Equal($"program {argument}", commandLine);
        }
    }
}
