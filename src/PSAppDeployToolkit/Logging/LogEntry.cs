using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PSADT.AccountManagement;

namespace PSAppDeployToolkit.Logging
{
    /// <summary>
    /// Represents all data used as the basis for logging a PSAppDeployToolkit PowerShell log entry via `[ADTSession]::WriteLogEntry()`.
    /// </summary>
    public sealed record class LogEntry
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="LogEntry"/> record.
        /// </summary>
        /// <param name="timeStamp">The timestamp of the log entry.</param>
        /// <param name="message">The log entry message.</param>
        /// <param name="severity">The log entry's severity.</param>
        /// <param name="source">The log entry's source.</param>
        /// <param name="scriptSection">The log entry's script section, typically defaulting to the active session's InstallPhase value.</param>
        /// <param name="debugMessage">Indicates whether the log entry is a debug message.</param>
        /// <param name="callerFileName">The log entry's caller file name.</param>
        /// <param name="callerSource">The log entry's caller source.</param>
        internal LogEntry(DateTime timeStamp, string message, LogSeverity severity, string source, string? scriptSection, bool debugMessage, string callerFileName, string callerSource)
        {
            // OneTrace trims empty lines, so they become a punctuation space: whitespace to C#, but not
            // to OneTrace. The trailing line feed is what makes OneTrace format the entry correctly.
            if (scriptSection is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(scriptSection);
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(message);
            ArgumentException.ThrowIfNullOrWhiteSpace(source);
            ArgumentException.ThrowIfNullOrWhiteSpace(callerFileName);
            ArgumentException.ThrowIfNullOrWhiteSpace(callerSource);
            Timestamp = timeStamp;
            Message = message.Replace("\0", newValue: null, StringComparison.Ordinal).TrimEnd();
            Severity = severity;
            Source = source;
            ScriptSection = scriptSection;
            DebugMessage = debugMessage;
            CallerFileNameValue = !callerFileName.StartsWith('<') ? new FileInfo(callerFileName).FullName : null;
            CallerSource = callerSource;
            LegacyLogLine = $"[{timeStamp:O}]{(scriptSection is not null ? $" [{scriptSection}]" : null)} [{source}] [{severity}] :: {Message}";
            double timeZoneBias = TimeZoneInfo.Local.GetUtcOffset(timeStamp).TotalMinutes;

            // A message can't close its own record early.
            string cmTraceMessage = Message.Replace("]LOG]!>", "]LOG]!\u200B>", StringComparison.Ordinal);

            // Nor can the section or the source.
            string? cmTraceSection = scriptSection?.Replace("]LOG]!>", "]LOG]!\u200B>", StringComparison.Ordinal);

            // A quote in the source would end its attribute early.
            string cmTraceSource = source.Replace("]LOG]!>", "]LOG]!\u200B>", StringComparison.Ordinal).Replace('"', '\'');
            CMTraceLogLine = string.Create(CultureInfo.InvariantCulture, $"<![LOG[{(scriptSection is not null && !Message.Equals(LogUtilities.LogDivider, StringComparison.Ordinal) ? $"[{cmTraceSection}] :: " : null)}{(cmTraceMessage.Contains('\n', StringComparison.Ordinal) ? (string.Join(Environment.NewLine, cmTraceMessage.Split(["\r\n", "\n"], StringSplitOptions.None).Select(static m => string.IsNullOrWhiteSpace(m) ? LeadingSpaceString : CMTraceFirstChar.Match(m).Index is int start && start > 0 ? string.Concat(new(LeadingSpaceChar, start), m[start..]) : m)) + Environment.NewLine) : cmTraceMessage)}]LOG]!><time=\"{timeStamp:HH\\:mm\\:ss.fff}{(timeZoneBias >= 0 ? '+' : null)}{timeZoneBias}\" date=\"{timeStamp:M-dd-yyyy}\" component=\"{cmTraceSource}\" context=\"{AccountUtilities.CallerUsername}\" type=\"{(uint)severity}\" thread=\"{AccountUtilities.CallerProcessId}\" file=\"{callerFileName}\">");
        }

        /// <summary>
        /// Gets the timestamp of the log entry.
        /// </summary>
        public DateTime Timestamp { get; }

        /// <summary>
        /// Gets the log entry message.
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// Gets the log entry's severity.
        /// </summary>
        public LogSeverity Severity { get; }

        /// <summary>
        /// Gets the log entry's source.
        /// </summary>
        public string Source { get; }

        /// <summary>
        /// Gets the log entry's script section, typically defaulting to the active session's InstallPhase value.
        /// </summary>
        public string? ScriptSection { get; }

        /// <summary>
        /// Gets a value indicating whether the log entry is a debug message.
        /// </summary>
        public bool DebugMessage { get; }

        /// <summary>
        /// Gets the log entry's caller file name.
        /// </summary>
        /// <remarks>Recorded as a path and rebuilt on each read. A <see cref="FileInfo"/> does not override equality,
        /// so holding one directly made this record compare by reference: two entries built from identical arguments
        /// came out unequal and hashed differently, which is the opposite of what a record advertises.</remarks>
        public FileInfo? CallerFileName => CallerFileNameValue is string callerFileName ? new(callerFileName) : null;

        /// <summary>
        /// Gets the log entry's caller source.
        /// </summary>
        public string CallerSource { get; }

        /// <summary>
        /// Gets the log entry in legacy format.
        /// </summary>
        public string LegacyLogLine { get; }

        /// <summary>
        /// Gets the log entry as CMTrace format.
        /// </summary>
        public string CMTraceLogLine { get; }

        /// <summary>
        /// Returns a string that represents the current <see cref="LogEntry"/> object.
        /// </summary>
        /// <returns>The log entry in legacy log line format.</returns>
        public override string ToString()
        {
            return LegacyLogLine;
        }

        /// <summary>
        /// The path recorded for <see cref="CallerFileName"/>, or <see langword="null"/> where the caller had no file.
        /// </summary>
        private readonly string? CallerFileNameValue;

        /// <summary>
        /// Represents a compiled regular expression that matches the first non-whitespace character in a string.
        /// </summary>
        /// <remarks>This regular expression is precompiled for performance and is used to identify the
        /// first character in a string that is not a whitespace character.</remarks>
        private static readonly Regex CMTraceFirstChar = new(@"[^\s]", RegexOptions.Compiled);

        /// <summary>
        /// Represents the punctuation space character used to replace leading whitespace in CMTrace logs.
        /// </summary>
        /// <remarks>This character is a Unicode punctuation space (U+2008) and is used specifically to
        /// handle leading whitespace in log entries for CMTrace compatibility.</remarks>
        private const char LeadingSpaceChar = (char)0x2008;

        /// <summary>
        /// Represents a string containing a single leading space character.
        /// </summary>
        /// <remarks>This field is initialized using the <see cref="LeadingSpaceChar"/> constant and is
        /// intended for use in scenarios where a predefined string with a leading space is required.</remarks>
        private const string LeadingSpaceString = "\x2008";
    }
}
