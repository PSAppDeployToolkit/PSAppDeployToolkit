using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using PSADT.AccountManagement;
using PSADT.DeviceManagement;
using PSADT.ProcessManagement;
using PSADT.Security;

namespace PSADT.Foundation
{
    /// <summary>
    /// Provides utility constants and methods for managing client-server operation state and configuration settings in
    /// the PSAppDeployToolkit environment.
    /// </summary>
    /// <remarks>This class contains constants for registry paths and value names used to store and retrieve
    /// client-server operation status for the current user. It is intended for use within the PSAppDeployToolkit
    /// infrastructure and is not designed for direct use by external code.</remarks>
    public static class ClientServerUtilities
    {
        /// <summary>
        /// Initializes static members of the ClientServerUtilities class.
        /// </summary>
        /// <remarks>This static constructor works out where the client/server executables are and whether they are on a
        /// network path, and reads the name of any flag this process is to report a no-wait operation's start in.</remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1065:Do not raise exceptions in unexpected locations", Justification = "This is fine.")]
        static ClientServerUtilities()
        {
            // Set up the assembly path for the client/server architecture, factoring in the caller may be coming from a .NET Core client.
            string assemblyDirectory = Path.GetDirectoryName(typeof(ClientServerUtilities).Assembly.Location) ?? throw new InvalidProgramException("Failed to retrieve directory for this assembly.");
            string clientServerDirectory = !assemblyDirectory.EndsWith("net472", StringComparison.Ordinal)
                ? Path.Join(Directory.GetParent(assemblyDirectory)?.FullName ?? throw new InvalidProgramException("Failed to retrieve parent directory for this assembly."), "net472")
                : assemblyDirectory;

            // Set up the paths to each client/server client executable.
            ClientDefaultPath = new(Path.Join(clientServerDirectory, "PSADT.ClientServer.Client.exe"));
            ClientCompatiblePath = new(Path.Join(clientServerDirectory, "PSADT.ClientServer.Client.Compatible.exe"));
            ClientLauncherDefaultPath = new(Path.Join(clientServerDirectory, "PSADT.ClientServer.Client.Launcher.exe"));
            ClientLauncherCompatiblePath = new(Path.Join(clientServerDirectory, "PSADT.ClientServer.Client.Launcher.Compatible.exe"));
            ClientServerDirectory = new(clientServerDirectory);

            // Built here, after the paths they read are assigned.
            ClientAutoPathValue = new(static () => !ClientDefaultPath.IsAuthenticodeTrusted() || !UseUiAccess ? ClientCompatiblePath : ClientDefaultPath);
            ClientLauncherAutoPathValue = new(static () => !ClientLauncherDefaultPath.IsAuthenticodeTrusted() || !UseUiAccess ? ClientLauncherCompatiblePath : ClientLauncherDefaultPath);

            // A server not waiting for a client's operation to finish names on its command line the flag it watches for the operation to start.
            OperationSuccessFlagName = Environment.GetCommandLineArgs().SkipWhile(static arg => !arg.Equals("-OperationSuccessFlagName", StringComparison.Ordinal)).Skip(1).FirstOrDefault();

            // Determine whether the client/server executables are on a network path or not.
            ClientServerOnNetworkPath = GetPathIsNetworked(ClientServerDirectory.FullName);
        }

