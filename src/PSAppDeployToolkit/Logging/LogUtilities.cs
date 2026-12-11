using System;
using System.Collections;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using PSAppDeployToolkit.Foundation;

namespace PSAppDeployToolkit.Logging
{
    /// <summary>
    /// Provides utility methods for logging operations, including writing log entries to various outputs such as files,
    /// console, and PowerShell streams.
    /// </summary>
    /// <remarks>This class contains methods and constants to facilitate structured logging with support for
    /// configurable log severity, log styles, and output streams. It is designed to handle both debug and non-debug log
    /// messages, and supports writing logs to disk, console, or PowerShell streams based on the provided
    /// parameters.</remarks>
    public static class LogUtilities
    {
        /// <summary>
        /// Writes a log entry with detailed parameters.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="hostLogStreamType">What stream to write the message to.</param>
        /// <param name="debugMessage">Whether it is a debug message.</param>
        /// <param name="severity">The severity level.</param>
        /// <param name="source">The source of the log entry.</param>
        /// <param name="scriptSection">The script section.</param>
        /// <param name="logFileDirectory">The log file directory.</param>
        /// <param name="logFileName">The log file name.</param>
        /// <param name="logStyle">The type of log.</param>
        /// <returns>The entries written, one for each message that isn't blank. A debug message left unlogged gives none.</returns>
        /// <exception cref="ArgumentException">Thrown if source, scriptSection, logFileDirectory or logFileName is given but blank.</exception>
        /// <exception cref="InvalidProgramException">Thrown when the logging operation encounters an unexpected state.</exception>
        /// <exception cref="InvalidOperationException">Thrown if every message is blank and would be logged, or if the configuration has no
        /// Toolkit section or no log style to use.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Critical Code Smell", "S2302:\"nameof\" should be used", Justification = "This is a false positive.")]
        public static IReadOnlyList<LogEntry> WriteLogEntry(IReadOnlyList<string> message, HostLogStreamType hostLogStreamType, bool debugMessage, LogSeverity? severity = null, string? source = null, string? scriptSection = null, string? logFileDirectory = null, string? logFileName = null, LogStyle? logStyle = null)
        {
            // Validate nullable inputs.
            if (source is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(source);
            }
            if (scriptSection is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(scriptSection);
            }
            if (logFileDirectory is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(logFileDirectory);
            }
            if (logFileName is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(logFileName);
            }

            // Perform early return checks before wasting time.
            DateTime dateNow = DateTime.Now;
            bool canLogToDisk = !string.IsNullOrWhiteSpace(logFileDirectory) && !string.IsNullOrWhiteSpace(logFileName);
            IDictionary configToolkit = (!ModuleDatabase.IsInitialized() ? ModuleDatabase.GetDefaultConfig() : ModuleDatabase.GetConfig())["Toolkit"] as IDictionary ?? throw new InvalidOperationException("Failed to retrieve the 'Toolkit' configuration.");
            if (debugMessage && configToolkit["LogDebugMessage"] is not true)
            {
                return new ReadOnlyCollection<LogEntry>([]);
            }

            // Get the caller's source and filename, factoring in whether we're running outside of PowerShell or not.
            bool noRunspace = Runspace.DefaultRunspace?.RunspaceStateInfo.State is not RunspaceState.Opened;
            StackFrame[] stackFrames = [.. new StackTrace(fNeedFileInfo: true).GetFrames().Skip(1)]; string callerFileName, callerSource;
            if (noRunspace || !stackFrames.Any(static f => f.GetMethod()?.DeclaringType?.Namespace?.StartsWith("System.Management.Automation", StringComparison.Ordinal) is true))
            {
                // Get the right stack frame. We want the first one that's not ours. If it's invalid, get our last one.
                StackFrame invoker = stackFrames.First(static f => f.GetMethod()?.DeclaringType?.FullName is string fullName && !DeclaringTypeRegex.IsMatch(fullName));
                if (invoker.GetFileName() is null)
                {
                    invoker = stackFrames.Last(static f => f.GetMethod()?.DeclaringType?.FullName is string fullName && DeclaringTypeRegex.IsMatch(fullName));
                }
                callerFileName = invoker.GetFileName() ?? "<Unavailable>";
                callerSource = invoker.GetMethod() is MethodBase method && method.DeclaringType is Type declaringType
                    ? $"{declaringType.FullName}.{method.Name}()"
                    : string.Empty;
            }
            else
            {
                // Get the first PowerShell stack frame that contains a valid command.
                CallStackFrame invoker = ModuleDatabase.InvokeScript<CallStackFrame>(ScriptBlock.Create("& $Script:CommandTable.'Get-PSCallStack'")).Skip(1).First(static f => f.GetCommand() is string command && !string.IsNullOrWhiteSpace(command) && (!CallerCommandRegex.IsMatch(command) || (CallerScriptBlockRegex.IsMatch(command) && CallerScriptLocationRegex.IsMatch(f.GetScriptLocation()))));
                callerFileName = !string.IsNullOrWhiteSpace(invoker.ScriptName) ? invoker.ScriptName : invoker.GetScriptLocation();
                callerSource = invoker.GetCommand();
            }

            // Ensure we got a file name and a source.
            if (string.IsNullOrWhiteSpace(callerFileName))
            {
                throw new InvalidProgramException("Failed to determine a file name for the caller.");
            }
            if (string.IsNullOrWhiteSpace(callerSource))
            {
                throw new InvalidProgramException("Failed to determine a command source for the caller.");
            }

            // Set up default values if not specified.
            if (source is null || string.IsNullOrWhiteSpace(source))
            {
                source = callerSource;
            }
            if (logFileDirectory is not null && !Directory.Exists(logFileDirectory))
            {
                _ = Directory.CreateDirectory(logFileDirectory);
            }
            logStyle ??= Enum.Parse<LogStyle>(configToolkit["LogStyle"] as string ?? throw new InvalidOperationException("Failed to retrieve the 'LogStyle' configuration."), ignoreCase: true);
            severity ??= LogSeverity.Info;

            // Build out the log entries and confirm whether there's anything to log.
            ReadOnlyCollection<LogEntry> logEntries = new([.. message.Where(static msg => !string.IsNullOrWhiteSpace(msg)).Select(msg => new LogEntry(dateNow, msg, severity.Value, source, scriptSection, debugMessage, callerFileName, callerSource))]);
            if (logEntries.Count is 0)
            {
                throw new InvalidOperationException("No valid log messages were provided to log.");
            }

            // Write out all messages to disk if configured/permitted to do so, one writer at a time.
            if (canLogToDisk)
            {
                lock (LogFileLock)
                {
                    using StreamWriter logFileWriter = new(Path.Join(logFileDirectory, logFileName), append: true, LogEncoding);
                    if (logStyle.Value is LogStyle.CMTrace)
                    {
                        foreach (LogEntry logEntry in logEntries)
                        {
                            logFileWriter.WriteLine(logEntry.CMTraceLogLine);
                        }
                    }
                    else
                    {
                        foreach (LogEntry logEntry in logEntries)
                        {
                            logFileWriter.WriteLine(logEntry.LegacyLogLine);
                        }
                    }
                }
            }

            // Write out all messages to host if configured/permitted to do so.
            if (hostLogStreamType is not HostLogStreamType.None)
            {
                if (hostLogStreamType is HostLogStreamType.Console || noRunspace)
                {
                    // Writing straight to the console.
                    FrozenDictionary<string, ConsoleColor> sevCols = LogSeverityColors[(int)severity];
                    bool colouredOutput = severity is not LogSeverity.Info;
                    if (colouredOutput)
                    {
                        Console.ForegroundColor = sevCols["ForegroundColor"];
                    }
                    TextWriter stdStream = severity is LogSeverity.Error
                        ? Console.Error
                        : Console.Out;
                    foreach (LogEntry logEntry in logEntries)
                    {
                        stdStream.WriteLine(logEntry.LegacyLogLine);
                    }
                    if (colouredOutput)
                    {
                        Console.ResetColor();
                    }
                }
                else if (hostLogStreamType is not HostLogStreamType.Verbose)
                {
                    // Write the host output to PowerShell's InformationStream.
                    string[] infoMessages = [.. logEntries.Select(static e => e.LegacyLogLine)];
                    ModuleDatabase.InvokeScript(WriteHostDelegate, infoMessages, LogSeverityColors[(int)severity]);
                }
                else
                {
                    // Write the host output to PowerShell's VerboseStream.
                    string[] verboseMessages = [.. logEntries.Select(static e => e.Message)];

                    // Cast so the array is one argument, not the params array.
                    ModuleDatabase.InvokeScript(severity >= LogSeverity.Warning ? WriteWarningDelegate : WriteVerboseDelegate, (object)verboseMessages);
                }
            }
            return logEntries;
        }

