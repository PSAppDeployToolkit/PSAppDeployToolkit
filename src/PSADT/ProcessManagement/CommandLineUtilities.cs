using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using PSADT.FileSystem;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Provides utilities for parsing and constructing Windows command lines according to various Windows parsing rules.
    /// </summary>
    /// <remarks>
    /// This class implements command line parsing that strictly adheres to multiple Windows command line parsing standards:
    /// <list type="bullet">
    /// <item><description>Microsoft's CommandLineToArgv() P/Invoke behavior</description></item>
    /// <item><description>Microsoft Visual C Runtime (msvcrt) pre-2008 rules</description></item>
    /// <item><description>Microsoft Visual C Runtime (msvcrt) post-2008 rules</description></item>
    /// <item><description>Other commonly accepted Windows command line parsing conventions</description></item>
    /// </list>
    /// The implementation uses tokenization with multiple passes and lookahead/lookbehind capabilities
    /// to ensure 100% accurate parsing without compromise. Performance is optimized using Span&lt;T&gt;
    /// where beneficial, but accuracy takes precedence over performance.
    /// </remarks>
    public static class CommandLineUtilities
    {
        /// <summary>
        /// Parses a Windows command line string into an array of arguments using unified Windows parsing rules
        /// with optional path detection for unquoted file paths containing spaces.
        /// </summary>
        /// <param name="commandLine">The command line string to parse.</param>
        /// <param name="strict">If true, use strict escaping rules. If false, use compatible escaping rules.</param>
        /// <returns>An array of argument strings.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="commandLine"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when <paramref name="commandLine"/> is empty or white space.</exception>
        /// <remarks>
        /// This method implements a unified parser that combines the behaviors of CommandLineToArgv(),
        /// msvcrt pre-2008, msvcrt post-2008, and other Windows standards into a single, comprehensive parser.
        /// When <paramref name="strict"/> is false, the parser will attempt to detect unquoted
        /// DOS drive paths (like C:\Program Files\app.exe) and UNC paths (like \\server\share\file.exe)
        /// that contain spaces and group them as single arguments.
        /// </remarks>
        public static IReadOnlyList<string> CommandLineToArgumentList(string commandLine, bool strict = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(commandLine);
            return !strict
                ? CommandLineToArgumentListEnhanced(commandLine)
                : CommandLineToArgumentListStrict(commandLine);
        }

        /// <summary>
        /// Converts an array of arguments back into a properly escaped Windows command line string.
        /// </summary>
        /// <param name="argv">The arguments to convert. A null one is quoted as empty.</param>
        /// <param name="strict">If true, use strict escaping rules. If false, use compatible escaping rules.</param>
        /// <returns>A properly escaped command line string.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="argv"/> contains invalid arguments.</exception>
        /// <remarks>
        /// This method ensures that the resulting command line, when parsed back through
        /// <see cref="CommandLineToArgumentList(string, bool)"/>, will yield the original arguments.
        /// Special characters are properly escaped according to Windows conventions.
        /// </remarks>
        [SuppressMessage("Minor Code Smell", "S3236:Caller information arguments should not be provided explicitly", Justification = "This is intentional as we're testing a parameter member.")]
        public static string ArgumentListToCommandLine(IReadOnlyList<string?> argv, bool strict = false)
        {
            // Consider a null or empty argument list as an error.
            ArgumentNullException.ThrowIfNull(argv);
            ArgumentOutOfRangeException.ThrowIfZero(argv.Count, nameof(argv));

            // Construct and return the command line string.
            StringBuilder sb = new();
            foreach (string? arg in argv)
            {
                if (string.IsNullOrWhiteSpace(arg) && arg?.Length > 0)
                {
                    throw new ArgumentException("The specified enumerable contains whitespace arguments.", nameof(argv));
                }
                if ("\"\"".Equals(arg, StringComparison.Ordinal))
                {
                    throw new ArgumentException("The specified enumerable contains empty quoted string arguments, which are not allowed. Use null or empty string instead.", nameof(argv));
                }
                _ = sb.Append(strict ? EscapeArgumentStrict(arg) : EscapeArgumentCompatible(arg)).Append(' ');
            }
            sb.Length--; return sb.ToString();
        }

        /// <summary>
        /// Internal unified command line parser that implements all Windows parsing rules.
        /// </summary>
        /// <param name="commandLine">The command line span to parse.</param>
        /// <returns>A list of parsed arguments.</returns>
        private static ReadOnlyCollection<string> CommandLineToArgumentListStrict(ReadOnlySpan<char> commandLine)
        {
            // Build the argument list from the command line span and return it.
            List<string> arguments = []; int position = 0;
            while (position < commandLine.Length)
            {
                SkipWhitespace(commandLine, ref position);
                if (position >= commandLine.Length)
                {
                    break;
                }
                arguments.Add(ParseSingleArgument(commandLine, ref position));
            }
            return arguments.AsReadOnly();
        }

        /// <summary>
        /// Internal unified command line parser that implements all Windows parsing rules with path detection.
        /// </summary>
        /// <param name="commandLine">The command line span to parse.</param>
        /// <returns>A list of parsed arguments.</returns>
        private static ReadOnlyCollection<string> CommandLineToArgumentListEnhanced(ReadOnlySpan<char> commandLine)
        {
            // Build the argument list from the command line span and return it.
            List<string> arguments = []; int position = 0;
            while (position < commandLine.Length)
            {
                // Check for key=value patterns first - these should be parsed with special handling.
                // Following that, check for flag+quoted patterns (InstallShield /v"..." and 7-Zip -sfx_o"..." style),
                // then unquoted paths, otherwise just parse the argument.
                SkipWhitespace(commandLine, ref position);
                if (position >= commandLine.Length)
                {
                    break;
                }
                if (TryParseColonSeparatedQuotedValueArgument(commandLine, ref position, out string? colonSeparatedArgument))
                {
                    arguments.Add(colonSeparatedArgument);
                }
                else if (IsKeyValueArgument(commandLine, position))
                {
                    arguments.Add(ParseKeyValueArgument(commandLine, ref position));
                }
                else if (IsFlagWithQuotedString(commandLine, position))
                {
                    arguments.Add(ParseFlagWithQuotedString(commandLine, ref position));
                }
                else if (FileSystemUtilities.IsValidFilePath(commandLine, position))
                {
                    arguments.Add(ParseUnquotedPath(commandLine, ref position));
                }
                else
                {
                    arguments.Add(ConvertPosixPathToWindows(ParseSingleArgument(commandLine, ref position)));
                }
            }
            return arguments.AsReadOnly();
        }

        /// <summary>
        /// Attempts to parse a colon-separated argument with a quoted value while preserving embedded quotes in the value.
        /// </summary>
        /// <remarks>A quote inside the value opens a quoted part, and the next quote closes it. Any other quote before white
        /// space ends the value.</remarks>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position (updated as parsing progresses).</param>
        /// <param name="argument">The parsed argument if the pattern matches, otherwise <see langword="null"/>.</param>
        /// <returns>True if the current position starts a name:"value" argument, otherwise false.</returns>
        private static bool TryParseColonSeparatedQuotedValueArgument(ReadOnlySpan<char> commandLine, ref int position, [NotNullWhen(true)] out string? argument)
        {
            argument = null;
            if (position >= commandLine.Length || commandLine[position] == '"')
            {
                return false;
            }

            int separatorPos = -1;
            for (int i = position; i < commandLine.Length && !IsWhitespace(commandLine[i]); i++)
            {
                if (commandLine[i] == ':' && i > position && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    separatorPos = i;
                    break;
                }
            }
            if (separatorPos < 0)
            {
                return false;
            }

            StringBuilder result = new();
            while (position < separatorPos)
            {
                _ = result.Append(commandLine[position++]);
            }

            _ = result.Append(commandLine[position++]);
            position++;
            bool innerQuote = false;
            while (position < commandLine.Length)
            {
                char c = commandLine[position];
                if (c == '\\')
                {
                    int backslashStart = position;
                    while (position < commandLine.Length && commandLine[position] == '\\')
                    {
                        position++;
                    }
                    int backslashCount = position - backslashStart;
                    if (position < commandLine.Length && commandLine[position] == '"')
                    {
                        _ = result.Append('\\', Math.DivRem(backslashCount, 2, out int remainder));
                        if (remainder is not 0)
                        {
                            _ = result.Append('"');
                            position++;
                        }
                        continue;
                    }
                    _ = result.Append('\\', backslashCount);
                }
                else if (c == '"')
                {
                    if (position + 1 < commandLine.Length && commandLine[position + 1] == '"')
                    {
                        _ = result.Append('"');
                        position += 2;
                        continue;
                    }

                    int nextPosition = position + 1;
                    if (nextPosition >= commandLine.Length)
                    {
                        position++;
                        break;
                    }
                    if (IsWhitespace(commandLine[nextPosition]))
                    {
                        int nextArgumentPosition = nextPosition;
                        SkipWhitespace(commandLine, ref nextArgumentPosition);
                        if (nextArgumentPosition >= commandLine.Length || IsStartOfNewArgument(commandLine, nextArgumentPosition) || !innerQuote)
                        {
                            position++;
                            break;
                        }
                    }

                    // A quote inside the value opens or closes a quoted part of it.
                    innerQuote = !innerQuote;
                    _ = result.Append(c);
                    position++;
                }
                else
                {
                    _ = result.Append(c);
                    position++;
                }
            }
            argument = result.ToString();
            return true;
        }

        /// <summary>
        /// Determines if the current position starts a flag immediately followed by a quoted string pattern.
        /// This handles InstallShield-style patterns like /v"ALLUSERS=1" and 7-Zip patterns like -sfx_o"C:\Path".
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position.</param>
        /// <returns>True if this looks like a flag with an immediately following quoted string.</returns>
        private static bool IsFlagWithQuotedString(ReadOnlySpan<char> commandLine, int position)
        {
            // Must start with - or /
            if (position >= commandLine.Length || commandLine[position] is not ('-' or '/'))
            {
                return false;
            }

            // Look for the pattern: flag characters followed immediately by a quote
            int i = position + 1;

            // Skip flag name characters (letters, digits, underscores, hyphens)
            while (i < commandLine.Length && (char.IsLetterOrDigit(commandLine[i]) || commandLine[i] is '_' or '-'))
            {
                i++;
            }

            // Must have at least one flag character and be followed immediately by a quote
            return i > position + 1 && i < commandLine.Length && commandLine[i] == '"';
        }

        /// <summary>
        /// Parses a flag with an immediately following quoted string, preserving the quotes.
        /// Handles nested quotes for patterns like /v"PROP=1 /log "C:\path"" where there's a quoted path inside.
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position (updated as parsing progresses).</param>
        /// <returns>The parsed argument with quotes preserved.</returns>
        private static string ParseFlagWithQuotedString(ReadOnlySpan<char> commandLine, ref int position)
        {
            StringBuilder result = new();

            // Parse the flag prefix up to the opening quote
            while (position < commandLine.Length && commandLine[position] != '"')
            {
                _ = result.Append(commandLine[position++]);
            }

            // Parse the quoted portion with nested quote support
            int quoteDepth = 0;
            while (position < commandLine.Length)
            {
                char c = commandLine[position];
                if (c == '"')
                {
                    // Handle escaped quotes ("")
                    if (position + 1 < commandLine.Length && commandLine[position + 1] == '"')
                    {
                        _ = result.Append('"').Append('"');
                        position += 2;
                        continue;
                    }

                    // Determine if opening or closing quote
                    bool isNested = quoteDepth > 0 && position > 0 && IsWhitespace(commandLine[position - 1]);
                    _ = result.Append(c);
                    position++;
                    quoteDepth += isNested ? 1 : (quoteDepth is 0 ? 1 : -1);

                    if (quoteDepth is 0)
                    {
                        break;
                    }
                }
                else
                {
                    _ = result.Append(c);
                    position++;
                }
            }
            return result.ToString();
        }

        /// <summary>
        /// Determines if the current position starts a key=value argument pattern.
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position.</param>
        /// <returns>True if this looks like a key=value argument.</returns>
        private static bool IsKeyValueArgument(ReadOnlySpan<char> commandLine, int position)
        {
            // If the argument starts with a quote, it should be parsed as a single argument,
            // not as a key=value pair. The quotes wrap the entire argument.
            if (position < commandLine.Length && commandLine[position] == '"')
            {
                return false;
            }

            // Look for a pattern like: word=value where word doesn't contain spaces.
            int equalPos = position;
            bool foundKey = false;
            bool foundQuoteBeforeEquals = false;

            // Look for the key part (no spaces allowed).
            while (equalPos < commandLine.Length && !IsWhitespace(commandLine[equalPos]))
            {
                if (commandLine[equalPos] == '"')
                {
                    // Found a quote before the equals sign - this could be a flag+quoted pattern like /v"ALLUSERS=1"
                    foundQuoteBeforeEquals = true;
                }
                if (commandLine[equalPos] == '=')
                {
                    // We need at least one character for the key.
                    foundKey = equalPos > position;
                    break;
                }
                equalPos++;
            }

            // If we found a quote before the equals sign and it's preceded by a flag (- or /),
            // this is likely a flag+quoted pattern, not a key=value pattern.
            return (!foundQuoteBeforeEquals || !foundKey || commandLine[position] is not '-' and not '/') && foundKey;
        }

        /// <summary>
        /// Parses a key=value argument that may have an unquoted path as the value.
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position (updated as parsing progresses).</param>
        /// <returns>The parsed key=value argument.</returns>
        private static string ParseKeyValueArgument(ReadOnlySpan<char> commandLine, ref int position)
        {
            // Parse the key part (up to the =).
            StringBuilder result = new();
            while (position < commandLine.Length && commandLine[position] != '=')
            {
                _ = result.Append(commandLine[position]);
                position++;
            }

            // Add the = sign.
            if (position < commandLine.Length)
            {
                _ = result.Append(commandLine[position]);
                position++;
            }

            // Now parse the value part - this might be a path with spaces.
            if (position < commandLine.Length)
            {
                // Check if the value starts with a quote.
                if (commandLine[position] == '"')
                {
                    // This is a quoted value. We want to preserve the quotes as part of the argument.
                    int valueStartPosition = position;
                    position = FindInstallerValueEnd(commandLine, position);
                    ReadOnlySpan<char> quotedValue = commandLine[valueStartPosition..position];

                    // A POSIX path is converted only in a value quoted once around.
                    ReadOnlySpan<char> innerValue = quotedValue[1..];
                    if (innerValue.Length > 0 && innerValue[^1] == '"' && innerValue[..^1].IndexOf('"') < 0)
                    {
                        string plainValue = innerValue[..^1].ToString();
                        string convertedValue = ConvertPosixPathToWindows(plainValue);
                        if (!convertedValue.Equals(plainValue, StringComparison.Ordinal))
                        {
                            _ = result.Append('"').Append(convertedValue).Append('"');
                            return result.ToString();
                        }
                    }

                    // Append the raw slice of the command line that represents the entire quoted value.
                    string rawValue = quotedValue.ToString(); _ = result.Append(rawValue);
                }
                else
                {
                    // Parse unquoted value - might be a path with spaces.
                    // Preserve the original format without adding quotes, as some tools (e.g., NSIS's /D= parameter)
                    // require unquoted paths even when they contain spaces.
                    string value;
                    if (FileSystemUtilities.IsValidFilePath(commandLine, position))
                    {
                        value = ParseUnquotedPath(commandLine, ref position);
                    }
                    else
                    {
                        int valueStartPosition = position;
                        while (position < commandLine.Length && !IsWhitespace(commandLine[position]))
                        {
                            position++;
                        }
                        value = commandLine[valueStartPosition..position].ToString();
                    }
                    _ = result.Append(ConvertPosixPathToWindows(value));
                }
            }
            return result.ToString();
        }

        /// <summary>
        /// Finds where a value starting with a quote ends, reading it as Windows Installer does.
        /// </summary>
        /// <remarks>A backslash is only itself, and two quotes inside a quoted part are one literal quote.</remarks>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The position of the value's opening quote.</param>
        /// <returns>The position of the first white space outside quotes, or the line's end.</returns>
        private static int FindInstallerValueEnd(ReadOnlySpan<char> commandLine, int position)
        {
            bool quoted = false;
            while (position < commandLine.Length)
            {
                char c = commandLine[position];
                if (c == '"')
                {
                    if (quoted && position + 1 < commandLine.Length && commandLine[position + 1] == '"')
                    {
                        position += 2;
                        continue;
                    }
                    quoted = !quoted;
                }
                else if (!quoted && IsWhitespace(c))
                {
                    break;
                }
                position++;
            }
            return position;
        }

        /// <summary>
        /// Parses an unquoted file path that may contain spaces.
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position (updated as parsing progresses).</param>
        /// <returns>The parsed path argument.</returns>
        private static string ParseUnquotedPath(ReadOnlySpan<char> commandLine, ref int position)
        {
            // Parse tokens until we hit the end or find something that looks like a new argument.
            List<string> tokens = []; List<int> tokenPositions = []; List<int> tokenEnds = [];
            while (position < commandLine.Length)
            {
                // Skip any leading whitespace.
                int beforeWhitespace = position;
                SkipWhitespace(commandLine, ref position);
                if (position >= commandLine.Length)
                {
                    break;
                }

                // Check if this position starts a new argument (but not for the first token).
                if (tokens.Count > 0 && IsStartOfNewArgument(commandLine, position))
                {
                    // Reset position to before the whitespace so the next parser can handle it.
                    position = beforeWhitespace;
                    break;
                }

                int tokenStartPosition = position;
                while (position < commandLine.Length && !IsWhitespace(commandLine[position]))
                {
                    position++;
                }
                tokenPositions.Add(tokenStartPosition);
                tokenEnds.Add(position);
                tokens.Add(commandLine[tokenStartPosition..position].ToString());
            }

            // Find the optimal breakpoint for the path. If we found a breakpoint, adjust the position to point to the start of the next argument.
            int tokenCount = FindOptimalPathFromTokens(tokens);
            if (tokenCount is 0)
            {
                return string.Empty;
            }

            // The path keeps the white space between its tokens as written.
            int pathEnd = tokenEnds[tokenCount - 1];
            string path = commandLine[tokenPositions[0]..pathEnd].ToString();
            if (tokenCount < tokens.Count)
            {
                position = tokenPositions[tokenCount];
            }
            return ConvertPosixPathToWindows(path);
        }

        /// <summary>
        /// Determines the optimal path from a list of tokens by looking for executable extensions
        /// and argument patterns.
        /// </summary>
        /// <param name="tokens">The list of tokens to analyze.</param>
        /// <returns>How many of the tokens the path takes.</returns>
        private static int FindOptimalPathFromTokens(List<string> tokens)
        {
            // Verify the supplied tokens before proceeding.
            if (tokens.Count is 0)
            {
                return 0;
            }
            if (tokens.Count is 1)
            {
                return 1;
            }

            // Try to find where the executable path ends by looking for executable extensions.
            for (int i = 0; i < tokens.Count; i++)
            {
                // Check if this part ends with an executable extension.
                string currentPath = string.Join(' ', tokens.Take(i + 1));
                if (CommonExecutableExtensions.Any(ext => currentPath.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                {
                    return i + 1;
                }
            }

            // PRIORITY 1: Look for argument-like patterns to stop at. This should take precedence over any path-specific logic.
            for (int i = 1; i < tokens.Count; i++)
            {
                if (IsArgumentLike(tokens[i]))
                {
                    return i;
                }
            }

            // PRIORITY 2: Check for tokens that end with special characters that indicate command separation.
            for (int i = 0; i < tokens.Count; i++)
            {
                string token = tokens[i];
                if (token.Length > 0)
                {
                    char lastChar = token[^1];
                    if (IsCommandSeparator(lastChar))
                    {
                        // This token contains a command separator, so the path ends here.
                        return i + 1;
                    }
                }
            }

            // PRIORITY 3: For UNC paths without executable extensions, apply conservative rules.
            string combinedPath = string.Join(' ', tokens);
            if (combinedPath.StartsWith("\\\\", StringComparison.Ordinal))
            {
                // If a token ends with a backslash, it's likely a directory. The path ends here.
                for (int i = 0; i < tokens.Count - 1; i++)
                {
                    if (tokens[i].EndsWith('\\'))
                    {
                        return i + 1;
                    }
                }

                // For UNC paths, if we have more than 4 tokens, be conservative but don't override argument detection.
                if (tokens.Count > 4)
                {
                    // Look for patterns that suggest we've gone too far (Tokens containing special shell characters).
                    // Allow \\server\share\folder before being strict.
                    for (int i = 3; i < tokens.Count; i++)
                    {
                        if (tokens[i].Any(static c => IsCommandSeparator(c)))
                        {
                            return i;
                        }
                    }

                    // Only apply the "penultimate token" rule if there are no obvious arguments.
                    // Check if the last token could reasonably be part of a path.
                    string lastToken = tokens[^1];
                    if (!lastToken.StartsWith('/') && !lastToken.StartsWith('-') && !lastToken.Contains('=', StringComparison.Ordinal) && !lastToken.StartsWith('{'))
                    {
                        return tokens.Count - 1;
                    }
                }
            }

            // PRIORITY 4: For regular drive paths without extensions, be conservative too.
            if (tokens.Count > 3 && combinedPath.Length > 2 && char.IsLetter(combinedPath[0]) && combinedPath[1] == ':')
            {
                // Check if the last token looks like an argument
                string lastToken = tokens[^1];
                if (IsArgumentLike(lastToken))
                {
                    return tokens.Count - 1;
                }
            }

            // Default to combining all tokens as a single path.
            return tokens.Count;
        }

        /// <summary>
        /// Determines if the current position starts a new argument (like a flag or option).
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position.</param>
        /// <returns>True if this looks like the start of a new argument.</returns>
        private static bool IsStartOfNewArgument(ReadOnlySpan<char> commandLine, int position)
        {
            if (position >= commandLine.Length)
            {
                return false;
            }

            // Check for common argument start patterns: flags, quotes, GUIDs.
            char ch = commandLine[position];
            if (ch is '"' or '{')
            {
                return true;
            }
            if (ch is '/' or '-')
            {
                return position + 1 < commandLine.Length && !IsWhitespace(commandLine[position + 1]);
            }

            // Check for key=value patterns.
            for (int i = position; i < commandLine.Length && !IsWhitespace(commandLine[i]); i++)
            {
                if (commandLine[i] == '=')
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Determines if a string looks like a command line argument rather than part of a path.
        /// </summary>
        /// <param name="part">The string part to check.</param>
        /// <returns>True if it looks like an argument.</returns>
        private static bool IsArgumentLike(string part)
        {
            return !string.IsNullOrWhiteSpace(part) && part[0] is char first && (((first is '/' or '-') && part.Length > 1) || part.Contains('=', StringComparison.Ordinal) || (first == '{' && part.EndsWith('}')));
        }

        /// <summary>
        /// Parses a single argument from the command line using comprehensive Windows parsing rules.
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The current position in the command line (updated as parsing progresses).</param>
        /// <returns>The parsed argument.</returns>
        private static string ParseSingleArgument(ReadOnlySpan<char> commandLine, ref int position)
        {
            // Read the next argument from the command line, handling quotes and backslashes.
            StringBuilder argument = new(); bool inQuote = false;
            while (position < commandLine.Length)
            {
                // If we're not in quotes and we hit whitespace, we're done with this argument.
                char c = commandLine[position];
                if (IsWhitespace(c) && !inQuote)
                {
                    break;
                }

                if (c == '\\')
                {
                    int backslashStart = position;
                    while (position < commandLine.Length && commandLine[position] == '\\')
                    {
                        position++;
                    }
                    int backslashCount = position - backslashStart;
                    if (position < commandLine.Length && commandLine[position] == '"')
                    {
                        // Backslashes are followed by a quote.
                        // 2n backslashes + quote -> n backslashes, and the quote is a delimiter.
                        // 2n+1 backslashes + quote -> n backslashes + a literal quote.
                        _ = argument.Append('\\', Math.DivRem(backslashCount, 2, out int remainder));
                        if (remainder is not 0)
                        {
                            _ = argument.Append('"'); // Escaped quote.
                        }
                        else
                        {
                            inQuote = !inQuote; // Delimiter quote.
                        }
                        position++; // Consume the quote.
                    }
                    else
                    {
                        // Backslashes are not followed by a quote, treat them literally.
                        _ = argument.Append('\\', backslashCount);
                    }
                }
                else if (c == '"')
                {
                    // Check for MSVCRT's "" escape sequence inside a quoted argument.
                    if (inQuote && position + 1 < commandLine.Length && commandLine[position + 1] == '"')
                    {
                        _ = argument.Append('"');
                        position += 2;
                    }
                    else
                    {
                        inQuote = !inQuote;
                        position++;
                    }
                }
                else
                {
                    _ = argument.Append(c);
                    position++;
                }
            }
            return argument.ToString();
        }

        /// <summary>
        /// Converts a POSIX-like path (e.g., /C/Users/...) to a Windows path (C:\Users\...).
        /// </summary>
        /// <param name="path">The path to convert.</param>
        /// <returns>The converted Windows path, or the original path if it doesn't match the pattern.</returns>
        private static string ConvertPosixPathToWindows(string path)
        {
            return path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == '/' ? $"{path[1]}:\\{path[3..].Replace('/', '\\')}" : path;
        }

        /// <summary>
        /// Skips whitespace characters starting from the given position.
        /// </summary>
        /// <param name="commandLine">The command line span.</param>
        /// <param name="position">The position to start from (updated to the first non-whitespace character).</param>
        private static void SkipWhitespace(ReadOnlySpan<char> commandLine, ref int position)
        {
            // Skip all whitespace characters (space and tab) until we reach a non-whitespace character or the end of the command line.
            while (position < commandLine.Length && IsWhitespace(commandLine[position]))
            {
                position++;
            }
        }

        /// <summary>
        /// Determines whether a character is considered whitespace by Windows command line parsing.
        /// </summary>
        /// <param name="c">The character to check.</param>
        /// <returns>True if the character is whitespace, false otherwise.</returns>
        private static bool IsWhitespace(char c)
        {
            return c is ' ' or '\t';
        }

        /// <summary>
        /// Determines whether a character is a command separator.
        /// </summary>
        /// <param name="c">The character to check.</param>
        /// <returns>True if the character is a command separator, false otherwise.</returns>
        private static bool IsCommandSeparator(char c)
        {
            return c is ';' or '|' or '&' or '<' or '>' or '^';
        }

        /// <summary>
        /// Determines whether a string contains characters that require command-line quoting.
        /// </summary>
        /// <param name="value">The string to check.</param>
        /// <returns>True if the string contains whitespace or quote characters, false otherwise.</returns>
        private static bool ContainsWhitespaceOrQuote(string value)
        {
            return value.Any(static c => IsWhitespace(c) || c == '"');
        }

        /// <summary>
        /// Escapes a command-line argument to ensure compatibility with a parser that supports key-value pairs and
        /// quoted values.
        /// </summary>
        /// <remarks>This method ensures compatibility with parsers that handle quoted values in key-value
        /// pairs. If the value in a key-value pair is already quoted, it is assumed to be correctly formatted and
        /// returned as-is, as is a flag joined to a quoted value such as InstallShield's <c language="text">/v"/qn"</c>. So are NSIS's
        /// <c language="text">/D=</c> and <c language="text">_?=</c>, which must never be quoted. All other key-value pairs
        /// are escaped so that a value containing whitespace survives being parsed back out of the command line.
        /// For all other cases, strict escaping is applied.</remarks>
        /// <param name="argument">The command-line argument to escape. Can be a key-value pair (e.g., "key=value") or a single value.</param>
        /// <returns>A string representing the escaped argument. If the argument is <see langword="null"/>, returns an empty
        /// quoted string (<c language="text">""</c>). If the argument is a key-value pair with an already quoted value, a flag joined to a
        /// quoted value, or NSIS's <c language="text">/D=</c> or <c language="text">_?=</c>, the original argument is returned unchanged.
        /// Otherwise, the argument is escaped using
        /// strict escaping rules.</returns>
        private static string EscapeArgumentCompatible(string? argument)
        {
            // Return empty quotes for a null argument.
            if (argument is null)
            {
                return "\"\"";
            }

            // NSIS's /D= and _?= must never be quoted even with spaces in the path, and NSIS reads the rest
            // of the line itself, so it goes out as it stands whatever that would otherwise parse back as.
            int equalsPos = argument.IndexOf('=', StringComparison.Ordinal);
            if (equalsPos > 0 && equalsPos < argument.Length - 1 && IsNsisDestinationArgument(argument, equalsPos))
            {
                return argument;
            }

            // Whichever of the friendlier rules applied, one argument has to arrive as one argument. Passing an
            // argument list rather than a command line string is the caller saying where each of theirs ends,
            // so a rule that would hand the child two of them gives way to the escaping that will not.
            string candidate = EscapeArgumentLeniently();
            return SurvivesBeingWrittenVerbatim(candidate) ? candidate : EscapeArgumentStrict(argument);

            string EscapeArgumentLeniently()
            {
                // A key-value pair whose value is already quoted, which is the form an installer expects.
                if (equalsPos > 0 && equalsPos < argument.Length - 1 && IsQuotedKeyValueValue(argument, equalsPos))
                {
                    return argument;
                }

                // A flag joined to a quoted value goes out as InstallShield expects it.
                if (IsFlagWithQuotedValue(argument))
                {
                    return argument;
                }

                // Check for PowerShell-style flag:value patterns (e.g., -Key:value with spaces).
                if (TryEscapeFlagWithSeparatedValue(argument, out string? escaped))
                {
                    return escaped;
                }

                // Check for flag+path pattern (e.g., -sfx_oC:\Path\To\Output).
                // This handles cases like 7-Zip's -sfx_o"C:\Path" where the path is attached to the flag.
                if (TryEscapeFlagWithAttachedPath(argument, out escaped))
                {
                    return escaped;
                }

                // Check for non-flag name:value patterns produced by tokenized PowerShell hashtable keys with spaces.
                if (TryEscapeSeparatedValue(argument, 0, out escaped))
                {
                    return escaped;
                }

                // For all other cases, use the standard strict escaping.
                return EscapeArgumentStrict(argument);
            }
        }

        /// <summary>
        /// Determines whether the value of a key-value argument is already enclosed in quotes.
        /// </summary>
        /// <param name="argument">The key-value argument to test.</param>
        /// <param name="equalsPos">The index of the equals sign separating the key from the value.</param>
        /// <returns>True if the value is enclosed in quotes, otherwise false.</returns>
        private static bool IsQuotedKeyValueValue(string argument, int equalsPos)
        {
            ReadOnlySpan<char> value = argument.AsSpan(equalsPos + 1);
            return value.Length > 1 && value[0] == '"' && value[^1] == '"';
        }

        /// <summary>
        /// Determines whether an argument is a flag joined to a quoted value that closes at its end.
        /// </summary>
        /// <remarks>This is the shape the parser keeps whole, such as InstallShield's <c language="text">/v"/qn"</c>.</remarks>
        /// <param name="argument">The argument to test.</param>
        /// <returns>True if the argument has that shape, otherwise false.</returns>
        private static bool IsFlagWithQuotedValue(string argument)
        {
            return IsFlagWithQuotedString(argument, 0) && argument[^1] == '"' && argument.IndexOf('"', StringComparison.Ordinal) < argument.Length - 1;
        }

        /// <summary>
        /// Determines whether an argument still reads as one argument when written to a command line as it stands.
        /// </summary>
        /// <remarks>
        /// Starting and ending with a quote does not make something a single quoted token. The same is true of
        /// <c language="text">K="a" /qn X="b"</c>, which is three, and writing it out untouched hands the child a
        /// command line the caller did not ask for: the array form of an argument list exists precisely so that
        /// one element stays one argument.
        /// <para>
        /// Counting quotes does not separate the two either, an installer property carrying doubled quotes being
        /// a single argument with six of them. Parsing it is what settles it, under the strict rules because
        /// those are the ones the child will apply rather than the ones this assembly relaxes for reading.
        /// </para>
        /// </remarks>
        /// <param name="argument">The argument to test.</param>
        /// <returns>True if the argument reads back as exactly one argument, otherwise false.</returns>
        private static bool SurvivesBeingWrittenVerbatim(string argument)
        {
            return CommandLineToArgumentListStrict(argument).Count is 1;
        }

        /// <summary>
        /// Determines whether a key-value argument is one of NSIS's install directory parameters.
        /// </summary>
        /// <param name="argument">The key-value argument to test.</param>
        /// <param name="equalsPos">The index of the equals sign separating the key from the value.</param>
        /// <returns>True if the argument is the installer's /D= or the uninstaller's _?= with a fully qualified path, otherwise false.</returns>
        /// <remarks>
        /// https://nsis.sourceforge.io/Docs/Chapter3.html states of both /D= and _?=: "It must be the last parameter used in
        /// the command line and must not contain any quotes, even if the path contains spaces." Of /D= it adds: "Only absolute
        /// paths are supported." As NSIS takes the remainder of the raw command line rather than parsing it into arguments,
        /// the argument has to be emitted verbatim, which can only be safely assumed for these two documented cases. Each is
        /// taken only with a fully qualified path.
        /// </remarks>
        private static bool IsNsisDestinationArgument(string argument, int equalsPos)
        {
            return equalsPos is 2 && ((argument[0] is '-' or '/' && argument[1] is 'D' or 'd') || (argument[0] is '_' && argument[1] is '?')) && FileSystemUtilities.IsPathFullyQualified(argument.AsSpan(equalsPos + 1));
        }

        /// <summary>
        /// Attempts to escape an argument that follows the pattern of a flag with a value separated by a colon.
        /// </summary>
        /// <param name="argument">The argument to check and potentially escape.</param>
        /// <param name="escaped">The escaped argument if the pattern matches, otherwise <see langword="null"/>.</param>
        /// <returns>True if the argument matched the flag:value pattern and was escaped, false otherwise.</returns>
        /// <remarks>
        /// This handles PowerShell-style scenarios like -Key:value with spaces, where only the value portion should
        /// be quoted, e.g. -Key:"value with spaces" rather than "-Key:value with spaces".
        /// </remarks>
        private static bool TryEscapeFlagWithSeparatedValue(string argument, [NotNullWhen(true)] out string? escaped)
        {
            // Must start with - or /.
            escaped = null;
            return argument.Length >= 4 && argument[0] is '-' or '/' && TryEscapeSeparatedValue(argument, 1, out escaped);
        }

        /// <summary>
        /// Attempts to escape an argument that follows the pattern of a name with a value separated by a colon.
        /// </summary>
        /// <param name="argument">The argument to check and potentially escape.</param>
        /// <param name="searchStart">The position to start searching for the colon separator.</param>
        /// <param name="escaped">The escaped argument if the pattern matches, otherwise <see langword="null"/>.</param>
        /// <returns>True if the argument matched the name:value pattern and was escaped, false otherwise.</returns>
        private static bool TryEscapeSeparatedValue(string argument, int searchStart, [NotNullWhen(true)] out string? escaped)
        {
            escaped = null;
            int separatorPos = argument.AsSpan(searchStart).IndexOf(':');
            if (separatorPos >= 0)
            {
                separatorPos += searchStart;
            }
            if (separatorPos <= searchStart || separatorPos == argument.Length - 1)
            {
                return false;
            }
            if (char.IsLetter(argument[separatorPos - 1]) && argument[separatorPos + 1] is '\\' or '/')
            {
                return false;
            }
            if (separatorPos + 2 < argument.Length && argument[separatorPos + 1] == '/' && argument[separatorPos + 2] == '/')
            {
                return false;
            }

            int equalsPos = argument.AsSpan(searchStart).IndexOf('=');
            if (equalsPos >= 0)
            {
                equalsPos += searchStart;
            }
            if (equalsPos > 0 && equalsPos < separatorPos)
            {
                return false;
            }

            string namePart = argument[..(separatorPos + 1)];
            string valuePart = argument[(separatorPos + 1)..];
            if (valuePart.Length > 1 && valuePart[0] == '"' && valuePart[^1] == '"')
            {
                escaped = argument;
                return true;
            }

            if (!ContainsWhitespaceOrQuote(valuePart))
            {
                return false;
            }

            escaped = namePart + EscapeArgumentStrict(valuePart);
            return true;
        }

        /// <summary>
        /// Attempts to escape an argument that follows the pattern of a flag with an attached path value.
        /// </summary>
        /// <param name="argument">The argument to check and potentially escape.</param>
        /// <param name="escaped">The escaped argument if the pattern matches, otherwise <see langword="null"/>.</param>
        /// <returns>True if the argument matched the flag+path pattern and was escaped, false otherwise.</returns>
        /// <remarks>
        /// This handles scenarios like 7-Zip's -sfx_o parameter where the value is attached directly
        /// to the flag without a space, e.g., -sfx_oC:\Program Files\Output should become
        /// -sfx_o"C:\Program Files\Output" rather than "-sfx_oC:\Program Files\Output".
        /// </remarks>
        private static bool TryEscapeFlagWithAttachedPath(string argument, [NotNullWhen(true)] out string? escaped)
        {
            // Must start with - or /.
            escaped = null;
            if (argument.Length < 3 || (argument[0] != '-' && argument[0] != '/'))
            {
                return false;
            }

            // Find where the flag name ends and a path value begins.
            // Look for a drive letter pattern (X:) or UNC path (\\).
            // Skip if we encounter an = sign before the path (that's a key=value pattern).
            int valueStart = -1;
            for (int i = 1; i < argument.Length - 1; i++)
            {
                // If we find an equals sign before a path, this is a key=value pattern, not flag+path.
                if (argument[i] == '=')
                {
                    return false;
                }

                // Check for drive letter pattern: letter followed by colon.
                if (char.IsLetter(argument[i]) && argument[i + 1] == ':')
                {
                    valueStart = i;
                    break;
                }

                // Check for UNC path start.
                if (argument[i] == '\\' && i + 1 < argument.Length && argument[i + 1] == '\\')
                {
                    valueStart = i;
                    break;
                }
            }

            // Need at least one character for the flag name.
            if (valueStart <= 1)
            {
                return false;
            }

            // If the path portion is already quoted (flag ends with " and value ends with "),
            // return the argument as-is without additional escaping.
            string flagPart = argument[..valueStart];
            string valuePart = argument[valueStart..];
            if (flagPart.EndsWith('\"') && valuePart.EndsWith('\"'))
            {
                escaped = argument;
                return true;
            }

            // Only apply special handling if the value needs quoting (contains spaces or quotes).
            if (!ContainsWhitespaceOrQuote(valuePart))
            {
                return false;
            }

            // Escape only the value part and combine with the flag.
            escaped = flagPart + EscapeArgumentStrict(valuePart);
            return true;
        }

        /// <summary>
        /// Escapes an argument string for safe inclusion in a Windows command line.
        /// </summary>
        /// <param name="argument">The argument to escape.</param>
        /// <returns>The escaped argument string.</returns>
        [SuppressMessage("Major Code Smell", "S127:\"for\" loop stop conditions should be invariant", Justification = "This manual loop increment is part of the design.")]
        private static string EscapeArgumentStrict(string? argument)
        {
            // Return empty quotes for a null argument.
            if (argument is null)
            {
                return "\"\"";
            }

            // The argument must be quoted if it contains a space, tab, a quote, or is empty.
            bool needsQuoting = argument.Length is 0 || ContainsWhitespaceOrQuote(argument);
            if (!needsQuoting)
            {
                return argument;
            }

            // Escape the argument by doubling backslashes and escaping quotes.
            StringBuilder sb = new(); _ = sb.Append('"');
            for (int i = 0; i < argument.Length; ++i)
            {
                int backslashes = 0;
                while (i < argument.Length && argument[i] == '\\')
                {
                    backslashes++;
                    i++;
                }
                if (i == argument.Length)
                {
                    // Trailing backslashes are doubled.
                    _ = sb.Append('\\', backslashes * 2);
                    break;
                }
                if (argument[i] == '"')
                {
                    // Backslashes preceding a quote are doubled, and the quote is escaped.
                    _ = sb.Append('\\', (backslashes * 2) + 1);
                    _ = sb.Append('"');
                }
                else
                {
                    // Backslashes not followed by a quote are literal.
                    _ = sb.Append('\\', backslashes);
                    _ = sb.Append(argument[i]);
                }
            }
            _ = sb.Append('"'); return sb.ToString();
        }

        /// <summary>
        /// Gets a read-only collection of common executable file extensions used on Windows platforms.
        /// </summary>
        /// <remarks>This collection includes extensions such as ".exe", ".msi", ".bat", ".cmd", ".com",
        /// and ".scr". It can be used to identify files that are typically considered executable by the operating
        /// system.</remarks>
        private static readonly FrozenSet<string> CommonExecutableExtensions = FrozenSet.ToFrozenSet([".exe", ".msi", ".bat", ".cmd", ".com", ".scr"]);
    }
}