        /// <summary>
        /// Determines whether the specified path resides on a network location.
        /// </summary>
        /// <remarks>A share is visible only in the shape of the path, and a mapped drive only in the drive behind it, so both
        /// are asked. Neither question understands an extended-length or device path, which is therefore reduced to the path it
        /// names before either is put; anything left that they still refuse names no drive and cannot be a mapped one, so it is
        /// reported as local rather than allowed to fault this type's initialisation.</remarks>
        /// <param name="path">The fully qualified path to test.</param>
        /// <returns><see langword="true"/> if the path resides on a network location; otherwise, <see langword="false"/>.</returns>
        internal static bool GetPathIsNetworked(string path)
        {
            // The extended-length and device UNC forms can only ever name a share, and their local counterparts reduce to a normal path.
            const string extendedPrefix = @"\\?\";
            const string devicePrefix = @"\\.\";
            const string extendedUncPrefix = @"\\?\UNC\";
            const string deviceUncPrefix = @"\\.\UNC\";
            if (path.StartsWith(extendedUncPrefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(deviceUncPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Both prefixes are four characters long.
            bool prefixed = path.StartsWith(extendedPrefix, StringComparison.Ordinal) || path.StartsWith(devicePrefix, StringComparison.Ordinal);
            string testPath = prefixed ? path[extendedPrefix.Length..] : path;
            try
            {
                return new Uri(testPath).IsUnc || (Path.GetPathRoot(testPath) is string pathRoot && !string.IsNullOrWhiteSpace(pathRoot) && new DriveInfo(pathRoot).DriveType is DriveType.Network);
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// <summary>
        /// Launches the client process with the specified arguments and security context, returning a handle to the
        /// created process.
        /// </summary>
        /// <param name="argumentList">The list of command-line arguments to pass to the client process.</param>
        /// <param name="runAsActiveUser">If specified, determines whether the client process should be launched as the active user.</param>
        /// <param name="elevatedTokenType">Specifies the elevation level to use when launching the client process.</param>
        /// <exception cref="InvalidOperationException">Thrown if another user's token can't be had for the client.</exception>
        /// <exception cref="NotSupportedException">Thrown if this process has no way to reach another user's token.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows can't start the client, or a more specific exception for its error.</exception>
        public static ProcessHandle StartClientOperationAsync(IReadOnlyList<string> argumentList, RunAsActiveUser? runAsActiveUser, ElevatedTokenType? elevatedTokenType)
        {
            return InvokeClientOperationImplAsync(ClientAutoPath, argumentList, runAsActiveUser, elevatedTokenType);
        }

        /// <summary>
        /// Launches the client process with the specified arguments and security context, handing it the operation's
        /// arguments on its standard input, and returns a handle to the created process.
        /// </summary>
        /// <remarks>Only this process can write to the client's standard input, where the user can't change the arguments. The
        /// client is told on its command line to read them.</remarks>
        /// <param name="argumentList">The list of command-line arguments to pass to the client process.</param>
        /// <param name="argumentsDictionary">The operation's arguments, as a serialized dictionary.</param>
        /// <param name="runAsActiveUser">If specified, determines whether the client process should be launched as the active user.</param>
        /// <param name="elevatedTokenType">Specifies the elevation level to use when launching the client process.</param>
        /// <returns>A handle to the launched client process.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="argumentList"/> or <paramref name="argumentsDictionary"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="argumentsDictionary"/> is empty or consists only of white-space characters.</exception>
        /// <exception cref="InvalidOperationException">Thrown if another user's token can't be had for the client.</exception>
        /// <exception cref="NotSupportedException">Thrown if this process has no way to reach another user's token.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows can't start the client, or a more specific exception for its error.</exception>
        public static ProcessHandle StartClientOperationAsync(IReadOnlyList<string> argumentList, string argumentsDictionary, RunAsActiveUser? runAsActiveUser, ElevatedTokenType? elevatedTokenType)
        {
            ArgumentNullException.ThrowIfNull(argumentList);
            ArgumentException.ThrowIfNullOrWhiteSpace(argumentsDictionary);
            return InvokeClientOperationImplAsync(ClientAutoPath, [.. argumentList, $"-{ArgumentsFromStandardInputSwitch}", bool.TrueString], runAsActiveUser, elevatedTokenType, standardInput: [argumentsDictionary]);
        }

        /// <summary>
        /// Launches the client process with the specified arguments and security context, returning a handle to the
        /// created process.
        /// </summary>
        /// <param name="argumentList">The list of command-line arguments to pass to the client process.</param>
        /// <param name="runAsActiveUser">If specified, determines whether the client process should be launched as the active user.</param>
        /// <param name="elevatedTokenType">Specifies the elevation level to use when launching the client process.</param>
        /// <exception cref="InvalidOperationException">Thrown if another user's token can't be had for the client.</exception>
        /// <exception cref="NotSupportedException">Thrown if this process has no way to reach another user's token.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows can't start the client, or a more specific exception for its error.</exception>
        public static ProcessHandle StartClientLauncherOperationAsync(IReadOnlyList<string> argumentList, RunAsActiveUser? runAsActiveUser, ElevatedTokenType? elevatedTokenType)
        {
            return InvokeClientOperationImplAsync(ClientLauncherAutoPath, argumentList, runAsActiveUser, elevatedTokenType);
        }

        /// <summary>
        /// Launches the client process with the specified arguments and security context, returning a handle to the
        /// created process.
        /// </summary>
        /// <param name="argumentList">The list of command-line arguments to pass to the client process.</param>
        /// <param name="runAsActiveUser">If specified, determines whether the client process should be launched as the active user.</param>
        /// <param name="handlesToInherit">A collection of native handles to inherit by the client process. May be null if no handles are to be
        /// inherited.</param>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the process launch operation. May be null.</param>
        /// <returns>A handle to the launched client process.</returns>
        /// <exception cref="InvalidOperationException">Thrown if another user's token can't be had for the client.</exception>
        /// <exception cref="NotSupportedException">Thrown if this process has no way to reach another user's token.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows can't start the client, or a more specific exception for its error.</exception>
        internal static ProcessHandle StartClientOperationAsync(IReadOnlyList<string> argumentList, RunAsActiveUser? runAsActiveUser = null, IReadOnlyList<nint>? handlesToInherit = null, CancellationToken? cancellationToken = null)
        {
            return InvokeClientOperationImplAsync(ClientAutoPath, argumentList, runAsActiveUser, handlesToInherit: handlesToInherit, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Launches the client process with the specified arguments and security context, returning a handle to the
        /// created process.
        /// </summary>
        /// <param name="argumentList">The list of command-line arguments to pass to the client process.</param>
        /// <param name="runAsActiveUser">If specified, determines whether the client process should be launched as the active user.</param>
        /// <param name="handlesToInherit">A collection of native handles to inherit by the client process. May be null if no handles are to be
        /// inherited.</param>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the process launch operation. May be null.</param>
        /// <returns>A handle to the launched client process.</returns>
        /// <exception cref="InvalidOperationException">Thrown if another user's token can't be had for the client.</exception>
        /// <exception cref="NotSupportedException">Thrown if this process has no way to reach another user's token.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows can't start the client, or a more specific exception for its error.</exception>
        internal static ProcessHandle StartClientLauncherOperationAsync(IReadOnlyList<string> argumentList, RunAsActiveUser? runAsActiveUser = null, IReadOnlyList<nint>? handlesToInherit = null, CancellationToken? cancellationToken = null)
        {
            return InvokeClientOperationImplAsync(ClientLauncherAutoPath, argumentList, runAsActiveUser, handlesToInherit: handlesToInherit, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Launches the client process with the specified arguments and security context, returning a handle to the
        /// created process.
        /// </summary>
        /// <param name="filePath">The file system path to the client executable to launch.</param>
        /// <param name="argumentList">The list of command-line arguments to pass to the client process.</param>
        /// <param name="runAsActiveUser">If specified, determines whether the client process should be launched as the active user.</param>
        /// <param name="elevatedTokenType">Specifies the elevation level to use when launching the client process.</param>
        /// <param name="standardInput">The lines to write to the client process's standard input. May be null if there are none.</param>
        /// <param name="handlesToInherit">A collection of native handles to inherit by the client process. May be null if no handles are to be
        /// inherited.</param>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the process launch operation. May be null.</param>
        /// <returns>A handle to the launched client process.</returns>
        /// <exception cref="InvalidOperationException">Thrown if another user's token can't be had for the client.</exception>
        /// <exception cref="NotSupportedException">Thrown if this process has no way to reach another user's token.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows can't start the client, or a more specific exception for its error.</exception>
        private static ProcessHandle InvokeClientOperationImplAsync(FileInfo filePath, IReadOnlyList<string> argumentList, RunAsActiveUser? runAsActiveUser = null, ElevatedTokenType? elevatedTokenType = null, IReadOnlyList<string>? standardInput = null, IReadOnlyList<nint>? handlesToInherit = null, CancellationToken? cancellationToken = null)
        {
            bool denyUserTermination = true; bool runAsInvoker = false;
            if (runAsActiveUser?.Equals(AccountUtilities.CallerRunAsActiveUser) is not false)
            {
                // The check never builds the launcher's path itself.
                bool cannotUseToken = !AccountUtilities.CallerIsAdmin || !AccountUtilities.CallerIsLoggedOnUser;
                if (cannotUseToken && ClientLauncherAutoPathValue.IsValueCreated && filePath == ClientLauncherAutoPath && elevatedTokenType?.Equals(ElevatedTokenType.None) is not false)
                {
                    denyUserTermination = filePath != ClientLauncherDefaultPath || AccountUtilities.CallerIsAdmin;
                }
                else
                {
                    runAsInvoker = cannotUseToken || handlesToInherit?.Count > 0;
                }
            }
            return ProcessManager.LaunchAsync(new(
                filePath.FullName,
                argumentList,
                Environment.SystemDirectory,
                runAsActiveUser,
                denyUserTermination: denyUserTermination,
                elevatedTokenType: elevatedTokenType ?? DefaultElevationType,
                runAsInvoker: runAsInvoker,
                uiAccess: UseUiAccess,
                standardInput: standardInput,
                handlesToInherit: handlesToInherit,
                createNoWindow: !filePath.Name.Contains("Launcher", StringComparison.Ordinal),
                cancellationToken: cancellationToken,
                removeClrLoaderVariables: true
            )) ?? throw new InvalidOperationException("Failed to launch client operation.");
        }

        /// <summary>
        /// Marks the operation as successful by setting the corresponding registry value to indicate a no-wait state.
        /// </summary>
        /// <remarks>This method sets the value in the volatile <see cref="UserDataRegistryPath"/> key to signal that a
        /// no-wait operation has completed successfully. It is intended for internal use and should not be called
        /// directly by external code. The value set is the one <see cref="OperationSuccessFlagName"/> names. Only a client started
        /// for a no-wait operation is given a name. Any other process sets nothing, the module's own included.</remarks>
        internal static void SetOperationSuccessFlag()
        {
            if (OperationSuccessFlagName is string operationSuccessFlagName)
            {
                // The stable parent is made first, apart from the volatile key.
                using RegistryKey parent = Registry.CurrentUser.CreateSubKey(ToolkitRegistrySubKey);
                using RegistryKey data = parent.CreateSubKey(DataRegistryName, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
                data.SetValue(operationSuccessFlagName, 1, RegistryValueKind.DWord);
            }
        }

        /// <summary>
        /// Gets the default file system path to the ClientServer client executable within the application directory
        /// structure.
        /// </summary>
        /// <remarks>This path is constructed by combining the assembly's directory path with the
        /// executable name "PSADT.ClientServer.Client.exe". It is intended for use when launching or referencing the
        /// ClientServer client from within the application.</remarks>
        public static readonly FileInfo ClientDefaultPath;

        /// <summary>
        /// Gets the file path for the compatible version of the PSADT Client Server executable.
        /// </summary>
        /// <remarks>This path is constructed by combining the base assembly path with the specific
        /// executable name. Ensure that the executable exists at the specified location before attempting to use
        /// it.</remarks>
        public static readonly FileInfo ClientCompatiblePath;

        /// <summary>
        /// Gets the path to the client server executable, selecting a compatible version if the primary executable is
        /// not Authenticode trusted.
        /// </summary>
        /// <remarks>The path is determined based on the trust status of the primary executable. If the
        /// primary executable is not trusted, the compatible version is used instead.</remarks>
        public static FileInfo ClientAutoPath => ClientAutoPathValue.Value;

        /// <summary>
        /// The value behind <see cref="ClientAutoPath"/>.
        /// </summary>
        /// <remarks>Deferred until read. Its trust check throws where the default client is not on disk.</remarks>
        private static readonly Lazy<FileInfo> ClientAutoPathValue;

        /// <summary>
        /// Gets the default file system path for the Client Server Client Launcher executable.
        /// </summary>
        /// <remarks>The path is constructed by combining the assembly directory with the executable name.
        /// Use this value to locate the launcher for the Client Server Client application when performing operations
        /// that require its presence.</remarks>
        public static readonly FileInfo ClientLauncherDefaultPath;

        /// <summary>
        /// Gets the file path for the compatible version of the Client Server Client Launcher executable.
        /// </summary>
        /// <remarks>This path is constructed by combining the assembly path with the executable name.
        /// Ensure that the executable is present at the specified location for proper functionality.</remarks>
        public static readonly FileInfo ClientLauncherCompatiblePath;

        /// <summary>
        /// Gets the path to the client server launcher executable, selecting a compatible version if the primary
        /// executable is not Authenticode trusted.
        /// </summary>
        /// <remarks>This path is determined based on the trust status of the primary launcher executable.
        /// If the primary executable is not trusted, the compatible version will be used instead.</remarks>
        public static FileInfo ClientLauncherAutoPath => ClientLauncherAutoPathValue.Value;

        /// <summary>
        /// The value behind <see cref="ClientLauncherAutoPath"/>.
        /// </summary>
        /// <remarks>Deferred for the same reason as <see cref="ClientAutoPathValue"/>.</remarks>
        private static readonly Lazy<FileInfo> ClientLauncherAutoPathValue;

        /// <summary>
        /// Specifies the default timeout duration for client operations.
        /// </summary>
        public static readonly TimeSpan ClientOperationTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Specifies the registry path used for storing PSAppDeployToolkit configuration settings for the current user.
        /// </summary>
        public const string UserRegistryPath = "HKEY_CURRENT_USER\\" + ToolkitRegistrySubKey;

        /// <summary>
        /// Specifies the volatile registry key, beneath <see cref="UserRegistryPath"/>, that holds the client/server
        /// success flags. Windows discards anything left in it when the user logs off.
        /// </summary>
        public const string UserDataRegistryPath = $"{UserRegistryPath}\\{DataRegistryName}";

        /// <summary>
        /// Specifies the registry path used for storing PSAppDeployToolkit configuration settings for the machine.
        /// </summary>
        public const string MachineRegistryPath = "HKEY_LOCAL_MACHINE\\" + ToolkitRegistrySubKey;

        /// <summary>
        /// Specifies the volatile registry key, beneath <see cref="MachineRegistryPath"/>, that holds the arguments an
        /// application block's dialog reads. A reboot discards them along with the deployment that set the block.
        /// </summary>
        public const string MachineDataRegistryPath = $"{MachineRegistryPath}\\{DataRegistryName}";

        /// <summary>
        /// Specifies the start of each registry value name, beneath <see cref="UserDataRegistryPath"/>, that a client sets to
        /// report that its no-wait operation has started. The server completes the name for each operation and hands it to the client.
        /// </summary>
        public const string OperationSuccessRegistryProperty = "ClientServerOperationSuccess";

        /// <summary>
        /// Specifies the exit code used to indicate a successful shell execute process operation in the client-server communication protocol.
        /// </summary>
        /// <remarks>The value of this constant is derived from `'ShellExecuteProcess'.GetHashCode()` under Windows PowerShell 5.1.</remarks>
        public const int ShellExecuteProcessSuccessCode = -1_556_154_312;

        /// <summary>
        /// Gets the directory path where the client-server architecture executables are located, based on the location of the current assembly.
        /// </summary>
        internal static readonly DirectoryInfo ClientServerDirectory;

        /// <summary>
        /// Indicates whether the client-server executables are located on a network path, which can affect how they are launched and executed.
        /// </summary>
        /// <remarks>Covers a mapped drive as well as a UNC path, as both are reached by the Local System account as the computer account.</remarks>
        internal static readonly bool ClientServerOnNetworkPath;

        /// <summary>
        /// The name of the value, beneath <see cref="UserDataRegistryPath"/>, that the server watches for this client's no-wait
        /// operation to start. It is <see langword="null"/> where this client's command line names none.
        /// </summary>
        internal static readonly string? OperationSuccessFlagName;

        /// <summary>
        /// The switch telling a client to read its operation's arguments from its standard input, as a serialized dictionary.
        /// </summary>
        internal const string ArgumentsFromStandardInputSwitch = "ArgumentsFromStandardInput";

        /// <summary>
        /// Specifies the default elevation type to use when requesting an elevated token.
        /// </summary>
        /// <remarks>This constant is typically used as a default value when an explicit elevation type is
        /// not provided. The value is set to HighestAvailable, which requests the highest available privileges for the
        /// current user context.</remarks>
        internal const ElevatedTokenType DefaultElevationType = ElevatedTokenType.HighestAvailable;

        /// <summary>
        /// The path of <see cref="MachineDataRegistryPath"/> beneath the local machine's hive.
        /// </summary>
        internal const string MachineDataRegistrySubKey = $"{ToolkitRegistrySubKey}\\{DataRegistryName}";

        /// <summary>
        /// Indicates whether the client-server architecture should use UI access, which is determined by whether the Out-of-Box Experience (OOBE) has been completed on the device.
        /// </summary>
        private static readonly bool UseUiAccess = !DeviceUtilities.IsOOBEComplete();

        /// <summary>
        /// The path of the toolkit's key beneath either hive, as <see cref="UserRegistryPath"/> and <see cref="MachineRegistryPath"/> hold it.
        /// </summary>
        private const string ToolkitRegistrySubKey = "SOFTWARE\\PSAppDeployToolkit";

        /// <summary>
        /// The name of the volatile client/server key beneath the toolkit's key in either hive, as
        /// <see cref="UserDataRegistryPath"/> and <see cref="MachineDataRegistryPath"/> name it.
        /// </summary>
        private const string DataRegistryName = "ClientServerData";
    }
}