        /// <summary>
        /// Provides a compiled regular expression that matches file names with log-related extensions such as .log,
        /// .logx, .txt, or .out.
        /// </summary>
        /// <remarks>This regular expression can be used to identify or filter files commonly used for
        /// logging purposes based on their extensions. The match ignores case, so an extension is recognised however
        /// it is capitalised.</remarks>
        public static readonly Regex LogFileNameRegex = new(@"\.(log|logx|txt|out)$", RegexOptions.Compiled | RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase);

        /// <summary>
        /// Gets the session's default log file encoding.
        /// </summary>
        /// <remarks>A lone surrogate or other text it can't encode becomes the replacement character.</remarks>
        internal static readonly UTF8Encoding LogEncoding = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);

        /// <summary>
        /// Gets the log divider string.
        /// </summary>
        internal const string LogDivider = "-------------------------------------------------------------------------------";

        /// <summary>
        /// Lets one thread at a time write to a log file.
        /// </summary>
        /// <remarks>A deployment's log thread writes what its client sends while the script writes its own entries.</remarks>
        private static readonly Lock LogFileLock = new();

        /// <summary>
        /// Gets the log severity colors.
        /// </summary>
        private static readonly ReadOnlyCollection<FrozenDictionary<string, ConsoleColor>> LogSeverityColors = new(
        [
            FrozenDictionary.ToFrozenDictionary(new Dictionary<string, ConsoleColor>(StringComparer.Ordinal) { { "ForegroundColor", ConsoleColor.Green } }),
            FrozenDictionary.ToFrozenDictionary(new Dictionary<string, ConsoleColor>(StringComparer.Ordinal)),
            FrozenDictionary.ToFrozenDictionary(new Dictionary<string, ConsoleColor>(StringComparer.Ordinal) { { "ForegroundColor", ConsoleColor.Yellow } }),
            FrozenDictionary.ToFrozenDictionary(new Dictionary<string, ConsoleColor>(StringComparer.Ordinal) { { "ForegroundColor", ConsoleColor.Red } }),
        ]);

