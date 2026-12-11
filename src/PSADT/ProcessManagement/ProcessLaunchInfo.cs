using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Collections;
using PSADT.FileSystem;
using PSADT.Foundation;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.Security;
using PSADT.Utilities;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Provides options for launching a managed process.
    /// </summary>
    [DataContract]
    public sealed record class ProcessLaunchInfo
    {
        /// <summary>
        /// Initializes a new instance of the ProcessLaunchInfo class with the specified process launch parameters.
        /// </summary>
        /// <param name="filePath">The fully qualified path to the executable file to launch. Cannot be null. Unless the shell or a command
        /// line starts it, the path must be fully qualified once any environment variables are expanded.</param>
        /// <param name="argumentList">An optional collection of command-line arguments to pass to the process. If null or empty, no arguments are
        /// provided.</param>
        /// <param name="workingDirectory">The working directory for the process. If null, the process uses the current directory.</param>
        /// <param name="runAsActiveUser">Specifies the user context under which to run the process. If null, the default user context is used.</param>
        /// <param name="inheritEnvironmentVariables">true for a launch as another user to take this process's environment variables too; otherwise, false. A launch as the caller always inherits them.</param>
        /// <param name="expandEnvironmentVariables">true to expand environment variables in the file path and arguments before launching the process; otherwise,
        /// false.</param>
        /// <param name="denyUserTermination">true to prevent the user from terminating the process; otherwise, false.</param>
        /// <param name="elevatedTokenType">The type of token to start the process with. For another user, null gives an unelevated token. For
        /// this process's user, null keeps its own token, and None de-elevates an elevated caller.</param>
        /// <param name="standardInput">Optional lines to write to the process's standard input stream. If null or empty, no data is written.
        /// The lines are encoded using the specified <paramref name="streamEncoding"/> (or the default encoding if not specified).</param>
        /// <param name="useShellExecute">true to use the operating system shell to start the process; otherwise, false.</param>
        /// <param name="verb">The action to take when starting the process, such as 'runas' or 'open'. If null, the default verb is
        /// used.</param>
        /// <param name="createNoWindow">true to start the process without creating a new window; otherwise, false.</param>
        /// <param name="waitForChildProcesses">true to wait for all child processes to exit before completing; otherwise, false.</param>
        /// <param name="killChildProcessesWithParent">true to terminate all child processes when the parent process exits; otherwise, false.</param>
        /// <param name="streamEncoding">The text encoding to use for standard input, output, and error streams. If null, the default encoding is
        /// used.</param>
        /// <param name="windowStyle">The window style to use when launching the process. If null, the default window style is used.</param>
        /// <param name="priorityClass">The priority class for the new process. If null, the default priority is used.</param>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the process launch operation. If null, cancellation is not
        /// supported.</param>
        /// <param name="noTerminateOnTimeout">true to prevent the process from being terminated when a timeout occurs; otherwise, false.</param>
        /// <exception cref="ArgumentNullException">Thrown if filePath is null.</exception>
        /// <exception cref="ArgumentException">Thrown if filePath is empty or white space, or if verb or workingDirectory is given but empty or white
        /// space.</exception>
        /// <exception cref="NotSupportedException">Thrown if useShellExecute is combined with an option it can't honour, such as runAsActiveUser, any
        /// elevatedTokenType or standardInput, or if no route can get the token needed to expand environment variables for another user.</exception>
        /// <exception cref="DriveNotFoundException">Thrown if filePath is not a fully qualified path when required.</exception>
        /// <exception cref="InvalidEnumArgumentException">Thrown if priorityClass is not a priority class Windows defines.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3254:Default parameter values should not be passed as arguments", Justification = "This overload intentionally selects the internal constructor and must pass explicit defaults for the intermediate internal-only parameters.")]
        public ProcessLaunchInfo(string filePath, IEnumerable<string>? argumentList, string? workingDirectory, RunAsActiveUser? runAsActiveUser, bool inheritEnvironmentVariables, bool expandEnvironmentVariables, bool denyUserTermination, ElevatedTokenType? elevatedTokenType, IReadOnlyList<string>? standardInput, bool useShellExecute, string? verb, bool createNoWindow, bool waitForChildProcesses, bool killChildProcessesWithParent, Encoding? streamEncoding, ProcessWindowStyle? windowStyle, ProcessPriorityClass? priorityClass, CancellationToken? cancellationToken, bool noTerminateOnTimeout) : this(filePath, argumentList, workingDirectory, runAsActiveUser, inheritEnvironmentVariables, expandEnvironmentVariables, denyUserTermination, elevatedTokenType, runAsInvoker: false, uiAccess: false, bypassIfeo: false, standardInput, handlesToInherit: null, useShellExecute, verb, createNoWindow, waitForChildProcesses, killChildProcessesWithParent, streamEncoding, windowStyle, priorityClass, cancellationToken, noTerminateOnTimeout)
        {
        }

        /// <summary>
        /// Initializes a new instance of the ProcessLaunchInfo class with the specified process launch parameters.
        /// </summary>
        /// <param name="filePath">The fully qualified path to the executable file to launch. Cannot be null. Unless the shell or a command
        /// line starts it, the path must be fully qualified once any environment variables are expanded.</param>
        /// <param name="argumentList">An optional collection of command-line arguments to pass to the process. If null or empty, no arguments are
        /// provided.</param>
        /// <param name="workingDirectory">The working directory for the process. If null, the process uses the current directory.</param>
        /// <param name="runAsActiveUser">Specifies the user context under which to run the process. If null, the default user context is used.</param>
        /// <param name="inheritEnvironmentVariables">true for a launch as another user to take this process's environment variables too; otherwise, false. A launch as the caller always inherits them.</param>
        /// <param name="expandEnvironmentVariables">true to expand environment variables in the file path and arguments before launching the process; otherwise,
        /// false.</param>
        /// <param name="denyUserTermination">true to prevent the user from terminating the process; otherwise, false.</param>
        /// <param name="elevatedTokenType">The type of token to start the process with. For another user, null gives an unelevated token. For
        /// this process's user, null keeps its own token, and None de-elevates an elevated caller.</param>
        /// <param name="runAsInvoker">true to launch the process with the same token as the parent process; otherwise, false.</param>
        /// <param name="uiAccess">true to launch the process with UI access privileges; otherwise, false.</param>
        /// <param name="bypassIfeo">true to append DEBUG_ONLY_THIS_PROCESS to the process creation flags so that any IFEO debuggers are bypassed and do not interfere with the launched process; otherwise, false.</param>
        /// <param name="standardInput">Optional lines to write to the process's standard input stream. If null or empty, no data is written.
        /// The lines are encoded using the specified <paramref name="streamEncoding"/> (or the default encoding if not specified).</param>
        /// <param name="handlesToInherit">An optional collection of handles to inherit by the new process. If null, no additional handles are
        /// inherited.</param>
        /// <param name="useShellExecute">true to use the operating system shell to start the process; otherwise, false.</param>
        /// <param name="verb">The action to take when starting the process, such as 'runas' or 'open'. If null, the default verb is
        /// used.</param>
        /// <param name="createNoWindow">true to start the process without creating a new window; otherwise, false.</param>
        /// <param name="waitForChildProcesses">true to wait for all child processes to exit before completing; otherwise, false.</param>
        /// <param name="killChildProcessesWithParent">true to terminate all child processes when the parent process exits; otherwise, false.</param>
        /// <param name="streamEncoding">The text encoding to use for standard input, output, and error streams. If null, the default encoding is
        /// used.</param>
        /// <param name="windowStyle">The window style to use when launching the process. If null, the default window style is used.</param>
        /// <param name="priorityClass">The priority class for the new process. If null, the default priority is used.</param>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the process launch operation. If null, cancellation is not
        /// supported.</param>
        /// <param name="noTerminateOnTimeout">true to prevent the process from being terminated when a timeout occurs; otherwise, false.</param>
        /// <param name="removeClrLoaderVariables">true to leave out of an environment built for another user the variables that have .NET load code
        /// into the process; otherwise, false.</param>
        /// <param name="commandLine">The command line to start the process with, exactly as given, in place of one made from filePath and
        /// argumentList. Windows then finds the program from it, and filePath only describes that program. A program started this way
        /// stays in the caller's process group. A console program also shares the caller's console and standard handles, when the
        /// caller has a console.</param>
        /// <exception cref="ArgumentNullException">Thrown if filePath is null.</exception>
        /// <exception cref="ArgumentException">Thrown if filePath is empty or white space, if verb or workingDirectory is given but empty or white
        /// space, or if commandLine is given but blank or alongside an argumentList.</exception>
        /// <exception cref="NotSupportedException">Thrown if useShellExecute is combined with an option it can't honour, such as runAsActiveUser, any
        /// elevatedTokenType or standardInput, if commandLine is combined with one that builds or reroutes a command line, such as useShellExecute or runAsActiveUser,
        /// or if no route can get the token needed to expand environment variables for another user.</exception>
        /// <exception cref="DriveNotFoundException">Thrown if filePath is not a fully qualified path when required.</exception>
        /// <exception cref="InvalidEnumArgumentException">Thrown if priorityClass is not a priority class Windows defines.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD002:Avoid problematic synchronous waits", Justification = "Synchronous wait is necessary for constructor initialization.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls, even when the calling method must become async", Justification = "This is necessary here.")]
        internal ProcessLaunchInfo(string filePath, IEnumerable<string>? argumentList = null, string? workingDirectory = null, RunAsActiveUser? runAsActiveUser = null, bool inheritEnvironmentVariables = false, bool expandEnvironmentVariables = false, bool denyUserTermination = false, ElevatedTokenType? elevatedTokenType = null, bool runAsInvoker = false, bool uiAccess = false, bool bypassIfeo = false, IReadOnlyList<string>? standardInput = null, IReadOnlyList<nint>? handlesToInherit = null, bool useShellExecute = false, string? verb = null, bool createNoWindow = false, bool waitForChildProcesses = false, bool killChildProcessesWithParent = false, Encoding? streamEncoding = null, ProcessWindowStyle? windowStyle = null, ProcessPriorityClass? priorityClass = null, CancellationToken? cancellationToken = null, bool noTerminateOnTimeout = false, bool removeClrLoaderVariables = false, string? commandLine = null)
        {
            // Validate all string parameters are properly set up.
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            if (verb is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(verb);
                Verb = verb;
            }

            // An undefined priority class would set other creation flags.
            if (priorityClass is not null && !Enum.IsDefined(priorityClass.Value))
            {
                throw new InvalidEnumArgumentException(nameof(priorityClass), (int)priorityClass.Value, typeof(ProcessPriorityClass));
            }

            // Confirm we're not using incompatible options.
            if (useShellExecute)
            {
                if (runAsActiveUser?.Equals(AccountUtilities.CallerRunAsActiveUser) is false)
                {
                    throw new NotSupportedException("Cannot specify UseShellExecute while specifying a RunAsActiveUser.");
                }
                if (elevatedTokenType is not null)
                {
                    throw new NotSupportedException("Cannot specify UseShellExecute while specifying an ElevatedTokenType.");
                }
                if (runAsInvoker)
                {
                    throw new NotSupportedException("Cannot specify UseShellExecute while specifying RunAsInvoker.");
                }
                if (uiAccess)
                {
                    throw new NotSupportedException("Cannot specify UseShellExecute while specifying UIAccess.");
                }
                if (standardInput?.Count > 0)
                {
                    throw new NotSupportedException("Cannot specify UseShellExecute while specifying StandardInput.");
                }
                if (handlesToInherit?.Count > 0)
                {
                    throw new NotSupportedException("Cannot specify UseShellExecute while specifying HandlesToInherit.");
                }
            }

            // Initially set ArgumentList and FilePath, and test that the caller hasn't done something weird by quoting the path.
            ArgumentListValue = new(argumentList ?? []);
            FilePath = filePath.TrimStart('"').TrimEnd('"');
            if (string.IsNullOrWhiteSpace(FilePath))
            {
                throw new ArgumentException("The file path is blank inside its quotes.", nameof(filePath));
            }

            // A command line taken as given rules out options that build or reroute one.
            if (commandLine is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(commandLine);
                if (ArgumentListValue.Count > 0)
                {
                    throw new ArgumentException("Cannot specify an ArgumentList alongside a CommandLine.", nameof(argumentList));
                }
                if (useShellExecute)
                {
                    throw new NotSupportedException("Cannot specify a CommandLine while specifying UseShellExecute.");
                }
                if (runAsActiveUser?.Equals(AccountUtilities.CallerRunAsActiveUser) is false)
                {
                    throw new NotSupportedException("Cannot specify a CommandLine while specifying a RunAsActiveUser.");
                }
                if (elevatedTokenType is not null)
                {
                    throw new NotSupportedException("Cannot specify a CommandLine while specifying an ElevatedTokenType.");
                }
                if (uiAccess)
                {
                    throw new NotSupportedException("Cannot specify a CommandLine while specifying UIAccess.");
                }
                if (expandEnvironmentVariables)
                {
                    throw new NotSupportedException("Cannot specify a CommandLine while specifying ExpandEnvironmentVariables.");
                }
                CommandLineValue = commandLine;
            }

            // Set up all token-related variables.
            if (elevatedTokenType is not null)
            {
                ElevatedTokenType = elevatedTokenType.Value;
            }
            InheritEnvironmentVariables = inheritEnvironmentVariables;
            RunAsActiveUser = runAsActiveUser;
            BypassIfeo = bypassIfeo;
            UIAccess = uiAccess;

            // Expand out environment variables for FilePath/ArgumentList as required.
            if (ExpandEnvironmentVariables = expandEnvironmentVariables)
            {
                if (RunAsActiveUser?.Equals(AccountUtilities.CallerRunAsActiveUser) is false)
                {
                    if (!TokenManager.CanGetUserPrimaryToken(RunAsActiveUser.SessionId))
                    {
                        throw new NotSupportedException("Cannot retrieve the necessary user token as no acquisition route is available in this execution context.");
                    }
                    using SafeAccessTokenHandle hPrimaryToken = TokenManager.GetUserPrimaryTokenAsync(RunAsActiveUser).AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
                    _ = NativeMethods.CreateEnvironmentBlock(out SafeEnvironmentBlockHandle lpEnvironment, hPrimaryToken, InheritEnvironmentVariables);
                    using (lpEnvironment)
                    {
                        string ExpandEnvironmentVariables(string name)
                        {
                            // Refuse a blank and keep any spaces, like the caller's own path.
                            ArgumentException.ThrowIfNullOrWhiteSpace(name);
                            unsafe
                            {
                                fixed (char* pInputArgument = name)
                                {
                                    UNICODE_STRING pInputString = default, pOutputString = default; PInvoke.RtlInitUnicodeString(&pInputString, pInputArgument);
                                    _ = NativeMethods.RtlExpandEnvironmentStrings_U(lpEnvironment, in pInputString, ref pOutputString, out uint requiredBytes);
                                    fixed (char* pOutputArgument = new char[requiredBytes / sizeof(char)])
                                    {
                                        pOutputString = new() { Buffer = pOutputArgument, Length = 0, MaximumLength = (ushort)requiredBytes };
                                        _ = NativeMethods.RtlExpandEnvironmentStrings_U(lpEnvironment, in pInputString, ref pOutputString, out _);
                                        return new(pOutputArgument, 0, pOutputString.Length / sizeof(char));
                                    }
                                }
                            }
                        }
                        if (workingDirectory is not null)
                        {
                            ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
                            WorkingDirectoryPath = new DirectoryInfo(ExpandEnvironmentVariables(workingDirectory)).FullName;
                        }
                        ArgumentListValue = new(ArgumentList.Select(ExpandEnvironmentVariables));
                        FilePath = ExpandEnvironmentVariables(FilePath);
                    }
                }
                else
                {
                    if (workingDirectory is not null)
                    {
                        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
                        WorkingDirectoryPath = new DirectoryInfo(EnvironmentUtilities.ExpandEnvironmentVariables(workingDirectory)).FullName;
                    }
                    ArgumentListValue = new(ArgumentList.Select(EnvironmentUtilities.ExpandEnvironmentVariables));
                    FilePath = EnvironmentUtilities.ExpandEnvironmentVariables(FilePath);
                }
            }

            // Validate the file path is rooted, unless a command line names the program.
            if (!(UseShellExecute = useShellExecute) && CommandLineValue is null && !Path.IsPathFullyQualified(FilePath))
            {
                throw new DriveNotFoundException("File path must be fully qualified.");
            }

            // Create an arguments string out of our ArgumentList (ShellExecute needs this).
            Arguments = ArgumentList.Count > 1 ? CommandLineUtilities.ArgumentListToCommandLine(ArgumentList) : ArgumentList.Count > 0 ? ArgumentList[0] : null;

            // Set the WorkingDirectory if specified and not already set by environment variable expansion.
            if (WorkingDirectoryPath is null && workingDirectory is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
                WorkingDirectoryPath = new DirectoryInfo(workingDirectory).FullName;
            }

            // Determine the type of file we're launching.
            try
            {
                ImageSubsystem = ExecutableInfo.Get(FilePath).Subsystem;
            }
            catch (Exception ex) when (ex.Message is not null)
            {
                string filePathExtension = Path.GetExtension(FilePath);
                ImageSubsystem = !string.IsNullOrWhiteSpace(filePathExtension)
                    && (filePathExtension.Equals(".com", StringComparison.OrdinalIgnoreCase)
                    || filePathExtension.Equals(".bat", StringComparison.OrdinalIgnoreCase)
                    || filePathExtension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
                    ? IMAGE_SUBSYSTEM.IMAGE_SUBSYSTEM_WINDOWS_CUI
                    : IMAGE_SUBSYSTEM.IMAGE_SUBSYSTEM_WINDOWS_GUI;
            }

            // Handle the CreateNoWindow parameter.
            if (createNoWindow)
            {
                WindowStyle = ProcessWindowStyle.Hidden;
                CreateNoWindow = true;
            }

            // Handle remaining nullable parameters.
            if (windowStyle is not null)
            {
                WindowStyle = windowStyle.Value;
            }
            if (streamEncoding is not null)
            {
                StreamEncodingWebName = streamEncoding.WebName;
            }
            if (priorityClass is not null)
            {
                PriorityClass = priorityClass.Value;
            }
            if (cancellationToken is not null)
            {
                CancellationToken = cancellationToken.Value;
            }

            // Set remaining parameters.
            DenyUserTermination = denyUserTermination;
            RunAsInvoker = runAsInvoker;
            StandardInputValue = new(standardInput ?? []);
            HandlesToInheritValues = new(handlesToInherit?.Select(static h => (long)h) ?? []);
            WaitForChildProcesses = waitForChildProcesses;
            KillChildProcessesWithParent = killChildProcessesWithParent;
            NoTerminateOnTimeout = noTerminateOnTimeout;
            RemoveClrLoaderVariables = removeClrLoaderVariables;
        }

        /// <summary>
        /// Gets the file path of the process to launch.
        /// </summary>
        [DataMember]
        public readonly string FilePath;

        /// <summary>
        /// Gets the arguments to pass to the process.
        /// </summary>
        [DataMember]
        public readonly string? Arguments;

        /// <summary>
        /// Gets the arguments to pass to the process.
        /// </summary>
        /// <remarks>Held as a <see cref="EquatableList{T}"/> so that this record compares by the list's contents. Every
        /// collection the framework offers compares by reference, so holding one directly would make two of these
        /// unequal however alike they were.</remarks>
        [IgnoreDataMember]
        public IReadOnlyList<string> ArgumentList => ArgumentListValue;

        /// <summary>
        /// Gets the working directory of the process.
        /// </summary>
        [IgnoreDataMember]
        public DirectoryInfo? WorkingDirectory => WorkingDirectoryPath is string workingDirectoryPath ? new(workingDirectoryPath) : null;

        /// <summary>
        /// Gets the username to use when starting the process.
        /// </summary>
        [DataMember]
        public readonly RunAsActiveUser? RunAsActiveUser;

        /// <summary>
        /// Gets the type of token to start the process with. None also de-elevates an elevated caller.
        /// </summary>
        [DataMember]
        public readonly ElevatedTokenType? ElevatedTokenType;

        /// <summary>
        /// Gets whether a launch as another user takes this process's environment variables too. A launch as the caller always inherits them.
        /// </summary>
        [DataMember]
        public readonly bool InheritEnvironmentVariables;

        /// <summary>
        /// Indicates whether environment variables in the input should be expanded.
        /// </summary>
        [DataMember]
        public readonly bool ExpandEnvironmentVariables;

        /// <summary>
        /// Indicates whether user termination is denied.
        /// </summary>
        [DataMember]
        public readonly bool DenyUserTermination;

        /// <summary>
        /// Indicates whether the process runs with its creator's own token, rather than the elevation its manifest asks for.
        /// </summary>
        [DataMember]
        public readonly bool RunAsInvoker;

        /// <summary>
        /// Indicates whether the process should be started with UI access privileges.
        /// </summary>
        /// <remarks>UI access allows the process to interact with higher-privileged windows, such as
        /// those running as administrator. This is typically required for accessibility tools or applications that need
        /// to interact with secure desktop elements.</remarks>
        [DataMember]
        public readonly bool UIAccess;

        /// <summary>
        /// Appends DEBUG_ONLY_THIS_PROCESS to the process creation flags so that any IFEO debuggers are bypassed and do not interfere with the launched process.
        /// </summary>
        [DataMember]
        public readonly bool BypassIfeo;

        /// <summary>
        /// Gets the lines to write to the process's standard input stream.
        /// </summary>
        /// <remarks>Each string in the collection is written as a separate line, encoded using <see cref="StreamEncoding"/>.</remarks>
        [IgnoreDataMember]
        public IReadOnlyList<string> StandardInput => StandardInputValue;

        /// <summary>
        /// Gets an optional collection of handles that the child process should inherit.
        /// When specified, a STARTUPINFOEX structure with PROC_THREAD_ATTRIBUTE_HANDLE_LIST is used.
        /// </summary>
        [IgnoreDataMember]
        public IReadOnlyList<nint> HandlesToInherit => new ReadOnlyCollection<nint>(HandlesToInheritValues?.Select(static h => (nint)h) is IEnumerable<nint> handlesToInheritValues ? [.. handlesToInheritValues] : []);

        /// <summary>
        /// Gets a value indicating whether to use the shell to execute the process.
        /// </summary>
        [DataMember]
        public readonly bool UseShellExecute;

        /// <summary>
        /// Gets the verb to use when starting the process.
        /// </summary>
        [DataMember]
        public readonly string? Verb;

        /// <summary>
        /// Gets a value indicating whether to create a new window for the process.
        /// </summary>
        [DataMember]
        public readonly bool CreateNoWindow;

        /// <summary>
        /// Gets a value indicating whether the process should wait for child processes to exit before completing.
        /// </summary>
        [DataMember]
        public readonly bool WaitForChildProcesses;

        /// <summary>
        /// Gets a value indicating whether any child processes spawned with the parent should terminate when the parent closes.
        /// </summary>
        [DataMember]
        public readonly bool KillChildProcessesWithParent;

        /// <summary>
        /// Gets the encoding type to use when parsing stdout/stderr text.
        /// </summary>
        [IgnoreDataMember]
        public Encoding StreamEncoding => Encoding.GetEncoding(StreamEncodingWebName);

        /// <summary>
        /// Gets the window style of the process.
        /// </summary>
        [DataMember]
        public readonly ProcessWindowStyle? WindowStyle;

        /// <summary>
        /// Gets the priority class of the process.
        /// </summary>
        [DataMember]
        public readonly ProcessPriorityClass? PriorityClass;

        /// <summary>
        /// Gets the cancellation token to cancel the process.
        /// </summary>
        [IgnoreDataMember]
        public readonly CancellationToken? CancellationToken;

        /// <summary>
        /// Gets whether to not end the process upon CancellationToken expiring.
        /// </summary>
        [DataMember]
        public readonly bool NoTerminateOnTimeout;

        /// <summary>
        /// Gets whether to leave out of an environment built for another user the variables that have .NET load code into the
        /// process, as that user can set them.
        /// </summary>
        [DataMember]
        public readonly bool RemoveClrLoaderVariables;

        /// <summary>
        /// Gets the subsystem required to run the image.
        /// </summary>
        [DataMember]
        public readonly IMAGE_SUBSYSTEM ImageSubsystem;

        /// <summary>
        /// Gets a value indicating whether a job object is required for the process launch. A job object is required if either <see cref="WaitForChildProcesses"/> or <see cref="KillChildProcessesWithParent"/> is set to true.
        /// </summary>
        internal bool RequiresJobObject => WaitForChildProcesses || KillChildProcessesWithParent;

        /// <summary>
        /// Gets the program to name when creating the process, which is none when the command line names it.
        /// </summary>
        internal string? ApplicationName => CommandLineValue is null ? FilePath : null;

        /// <summary>
        /// Gets whether the process is started with a command line taken as given.
        /// </summary>
        internal bool HasCommandLine => CommandLineValue is not null;

        /// <summary>
        /// Generates the command-line string representation for the current configuration.
        /// </summary>
        /// <remarks>This method uses default options when generating the command-line. To customize the
        /// output, use the overload that accepts parameters.</remarks>
        /// <returns>A string containing the command-line arguments constructed from the current settings.</returns>
        public string MakeCommandLine()
        {
            return MakeCommandLine(nullTerminated: false);
        }

        /// <summary>
        /// Creates a command-line string for the process, optionally appending a null terminator.
        /// </summary>
        /// <param name="nullTerminated">Specifies whether the resulting command-line string should be null-terminated. Set to <see langword="true"/>
        /// to append a null character at the end; otherwise, <see langword="false"/>.</param>
        /// <returns>A string containing the command-line representation of the process, including the file path and any
        /// arguments, or the command line the launch was given as it stands. If <paramref name="nullTerminated"/> is
        /// <see langword="true"/>, the string will end with a null character.</returns>
        internal string MakeCommandLine(bool nullTerminated)
        {
            return CommandLineValue is not null
                ? $"{CommandLineValue}{(nullTerminated ? '\0' : null)}"
                : $"\"{FilePath}\"{(!string.IsNullOrWhiteSpace(Arguments) ? $" {Arguments}" : null)}{(nullTerminated ? '\0' : null)}";
        }

        /// <summary>
        /// Gets a value indicating whether the application is a command-line interface (CLI) application.
        /// </summary>
        internal bool IsCliApplication()
        {
            return ImageSubsystem is not IMAGE_SUBSYSTEM.IMAGE_SUBSYSTEM_WINDOWS_GUI;
        }

        /// <summary>
        /// The working directory's resolved path, which is what actually gets serialized.
        /// </summary>
        /// <remarks>
        /// <see cref="DirectoryInfo"/> is not a data contract, and unlike on .NET Framework it is no
        /// longer serializable through <see cref="ISerializable"/> either,
        /// so a DataMember of that type makes the whole class unserializable on .NET. The path is stored
        /// instead and the directory rebuilt on access, the same way handles and the stream encoding are
        /// stored in a serializable form here. It is resolved to a full path on the way in so that a
        /// relative working directory still resolves against the directory current when the launch
        /// information was created rather than whenever it is next read.
        /// </remarks>
        [DataMember]
        private readonly string? WorkingDirectoryPath;

        /// <summary>
        /// The values of the handles the child process should inherit, which is what actually gets serialized.
        /// </summary>
        [DataMember]
        private readonly EquatableList<long>? HandlesToInheritValues;

        /// <summary>
        /// Gets the encoding web name string for serialization.
        /// </summary>
        [DataMember]
        private readonly string StreamEncodingWebName = Encoding.Default.WebName;

        /// <summary>
        /// The list recorded for <see cref="ArgumentList"/>.
        /// </summary>
        [DataMember]
        private readonly EquatableList<string> ArgumentListValue;

        /// <summary>
        /// The list recorded for <see cref="StandardInput"/>.
        /// </summary>
        [DataMember]
        private readonly EquatableList<string> StandardInputValue;

        /// <summary>
        /// The command line the launch was given to start as it stands, if any.
        /// </summary>
        [DataMember]
        private readonly string? CommandLineValue;
    }
}
