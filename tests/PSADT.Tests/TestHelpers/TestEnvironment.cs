using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.Utilities;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Facts about the machine a test run landed on, resolved once and shared by every test class.
    /// </summary>
    /// <remarks>
    /// Each member here answers a question a test needs before it can decide whether it is able to run
    /// at all. They are exposed as static properties so a test can name one in <c language="csharp">SkipUnless</c> with
    /// <c language="csharp">SkipType</c> pointing at this class, which keeps a single copy of the probe rather than one
    /// per test class.
    /// <para>
    /// Declaration order matters, and not only for the members that read each other directly. Static
    /// initialisers run in textual order, so anything a probe reads - including a table it reaches through
    /// a helper method - has to be declared above the member whose initialiser calls it, or the probe runs
    /// against a null and the whole class fails to initialise.
    /// </para>
    /// </remarks>
    public static class TestEnvironment
    {
        /// <summary>
        /// A packaged application shipped alongside the tests, for the members that read one.
        /// </summary>
        /// <remarks>
        /// A real signed package rather than one synthesised here, because the code under test hands the
        /// file to the packaging API and that API is the thing being exercised - a hand-built archive
        /// would only prove that the API rejects hand-built archives. It is never installed, registered
        /// or run: the tests open it, read its manifest and close it.
        /// <para>
        /// Unlike the other members here this one is not a probe. The package is committed beside the
        /// tests and copied to the output directory by the project, so it is always there; a test finding
        /// it missing has a broken build rather than a machine that cannot support it, and should say so
        /// rather than skip.
        /// </para>
        /// </remarks>
        public static FileInfo TestPackage { get; } = new(Path.Join(
            Path.GetDirectoryName(typeof(TestEnvironment).Assembly.Location),
            "TestAssets",
            "testPackage.msix"));

        /// <summary>
        /// An installer database shipped alongside the tests, for the members that read one.
        /// </summary>
        /// <remarks>
        /// The same package the build module's Pester tests read, which is what makes the two sides of the
        /// repo assert against the same database. The tests that need one used to take the first readable
        /// package out of the Windows Installer cache: that reads a database a real product shipped, but it
        /// is whatever the machine happens to hold, so a run on a machine with an empty cache skipped and
        /// no assertion could name a value it expected to find. This one is committed, so neither applies.
        /// <para>
        /// Not a probe, for the same reason <see cref="TestPackage"/> is not: it is copied to the output
        /// directory by the project, so a test finding it missing has a broken build rather than a machine
        /// that cannot support it.
        /// </para>
        /// </remarks>
        public static FileInfo TestMsiPackage { get; } = new(Path.Join(
            Path.GetDirectoryName(typeof(TestEnvironment).Assembly.Location),
            "TestAssets",
            "PSAppDeployToolkit Test MSI.msi"));

        /// <summary>
        /// The executable hosting the tests, named as PSADT names a path.
        /// </summary>
        /// <remarks>
        /// The framework names it as the host was started, so a host started from a short path is named by that. PSADT's
        /// paths are <see cref="FileInfo"/>s, whose full name expands a short one, so this is one too, and a test comparing
        /// the two compares like with like.
        /// </remarks>
        public static FileInfo TestHostExecutable { get; } = GetTestHostExecutable();

        /// <summary>
        /// The directory holding the machine's installed fonts.
        /// </summary>
        private static string FontsDirectory { get; } = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Fonts");

        /// <summary>
        /// The 64-bit program files directory, which is where the signed-executable candidates live.
        /// </summary>
        private static string ProgramFilesDirectory { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        /// <summary>
        /// The Windows Installer package cache.
        /// </summary>
        private static string InstallerCacheDirectory { get; } = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Installer");

        /// <summary>
        /// The executables <c language="csharp">ClientServerUtilities</c> expects to find beside the assembly.
        /// </summary>
        private static readonly string[] ClientServerExecutableNames =
        [
            "PSADT.ClientServer.Client.exe",
            "PSADT.ClientServer.Client.Compatible.exe",
            "PSADT.ClientServer.Client.Launcher.exe",
            "PSADT.ClientServer.Client.Launcher.Compatible.exe",
        ];

        /// <summary>
        /// Whether the caller is running elevated, which gates the tests that cannot succeed otherwise.
        /// </summary>
        public static bool IsElevated { get; } = GetIsElevated();

        /// <summary>
        /// Whether the caller is the local system account, which holds privileges no other account does
        /// and therefore is not refused where every other account is.
        /// </summary>
        public static bool IsLocalSystem { get; } = GetIsLocalSystem();

        /// <summary>
        /// Whether the caller holds the privilege needed to read another process's memory, which is what
        /// reading version information out of a running process actually requires.
        /// </summary>
        /// <remarks>
        /// Asked directly rather than inferred from elevation. The two normally agree - an elevated
        /// administrator holds it and an ordinary user does not - but the code under test tests for the
        /// privilege, so a gate that tested for elevation instead would be asserting a different thing
        /// and would be wrong on a machine whose policy has been changed.
        /// </remarks>
        public static bool HasDebugPrivilege { get; } = PSADT.Security.PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeDebugPrivilege);

        /// <summary>
        /// Whether the caller holds the privilege needed to reassign ownership of a file or directory,
        /// which is what changing an owner actually requires.
        /// </summary>
        public static bool HasTakeOwnershipPrivilege { get; } = PSADT.Security.PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeTakeOwnershipPrivilege);

        /// <summary>
        /// Whether the caller holds both privileges needed to make any account the owner of a file or directory,
        /// rather than only itself or one of its own groups.
        /// </summary>
        /// <remarks>A backup operator holds the restore privilege without the take-ownership one, so both are asked.</remarks>
        public static bool CanAssignAnyOwner { get; } = HasTakeOwnershipPrivilege && PSADT.Security.PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeRestorePrivilege);

        /// <summary>
        /// The 32-bit Windows PowerShell, which the tests needing a WOW64 caller run the code under test in.
        /// </summary>
        public static FileInfo Wow64PowerShellExecutable { get; } = new(Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe"));

        /// <summary>
        /// The 32-bit PING, for the tests needing a 32-bit process to look at.
        /// </summary>
        public static FileInfo Wow64PingExecutable { get; } = new(Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            "PING.EXE"));

        /// <summary>
        /// Whether the code under test can be run in a 32-bit process, which is the only way to reach its WOW64 branches.
        /// </summary>
        /// <remarks>
        /// Windows PowerShell can only load the net472 build, so only that test host can hand it the assemblies beside
        /// it. The host has to be 64-bit itself, so that it is a native process the 32-bit side can be pointed at.
        /// </remarks>
        public static bool CanRunUnderWow64 { get; } = Environment.Is64BitProcess
            && RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal)
            && Wow64PowerShellExecutable.Exists;

        /// <summary>
        /// Whether the code under test can be run in a 32-bit process holding the privilege to read another process's memory.
        /// </summary>
        public static bool CanReadProcessMemoryUnderWow64 => CanRunUnderWow64 && HasDebugPrivilege;

        /// <summary>
        /// Whether the code under test can be run in a 32-bit process without the privilege to open every process.
        /// </summary>
        public static bool CanRunUnderWow64WithoutDebugPrivilege => CanRunUnderWow64 && !HasDebugPrivilege;

        /// <summary>
        /// Whether this 64-bit host can start a 32-bit process and read its memory.
        /// </summary>
        public static bool CanRead32BitProcessMemory => HasDebugPrivilege && Environment.Is64BitProcess && Wow64PingExecutable.Exists;

        /// <summary>
        /// Whether this host is an x64 process, which the jump <see cref="NativeExportHook"/> writes is encoded for.
        /// </summary>
        public static bool IsX64Process => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture is System.Runtime.InteropServices.Architecture.X64;

        /// <summary>
        /// Whether the client/server executables are present where <c language="csharp">ClientServerUtilities</c> looks
        /// for them, which the tests choosing, launching or reading one need.
        /// </summary>
        /// <remarks>
        /// The type initialises without them, but choosing which client to launch asks whether the default build is
        /// Authenticode trusted, and that check throws rather than returning false for a file that does not exist. The
        /// project builds and copies them, but a build that addresses an inner target framework directly skips that step,
        /// so the tests confirm it rather than assume it.
        /// </remarks>
        public static bool ClientServerExecutablesPresent { get; } = GetClientServerExecutablesPresent();

        /// <summary>
        /// A font file to read a title out of, or <see langword="null"/> when the machine has none of
        /// the ones we recognise.
        /// </summary>
        /// <remarks>
        /// The candidate is restricted to a font that ships with every Windows installation, so the
        /// expected title is known ahead of time rather than being whatever the font happens to say.
        /// </remarks>
        public static FileInfo? ArialFont { get; } = FindFirstExistingFile(Path.Join(FontsDirectory, "arial.ttf"));

        /// <summary>
        /// A font collection file, used to cover the multiple-face branch of the name table walk, or
        /// <see langword="null"/> when the machine has none.
        /// </summary>
        public static FileInfo? FontCollection { get; } = FindFirstExistingFile(
            Path.Join(FontsDirectory, "cambria.ttc"),
            Path.Join(FontsDirectory, "batang.ttc"),
            Path.Join(FontsDirectory, "mingliu.ttc"));

        /// <summary>
        /// An executable carrying an embedded Authenticode signature, or <see langword="null"/> when
        /// none of the candidates are present.
        /// </summary>
        /// <remarks>
        /// Catalog-signed binaries are deliberately excluded. The trust check under test asks
        /// <c language="csharp">WinVerifyTrust</c> for a file-based verification with URL retrieval limited to the cache,
        /// which does not consult the system catalogues, so an operating system binary such as
        /// <c language="text">notepad.exe</c> reports as untrusted despite being signed. Only files carrying the
        /// signature in the image itself are a valid positive fixture.
        /// </remarks>
        public static FileInfo? EmbeddedSignedExecutable { get; } = FindFirstExistingFile(
            Path.Join(ProgramFilesDirectory, "PowerShell", "7", "pwsh.exe"),
            Path.Join(ProgramFilesDirectory, "dotnet", "dotnet.exe"),
            Path.Join(ProgramFilesDirectory, "Git", "cmd", "git.exe"));

        /// <summary>
        /// Whether a binary with an embedded signature was found, which gates the tests needing one.
        /// </summary>
        public static bool HasEmbeddedSignedExecutable => EmbeddedSignedExecutable is not null;

        /// <summary>
        /// Whether a font to read a title from was found, which gates the tests needing one.
        /// </summary>
        public static bool HasArialFont => ArialFont is not null;

        /// <summary>
        /// Whether a font collection was found, which gates the tests needing one.
        /// </summary>
        public static bool HasFontCollection => FontCollection is not null;

        /// <summary>
        /// Whether a cached patch was found, which gates the tests needing one.
        /// </summary>
        public static bool HasCachedMspPackage => CachedMspPackage is not null;

        /// <summary>
        /// A patch cached by Windows Installer, or <see langword="null"/> when there is none.
        /// </summary>
        /// <remarks>
        /// Still taken from the cache under <c language="text">%SystemRoot%\Installer</c>, unlike
        /// <see cref="TestMsiPackage"/>, because no patch is committed for the tests to read and one cannot be
        /// authored here - a patch is a diff between two builds of a product. Enumeration is best-effort: an
        /// unreadable store simply produces no fixture, and the tests that need one skip.
        /// </remarks>
        public static FileInfo? CachedMspPackage { get; } = FindFirstReadableCachedPackage("*.msp");

        /// <summary>
        /// Something the shell would open through a DDE conversation, or <see langword="null"/> when the
        /// machine registers no such association.
        /// </summary>
        /// <remarks>
        /// Candidates come from the registry and the association API confirms them, since a class can register
        /// an empty DDE key to turn DDE off, which the shell honours and a key check alone does not: browsers do
        /// it, and so do the built-in HTML and XML classes. The API also applies any per-user choice of handler.
        /// A protocol is preferred to a file type, and the value is only ever inspected, never launched.
        /// </remarks>
        public static string? DdeLaunchTarget { get; } = FindDdeLaunchTarget();

        /// <summary>
        /// Whether a DDE association was found, which gates the tests needing one.
        /// </summary>
        public static bool HasDdeAssociation => DdeLaunchTarget is not null;

        /// <summary>
        /// Finds a protocol or file extension whose default verb is registered with a DDE command.
        /// </summary>
        /// <returns>A value that launch information resolves to that association, or <see langword="null"/> if there is none.</returns>
        private static string? FindDdeLaunchTarget()
        {
            using RegistryKey classes = Registry.ClassesRoot;
            string? extension = null;
            foreach (string name in RegistryUtilities.GetSubKeyNames(classes))
            {
                using RegistryKey? key = classes.OpenSubKey(name);
                if (key is null)
                {
                    continue;
                }
                if (!name.StartsWith('.'))
                {
                    if (key.GetValue("URL Protocol") is not null && HasDdeOpenKey(classes, name) && HasDdeDefaultCommand(ASSOCF.ASSOCF_IS_PROTOCOL, name))
                    {
                        return $"{name}:psadt";
                    }
                }
                else if (extension is null && !name.StartsWith(".psadt-dde", StringComparison.OrdinalIgnoreCase) && key.GetValue(name: null) is string progId && HasDdeOpenKey(classes, progId) && HasDdeDefaultCommand(ASSOCF.ASSOCF_NONE, name))
                {
                    extension = name;
                }
            }
            return extension is null ? null : $"psadt{extension}";
        }

        /// <summary>
        /// Determines whether a class registers a DDE key under its open verb, which is the cheap check that
        /// narrows the candidates before the shell is asked.
        /// </summary>
        /// <param name="classes">The classes root.</param>
        /// <param name="name">The protocol or programmatic identifier to look under.</param>
        /// <returns><see langword="true"/> if a DDE key is registered; otherwise, <see langword="false"/>.</returns>
        private static bool HasDdeOpenKey(RegistryKey classes, string name)
        {
            using RegistryKey? ddeexec = classes.OpenSubKey($@"{name}\shell\open\ddeexec");
            return ddeexec is not null;
        }

        /// <summary>
        /// Determines whether the shell would open the association through a DDE conversation under the verb it
        /// picks when none is given, which is the question the launcher's own detector asks.
        /// </summary>
        /// <param name="flags">Whether the association is a protocol or a file extension.</param>
        /// <param name="association">The protocol or file extension.</param>
        /// <returns><see langword="true"/> if a DDE command is registered for its default verb; otherwise, <see langword="false"/>.</returns>
        private static bool HasDdeDefaultCommand(ASSOCF flags, string association)
        {
            return NativeMethods.AssocQueryString(flags, ASSOCSTR.ASSOCSTR_DDECOMMAND, association, pszExtra: null, default, out _) == HRESULT.S_FALSE;
        }

        /// <summary>
        /// Lists the classes root's subkeys until Windows reports there are no more, as <see cref="RegistryKey.GetSubKeyNames"/> does on .NET.
        /// </summary>
        /// <remarks>
        /// On .NET Framework, <see cref="RegistryKey.GetSubKeyNames"/> counts them first and throws if any go before it reaches the
        /// end, as they do when a <see cref="DdeFileType"/> is removed in a test running beside this probe, in this test host or another.
        /// </remarks>
        /// <returns>The names of the subkeys, less any that went while they were listed.</returns>
        /// <exception cref="Win32Exception">Thrown if Windows could not list them for any other reason.</exception>
        private static IReadOnlyList<string> GetClassNames()
        {
            [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern WIN32_ERROR RegEnumKeyExW(SafeRegistryHandle hKey, uint dwIndex, ref char lpName, ref uint lpcchName, IntPtr lpReserved, IntPtr lpClass, IntPtr lpcchClass, IntPtr lpftLastWriteTime);

            // Reading a base key's handle opens the key again, and the handle is the reader's to close.
            using SafeRegistryHandle classes = Registry.ClassesRoot.Handle;
            List<string> names = [];
            Span<char> name = stackalloc char[256];
            while (true)
            {
                uint length = (uint)name.Length;
                WIN32_ERROR result = RegEnumKeyExW(classes, (uint)names.Count, ref MemoryMarshal.GetReference(name), ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (result is WIN32_ERROR.ERROR_NO_MORE_ITEMS)
                {
                    return names;
                }
                if (result is not WIN32_ERROR.ERROR_SUCCESS)
                {
                    throw new Win32Exception((int)result);
                }
                names.Add(name[..(int)length].ToString());
            }
        }

        /// <summary>
        /// Determines the executable hosting the tests.
        /// </summary>
        /// <returns>The executable.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the framework reports no main module for the test host.</exception>
        private static FileInfo GetTestHostExecutable()
        {
            using Process current = Process.GetCurrentProcess();
            return new(current.MainModule?.FileName ?? throw new InvalidOperationException("The test host has no main module."));
        }

        /// <summary>
        /// Determines whether the caller is running with administrative rights.
        /// </summary>
        /// <returns><see langword="true"/> if the caller is elevated; otherwise, <see langword="false"/>.</returns>
        private static bool GetIsElevated()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// <summary>
        /// Determines whether the caller is the local system account.
        /// </summary>
        /// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
        private static bool GetIsLocalSystem()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) is true;
        }

        /// <summary>
        /// Determines whether every client/server executable is present beside the loaded assembly.
        /// </summary>
        /// <remarks>
        /// The paths are derived the same way <c language="csharp">ClientServerUtilities</c> derives them.
        /// </remarks>
        /// <returns><see langword="true"/> if all four are present; otherwise, <see langword="false"/>.</returns>
        private static bool GetClientServerExecutablesPresent()
        {
            if (Path.GetDirectoryName(typeof(TestEnvironment).Assembly.Location) is not string assemblyDirectory)
            {
                return false;
            }
            string clientServerDirectory = assemblyDirectory.EndsWith("net472", StringComparison.Ordinal)
                ? assemblyDirectory
                : Path.Join(Directory.GetParent(assemblyDirectory)?.FullName, "net472");
            foreach (string name in ClientServerExecutableNames)
            {
                if (!File.Exists(Path.Join(clientServerDirectory, name)))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Returns the first of the given paths that exists.
        /// </summary>
        /// <param name="paths">The candidate paths, in preference order.</param>
        /// <returns>The first path that exists, or <see langword="null"/> if none do.</returns>
        private static FileInfo? FindFirstExistingFile(params string[] paths)
        {
            foreach (string path in paths)
            {
                FileInfo file = new(path);
                if (file.Exists)
                {
                    return file;
                }
            }
            return null;
        }

        /// <summary>
        /// Returns the first package matching the given pattern that the caller can open for reading.
        /// </summary>
        /// <param name="pattern">The search pattern to match, such as <c language="text">*.msp</c>.</param>
        /// <returns>The first readable package, or <see langword="null"/> if there is none.</returns>
        private static FileInfo? FindFirstReadableCachedPackage(string pattern)
        {
            DirectoryInfo installerCache = new(InstallerCacheDirectory);

            // The cache can be missing or refuse enumeration, and individual entries in it can carry
            // permissions that exclude an unelevated caller, so all of these are treated as "no fixture".
            return FindFirstReadableFile(() => installerCache.EnumerateFiles(pattern, SearchOption.TopDirectoryOnly));
        }

        /// <summary>
        /// Returns the first of the enumerated files that the caller can open for reading.
        /// </summary>
        /// <param name="enumerate">Starts the enumeration, which can fail as it starts or part-way through.</param>
        /// <returns>The first readable file, or <see langword="null"/> if there is none or the enumeration failed.</returns>
        internal static FileInfo? FindFirstReadableFile(Func<IEnumerable<FileInfo>> enumerate)
        {
            try
            {
                return enumerate().FirstOrDefault(static file => CanOpenForReading(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Determines whether the given file can be opened for reading by this caller.
        /// </summary>
        /// <param name="file">The file to try.</param>
        /// <returns><see langword="true"/> if it opened; otherwise, <see langword="false"/>.</returns>
        private static bool CanOpenForReading(FileInfo file)
        {
            try
            {
                using FileStream stream = file.OpenRead();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
