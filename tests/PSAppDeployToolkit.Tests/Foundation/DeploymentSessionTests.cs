using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32;
using PSADT.AccountManagement;
using PSADT.PowerShellTestFixture;
using PSADT.ProcessManagement;
using PSAppDeployToolkit.Foundation;
using PSAppDeployToolkit.Logging;
using PSAppDeployToolkit.Tests.TestHelpers;
using Xunit;

namespace PSAppDeployToolkit.Tests.Foundation
{
    /// <summary>
    /// Tests the object a deployment runs inside.
    /// </summary>
    /// <remarks>
    /// Built through its real constructor against a seated module database, which is the only way in: the
    /// constructor reads the configuration and environment out of the database and settles them for the lifetime of
    /// the session, so a mid-flight configuration change cannot disturb a deployment already under way.
    /// <para>
    /// The constructor is where nearly all of the behaviour is. It maps forty parameters, derives an install title
    /// and name, settles a log path, rotates logs, resolves the deployment mode and checks the session is viable -
    /// so most of what is tested here is asserted by constructing a session and looking at what came out.
    /// </para>
    /// </remarks>
    /// <param name="powerShell">The hosted engine, shared across the collection.</param>
    [Collection(PowerShellCollection.Name)]
    public sealed class DeploymentSessionTests(PowerShellFixture powerShell)
    {
        /// <summary>
        /// Verifies that every parameter the constructor reads lands on the property that belongs to it.
        /// </summary>
        /// <remarks>
        /// Twenty-seven near-identical blocks, each reading one key and casting it to one type, which is where a
        /// transposed key or a pasted-and-not-edited assignment hides. Every value here is distinct from every
        /// other of its type, so a pair read the wrong way round cannot agree by accident - the two versions and
        /// the two exit code lists are deliberately different from each other for that reason.
        /// </remarks>
        [Fact]
        public void DeploymentSession_MapsEveryParameterToItsOwnProperty()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DateTime scriptDate = new(2026, 3, 4, 0, 0, 0, DateTimeKind.Unspecified);
            Dictionary<string, object> parameters = new(StringComparer.OrdinalIgnoreCase)
            {
                { "DeploymentType", DeploymentType.Repair },
                { "DeployMode", DeployMode.Silent },
                { "AppVendor", "MappedVendor" },
                { "AppName", "MappedName" },
                { "AppVersion", "9.8.7" },
                { "AppArch", "MappedArch" },
                { "AppLang", "MappedLang" },
                { "AppRevision", "MappedRevision" },
                { "AppSuccessExitCodes", customAppSuccessExitCodes },
                { "AppRebootExitCodes", customAppRebootExitCodes },
                { "AppProcessesToClose", new[] { new ProcessDefinition("mapped", "Mapped Process") } },
                { "AppScriptVersion", new Version(1, 2, 3, 4) },
                { "AppScriptDate", scriptDate },
                { "AppScriptAuthor", "MappedAuthor" },
                { "DeployAppScriptFriendlyName", "MappedFriendlyName" },
                { "DeployAppScriptVersion", new Version(5, 6, 7, 8) },
                { "DeployAppScriptParameters", new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { { "MappedKey", "MappedValue" } } },
                { "DeployAppScriptSessionState", powerShell.ModuleSessionState },
                { "ScriptDirectory", new[] { temp.GetPath("MappedScriptDirectory") } },
                { "DirFiles", temp.GetPath("MappedFiles") },
                { "DirSupportFiles", temp.GetPath("MappedSupportFiles") },
                { "DefaultMsiFile", temp.GetPath("Mapped.msi") },
                { "DefaultMstFile", temp.GetPath("Mapped.mst") },
                { "DefaultMspFiles", new[] { temp.GetPath("Mapped.msp") } },
                { "InstallTitle", "Mapped Install Title" },
                { "InstallName", "MappedInstallName" },
                { "LogName", "MappedLogName.log" },
            };

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert: the two enumerations.
            Assert.Equal(DeploymentType.Repair, session.DeploymentType);
            Assert.Equal(DeployMode.Silent, session.DeployMode);

            // Assert: the application's own description.
            Assert.Equal("MappedVendor", session.AppVendor);
            Assert.Equal("MappedName", session.AppName);
            Assert.Equal("9.8.7", session.AppVersion);
            Assert.Equal("MappedArch", session.AppArch);
            Assert.Equal("MappedLang", session.AppLang);
            Assert.Equal("MappedRevision", session.AppRevision);
            Assert.Equal([8001, 8002], session.AppSuccessExitCodes);
            Assert.Equal([7001, 7002], session.AppRebootExitCodes);
            Assert.Equal(["mapped"], [.. session.AppProcessesToClose.Select(static process => process.Name)]);

            // Assert: the two scripts, whose versions are the pair most likely to be crossed.
            Assert.Equal(new Version(1, 2, 3, 4), session.AppScriptVersion);
            Assert.Equal(scriptDate, session.AppScriptDate);
            Assert.Equal("MappedAuthor", session.AppScriptAuthor);
            Assert.Equal("MappedFriendlyName", session.DeployAppScriptFriendlyName);
            Assert.Equal(new Version(5, 6, 7, 8), session.DeployAppScriptVersion);
            Assert.NotNull(session.DeployAppScriptParameters);
            Assert.Equal("MappedValue", Assert.Contains("MappedKey", session.DeployAppScriptParameters));
            Assert.Same(powerShell.ModuleSessionState, session.DeployAppScriptSessionState);

            // Assert: the directories and files, each of which arrives as a string and leaves as an object.
            Assert.Equal([temp.GetPath("MappedScriptDirectory")], [.. session.ScriptDirectory.Select(static directory => directory.FullName)]);
            Assert.Equal(temp.GetPath("MappedFiles"), session.DirFiles?.FullName);
            Assert.Equal(temp.GetPath("MappedSupportFiles"), session.DirSupportFiles?.FullName);
            Assert.Equal(temp.GetPath("Mapped.msi"), session.DefaultMsiFile?.FullName);
            Assert.Equal(temp.GetPath("Mapped.mst"), session.DefaultMstFile?.FullName);
            Assert.Equal([temp.GetPath("Mapped.msp")], [.. session.DefaultMspFiles.Select(static file => file.FullName)]);

            // Assert: the three the caller can name outright.
            Assert.Equal("Mapped Install Title", session.InstallTitle);
            Assert.Equal("MappedInstallName", session.InstallName);
            Assert.Equal("MappedLogName.log", session.LogName);
        }