        /// <summary>
        /// Gets the Write-Host delegate script block.
        /// </summary>
        private static readonly ScriptBlock WriteHostDelegate = ScriptBlock.Create("$colours = $args[1]; $args[0] | & $Script:CommandTable.'Write-Host' @colours");

        /// <summary>
        /// Gets the Write-Warning delegate script block.
        /// </summary>
        private static readonly ScriptBlock WriteWarningDelegate = ScriptBlock.Create("$args[0] | & $Script:CommandTable.'Write-Warning'");

        /// <summary>
        /// Gets the Write-Verbose delegate script block.
        /// </summary>
        private static readonly ScriptBlock WriteVerboseDelegate = ScriptBlock.Create("$args[0] | & $Script:CommandTable.'Write-Verbose'");

        /// <summary>
        /// Represents a compiled regular expression used to match specific caller commands.
        /// </summary>
        /// <remarks>The regular expression matches commands in the following formats: - "Write-Log" or
        /// "Write-ADTLogEntry" - "&lt;ScriptBlock&gt;" optionally followed by "&lt;tag&gt;" This regex is optimized for performance
        /// using the <see cref="RegexOptions.Compiled"/> option.</remarks>
        private static readonly Regex CallerCommandRegex = new(@"^(Write-(Log|ADTLogEntry)|<ScriptBlock>(<\w+>)?)$", RegexOptions.Compiled | RegexOptions.ExplicitCapture);

        /// <summary>
        /// Represents a compiled regular expression used to match script block patterns.
        /// </summary>
        /// <remarks>The regular expression matches strings that begin with "&lt;ScriptBlock&gt;" and optionally
        /// include an additional tag. This is useful for identifying specific script block structures in
        /// text.</remarks>
        private static readonly Regex CallerScriptBlockRegex = new(@"^(<ScriptBlock>(<\w+>)?)$", RegexOptions.Compiled | RegexOptions.ExplicitCapture);

        /// <summary>
        /// Represents a compiled regular expression used to match caller script locations.
        /// </summary>
        /// <remarks>The regular expression matches strings that begin and end with angle brackets (e.g.,
        /// "&lt;example&gt;"). This is typically used to identify script locations in a specific format.</remarks>
        private static readonly Regex CallerScriptLocationRegex = new("^<.+>$", RegexOptions.Compiled | RegexOptions.ExplicitCapture);

        /// <summary>
        /// Represents a compiled regular expression used to match declaring types in stack frames that belong to the PSAppDeployToolkit or ADT namespaces.
        /// </summary>
        private static readonly Regex DeclaringTypeRegex = new(@"^PS(AppDeployToolkit|ADT)\..+$", RegexOptions.Compiled | RegexOptions.ExplicitCapture);
    }
}
