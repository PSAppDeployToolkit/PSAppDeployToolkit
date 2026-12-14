using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using PSADT.AccountManagement;
using PSADT.DeviceManagement;
using PSADT.FileSystem;
using PSADT.Foundation;
using PSADT.Interop;
using PSADT.ProcessManagement;
using PSADT.TerminalServices;
using PSADT.WindowsInstaller;
using PSAppDeployToolkit.Logging;
using PSAppDeployToolkit.Utilities;
using Windows.Win32.Storage.FileSystem;

namespace PSAppDeployToolkit.Foundation
{
    /// <summary>
    /// Represents a deployment session.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0053:Make class or record sealed", Justification = "This class is intended to be inheritable.")]
    public class DeploymentSession
    {
        #region Constructors.


        /// <summary>
        /// Initializes a new instance of the <see cref="DeploymentSession"/> class.
        /// </summary>
        /// <param name="parameters">All parameters from Open-ADTSession.</param>
        /// <param name="noExitOnClose">Indicates that the shell shouldn't exit on the last session closure.</param>
        /// <param name="compatibilityMode">Indicates whether compatibility mode is enabled.</param>
        /// <exception cref="ApplicationException">Thrown if the session can't be set up, with what stopped it as the inner exception. The
        /// session is closed first. A <see cref="NotSupportedException"/> closes it with the deferral exit code. One is raised when
        /// the session needs an interactive user it can't have. Anything else closes it with 60008.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1505:Avoid unmaintainable code", Justification = "This is unfortunately unavoidable.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "This exception type is fine here.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3366:\"this\" should not be exposed from constructors", Justification = "This is deliberate, unfortunately.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0014:Do not raise System.ApplicationException type", Justification = "This exception type is fine here.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There's no zero value for this enum.")]
        public DeploymentSession(IReadOnlyDictionary<string, object>? parameters = null, bool? noExitOnClose = null, bool? compatibilityMode = null)
        {
            try
            {
                #region Initialization


                // Establish initial variable values.
                EnvironmentTable adtEnv = ModuleDatabase.GetEnvironment();
                bool forceProcessDetection = false;
                bool writtenDivider = false;

                // Pre-cache reused environment variables.
                string appDeployToolkitName = adtEnv.AppDeployToolkitName;
                string appDeployMainScriptVersion = adtEnv.AppDeployMainScriptVersion.ToString();
                bool isProcessUserInteractive = adtEnv.IsProcessUserInteractive;
                Regex invalidChars = adtEnv.InvalidFileNameCharsRegexPattern;
                RunAsActiveUser? runAsActiveUser = adtEnv.RunAsActiveUser;
                string currentLanguage = adtEnv.CurrentLanguage;
                Architecture envOSArchitecture = adtEnv.EnvOSArchitecture;
                NTAccount processNtAccount = adtEnv.ProcessNTAccount;

                // Set up constant values for the lifetime of the deployment session.
                ConfigLogPath = new(ModuleDatabase.GetConfigValue<string>("Toolkit", "LogPath"));
                LogStyle = Enum.Parse<LogStyle>(ModuleDatabase.GetConfigValue<string>("Toolkit", "LogStyle"), ignoreCase: true);
                LogMaxHistory = ModuleDatabase.GetConfigValue<int>("Toolkit", "LogMaxHistory");
                CompressLogs = ModuleDatabase.GetConfigValue<bool>("Toolkit", "CompressLogs");
                LogWriteToHost = ModuleDatabase.GetConfigValue<bool>("Toolkit", "LogWriteToHost");
                LogHostOutputToStdStreams = ModuleDatabase.GetConfigValue<bool>("Toolkit", "LogHostOutputToStdStreams");
                DefaultExitCode = ModuleDatabase.GetConfigValue<int>("UI", "DefaultExitCode");
                DeferExitCode = ModuleDatabase.GetConfigValue<int>("UI", "DeferExitCode");

                // Set up date and time backwards compatibility variables for the deployment session.
                CurrentDate = CurrentDateTime.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
                CurrentTime = CurrentDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

                // Set up other variable values based on incoming dictionary.
                if (parameters?.Count > 0)
                {
                    if (parameters.TryGetValue("DeploymentType", out object? paramValue))
                    {
                        DeploymentType = (DeploymentType)paramValue;
                    }
                    if (parameters.TryGetValue("DeployMode", out paramValue))
                    {
                        DeployMode = (DeployMode)paramValue;
                    }
                    if (parameters.TryGetValue("SuppressRebootPassThru", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.SuppressRebootPassThru;
                    }
                    if (parameters.TryGetValue("TerminalServerMode", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.TerminalServerMode;
                    }
                    if (parameters.TryGetValue("DisableLogging", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.DisableLogging;
                    }
                    if (parameters.TryGetValue("AppVendor", out paramValue))
                    {
                        AppVendor = (string)paramValue;
                    }
                    if (parameters.TryGetValue("AppName", out paramValue))
                    {
                        AppName = (string)paramValue;
                    }
                    if (parameters.TryGetValue("AppVersion", out paramValue))
                    {
                        AppVersion = (string)paramValue;
                    }
                    if (parameters.TryGetValue("AppArch", out paramValue))
                    {
                        AppArch = (string)paramValue;
                    }
                    if (parameters.TryGetValue("AppLang", out paramValue))
                    {
                        AppLang = (string)paramValue;
                    }
                    if (parameters.TryGetValue("AppRevision", out paramValue))
                    {
                        AppRevision = (string)paramValue;
                    }
                    if (parameters.TryGetValue("AppSuccessExitCodes", out paramValue))
                    {
                        AppSuccessExitCodes = new ReadOnlyCollection<int>((int[])paramValue);
                    }
                    if (parameters.TryGetValue("AppRebootExitCodes", out paramValue))
                    {
                        AppRebootExitCodes = new ReadOnlyCollection<int>((int[])paramValue);
                    }
                    if (parameters.TryGetValue("AppProcessesToClose", out paramValue))
                    {
                        AppProcessesToClose = new ReadOnlyCollection<ProcessDefinition>((ProcessDefinition[])paramValue);
                    }
                    if (parameters.TryGetValue("AppScriptVersion", out paramValue))
                    {
                        AppScriptVersion = (Version)paramValue;
                    }
                    if (parameters.TryGetValue("AppScriptDate", out paramValue))
                    {
                        AppScriptDate = (DateTime)paramValue;
                    }
                    if (parameters.TryGetValue("AppScriptAuthor", out paramValue))
                    {
                        AppScriptAuthor = (string)paramValue;
                    }
                    if (parameters.TryGetValue("DeployAppScriptFriendlyName", out paramValue))
                    {
                        DeployAppScriptFriendlyName = (string)paramValue;
                    }
                    if (parameters.TryGetValue("DeployAppScriptVersion", out paramValue))
                    {
                        DeployAppScriptVersion = (Version)paramValue;
                    }
                    if (parameters.TryGetValue("DeployAppScriptParameters", out paramValue))
                    {
                        DeployAppScriptParameters = new ReadOnlyDictionary<string, object>((Dictionary<string, object>)paramValue);
                    }
                    if (parameters.TryGetValue("DeployAppScriptSessionState", out paramValue))
                    {
                        DeployAppScriptSessionState = (SessionState)paramValue;
                    }
                    if (parameters.TryGetValue("ScriptDirectory", out paramValue))
                    {
                        ScriptDirectory = new ReadOnlyCollection<DirectoryInfo>([.. ((string[])paramValue).Select(static d => new DirectoryInfo(d))]);
                    }
                    if (parameters.TryGetValue("DirFiles", out paramValue))
                    {
                        DirFiles = new((string)paramValue);
                    }
                    if (parameters.TryGetValue("DirSupportFiles", out paramValue))
                    {
                        DirSupportFiles = new((string)paramValue);
                    }
                    if (parameters.TryGetValue("DefaultMsiFile", out paramValue))
                    {
                        DefaultMsiFile = new((string)paramValue);
                    }
                    if (parameters.TryGetValue("DefaultMstFile", out paramValue))
                    {
                        DefaultMstFile = new((string)paramValue);
                    }
                    if (parameters.TryGetValue("DefaultMspFiles", out paramValue))
                    {
                        DefaultMspFiles = new ReadOnlyCollection<FileInfo>([.. ((string[])paramValue).Select(static f => new FileInfo(f))]);
                    }
                    if (parameters.TryGetValue("DisableDefaultMsiProcessList", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.DisableDefaultMsiProcessList;
                    }
                    if (parameters.TryGetValue("ForceMsiDetection", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.ForceMsiDetection;
                    }
                    if (parameters.TryGetValue("ForceWimDetection", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.ForceWimDetection;
                    }
                    if (parameters.TryGetValue("NoSessionDetection", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.NoSessionDetection;
                    }
                    if (parameters.TryGetValue("NoOobeDetection", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.NoOobeDetection;
                    }
                    if (parameters.TryGetValue("NoProcessDetection", out paramValue))
                    {
                        if ((SwitchParameter)paramValue)
                        {
                            Settings |= DeploymentSettings.NoProcessDetection;
                        }
                        else
                        {
                            forceProcessDetection = true;
                        }
                    }
                    if (parameters.TryGetValue("ProcessInteractivityDetection", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.ProcessInteractivityDetection;
                    }
                    if (parameters.TryGetValue("ExitWithMsiCodes", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.ExitWithMsiCodes;
                    }
                    if (parameters.TryGetValue("AllowWowProcess", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.AllowWowProcess;
                    }
                    if (parameters.TryGetValue("RequireAdmin", out paramValue) && (SwitchParameter)paramValue)
                    {
                        Settings |= DeploymentSettings.RequireAdmin;
                    }
                    if (parameters.TryGetValue("InstallTitle", out paramValue))
                    {
                        InstallTitle = (string)paramValue;
                    }
                    if (parameters.TryGetValue("InstallName", out paramValue))
                    {
                        InstallName = (string)paramValue;
                    }
                    if (parameters.TryGetValue("LogName", out paramValue))
                    {
                        LogName = (string)paramValue;
                    }
                }
                if (noExitOnClose is true)
                {
                    Settings |= DeploymentSettings.NoExitOnClose;
                }


                #endregion Initialization
                #region DetectDefaultWim


                // If the default frontend hasn't been modified, and there's not already a mounted WIM file, check for WIM files and modify the install accordingly.
                // Check the extension exactly to skip matches through short names.
                if ((string.IsNullOrWhiteSpace(AppName) || (Settings & DeploymentSettings.ForceWimDetection) is DeploymentSettings.ForceWimDetection) && DirFiles?.GetFiles("*", SearchOption.TopDirectoryOnly).Where(static f => f.Extension.Equals(".wim", StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: > 0 } wimFiles)
                {
                    // Mount the WIM file and reset DirFiles to the mount point.
                    WriteInitialDivider(ref writtenDivider);
                    FileInfo wimFile = new(wimFiles[0].FullName);
                    WriteLogEntry($"Discovered Zero-Config WIM file [{wimFile}].");
                    DirWimMountPath = new(Path.Join(DirFiles.FullName, Path.GetRandomFileName()));
                    ModuleDatabase.InvokeScript(ScriptBlock.Create("& $Script:CommandTable.'Mount-ADTWimFile' -ImagePath $args[0] -Path $args[1] -Index 1"), wimFile, DirWimMountPath);
                    AddMountedWimFile(wimFile); DirFiles = DirWimMountPath;
                    WriteLogEntry($"Successfully mounted WIM file to [{DirWimMountPath}].");

                    // Subst the new DirFiles path to eliminate any potential path length issues.
                    IReadOnlyList<DriveInfo> usedLetters = adtEnv.EnvLogicalDrives;
                    if (DriveLetters.FirstOrDefault(l => !usedLetters.Any(u => string.Equals(u.Name, l.Name, StringComparison.OrdinalIgnoreCase))) is DriveInfo availLetter)
                    {
                        WriteLogEntry($"Creating substitution drive [{availLetter}] for [{DirFiles}].");
                        _ = NativeMethods.DefineDosDevice(0, availLetter.Name, DirFiles.FullName);
                        DirFiles = availLetter.RootDirectory; DirFilesSubstDrive = availLetter;
                    }
                    WriteLogEntry($"Using [{DirFiles}] as the base DirFiles directory.");
                }


                #endregion DetectDefaultWim
                #region DetectDefaultMsi


                // If the default frontend hasn't been modified, check for MSI / MST and modify the install accordingly.
                if (string.IsNullOrWhiteSpace(AppName) || (Settings & DeploymentSettings.ForceMsiDetection) is DeploymentSettings.ForceMsiDetection)
                {
                    // Find the first MSI file in the Files folder and use that as our install.
                    if (DefaultMsiFile is null)
                    {
                        // Only proceed if the Files directory is set.
                        if (DirFiles is not null)
                        {
                            // If we have a specific architecture MSI file, use that. Otherwise, use the first MSI file found.
                            FileInfo[] msiFiles = [.. DirFiles.GetFiles("*", SearchOption.TopDirectoryOnly).Where(static f => f.Extension.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))];
                            if (msiFiles.FirstOrDefault(f => f.Name.EndsWith($".{envOSArchitecture}.msi", StringComparison.OrdinalIgnoreCase)) is FileInfo msiFile)
                            {
                                DefaultMsiFile = msiFile;
                            }
                            else if (msiFiles.Length > 0)
                            {
                                DefaultMsiFile = msiFiles[0];
                            }
                        }
                    }
                    else if (!Path.IsPathFullyQualified(DefaultMsiFile.ToString()) && DirFiles is not null)
                    {
                        DefaultMsiFile = new(Path.Join(DirFiles.FullName, DefaultMsiFile.ToString()));
                    }

                    // If we have a default MSI file, proceed further with the Zero-Config configuration.
                    if (DefaultMsiFile is not null)
                    {
                        WriteInitialDivider(ref writtenDivider);
                        WriteLogEntry($"Discovered Zero-Config MSI installation file [{DefaultMsiFile}].");

                        // Discover if there is a zero-config MST file.
                        if (DefaultMstFile is null)
                        {
                            string mstFile = Path.ChangeExtension(DefaultMsiFile.FullName, "mst");
                            if (File.Exists(mstFile))
                            {
                                DefaultMstFile = new(mstFile);
                            }
                        }
                        else if (!Path.IsPathFullyQualified(DefaultMstFile.ToString()) && DirFiles is not null)
                        {
                            DefaultMstFile = new(Path.Join(DirFiles.FullName, DefaultMstFile.ToString()));
                        }
                        if (DefaultMstFile is not null)
                        {
                            WriteLogEntry($"Discovered Zero-Config MST installation file [{DefaultMstFile}].");
                        }

                        // Discover if there are zero-config MSP files. Name multiple MSP files in alphabetical order to control order in which they are installed.
                        if (DefaultMspFiles.Count is 0)
                        {
                            if (DirFiles is not null)
                            {
                                DefaultMspFiles = new ReadOnlyCollection<FileInfo>([.. DirFiles.GetFiles("*", SearchOption.TopDirectoryOnly).Where(static f => f.Extension.EndsWith(".msp", StringComparison.OrdinalIgnoreCase))]);
                            }
                        }
                        else if (DirFiles is not null && DefaultMspFiles.Any(static f => !Path.IsPathFullyQualified(f.ToString())))
                        {
                            DefaultMspFiles = new ReadOnlyCollection<FileInfo>([.. DefaultMspFiles.Select(f => !Path.IsPathFullyQualified(f.ToString()) ? new(Path.Join(DirFiles!.FullName, f.ToString())) : f)]);
                        }
                        if (DefaultMspFiles.Count > 0)
                        {
                            WriteLogEntry($"Discovered Zero-Config MSP installation file(s) [{string.Join(", ", DefaultMspFiles)}].");
                        }

                        // Generate list of MSI executables for use with Show-ADTInstallationWelcome.
                        if ((Settings & DeploymentSettings.DisableDefaultMsiProcessList) is not DeploymentSettings.DisableDefaultMsiProcessList)
                        {
                            ProcessDefinition[] msiExecList = [.. (DefaultMstFile is not null ? MsiUtilities.GetMsiTableColumnValues(DefaultMsiFile.FullName, "File", 3, [DefaultMstFile.FullName]) : MsiUtilities.GetMsiTableColumnValues(DefaultMsiFile.FullName, "File", 3)).Where(static p => (p as string)?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) is true).Select(static p => new ProcessDefinition(Path.GetFileNameWithoutExtension(((string)p).Split(['|'], StringSplitOptions.RemoveEmptyEntries)[^1])))];
                            if (msiExecList.Length > 0)
                            {
                                AppProcessesToClose = new ReadOnlyCollection<ProcessDefinition>([.. AppProcessesToClose.Concat(msiExecList).GroupBy(static p => p.Name, StringComparer.OrdinalIgnoreCase).Select(static g => g.First())]);
                                WriteLogEntry($"MSI Executable List [{string.Join(", ", msiExecList.Select(static p => p.Name))}].");
                            }
                        }

                        // Update our app variables with new values.
                        IReadOnlyDictionary<string, object> msiProps = (DefaultMstFile is not null ? MsiUtilities.GetMsiTableDictionary(DefaultMsiFile.FullName, "Property", 1, 2, [DefaultMstFile.FullName]) : MsiUtilities.GetMsiTableDictionary(DefaultMsiFile.FullName, "Property", 1, 2))!;
                        if (string.IsNullOrWhiteSpace(AppVendor))
                        {
                            AppVendor = (string?)msiProps["Manufacturer"];
                        }
                        if (string.IsNullOrWhiteSpace(AppName))
                        {
                            AppName = (string?)msiProps["ProductName"];
                        }
                        if (string.IsNullOrWhiteSpace(AppVersion))
                        {
                            AppVersion = (string?)msiProps["ProductVersion"];
                        }
                        WriteLogEntry($"App Vendor [{msiProps["Manufacturer"]}].");
                        WriteLogEntry($"App Name [{msiProps["ProductName"]}].");
                        WriteLogEntry($"App Version [{msiProps["ProductVersion"]}].");
                        Settings |= DeploymentSettings.UseDefaultMsi;
                    }
                }


                #endregion DetectDefaultMsi
                #region SetAppProperties


                // Set up sample variables if Dot Sourcing the script, app details have not been specified.
                if (string.IsNullOrWhiteSpace(AppName))
                {
                    AppName = appDeployToolkitName;

                    if (!string.IsNullOrWhiteSpace(AppVendor))
                    {
                        AppVendor = null;
                    }
                    if (string.IsNullOrWhiteSpace(AppVersion))
                    {
                        AppVersion = appDeployMainScriptVersion;
                    }
                    if (string.IsNullOrWhiteSpace(AppLang))
                    {
                        AppLang = currentLanguage;
                    }
                    if (string.IsNullOrWhiteSpace(AppRevision))
                    {
                        AppRevision = "01";
                    }
                }


                #endregion SetAppProperties
                #region SetInstallProperties


                // Build the Installation Title.
                if (string.IsNullOrWhiteSpace(InstallTitle))
                {
                    InstallTitle = $"{((Settings & DeploymentSettings.UseDefaultMsi) is not DeploymentSettings.UseDefaultMsi ? $"{AppVendor} " : null)}{AppName} {AppVersion}".Trim();
                }
                InstallTitle = DoubleSpaceRegex.Replace(InstallTitle, " ");

                // Build the Installation Name.
                if (InstallName is null || string.IsNullOrWhiteSpace(InstallName))
                {
                    InstallName = $"{((Settings & DeploymentSettings.UseDefaultMsi) is not DeploymentSettings.UseDefaultMsi ? $"{AppVendor}_" : null)}{AppName}_{AppVersion}_{AppArch}_{AppLang}_{AppRevision}";
                }
                InstallName = invalidChars.Replace(DoubleUnderscoreRegex.Replace(InstallName.Trim('_').Replace(" ", newValue: null, StringComparison.Ordinal), "_"), string.Empty);
                if (InstallName.Trim('.').Length is 0)
                {
                    // An empty or all-dot name would point at the deferral history's own key or above.
                    throw new ArgumentException($"The install name [{InstallName}] holds nothing a file or registry key name can keep.", nameof(parameters));
                }

                // Set the Defer History registry path.
                RegKeyDeferBase = $@"{ModuleDatabase.GetConfigValue<string>("Toolkit", "RegPath")}\{appDeployToolkitName}\DeferHistory";
                RegKeyDeferHistory = $@"{RegKeyDeferBase}\{InstallName}";


                #endregion SetInstallProperties
                #region InitLogging


                // Generate log paths from our installation properties.
                if (CompressLogs)
                {
                    // If the temp log folder already exists from a previous ZIP operation, then delete all files in it to avoid issues.
                    DirectoryInfo logTempFolder = new(Path.Join(adtEnv.EnvTemp.FullName, $"{InstallName}_{DeploymentType}"));
                    if (logTempFolder.Exists)
                    {
                        logTempFolder.Delete(recursive: true);
                    }

                    // Only SYSTEM, Administrators and the caller may use the new folder.
                    DirectorySecurity logTempFolderSecurity = new();
                    logTempFolderSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                    logTempFolderSecurity.AddAccessRule(new(AccountUtilities.LocalSystemSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                    logTempFolderSecurity.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, domainSid: null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                    logTempFolderSecurity.AddAccessRule(new(AccountUtilities.CallerSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                    LogPath = FileSystemUtilities.CreateNewDirectory(logTempFolder.FullName, logTempFolderSecurity);
                }
                else
                {
                    LogPath = !ConfigLogPath.Exists ? new(Directory.CreateDirectory(ConfigLogPath.FullName).FullName) : ConfigLogPath;
                }

                // Append subfolder path if configured to do so.
                if (ModuleDatabase.GetConfigValue<bool>("Toolkit", "LogToHierarchy"))
                {
                    // Internal helper to strip what a folder name can't carry, giving nothing for a blank or dots-only level.
                    string? GetHierarchyLevel(string? value)
                    {
                        string level = invalidChars.Replace(value ?? string.Empty, string.Empty);
                        return !string.IsNullOrWhiteSpace(level) && level.Trim('.', ' ').Length > 0 ? level : null;
                    }

                    // Create the hierarchical log path based on vendor, app name and version before checking whether we need to clean up old log folders.
                    string? nameLevel = GetHierarchyLevel(AppName); string? versionLevel = GetHierarchyLevel(AppVersion);
                    string?[] hierarchyLevels = [GetHierarchyLevel(AppVendor), nameLevel, versionLevel];
                    LogPath = new(Directory.CreateDirectory(Path.Join(LogPath.FullName, string.Join('\\', hierarchyLevels.OfType<string>()))).FullName);

                    // Old versions are pruned only when the app and version levels are both there.
                    if (nameLevel is not null && versionLevel is not null)
                    {
                        // Check how many hierarchy levels to keep based on configuration.
                        DirectoryInfo[] hierarchyDirectories = [.. LogPath.Parent!.GetDirectories().Where(d => !d.FullName.Equals(LogPath.FullName, StringComparison.OrdinalIgnoreCase)).OrderBy(static d => d.CreationTimeUtc)];
                        int logMaxHierarchy = ModuleDatabase.GetConfigValue<int>("Toolkit", "LogMaxHierarchy");
                        int hierarchyDirectoriesCount = hierarchyDirectories.Length;
                        if (hierarchyDirectoriesCount > logMaxHierarchy)
                        {
                            foreach (DirectoryInfo directory in hierarchyDirectories.Take(hierarchyDirectoriesCount - logMaxHierarchy))
                            {
                                // A folder that can't be removed now is left for a later session.
                                try
                                {
                                    directory.Delete(recursive: true);
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                {
                                    WriteLogEntry($"Failed to remove the previous version's log folder [{directory.FullName}]: {ex.Message}", LogSeverity.Warning);
                                }
                            }
                        }
                    }
                }
                else if (ModuleDatabase.GetConfigValue<bool>("Toolkit", "LogToSubfolder"))
                {
                    LogPath = new(Directory.CreateDirectory(Path.Join(LogPath.FullName, $"{InstallName}_{DeploymentType}")).FullName);
                }

                // Establish whether the caller owns the configured log path. This mirrors the redirection Import-ADTConfig performs, so that the file name matches wherever the path ended up.
                bool callerOwnsLogPath = ModuleDatabase.GetConfigValue<bool>("Toolkit", "PathsBasedOnSystemContext") ? AccountUtilities.CallerIsLocalSystem : AccountUtilities.CallerIsAdmin;

                // Generate the log filename to use. Append the username unless the caller owns the log path, since everybody else lacks the rights to modify files within it that belong to other users.
                string logUserSuffix = !callerOwnsLogPath ? $"_{adtEnv.EnvUserName}" : string.Empty;
                DefaultLogName = invalidChars.Replace($"{InstallName}_{SubstitutionPlaceholder}_{DeploymentType}{logUserSuffix}.log", string.Empty);
                ArchiveNamePrefix = invalidChars.Replace($"{InstallName}_{DeploymentType}{logUserSuffix}", string.Empty);
                LogName = !string.IsNullOrWhiteSpace(LogName) ? invalidChars.Replace(LogName, string.Empty) : NewLogFileName(appDeployToolkitName, fileNameOnly: true);
                FileInfo logFile = new(Path.Join(LogPath.FullName, LogName));
                int logMaxSize = ModuleDatabase.GetConfigValue<int>("Toolkit", "LogMaxSize");
                bool logFileSizeExceeded = logFile.Exists && (logMaxSize > 0) && ((logFile.Length / 1_048_576.0) > logMaxSize);

                // Check if log file needs to be rotated.
                if ((logFile.Exists && !ModuleDatabase.GetConfigValue<bool>("Toolkit", "LogAppend")) || logFileSizeExceeded)
                {
                    try
                    {
                        // Get new log file path.
                        string logFileNameOnly = Path.GetFileNameWithoutExtension(LogName);
                        string logFileExtension = LogUtilities.LogFileNameRegex.Match(LogName).Value;
                        string logFileTimestamp = DateTime.Now.ToString("O").Split('.')[0].Replace(":", newValue: null, StringComparison.Ordinal);
                        string archiveLogFileName = $"{logFileNameOnly}_{logFileTimestamp}{logFileExtension}";
                        string archiveLogFilePath = Path.Join(LogPath.FullName, archiveLogFileName);

                        // Note the rotation in the log about to be archived too.
                        if (logFileSizeExceeded)
                        {
                            _ = WriteLogEntry([$"Maximum log file size [{logMaxSize.ToString(CultureInfo.InvariantCulture)} MB] reached. Rename log file to [{archiveLogFileName}]."], debugMessage: false, LogSeverity.Warning, logFileDirectory: !DisableLogging ? LogPath.FullName : null, logFileName: !DisableLogging ? LogName : null);
                        }

                        // Rename the file.
                        logFile.MoveTo(archiveLogFilePath);

                        // Start new log file and log message about archiving the old log file.
                        if (logFileSizeExceeded)
                        {
                            WriteLogEntry($"Previous log file was renamed to [{archiveLogFileName}] because maximum log file size of [{logMaxSize.ToString(CultureInfo.InvariantCulture)} MB] was reached.", LogSeverity.Warning);
                        }

                        // Get this log's own timestamped archives, oldest first.
                        Regex archiveLogFileNameRegex = new($"^{Regex.Escape(logFileNameOnly)}_[0-9]{{4}}-[0-9]{{2}}-[0-9]{{2}}T[0-9]{{6}}{Regex.Escape(logFileExtension)}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                        FileInfo[] logFiles = [.. LogPath.GetFiles($"{logFileNameOnly}_*{logFileExtension}").Where(f => archiveLogFileNameRegex.IsMatch(f.Name)).OrderBy(static f => f.LastWriteTimeUtc)];
                        int logFilesCount = logFiles.Length;

                        // Keep only the max number of log files.
                        if (logFilesCount > LogMaxHistory)
                        {
                            foreach (FileInfo file in logFiles.Take(logFilesCount - LogMaxHistory))
                            {
                                file.Delete();
                            }
                        }
                    }
                    catch (Exception ex) when (ex.Message is not null)
                    {
                        WriteLogEntry($"Failed to rotate the log file [{logFile}]: {ex}", LogSeverity.Error);
                    }
                }

                // Flush our log buffer out to disk.
                if (!DisableLogging && LogBuffer.Count > 0)
                {
                    using StreamWriter logFileWriter = new(Path.Join(LogPath.FullName, LogName), append: true, LogUtilities.LogEncoding);
                    foreach (string line in LogStyle is LogStyle.CMTrace ? LogBuffer.Select(static o => o.CMTraceLogLine) : LogBuffer.Select(static o => o.LegacyLogLine))
                    {
                        logFileWriter.WriteLine(line);
                    }
                }
                LogFileOpened = true;

                // Open log file with commencement message.
                WriteInitialDivider(ref writtenDivider);
                WriteLogEntry($"[{InstallName}] {CultureInfo.InvariantCulture.TextInfo.ToLower(DeploymentType.ToString())} started.");


                #endregion InitLogging
                #region LogScriptInfo


                // Announce provided deployment script info.
                if (AppScriptVersion is not null)
                {
                    WriteLogEntry($"[{InstallName}] script version is [{AppScriptVersion}].");
                }
                if ((AppScriptDate?.ToString("O").Split('T')[0] is string appScriptDate) && !"2000-12-31".Equals(appScriptDate, StringComparison.Ordinal))
                {
                    WriteLogEntry($"[{InstallName}] script date is [{appScriptDate}].");
                }
                if (!string.IsNullOrWhiteSpace(AppScriptAuthor) && !"<author name>".Equals(AppScriptAuthor, StringComparison.Ordinal))
                {
                    WriteLogEntry($"[{InstallName}] script author is [{AppScriptAuthor}].");
                }
                if (!string.IsNullOrWhiteSpace(DeployAppScriptFriendlyName))
                {
                    if (DeployAppScriptVersion is not null)
                    {
                        WriteLogEntry($"[{DeployAppScriptFriendlyName}] script version is [{DeployAppScriptVersion}].");
                    }
                    if (DeployAppScriptParameters.Count > 0)
                    {
                        WriteLogEntry($"The following parameters were passed to [{DeployAppScriptFriendlyName}]: [{CommandLineUtilities.ArgumentListToCommandLine(PowerShellUtilities.ConvertBoundParametersToArgumentList(DeployAppScriptParameters))}].");
                    }
                }
                ModuleDirectories moduleDirectories = ModuleDatabase.GetDirectories();
                WriteLogEntry($"[{appDeployToolkitName}] module version is [{appDeployMainScriptVersion}].");
                WriteLogEntry($"[{appDeployToolkitName}] module imported in [{ModuleDatabase.GetImportDuration().TotalSeconds.ToString(CultureInfo.InvariantCulture)}] seconds.");
                WriteLogEntry($"[{appDeployToolkitName}] module initialized in [{ModuleDatabase.GetInitDuration().TotalSeconds.ToString(CultureInfo.InvariantCulture)}] seconds.");
                WriteLogEntry($"[{appDeployToolkitName}] module path is ['{adtEnv.AppDeployToolkitPath}'].");
                if (moduleDirectories.Config is { Count: > 0 } configDirectories)
                {
                    WriteLogEntry($"[{appDeployToolkitName}] config path is ['{string.Join("', '", configDirectories)}'].");
                }
                if (moduleDirectories.Strings is { Count: > 0 } stringDirectories)
                {
                    WriteLogEntry($"[{appDeployToolkitName}] string path is ['{string.Join("', '", stringDirectories)}'].");
                }

                // Test and warn if this toolkit was started with ServiceUI anywhere as a parent process.
                if (CallerProcessInfo.UsingServiceUI)
                {
                    WriteLogEntry($"[{appDeployToolkitName}] was started with ServiceUI as a parent process. This is no longer required with PSAppDeployToolkit 4.1.x or higher and will be forbidden in a later release.", LogSeverity.Warning);
                }

                // Announce session instantiation mode.
                if (compatibilityMode is true)
                {
                    WriteLogEntry([$"[{appDeployToolkitName}] session mode is [Compatibility]. This mode is for the transition of v3.x scripts and is not for new development.", "Information on how to migrate this script to Native mode is available at [https://psappdeploytoolkit.com/]."], LogSeverity.Warning);
                }
                else
                {
                    WriteLogEntry($"[{appDeployToolkitName}] session mode is [Native].");
                }


                #endregion LogScriptInfo
                #region LogSystemInfo


                // Report on all determined system info.
                WriteLogEntry($"Computer Name is [{adtEnv.EnvComputerNameFQDN}].");
                WriteLogEntry($"Current User is [{processNtAccount}].");
                WriteLogEntry($"OS Version is [{adtEnv.EnvOSName} {envOSArchitecture} {adtEnv.EnvOSVersion}].");
                WriteLogEntry($"OS Type is [{adtEnv.EnvOSProductTypeName}].");
                if (adtEnv.EnvHardwareType is string envHardwareType)
                {
                    WriteLogEntry($"Hardware Platform is [{envHardwareType}].");
                }
                WriteLogEntry($"Current Culture is [{adtEnv.Culture}], language is [{currentLanguage}] and UI language is [{adtEnv.CurrentUILanguage}].");
                WriteLogEntry($"PowerShell Host is [{adtEnv.EnvHost.Name}] with version [{adtEnv.EnvHostVersion}].");
                WriteLogEntry($"PowerShell Version is [{adtEnv.EnvPSVersion} {adtEnv.PSArchitecture}].");
                WriteLogEntry($"PowerShell Process Path is [{adtEnv.EnvPSProcessPath}].");
                if (adtEnv.EnvCLRVersion is Version envCLRVersion)
                {
                    WriteLogEntry($"PowerShell CLR (.NET) version is [{envCLRVersion}].");
                }


                #endregion LogSystemInfo
                #region LogUserInfo


                // Perform checks that need to factor in user context.
                if (adtEnv.UsersLoggedOn is { Count: > 0 } usersLoggedOn)
                {
                    // Log details for all currently logged on users.
                    WriteLogEntry($"The following users are logged on to the system: [{string.Join(", ", usersLoggedOn.Select(static u => u.Value))}].");
                    WriteLogEntry($"Session information for all logged on users:{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, adtEnv.LoggedOnUserSessions.Select(static s => s + Environment.NewLine)).TrimEnd()}", writeHost: false);

                    // Check if the current process is running in the context of one of the logged on users.
                    if (adtEnv.CurrentLoggedOnUserSession is SessionInfo CurrentLoggedOnUserSession)
                    {
                        WriteLogEntry($"Current process is running with user account [{processNtAccount}] under logged on user session for [{CurrentLoggedOnUserSession.NTAccount}].");
                    }
                    else
                    {
                        WriteLogEntry($"Current process is running under a system account [{processNtAccount}].");
                    }

                    // Display account and session details for the account running as the console user (user with control of the physical monitor, keyboard, and mouse).
                    if (adtEnv.CurrentConsoleUserSession is SessionInfo CurrentConsoleUserSession)
                    {
                        WriteLogEntry($"The following user is the console user [{CurrentConsoleUserSession.NTAccount}] (user with control of physical monitor, keyboard, and mouse).");
                    }
                    else
                    {
                        WriteLogEntry("There is no console user logged on (user with control of physical monitor, keyboard, and mouse).");
                    }

                    // Display the account that will be used to execute commands in the user session when toolkit is running under the SYSTEM account.
                    if (runAsActiveUser is not null)
                    {
                        WriteLogEntry($"The active logged on user who will receive UI elements is [{runAsActiveUser.NTAccount}].");
                    }
                }
                else
                {
                    WriteLogEntry("No users are logged on to the system.");
                }


                #endregion LogUserInfo
                #region LogLanguageInfo


                // Log which language's UI messages are loaded from the config file
                WriteLogEntry($"The current execution context has a primary UI language of [{adtEnv.UICulture}].");

                // Advise whether the UI language was overridden.
                if (ModuleDatabase.TryGetConfigValue("UI", "LanguageOverride", out string? languageOverride))
                {
                    WriteLogEntry($"The config file was configured to override the detected primary UI language with the following UI language: [{languageOverride}].");
                }
                WriteLogEntry($"The following locale was used to import UI messages from the strings.psd1 files: [{ModuleDatabase.GetLanguage()}].");


                #endregion LogLanguageInfo
                #region PerformConfigMgrTests


                // Check if script is running from a SCCM Task Sequence.
                if (adtEnv.RunningTaskSequence)
                {
                    WriteLogEntry("Detected that the deployment script is running within a ConfigMgr task sequence.");
                }
                else if (adtEnv.RunningDeployrTaskSequence)
                {
                    WriteLogEntry("Detected that the deployment script is running within a DeployR task sequence.");
                }


                #endregion PerformConfigMgrTests
                #region SetDeploymentProperties


                // Check if the device has completed the OOBE or not.
                bool deployModeChanged = false;
                if ((Environment.OSVersion.Version >= new Version(10, 0, 16299, 0)) && !DeviceUtilities.IsOOBEComplete())
                {
                    // No "deployment has already been changed" branch here, unlike the checks below.
                    if (DeployMode is not DeployMode.Auto)
                    {
                        WriteLogEntry($"Detected OOBE in progress but deployment mode was explicitly set to [{DeployMode}].");
                    }
                    else if ((Settings & DeploymentSettings.NoOobeDetection) is not DeploymentSettings.NoOobeDetection)
                    {
                        WriteLogEntry($"Detected OOBE in progress, changing deployment mode to [{DeployMode = DeployMode.NonInteractive}].");
                        deployModeChanged = true;
                    }
                    else
                    {
                        WriteLogEntry("Detected OOBE in progress but toolkit is configured to not adjust deployment mode.");
                    }
                }
                else if (SystemProcessInformation.Enumerate().Where(static spi => spi.ProcessName.Equals("WWAHost", StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: > 0 } wwaHostProcesses)
                {
                    // If WWAHost is running, the device might be within the User ESP stage. But first, confirm whether the device is in Autopilot.
                    WriteLogEntry("The WWAHost process is running, checking ESP User Account setup phase.");
                    if (runAsActiveUser?.SID is SecurityIdentifier userSid)
                    {
                        if (wwaHostProcesses.Any(p => p.SessionId == runAsActiveUser.SessionId))
                        {
                            PSObject? fsRegData = ModuleDatabase.GetSessionState().InvokeProvider.Property.Get([$@"Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Enrollments\*\FirstSync\{userSid}"], providerSpecificPickList: null, literalPath: false).FirstOrDefault();
                            if (fsRegData is not null)
                            {
                                if (fsRegData.Properties["IsSyncDone"]?.Value is null or 0)
                                {
                                    if (deployModeChanged)
                                    {
                                        WriteLogEntry($"The ESP User Account Setup phase is still in progress but deployment has already been changed to [{DeployMode}]");
                                    }
                                    else if (DeployMode is not DeployMode.Auto)
                                    {
                                        WriteLogEntry($"The ESP User Account Setup phase is still in progress but deployment mode was explicitly set to [{DeployMode}].");
                                    }
                                    else if ((Settings & DeploymentSettings.NoOobeDetection) is not DeploymentSettings.NoOobeDetection)
                                    {
                                        WriteLogEntry($"The ESP User Account Setup phase is still in progress, changing deployment mode to [{DeployMode = DeployMode.NonInteractive}].");
                                        deployModeChanged = true;
                                    }
                                    else
                                    {
                                        WriteLogEntry("The ESP User Account Setup phase is still in progress but toolkit is configured to not adjust deployment mode.");
                                    }
                                }
                                else
                                {
                                    WriteLogEntry("The ESP User Account Setup phase is already complete.");
                                }
                            }
                            else
                            {
                                WriteLogEntry($"Could not find any FirstSync information for SID [{userSid}].");
                            }
                        }
                        else
                        {
                            WriteLogEntry("There are no WWAHost processes running for the currently logged on user");
                        }
                    }
                    else
                    {
                        WriteLogEntry("The device currently has no users logged on.");
                    }
                }
                else
                {
                    WriteLogEntry("Device has completed the OOBE and toolkit is not running with an active ESP in progress.");
                }

                // Perform session 0 evaluation.
                if (adtEnv.SessionZero)
                {
                    if (deployModeChanged)
                    {
                        WriteLogEntry($"Session 0 detected but deployment has already been changed to [{DeployMode}]");
                    }
                    else if (DeployMode is not DeployMode.Auto)
                    {
                        WriteLogEntry($"Session 0 detected but deployment mode was explicitly set to [{DeployMode}].");
                    }
                    else if ((Settings & DeploymentSettings.NoSessionDetection) is not DeploymentSettings.NoSessionDetection)
                    {
                        // If the process is not able to display a UI, enable silent mode.
                        if ((Settings & DeploymentSettings.ProcessInteractivityDetection) is DeploymentSettings.ProcessInteractivityDetection && !isProcessUserInteractive)
                        {
                            WriteLogEntry($"Session 0 detected, process not running in user interactive mode; deployment mode set to [{DeployMode = DeployMode.Silent}].");
                            deployModeChanged = true;
                        }
                        else if (runAsActiveUser is null)
                        {
                            // If there's no users logged on but we're interactive anyway, don't change the DeployMode.
                            if (!isProcessUserInteractive)
                            {
                                WriteLogEntry($"Session 0 detected, no users logged on and process not running in user interactive mode; deployment mode set to [{DeployMode = DeployMode.Silent}].");
                                deployModeChanged = true;
                            }
                            else
                            {
                                WriteLogEntry("Session 0 detected, no users logged on but process running in user interactive mode.");
                            }
                        }
                        else
                        {
                            WriteLogEntry("Session 0 detected, user(s) logged on to interact if required.");
                        }
                    }
                    else
                    {
                        WriteLogEntry("Session 0 detected but toolkit is configured to not adjust deployment mode.");
                    }
                }
                else
                {
                    WriteLogEntry("Session 0 not detected, toolkit running as non-SYSTEM user account.");
                }

                // Evaluate processes to close if they're specified.
                if (AppProcessesToClose.Count > 0 || forceProcessDetection)
                {
                    if (deployModeChanged)
                    {
                        WriteLogEntry($"The processes ['{string.Join("', '", AppProcessesToClose.Select(static p => p.Name))}'] were specified as requiring closure but deployment has already been changed to [{DeployMode}]");
                    }
                    else if (DeployMode is not DeployMode.Auto)
                    {
                        WriteLogEntry($"The processes ['{string.Join("', '", AppProcessesToClose.Select(static p => p.Name))}'] were specified as requiring closure but deployment mode was explicitly set to [{DeployMode}].");
                    }
                    else if ((Settings & DeploymentSettings.NoProcessDetection) is not DeploymentSettings.NoProcessDetection)
                    {
                        if (AppProcessesToClose.Count is 0 || RunningProcessInfo.Get(AppProcessesToClose) is not { Count: > 0 } runningProcesses)
                        {
                            if (AppProcessesToClose.Count > 0)
                            {
                                WriteLogEntry($"The processes ['{string.Join("', '", AppProcessesToClose.Select(static p => p.Name))}'] were specified as requiring closure but none were running, changing deployment mode to [{DeployMode = DeployMode.Silent}].");
                            }
                            else
                            {
                                WriteLogEntry($"No processes were specified as requiring closure and -NoProcessDetection was explicitly set to false, changing deployment mode to [{DeployMode = DeployMode.Silent}].");
                            }
                            deployModeChanged = true;
                        }
                        else
                        {
                            using (runningProcesses)
                            {
                                WriteLogEntry($"The processes ['{string.Join("', '", runningProcesses.Select(static p => p.Process.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase))}'] were found to be running and will require closure.");
                            }
                        }
                    }
                    else
                    {
                        WriteLogEntry($"The processes ['{string.Join("', '", AppProcessesToClose.Select(static p => p.Name))}'] were specified as requiring closure but toolkit is configured to not adjust deployment mode.");
                    }
                }
                else if (DeployAppScriptVersion is null || DeployAppScriptVersion >= new Version(4, 2, 0))
                {
                    if (deployModeChanged)
                    {
                        WriteLogEntry($"No processes were specified as requiring closure but deployment has already been changed to [{DeployMode}]");
                    }
                    else if (DeployMode is not DeployMode.Auto)
                    {
                        WriteLogEntry($"No processes were specified as requiring closure but deployment mode was explicitly set to [{DeployMode}].");
                    }
                    else if ((Settings & DeploymentSettings.NoProcessDetection) is not DeploymentSettings.NoProcessDetection)
                    {
                        WriteLogEntry($"No processes were specified as requiring closure, changing deployment mode to [{DeployMode = DeployMode.Silent}].");
                        deployModeChanged = true;
                    }
                    else
                    {
                        WriteLogEntry("No processes were specified as requiring closure but toolkit is configured to not adjust deployment mode.");
                    }
                }
                else
                {
                    WriteLogEntry("No processes were specified as requiring closure, not adjusting DeployMode as DeployAppScriptVersion is less than [4.2.0].");
                }

                // If we're in NonInteractive mode but can't show any UI elements, then set the deployment mode to Silent.
                if (DeployMode is DeployMode.NonInteractive && runAsActiveUser is null && !isProcessUserInteractive)
                {
                    WriteLogEntry("The deployment is set to NonInteractive but there are no suitable logged on users available and this process is running non-interactively, changing deployment mode to Silent.");
                    DeployMode = DeployMode.Silent;
                }

                // If we're still in Auto mode, then set the deployment mode to Interactive.
                if (DeployMode is DeployMode.Auto)
                {
                    DeployMode = DeployMode.Interactive;
                }

                // Set Deploy Mode switches.
                WriteLogEntry($"Deployment is running in [{DeployMode}] mode.");
                if (DeployMode is DeployMode.Silent)
                {
                    Settings |= DeploymentSettings.NonInteractive;
                    Settings |= DeploymentSettings.Silent;
                }
                else if (DeployMode is DeployMode.NonInteractive)
                {
                    Settings |= DeploymentSettings.NonInteractive;
                }

                // Check deployment type (install/uninstall).
                WriteLogEntry($"Deployment type is [{DeploymentType}].");


                #endregion SetDeploymentProperties
                #region TestSessionViability


                // Check current permissions and exit if not running with Administrator rights.
                if ((Settings & DeploymentSettings.RequireAdmin) is DeploymentSettings.RequireAdmin && !AccountUtilities.CallerIsAdmin)
                {
                    throw new UnauthorizedAccessException("This deployment requires administrative permissions and the current user is not an Administrator, or PowerShell is not elevated. Please re-run the deployment script as an Administrator and try again.");
                }

                // Throw if the process is 32-bit on a 64-bit OS.
                if (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess && (Settings & DeploymentSettings.AllowWowProcess) is not DeploymentSettings.AllowWowProcess)
                {
                    throw new InvalidOperationException("The current PowerShell process is 32-bit on a 64-bit operating system. Please run the deployment script in a 64-bit PowerShell process.");
                }

                // Check if the caller explicitly wants interactivity but we can't do it.
                if (DeployMode is not DeployMode.Silent && runAsActiveUser is null && !isProcessUserInteractive)
                {
                    throw new NotSupportedException("This deployment explicitly requires interactivity, however there are no suitable logged on users available and this process is running non-interactively.");
                }


                #endregion TestSessionViability
                #region Finalization


                // If terminal server mode was specified, change the installation mode to support it.
                if (TerminalServerMode)
                {
                    if (!OperatingSystemInfo.Current.IsTerminalServer)
                    {
                        WriteLogEntry("The [-TerminalServerMode] parameter was specified but system is not a terminal server.", LogSeverity.Warning);
                    }
                    else
                    {
                        ModuleDatabase.InvokeScript(ScriptBlock.Create("& $Script:CommandTable.'Enable-ADTTerminalServerInstallMode'"));
                    }
                }

                // Export session's public variables to the user's scope.
                if (compatibilityMode is true)
                {
                    if (DeployAppScriptSessionState is not SessionState sessionState)
                    {
                        throw new InvalidOperationException("SessionState is not available to set compatibility mode variables.");
                    }
                    foreach (PropertyInfo property in typeof(DeploymentSession).GetProperties(BindingFlags.Instance | BindingFlags.Public))
                    {
                        sessionState.PSVariable.Set(new(property.Name, property.GetValue(this)));
                    }
                    Settings |= DeploymentSettings.CompatibilityMode;
                }


                #endregion Finalization
            }
            catch (Exception ex)
            {
                WriteLogEntry(ex.Message, LogSeverity.Error);
                SetExitCode(ex is NotSupportedException ? DeferExitCode : 60008);
                Environment.ExitCode = Close();
                throw new ApplicationException("Failure occurred while instantiating new deployment session.", ex);
            }
        }


        #endregion Constructors.
        #region Public methods.


        /// <summary>
        /// Closes the session and releases resources.
        /// </summary>
        /// <param name="exitMessage">An optional exit message to use when closing the session.</param>
        /// <returns>The exit code.</returns>
        /// <exception cref="ObjectDisposedException">Thrown if this method is called after the session has already been closed.</exception>
        /// <exception cref="InvalidProgramException">Thrown if the last exit code is not available.</exception>
        public int Close(string? exitMessage = null)
        {
            // Throw if this object has already been disposed.
            if ((Settings & DeploymentSettings.Disposed) is DeploymentSettings.Disposed)
            {
                throw new ObjectDisposedException(nameof(DeploymentSession), "This object has already been disposed.");
            }

            // If terminal server mode was specified, revert the installation mode to support it.
            if (TerminalServerMode)
            {
                ModuleDatabase.InvokeScript(ScriptBlock.Create("& $Script:CommandTable.'Disable-ADTTerminalServerInstallMode'"));
            }

            // Finalise the exit code before the closing message is built.
            DeploymentStatus deploymentStatus = GetDeploymentStatus();
            bool restartPassThru = deploymentStatus is DeploymentStatus.RestartRequired && !SuppressRebootPassThru;
            if (deploymentStatus is not DeploymentStatus.FastRetry and not DeploymentStatus.Error)
            {
                if (!restartPassThru)
                {
                    ExitCode = 0;
                }
                else if ((Settings & DeploymentSettings.ExitWithMsiCodes) is DeploymentSettings.ExitWithMsiCodes)
                {
                    ExitCode = 3010;
                }
            }

            // Process resulting exit code.
            string deployString = string.Create(CultureInfo.InvariantCulture, $"{(!string.IsNullOrWhiteSpace(InstallName) ? $"[{InstallName}] {DeploymentType.ToString().ToLowerInvariant()}" : $"{ModuleDatabase.GetEnvironment().AppDeployToolkitName} deployment")} {SubstitutionPlaceholder} in [{(DateTime.UtcNow - CurrentDateTime.ToUniversalTime()).TotalSeconds}] seconds with exit code [{ExitCode}]{(exitMessage is not null && !string.IsNullOrWhiteSpace(exitMessage) ? $": {exitMessage.TrimEnd('.')}" : null)}.");
            switch (deploymentStatus)
            {
                case DeploymentStatus.FastRetry:
                    {
                        WriteLogEntry(deployString.Replace(SubstitutionPlaceholder, "was deferred", StringComparison.Ordinal), LogSeverity.Warning);
                        break;
                    }

                case DeploymentStatus.Error:
                    {
                        WriteLogEntry(deployString.Replace(SubstitutionPlaceholder, "failed", StringComparison.Ordinal), LogSeverity.Error);
                        break;
                    }

                case DeploymentStatus.RestartRequired:
                case DeploymentStatus.Complete:
                default:
                    {
                        WriteLogEntry(deployString.Replace(SubstitutionPlaceholder, "completed", StringComparison.Ordinal), LogSeverity.Success);
                        if (restartPassThru)
                        {
                            WriteLogEntry("A restart has been flagged as required.", LogSeverity.Warning);
                        }
                        ResetDeferHistory();
                        break;
                    }
            }

            // Update the module's last tracked exit code.
            if (ModuleDatabase.GetLastExitCode() is null || ExitCode is not 0)
            {
                ModuleDatabase.SetLastExitCode(ExitCode);
            }

            // Clean up state and write out a log divider to indicate the end of logging.
            RemoveSubstDrive();
            DismountWimFiles();
            WriteLogDivider();
            Settings |= DeploymentSettings.Disposed;

            // Compress log files if configured to do so before returning the exit code to the caller.
            if (CompressLogs)
            {
                // Archive the log files to zip format and then delete the temporary logs folder.
                string destArchiveFileName = $"{ArchiveNamePrefix}_{CurrentDateTime.ToString("O").Split('.')[0].Replace(":", newValue: null, StringComparison.Ordinal)}.zip";
                try
                {
                    // A folder that can't be made is an archive failure like any other.
                    DirectoryInfo destArchiveFilePath = new(Directory.CreateDirectory(ConfigLogPath.FullName).FullName);

                    // Get this deployment's own archives by exact name, oldest first.
                    Regex archiveFileNameRegex = new($"^{Regex.Escape(ArchiveNamePrefix)}_[0-9]{{4}}-[0-9]{{2}}-[0-9]{{2}}T[0-9]{{6}}\\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    FileInfo[] archiveFiles = [.. destArchiveFilePath.GetFiles($"{ArchiveNamePrefix}_*.zip").Where(f => archiveFileNameRegex.IsMatch(f.Name)).OrderBy(static f => f.LastWriteTimeUtc)];

                    // Compression of the log files, before any older archive is given up for it.
                    FileSystemUtilities.CreateZipFromDirectory(LogPath, Path.Join(destArchiveFilePath.FullName, destArchiveFileName));

                    // Later entries go to the host alone.
                    Volatile.Write(ref LogArchived, true);

                    // Keep only the max number of archive files, counting the one just created.
                    int archiveFilesCount = archiveFiles.Length + 1;
                    if (archiveFilesCount > LogMaxHistory)
                    {
                        foreach (FileInfo file in archiveFiles.Take(archiveFilesCount - LogMaxHistory))
                        {
                            file.Delete();
                        }
                    }
                    LogPath.Delete(recursive: true);
                }
                catch (Exception ex) when (ex.Message is not null)
                {
                    WriteLogEntry($"Failed to manage archive file [{destArchiveFileName}]: {ex}", LogSeverity.Error);
                }
            }
            return ModuleDatabase.GetLastExitCode() ?? throw new InvalidProgramException("The last exit code is not available.");
        }

        /// <summary>
        /// Writes a log entry with detailed parameters.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="debugMessage">Whether it is a debug message.</param>
        /// <param name="severity">The severity level.</param>
        /// <param name="source">The source of the log entry.</param>
        /// <param name="scriptSection">The script section.</param>
        /// <param name="logFileDirectory">The log file directory.</param>
        /// <param name="logFileName">The log file name.</param>
        /// <param name="logStyle">The type of log.</param>
        /// <param name="hostLogStreamType">What stream to write the message to.</param>
        /// <returns>The entries written, one for each message that isn't blank. A debug message left unlogged gives none.</returns>
        /// <exception cref="ArgumentException">Thrown if source, scriptSection, logFileDirectory or logFileName is given but blank.</exception>
        /// <exception cref="InvalidOperationException">Thrown if every message is blank and would be logged, or if the configuration has no
        /// Toolkit section.</exception>
        public IReadOnlyList<LogEntry> WriteLogEntry(IReadOnlyList<string> message, bool debugMessage, LogSeverity? severity = null, string? source = null, string? scriptSection = null, string? logFileDirectory = null, string? logFileName = null, LogStyle? logStyle = null, HostLogStreamType? hostLogStreamType = null)
        {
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
            // Note where the session's own entries go, for the entries a client sends.
            string sessionSection = InstallPhase;
            bool sessionLogsToDisk = !DisableLogging && LogFileOpened && !Volatile.Read(ref LogArchived);
            string? sessionDirectory = sessionLogsToDisk ? LogPath?.FullName : null;
            string? sessionName = sessionLogsToDisk ? LogName : null;
            Volatile.Write(ref ClientScriptSection, sessionSection);
            Volatile.Write(ref ClientLogFileDirectory, sessionDirectory);
            Volatile.Write(ref ClientLogFileName, sessionName);
            IReadOnlyList<LogEntry> logEntries = LogUtilities.WriteLogEntry(message, hostLogStreamType ?? GetHostLogStreamTypeMode(), debugMessage, severity, source, scriptSection ?? sessionSection, logFileDirectory ?? sessionDirectory, logFileName ?? sessionName, logStyle ?? LogStyle);
            lock (LogBufferLock)
            {
                LogBuffer.AddRange(logEntries);
            }
            return logEntries;
        }

        /// <summary>
        /// Writes a log entry with a message array.
        /// </summary>
        /// <param name="message">The log message array.</param>
        public void WriteLogEntry(IReadOnlyList<string> message)
        {
            _ = WriteLogEntry(message, debugMessage: false);
        }

        /// <summary>
        /// Writes a log entry with a message array.
        /// </summary>
        /// <param name="message">The log message array.</param>
        /// <param name="severity">The severity level.</param>
        public void WriteLogEntry(IReadOnlyList<string> message, LogSeverity severity)
        {
            _ = WriteLogEntry(message, debugMessage: false, severity);
        }

        /// <summary>
        /// Writes a log entry with a single message.
        /// </summary>
        /// <param name="message">The log message.</param>
        public void WriteLogEntry(string message)
        {
            _ = WriteLogEntry([message], debugMessage: false);
        }

        /// <summary>
        /// Writes a log entry with a single message and severity.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="severity">The severity level.</param>
        public void WriteLogEntry(string message, LogSeverity severity)
        {
            _ = WriteLogEntry([message], debugMessage: false, severity);
        }

        /// <summary>
        /// Writes a log entry with a single message, severity, and source.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="severity">The severity level.</param>
        /// <param name="source">The source of the message.</param>
        public void WriteLogEntry(string message, LogSeverity severity, string source)
        {
            _ = WriteLogEntry([message], debugMessage: false, severity, source);
        }

        /// <summary>
        /// Writes a log entry with a single message and host write option.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="writeHost">Whether to write to the host.</param>
        public void WriteLogEntry(string message, bool writeHost)
        {
            _ = WriteLogEntry([message], debugMessage: false, hostLogStreamType: GetHostLogStreamTypeMode(writeHost));
        }

        /// <summary>
        /// Gets a read-only copy of the current log entries in the log buffer.
        /// </summary>
        /// <returns>A read-only list of <see cref="LogEntry"/> objects holding the log entries at the time of the call. The list is empty
        /// if no log entries are present.</returns>
        public IReadOnlyList<LogEntry> GetLogBuffer()
        {
            lock (LogBufferLock)
            {
                return new ReadOnlyCollection<LogEntry>([.. LogBuffer]);
            }
        }

        /// <summary>
        /// Gets the deferral history.
        /// </summary>
        /// <returns>The deferral history.</returns>
        public DeferHistory? GetDeferHistory()
        {
            if (string.IsNullOrWhiteSpace(RegKeyDeferHistory) || !TestDeferHistoryPath())
            {
                return null;
            }
            WriteLogEntry("Getting deferral history...");
            if (ModuleDatabase.GetSessionState().InvokeProvider.Property.Get([RegKeyDeferHistory], providerSpecificPickList: null, literalPath: true).FirstOrDefault() is not PSObject history)
            {
                return null;
            }
            DateTime? deferDeadline = history.Properties["DeferDeadline"]?.Value is string deferDeadlineString ? ParseDeferDeadline(deferDeadlineString) : null;
            uint? deferTimesRemaining = history.Properties["DeferTimesRemaining"]?.Value switch
            {
                int deferTimesRemainingInt => (uint)deferTimesRemainingInt,
                uint deferTimesRemainingUInt => deferTimesRemainingUInt,
                string deferTimesRemainingString when uint.TryParse(deferTimesRemainingString, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint deferTimesRemainingParsed) => deferTimesRemainingParsed,
                _ => null,
            };
            DateTime? deferRunIntervalLastTime = history.Properties["DeferRunIntervalLastTime"]?.Value is string deferRunIntervalLastTimeString ? DateTime.Parse(deferRunIntervalLastTimeString, CultureInfo.InvariantCulture) : null;
            TimeSpan? deferRunInterval = history.Properties["DeferRunInterval"]?.Value is string deferRunIntervalString ? TimeSpan.Parse(deferRunIntervalString, CultureInfo.InvariantCulture) : null;
            return deferRunIntervalLastTime is not null || deferTimesRemaining is not null || deferDeadline is not null || deferRunInterval is not null
                ? new(deferTimesRemaining, deferDeadline, deferRunIntervalLastTime, deferRunInterval)
                : null;
        }

        /// <summary>
        /// Sets the deferral history.
        /// </summary>
        /// <param name="deferTimesRemaining">The deferral times remaining.</param>
        /// <param name="deferDeadline">The deferral deadline.</param>
        /// <param name="deferRunInterval">The interval as a TimeSpan before prompting the user again after a deferral.</param>
        /// <param name="deferRunIntervalLastTime">The timestamp of the last deferRunInterval.</param>
        public void SetDeferHistory(uint? deferTimesRemaining, DateTime? deferDeadline, TimeSpan? deferRunInterval, DateTime? deferRunIntervalLastTime)
        {
            // Get the module's session state before proceeding.
            SessionState moduleSessionState = ModuleDatabase.GetSessionState();

            // Internal helper for setting deferral history.
            void SetDeferHistoryImpl(string key, object value, RegistryValueKind kind)
            {
                WriteLogEntry($"Setting deferral history: [{key} = {value}].");
                if (!TestDeferHistoryPath())
                {
                    CreateDeferHistoryPath();
                }
                _ = moduleSessionState.InvokeProvider.Property.New([RegKeyDeferHistory], key, kind.ToString(), value, force: true, literalPath: true);
            }

            // Test each property and set it if it exists.
            if (deferTimesRemaining is not null)
            {
                SetDeferHistoryImpl("DeferTimesRemaining", deferTimesRemaining.Value, RegistryValueKind.DWord);
            }
            if (deferDeadline is not null)
            {
                SetDeferHistoryImpl("DeferDeadline", deferDeadline.Value.ToUniversalTime().ToString("O"), RegistryValueKind.String);
            }
            if (deferRunInterval is not null)
            {
                SetDeferHistoryImpl("DeferRunInterval", deferRunInterval.Value.ToString("c"), RegistryValueKind.String);
            }
            if (deferRunIntervalLastTime is not null)
            {
                SetDeferHistoryImpl("DeferRunIntervalLastTime", deferRunIntervalLastTime.Value.ToUniversalTime().ToString("O"), RegistryValueKind.String);
            }
        }

        /// <summary>
        /// Resets the deferral history.
        /// </summary>
        public void ResetDeferHistory()
        {
            if (!string.IsNullOrWhiteSpace(RegKeyDeferHistory) && TestDeferHistoryPath())
            {
                WriteLogEntry("Removing deferral history...");
                ModuleDatabase.GetSessionState().InvokeProvider.Item.Remove([RegKeyDeferHistory], recurse: true, force: false, literalPath: true);
            }
        }

        /// <summary>
        /// Generates a new log file name using the specified discriminator value.
        /// </summary>
        /// <param name="discriminator">A string value used to distinguish the log file name. Typically represents a unique identifier or context
        /// for the log file. Cannot be null.</param>
        /// <param name="fileNameOnly">Indicates whether to return only the file name without the full path.</param>
        /// <returns>A string containing the formatted log file name that incorporates the specified discriminator.</returns>
        /// <remarks>The placeholder is substituted rather than formatted. Braces are legal in a file name and so
        /// survive into the install name that this template is built from, and formatting would read them as format
        /// items.</remarks>
        public string NewLogFileName(string discriminator, bool fileNameOnly)
        {
            string logFileName = DefaultLogName.Replace(SubstitutionPlaceholder, discriminator, StringComparison.Ordinal);
            return !fileNameOnly
                ? Path.Join(LogPath.FullName, logFileName)
                : logFileName;
        }

        /// <summary>
        /// Gets the deployment status.
        /// </summary>
        /// <returns>The deployment status.</returns>
        public DeploymentStatus GetDeploymentStatus()
        {
            return GetDeploymentStatus(ExitCode);
        }

        /// <summary>
        /// Returns whether this session has been closed out.
        /// </summary>
        /// <returns>True if so; otherwise, false.</returns>
        public bool IsClosed()
        {
            return (Settings & DeploymentSettings.Disposed) is DeploymentSettings.Disposed;
        }

        /// <summary>
        /// Determines whether the session is allowed to exit PowerShell on close.
        /// </summary>
        /// <returns>True if the session can exit; otherwise, false.</returns>
        public bool CanExitOnClose()
        {
            return (Settings & DeploymentSettings.NoExitOnClose) is not DeploymentSettings.NoExitOnClose;
        }

        /// <summary>
        /// Determines whether the mode is non-interactive.
        /// </summary>
        /// <returns>True if the mode is non-interactive; otherwise, false.</returns>
        public bool IsNonInteractive()
        {
            return (Settings & DeploymentSettings.NonInteractive) is DeploymentSettings.NonInteractive;
        }

        /// <summary>
        /// Determines whether the mode is silent.
        /// </summary>
        /// <returns>True if the mode is silent; otherwise, false.</returns>
        public bool IsSilent()
        {
            return (Settings & DeploymentSettings.Silent) is DeploymentSettings.Silent;
        }

        /// <summary>
        /// Gets the exit code.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1024:Use properties where appropriate", Justification = "I like methods.")]
        public int GetExitCode()
        {
            return ExitCode;
        }

        /// <summary>
        /// Sets the exit code.
        /// </summary>
        /// <param name="exitCode">The exit code to set.</param>
        public void SetExitCode(int exitCode)
        {
            ExitCode = exitCode;
        }

        /// <summary>
        /// Sets the exit code, judged as <see cref="GetDeploymentStatus()"/> would judge it, unless doing so would
        /// downgrade the session's status.
        /// </summary>
        /// <param name="exitCode">The exit code to set.</param>
        /// <returns>True if the exit code was set; otherwise, false.</returns>
        public bool TrySetExitCode(int exitCode)
        {
            return TrySetExitCode(exitCode, GetDeploymentStatus(exitCode));
        }

        /// <summary>
        /// Sets the exit code, unless doing so would downgrade the session's status.
        /// </summary>
        /// <remarks>The given sets are the caller's own, which is a separate judgement to the one
        /// <see cref="GetDeploymentStatus()"/> makes against the session's, and one that has no deferral codes in
        /// it.</remarks>
        /// <param name="exitCode">The exit code to set.</param>
        /// <param name="successExitCodes">The exit codes the caller treats as success.</param>
        /// <param name="rebootExitCodes">The exit codes the caller treats as requiring a restart.</param>
        /// <returns>True if the exit code was set; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">Thrown when either set of exit codes is null.</exception>
        public bool TrySetExitCode(int exitCode, IReadOnlyList<int> successExitCodes, IReadOnlyList<int> rebootExitCodes)
        {
            ArgumentNullException.ThrowIfNull(successExitCodes);
            ArgumentNullException.ThrowIfNull(rebootExitCodes);
            return TrySetExitCode(exitCode, rebootExitCodes.Contains(exitCode)
                ? DeploymentStatus.RestartRequired
                : successExitCodes.Contains(exitCode)
                ? DeploymentStatus.Complete
                : DeploymentStatus.Error);
        }

        /// <summary>
        /// Add the mounted WIM files.
        /// </summary>
        /// <remarks>One dismount takes every mount of an image.</remarks>
        /// <param name="wimFile">The WIM file to add to the list for dismounting upon session closure.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="wimFile"/> is null.</exception>
        public void AddMountedWimFile(FileInfo wimFile)
        {
            // An image already listed is listed once.
            ArgumentNullException.ThrowIfNull(wimFile);
            foreach (FileInfo mounted in MountedWimFiles)
            {
                if (mounted.FullName.Equals(wimFile.FullName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            MountedWimFiles.Add(wimFile);
        }


        #endregion Public methods.
        #region Internal methods.


        /// <summary>
        /// Writes a log entry a client sent, from the server's log thread.
        /// </summary>
        /// <remarks>This never reads a v3 script's variables. Only the pipeline thread may read them. The entry goes to the section
        /// and log file of the session's last entry, or to the section the session was last given.</remarks>
        /// <param name="message">The log message.</param>
        /// <param name="severity">The severity level.</param>
        /// <param name="source">The source of the message.</param>
        internal void WriteClientLogEntry(string message, LogSeverity severity, string source)
        {
            IReadOnlyList<LogEntry> logEntries = LogUtilities.WriteLogEntry([message], GetHostLogStreamTypeMode(), debugMessage: false, severity, source, Volatile.Read(ref ClientScriptSection), Volatile.Read(ref ClientLogFileDirectory), Volatile.Read(ref ClientLogFileName), LogStyle);
            lock (LogBufferLock)
            {
                LogBuffer.AddRange(logEntries);
            }
        }


        #endregion Internal methods.
        #region Private methods.


        /// <summary>
        /// Judges an exit code against the session's own sets.
        /// </summary>
        /// <param name="exitCode">The exit code to judge.</param>
        /// <returns>The status the exit code amounts to.</returns>
        private DeploymentStatus GetDeploymentStatus(int exitCode)
        {
            return (exitCode == DefaultExitCode) || (exitCode == DeferExitCode)
                ? DeploymentStatus.FastRetry
                : AppRebootExitCodes.Contains(exitCode)
                ? DeploymentStatus.RestartRequired
                : AppSuccessExitCodes.Contains(exitCode)
                ? DeploymentStatus.Complete
                : DeploymentStatus.Error;
        }

        /// <summary>
        /// Sets the exit code, unless the status it amounts to would downgrade the session's own.
        /// </summary>
        /// <remarks>The two are ranked against each other by <see cref="DeploymentStatus"/>'s declared order, so a
        /// later success cannot clear an earlier failure, restart or deferral.</remarks>
        /// <param name="exitCode">The exit code to set.</param>
        /// <param name="exitCodeStatus">The status the exit code amounts to.</param>
        /// <returns>True if the exit code was set; otherwise, false.</returns>
        private bool TrySetExitCode(int exitCode, DeploymentStatus exitCodeStatus)
        {
            if (GetDeploymentStatus() > exitCodeStatus)
            {
                return false;
            }
            SetExitCode(exitCode);
            return true;
        }

        /// <summary>
        /// Writes a log divider.
        /// </summary>
        private void WriteLogDivider()
        {
            WriteLogEntry(LogUtilities.LogDivider);
        }

        /// <summary>
        /// Writes a divider if one hasn't been written already.
        /// </summary>
        /// <param name="written">A reference to a boolean indicating whether a divider has already been written.</param>
        private void WriteInitialDivider(ref bool written)
        {
            if (written)
            {
                return;
            }
            WriteLogDivider();
            written = true;
        }

        /// <summary>
        /// Determines the type of log stream to use based on the specified host logging settings.
        /// </summary>
        /// <remarks>If <paramref name="writeHost"/> is false, the method returns HostLogStreamType.None.
        /// If host logging is enabled, the method returns HostLogStreamType.Console when standard streams are used;
        /// otherwise, it returns HostLogStreamType.Host.</remarks>
        /// <param name="writeHost">true to enable writing logs to the host; false to disable host logging; or null to use the default behavior.</param>
        /// <returns>A value of type HostLogStreamType that indicates the log stream type to use: Console, Host, or None.</returns>
        private HostLogStreamType GetHostLogStreamTypeMode(bool? writeHost = null)
        {
            return writeHost is not false && LogWriteToHost
                ? (LogHostOutputToStdStreams ? HostLogStreamType.Console : HostLogStreamType.Host)
                : HostLogStreamType.None;
        }

        /// <summary>
        /// Tests the deferral history path.
        /// </summary>
        /// <returns>True if the deferral history path exists; otherwise, false.</returns>
        private bool TestDeferHistoryPath()
        {
            return ModuleDatabase.GetSessionState().InvokeProvider.Item.Exists(RegKeyDeferHistory, force: true, literalPath: true);
        }

        /// <summary>
        /// Creates the deferral history path.
        /// </summary>
        private void CreateDeferHistoryPath()
        {
            _ = ModuleDatabase.GetSessionState().InvokeProvider.Item.New([RegKeyDeferBase], InstallName, itemTypeName: null, content: null, force: true);
        }

        /// <summary>
        /// Reads a stored deferral deadline, whichever version wrote it.
        /// </summary>
        /// <remarks>v3 and 4.0 wrote the deadline in the current culture's calendar.</remarks>
        /// <param name="value">The stored deadline.</param>
        /// <returns>The deadline in local time.</returns>
        private static DateTime ParseDeferDeadline(string value)
        {
            // Later versions write the invariant round-trip form.
            return DateTime.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime deadline) ? deadline : DateTime.Parse(value, CultureInfo.CurrentCulture);
        }

        /// <summary>
        /// Removes the virtual drive mapping held in DirFilesSubstDrive, as the SUBST command's /D switch does.
        /// </summary>
        /// <remarks>This method undoes a previous drive substitution, making the drive letter unavailable
        /// for accessing the substituted directory. If DirFilesSubstDrive is null, no action is taken.</remarks>
        private void RemoveSubstDrive()
        {
            if (DirFilesSubstDrive is null)
            {
                return;
            }
            WriteLogEntry($"Removing substitution drive [{DirFilesSubstDrive}].");
            _ = NativeMethods.DefineDosDevice(DEFINE_DOS_DEVICE_FLAGS.DDD_REMOVE_DEFINITION, DirFilesSubstDrive.Name, lpTargetPath: null);
            DirFilesSubstDrive = null;
        }

        /// <summary>
        /// Dismounts all currently mounted Windows Imaging (WIM) files managed by this instance.
        /// </summary>
        /// <remarks>This method processes all mounted WIM files in reverse order and clears the internal
        /// list after dismounting. It should be called when all operations requiring access to the mounted WIM files
        /// are complete.</remarks>
        private void DismountWimFiles()
        {
            if (MountedWimFiles.Count is 0)
            {
                return;
            }
            MountedWimFiles.Reverse(); ModuleDatabase.InvokeScript(ScriptBlock.Create("& $Script:CommandTable.'Dismount-ADTWimFile' -ImagePath $args[0]"), MountedWimFiles);
            MountedWimFiles.Clear();
            DirWimMountPath = null;
        }

        /// <summary>
        /// Gets the value of a flag-based boolean property from the Settings bitfield.
        /// </summary>
        /// <param name="flag">The DeploymentSettings flag to check.</param>
        /// <param name="propertyName">The name of the property (auto-populated by CallerMemberName).</param>
        /// <returns>True if the flag is set; otherwise, false.</returns>
        private bool GetFlagValue(DeploymentSettings flag, [CallerMemberName] string? propertyName = null)
        {
            return (Settings & DeploymentSettings.CompatibilityMode) is DeploymentSettings.CompatibilityMode && DeployAppScriptSessionState is SessionState sessionState
                ? (bool)sessionState.PSVariable.GetValue(propertyName)
                : (Settings & flag) == flag;
        }

        /// <summary>
        /// Gets the value of a property using the compiler-generated backing field.
        /// </summary>
        /// <typeparam name="T">The type of the property value.</typeparam>
        /// <param name="backingField">Read-only reference to the backing field.</param>
        /// <param name="propertyName">The name of the property (auto-populated by CallerMemberName).</param>
        /// <returns>The property value from either the backing field or PowerShell session state.</returns>
        private T GetPropertyValue<T>(ref readonly T backingField, [CallerMemberName] string? propertyName = null)
        {
            return (Settings & DeploymentSettings.CompatibilityMode) is DeploymentSettings.CompatibilityMode && DeployAppScriptSessionState is SessionState sessionState
                ? (T)sessionState.PSVariable.GetValue(propertyName)
                : backingField;
        }

        /// <summary>
        /// Sets the value of a mutable property using the compiler-generated backing field.
        /// </summary>
        /// <typeparam name="T">The type of the property value.</typeparam>
        /// <param name="backingField">Reference to the mutable backing field.</param>
        /// <param name="value">The value to set.</param>
        /// <param name="propertyName">The name of the property (auto-populated by CallerMemberName).</param>
        private void SetPropertyValue<T>(ref T backingField, T value, [CallerMemberName] string? propertyName = null)
        {
            if ((Settings & DeploymentSettings.CompatibilityMode) is DeploymentSettings.CompatibilityMode && DeployAppScriptSessionState is SessionState sessionState)
            {
                sessionState.PSVariable.Set(new(propertyName, value));
            }
            backingField = value;
        }


        #endregion Private methods.
        #region Public properties.


        /// <summary>
        /// Gets the deployment session's deployment type.
        /// </summary>
        public DeploymentType DeploymentType { get => GetPropertyValue(in field); } = DeploymentType.Install;

        /// <summary>
        /// Gets the deployment session's deployment mode.
        /// </summary>
        public DeployMode DeployMode { get => GetPropertyValue(in field); } = DeployMode.Auto;

        /// <summary>
        /// Gets whether this deployment session is allowed to exit with a reboot exit code.
        /// </summary>
        public bool SuppressRebootPassThru => GetFlagValue(DeploymentSettings.SuppressRebootPassThru);

        /// <summary>
        /// Gets whether this deployment session should enable terminal services install mode.
        /// </summary>
        public bool TerminalServerMode => GetFlagValue(DeploymentSettings.TerminalServerMode);

        /// <summary>
        /// Gets whether this deployment session should disable logging for the operation.
        /// </summary>
        public bool DisableLogging => GetFlagValue(DeploymentSettings.DisableLogging);

        /// <summary>
        /// Gets a value indicating whether administrative privileges are required.
        /// </summary>
        public bool RequireAdmin => (Settings & DeploymentSettings.RequireAdmin) is DeploymentSettings.RequireAdmin;

        /// <summary>
        /// Gets the deployment session's application vendor.
        /// </summary>
        public string? AppVendor => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's application name.
        /// </summary>
        public string? AppName => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's application version.
        /// </summary>
        public string? AppVersion => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's application architecture.
        /// </summary>
        public string? AppArch => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's application language.
        /// </summary>
        public string? AppLang => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's application package revision.
        /// </summary>
        public string? AppRevision => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's exit code(s) to indicate a successful deployment.
        /// </summary>
        public IReadOnlyList<int> AppSuccessExitCodes { get; } = new ReadOnlyCollection<int>([0]);

        /// <summary>
        /// Gets the deployment session's exit code(s) to indicate a reboot is required.
        /// </summary>
        public IReadOnlyList<int> AppRebootExitCodes { get; } = new ReadOnlyCollection<int>([1641, 3010]);

        /// <summary>
        /// Gets the list of application processes that should be closed.
        /// </summary>
        public IReadOnlyList<ProcessDefinition> AppProcessesToClose { get; } = new ReadOnlyCollection<ProcessDefinition>([]);

        /// <summary>
        /// Gets the deployment session's application package version.
        /// </summary>
        public Version? AppScriptVersion => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's application package date.
        /// </summary>
        public DateTime? AppScriptDate => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's application package author.
        /// </summary>
        public string? AppScriptAuthor => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's frontend script name.
        /// </summary>
        public string? DeployAppScriptFriendlyName => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's frontend script version.
        /// </summary>
        public Version? DeployAppScriptVersion => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's frontend script parameters.
        /// </summary>
        /// <remarks>Empty rather than nothing at all when the frontend passed none, since a caller piping it in
        /// PowerShell would get an iteration out of nothing.</remarks>
        public IReadOnlyDictionary<string, object> DeployAppScriptParameters { get => GetPropertyValue(in field); } = new ReadOnlyDictionary<string, object>(new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase));

        /// <summary>
        /// Gets the caller's SessionState from value that was supplied during object instantiation.
        /// </summary>
        public SessionState? DeployAppScriptSessionState { get; }

        /// <summary>
        /// Gets the deployment session's starting date and time.
        /// </summary>
        public DateTime CurrentDateTime { get => GetPropertyValue(in field); } = DateTime.Now;

        /// <summary>
        /// Gets the deployment session's starting date as a string.
        /// </summary>
        public string CurrentDate => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's starting time as a string.
        /// </summary>
        public string CurrentTime => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's UTC offset from GMT 0.
        /// </summary>
        public TimeSpan CurrentTimeZoneBias { get => GetPropertyValue(in field); } = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);

        /// <summary>
        /// Gets the script directory of the caller.
        /// </summary>
        public IReadOnlyList<DirectoryInfo> ScriptDirectory { get => GetPropertyValue(in field); } = new ReadOnlyCollection<DirectoryInfo>([]);

        /// <summary>
        /// Gets the specified or determined path to the Files folder.
        /// </summary>
        public DirectoryInfo? DirFiles { get => GetPropertyValue(in field); set => SetPropertyValue(ref field, value); }

        /// <summary>
        /// Gets the specified or determined path to the SupportFiles folder.
        /// </summary>
        public DirectoryInfo? DirSupportFiles { get => GetPropertyValue(in field); set => SetPropertyValue(ref field, value); }

        /// <summary>
        /// Gets the specified or determined path to the WIM mount point folder.
        /// </summary>
        public DirectoryInfo? DirWimMountPath { get; private set; }

        /// <summary>
        /// Gets an override to the deployment session's installation title.
        /// </summary>
        public string InstallTitle => GetPropertyValue(in field);

        /// <summary>
        /// Gets an override to the deployment session's installation name.
        /// </summary>
        public string InstallName => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's log path.
        /// </summary>
        public DirectoryInfo LogPath { get; }

        /// <summary>
        /// Gets the deployment session's log filename.
        /// </summary>
        public string LogName => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's Zero-Config MSI file path.
        /// </summary>
        public FileInfo? DefaultMsiFile => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's Zero-Config MST file path.
        /// </summary>
        public FileInfo? DefaultMstFile => GetPropertyValue(in field);

        /// <summary>
        /// Gets the deployment session's Zero-Config MSP file paths.
        /// </summary>
        public IReadOnlyList<FileInfo> DefaultMspFiles { get => GetPropertyValue(in field); } = new ReadOnlyCollection<FileInfo>([]);

        /// <summary>
        /// Gets whether this deployment session found a valid Zero-Config MSI file.
        /// </summary>
        public bool UseDefaultMsi => GetFlagValue(DeploymentSettings.UseDefaultMsi);

        /// <summary>
        /// Gets/sets the deployment session's installation phase.
        /// </summary>
        public string InstallPhase
        {
            get => GetPropertyValue(in field);
            set
            {
                SetPropertyValue(ref field, value);
                Volatile.Write(ref ClientScriptSection, value);
            }
        } = "Initialization";


        #endregion Public properties.
        #region Private fields.


        /// <summary>
        /// Gets the drive letter used with subst during a Zero-Config WIM file mount operation.
        /// </summary>
        private DriveInfo? DirFilesSubstDrive;

        /// <summary>
        /// Bitfield with settings for this deployment.
        /// </summary>
        private DeploymentSettings Settings;

        /// <summary>
        /// Gets the deployment session's closing exit code.
        /// </summary>
        private int ExitCode;

        /// <summary>
        /// The section a client's entries take, from the session's last entry.
        /// </summary>
        private string? ClientScriptSection;

        /// <summary>
        /// The log directory a client's entries take, from the session's last entry.
        /// </summary>
        private string? ClientLogFileDirectory;

        /// <summary>
        /// The log file name a client's entries take, from the session's last entry.
        /// </summary>
        private string? ClientLogFileName;

        /// <summary>
        /// The log path as specified in the configuration.
        /// </summary>
        private readonly DirectoryInfo ConfigLogPath;

        /// <summary>
        /// Gets the default log file name, used when no override is specified.
        /// </summary>
        private readonly string DefaultLogName;

        /// <summary>
        /// The start of this deployment's log archive names, the user's name included where the log has it.
        /// </summary>
        private readonly string ArchiveNamePrefix;

        /// <summary>
        /// Specifies the style to use for log output.
        /// </summary>
        private readonly LogStyle LogStyle;

        /// <summary>
        /// Specifies the maximum number of previous log files or log archives to keep.
        /// </summary>
        private readonly int LogMaxHistory;

        /// <summary>
        /// Indicates whether log files should be compressed upon session closure.
        /// </summary>
        private readonly bool CompressLogs;

        /// <summary>
        /// Specifies whether to write log entries to the host.
        /// </summary>
        private readonly bool LogWriteToHost;

        /// <summary>
        /// Specifies whether to write log entries to the standard streams.
        /// </summary>
        private readonly bool LogHostOutputToStdStreams;

        /// <summary>
        /// Buffer for log entries.
        /// </summary>
        private readonly List<LogEntry> LogBuffer = [];

        /// <summary>
        /// Lets one thread at a time add to or copy <see cref="LogBuffer"/>.
        /// </summary>
        /// <remarks>A deployment's log thread adds what its client sends while the script adds its own entries.</remarks>
        private readonly Lock LogBufferLock = new();

        /// <summary>
        /// Whether the log file has taken the buffered entries, with later ones written straight to it.
        /// </summary>
        /// <remarks>Until then entries are only buffered.</remarks>
        private readonly bool LogFileOpened;

        /// <summary>
        /// Whether the logs have been archived, after which entries stay off the disk.
        /// </summary>
        private bool LogArchived;

        /// <summary>
        /// Gets the mounted WIM files within this session.
        /// </summary>
        private readonly List<FileInfo> MountedWimFiles = [];

        /// <summary>
        /// Gets the base registry path used for getting/setting deferral information.
        /// </summary>
        private readonly string RegKeyDeferBase;

        /// <summary>
        /// Gets the registry path used for getting/setting deferral information.
        /// </summary>
        private readonly string RegKeyDeferHistory;

        /// <summary>
        /// The default exit code to exit out with in the event of an error.
        /// </summary>
        private readonly int DefaultExitCode;

        /// <summary>
        /// The default exit code used when the user defers a deployment.
        /// </summary>
        private readonly int DeferExitCode;

        /// <summary>
        /// Array of all possible drive letters in reverse order.
        /// </summary>
        private static readonly ReadOnlyCollection<DriveInfo> DriveLetters = new([new("Z:"), new("Y:"), new("X:"), new("W:"), new("V:"), new("U:"), new("T:"), new("S:"), new("R:"), new("Q:"), new("P:"), new("O:"), new("N:"), new("M:"), new("L:"), new("K:"), new("J:"), new("I:"), new("H:"), new("G:"), new("F:"), new("E:"), new("D:"), new("C:"), new("B:"), new("A:")]);

        /// <summary>
        /// A regular expression used to replace multiple consecutive whitespace characters with a single space. This is useful for normalizing log messages and other strings that may contain irregular spacing, ensuring consistent formatting in the output.
        /// </summary>
        private static readonly Regex DoubleSpaceRegex = new(@"\s{2,}", RegexOptions.Compiled);

        /// <summary>
        /// A regular expression used to replace multiple consecutive underscore characters with a single underscore. This can be helpful for normalizing strings that may contain multiple underscores, such as file names or identifiers, ensuring consistent formatting in the output.
        /// </summary>
        private static readonly Regex DoubleUnderscoreRegex = new("_+", RegexOptions.Compiled);

        /// <summary>
        /// The part of a name or message that a value is later substituted into.
        /// </summary>
        /// <remarks>Substituted rather than formatted, and made of characters no caller could supply: braces are
        /// legal in an install name, so both formatting and a <c language="csharp">{0}</c> would act on a caller's own text.
        /// More than one character, which is what keeps substituting it off a char overload having no string
        /// counterpart.</remarks>
        private const string SubstitutionPlaceholder = "\uE000substitution\uE000";


        #endregion Private fields.
    }
}