        /// <summary>
        /// Verifies that each switch the constructor reads sets the flag that belongs to it.
        /// </summary>
        /// <remarks>
        /// Thirteen more near-identical blocks, and only four of the flags they set are visible on the session, so
        /// the rest are read off the field itself. The alternative would be to reach each one through the
        /// behaviour it changes much later in the constructor, which would test the behaviour rather than the
        /// mapping and would leave the ones with no separable behaviour untested.
        /// <para>
        /// <c language="csharp">RequireAdmin</c> is left to its own test, since setting it decides whether the constructor throws.
        /// </para>
        /// </remarks>
        [Fact]
        public void DeploymentSession_MapsEverySwitchToItsOwnFlag()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            Assert.SkipWhen(environment.IsTerminalServer, "TerminalServerMode would change a terminal server's install mode.");
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);
            Dictionary<string, object> parameters = MinimalParameters();
            foreach (string key in SwitchedSettings.Keys)
            {
                parameters.Add(key, new SwitchParameter(isPresent: true));
            }

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            DeploymentSettings settings = SettingsOf(session);
            Assert.Equal(
                [.. SwitchedSettings.Select(static switched => $"{switched.Key} => set")],
                [.. SwitchedSettings.Select(switched => $"{switched.Key} => {((settings & switched.Value) == switched.Value ? "set" : "unset")}")]);

            // Assert: the three that are also visible from outside agree with the field.
            Assert.True(session.SuppressRebootPassThru);
            Assert.True(session.TerminalServerMode);
            Assert.True(session.DisableLogging);
        }

        /// <summary>
        /// Verifies that a session given no switches carries none of the flags they set.
        /// </summary>
        /// <remarks>
        /// The other half of the mapping. Without this a flag set unconditionally would pass the test above
        /// while being wrong for every deployment that did not ask for it.
        /// </remarks>
        [Fact]
        public void DeploymentSession_CarriesNoSwitchedFlagsWhenGivenNoSwitches()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            DeploymentSettings settings = SettingsOf(session);
            Assert.Equal(
                [.. SwitchedSettings.Select(static switched => $"{switched.Key} => unset")],
                [.. SwitchedSettings.Select(switched => $"{switched.Key} => {((settings & switched.Value) == switched.Value ? "set" : "unset")}")]);
            Assert.False(session.SuppressRebootPassThru);
            Assert.False(session.TerminalServerMode);
            Assert.False(session.DisableLogging);
            Assert.False(session.RequireAdmin);
        }

        /// <summary>
        /// Verifies that every setting the constructor reads from the configuration lands on the field that belongs to it.
        /// </summary>
        /// <remarks>
        /// Ten near-identical reads, each naming a section and a key as string literals with nothing checking that
        /// the pair belongs together, which is where a transposed key or a pasted-and-not-edited line hides. The two
        /// exit codes live in a different section from everything else and are the pair most likely to be crossed, so
        /// they are set to values nothing else uses. Read off the fields directly because none of the ten has a public
        /// surface, and reaching them through the behaviour each one changes would test the behaviour instead.
        /// </remarks>
        [Fact]
        public void DeploymentSession_MapsEveryConfiguredSettingToItsOwnField()
        {
            // Arrange: every value distinct from every other of its type, so a pair read the wrong way round cannot
            // agree by accident.
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogStyle = "Legacy";
            configuration.LogMaxHistory = 17;
            configuration.LogMaxSize = 23;
            configuration.DefaultExitCode = 60101;
            configuration.DeferExitCode = 60102;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(temp.GetPath("Logs"), FieldOf<DirectoryInfo>(session, "ConfigLogPath").FullName);
            Assert.Equal(LogStyle.Legacy, FieldOf<LogStyle>(session, "LogStyle"));
            Assert.Equal(17, FieldOf<int>(session, "LogMaxHistory"));
            Assert.Equal(60101, FieldOf<int>(session, "DefaultExitCode"));
            Assert.Equal(60102, FieldOf<int>(session, "DeferExitCode"));
            Assert.StartsWith($@"{configuration.RegPath}\", FieldOf<string>(session, "RegKeyDeferBase"), StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that the configured log style is read without regard to case, as the log writer reads it.
        /// </summary>
        /// <param name="logStyle">The configured style, in some case.</param>
        /// <param name="expected">The style it names.</param>
        [Theory]
        [InlineData("cmtrace", LogStyle.CMTrace)]
        [InlineData("LEGACY", LogStyle.Legacy)]
        public void DeploymentSession_ReadsTheLogStyleWithoutRegardToCase(string logStyle, LogStyle expected)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogStyle = logStyle;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(expected, FieldOf<LogStyle>(session, "LogStyle"));
        }

        /// <summary>
        /// Verifies that each flag the constructor reads from the configuration lands on the field that belongs to it.
        /// </summary>
        /// <remarks>
        /// Separated from the settings above because three booleans cannot all differ from one another in one run, so
        /// two of them read the wrong way round would agree. One case per flag, each turning on exactly the one it is
        /// for, which leaves no pair agreeing in every case. The compressed case stages its log under the shared temp
        /// folder, so the name is unique and the staging folder is removed afterwards.
        /// </remarks>
        /// <param name="compressLogs">Whether logs are compressed on closure.</param>
        /// <param name="logWriteToHost">Whether log entries are echoed to the host.</param>
        /// <param name="logHostOutputToStdStreams">Whether host output bypasses PowerShell.</param>
        [Theory]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        [InlineData(false, false, true)]
        public void DeploymentSession_MapsEachConfiguredFlagToItsOwnField(bool compressLogs, bool logWriteToHost, bool logHostOutputToStdStreams)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = compressLogs;
            configuration.LogWriteToHost = logWriteToHost;
            configuration.LogHostOutputToStdStreams = logHostOutputToStdStreams;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters(); parameters["AppName"] = UniqueAppName();

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            try
            {
                Assert.Equal(compressLogs, FieldOf<bool>(session, "CompressLogs"));
                Assert.Equal(logWriteToHost, FieldOf<bool>(session, "LogWriteToHost"));
                Assert.Equal(logHostOutputToStdStreams, FieldOf<bool>(session, "LogHostOutputToStdStreams"));
            }
            finally
            {
                Delete(session.LogPath);
            }
        }

        /// <summary>
        /// Verifies that a configured language override is reported, and that nothing is said when there is none.
        /// </summary>
        /// <remarks>
        /// The one configured setting read as a nullable rather than as a value, since a deployment that has not
        /// overridden its language is the ordinary case rather than a misconfiguration.
        /// </remarks>
        [Fact]
        public void DeploymentSession_ReportsAConfiguredLanguageOverrideOnlyWhenThereIsOne()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration overridden = Configuration(temp);
            overridden.LanguageOverride = "en-AU";

            // Act
            IReadOnlyList<LogEntry> withOverride = LogBufferOf(overridden);
            IReadOnlyList<LogEntry> withoutOverride = LogBufferOf(Configuration(temp));

            // Assert
            Assert.Contains(withOverride, static entry => entry.Message.Contains("override the detected primary UI language with the following UI language: [en-AU]", StringComparison.Ordinal));
            Assert.DoesNotContain(withoutOverride, static entry => entry.Message.Contains("override the detected primary UI language", StringComparison.Ordinal));
        }

        /// <summary>
        /// Verifies that a language override that is not a language is passed over rather than stopping the session.
        /// </summary>
        /// <remarks>
        /// The one configured setting a deployment reads without insisting on it, so a value of the wrong type reads
        /// as no override at all and the session opens. Worth pinning because it is the only one of the ten that
        /// behaves this way: every other setting stops the session if the configuration got it wrong, and a reader
        /// skimming the constructor would reasonably expect this one to as well.
        /// </remarks>
        [Fact]
        public void DeploymentSession_PassesOverALanguageOverrideThatIsNotALanguage()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Assert.IsType<IDictionary>(ModuleDatabase.GetConfig()["UI"], exactMatch: false)["LanguageOverride"] = 3081;

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.DoesNotContain(session.GetLogBuffer(), static entry => entry.Message.Contains("override the detected primary UI language", StringComparison.Ordinal));
        }

        /// <summary>
        /// Verifies that a configured setting the constructor cannot read is named rather than guessed at.
        /// </summary>
        /// <remarks>
        /// A setting removed from <c language="text">config.psd1</c> used to fail on the cast that followed it, which
        /// named the type it could not convert and not the setting that was wrong. What is being pinned is that the
        /// name survives the constructor's own failure handling, which closes the half-built session and wraps
        /// whatever went wrong before rethrowing it.
        /// </remarks>
        [Fact]
        public void DeploymentSession_NamesTheConfiguredSettingItCouldNotRead()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Assert.IsType<IDictionary>(ModuleDatabase.GetConfig()["Toolkit"], exactMatch: false).Remove("LogMaxHistory");

            // Act
            Exception failure = ThrowsLeavingTheProcessExitCodeAlone<ApplicationException>(static () => new DeploymentSession(MinimalParameters(), noExitOnClose: true, compatibilityMode: false));

            // Assert
            Assert.Contains(
                "'LogMaxHistory'",
                Assert.IsType<InvalidOperationException>(failure.InnerException).Message,
                StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a switch passed but turned off is not the same as one never passed at all.
        /// </summary>
        /// <remarks>
        /// <c language="csharp">NoProcessDetection</c> is the one parameter of the forty with three states rather than two. Absent
        /// leaves detection to the usual rules, on suppresses it, and explicitly off forces it - so the flag being
        /// clear is only half of what an explicit no means. The other half changes how the deployment mode is
        /// resolved and is asserted there.
        /// </remarks>
        [Fact]
        public void NoProcessDetection_PassedAsFalseDoesNotSetTheFlag()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("NoProcessDetection", new SwitchParameter(isPresent: false));

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeploymentSettings.None, SettingsOf(session) & DeploymentSettings.NoProcessDetection);
        }

        /// <summary>
        /// Verifies that zero-config detection takes no file as an image to mount whose extension only begins with .wim.
        /// </summary>
        /// <remarks>
        /// Windows PowerShell's .NET matches a pattern's three-letter extension against a longer one through its short
        /// name, which a volume making 8.3 names gives <c language="text">image.wimx</c> as <c language="text">IMAGE~1.WIM</c>.
        /// Mounting that would fail the session. The test skips where nothing matches that way.
        /// </remarks>
        /// <exception cref="Win32Exception">Thrown if the file's short name could not be read.</exception>
        [Fact]
        public void DeploymentSession_MountsNoImageForAFileWhoseExtensionOnlyBeginsWithWim()
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern uint GetShortPathNameW(string lpszLongPath, char[] lpszShortPath, uint cchBuffer);

            // Arrange: a files folder holding only such a file, with detection forced
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DirectoryInfo files = Directory.CreateDirectory(temp.GetPath("Files"));
            string image = Path.Join(files.FullName, "image.wimx");
            File.WriteAllText(image, "not an image");
            char[] buffer = new char[1024];
            uint length = GetShortPathNameW(image, buffer, (uint)buffer.Length);
            if (length is 0 || length >= buffer.Length)
            {
                throw new Win32Exception();
            }
            Assert.SkipUnless(RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal) && new string(buffer, 0, (int)length).EndsWith(".WIM", StringComparison.OrdinalIgnoreCase), "Requires .NET Framework and a volume that gives the file a short name ending in .WIM.");
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("DirFiles", files.FullName);
            parameters.Add("ForceWimDetection", new SwitchParameter(isPresent: true));

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(files.FullName, session.DirFiles?.FullName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that the choice of whether the session may exit the process is carried, not inferred.
        /// </summary>
        /// <param name="noExitOnClose">What the session was told at construction.</param>
        /// <param name="expected">Whether it should then agree to exit.</param>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void CanExitOnClose_FollowsTheChoiceMadeAtConstruction(bool noExitOnClose, bool expected)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose, compatibilityMode: false);

            // Assert
            Assert.Equal(expected, session.CanExitOnClose());
        }

        /// <summary>
        /// Verifies that a session told nothing about the application describes itself from the module.
        /// </summary>
        /// <remarks>
        /// The path a caller takes by dot-sourcing the toolkit without a deployment script. Everything the session
        /// goes on to name itself - its title, its install name, its log file, its deferral registry key - is
        /// built from these four, so a session with no application would otherwise have nothing to be called.
        /// </remarks>
        [Fact]
        public void DeploymentSession_DescribesItselfFromTheModuleWhenGivenNoAppName()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);

            // Act
            DeploymentSession session = new(
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { { "DeployMode", DeployMode.Silent } },
                noExitOnClose: true,
                compatibilityMode: false);

            // Assert
            Assert.Equal(environment.AppDeployToolkitName, session.AppName);
            Assert.Equal(environment.AppDeployMainScriptVersion.ToString(), session.AppVersion);
            Assert.Equal(environment.CurrentLanguage, session.AppLang);
            Assert.Equal("01", session.AppRevision);
        }

        /// <summary>
        /// Verifies that a vendor given without an application name is thrown away rather than kept.
        /// </summary>
        /// <remarks>
        /// Surprising enough to be worth writing down. A session that has to name itself from the module is not
        /// the caller's application at all, so keeping the caller's vendor would produce a title crediting them
        /// with the toolkit. The vendor is discarded even though it was supplied.
        /// </remarks>
        [Fact]
        public void DeploymentSession_DiscardsAVendorGivenWithoutAnAppName()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);

            // Act
            DeploymentSession session = new(
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "AppVendor", "DiscardedVendor" },
                    { "DeployMode", DeployMode.Silent },
                },
                noExitOnClose: true,
                compatibilityMode: false);

            // Assert
            Assert.Null(session.AppVendor);
            Assert.DoesNotContain("DiscardedVendor", session.InstallTitle, StringComparison.Ordinal);
            Assert.DoesNotContain("DiscardedVendor", session.InstallName, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that an install title not supplied is built from the vendor, name and version.
        /// </summary>
        [Fact]
        public void InstallTitle_IsBuiltFromTheVendorNameAndVersion()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "AppVendor", "Contoso" },
                    { "AppName", "Test App" },
                    { "AppVersion", "1.0.0" },
                    { "DeployMode", DeployMode.Silent },
                },
                noExitOnClose: true,
                compatibilityMode: false);

            // Assert
            Assert.Equal("Contoso Test App 1.0.0", session.InstallTitle);
        }

        /// <summary>
        /// Verifies that a title with no vendor to put in front of it does not begin with a space.
        /// </summary>
        /// <remarks>
        /// The vendor is interpolated with a trailing space whether or not there is a vendor, so a session
        /// without one is built from a string that begins with the space that would have followed it.
        /// </remarks>
        [Fact]
        public void InstallTitle_HasNoLeadingSpaceWhenThereIsNoVendor()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "AppName", "Test App" },
                    { "AppVersion", "1.0.0" },
                    { "DeployMode", DeployMode.Silent },
                },
                noExitOnClose: true,
                compatibilityMode: false);

            // Assert
            Assert.Equal("Test App 1.0.0", session.InstallTitle);
        }

        /// <summary>
        /// Verifies that a run of whitespace in a supplied title is collapsed to a single space.
        /// </summary>
        /// <remarks>
        /// The title is shown to the person at the machine and written into every log, so a doubled space wants
        /// normalising. Collapsing is what the install name's own tidying does one line later, and what this is
        /// expected to do here.
        /// </remarks>
        [Fact]
        public void InstallTitle_CollapsesARunOfWhitespaceToASingleSpace()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("InstallTitle", "Contoso  Test  Suite");

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal("Contoso Test Suite", session.InstallTitle);
        }

        /// <summary>
        /// Verifies that an install name not supplied is built from all six parts of the application.
        /// </summary>
        [Fact]
        public void InstallName_IsBuiltFromAllSixPartsOfTheApplication()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "AppVendor", "Contoso" },
                    { "AppName", "Test App" },
                    { "AppVersion", "1.0.0" },
                    { "AppArch", "x64" },
                    { "AppLang", "EN" },
                    { "AppRevision", "01" },
                    { "DeployMode", DeployMode.Silent },
                },
                noExitOnClose: true,
                compatibilityMode: false);

            // Assert: the spaces are removed rather than replaced, so the name stays usable as a file name.
            Assert.Equal("Contoso_TestApp_1.0.0_x64_EN_01", session.InstallName);
        }

        /// <summary>
        /// Verifies that the separators left behind by parts the caller did not give are not left dangling.
        /// </summary>
        /// <remarks>
        /// Six parts joined by five underscores, so a session naming only three of them ends in a run of
        /// separators with nothing between them. They are trimmed from the end and collapsed in the middle,
        /// which is what keeps a log file name from ending in punctuation.
        /// </remarks>
        [Fact]
        public void InstallName_TrimsAndCollapsesTheSeparatorsOfPartsNotGiven()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "AppVendor", "Contoso" },
                    { "AppName", "TestApp" },
                    { "AppVersion", "1.0.0" },
                    { "DeployMode", DeployMode.Silent },
                },
                noExitOnClose: true,
                compatibilityMode: false);

            // Assert
            Assert.Equal("Contoso_TestApp_1.0.0", session.InstallName);
        }

        /// <summary>
        /// Verifies that characters a file name cannot carry are removed from the install name.
        /// </summary>
        /// <remarks>
        /// The install name becomes a log file name and a registry key name, so anything the file system refuses
        /// has to go before it gets there rather than when the log is first written.
        /// </remarks>
        [Fact]
        public void InstallName_StripsCharactersAFileNameCannotCarry()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "AppVendor", "Contoso" },
                    { "AppName", "Test:App*Name?" },
                    { "AppVersion", "1.0.0" },
                    { "DeployMode", DeployMode.Silent },
                },
                noExitOnClose: true,
                compatibilityMode: false);

            // Assert
            Assert.Equal("Contoso_TestAppName_1.0.0", session.InstallName);
        }

        /// <summary>
        /// Verifies that the two backwards-compatibility strings describe the moment the session began.
        /// </summary>
        /// <remarks>
        /// Both are formatted from the session's own start time for the benefit of scripts written against older
        /// versions. The date is day-first, which is the pair of parts most easily crossed and is only visible on
        /// a day that could not also be a month.
        /// </remarks>
        [Fact]
        public void CurrentDateAndTime_DescribeTheMomentTheSessionBegan()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(session.CurrentDateTime.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture), session.CurrentDate);
            Assert.Equal(session.CurrentDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture), session.CurrentTime);

            // Assert: read back rather than only formatted, so a transposed day and month would show.
            DateTime parsed = DateTime.ParseExact(session.CurrentDate, "dd-MM-yyyy", CultureInfo.InvariantCulture);
            Assert.Equal(session.CurrentDateTime.Date, parsed);
        }

        /// <summary>
        /// Verifies that a session logs into the configured directory, creating it if it is not there.
        /// </summary>
        /// <remarks>
        /// The plain case, and the one that has to work before any of the nesting options mean anything. The
        /// directory is created rather than required, since a fresh machine has never logged anything.
        /// </remarks>
        [Fact]
        public void LogPath_IsTheConfiguredDirectoryAndIsCreated()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Assert.False(Directory.Exists(configuration.LogPath));

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(configuration.LogPath, session.LogPath.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(session.LogPath.FullName));
        }

        /// <summary>
        /// Verifies that a session told to log to a subfolder puts its logs under one named for the install.
        /// </summary>
        [Fact]
        public void LogPath_NestsUnderTheInstallNameWhenLoggingToASubfolder()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToSubfolder = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(
                Path.Join(configuration.LogPath, $"{session.InstallName}_{session.DeploymentType}"),
                session.LogPath.FullName,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a session told to log to a hierarchy nests by vendor, then name, then version.
        /// </summary>
        /// <remarks>
        /// The order is the point. Three levels of the same kind of value, so a pair transposed would still produce
        /// three plausible directories and only the shape would be wrong.
        /// </remarks>
        [Fact]
        public void LogPath_NestsByVendorThenNameThenVersionWhenLoggingToAHierarchy()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("AppVendor", "Contoso");

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(
                Path.Join(configuration.LogPath, "Contoso", "TestApp", "1.0.0"),
                session.LogPath.FullName,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a hierarchy with no vendor to nest under does not gain an empty level.
        /// </summary>
        /// <remarks>
        /// The three levels are joined before being appended, so a session without a vendor builds a path that
        /// begins with the separator that would have followed it. An empty directory level would put every
        /// vendorless deployment in the same unnamed folder.
        /// </remarks>
        [Fact]
        public void LogPath_OmitsTheVendorLevelWhenThereIsNoVendor()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(
                Path.Join(configuration.LogPath, "TestApp", "1.0.0"),
                session.LogPath.FullName,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that each level of a hierarchy loses the characters a folder name can't carry, and that a level left with
        /// nothing is left out rather than nesting the rest wrongly.
        /// </summary>
        /// <remarks>
        /// Windows PowerShell's .NET refuses a colon inside a path as a format it doesn't support, which the session then
        /// reported as a deferral, and a slash would otherwise make two levels of one.
        /// </remarks>
        [Fact]
        public void LogPath_StripsWhatAFolderNameCannotCarryWhenLoggingToAHierarchy()
        {
            // Arrange: names that no folder can carry, and a wildcard version
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = "Test:App/One";
            parameters["AppVersion"] = "1.0*";
            parameters.Add("AppVendor", "<>|");

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(Path.Join(configuration.LogPath, "TestAppOne", "1.0"), session.LogPath.FullName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a hierarchy keeps only the configured number of previous versions.
        /// </summary>
        /// <remarks>
        /// The setting is named for hierarchy levels but counts sibling version folders of the application being
        /// deployed, and the folder for the version now being deployed is not one of them. So a maximum of two
        /// leaves two previous versions plus the current one, and the oldest are removed by creation time rather
        /// than by name - a version numbered higher is not necessarily newer.
        /// </remarks>
        [Fact]
        public void LogPath_KeepsOnlyTheConfiguredNumberOfPreviousVersions()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            configuration.LogMaxHierarchy = 2;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());

            // Arrange: four previous versions, aged a day apart in an order their names don't follow.
            string appDirectory = Path.Join(configuration.LogPath, "Contoso", "TestApp");
            string[] previous = ["3.0.0", "1.0.0", "4.0.0", "2.0.0"];
            for (int index = 0; index < previous.Length; index++)
            {
                DirectoryInfo created = Directory.CreateDirectory(Path.Join(appDirectory, previous[index]));
                created.CreationTime = DateTime.Now.AddDays(index - previous.Length);

                // Last-write times run the other way round.
                created.LastWriteTime = DateTime.Now.AddDays(-index - 1);
            }
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppVersion"] = "5.0.0";
            parameters.Add("AppVendor", "Contoso");

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert: the two oldest are gone, the two newest remain, and the current one was added.
            string[] remaining = [.. new DirectoryInfo(appDirectory).GetDirectories().Select(static directory => directory.Name)];
            Assert.Equal(3, remaining.Length);
            Assert.Contains("5.0.0", remaining, StringComparer.Ordinal);
            Assert.Contains("4.0.0", remaining, StringComparer.Ordinal);
            Assert.Contains("2.0.0", remaining, StringComparer.Ordinal);
            Assert.DoesNotContain("3.0.0", remaining, StringComparer.Ordinal);
            Assert.DoesNotContain("1.0.0", remaining, StringComparer.Ordinal);
            Assert.Equal(Path.Join(appDirectory, "5.0.0"), session.LogPath.FullName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that a hierarchy with no version to nest under prunes nothing, as the level above then holds other
        /// applications' folders rather than previous versions.
        /// </summary>
        /// <param name="appVendor">The vendor to nest under, if any, which decides whose folders sit beside the session's.</param>
        [Theory]
        [InlineData("Contoso")]
        [InlineData(null)]
        public void LogPath_PrunesNothingWhenThereIsNoVersion(string? appVendor)
        {
            // Arrange: other applications' folders beside where the session's goes, more than the maximum allows
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            configuration.LogMaxHierarchy = 0;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string parentDirectory = appVendor is not null ? Path.Join(configuration.LogPath, appVendor) : configuration.LogPath;
            string[] others = ["OtherApp", "AnotherApp"];
            foreach (string other in others)
            {
                _ = Directory.CreateDirectory(Path.Join(parentDirectory, other));
            }
            Dictionary<string, object> parameters = MinimalParameters();
            _ = parameters.Remove("AppVersion");
            if (appVendor is not null)
            {
                parameters.Add("AppVendor", appVendor);
            }

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(Path.Join(parentDirectory, "TestApp"), session.LogPath.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.All(others, other => Assert.True(Directory.Exists(Path.Join(parentDirectory, other)), other));
        }

        /// <summary>
        /// Verifies that a hierarchy whose application name leaves no level prunes nothing, as the version folder then sits
        /// among the vendor's other applications.
        /// </summary>
        [Fact]
        public void LogPath_PrunesNothingWhenTheNameLeavesNoLevel()
        {
            // Arrange: the vendor's other applications, more than the maximum allows
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            configuration.LogMaxHierarchy = 0;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string vendorDirectory = Path.Join(configuration.LogPath, "Contoso");
            string[] others = ["OtherApp", "AnotherApp"];
            foreach (string other in others)
            {
                _ = Directory.CreateDirectory(Path.Join(vendorDirectory, other));
            }
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = "???";
            parameters.Add("AppVendor", "Contoso");

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(Path.Join(vendorDirectory, "1.0.0"), session.LogPath.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.All(others, other => Assert.True(Directory.Exists(Path.Join(vendorDirectory, other)), other));
        }

        /// <summary>
        /// Verifies that a hierarchy level of only dots is left out, rather than moving the log path within or above the
        /// vendor's folder.
        /// </summary>
        /// <remarks>Pruning beside a folder moved like that deletes other applications' or other vendors' folders.</remarks>
        /// <param name="appVersion">A version of only dots.</param>
        [Theory]
        [InlineData(".")]
        [InlineData("..")]
        public void LogPath_LeavesOutALevelOfOnlyDots(string appVersion)
        {
            // Arrange: another vendor's folder and the vendor's other application, more than the maximum allows
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            configuration.LogMaxHierarchy = 0;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string[] others = [Path.Join(configuration.LogPath, "Fabrikam"), Path.Join(configuration.LogPath, "Contoso", "OtherApp")];
            foreach (string other in others)
            {
                _ = Directory.CreateDirectory(other);
            }
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppVersion"] = appVersion;
            parameters.Add("AppVendor", "Contoso");

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(Path.Join(configuration.LogPath, "Contoso", "TestApp"), session.LogPath.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.All(others, static other => Assert.True(Directory.Exists(other), other));
        }

        /// <summary>
        /// Verifies that a previous version's log folder that can't be removed is left with a warning, rather than failing
        /// the session.
        /// </summary>
        /// <remarks>A file held open without sharing deletion stands in for a log another process still has open.</remarks>
        [Fact]
        public void LogPath_WarnsAboutAPreviousVersionItCannotRemove()
        {
            // Arrange: a previous version whose log is held open, with a maximum that prunes it
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogToHierarchy = true;
            configuration.LogMaxHierarchy = 0;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string previous = Directory.CreateDirectory(Path.Join(configuration.LogPath, "TestApp", "0.9.0")).FullName;
            using FileStream held = new(Path.Join(previous, "held.log"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.True(Directory.Exists(previous));
            Assert.Contains(session.GetLogBuffer(), entry => entry.Severity is LogSeverity.Warning && entry.Message.Contains(previous, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that a session set to compress its logs writes them somewhere temporary first.
        /// </summary>
        /// <remarks>
        /// Logs destined for a zip are written to a staging folder rather than to the configured directory, so that
        /// the archive can be assembled from a folder holding nothing else.
        /// </remarks>
        [Fact]
        public void LogPath_IsATemporaryStagingFolderWhenCompressingLogs()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, environment);
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            try
            {
                Assert.Equal(
                    Path.Join(environment.EnvTemp.FullName, $"{session.InstallName}_{session.DeploymentType}"),
                    session.LogPath.FullName,
                    StringComparer.OrdinalIgnoreCase);
                Assert.True(Directory.Exists(session.LogPath.FullName));
            }
            finally
            {
                Delete(session.LogPath);
            }
        }

        /// <summary>
        /// Verifies that a staging folder left behind by an earlier run is emptied rather than added to.
        /// </summary>
        /// <remarks>
        /// The folder is named from the install and the deployment type, so a run that failed before its archive
        /// was assembled leaves one behind under exactly the name the next run will use. Adding to it would put
        /// another deployment's logs in this deployment's archive.
        /// </remarks>
        [Fact]
        public void LogPath_EmptiesAStagingFolderLeftByAnEarlierRun()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, environment);
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();

            // Arrange: a session built only to find out what the staging folder will be called, then a leftover
            // file placed in it as an earlier run would have.
            DeploymentSession first = new(parameters, noExitOnClose: true, compatibilityMode: false);
            DirectoryInfo staging = first.LogPath;
            string leftover = Path.Join(staging.FullName, "LeftBehind.log");
            File.WriteAllText(leftover, "an earlier run");

            // Act
            DeploymentSession second = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            try
            {
                Assert.Equal(staging.FullName, second.LogPath.FullName, StringComparer.OrdinalIgnoreCase);
                Assert.False(File.Exists(leftover));
            }
            finally
            {
                Delete(second.LogPath);
            }
        }

        /// <summary>
        /// Verifies that the staging folder is open only to SYSTEM, Administrators and the caller.
        /// </summary>
        /// <remarks>
        /// SYSTEM's temporary directory can be C:\Windows\Temp, where users may create folders. A user who got into
        /// the staging folder could plant a junction there for the archive to follow.
        /// </remarks>
        [Fact]
        public void LogPath_StagingFolderIsOpenOnlyToSystemAdministratorsAndTheCaller()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            try
            {
                DirectorySecurity security = session.LogPath.GetAccessControl(AccessControlSections.Access);
                HashSet<IdentityReference> granted = [.. security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(static rule => rule.IdentityReference)];
                Assert.True(security.AreAccessRulesProtected);
                Assert.True(granted.SetEquals([AccountUtilities.LocalSystemSid, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, domainSid: null), AccountUtilities.CallerSid]));
            }
            finally
            {
                Delete(session.LogPath);
            }
        }

        /// <summary>
        /// Verifies that a log file name is built from the install, a discriminator and the deployment type, and
        /// carries the user's name only when the deployment is not elevated.
        /// </summary>
        /// <remarks>
        /// The user name is appended when the process is not elevated because an unelevated user cannot write over
        /// a file in the configured log directory that belongs to somebody else. Asserted as an equivalence rather
        /// than for one case, so it holds whether or not the tests are being run elevated.
        /// </remarks>
        [Fact]
        public void NewLogFileName_NamesTheLogFromTheInstallAndDiscriminator()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            string name = session.NewLogFileName("Discriminator", fileNameOnly: true);

            // Assert
            Assert.Equal(
                $"{session.InstallName}_Discriminator_{session.DeploymentType}{(environment.IsAdmin ? null : $"_{environment.EnvUserName}")}.log",
                name,
                StringComparer.Ordinal);

            // Assert: the user's name is there exactly when the deployment could not write over another's file.
            Assert.Equal(!environment.IsAdmin, name.Contains($"_{environment.EnvUserName}.", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that the log file name follows the LocalSystem account rather than administrative rights when the
        /// configuration asks for its paths to be based on the system context.
        /// </summary>
        /// <remarks>
        /// PathsBasedOnSystemContext sends every caller but LocalSystem to the user-accessible log path, so the name
        /// has to carry the user for every caller but LocalSystem as well, or an administrator would claim the
        /// unsuffixed file that LocalSystem writes. Asserted as an equivalence, so it holds under any account.
        /// </remarks>
        [Fact]
        public void NewLogFileName_FollowsTheSystemContextWhenTheConfigurationAsksForIt()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.PathsBasedOnSystemContext = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, environment);

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            string name = session.NewLogFileName("Discriminator", fileNameOnly: true);

            // Assert
            Assert.Equal(
                $"{session.InstallName}_Discriminator_{session.DeploymentType}{(environment.IsLocalSystemAccount ? null : $"_{environment.EnvUserName}")}.log",
                name,
                StringComparer.Ordinal);

            // Assert: the user's name is there for every account but LocalSystem, which owns the unsuffixed file.
            Assert.Equal(!environment.IsLocalSystemAccount, name.Contains($"_{environment.EnvUserName}.", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Verifies that a log file name is returned beneath the log path unless only the name was asked for.
        /// </summary>
        [Fact]
        public void NewLogFileName_ReturnsAFullPathUnlessOnlyTheNameWasAskedFor()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(
                Path.Join(session.LogPath.FullName, session.NewLogFileName("Discriminator", fileNameOnly: true)),
                session.NewLogFileName("Discriminator", fileNameOnly: false),
                StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that a session given no log name takes one named after the module.
        /// </summary>
        [Fact]
        public void LogName_IsNamedAfterTheModuleWhenNoneWasSupplied()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(session.NewLogFileName(PowerShellFixture.ModuleName, fileNameOnly: true), session.LogName, StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that an application whose name carries braces can still name its log file.
        /// </summary>
        /// <remarks>
        /// Braces are legal in a file name, so they survive into the install name, and the install name goes on to
        /// become the template the discriminator is substituted into. A product code is a realistic application
        /// name for a zero-config deployment, so this is a name a caller can plausibly supply.
        /// </remarks>
        [Fact]
        public void NewLogFileName_NamesTheLogWhenTheInstallNameCarriesBraces()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = "{2FB2E3A0-1A2B-4C3D-9E4F-5A6B7C8D9E0F}";

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Contains("{2FB2E3A0-1A2B-4C3D-9E4F-5A6B7C8D9E0F}", session.InstallName, StringComparison.Ordinal);
            Assert.Contains("Discriminator", session.NewLogFileName("Discriminator", fileNameOnly: true), StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that an install name carrying what the placeholder used to be is left alone.
        /// </summary>
        /// <remarks>
        /// The template is built by interpolating the install name and then substituting the discriminator into
        /// what comes out, so a placeholder a caller could supply is a placeholder their own text gets replaced
        /// by. Braces are legal in a file name, so an install name of "App{0}" reached the template intact and
        /// came back as "AppDiscriminator_Discriminator_Install" while the placeholder was still "{0}".
        /// </remarks>
        [Fact]
        public void NewLogFileName_LeavesAnInstallNameCarryingBracedDigitsAlone()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = "App{0}";

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            string name = session.NewLogFileName("Discriminator", fileNameOnly: true);

            // Assert
            Assert.Contains("App{0}", name, StringComparison.Ordinal);
            Assert.DoesNotContain("AppDiscriminator", name, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that an existing log is archived rather than added to when appending is turned off.
        /// </summary>
        /// <remarks>
        /// A named log file is supplied so the test knows what the file will be called before the session that
        /// rotates it exists. The archive keeps the extension, which is what stops a rotated log from becoming
        /// unrecognisable to whatever collects them.
        /// </remarks>
        [Fact]
        public void LogFile_IsArchivedWhenAppendingIsTurnedOff()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogAppend = false;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string logDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
            File.WriteAllText(Path.Join(logDirectory, "rotate.log"), PreviousContent);
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("LogName", "rotate.log");

            // Act
            _ = new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert: the previous log was moved aside under a timestamped name, keeping its extension.
            string archive = Assert.Single(Directory.GetFiles(logDirectory, "rotate_*.log"));
            Assert.Equal(PreviousContent, File.ReadAllText(archive));

            // Assert: and a new log took its place.
            Assert.DoesNotContain(PreviousContent, File.ReadAllText(Path.Join(logDirectory, "rotate.log")), StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a log past the configured size is archived even though appending is on.
        /// </summary>
        /// <remarks>
        /// The other reason to rotate, and the one a long-running deployment hits. The new log says why it was
        /// rotated, which is the only record of it once the old file has been renamed.
        /// </remarks>
        [Fact]
        public void LogFile_IsArchivedWhenItOutgrowsTheConfiguredSize()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogAppend = true;
            configuration.LogMaxSize = 1;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string logDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
            File.WriteAllText(Path.Join(logDirectory, "rotate.log"), new string('x', 1_200_000));
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("LogName", "rotate.log");

            // Act
            _ = new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            _ = Assert.Single(Directory.GetFiles(logDirectory, "rotate_*.log"));
            Assert.Contains("Maximum log file size", File.ReadAllText(Path.Join(logDirectory, "rotate.log")), StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a log rotated for its size says so once in the new log and once in the archive.
        /// </summary>
        /// <remarks>Entries made before the log is opened are buffered and written when it is, so one written straight to
        /// the file before then would appear twice.</remarks>
        [Fact]
        public void LogFile_SizeRotationIsNotedOnceInEachLog()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogAppend = true;
            configuration.LogMaxSize = 1;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string logDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
            File.WriteAllText(Path.Join(logDirectory, "rotate.log"), new string('x', 1_200_000));
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("LogName", "rotate.log");

            // Act
            _ = new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            string newLog = File.ReadAllText(Path.Join(logDirectory, "rotate.log"));
            string archive = File.ReadAllText(Assert.Single(Directory.GetFiles(logDirectory, "rotate_*.log")));
            Assert.Equal(1, CountOccurrences(newLog, "Maximum log file size"));
            Assert.Equal(1, CountOccurrences(newLog, "Previous log file was renamed"));
            Assert.Equal(1, CountOccurrences(archive, "Maximum log file size"));
        }

        /// <summary>
        /// Verifies that archiving a log removes the oldest archives beyond the configured history.
        /// </summary>
        /// <remarks>
        /// Counted after the current log has been moved aside, so the freshly made archive is one of the files
        /// competing to be kept. Ordered by last write time rather than by name, since a timestamped name sorts
        /// differently from the order the files were written in.
        /// </remarks>
        [Fact]
        public void LogFile_ArchivingKeepsOnlyTheConfiguredHistory()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogAppend = false;
            configuration.LogMaxHistory = 2;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string logDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
            File.WriteAllText(Path.Join(logDirectory, "rotate.log"), PreviousContent);

            // Arrange: three archives already there, aged so their order is not in doubt.
            string[] existing = ["rotate_2026-01-03T000000.log", "rotate_2026-01-01T000000.log", "rotate_2026-01-02T000000.log"];
            for (int index = 0; index < existing.Length; index++)
            {
                string path = Path.Join(logDirectory, existing[index]);
                File.WriteAllText(path, existing[index]);
                File.SetLastWriteTime(path, DateTime.Now.AddDays(index - existing.Length));

                // Creation times run the other way round.
                File.SetCreationTime(path, DateTime.Now.AddDays(-index - 1));
            }
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("LogName", "rotate.log");

            // Act
            _ = new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert: four archives competed and the two oldest lost.
            string[] archives = [.. Directory.GetFiles(logDirectory, "rotate_*.log").Select(static path => new FileInfo(path).Name)];
            Assert.Equal(2, archives.Length);
            Assert.Contains(existing[2], archives, StringComparer.Ordinal);
            Assert.DoesNotContain(existing[0], archives, StringComparer.Ordinal);
            Assert.DoesNotContain(existing[1], archives, StringComparer.Ordinal);
        }

        /// <summary>
        /// Verifies that archiving a log prunes only its own archives, leaving other logs whose names begin with its name.
        /// </summary>
        /// <remarks>
        /// Another user's log of the same deployment carries the user's name after the deployment's, and an archive of
        /// another log can begin with this one's name too. Only this log's name, a timestamp and its extension is one of its
        /// archives.
        /// </remarks>
        [Fact]
        public void LogFile_ArchivingLeavesOtherLogsSharingItsNameAlone()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.LogAppend = false;
            configuration.LogMaxHistory = 0;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            string logDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
            File.WriteAllText(Path.Join(logDirectory, "rotate.log"), PreviousContent);

            // Arrange: other logs and their archives, each beginning with this log's name.
            string[] others = ["rotateother.log", "rotate_jdoe.log", "rotate_jdoe_2026-01-01T000000.log"];
            foreach (string other in others)
            {
                File.WriteAllText(Path.Join(logDirectory, other), other);
            }
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("LogName", "rotate.log");

            // Act
            _ = new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.All(others, other => Assert.True(File.Exists(Path.Join(logDirectory, other)), other));
        }

        /// <summary>
        /// Verifies that a session with no deferral history recorded reports none.
        /// </summary>
        /// <remarks>
        /// The first run of any deployment. The registry key does not exist, and the answer has to be nothing
        /// rather than an empty history, because the two mean different things to whatever asks.
        /// </remarks>
        [Fact]
        public void GetDeferHistory_ReportsNothingWhenNoneWasEverRecorded()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Null(session.GetDeferHistory());
        }

        /// <summary>
        /// Verifies that a deferral history written can be read back as it was written.
        /// </summary>
        /// <remarks>
        /// The values cross the registry as strings and a DWORD and come back parsed, so the round trip is where a
        /// format that cannot be read back would show. The deadline is written as universal time and read back
        /// without one, so it is the instant rather than the reading that has to survive.
        /// <para>
        /// The run interval is written and read back through <see cref="DeploymentSession.GetDeferHistory"/>, so the test verifies both the
        /// round-trip value on the returned history and that the registry value was persisted as expected.
        /// </para>
        /// </remarks>
        [Fact]
        public void SetDeferHistory_WritesAHistoryThatCanBeReadBack()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());
            DateTime deadline = new(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc);
            DateTime lastTime = new(2026, 8, 30, 9, 30, 0, DateTimeKind.Utc);
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Act
            session.SetDeferHistory(deferTimesRemaining: 3, deadline, TimeSpan.FromHours(1), lastTime);
            DeferHistory? history = session.GetDeferHistory();

            // Assert
            Assert.NotNull(history);
            Assert.Equal(3u, history.DeferTimesRemaining);
            Assert.Equal(deadline, Assert.NotNull(history.DeferDeadline).ToUniversalTime());
            Assert.Equal(lastTime, Assert.NotNull(history.DeferRunIntervalLastTime).ToUniversalTime());
            Assert.Equal(TimeSpan.FromHours(1), history.DeferRunInterval);

            // Assert: the run interval was also persisted to the registry.
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey($@"{registry.SubKeyName}\{PowerShellFixture.ModuleName}\DeferHistory\{session.InstallName}");
            Assert.NotNull(key);
            Assert.Equal("01:00:00", key.GetValue("DeferRunInterval"));
        }

        /// <summary>
        /// Verifies that only the parts of a deferral history that were given are written.
        /// </summary>
        /// <remarks>
        /// Each part is written separately, so a deployment counting deferrals without a deadline must not acquire
        /// one. A history is reported at all only because one of the three readable values is present.
        /// </remarks>
        [Fact]
        public void SetDeferHistory_WritesOnlyTheValuesItWasGiven()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Act
            session.SetDeferHistory(deferTimesRemaining: 2, deferDeadline: null, deferRunInterval: null, deferRunIntervalLastTime: null);
            DeferHistory? history = session.GetDeferHistory();

            // Assert
            Assert.NotNull(history);
            Assert.Equal(2u, history.DeferTimesRemaining);
            Assert.Null(history.DeferDeadline);
            Assert.Null(history.DeferRunIntervalLastTime);
        }

        /// <summary>
        /// Verifies that a count of deferrals remaining with its top bit set is read back.
        /// </summary>
        /// <remarks>The registry provider gives such a value as a <see cref="uint"/>, measured rather than documented.</remarks>
        /// <param name="count">The count to write and read back.</param>
        [Theory]
        [InlineData(2147483648u)]
        [InlineData(uint.MaxValue)]
        public void GetDeferHistory_ReadsADeferralCountWithItsTopBitSet(uint count)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Act
            session.SetDeferHistory(deferTimesRemaining: count, deferDeadline: null, deferRunInterval: null, deferRunIntervalLastTime: null);
            DeferHistory? history = session.GetDeferHistory();

            // Assert
            Assert.Equal(count, history?.DeferTimesRemaining);
        }

        /// <summary>
        /// Verifies that a count of deferrals remaining written as a string, as 4.0 wrote it, is read back as the number it
        /// holds.
        /// </summary>
        [Fact]
        public void GetDeferHistory_ReadsADeferralCountWrittenAsAString()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            using (RegistryKey history = Registry.CurrentUser.CreateSubKey(FieldOf<string>(session, "RegKeyDeferHistory")[@"HKCU:\".Length..]))
            {
                history.SetValue("DeferTimesRemaining", "3", RegistryValueKind.String);
            }

            // Act
            DeferHistory? recorded = session.GetDeferHistory();

            // Assert
            Assert.Equal(3u, recorded?.DeferTimesRemaining);
        }

        /// <summary>
        /// Verifies that a session given nothing to record writes no deferral history at all.
        /// </summary>
        /// <remarks>
        /// The key is created by the first value written, so a call with nothing to write must not create it - an
        /// empty key would make a later read report a history where there is none.
        /// </remarks>
        [Fact]
        public void SetDeferHistory_WritesNothingWhenGivenNothing()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Act
            session.SetDeferHistory(deferTimesRemaining: null, deferDeadline: null, deferRunInterval: null, deferRunIntervalLastTime: null);

            // Assert
            Assert.Null(session.GetDeferHistory());
            Assert.Null(Registry.CurrentUser.OpenSubKey(registry.SubKeyName));
        }

        /// <summary>
        /// Verifies that resetting a deferral history takes away what was recorded.
        /// </summary>
        /// <remarks>
        /// Called when a deployment completes, so that the next one starts with its full complement of deferrals.
        /// Resetting one that was never recorded has to be harmless, since that is the usual case.
        /// </remarks>
        [Fact]
        public void ResetDeferHistory_TakesAwayWhatWasRecorded()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetDeferHistory(deferTimesRemaining: 1, deferDeadline: null, deferRunInterval: null, deferRunIntervalLastTime: null);
            Assert.NotNull(session.GetDeferHistory());

            // Act
            session.ResetDeferHistory();

            // Assert
            Assert.Null(session.GetDeferHistory());

            // Assert: and doing it again is not an error.
            session.ResetDeferHistory();
            Assert.Null(session.GetDeferHistory());
        }

        /// <summary>
        /// Verifies that a deferral history is read back and taken away when the install name carries brackets.
        /// </summary>
        /// <remarks>Brackets are ordinary in a file name, so the install name keeps them, but a provider path reads them as
        /// a wildcard.</remarks>
        [Fact]
        public void DeferHistory_IsReadAndResetWhenTheInstallNameCarriesBrackets()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using TempRegistryKey registry = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp, registry), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("InstallName", "Test[1]App");
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Act
            session.SetDeferHistory(deferTimesRemaining: 2, deferDeadline: null, deferRunInterval: null, deferRunIntervalLastTime: null);
            DeferHistory? recorded = session.GetDeferHistory();
            session.ResetDeferHistory();

            // Assert
            Assert.Equal(2u, recorded?.DeferTimesRemaining);
            Assert.Null(session.GetDeferHistory());
        }

        /// <summary>
        /// Verifies that a session can be closed with an exit message that carries braces.
        /// </summary>
        /// <remarks>
        /// The closing message is assembled once and the outcome put into it afterwards, so an exit message is a
        /// caller's text landing inside a template. Braces are ordinary in the text a deployment reports - an MSI
        /// product code, an installer's own error text - and they must reach the log as they were written.
        /// </remarks>
        [Fact]
        public void Close_ReportsAnExitMessageThatCarriesBraces()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("LogName", "closing.log");
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Act
            _ = session.Close("MSI {2FB2E3A0-1A2B-4C3D-9E4F-5A6B7C8D9E0F} returned {1603}");

            // Assert: the message reached the log with its braces intact and the outcome substituted around it.
            string log = File.ReadAllText(Path.Join(configuration.LogPath, "closing.log"));
            Assert.Contains("MSI {2FB2E3A0-1A2B-4C3D-9E4F-5A6B7C8D9E0F} returned {1603}", log, StringComparison.Ordinal);
            Assert.Contains("completed in [", log, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a session whose install name carries braces still archives its logs.
        /// </summary>
        /// <remarks>
        /// The archive is named from the install name and a timestamp is put into it afterwards. A failure here is
        /// quiet rather than loud - the archiving is wrapped in a catch that logs and carries on - so the
        /// deployment would appear to succeed while leaving its logs uncompressed in a staging folder that is
        /// never cleaned up.
        /// </remarks>
        [Fact]
        public void Close_ArchivesTheLogsWhenTheInstallNameCarriesBraces()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = $"{{{UniqueAppName()}}}";
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            DirectoryInfo staging = session.LogPath;

            // Act
            try
            {
                _ = session.Close(exitMessage: null);

                // Assert: the logs were archived and the staging folder taken away with them.
                _ = Assert.Single(Directory.GetFiles(configuration.LogPath, "*.zip"));
                Assert.False(Directory.Exists(staging.FullName));
            }
            finally
            {
                Delete(staging);
            }
        }

        /// <summary>
        /// Verifies that an archive folder that can't be made leaves the staged logs and the session's own exit code.
        /// </summary>
        /// <remarks>A throw here would make Close-ADTSession exit with 60001.</remarks>
        [Fact]
        public void Close_KeepsTheStagedLogsWhenTheArchiveFolderCannotBeMade()
        {
            // Arrange: a file where the log folder's parent should be
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            string blocker = temp.GetPath("blocker.txt");
            File.WriteAllText(blocker, "a file");
            configuration.LogPath = Path.Join(blocker, "Logs");
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            DirectoryInfo staging = session.LogPath;

            // Act
            try
            {
                int exitCode = session.Close(exitMessage: null);

                // Assert
                Assert.Equal(0, exitCode);
                Assert.True(Directory.Exists(staging.FullName));
            }
            finally
            {
                Delete(staging);
            }
        }

        /// <summary>
        /// Verifies that an entry written after the archive leaves the staging folder gone.
        /// </summary>
        /// <remarks>A closed session stays listed while its PostClose callbacks run, and they can log.</remarks>
        [Fact]
        public void WriteLogEntry_AfterTheArchiveLeavesTheStagingFolderGone()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            DirectoryInfo staging = session.LogPath;

            // Act
            try
            {
                _ = session.Close(exitMessage: null);
                session.WriteLogEntry("An entry after the archive.");

                // Assert
                Assert.False(Directory.Exists(staging.FullName));
            }
            finally
            {
                Delete(staging);
            }
        }

        /// <summary>
        /// Verifies that archiving the logs removes the oldest archives beyond the configured history.
        /// </summary>
        /// <remarks>
        /// Counted before the archive is written rather than after, so the pending one has to be allowed for. Left
        /// out, the directory keeps one more archive than was asked for and never sheds it, since every later run
        /// counts the same way.
        /// </remarks>
        [Fact]
        public void Close_ArchivingTheLogsKeepsOnlyTheConfiguredHistory()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            configuration.LogMaxHistory = 2;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            DirectoryInfo staging = session.LogPath;

            // Arrange: the history already full, aged so their order is not in doubt.
            string archiveDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
            string prefix = FieldOf<string>(session, "ArchiveNamePrefix");
            string[] existing = [$"{prefix}_2020-01-01T000000.zip", $"{prefix}_2020-01-02T000000.zip"];
            for (int index = 0; index < existing.Length; index++)
            {
                string path = Path.Join(archiveDirectory, existing[index]);
                File.WriteAllText(path, existing[index]);
                File.SetLastWriteTime(path, DateTime.Now.AddDays(index - existing.Length));

                // Creation times run the other way round.
                File.SetCreationTime(path, DateTime.Now.AddDays(-index - 1));
            }

            // Act
            try
            {
                _ = session.Close(exitMessage: null);

                // Assert: three archives competed for two places and the oldest lost.
                string[] archives = [.. new DirectoryInfo(archiveDirectory).GetFiles("*.zip").Select(static file => file.Name)];
                Assert.Equal(2, archives.Length);
                Assert.Contains(existing[1], archives, StringComparer.Ordinal);
                Assert.DoesNotContain(existing[0], archives, StringComparer.Ordinal);
            }
            finally
            {
                Delete(staging);
            }
        }

        /// <summary>
        /// Verifies that archiving the logs gives up no earlier archive when the new one can't be written.
        /// </summary>
        /// <remarks>A folder standing where the new archive goes makes writing it fail, as a full disk would.</remarks>
        [Fact]
        public void Close_ArchivingTheLogsKeepsTheHistoryWhenTheNewArchiveFails()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            configuration.LogMaxHistory = 1;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            DirectoryInfo staging = session.LogPath;

            // Arrange: a full history, and a folder named as the new archive will be
            string archiveDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
            string prefix = FieldOf<string>(session, "ArchiveNamePrefix");
            string existing = Path.Join(archiveDirectory, $"{prefix}_2020-01-01T000000.zip");
            File.WriteAllText(existing, "older");
            string timestamp = session.CurrentDateTime.ToString("O", CultureInfo.InvariantCulture).Split('.')[0].Replace(":", newValue: null, StringComparison.Ordinal);
            _ = Directory.CreateDirectory(Path.Join(archiveDirectory, $"{prefix}_{timestamp}.zip"));

            // Act
            try
            {
                _ = session.Close(exitMessage: null);

                // Assert
                Assert.True(File.Exists(existing));
            }
            finally
            {
                Delete(staging);
            }
        }

        /// <summary>
        /// Verifies that a deployment with nothing to close resolves to silent.
        /// </summary>
        /// <remarks>
        /// The ordinary end of the resolution chain. A deployment that named no processes has nothing to ask a
        /// user about, so it stops being interactive rather than showing a dialog nobody needs to answer.
        /// </remarks>
        [Fact]
        public void DeployMode_ResolvesToSilentWhenNoProcessesWereSpecified()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            DeploymentSession session = new(AutoModeParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeployMode.Silent, session.DeployMode);
            Assert.True(session.IsSilent());
            Assert.True(session.IsNonInteractive());
        }

        /// <summary>
        /// Verifies that a deployment mode the caller chose is never resolved away from.
        /// </summary>
        /// <remarks>
        /// Every step of the resolution asks first whether the mode was set explicitly, and stops if it was. This
        /// is the case that would otherwise be silently overridden: a caller asking for an interactive deployment
        /// with no processes to close meets the rule that would have made it silent.
        /// </remarks>
        [Fact]
        public void DeployMode_IsLeftAloneWhenTheCallerChoseIt()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            SkipWithoutSomeoneToInteract(environment);
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);
            Dictionary<string, object> parameters = AutoModeParameters();
            parameters.Add("DeployMode", DeployMode.Interactive);

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeployMode.Interactive, session.DeployMode);
            Assert.False(session.IsSilent());
            Assert.False(session.IsNonInteractive());
        }

        /// <summary>
        /// Verifies that a deployment stays interactive while a process it must close is running.
        /// </summary>
        /// <remarks>
        /// The reason the resolution consults the running process list at all: somebody has to be asked to close
        /// something. The test host is the process named, since it is the one process guaranteed to be running.
        /// </remarks>
        [Fact]
        public void DeployMode_StaysInteractiveWhileASpecifiedProcessIsRunning()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            SkipWithoutSomeoneToInteract(environment);
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);
            Dictionary<string, object> parameters = AutoModeParameters();
            using Process current = Process.GetCurrentProcess();
            parameters.Add("AppProcessesToClose", new[] { new ProcessDefinition(current.ProcessName) });

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeployMode.Interactive, session.DeployMode);
            Assert.False(session.IsSilent());
        }

        /// <summary>
        /// Verifies that a deployment whose named processes are not running resolves to silent.
        /// </summary>
        [Fact]
        public void DeployMode_ResolvesToSilentWhenTheSpecifiedProcessesAreNotRunning()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = AutoModeParameters();
            parameters.Add("AppProcessesToClose", new[] { new ProcessDefinition($"psadt-absent-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}") });

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeployMode.Silent, session.DeployMode);
        }

        /// <summary>
        /// Verifies that a deployment told not to detect processes keeps the mode it started with.
        /// </summary>
        /// <remarks>
        /// Automatic resolution would have made this silent. Suppressing detection leaves the mode unresolved,
        /// and an unresolved mode becomes interactive at the end of the chain.
        /// </remarks>
        [Fact]
        public void DeployMode_IsLeftAloneWhenProcessDetectionIsSuppressed()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            SkipWithoutSomeoneToInteract(environment);
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);
            Dictionary<string, object> parameters = AutoModeParameters();
            parameters.Add("NoProcessDetection", new SwitchParameter(isPresent: true));

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeployMode.Interactive, session.DeployMode);
        }

        /// <summary>
        /// Verifies that a switch passed but turned off forces the detection it would otherwise have suppressed.
        /// </summary>
        /// <remarks>
        /// The other half of the only three-state parameter of the forty, and the half that is not visible in the
        /// flags. A deployment with no processes named reaches the same silent mode either way, so what separates
        /// forcing from the ordinary path is which branch reported it - and the log is where that shows.
        /// </remarks>
        [Fact]
        public void DeployMode_TakesTheForcedPathWhenProcessDetectionIsExplicitlyNotSuppressed()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            SkipWithoutSomeoneToInteract(environment);
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);
            Dictionary<string, object> parameters = AutoModeParameters();
            parameters.Add("NoProcessDetection", new SwitchParameter(isPresent: false));

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeployMode.Silent, session.DeployMode);
            Assert.Contains(
                "-NoProcessDetection was explicitly set to false",
                string.Join(Environment.NewLine, session.GetLogBuffer().Select(static entry => entry.Message)),
                StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a non-interactive deployment is not also a silent one.
        /// </summary>
        /// <remarks>
        /// Two flags of three states between them: silent implies non-interactive, non-interactive does not imply
        /// silent. The module chooses whether to show a dialog on one and whether to suppress output on the other.
        /// </remarks>
        [Fact]
        public void DeployMode_NonInteractiveIsNonInteractiveWithoutBeingSilent()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            SkipWithoutSomeoneToInteract(environment);
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);
            Dictionary<string, object> parameters = AutoModeParameters();
            parameters.Add("DeployMode", DeployMode.NonInteractive);

            // Act
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert
            Assert.Equal(DeployMode.NonInteractive, session.DeployMode);
            Assert.True(session.IsNonInteractive());
            Assert.False(session.IsSilent());
        }

        /// <summary>
        /// Verifies that a deployment requiring administrative rights refuses to start without them.
        /// </summary>
        /// <remarks>
        /// Asserted as an equivalence rather than for one case, so it holds whether or not the tests are being run
        /// elevated: elevated, the session is built; otherwise it refuses. The refusal is wrapped, which is how
        /// every constructor failure reaches a caller, and the reason is kept as the inner exception.
        /// </remarks>
        [Fact]
        public void DeploymentSession_RefusesToStartWithoutTheAdministrativeRightsItRequires()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            EnvironmentTable environment = powerShell.NewEnvironmentTable();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), environment);
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("RequireAdmin", new SwitchParameter(isPresent: true));

            // Act and assert
            if (environment.IsAdmin)
            {
                DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
                Assert.True(session.RequireAdmin);
                return;
            }
            ApplicationException thrown = ThrowsLeavingTheProcessExitCodeAlone<ApplicationException>(
                () => new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false));

            // Assert
            UnauthorizedAccessException reason = Assert.IsType<UnauthorizedAccessException>(thrown.InnerException);
            Assert.Contains("administrative permissions", reason.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that an install name with nothing left once sanitised, or only dots, is refused rather than naming the
        /// deferral history's parent key.
        /// </summary>
        /// <param name="installName">The install name to refuse.</param>
        [Theory]
        [InlineData("_")]
        [InlineData("???")]
        [InlineData("_ _")]
        [InlineData("..")]
        public void InstallName_IsRefusedWhenNothingUsableIsLeft(string installName)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["InstallName"] = installName;

            // Act
            ApplicationException thrown = ThrowsLeavingTheProcessExitCodeAlone<ApplicationException>(
                () => new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false));

            // Assert
            Assert.Equal("parameters", Assert.IsType<ArgumentException>(thrown.InnerException).ParamName);
        }

        /// <summary>
        /// Verifies that compatibility mode cannot be asked for without somewhere to put the variables.
        /// </summary>
        /// <remarks>
        /// Compatibility mode exists to publish the session's members as variables for deployment scripts written
        /// against version three, so being asked for it without a scope to publish into is a contradiction rather
        /// than something to do quietly.
        /// </remarks>
        [Fact]
        public void CompatibilityMode_IsRefusedWithoutASessionStateToPublishInto()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

            // Act
            ApplicationException thrown = ThrowsLeavingTheProcessExitCodeAlone<ApplicationException>(
                static () => new DeploymentSession(MinimalParameters(), noExitOnClose: true, compatibilityMode: true));

            // Assert
            InvalidOperationException reason = Assert.IsType<InvalidOperationException>(thrown.InnerException);
            Assert.Contains("SessionState is not available", reason.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that compatibility mode publishes the session's members into the caller's scope.
        /// </summary>
        /// <remarks>
        /// A version three deployment script reads <c language="powershell">$installName</c> rather than asking a session for it, so
        /// every public member is set as a variable of the same name. The variables are taken away afterwards
        /// because the scope they are published into is the fixture's, and it outlives this test.
        /// </remarks>
        [Fact]
        public void CompatibilityMode_PublishesTheSessionsMembersIntoTheCallersScope()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("DeployAppScriptSessionState", powerShell.ModuleSessionState);

            // Act
            try
            {
                DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: true);

                // Assert
                Assert.Equal(session.InstallName, powerShell.ModuleSessionState.PSVariable.GetValue(nameof(session.InstallName)));
                Assert.Equal(session.DeployMode, powerShell.ModuleSessionState.PSVariable.GetValue(nameof(session.DeployMode)));
                Assert.Equal(session.LogPath.FullName, ((DirectoryInfo?)powerShell.ModuleSessionState.PSVariable.GetValue(nameof(session.LogPath)))?.FullName);
            }
            finally
            {
                foreach (string name in PublishedMemberNames())
                {
                    powerShell.ModuleSessionState.PSVariable.Remove(name);
                }
            }
        }

        /// <summary>
        /// Verifies that an exit code is judged against the deferral codes, then reboot, then success.
        /// </summary>
        /// <param name="exitCode">The exit code the deployment finished with.</param>
        /// <param name="expected">The status it should be judged as.</param>
        [Theory]
        [InlineData(0, DeploymentStatus.Complete)]
        [InlineData(1641, DeploymentStatus.RestartRequired)]
        [InlineData(3010, DeploymentStatus.RestartRequired)]
        [InlineData(60001, DeploymentStatus.FastRetry)]
        [InlineData(60012, DeploymentStatus.FastRetry)]
        [InlineData(1, DeploymentStatus.Error)]
        public void GetDeploymentStatus_JudgesAnExitCodeAgainstTheConfiguredSets(int exitCode, DeploymentStatus expected)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Act
            session.SetExitCode(exitCode);

            // Assert
            Assert.Equal(exitCode, session.GetExitCode());
            Assert.Equal(expected, session.GetDeploymentStatus());
        }

        /// <summary>
        /// Verifies the order the sets are consulted in where an exit code belongs to more than one.
        /// </summary>
        /// <remarks>
        /// The sets are not exclusive and a caller can put the same code in two of them, so the order decides the
        /// answer. Retrying beats everything, and needing a restart beats having succeeded - which matters because
        /// a deployment judged complete would never be restarted.
        /// </remarks>
        [Fact]
        public void GetDeploymentStatus_PrefersRetryThenRestartOverSuccess()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("AppSuccessExitCodes", typicalAppSuccessExitCodes);
            parameters.Add("AppRebootExitCodes", typicalAppRebootExitCodes);
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);

            // Assert: a success code that is also the deferral code is a retry.
            session.SetExitCode(60001);
            Assert.Equal(DeploymentStatus.FastRetry, session.GetDeploymentStatus());

            // Assert: a success code that also asks for a restart asks for a restart.
            session.SetExitCode(3010);
            Assert.Equal(DeploymentStatus.RestartRequired, session.GetDeploymentStatus());
        }

        /// <summary>
        /// Verifies that an exit code is only taken when it is at least as severe as where the session already sits.
        /// </summary>
        /// <remarks>
        /// The starting codes stand for the four statuses in the order the enum declares them: 0 is complete, 3010
        /// asks for a restart, 60012 is a deferral and 1 is a failure.
        /// </remarks>
        /// <param name="startExitCode">The exit code the session is already carrying.</param>
        /// <param name="exitCode">The exit code being offered to it.</param>
        /// <param name="expected">Whether the offered code should be taken.</param>
        [Theory]
        [InlineData(0, 4001, true)]
        [InlineData(0, 4002, true)]
        [InlineData(0, 4003, true)]
        [InlineData(3010, 4001, false)]
        [InlineData(3010, 4002, true)]
        [InlineData(3010, 4003, true)]
        [InlineData(60012, 4001, false)]
        [InlineData(60012, 4002, false)]
        [InlineData(60012, 4003, true)]
        [InlineData(1, 4001, false)]
        [InlineData(1, 4002, false)]
        [InlineData(1, 4003, true)]
        public void TrySetExitCode_TakesACodeOnlyWhenItIsAtLeastAsSevereAsTheSession(int startExitCode, int exitCode, bool expected)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(startExitCode);

            // Act
            bool taken = session.TrySetExitCode(exitCode, callerSuccessExitCodes, callerRebootExitCodes);

            // Assert
            Assert.Equal(expected, taken);
            Assert.Equal(expected ? exitCode : startExitCode, session.GetExitCode());
        }

        /// <summary>
        /// Verifies that the sets a caller hands over decide what a code means, not the ones the session holds.
        /// </summary>
        [Fact]
        public void TrySetExitCode_JudgesACodeByTheGivenSetsRatherThanTheSessionsOwn()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert: a code the session calls a success is taken where the caller calls it a restart.
            session.SetExitCode(3010);
            Assert.True(session.TrySetExitCode(0, [], [0]));
            Assert.Equal(0, session.GetExitCode());

            // Assert: a code the session calls a restart is refused where the caller calls it a success.
            session.SetExitCode(3010);
            Assert.False(session.TrySetExitCode(1641, [1641], []));
            Assert.Equal(3010, session.GetExitCode());
        }

        /// <summary>
        /// Verifies that the session's own sets judge the code when the caller hands none over.
        /// </summary>
        [Fact]
        public void TrySetExitCode_FallsBackToTheSessionsOwnSetsWhenGivenNone()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("AppSuccessExitCodes", customAppSuccessExitCodes);
            parameters.Add("AppRebootExitCodes", customAppRebootExitCodes);
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(customAppRebootExitCodes[0]);

            // Assert: a code the session's own set calls a restart is taken.
            Assert.True(session.TrySetExitCode(customAppRebootExitCodes[1]));
            Assert.Equal(customAppRebootExitCodes[1], session.GetExitCode());

            // Assert: a code the session's own set calls a success is refused, since a restart is still outstanding.
            Assert.False(session.TrySetExitCode(customAppSuccessExitCodes[0]));
            Assert.Equal(customAppRebootExitCodes[1], session.GetExitCode());
        }

        /// <summary>
        /// Verifies that the session's own sets put the deferral codes above a restart and below a failure.
        /// </summary>
        /// <remarks>
        /// The offered codes are the two the session defers with: 60001 is the default and 60012 the deferral.
        /// </remarks>
        /// <param name="startExitCode">The exit code the session is already carrying.</param>
        /// <param name="exitCode">The deferral code being offered to it.</param>
        /// <param name="expected">Whether the offered code should be taken.</param>
        [Theory]
        [InlineData(0, 60001, true)]
        [InlineData(0, 60012, true)]
        [InlineData(3010, 60001, true)]
        [InlineData(3010, 60012, true)]
        [InlineData(60012, 60001, true)]
        [InlineData(1, 60001, false)]
        [InlineData(1, 60012, false)]
        public void TrySetExitCode_JudgesTheDeferralCodesAsARetryWhenGivenNoSets(int startExitCode, int exitCode, bool expected)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(startExitCode);

            // Act
            bool taken = session.TrySetExitCode(exitCode);

            // Assert
            Assert.Equal(expected, taken);
            Assert.Equal(expected ? exitCode : startExitCode, session.GetExitCode());
        }

        /// <summary>
        /// Verifies that the deferral codes mean nothing to the sets a caller hands over.
        /// </summary>
        /// <remarks>
        /// A caller's sets name what one process returned, where a deferral is the session's own affair, so the same
        /// code is a failure to the one overload and a retry to the other.
        /// </remarks>
        [Fact]
        public void TrySetExitCode_LeavesTheDeferralCodesOutOfTheGivenSets()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(1);

            // Assert: the session's own sets make a retry of it, which a failure outranks.
            Assert.False(session.TrySetExitCode(60012));
            Assert.Equal(1, session.GetExitCode());

            // Assert: sets the caller handed over make a failure of it, which nothing outranks.
            Assert.True(session.TrySetExitCode(60012, callerSuccessExitCodes, callerRebootExitCodes));
            Assert.Equal(60012, session.GetExitCode());
        }

        /// <summary>
        /// Verifies that a code in both of the given sets is judged as asking for a restart.
        /// </summary>
        /// <remarks>
        /// Nothing stops a caller putting the same code in both sets, so the order they are consulted in decides it.
        /// </remarks>
        [Fact]
        public void TrySetExitCode_JudgesACodeInBothSetsAsAskingForARestart()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(3010);

            // Act
            bool taken = session.TrySetExitCode(5000, [5000], [5000]);

            // Assert: a success would have been refused by a session already needing a restart.
            Assert.True(taken);
            Assert.Equal(5000, session.GetExitCode());
        }

        /// <summary>
        /// Verifies that a code in neither set is a failure, which empty sets make of every code.
        /// </summary>
        [Fact]
        public void TrySetExitCode_TakesAnyCodeWhenGivenEmptySets()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(1);

            // Act
            bool taken = session.TrySetExitCode(0, [], []);

            // Assert
            Assert.True(taken);
            Assert.Equal(0, session.GetExitCode());
        }

        /// <summary>
        /// Verifies that a set left null is refused by name rather than read as an empty one.
        /// </summary>
        [Fact]
        public void TrySetExitCode_RefusesASetItWasNotGiven()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(3010);

            // Act
            ArgumentNullException success = Assert.Throws<ArgumentNullException>(() => session.TrySetExitCode(0, null!, []));
            ArgumentNullException reboot = Assert.Throws<ArgumentNullException>(() => session.TrySetExitCode(0, [], null!));

            // Assert
            Assert.Equal("successExitCodes", success.ParamName);
            Assert.Equal("rebootExitCodes", reboot.ParamName);
            Assert.Equal(3010, session.GetExitCode());
        }

        /// <summary>
        /// Verifies that an image mounted twice is recorded once.
        /// </summary>
        /// <remarks>Two entries for one image would fail the dismount's duplicate check at close.</remarks>
        [Fact]
        public void AddMountedWimFile_RecordsAnImageOnce()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            string image = temp.GetPath("Image.wim");

            // Act: the second spelling differs only in case
            session.AddMountedWimFile(new FileInfo(image));
            session.AddMountedWimFile(new FileInfo(image.ToUpperInvariant()));

            // Assert
            Assert.Equal(image, Assert.Single(FieldOf<List<FileInfo>>(session, "MountedWimFiles")).FullName);
        }

        /// <summary>
        /// Verifies that a null image is refused.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void AddMountedWimFile_RefusesANullImage()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => session.AddMountedWimFile(null!));
        }

        /// <summary>
        /// Verifies that closing a session hands back its exit code and marks it closed.
        /// </summary>
        [Fact]
        public void Close_HandsBackTheExitCodeAndMarksTheSessionClosed()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(1);
            Assert.False(session.IsClosed());

            // Act
            int exitCode = session.Close(exitMessage: null);

            // Assert
            Assert.Equal(1, exitCode);
            Assert.True(session.IsClosed());
        }

        /// <summary>
        /// Verifies that pruning keeps an archive whose name extends this deployment's own.
        /// </summary>
        /// <remarks>Such an archive is another install's or another user's.</remarks>
        /// <param name="anotherUser">Whether the archive is another user's rather than another install's.</param>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Close_PrunesOnlyThisDeploymentsOwnArchives(bool anotherUser)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            ModuleConfiguration configuration = Configuration(temp);
            configuration.CompressLogs = true;
            configuration.LogMaxHistory = 1;
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters["AppName"] = UniqueAppName();
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            DirectoryInfo staging = session.LogPath;

            // Arrange: the user's suffix is what the prefix holds after the install's name
            string prefix = FieldOf<string>(session, "ArchiveNamePrefix");
            string install = $"{session.InstallName}_{session.DeploymentType}";
            string otherPrefix = anotherUser ? $"{prefix}_admin" : $"{install}_Tool_{session.DeploymentType}{prefix[install.Length..]}";
            string other = Path.Join(Directory.CreateDirectory(configuration.LogPath).FullName, $"{otherPrefix}_2020-01-01T000000.zip");
            File.WriteAllBytes(other, []);

            // Act
            try
            {
                _ = session.Close(exitMessage: null);

                // Assert: the other archive is kept beside this one's new archive
                Assert.True(File.Exists(other));
                Assert.Equal(2, Directory.GetFiles(configuration.LogPath, "*.zip").Length);
            }
            finally
            {
                Delete(staging);
            }
        }

        /// <summary>
        /// Verifies that a session cannot be closed twice.
        /// </summary>
        /// <remarks>
        /// Closing writes the deployment's outcome and takes away anything it mounted, so doing it again would
        /// report a second outcome for a deployment that already finished.
        /// </remarks>
        [Fact]
        public void Close_RefusesASessionThatIsAlreadyClosed()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            _ = session.Close(exitMessage: null);

            // Assert
            _ = Assert.Throws<ObjectDisposedException>(() => session.Close(exitMessage: null));
        }

        /// <summary>
        /// Verifies that the outcome written when closing matches how the exit code was judged.
        /// </summary>
        /// <param name="exitCode">The exit code the deployment finished with.</param>
        /// <param name="outcome">The word the log should use for it.</param>
        [Theory]
        [InlineData(0, "completed")]
        [InlineData(1, "failed")]
        [InlineData(60012, "was deferred")]
        public void Close_ReportsTheOutcomeThatMatchesTheExitCode(int exitCode, string outcome)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(exitCode);

            // Act
            _ = session.Close(exitMessage: null);

            // Assert: the closing entry's own wording, not the word alone
            Assert.Contains(
                outcome + " in [",
                string.Join(Environment.NewLine, session.GetLogBuffer().Select(static entry => entry.Message)),
                StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that the exit code named in the closing entry is the one <c language="csharp">Close</c> hands back.
        /// </summary>
        /// <remarks>
        /// The closing message used to be built before the status switch had finished with the exit code, so a
        /// deployment whose code was rewritten on the way out logged the code it arrived with and returned another.
        /// Three rewrites do that: exiting with MSI codes, a suppressed reboot pass-through, and any completion,
        /// which is zeroed whatever success code it carried. The first entry the close writes is the closing one,
        /// since nothing else in this configuration logs ahead of it.
        /// </remarks>
        /// <param name="exitCode">The exit code the deployment finished with.</param>
        /// <param name="exitWithMsiCodes">Whether the session was told to exit with MSI codes.</param>
        /// <param name="suppressRebootPassThru">Whether the session was told to suppress the reboot pass-through.</param>
        /// <param name="expected">The exit code the caller and the log should both be given.</param>
        [Theory]
        [InlineData(1641, false, false, 1641)]
        [InlineData(1641, true, false, 3010)]
        [InlineData(1641, false, true, 0)]
        [InlineData(1641, true, true, 0)]
        [InlineData(3010, false, false, 3010)]
        [InlineData(1707, false, false, 0)]
        [InlineData(1707, true, false, 0)]
        [InlineData(0, false, false, 0)]
        [InlineData(1, false, false, 1)]
        [InlineData(60012, false, false, 60012)]
        public void Close_NamesTheSameExitCodeItHandsBack(int exitCode, bool exitWithMsiCodes, bool suppressRebootPassThru, int expected)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("AppSuccessExitCodes", nonZeroAppSuccessExitCodes);
            if (exitWithMsiCodes)
            {
                parameters.Add("ExitWithMsiCodes", new SwitchParameter(isPresent: true));
            }
            if (suppressRebootPassThru)
            {
                parameters.Add("SuppressRebootPassThru", new SwitchParameter(isPresent: true));
            }
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(exitCode);
            int written = session.GetLogBuffer().Count;

            // Act
            int returned = session.Close(exitMessage: null);

            // Assert
            Assert.Equal(expected, returned);
            Assert.EndsWith($"with exit code [{returned.ToString(CultureInfo.InvariantCulture)}].", session.GetLogBuffer().Skip(written).First().Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a restart is flagged after the closing entry only when the deployment asked for one and the
        /// pass-through was left alone.
        /// </summary>
        /// <remarks>
        /// Suppressing the pass-through is what zeroes the exit code, so the flag and the zeroing have to keep
        /// agreeing with each other: a deployment told to keep quiet about a restart must not announce one.
        /// </remarks>
        /// <param name="exitCode">The exit code the deployment finished with.</param>
        /// <param name="suppressRebootPassThru">Whether the session was told to suppress the reboot pass-through.</param>
        /// <param name="expected">Whether a restart should be flagged.</param>
        [Theory]
        [InlineData(1641, false, true)]
        [InlineData(1641, true, false)]
        [InlineData(0, false, false)]
        [InlineData(1, false, false)]
        public void Close_FlagsARestartOnlyWhenTheRebootPassThruIsNotSuppressed(int exitCode, bool suppressRebootPassThru, bool expected)
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            if (suppressRebootPassThru)
            {
                parameters.Add("SuppressRebootPassThru", new SwitchParameter(isPresent: true));
            }
            DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
            session.SetExitCode(exitCode);
            int written = session.GetLogBuffer().Count;

            // Act
            _ = session.Close(exitMessage: null);

            // Assert
            Assert.Equal(expected, session.GetLogBuffer().Skip(written).Any(static entry => string.Equals(entry.Message, "A restart has been flagged as required.", StringComparison.Ordinal)));
        }

        /// <summary>
        /// Verifies that each convenience overload reaches the one that does the work with what it was given.
        /// </summary>
        /// <remarks>
        /// Six overloads standing in front of one, each supplying a different number of the arguments and leaving
        /// the rest to their defaults. A transposed argument would still compile and still write a log entry, so
        /// what is asserted is that each entry carries what its caller asked for.
        /// </remarks>
        [Fact]
        public void WriteLogEntry_OverloadsCarryTheirArgumentsThrough()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            int written = session.GetLogBuffer().Count;

            // Act
            session.WriteLogEntry("plain");
            session.WriteLogEntry("severe", LogSeverity.Error);
            session.WriteLogEntry("sourced", LogSeverity.Warning, "TheSource");
            session.WriteLogEntry(["first", "second"]);
            session.WriteLogEntry(["third"], LogSeverity.Success);
            session.WriteLogEntry("hosted", writeHost: false);

            // Assert
            LogEntry[] entries = [.. session.GetLogBuffer().Skip(written)];
            Assert.Equal(
                ["plain", "severe", "sourced", "first", "second", "third", "hosted"],
                [.. entries.Select(static entry => entry.Message)]);
            Assert.Equal(LogSeverity.Info, entries[0].Severity);
            Assert.Equal(LogSeverity.Error, entries[1].Severity);
            Assert.Equal(LogSeverity.Warning, entries[2].Severity);
            Assert.Equal("TheSource", entries[2].Source);
            Assert.Equal(LogSeverity.Success, entries[5].Severity);

            // Assert: a list is written as one entry per line rather than as one joined entry.
            Assert.Equal(LogSeverity.Info, entries[3].Severity);
            Assert.Equal(LogSeverity.Info, entries[4].Severity);
        }

        /// <summary>
        /// Verifies that entries written from several threads are all kept, rather than lost to each other.
        /// </summary>
        /// <remarks>A deployment's log thread writes what its client sends while the script writes its own entries.</remarks>
        [Fact]
        public void WriteLogEntry_KeepsEveryEntryWrittenFromSeveralThreads()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            int before = session.GetLogBuffer().Count;
            const int Writers = 8;
            const int Writes = 50;

            // Act
            _ = Parallel.For(0, Writers, new ParallelOptions { MaxDegreeOfParallelism = Writers }, writer =>
            {
                for (int write = 0; write < Writes; write++)
                {
                    _ = session.WriteLogEntry([string.Create(CultureInfo.InvariantCulture, $"writer {writer} write {write}")], debugMessage: false, hostLogStreamType: HostLogStreamType.None);
                }
            });

            // Assert
            Assert.Equal(before + (Writers * Writes), session.GetLogBuffer().Count);
        }

        /// <summary>
        /// Verifies that a source given but left blank is refused rather than written.
        /// </summary>
        /// <remarks>
        /// The source names the command a line came from and is the only attribution a reader gets, so a blank one
        /// is worse than none: it is checked only when supplied, since not supplying one lets the session work it
        /// out from the call stack.
        /// </remarks>
        [Fact]
        public void WriteLogEntry_RefusesASourceThatWasGivenButLeftBlank()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            _ = Assert.Throws<ArgumentException>(() => session.WriteLogEntry("message", LogSeverity.Info, "   "));
        }

        /// <summary>
        /// Verifies that the log buffer is handed out as a read-only copy rather than as the list behind it.
        /// </summary>
        /// <remarks>
        /// A caller who could reach the list could rewrite what the session is about to flush to disk.
        /// </remarks>
        [Fact]
        public void GetLogBuffer_IsACopyRatherThanTheListBehindIt()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

            // Assert
            IReadOnlyList<LogEntry> buffer = session.GetLogBuffer();
            Assert.NotEmpty(buffer);
            Assert.IsNotType<List<LogEntry>>(buffer);
        }

        /// <summary>
        /// Verifies that entries written after the log buffer was handed out leave it alone.
        /// </summary>
        /// <remarks>
        /// The log thread adds what a client sends while the script may be reading the buffer. A live view would fail
        /// the script's enumeration when an entry arrived part-way through it.
        /// </remarks>
        [Fact]
        public void GetLogBuffer_IsLeftAloneByLaterEntries()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);
            IReadOnlyList<LogEntry> buffer = session.GetLogBuffer();
            int before = buffer.Count;

            // Act
            session.WriteLogEntry("A later entry.", writeHost: false);

            // Assert
            Assert.Equal(before, buffer.Count);
            Assert.Equal(before + 1, session.GetLogBuffer().Count);
        }

        /// <summary>
        /// Verifies that a client's entry takes the section the session was last given.
        /// </summary>
        [Fact]
        public void WriteClientLogEntry_TakesTheSectionTheSessionWasLastGiven()
        {
            // Arrange
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false)
            {
                InstallPhase = "Pre-Install",
            };

            // Act
            session.WriteClientLogEntry("A client entry.", LogSeverity.Info, "Invoke-SomethingOnTheClient");

            // Assert
            IReadOnlyList<LogEntry> buffer = session.GetLogBuffer();
            LogEntry entry = buffer[buffer.Count - 1];
            Assert.Equal("A client entry.", entry.Message);
            Assert.Equal("Pre-Install", entry.ScriptSection);
        }

        /// <summary>
        /// Verifies that a client's entry in a v3 session takes the section the script's last entry read, rather than
        /// reading the script's variable itself.
        /// </summary>
        /// <remarks>
        /// The log thread writes a client's entries while the script runs, and the script's variables are only safe to read
        /// on the pipeline thread. A v3 script sets its phase variable directly. Its last entry is what records the phase.
        /// </remarks>
        [Fact]
        public void WriteClientLogEntry_TakesTheSectionAV3ScriptsLastEntryRead()
        {
            // Arrange: a v3 script logs under one phase, then sets another without logging
            using IDisposable scope = powerShell.Enter();
            using TempDirectory temp = new();
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());
            Dictionary<string, object> parameters = MinimalParameters();
            parameters.Add("DeployAppScriptSessionState", powerShell.ModuleSessionState);
            try
            {
                DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: true);
                powerShell.ModuleSessionState.PSVariable.Set(nameof(session.InstallPhase), "Installation");
                session.WriteLogEntry("A script entry.");
                powerShell.ModuleSessionState.PSVariable.Set(nameof(session.InstallPhase), "Post-Installation");

                // Act
                session.WriteClientLogEntry("A client entry.", LogSeverity.Info, "Invoke-SomethingOnTheClient");

                // Assert
                IReadOnlyList<LogEntry> buffer = session.GetLogBuffer();
                LogEntry entry = buffer[buffer.Count - 1];
                Assert.Equal("A client entry.", entry.Message);
                Assert.Equal("Installation", entry.ScriptSection);
            }
            finally
            {
                foreach (string name in PublishedMemberNames())
                {
                    powerShell.ModuleSessionState.PSVariable.Remove(name);
                }
            }
        }

        /// <summary>
        /// The parameters for a session that has not been told which mode to run in.
        /// </summary>
        /// <returns>A fresh dictionary a test can add to.</returns>
        private static Dictionary<string, object> AutoModeParameters()
        {
            return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                { "AppName", "TestApp" },
                { "AppVersion", "1.0.0" },
            };
        }

        /// <summary>
        /// The names compatibility mode publishes as variables.
        /// </summary>
        /// <returns>Every public property and field name of a session.</returns>
        private static IEnumerable<string> PublishedMemberNames()
        {
            return typeof(DeploymentSession).GetProperties().Select(static property => property.Name)
                .Concat(typeof(DeploymentSession).GetFields().Select(static field => field.Name));
        }

        /// <summary>
        /// Asserts that building a session throws, without letting the failure follow the test process out.
        /// </summary>
        /// <remarks>
        /// A constructor that fails closes the half-built session and puts its exit code on
        /// <see cref="Environment.ExitCode"/>. That is right for a deployment, whose process exists to carry the
        /// result, and wrong for a test host, which would then report a failure of its own after every test passed.
        /// </remarks>
        /// <typeparam name="T">The exception expected.</typeparam>
        /// <param name="construct">The construction to attempt.</param>
        /// <returns>The exception thrown.</returns>
        private static T ThrowsLeavingTheProcessExitCodeAlone<T>(Func<object> construct) where T : Exception
        {
            int processExitCode = Environment.ExitCode;
            try
            {
                return Assert.Throws<T>(construct);
            }
            finally
            {
                Environment.ExitCode = processExitCode;
            }
        }

        /// <summary>
        /// Removes a directory, tolerating one the code under test still holds open.
        /// </summary>
        /// <param name="directory">The directory to remove.</param>
        private static void Delete(DirectoryInfo directory)
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch (Exception ex) when (ex.Message is not null)
            {
                // Tidiness is not worth turning a passing test into a failing one.
            }
        }

        /// <summary>
        /// Skips a test needing a session someone could interact with.
        /// </summary>
        /// <remarks>Without one, a session resolves away from interactive or refuses to open.</remarks>
        /// <param name="environment">The environment the session will read.</param>
        private static void SkipWithoutSomeoneToInteract(EnvironmentTable environment)
        {
            Assert.SkipWhen(environment.SessionZero || (environment.RunAsActiveUser is null && !environment.IsProcessUserInteractive), "Requires a session someone could interact with.");
        }

        /// <summary>
        /// An application name no other test will produce, for the cases that write outside the scratch directory.
        /// </summary>
        /// <returns>The name.</returns>
        private static string UniqueAppName()
        {
            return $"TestApp{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
        }

        /// <summary>
        /// What a log left behind by an earlier run is taken to contain.
        /// </summary>
        private const string PreviousContent = "a previous deployment wrote this";

        /// <summary>
        /// Counts how many times a piece of text appears in another.
        /// </summary>
        /// <param name="text">The text to search.</param>
        /// <param name="value">The piece to count.</param>
        /// <returns>The number of times it appears.</returns>
        private static int CountOccurrences(string text, string value)
        {
            return (text.Length - text.Replace(value, string.Empty, StringComparison.Ordinal).Length) / value.Length;
        }

        /// <summary>
        /// The parameters every session needs, which name the application and keep it out of the interactive path.
        /// </summary>
        /// <returns>A fresh dictionary a test can add to.</returns>
        private static Dictionary<string, object> MinimalParameters()
        {
            return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                { "AppName", "TestApp" },
                { "AppVersion", "1.0.0" },
                { "DeployMode", DeployMode.Silent },
            };
        }

        /// <summary>
        /// A configuration writing to a scratch directory and reading deferral history from a key that does not
        /// exist.
        /// </summary>
        /// <param name="temp">The scratch directory to log into.</param>
        /// <param name="registry">A scratch key for the tests that record a deferral, or nothing to point
        /// deferral history at a key that does not exist.</param>
        /// <returns>The configuration.</returns>
        private static ModuleConfiguration Configuration(TempDirectory temp, TempRegistryKey? registry = null)
        {
            return new ModuleConfiguration
            {
                LogPath = temp.GetPath("Logs"),
                RegPath = registry?.Path ?? @"HKCU:\SOFTWARE\PSAppDeployToolkit.Tests",
            };
        }

        /// <summary>
        /// Reads the settings a session is carrying.
        /// </summary>
        /// <remarks>
        /// Nine of the thirteen flags the constructor sets have no public surface at all, and the four that do
        /// only confirm themselves. Read directly so the mapping can be asserted as a mapping.
        /// </remarks>
        /// <param name="session">The session to read.</param>
        /// <returns>The session's settings.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the field is gone or holds nothing, since a
        /// silently skipped assertion would be worse than a failure.</exception>
        [SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The flags most of the constructor's switches set are private with no public surface, so reading the field is the only way to assert the mapping rather than its distant consequences.")]
        private static DeploymentSettings SettingsOf(DeploymentSession session)
        {
            FieldInfo field = typeof(DeploymentSession).GetField("Settings", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("DeploymentSession no longer carries a Settings field for the tests to read.");
            return (DeploymentSettings)(field.GetValue(session)
                ?? throw new InvalidOperationException("DeploymentSession's Settings field held nothing."));
        }

        /// <summary>
        /// Reads one of the settings a session took from the configuration.
        /// </summary>
        /// <remarks>
        /// None of them has a public surface, so the field is the only place the mapping can be asserted as a
        /// mapping rather than as its distant consequences.
        /// </remarks>
        /// <typeparam name="T">The type the field holds.</typeparam>
        /// <param name="session">The session to read.</param>
        /// <param name="name">The field to read.</param>
        /// <returns>What the field holds.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the field is gone or holds nothing, since a
        /// silently skipped assertion would be worse than a failure.</exception>
        [SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The settings a session takes from the configuration are private with no public surface, so reading the field is the only way to assert the mapping.")]
        private static T FieldOf<T>(DeploymentSession session, string name)
        {
            FieldInfo field = typeof(DeploymentSession).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"DeploymentSession no longer carries a {name} field for the tests to read.");
            return (T)(field.GetValue(session) ?? throw new InvalidOperationException($"DeploymentSession's {name} field held nothing."));
        }

        /// <summary>
        /// Opens a session against the given configuration and hands back what it wrote to its log.
        /// </summary>
        /// <param name="configuration">The configuration to open the session against.</param>
        /// <returns>The session's log entries.</returns>
        private IReadOnlyList<LogEntry> LogBufferOf(ModuleConfiguration configuration)
        {
            using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
            return new DeploymentSession(MinimalParameters(), noExitOnClose: true, compatibilityMode: false).GetLogBuffer();
        }

        /// <summary>
        /// Every switch the constructor reads, against the flag it is meant to set.
        /// </summary>
        /// <remarks>
        /// <c language="csharp">RequireAdmin</c> is absent because setting it decides whether the constructor throws, which is its
        /// own test rather than part of the mapping.
        /// </remarks>
        private static readonly IReadOnlyDictionary<string, DeploymentSettings> SwitchedSettings = new Dictionary<string, DeploymentSettings>(StringComparer.Ordinal)
        {
            { "SuppressRebootPassThru", DeploymentSettings.SuppressRebootPassThru },
            { "TerminalServerMode", DeploymentSettings.TerminalServerMode },
            { "DisableLogging", DeploymentSettings.DisableLogging },
            { "DisableDefaultMsiProcessList", DeploymentSettings.DisableDefaultMsiProcessList },
            { "ForceMsiDetection", DeploymentSettings.ForceMsiDetection },
            { "ForceWimDetection", DeploymentSettings.ForceWimDetection },
            { "NoSessionDetection", DeploymentSettings.NoSessionDetection },
            { "NoOobeDetection", DeploymentSettings.NoOobeDetection },
            { "NoProcessDetection", DeploymentSettings.NoProcessDetection },
            { "ProcessInteractivityDetection", DeploymentSettings.ProcessInteractivityDetection },
            { "ExitWithMsiCodes", DeploymentSettings.ExitWithMsiCodes },
            { "AllowWowProcess", DeploymentSettings.AllowWowProcess },
        };

        /// <summary>
        /// The exit codes a typical application uses to signal success and deferral, for the tests that need them.
        /// </summary>
        private static readonly int[] typicalAppSuccessExitCodes = [60001, 3010];

        /// <summary>
        /// The exit codes a typical application uses to signal that it needs a reboot, for the tests that need them.
        /// </summary>
        private static readonly int[] typicalAppRebootExitCodes = [3010];

        /// <summary>
        /// Success exit codes including one that is not zero, for the tests that need a completion the session has
        /// to zero on its way out.
        /// </summary>
        private static readonly int[] nonZeroAppSuccessExitCodes = [0, 1707];

        /// <summary>
        /// The exit codes a custom application uses to signal success and deferral, for the tests that need them.
        /// </summary>
        private static readonly int[] customAppSuccessExitCodes = [8001, 8002];

        /// <summary>
        /// The exit codes a custom application uses to signal that it needs a reboot, for the tests that need them.
        /// </summary>
        private static readonly int[] customAppRebootExitCodes = [7001, 7002];

        /// <summary>
        /// The exit codes a caller offering one treats as success, which the session holds in neither of its sets.
        /// </summary>
        private static readonly int[] callerSuccessExitCodes = [4001];

        /// <summary>
        /// The exit codes a caller offering one treats as needing a reboot, which the session holds in neither of its
        /// sets.
        /// </summary>
        private static readonly int[] callerRebootExitCodes = [4002];

        /// <summary>
        /// Tests run with this process's local zone moved to one that keeps daylight saving.
        /// </summary>
        /// <remarks>Only such a zone, while it keeps daylight saving, tells the offset now from the zone's base offset. These
        /// are nested to keep them in this file, and in a collection of their own because every other test would see the
        /// zone move.</remarks>
        /// <param name="powerShell">The hosted engine, shared across the collection.</param>
        [Collection(LocalTimeZoneCollection.Name)]
        public sealed class InAZoneKeepingDaylightSaving(PowerShellFixture powerShell)
        {
            /// <summary>
            /// Verifies that the session's time zone bias is the local offset when it began, daylight saving included.
            /// </summary>
            [Fact]
            public void CurrentTimeZoneBias_IsTheLocalOffsetWhenTheSessionBegan()
            {
                // Arrange: a zone keeping daylight saving for a season around this month
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.DaylightAroundNow());
                using IDisposable scope = powerShell.Enter();
                using TempDirectory temp = new();
                using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(Configuration(temp), powerShell.NewEnvironmentTable());

                // Act
                DeploymentSession session = new(MinimalParameters(), noExitOnClose: true, compatibilityMode: false);

                // Assert
                Assert.Equal(new TimeSpan(3, 17, 0), session.CurrentTimeZoneBias);
            }

            /// <summary>
            /// Verifies that a hierarchy prunes the older of two versions made in an hour that repeats.
            /// </summary>
            /// <remarks>The newer one has the earlier local creation time.</remarks>
            [Fact]
            public void LogPath_PrunesTheOlderOfTwoVersionsMadeInAnHourThatRepeats()
            {
                // Arrange
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.NorthernDaylight);
                using IDisposable scope = powerShell.Enter();
                using TempDirectory temp = new();
                ModuleConfiguration configuration = Configuration(temp);
                configuration.LogToHierarchy = true;
                configuration.LogMaxHierarchy = 1;
                using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());

                // Arrange: 02:50 in daylight time, then 02:10 in standard time twenty minutes later
                string appDirectory = Path.Join(configuration.LogPath, "Contoso", "TestApp");
                Directory.CreateDirectory(Path.Join(appDirectory, "2.0.0")).CreationTimeUtc = new(2020, 9, 30, 15, 50, 0, DateTimeKind.Utc);
                Directory.CreateDirectory(Path.Join(appDirectory, "1.0.0")).CreationTimeUtc = new(2020, 9, 30, 16, 10, 0, DateTimeKind.Utc);

                // Last-write times run the other way round.
                Directory.SetLastWriteTimeUtc(Path.Join(appDirectory, "2.0.0"), new(2020, 9, 30, 16, 10, 0, DateTimeKind.Utc));
                Directory.SetLastWriteTimeUtc(Path.Join(appDirectory, "1.0.0"), new(2020, 9, 30, 15, 50, 0, DateTimeKind.Utc));
                Dictionary<string, object> parameters = MinimalParameters();
                parameters["AppVersion"] = "3.0.0";
                parameters.Add("AppVendor", "Contoso");

                // Act
                _ = new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false);

                // Assert: the newer one is kept beside the current one
                string[] remaining = [.. new DirectoryInfo(appDirectory).GetDirectories().Select(static directory => directory.Name)];
                Assert.Equal(2, remaining.Length);
                Assert.Contains("3.0.0", remaining, StringComparer.Ordinal);
                Assert.Contains("1.0.0", remaining, StringComparer.Ordinal);
            }

            /// <summary>
            /// Verifies that archiving a log prunes the older of two archives written in an hour that repeats.
            /// </summary>
            /// <remarks>The newer one's earlier local time sorts its name first.</remarks>
            [Fact]
            public void LogFile_ArchivingPrunesTheOlderOfTwoArchivesWrittenInAnHourThatRepeats()
            {
                // Arrange
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.NorthernDaylight);
                using IDisposable scope = powerShell.Enter();
                using TempDirectory temp = new();
                ModuleConfiguration configuration = Configuration(temp);
                configuration.LogAppend = false;
                configuration.LogMaxHistory = 2;
                using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
                string logDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
                File.WriteAllText(Path.Join(logDirectory, "rotate.log"), PreviousContent);

                // Arrange: 02:50 in daylight time, then 02:10 in standard time twenty minutes later
                const string Older = "rotate_2026-01-02T000000.log";
                const string Newer = "rotate_2026-01-01T000000.log";
                File.WriteAllText(Path.Join(logDirectory, Older), Older);
                File.SetLastWriteTimeUtc(Path.Join(logDirectory, Older), new(2020, 9, 30, 15, 50, 0, DateTimeKind.Utc));
                File.WriteAllText(Path.Join(logDirectory, Newer), Newer);
                File.SetLastWriteTimeUtc(Path.Join(logDirectory, Newer), new(2020, 9, 30, 16, 10, 0, DateTimeKind.Utc));

                // Creation times run the other way round.
                File.SetCreationTimeUtc(Path.Join(logDirectory, Older), new(2020, 9, 30, 16, 10, 0, DateTimeKind.Utc));
                File.SetCreationTimeUtc(Path.Join(logDirectory, Newer), new(2020, 9, 30, 15, 50, 0, DateTimeKind.Utc));
                Dictionary<string, object> parameters = MinimalParameters();
                parameters.Add("LogName", "rotate.log");

                // Act
                _ = new DeploymentSession(parameters, noExitOnClose: true, compatibilityMode: false);

                // Assert: the newer one is kept beside the one just made
                string[] archives = [.. Directory.GetFiles(logDirectory, "rotate_*.log").Select(static path => new FileInfo(path).Name)];
                Assert.Equal(2, archives.Length);
                Assert.Contains(Newer, archives, StringComparer.Ordinal);
                Assert.DoesNotContain(Older, archives, StringComparer.Ordinal);
            }

            /// <summary>
            /// Verifies that archiving the logs prunes the older of two archives written in an hour that repeats.
            /// </summary>
            /// <remarks>The newer one's earlier local time sorts its name first.</remarks>
            [Fact]
            public void Close_ArchivingTheLogsPrunesTheOlderOfTwoArchivesWrittenInAnHourThatRepeats()
            {
                // Arrange
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.NorthernDaylight);
                using IDisposable scope = powerShell.Enter();
                using TempDirectory temp = new();
                ModuleConfiguration configuration = Configuration(temp);
                configuration.CompressLogs = true;
                configuration.LogMaxHistory = 2;
                using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
                Dictionary<string, object> parameters = MinimalParameters();
                parameters["AppName"] = UniqueAppName();
                DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
                DirectoryInfo staging = session.LogPath;

                // Arrange: 02:50 in daylight time, then 02:10 in standard time twenty minutes later
                string archiveDirectory = Directory.CreateDirectory(configuration.LogPath).FullName;
                string prefix = FieldOf<string>(session, "ArchiveNamePrefix");
                string older = $"{prefix}_2020-01-02T000000.zip";
                string newer = $"{prefix}_2020-01-01T000000.zip";
                File.WriteAllText(Path.Join(archiveDirectory, older), older);
                File.SetLastWriteTimeUtc(Path.Join(archiveDirectory, older), new(2020, 9, 30, 15, 50, 0, DateTimeKind.Utc));
                File.WriteAllText(Path.Join(archiveDirectory, newer), newer);
                File.SetLastWriteTimeUtc(Path.Join(archiveDirectory, newer), new(2020, 9, 30, 16, 10, 0, DateTimeKind.Utc));

                // Creation times run the other way round.
                File.SetCreationTimeUtc(Path.Join(archiveDirectory, older), new(2020, 9, 30, 16, 10, 0, DateTimeKind.Utc));
                File.SetCreationTimeUtc(Path.Join(archiveDirectory, newer), new(2020, 9, 30, 15, 50, 0, DateTimeKind.Utc));

                // Act
                try
                {
                    _ = session.Close(exitMessage: null);

                    // Assert: the newer one is kept beside the one just made
                    string[] archives = [.. new DirectoryInfo(archiveDirectory).GetFiles("*.zip").Select(static file => file.Name)];
                    Assert.Equal(2, archives.Length);
                    Assert.Contains(newer, archives, StringComparer.Ordinal);
                    Assert.DoesNotContain(older, archives, StringComparer.Ordinal);
                }
                finally
                {
                    Delete(staging);
                }
            }
        }

        /// <summary>
        /// Tests run with this process's local zone moved to an offset no machine keeps.
        /// </summary>
        /// <remarks>A local time made in that zone disagrees with this machine's clock. They're in a collection of their own
        /// because every other test would see the zone move.</remarks>
        /// <param name="powerShell">The hosted engine, shared across the collection.</param>
        [Collection(LocalTimeZoneCollection.Name)]
        public sealed class InAZoneNoMachineKeeps(PowerShellFixture powerShell)
        {
            /// <summary>
            /// Verifies that the closing entry converts the deployment's local start to universal time rather than measuring
            /// it against the clock.
            /// </summary>
            /// <remarks><see cref="DateTime.Now"/> keeps to the machine's own zone, so a measurement taken with it would be
            /// minutes or hours out.</remarks>
            /// <exception cref="InvalidOperationException">Thrown if the session no longer keeps its start time in a backing field.</exception>
            [SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The start time is read-only, and setting its field is the one way to give it a time from the moved zone.")]
            [Fact]
            public void Close_ConvertsTheDeploymentsLocalStartToUniversalTime()
            {
                // Arrange: a session that began five seconds ago, as a local time in the moved zone
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Offbeat);
                using IDisposable scope = powerShell.Enter();
                using TempDirectory temp = new();
                ModuleConfiguration configuration = Configuration(temp);
                using ModuleDatabaseScope database = powerShell.SeatModuleDatabase(configuration, powerShell.NewEnvironmentTable());
                Dictionary<string, object> parameters = MinimalParameters();
                parameters.Add("LogName", "duration.log");
                DeploymentSession session = new(parameters, noExitOnClose: true, compatibilityMode: false);
                FieldInfo started = typeof(DeploymentSession).GetField("<CurrentDateTime>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new InvalidOperationException("DeploymentSession no longer keeps its start time in a backing field.");
                started.SetValue(session, TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow.AddSeconds(-5), TimeZoneInfo.Local));

                // Act
                _ = session.Close(exitMessage: null);

                // Assert: the seconds between the brackets of the closing entry
                const string Before = "completed in [";
                string log = File.ReadAllText(Path.Join(configuration.LogPath, "duration.log"));
                int start = log.IndexOf(Before, StringComparison.Ordinal);
                Assert.True(start >= 0, log);
                start += Before.Length;
                double seconds = double.Parse(log[start..log.IndexOf(']', start)], CultureInfo.InvariantCulture);
                Assert.InRange(seconds, 4, 30);
            }
        }
    }
}
