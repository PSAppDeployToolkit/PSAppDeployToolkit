using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PSADT.Collections;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Interop.Exceptions;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Represents a running process.
    /// </summary>
    public sealed record class RunningProcessInfo : IDisposable
    {
        /// <summary>
        /// Retrieves a list of running processes that match the specified process definitions.
        /// </summary>
        /// <remarks>This method identifies running processes by comparing their names, and their paths where a definition gives a fully qualified one, against the provided process definitions. A path is compared with the kernel's for the image and with the loader's, which keeps the junction, short name or drive the process was started through; where the process's memory cannot be read, or it has yet to load its image, the kernel's alone is used. Where a process can't be read, one a wildcard definition matches is passed over, and one a named definition matches throws. Processes that have begun exiting are skipped. A process whose command line cannot be read is described by its image alone, as one with none is.</remarks>
        /// <param name="processDefinitions">An array of <see cref="ProcessDefinition"/> objects that define the processes to search for. Each definition specifies the name to match processes by, and optionally a description for them.</param>
        /// <returns>A read-only list of <see cref="RunningProcessInfo"/> objects representing the processes that match the given definitions, or <see langword="null"/> if none do. The list is ordered by the description of the running processes. Each one holds an open handle and is the caller's to dispose of.</returns>
        /// <exception cref="ArgumentException">Thrown when the <paramref name="processDefinitions"/> parameter is null or empty.</exception>
        /// <exception cref="InvalidProgramException">Thrown when an invalid program state is encountered.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when a process a named definition matches refuses its memory to this caller.</exception>
        [SuppressMessage("Minor Code Smell", "S3236:Caller information arguments should not be provided explicitly", Justification = "This is intentional as we're testing a parameter member.")]
        public static DisposableList<RunningProcessInfo>? Get(IReadOnlyList<ProcessDefinition> processDefinitions)
        {
            // Make sure the caller passed in at least one process definition.
            if (!(processDefinitions?.Count > 0))
            {
                throw new ArgumentException("The processDefinitions parameter must contain at least one ProcessDefinition.", nameof(processDefinitions));
            }

            // Inline lambda to get the file path from the given process.
            static string? GetProcessFilePath(ValueProcess valueProcess, Dictionary<ValueProcess, string> processFilePathMap, ReadOnlyDictionary<string, string> ntPathLookupTable)
            {
                // Get the file path from the cache if we have it.
                if (processFilePathMap.TryGetValue(valueProcess, out string? filePath))
                {
                    return filePath;
                }

                // Get the file path for the process.
                try
                {
                    filePath = valueProcess.GetFilePath(ntPathLookupTable).FullName;
                }
                catch (InvalidOperationException) when (valueProcess.HasExited)
                {
                    return null;
                }

                // Cache and return the file path.
                processFilePathMap.Add(valueProcess, filePath);
                return filePath;
            }

            // Inline lambda to get the path the given process's loader has for its image, or null where it cannot be read.
            static string? GetProcessLoaderPath(ValueProcess valueProcess, Dictionary<ValueProcess, string> processLoaderPathMap)
            {
                // Get the path from the cache if we have it.
                if (processLoaderPathMap.TryGetValue(valueProcess, out string? loaderPath))
                {
                    return loaderPath;
                }

                // A 32-bit caller can only enumerate the modules of a process with the same architecture.
                if (!ProcessUtilities.CanEnumerateProcessModules(valueProcess.SafeHandle))
                {
                    return null;
                }

                // A handle of its own reads the memory and pins the identifier.
                try
                {
                    using SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_VM_READ, bInheritHandle: false, (uint)valueProcess.Id);
                    loaderPath = ProcessUtilities.GetMainModuleFileName(hProcess);
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_PARTIAL_COPY)
                {
                    // It has begun exiting, or pointed its loader's name somewhere this caller cannot copy from.
                    return null;
                }
                catch (BadImageFormatException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: (int)WIN32_ERROR.ERROR_NOACCESS })
                {
                    // Pointed somewhere nothing can read from.
                    return null;
                }

                // Return the path, caching it once the process has loaded its image.
                if (loaderPath is not null)
                {
                    processLoaderPathMap.Add(valueProcess, loaderPath);
                }
                return loaderPath;
            }

            // Inline lambda to determine whether a fully qualified definition names the given process, by the kernel's path for its image or its loader's.
            static bool IsPathMatch(ProcessDefinition processDefinition, ValueProcess valueProcess, string filePath, Dictionary<ValueProcess, string> processLoaderPathMap)
            {
                return processDefinition.IsNameMatch(filePath) || (GetProcessLoaderPath(valueProcess, processLoaderPathMap) is string loaderPath && processDefinition.IsNameMatch(loaderPath));
            }

            // Inline lambda to get the command line from the given process.
            static string[]? GetProcessArgv(ValueProcess valueProcess, string processName, string filePath, Dictionary<ValueProcess, string[]> processArgvMap)
            {
                // Get the command line from the cache if we have it.
                if (processArgvMap.TryGetValue(valueProcess, out string[]? argv))
                {
                    return argv;
                }

                // Get the command line for the process.
                string? commandLine;
                try
                {
                    commandLine = valueProcess.GetCommandLine();
                }
                catch (InvalidOperationException) when (valueProcess.HasExited)
                {
                    return null;
                }
                catch (UnauthorizedAccessException ex) when (ex.InnerException is Win32Exception { InnerException: NtStatusException ntStatusException } && ntStatusException.NtStatus == NTSTATUS.STATUS_PROCESS_IS_TERMINATING)
                {
                    // An exiting process still reads as running but has no command line left.
                    return null;
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_PARTIAL_COPY)
                {
                    // Described by its image alone when its command line can't be read.
                    commandLine = null;
                }
                catch (BadImageFormatException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: (int)WIN32_ERROR.ERROR_NOACCESS })
                {
                    // Described by its image alone when pointed somewhere nothing can read.
                    commandLine = null;
                }

                // Convert the command line into an argument array, or use the image alone where there is none.
                if (commandLine is not null && (argv = [.. CommandLineUtilities.CommandLineToArgumentList(commandLine)]).Length > 0)
                {
                    if (!argv[0].Contains(processName, StringComparison.OrdinalIgnoreCase) && !argv[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        argv = [filePath, .. argv];
                    }
                    else
                    {
                        argv[0] = filePath;
                    }
                }
                else
                {
                    argv = [filePath];
                }

                // Cache and return the command line.
                processArgvMap.Add(valueProcess, argv);
                return argv;
            }

            // Inline lambda to get the description from the given process's memory, or null where its module cannot be read.
            static string? GetProcessVersionDescription(ValueProcess valueProcess)
            {
                // The file is read instead where there is no module to read.
                try
                {
                    return ProcessVersionInfo.GetVersionInfo((uint)valueProcess.Id).FileDescription;
                }
                catch (InvalidOperationException)
                {
                    // It has yet to load its image, or has cleared its image base.
                    return null;
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_PARTIAL_COPY)
                {
                    // It has begun exiting, or pointed its loader's name somewhere this caller cannot copy from.
                    return null;
                }
                catch (BadImageFormatException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: (int)WIN32_ERROR.ERROR_NOACCESS })
                {
                    // Pointed its loader's name somewhere nothing can read from.
                    return null;
                }
            }

            // Inline lambda to get the description from the given process's version resource.
            static string GetProcessDescription(ProcessDefinition processDefinition, ValueProcess valueProcess, string processName, string filePath, bool canUseProcessVersionInfo)
            {
                // The caller's data overrides all. Failing that, try to read the data from the process, then file, falling back to the process name if need be to match 3.x semantics.
                return processDefinition.Description is string definitionDescription
                    ? string.IsNullOrWhiteSpace(definitionDescription)
                        ? throw new ArgumentException("The description in the ProcessDefinition cannot be null or whitespace.", nameof(processDefinition))
                        : definitionDescription
                    : canUseProcessVersionInfo && !valueProcess.HasExited && ProcessUtilities.CanEnumerateProcessModules(valueProcess.SafeHandle) && GetProcessVersionDescription(valueProcess) is string processVersionDescription
                    ? string.IsNullOrWhiteSpace(processVersionDescription)
                        ? throw new InvalidProgramException("The process description retrieved from the version resource cannot be null or whitespace.")
                        : processVersionDescription
                    : File.Exists(filePath) && FileVersionInfo.GetVersionInfo(filePath).FileDescription?.Trim() is { Length: > 0 } fileVersionDescription
                    ? fileVersionDescription
                    : GetFallbackDescription(processName, filePath);
            }

            // Inline lambda to return a RunningProcessInfo for a given process if it matches the definition, or null if it doesn't.
            static RunningProcessInfo? GetMatchingProcess(SystemProcessInformation systemProcess, ProcessDefinition processDefinition, bool nameIsFullyQualifiedPath, bool canUseProcessVersionInfo, ReadOnlyDictionary<string, string> ntPathLookupTable, Dictionary<ValueProcess, string> processFilePathMap, Dictionary<ValueProcess, string> processLoaderPathMap, Dictionary<ValueProcess, string[]> processArgvMap)
            {
                // Nothing to add where the process refuses this caller, or where it has gone since the snapshot.
                ValueProcess? valueProcess;
                try
                {
                    valueProcess = ValueProcess.GetProcessBySystemProcessInformation(systemProcess, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
                catch (ArgumentException)
                {
                    return null;
                }
                try
                {
                    // Nothing to add either where this is not our process, or where it has exited or begun exiting.
                    if (GetProcessFilePath(valueProcess, processFilePathMap, ntPathLookupTable) is not string filePath || (nameIsFullyQualifiedPath && !IsPathMatch(processDefinition, valueProcess, filePath, processLoaderPathMap)) || GetProcessArgv(valueProcess, systemProcess.ProcessName, filePath, processArgvMap) is not string[] argv)
                    {
                        return null;
                    }

                    // Null the process out once the record has taken it.
                    RunningProcessInfo rpi = new(valueProcess, GetProcessDescription(processDefinition, valueProcess, systemProcess.ProcessName, argv[0], canUseProcessVersionInfo), argv[0], argv.Skip(1));
                    valueProcess = null;
                    return rpi;
                }
                finally
                {
                    valueProcess?.Dispose();
                }
            }

            // Get a snapshot of all running processes, set up some caches, then find all relevant matches.
            ReadOnlyDictionary<string, string> ntPathLookupTable = FileSystemUtilities.MakeNtPathLookupTable();
            Dictionary<ValueProcess, string> processFilePathMap = new(EqualityComparer<ValueProcess>.Default);
            Dictionary<ValueProcess, string> processLoaderPathMap = new(EqualityComparer<ValueProcess>.Default);
            Dictionary<ValueProcess, string[]> processArgvMap = new(EqualityComparer<ValueProcess>.Default);
            IReadOnlyList<SystemProcessInformation> systemProcesses = SystemProcessInformation.Get();
            List<RunningProcessInfo> runningProcesses = []; HashSet<uint> describedProcesses = [];
            bool canUseProcessVersionInfo = ProcessVersionInfo.CanGet;
            try
            {
                // Loop through each process definition as it can match multiple processes.
                foreach (ProcessDefinition processDefinition in processDefinitions)
                {
                    // Pre-filter the system processes by name ahead of the main filtration.
                    bool nameIsFullyQualifiedPath = processDefinition.NameIsFullyQualifiedPath();
                    foreach (SystemProcessInformation systemProcess in systemProcesses.Where(entry => processDefinition.ProcessNameIsMatch(entry.ProcessName)))
                    {
                        // The first definition to match a process describes it; later ones pass it over.
                        if (describedProcesses.Contains(systemProcess.ProcessId))
                        {
                            continue;
                        }

                        // Only throw if the ProcessDefinition's name doesn't contain a wildcard character.
                        try
                        {
                            // This is farmed out to a static method because the use of `continue;` triggers CA2000 false positives.
                            RunningProcessInfo? runningProcess = GetMatchingProcess(systemProcess, processDefinition, nameIsFullyQualifiedPath, canUseProcessVersionInfo, ntPathLookupTable, processFilePathMap, processLoaderPathMap, processArgvMap);
                            try
                            {
                                if (runningProcess is not null)
                                {
                                    describedProcesses.Add(systemProcess.ProcessId);
                                    runningProcesses.Add(runningProcess);
                                    runningProcess = null;
                                }
                            }
                            finally
                            {
                                runningProcess?.Dispose();
                            }
                        }
                        catch (Exception) when (processDefinition.Name.Contains('*', StringComparison.Ordinal))
                        {
                            continue;
                            throw;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                foreach (RunningProcessInfo runningProcess in runningProcesses)
                {
                    runningProcess.Dispose();
                }
                ExceptionDispatchInfo.Capture(ex).Throw();
                throw;
            }

            // Return null if we've got nothing. The caller shouldn't have to manage disposal of an empty list.
            if (runningProcesses.Count is 0)
            {
                return null;
            }

            // Sorted in place, with the identifier settling any ties.
            runningProcesses.Sort(static (x, y) =>
            {
                int result = StringComparer.OrdinalIgnoreCase.Compare(x.Description, y.Description);
                if (result is not 0)
                {
                    return result;
                }
                result = StringComparer.Ordinal.Compare(x.Description, y.Description);
                return result is 0 ? x.Process.Id.CompareTo(y.Process.Id) : result;
            });
            return DisposableList<RunningProcessInfo>.TakeOwnershipOf(runningProcesses);
        }

        /// <summary>
        /// Initializes a new instance of the RunningProcessInfo class with the specified process, description, file
        /// name and argument list.
        /// </summary>
        /// <param name="process">The Process object representing the running process. Cannot be null.</param>
        /// <param name="description">A descriptive string for the process. Cannot be null or empty.</param>
        /// <param name="fileName">The file name of the executable associated with the process. Cannot be null or empty.</param>
        /// <param name="argumentList">A collection of arguments passed to the process. Any null or whitespace-only arguments are ignored.</param>
        /// <exception cref="ArgumentNullException">Thrown if description or fileName is null.</exception>
        /// <exception cref="ArgumentException">Thrown if description or fileName is empty or white space.</exception>
        private RunningProcessInfo(ValueProcess process, string description, string fileName, IEnumerable<string> argumentList)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(description);
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            Process = process;
            Description = description;
            FileNameValue = fileName;
            ArgumentListValue = new(argumentList.Where(static a => !string.IsNullOrWhiteSpace(a)));
            try
            {
                SID = process.OwnerSid;
            }
            catch (UnauthorizedAccessException)
            {
                // Some sandboxed processes allow ending but refuse their token.
                SID = null;
            }
        }

        /// <summary>
        /// Closes the handle held to the process described.
        /// </summary>
        /// <remarks>What this describes is read when the process is opened and kept, so equality and every property
        /// but <see cref="Process"/> go on answering afterwards. Two descriptions of one process therefore still
        /// match once either has been disposed of, which is what lets one be held in a hashed container.</remarks>
        public void Dispose()
        {
            Process.Dispose();
        }

        /// <summary>
        /// Gets the process associated with the running process.
        /// </summary>
        /// <remarks>Typed as the <see cref="ValueProcess"/> it is, so that a caller reaches the members reading the
        /// handle this already holds rather than the base ones, which reopen the process by its identifier.</remarks>
        public ValueProcess Process { get; }

        /// <summary>
        /// Gets the description of the running process.
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// Gets the file path of the running process.
        /// </summary>
        /// <remarks>Recorded as a path and rebuilt on each read. A <see cref="FileInfo"/> does not override
        /// equality, so holding one directly would make this record compare by reference and two descriptions of
        /// the same process would never match.</remarks>
        public FileInfo FileName => new(FileNameValue);

        /// <summary>
        /// Gets the arguments passed to the running process.
        /// </summary>
        /// <remarks>Held as a <see cref="EquatableList{T}"/> so that this record compares by the list's contents. Every collection the
        /// framework offers compares by reference, so holding one directly would make two descriptions of the same
        /// thing unequal however alike they were.</remarks>
        public IReadOnlyList<string> ArgumentList => ArgumentListValue;

        /// <summary>
        /// Gets the security identifier (SID) of the owner of the process, read from its token when the process was described.
        /// </summary>
        /// <remarks>This is <see langword="null"/> where the process refused this caller its token.</remarks>
        public SecurityIdentifier? SID { get; }

        /// <summary>
        /// The path recorded for <see cref="FileName"/>.
        /// </summary>
        private readonly string FileNameValue;

        /// <summary>
        /// The list recorded for <see cref="ArgumentList"/>.
        /// </summary>
        private readonly EquatableList<string> ArgumentListValue;

        /// <summary>
        /// Gets the description shown for a process that nothing else describes.
        /// </summary>
        /// <param name="processName">The process's name, which can be blank.</param>
        /// <param name="filePath">The process's image path.</param>
        /// <returns>The process name, or the image's file name for a blank one.</returns>
        private static string GetFallbackDescription(string processName, string filePath)
        {
            return string.IsNullOrWhiteSpace(processName) ? Path.GetFileName(filePath) : processName;
        }
    }
}
