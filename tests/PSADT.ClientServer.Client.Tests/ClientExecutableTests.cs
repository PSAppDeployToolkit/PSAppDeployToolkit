using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using PSADT.ClientServer.Client.Tests.TestHelpers;
using PSADT.Foundation;
using PSADT.ProcessManagement;
using PSADT.UserInterface;
using PSADT.Utilities;
using PSADT.WindowsRuntime.UI.Notifications;
using PSADT.WindowsRuntime.UI.Shell;
using PSAppDeployToolkit.Foundation;
using Xunit;

namespace PSADT.ClientServer.Client.Tests
{
    /// <summary>
    /// Tests for <c language="csharp">ClientExecutable</c>, the client's single type.
    /// </summary>
    /// <remarks>
    /// Split by how a member has to be reached rather than by what it does. Everything except one
    /// method is private on a static class, so the helpers are called through reflection; the entry
    /// point and the standalone dispatch are reached by running the executable, because <c language="csharp">Main</c>
    /// answers an empty argument list with a modal dialog and answers a failure in a launcher with
    /// <c language="csharp">Environment.FailFast</c>.
    /// <para>
    /// Little here changes machine state. Where a switch would, only the guards that reject bad
    /// arguments before it acts are exercised, which for <c language="text">/SilentRestart</c> means the options are
    /// never given content that reads. Closing applications is an exception: it is reached through a client spoken
    /// to as the server would, on a desktop of its own, and only ever pointed at processes started for it. The help test
    /// is another: showing the help ends the user's StartMenuExperienceHost for Windows to restart.
    /// </para>
    /// <para>
    /// The four tests that read a block's arguments are the others. Elevated, they write the arguments under the
    /// machine's volatile client/server key, making its stable parent key if it isn't there, and take the arguments
    /// away again. <c language="csharp">Client_ReportsAShellExecuteLaunchNowhereWhenGivenNoName</c> also clears the user's
    /// success flag under the name every operation once shared.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "RCS1046:Add suffix 'Async' to asynchronous method name", Justification = "Test names describe the scenario under test; the async suffix would obscure them.")]
    public sealed class ClientExecutableTests
    {
        /// <summary>
        /// The type under test. <c language="csharp">InternalsVisibleTo</c> makes it nameable; reflection reaches its
        /// members from there.
        /// </summary>
        private static readonly Type Subject = typeof(ClientExecutable);

        /// <summary>
        /// The reason a test is skipped when a block in place on this machine holds the arguments it would write or need gone.
        /// </summary>
        private const string BlockInPlace = "A block is in place on this machine, so its arguments are left alone.";

        /// <summary>
        /// The lock runs going at once take over a block's arguments, as the Pester tests name it.
        /// </summary>
        private const string BlockArgumentsLock = @"Global\PSADT.Tests.BlockArguments";

        /// <summary>
        /// The lock runs going at once take over the operation reports, as the Pester tests name it.
        /// </summary>
        private const string OperationReportsLock = @"Global\PSADT.Tests.OperationReports";

        /// <summary>
        /// The reason a test is skipped when the client executables are not beside the assembly.
        /// </summary>
        private const string ClientRequired = "Requires the client executables alongside the test assembly.";

        /// <summary>
        /// The reason a test is skipped when it can't write the machine's client/server key.
        /// </summary>
        private const string ElevationRequired = "Writing the machine's client/server key needs elevation.";

        /// <summary>
        /// The exit code <c language="csharp">FailFast</c> ends a process with, which is <c language="text">COR_E_FAILFAST</c>.
        /// </summary>
        private const int FailFastExitCode = unchecked((int)0x80131623);

        /// <summary>
        /// The launcher an unsigned build can run, as the other asks for interface access.
        /// </summary>
        private const string LauncherName = "PSADT.ClientServer.Client.Launcher.Compatible.exe";

        #region ArgvToDictionaryAsync

        /// <summary>
        /// Confirms each switch takes the argument after it as its value.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_PairsEachSwitchWithTheValueThatFollowsIt()
        {
            ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["-Alpha", "one", "-Beta", "two"]).ConfigureAwait(true);
            Assert.Equal(2, arguments.Count);
            Assert.Equal("one", arguments["Alpha"]);
            Assert.Equal("two", arguments["Beta"]);
        }

        /// <summary>
        /// Confirms keys are matched without regard to case.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_MatchesKeysWithoutRegardToCase()
        {
            Assert.Equal("value", (await ArgvToDictionaryAsync(["-Options", "value"]).ConfigureAwait(true))["oPtIoNs"]);
        }

        /// <summary>
        /// Confirms an operation switch is passed over rather than treated as a key.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_IgnoresArgumentsThatAreNotSwitches()
        {
            ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["/GetLastInputTime", "-Alpha", "one"]).ConfigureAwait(true);
            Assert.Equal("one", Assert.Single(arguments).Value);
        }

        /// <summary>
        /// Confirms surrounding whitespace is trimmed from both halves of a pair.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_TrimsSurroundingWhitespaceFromBothHalves()
        {
            Assert.Equal("one", (await ArgvToDictionaryAsync(["-Alpha ", " one "]).ConfigureAwait(true))["Alpha"]);
        }

        /// <summary>
        /// Confirms an empty argument list parses to an empty dictionary rather than failing.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_ReturnsNothingForAnEmptyArgumentList()
        {
            Assert.Empty(await ArgvToDictionaryAsync([]).ConfigureAwait(true));
        }

        /// <summary>
        /// Confirms a trailing switch with nothing after it is refused.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public Task ArgvToDictionaryAsync_RefusesASwitchWithNoValueAfterIt()
        {
            return AssertRefusedAsync(ClientExitCode.InvalidArguments, static () => ArgvToDictionaryAsync(["-Alpha"]));
        }

        /// <summary>
        /// Confirms a value that is blank or reads as another switch is refused.
        /// </summary>
        /// <param name="value">The value to offer.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("-Beta")]
        [InlineData("/GetLastInputTime")]
        [InlineData("   ")]
        public Task ArgvToDictionaryAsync_RefusesAValueThatIsBlankOrAnotherSwitch(string value)
        {
            return AssertRefusedAsync(ClientExitCode.InvalidArguments, () => ArgvToDictionaryAsync(["-Alpha", value]));
        }

        /// <summary>
        /// Confirms the same switch given twice is refused, rather than throwing something the caller
        /// cannot map to an exit code.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public Task ArgvToDictionaryAsync_RefusesTheSameSwitchTwice()
        {
            return AssertRefusedAsync(ClientExitCode.InvalidArguments, static () => ArgvToDictionaryAsync(["-Alpha", "one", "-Alpha", "two"]));
        }

        /// <summary>
        /// Confirms a bare hyphen, which names no argument, is refused.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public Task ArgvToDictionaryAsync_RefusesASwitchWithNoName()
        {
            return AssertRefusedAsync(ClientExitCode.InvalidArguments, static () => ArgvToDictionaryAsync(["-", "one"]));
        }

        /// <summary>
        /// Confirms an application block's arguments are read from the machine's volatile client/server key when the client
        /// is told it is a block's dialog, in place of the switches alongside.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ElevationRequired, SkipUnless = nameof(TestEnvironment.IsElevated), SkipType = typeof(TestEnvironment))]
        public async Task ArgvToDictionaryAsync_ReadsABlocksArgumentsWhenToldItIsABlock()
        {
            using CrossRunLock blockArguments = WriteBlockArguments(SerializedDictionary());
            try
            {
                ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["-Alpha", "one", "-BlockExecution", "True"]).ConfigureAwait(true);
                Assert.Equal("PATH", Assert.Single(arguments).Value);
            }
            finally
            {
                RemoveBlockArguments();
            }
        }

        /// <summary>
        /// Confirms a block's arguments are left unread when the client is told it isn't a block's dialog, so its arguments
        /// come from the command line.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_LeavesABlocksArgumentsUnreadWhenToldItIsNoBlock()
        {
            ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["-Alpha", "one", "-BlockExecution", "False"]).ConfigureAwait(true);
            Assert.Equal("one", arguments["Alpha"]);
        }

        /// <summary>
        /// Confirms being told whether this is a block's dialog with neither true nor false is refused.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public Task ArgvToDictionaryAsync_RefusesBeingToldWhetherItIsABlockWithNeitherTrueNorFalse()
        {
            return AssertRefusedAsync(ClientExitCode.InvalidArguments, static () => ArgvToDictionaryAsync(["-BlockExecution", "Yes"]));
        }

        /// <summary>
        /// Confirms a block's dialog is refused when the block's arguments are not in the machine's key.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_RefusesABlockWhoseArgumentsAreNotThere()
        {
            using CrossRunLock blockArguments = TakeBlockArguments();
            await AssertRefusedAsync(ClientExitCode.InvalidArguments, static () => ArgvToDictionaryAsync(["-BlockExecution", "True"])).ConfigureAwait(true);
        }

        /// <summary>
        /// Confirms a block's arguments that are not serialized content are refused.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ElevationRequired, SkipUnless = nameof(TestEnvironment.IsElevated), SkipType = typeof(TestEnvironment))]
        public async Task ArgvToDictionaryAsync_RefusesABlocksArgumentsThatAreNotSerializedContent()
        {
            using CrossRunLock blockArguments = WriteBlockArguments("not serialized content");
            try
            {
                await AssertRefusedAsync(ClientExitCode.InvalidOptions, static () => ArgvToDictionaryAsync(["-BlockExecution", "True"])).ConfigureAwait(true);
            }
            finally
            {
                RemoveBlockArguments();
            }
        }

        /// <summary>
        /// Confirms ArgV and ArgumentsDictionary no longer name arguments to read, and are kept as switches like any other.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_ReadsNothingAnArgVOrArgumentsDictionaryNames()
        {
            ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["-ArgV", "not serialized content", "-ArgumentsDictionary", "not serialized content"]).ConfigureAwait(true);
            Assert.Equal(2, arguments.Count);
        }

        /// <summary>
        /// Confirms an arguments dictionary is read from standard input when the client is told to read it there, in place
        /// of the switches alongside.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_ReadsAnArgumentsDictionaryFromStandardInputWhenToldTo()
        {
            using StringReader standardInput = new(SerializedDictionary());
            ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["-Alpha", "one", "-ArgumentsFromStandardInput", "True"], standardInput).ConfigureAwait(true);
            Assert.Equal("PATH", Assert.Single(arguments).Value);
        }

        /// <summary>
        /// Confirms standard input is left unread when the client is told its arguments aren't there, so they come from the
        /// command line.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_LeavesStandardInputUnreadWhenToldNotToReadIt()
        {
            string serialized = SerializedDictionary();
            using StringReader standardInput = new(serialized);
            ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["-Alpha", "one", "-ArgumentsFromStandardInput", "False"], standardInput).ConfigureAwait(true);
            Assert.Equal("one", arguments["Alpha"]);
            Assert.Equal(serialized, await standardInput.ReadToEndAsync(TestContext.Current.CancellationToken).ConfigureAwait(true));
        }

        /// <summary>
        /// Confirms being told whether to read standard input with neither true nor false is refused.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_RefusesBeingToldWhetherToReadStandardInputWithNeitherTrueNorFalse()
        {
            using StringReader standardInput = new(SerializedDictionary());
            await AssertRefusedAsync(ClientExitCode.InvalidArguments, () => ArgvToDictionaryAsync(["-ArgumentsFromStandardInput", "Yes"], standardInput)).ConfigureAwait(true);
        }

        /// <summary>
        /// Confirms standard input holding anything but serialized content is refused, nothing at all included.
        /// </summary>
        /// <param name="content">What standard input holds.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("not serialized content")]
        [InlineData("")]
        public async Task ArgvToDictionaryAsync_RefusesStandardInputThatIsNotSerializedContent(string content)
        {
            using StringReader standardInput = new(content);
            await AssertRefusedAsync(ClientExitCode.InvalidOptions, () => ArgvToDictionaryAsync(["-ArgumentsFromStandardInput", "True"], standardInput)).ConfigureAwait(true);
        }

        /// <summary>
        /// Confirms the arguments on standard input are read rather than a block's, when the client is told to read both.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ArgvToDictionaryAsync_ReadsStandardInputRatherThanABlocksArguments()
        {
            Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase) { ["Variable"] = "TEMP" };
            using StringReader standardInput = new(DataSerialization.SerializeToString(new ReadOnlyDictionary<string, string>(values)));
            ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(["-BlockExecution", "True", "-ArgumentsFromStandardInput", "True"], standardInput).ConfigureAwait(true);
            Assert.Equal("TEMP", Assert.Single(arguments).Value);
        }

        #endregion ArgvToDictionaryAsync

        #region GetOwnArguments

        /// <summary>
        /// Confirms a block's own arguments are the client's when they come first and a command follows, so that command's
        /// arguments are never read as the client's.
        /// </summary>
        [Fact]
        public void GetOwnArguments_TakesABlocksOwnArgumentsAheadOfItsCommand()
        {
            Assert.Equal(["/ShowModalDialog", "-BlockExecution", "True"], GetOwnArguments(["/ShowModalDialog", "-BlockExecution", "True", "cmd", "-BlockExecution", "False"]));
        }

        /// <summary>
        /// Confirms every argument is the client's when a block didn't start it, or the block intercepted nothing.
        /// </summary>
        /// <param name="argv">The arguments the client was given.</param>
        [Theory]
        [InlineData("/ShowModalDialog", "-BlockExecution", "True")]
        [InlineData("/ShowModalDialog", "-BlockExecution", "False", "cmd")]
        [InlineData("/ShowModalDialog", "-ArgumentsFromStandardInput", "True", "cmd")]
        [InlineData("/GetLastInputTime")]
        public void GetOwnArguments_TakesEveryArgumentOtherwise(params string[] argv)
        {
            Assert.Equal(argv, GetOwnArguments(argv));
        }

        #endregion GetOwnArguments

        #region GetInterceptedCommandLine

        /// <summary>
        /// Confirms the command a block intercepted is everything after its own arguments and the one space Windows puts
        /// before it, exactly as its creator gave it.
        /// </summary>
        /// <param name="commandLine">The client's command line.</param>
        /// <param name="expected">The intercepted command line.</param>
        [Theory]
        [InlineData(@"""C:\PSADT\Launcher.exe"" /ShowModalDialog -BlockExecution True ping  -n 1 ""a  b"" ", @"ping  -n 1 ""a  b"" ")]
        [InlineData(@"""C:\PSADT\Launcher.exe"" /ShowModalDialog -BlockExecution True   notepad", "  notepad")]
        [InlineData(@"C:\PSADT\Launcher.exe /ShowModalDialog -BlockExecution True ""C:\Program Files\App\app.exe"" -x", @"""C:\Program Files\App\app.exe"" -x")]
        public void GetInterceptedCommandLine_TakesTheRestAsItsCreatorGaveIt(string commandLine, string expected)
        {
            Assert.Equal(expected, GetInterceptedCommandLine(commandLine));
        }

        /// <summary>
        /// Confirms nothing was intercepted when a block's own arguments don't follow the program, or only blanks follow them.
        /// </summary>
        /// <param name="commandLine">The client's command line.</param>
        [Theory]
        [InlineData(@"""C:\PSADT\Launcher.exe"" /ShowModalDialog -BlockExecution True")]
        [InlineData(@"""C:\PSADT\Launcher.exe"" /ShowModalDialog -BlockExecution True   ")]
        [InlineData(@"""C:\PSADT\Launcher.exe"" /ShowModalDialog -BlockExecution False notepad")]
        [InlineData(@"""C:\PSADT\Launcher.exe"" /ShowModalDialog -BlockExecution Truest notepad")]
        [InlineData(@"""C:\PSADT\Launcher.exe"" -BlockExecution True notepad")]
        [InlineData(@"""C:\PSADT\Launcher.exe /ShowModalDialog -BlockExecution True notepad")]
        public void GetInterceptedCommandLine_FindsNothingOtherwise(string commandLine)
        {
            Assert.Null(GetInterceptedCommandLine(commandLine));
        }

        #endregion GetInterceptedCommandLine

        #region GetOptionsFromArguments

        /// <summary>
        /// Confirms the options are handed back as given.
        /// </summary>
        [Fact]
        public void GetOptionsFromArguments_ReturnsWhatWasGiven()
        {
            Assert.Equal("payload", GetOptionsFromArguments("Options", "payload"));
        }

        /// <summary>
        /// Confirms absent options are reported separately from invalid ones.
        /// </summary>
        [Fact]
        public void GetOptionsFromArguments_ReportsNoOptionsWhenTheKeyIsAbsent()
        {
            AssertRefused(ClientExitCode.NoOptions, static () => GetOptionsFromArguments("Something", "else"));
        }

        /// <summary>
        /// Confirms blank options are reported as invalid rather than absent.
        /// </summary>
        [Fact]
        public void GetOptionsFromArguments_ReportsInvalidOptionsWhenTheValueIsBlank()
        {
            AssertRefused(ClientExitCode.InvalidOptions, static () => GetOptionsFromArguments("Options", "   "));
        }

        #endregion GetOptionsFromArguments

        #region Serialization wrappers

        /// <summary>
        /// Confirms a value survives the byte round trip.
        /// </summary>
        [Fact]
        public void SerializeTo_RoundTripsThroughDeserializeBytes()
        {
            using MemoryStream stream = new();
            SerializeTo(stream, "a value");
            Assert.Equal("a value", DeserializeBytes<string>(stream.ToArray(), 0));
        }

        /// <summary>
        /// Confirms the offset is honoured, which is how the command byte is skipped in the real loop.
        /// </summary>
        [Fact]
        public void DeserializeBytes_ReadsFromTheGivenOffset()
        {
            using MemoryStream prefixed = new();
            prefixed.WriteByte(0xFF);
            SerializeTo(prefixed, "a value");
            Assert.Equal("a value", DeserializeBytes<string>(prefixed.ToArray(), 1));
        }

        /// <summary>
        /// Confirms a value survives the string round trip.
        /// </summary>
        [Fact]
        public void SerializeToString_RoundTripsThroughDeserializeString()
        {
            Assert.Equal("a value", DeserializeString<string>(SerializeToString("a value")));
        }

        /// <summary>
        /// Confirms unreadable bytes are reported as invalid options.
        /// </summary>
        [Fact]
        public void DeserializeBytes_ReportsInvalidOptionsForContentItCannotRead()
        {
            AssertRefused(ClientExitCode.InvalidOptions, static () => DeserializeBytes<string>([1, 2, 3, 4], 0));
        }

        /// <summary>
        /// Confirms a request with nothing after its command byte is reported as an invalid request.
        /// </summary>
        [Fact]
        public void DeserializeBytes_ReportsInvalidRequestWhenThereIsNoPayload()
        {
            AssertRefused(ClientExitCode.InvalidRequest, static () => DeserializeBytes<string>([0xFF], 1));
        }

        /// <summary>
        /// Confirms an unreadable string is reported as invalid options.
        /// </summary>
        [Fact]
        public void DeserializeString_ReportsInvalidOptionsForContentItCannotRead()
        {
            AssertRefused(ClientExitCode.InvalidOptions, static () => DeserializeString<string>("not serialized content"));
        }

        /// <summary>
        /// Confirms the options a silent restart carries survive the hop the client reads them on.
        /// </summary>
        /// <remarks>
        /// As far as that operation can be followed here, since running it restarts the device: what the
        /// module writes with <c language="csharp">DataSerialization</c> is what the client reads back. A member the
        /// serializer was not told to carry arrives as a default, and the client restarts on that.
        /// </remarks>
        [Fact]
        public void DeserializeString_ReadsTheOptionsASilentRestartCarries()
        {
            // Arrange
            RestartOnExitOptions options = new(TimeSpan.FromMinutes(5), "a maintenance window", noForceCloseApps: true);

            // Act
            RestartOnExitOptions restored = DeserializeString<RestartOnExitOptions>(DataSerialization.SerializeToString(options));

            // Assert
            Assert.Equal(TimeSpan.FromMinutes(5), restored.Countdown);
            Assert.Equal("a maintenance window", restored.Reason);
            Assert.True(restored.NoForceCloseApps);
            Assert.Equal(options, restored);
        }

        /// <summary>
        /// Confirms a value that cannot be written is reported as an invalid result rather than invalid
        /// input, because at that point it is the client's own output that is wrong.
        /// </summary>
        [Fact]
        public void SerializeTo_ReportsInvalidResultForSomethingItCannotWrite()
        {
            using MemoryStream stream = new();
            AssertRefused(ClientExitCode.InvalidResult, () => SerializeTo(stream, "   "));
        }

        /// <summary>
        /// Confirms the string serializer reports the same failure as the byte serializer.
        /// </summary>
        [Fact]
        public void SerializeToString_ReportsInvalidResultForSomethingItCannotWrite()
        {
            AssertRefused(ClientExitCode.InvalidResult, static () => SerializeToString("   "));
        }

        #endregion Serialization wrappers

        #region Read-only queries of machine state

        /// <summary>
        /// Confirms focus mode is reported as the shell reports it, as active, inactive or unavailable.
        /// </summary>
        [Fact]
        public void GetUserFocusModeState_ReportsWhatTheShellReports()
        {
            // Arrange: the shell's answer, mapped as the client maps it
            int expected = !ShellUtilities.TryGetFocusSessionActive(out bool? active) ? -1 : active.Value ? 1 : 0;

            // Act & Assert
            Assert.Equal(expected, NonPublic.CallStatic<int>(Subject, "GetUserFocusModeState"));
        }

        /// <summary>
        /// Confirms the toast notification mode is the one the platform reports, or unavailable.
        /// </summary>
        [Fact]
        public void GetUserToastNotificationMode_ReportsWhatThePlatformReports()
        {
            // Arrange: the platform's answer, mapped as the client maps it
            int expected = !NotificationsUtilities.TryGetNotificationMode(out Windows.UI.Notifications.ToastNotificationMode? mode) ? -1 : (int)mode.Value;

            // Act & Assert
            Assert.Equal(expected, NonPublic.CallStatic<int>(Subject, "GetUserToastNotificationMode"));
        }

        #endregion Read-only queries of machine state

        #region InvokeMainErrorHandler

        /// <summary>
        /// Confirms an explicit exit code wins over the exception's own.
        /// </summary>
        [Fact]
        public void InvokeMainErrorHandler_ReturnsTheExitCodeItWasGiven()
        {
            Assert.Equal((int)ClientExitCode.InvalidDialog, InvokeMainErrorHandler(new InvalidOperationException("boom"), ClientExitCode.InvalidDialog));
        }

        /// <summary>
        /// Confirms the exception's own result code is used when none is given, which is how a client
        /// exception carries its exit code out of the process.
        /// </summary>
        [Fact]
        public void InvokeMainErrorHandler_FallsBackToTheExceptionsResultCode()
        {
            Assert.Equal((int)ClientExitCode.PromptToSaveFailure, InvokeMainErrorHandler(new ClientException("boom", ClientExitCode.PromptToSaveFailure), exitCode: null));
        }

        /// <summary>
        /// Confirms the failure reaches standard error in the form the server reads it back from.
        /// </summary>
        [Fact]
        public void InvokeMainErrorHandler_WritesTheSerializedExceptionToStandardError()
        {
            TextWriter original = Console.Error;
            using StringWriter captured = new(CultureInfo.InvariantCulture);
            try
            {
                Console.SetError(captured);
                _ = InvokeMainErrorHandler(new InvalidOperationException("boom"), ClientExitCode.Unknown);
            }
            finally
            {
                Console.SetError(original);
            }
            Assert.Equal("boom", DataSerialization.DeserializeFromString<Exception>(captured.ToString().Trim()).Message);
        }

        /// <summary>
        /// Confirms an exception the serializer refuses still reaches standard error, as a stand-in naming it.
        /// </summary>
        [Fact]
        public void InvokeMainErrorHandler_WritesAStandInForAnExceptionTheSerializerRefuses()
        {
            TextWriter original = Console.Error;
            using StringWriter captured = new(CultureInfo.InvariantCulture);
            try
            {
                Console.SetError(captured);
                _ = InvokeMainErrorHandler(new IdentityNotMappedException("boom"), ClientExitCode.Unknown);
            }
            finally
            {
                Console.SetError(original);
            }
            InvalidOperationException standIn = Assert.IsType<InvalidOperationException>(DataSerialization.DeserializeFromString<Exception>(captured.ToString().Trim()));
            Assert.StartsWith($"{typeof(IdentityNotMappedException).FullName}: boom", standIn.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms a stand-in written to a stream takes the place of anything the refused exception left there.
        /// </summary>
        [Fact]
        public void SerializeExceptionTo_WritesTheStandInStraightAfterWhatTheStreamHeld()
        {
            // Arrange: a stream already holding a marker, as a response does
            using MemoryStream stream = new();
            stream.WriteByte(42);

            // Act
            NonPublic.CallStatic(Subject, "SerializeExceptionTo", stream, new IdentityNotMappedException("boom"));

            // Assert
            byte[] written = stream.ToArray();
            Assert.Equal(42, written[0]);
            InvalidOperationException standIn = Assert.IsType<InvalidOperationException>(DataSerialization.DeserializeFromBytes<Exception>([.. written.Skip(1)]));
            Assert.StartsWith($"{typeof(IdentityNotMappedException).FullName}: boom", standIn.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms an exception whose text the writer refuses reaches a stream as a stand-in with U+FFFD in its place.
        /// </summary>
        [Fact]
        public void SerializeExceptionTo_WritesAStandInForTextTheWriterRefuses()
        {
            // Arrange
            using MemoryStream stream = new();

            // Act
            NonPublic.CallStatic(Subject, "SerializeExceptionTo", stream, new InvalidOperationException("Report \uD83D draft"));

            // Assert
            InvalidOperationException standIn = Assert.IsType<InvalidOperationException>(DataSerialization.DeserializeFromBytes<Exception>(stream.ToArray()));
            Assert.StartsWith($"{typeof(InvalidOperationException).FullName}: Report \uFFFD draft", standIn.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms an exception whose text the writer refuses reaches standard error as a stand-in with U+FFFD in its place.
        /// </summary>
        [Fact]
        public void InvokeMainErrorHandler_WritesAStandInForTextTheWriterRefuses()
        {
            TextWriter original = Console.Error;
            using StringWriter captured = new(CultureInfo.InvariantCulture);
            try
            {
                Console.SetError(captured);
                _ = InvokeMainErrorHandler(new InvalidOperationException("Report \uD83D draft"), ClientExitCode.Unknown);
            }
            finally
            {
                Console.SetError(original);
            }
            InvalidOperationException standIn = Assert.IsType<InvalidOperationException>(DataSerialization.DeserializeFromString<Exception>(captured.ToString().Trim()));
            Assert.StartsWith($"{typeof(InvalidOperationException).FullName}: Report \uFFFD draft", standIn.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms the test host is not mistaken for the launcher, as the handler would end the host at once rather than
        /// report a failure.
        /// </summary>
        [Fact]
        public void CallerIsClientServerClientLauncher_IsFalseForTheTestHost()
        {
            Assert.False(NonPublic.StaticProperty<bool>(Subject, "CallerIsClientServerClientLauncher"));
        }

        /// <summary>
        /// Confirms that without an entry assembly, as in Windows PowerShell, nothing is taken for the launcher, not even the
        /// launcher's own build.
        /// </summary>
        /// <remarks>Read in an application domain of its own, which has no entry assembly.</remarks>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public void CallerIsClientServerClientLauncher_IsFalseWithoutAnEntryAssembly()
        {
            // Arrange
            AppDomain domain = AppDomain.CreateDomain(nameof(CallerIsClientServerClientLauncher_IsFalseWithoutAnEntryAssembly), securityInfo: null, AppDomain.CurrentDomain.SetupInformation);
            try
            {
                // Act
                domain.DoCallBack(ReadLauncherCheckWithoutAnEntryAssembly);

                // Assert
                Assert.True(Assert.IsType<bool>(domain.GetData("EntryAssemblyIsNull")), "The application domain has an entry assembly.");
                Assert.False(Assert.IsType<bool>(domain.GetData("CallerIsClientServerClientLauncher")), "The launcher's build was taken for the launcher.");
            }
            finally
            {
                AppDomain.Unload(domain);
            }
        }

        #endregion InvokeMainErrorHandler

        #region Type initialisation

        /// <summary>
        /// Confirms the dialog thread's unhandled exception handler is published where the dialog
        /// manager looks for it. The handler is never invoked here: it calls <c language="csharp">FailFast</c>.
        /// </summary>
        [Fact]
        public void Init_PublishesAnUnhandledExceptionHandlerForTheDialogThread()
        {
            ClientExecutable.Init();
            _ = Assert.IsType<Action<Exception>>(AppDomain.CurrentDomain.GetData("PSADT.UserInterface.DialogManager.UnhandledExceptionHandler"));
        }

        /// <summary>
        /// Confirms the assemblies beside the client are loaded from its own directory.
        /// </summary>
        [Fact]
        public void LoadReferencedAssemblies_LoadsTheAssembliesBesideIt()
        {
            NonPublic.CallStatic(Subject, "LoadReferencedAssemblies");
            List<string> loaded = [.. AppDomain.CurrentDomain.GetAssemblies().Select(static a => a.GetName().Name)];
            Assert.Contains("PSADT", loaded, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("PSADT.ClientServer.Server", loaded, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("PSADT.UserInterface.Interfaces", loaded, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Confirms a request for an older version of a dependency is bound to the newer one beside the client, as its
        /// configuration file's redirects would bind it.
        /// </summary>
        [Fact]
        public void ResolveFromApplicationDirectory_OffersTheNewerVersionBesideTheClient()
        {
            // Arrange: the version below the one shipped, from the same signer
            string directory = Path.GetDirectoryName(Subject.Assembly.Location);
            AssemblyName shipped = AssemblyName.GetAssemblyName(Path.Join(directory, "Microsoft.Bcl.Memory.dll"));
            AssemblyName older = new(shipped.FullName) { Version = new(shipped.Version.Major - 1, 0, 0, 0) };

            // Act
            Assembly? offered = NonPublic.CallStatic<Assembly?>(Subject, "ResolveFromApplicationDirectory", directory, new ResolveEventArgs(older.FullName));

            // Assert
            Assert.NotNull(offered);
            Assert.Equal(shipped.FullName, offered.FullName);
        }

        /// <summary>
        /// Confirms nothing is offered that the redirects wouldn't offer: the shipped version itself, a later one, another
        /// signer's, or an assembly the client doesn't carry.
        /// </summary>
        /// <param name="versionOffset">How far the requested major version is from the shipped one.</param>
        /// <param name="otherSigner">Whether the request names another signer.</param>
        /// <param name="name">The assembly asked for.</param>
        [Theory]
        [InlineData(0, false, "Microsoft.Bcl.Memory")]
        [InlineData(1, false, "Microsoft.Bcl.Memory")]
        [InlineData(-1, true, "Microsoft.Bcl.Memory")]
        [InlineData(-1, false, "PSADT.NoSuchAssembly")]
        public void ResolveFromApplicationDirectory_OffersNothingTheRedirectsWouldNot(int versionOffset, bool otherSigner, string name)
        {
            // Arrange
            string directory = Path.GetDirectoryName(Subject.Assembly.Location);
            AssemblyName asked = AssemblyName.GetAssemblyName(Path.Join(directory, "Microsoft.Bcl.Memory.dll"));
            asked.Name = name;
            asked.Version = new(asked.Version.Major + versionOffset, asked.Version.Minor, asked.Version.Build, asked.Version.Revision);
            if (otherSigner)
            {
                asked.SetPublicKeyToken([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
            }

            // Act & Assert
            Assert.Null(NonPublic.CallStatic<Assembly?>(Subject, "ResolveFromApplicationDirectory", directory, new ResolveEventArgs(asked.FullName)));
        }

        /// <summary>
        /// Confirms nothing is offered for a request that names no version.
        /// </summary>
        [Fact]
        public void ResolveFromApplicationDirectory_OffersNothingForARequestWithoutAVersion()
        {
            // Arrange: the shipped name and signer, without a version
            string directory = Path.GetDirectoryName(Subject.Assembly.Location);
            AssemblyName asked = AssemblyName.GetAssemblyName(Path.Join(directory, "Microsoft.Bcl.Memory.dll"));
            asked.Version = null;

            // Act & Assert
            Assert.Null(NonPublic.CallStatic<Assembly?>(Subject, "ResolveFromApplicationDirectory", directory, new ResolveEventArgs(asked.FullName)));
        }

        /// <summary>
        /// Confirms nothing is offered where the file beside the client is not an assembly.
        /// </summary>
        [Fact]
        public void ResolveFromApplicationDirectory_OffersNothingForAFileThatIsNotAnAssembly()
        {
            // Arrange: an older version asked of a directory holding junk
            using TempDirectory temp = new();
            AssemblyName asked = AssemblyName.GetAssemblyName(Path.Join(Path.GetDirectoryName(Subject.Assembly.Location), "Microsoft.Bcl.Memory.dll"));
            asked.Version = new(asked.Version.Major - 1, 0, 0, 0);
            _ = temp.WriteFile("Microsoft.Bcl.Memory.dll", "not an assembly");

            // Act & Assert
            Assert.Null(NonPublic.CallStatic<Assembly?>(Subject, "ResolveFromApplicationDirectory", temp.Directory.FullName, new ResolveEventArgs(asked.FullName)));
        }

        #endregion Type initialisation

        #region Main and the standalone dispatch, reached by running the executable

        /// <summary>
        /// Confirms the client given no arguments shows its help under its title and version when its version has no "+"
        /// and source revision, as a build made outside git has, then reports it was given none.
        /// </summary>
        /// <remarks>A copy of the compatible client is rewritten without the revision, beside copies of the assemblies it
        /// loads. It runs on a desktop of its own, where nothing is ever shown. Showing the help still ends the user's
        /// StartMenuExperienceHost for Windows to restart.</remarks>
        /// <exception cref="InvalidOperationException">Thrown if the client has no informational version.</exception>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public void Client_ShowsItsHelpForAVersionWithoutASourceRevision()
        {
            // Arrange: a copy whose version is zero-padded to the same length
            string informationalVersion = Subject.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? throw new InvalidOperationException("The client has no informational version.");
            string[] versionParts = informationalVersion.Split('+');
            Assert.SkipUnless(versionParts.Length > 1, "Requires a client built with a source revision to take away.");
            FileInfo client = ClientServerUtilities.ClientCompatiblePath;
            byte[] image = File.ReadAllBytes(client.FullName);
            byte[] original = Encoding.UTF8.GetBytes(informationalVersion);
            int offset = image.AsSpan().IndexOf(original);
            Assert.True(offset >= 0 && image.AsSpan(offset + 1).IndexOf(original) < 0, $"The informational version [{informationalVersion}] should appear once in [{client.FullName}].");
            Encoding.UTF8.GetBytes(versionParts[0].PadLeft(informationalVersion.Length, '0')).CopyTo(image, offset);
            using TempDirectory temp = new();
            foreach (FileInfo assembly in client.Directory.EnumerateFiles("*.dll"))
            {
                _ = assembly.CopyTo(Path.Join(temp.Directory.FullName, assembly.Name));
            }
            _ = new FileInfo($"{client.FullName}.config").CopyTo(Path.Join(temp.Directory.FullName, $"{client.Name}.config"));
            string copy = Path.Join(temp.Directory.FullName, client.Name);
            File.WriteAllBytes(copy, image);

            // Act
            (uint exitCode, string? caption) = DialogBoxCloser.Run(copy);

            // Assert
            Assert.Equal($"{Subject.Assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title} {new Version(versionParts[0])}", caption);
            Assert.Equal(ClientExitCode.NoArguments, (ClientExitCode)exitCode);
        }

        /// <summary>
        /// Confirms arguments that name no operation are reported as an invalid mode.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReportsInvalidModeForArgumentsThatNameNoOperation()
        {
            ClientResult result = await ClientProcess.RunAsync("-Alpha", "one").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidMode, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms a failure leaves standard error carrying the exception the server deserializes.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_WritesTheFailureToStandardErrorAsASerializedException()
        {
            ClientResult result = await ClientProcess.RunAsync("-Alpha", "one").ConfigureAwait(true);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Equal((int)ClientExitCode.InvalidMode, DataSerialization.DeserializeFromString<Exception>(result.StandardError.Trim()).HResult);
        }

        /// <summary>
        /// Confirms an assembly beside the client that won't load is written to standard error, as any failure is.
        /// </summary>
        /// <remarks>The assembly is one the error report itself doesn't use.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_WritesAnAssemblyThatWontLoadToStandardError()
        {
            // Arrange: a copy beside a dependency that isn't an assembly
            using TempDirectory directory = new();
            FileInfo client = CopyClient(directory);
            File.WriteAllText(Path.Join(directory.Directory.FullName, "Fluence.Wpf.dll"), "not an assembly");

            // Act
            ClientResult result = await ClientProcess.RunAsync(client, "/GetUserNotificationState").ConfigureAwait(true);

            // Assert: Main's own handler reported it
            Assert.Equal((int)ClientExitCode.Unknown, result.ExitCode);
            Assert.Contains("Fluence.Wpf", DataSerialization.DeserializeFromString<Exception>(result.StandardError.Trim()).ToString(), StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms the launcher started as the module starts it ends a failure with <c language="csharp">FailFast</c>, as it has
        /// no standard error to report it on.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public async Task Launcher_FailsFastWhenStartedAsTheModuleStartsIt()
        {
            Assert.Equal(FailFastExitCode, await DebuggedProcess.RunAsync(ClientServerUtilities.ClientLauncherCompatiblePath.FullName, "-Alpha one").ConfigureAwait(true));
        }

        /// <summary>
        /// Confirms the launcher still knows itself when started through a junction, though the kernel names it by the target.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public async Task Launcher_FailsFastWhenStartedThroughAJunction()
        {
            // Arrange: named as the module names the directory
            using TempDirectory temp = new();
            string junction = temp.CreateJunction("net472", AppContext.BaseDirectory);

            // Act & Assert
            Assert.Equal(FailFastExitCode, await DebuggedProcess.RunAsync(Path.Join(junction, LauncherName), "-Alpha one").ConfigureAwait(true));
        }

        /// <summary>
        /// Confirms the launcher still knows itself when started by its short name.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        /// <exception cref="Win32Exception">Thrown if the launcher's short name could not be read.</exception>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public async Task Launcher_FailsFastWhenStartedByItsShortName()
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern uint GetShortPathNameW(string lpszLongPath, char[] lpszShortPath, uint cchBuffer);

            // Arrange
            string launcher = ClientServerUtilities.ClientLauncherCompatiblePath.FullName;
            char[] buffer = new char[1024];
            uint length = GetShortPathNameW(launcher, buffer, (uint)buffer.Length);
            if (length is 0 || length >= buffer.Length)
            {
                throw new Win32Exception();
            }
            string shortPath = new(buffer, 0, (int)length);
            Assert.SkipWhen(Path.GetFileName(shortPath).Equals(LauncherName, StringComparison.OrdinalIgnoreCase), "The volume makes no short names.");

            // Act & Assert
            Assert.Equal(FailFastExitCode, await DebuggedProcess.RunAsync(shortPath, "-Alpha one").ConfigureAwait(true));
        }

        /// <summary>
        /// Confirms the launcher, told to read its arguments from a standard input it was started without, finds nothing there
        /// and fails fast rather than waiting.
        /// </summary>
        /// <remarks>Nothing starts the launcher with the switch: its debugger command line is fixed, and an intercepted command's
        /// own arguments aren't read. Started with no handles to inherit, as here, a windowed process has no standard input.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public async Task Launcher_FailsFastWhenToldToReadAStandardInputItWasStartedWithout()
        {
            Assert.Equal(FailFastExitCode, await DebuggedProcess.RunAsync(ClientServerUtilities.ClientLauncherCompatiblePath.FullName, "/GetEnvironmentVariable -ArgumentsFromStandardInput True").ConfigureAwait(true));
        }

        /// <summary>
        /// Confirms client/server mode names which pipe handle it is missing.
        /// </summary>
        /// <param name="expected">The exit code the missing handle should produce.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(ClientExitCode.NoOutputPipe)]
        [InlineData(ClientExitCode.NoInputPipe)]
        [InlineData(ClientExitCode.NoLogPipe)]
        public async Task Client_ReportsWhichPipeHandleIsMissingInClientServerMode(ClientExitCode expected)
        {
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            List<string> arguments = ["/ClientServer"];
            if (expected is not ClientExitCode.NoOutputPipe)
            {
                arguments.AddRange(["-OutputPipe", "1234"]);
            }
            if (expected is ClientExitCode.NoLogPipe)
            {
                arguments.AddRange(["-InputPipe", "5678"]);
            }
            ClientResult result = await ClientProcess.RunAsync([.. arguments]).ConfigureAwait(true);
            Assert.Equal(expected, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms a handle that is present but unusable is reported separately from an absent one.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReportsAnInvalidOutputPipeForAHandleItCannotOpen()
        {
            ClientResult result = await ClientProcess.RunAsync("/ClientServer", "-OutputPipe", "notahandle", "-InputPipe", "notahandle", "-LogPipe", "notahandle").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidOutputPipe, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms the short forms the client's switches once had name nothing now, so each is refused as no operation.
        /// </summary>
        /// <remarks>Three are left out, as each would act on the desktop were it still taken: /rdaev, /maw and /raw.</remarks>
        /// <param name="shortForm">The short form.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("/cs")]
        [InlineData("/smd")]
        [InlineData("/gpwi")]
        [InlineData("/guns")]
        [InlineData("/gfwpi")]
        [InlineData("/sk")]
        [InlineData("/gev")]
        [InlineData("/sev")]
        [InlineData("/rev")]
        [InlineData("/sr")]
        [InlineData("/glit")]
        [InlineData("/tb")]
        [InlineData("/sep")]
        [InlineData("/gufms")]
        [InlineData("/gutnm")]
        public async Task Client_RefusesTheShortFormsItsSwitchesOnceHad(string shortForm)
        {
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            ClientResult result = await ClientProcess.RunAsync(shortForm).ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidMode, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms a modal dialog request missing or misnaming its type or style is refused before any
        /// dialog is built.
        /// </summary>
        /// <param name="expected">The exit code the malformed request should produce.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(ClientExitCode.NoDialogType)]
        [InlineData(ClientExitCode.InvalidDialog)]
        [InlineData(ClientExitCode.NoDialogStyle)]
        public async Task Client_RefusesAModalDialogItCannotIdentify(ClientExitCode expected)
        {
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            string[] arguments = expected is ClientExitCode.NoDialogType
                ? ["/ShowModalDialog"]
                : expected is ClientExitCode.InvalidDialog
                    ? ["/ShowModalDialog", "-DialogType", "NotADialog", "-DialogStyle", "Fluent"]
                    : ["/ShowModalDialog", "-DialogType", "InputDialog"];
            ClientResult result = await ClientProcess.RunAsync(arguments).ConfigureAwait(true);
            Assert.Equal(expected, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms a dialog style the client cannot parse is refused as invalid, rather than as missing.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_RefusesAModalDialogWithAStyleItCannotIdentify()
        {
            ClientResult result = await ClientProcess.RunAsync("/ShowModalDialog", "-DialogType", "InputDialog", "-DialogStyle", "NotAStyle").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidDialogStyle, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms a modal dialog whose options cannot be read reports that, rather than escaping as
        /// an unclassified failure. Deserialization happens before the dialog is built, so nothing is
        /// shown.
        /// </summary>
        /// <remarks>
        /// The error handler reports by serializing the exception. One the serializer refuses arrives as a stand-in naming
        /// it. The exit code is reached either way. Whether a <c language="csharp">string[]</c> stays among the
        /// serializer's known types is <c language="csharp">Exception_FromUnreadableInputIsItselfSerializable</c>'s to check.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_RefusesAModalDialogWhoseOptionsCannotBeRead()
        {
            ClientResult result = await ClientProcess.RunAsync("/ShowModalDialog", "-DialogType", "InputDialog", "-DialogStyle", "Classic", "-Options", "notserializedcontent").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidOptions, result.ExitCodeAsEnum);
            Assert.NotEmpty(result.StandardError.Trim());
        }

        /// <summary>
        /// Confirms a block whose arguments have gone starts the command it intercepted and exits with that command's exit
        /// code, as only a reboot since the block was set takes them.
        /// </summary>
        /// <remarks>
        /// The target exits at once with -2 when given too few arguments to make its window, so it shows nothing. What follows
        /// its executable is the intercepted command's own and is never read: a switch with no value, which reading would
        /// refuse, and a BlockExecution of its own both leave the block lapsed, and a client/server switch of its own doesn't
        /// take the client into client/server mode. Skipped while a block is in place on this machine, as its arguments are
        /// then there.
        /// </remarks>
        /// <param name="commandArguments">The intercepted command's arguments.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("-nosplash")]
        [InlineData("-BlockExecution", "False")]
        [InlineData("/ClientServer")]
        public async Task Client_StartsWhatALapsedBlockInterceptedAndExitsWithItsExitCode(params string[] commandArguments)
        {
            // Arrange
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            using CrossRunLock blockArguments = TakeBlockArguments();
            using TempDirectory temp = new();
            string target = TargetProcess.Build(temp);

            // Act
            ClientResult result = await ClientProcess.RunAsync(["/ShowModalDialog", "-BlockExecution", "True", target, .. commandArguments]).ConfigureAwait(true);

            // Assert
            Assert.Equal(-2, result.ExitCode);
        }

        /// <summary>
        /// Confirms a lapsed block starts what it intercepted exactly as its creator gave it, with Windows finding the program
        /// its bare name gives.
        /// </summary>
        /// <remarks>Command Prompt reads its own command line, so the quoted comparison holds only if every character reaches
        /// it as given, the doubled space included. Skipped while a block is in place on this machine, as its arguments are
        /// then there.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_StartsWhatALapsedBlockInterceptedExactlyAsItsCreatorGaveIt()
        {
            using CrossRunLock blockArguments = TakeBlockArguments();
            ClientResult result = await ClientProcess.RunWithCommandLineAsync("/ShowModalDialog -BlockExecution True cmd /d /c if \"a  b\"==\"a  b\" exit 23").ConfigureAwait(true);
            Assert.Equal(23, result.ExitCode);
        }

        /// <summary>
        /// Confirms a block whose arguments have gone but which intercepted nothing is refused, as there is nothing to start in
        /// its place.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_RefusesABlockWithoutArgumentsThatInterceptedNothing()
        {
            using CrossRunLock blockArguments = TakeBlockArguments();
            ClientResult result = await ClientProcess.RunAsync("/ShowModalDialog", "-BlockExecution", "True").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidArguments, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms a console program the launcher relaunches writes to its creator's output.
        /// </summary>
        /// <remarks>The launcher is windowed and has no console of its own. Skipped while a block is in place on this
        /// machine.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public async Task Launcher_GivesARelaunchedConsoleProgramItsCreatorsOutput()
        {
            // Arrange
            using CrossRunLock blockArguments = TakeBlockArguments();
            using TempDirectory temp = new();
            string creator = ConsoleCreator.Build(temp);

            // Act
            string output = await ConsoleCreator.RunAsync(creator, "cmd /d /c \"echo PSADTRelaunched& exit 7\"").ConfigureAwait(true);

            // Assert
            Assert.Contains("PSADTRelaunched", output, StringComparison.Ordinal);
            Assert.EndsWith("exit=7", output.TrimEnd(), StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms the key reaches a relaunched program, and the launcher reports its exit code.
        /// </summary>
        /// <remarks>The program exits with 9 when the key reaches it, and with 10 otherwise. Skipped while a block is in place
        /// on this machine.</remarks>
        /// <param name="key">The key sent to the console.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        [InlineData(ConsoleSpecialKey.ControlC)]
        [InlineData(ConsoleSpecialKey.ControlBreak)]
        public async Task Launcher_LeavesTheKeyToTheRelaunchedProgramAndReportsItsExitCode(ConsoleSpecialKey key)
        {
            // Arrange
            using CrossRunLock blockArguments = TakeBlockArguments();
            using TempDirectory temp = new();
            string creator = ConsoleCreator.Build(temp);

            // Act
            string output = await ConsoleCreator.RunAsync(creator, $"\"{creator}\" program", key).ConfigureAwait(true);

            // Assert
            Assert.EndsWith("exit=9", output.TrimEnd(), StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms the launcher still relaunches for a creator with no console to share.
        /// </summary>
        /// <remarks>Skipped while a block is in place on this machine.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public async Task Launcher_RelaunchesForACreatorWithNoConsole()
        {
            // Arrange
            using CrossRunLock blockArguments = TakeBlockArguments();
            using TempDirectory temp = new();
            string creator = ConsoleCreator.Build(temp);

            // Act
            string output = await ConsoleCreator.RunAsync(creator, "cmd /d /c exit 7", hasConsole: false).ConfigureAwait(true);

            // Assert
            Assert.EndsWith("exit=7", output.TrimEnd(), StringComparison.Ordinal);
        }

        /// <summary>
        /// Confirms a block whose arguments are still in the volatile key reads them as the dialog's rather than taking itself
        /// as lapsed, so what it intercepted is not started.
        /// </summary>
        /// <remarks>The arguments are not a serialized dictionary, so reading them fails before any dialog could be shown. The
        /// key is made as the module makes it, volatile beneath a stable parent, and the value is removed afterwards.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReadsABlocksArgumentsWhileTheyAreStillThere()
        {
            // Arrange
            Assert.SkipUnless(TestEnvironment.IsElevated, ElevationRequired);
            using TempDirectory temp = new();
            string target = TargetProcess.Build(temp);
            using CrossRunLock blockArguments = WriteBlockArguments("not serialized content");
            try
            {
                // Act
                ClientResult result = await ClientProcess.RunAsync("/ShowModalDialog", "-BlockExecution", "True", target).ConfigureAwait(true);

                // Assert
                Assert.Equal(ClientExitCode.InvalidOptions, result.ExitCodeAsEnum);
            }
            finally
            {
                RemoveBlockArguments();
            }
        }

        /// <summary>
        /// Confirms a block reads its dialog's arguments only from the switches before the command it intercepted, so that
        /// command's own arguments can neither stop the dialog nor stand in for the block's.
        /// </summary>
        /// <remarks>
        /// The block keeps arguments in the machine's key that are not a serialized dictionary, so reading them fails before any
        /// dialog could be shown, and that failure is the proof they were the ones read. Read with the intercepted command's
        /// arguments, a switch with no value is refused, a BlockExecution of its own is refused as given twice, and being told
        /// to read standard input has the arguments there, which name no dialog, read in the block's place.
        /// </remarks>
        /// <param name="commandArguments">The intercepted command's arguments.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("-nosplash")]
        [InlineData("-BlockExecution", "False")]
        [InlineData("-ArgumentsFromStandardInput", "True")]
        public async Task Client_ReadsABlocksArgumentsOnlyFromBeforeTheCommandItIntercepted(params string[] commandArguments)
        {
            // Arrange
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            Assert.SkipUnless(TestEnvironment.IsElevated, ElevationRequired);
            using TempDirectory temp = new();
            string target = TargetProcess.Build(temp);
            using CrossRunLock blockArguments = WriteBlockArguments("not serialized content");
            try
            {
                // Act
                ClientResult result = await ClientProcess.RunWithStandardInputAsync(SerializedDictionary(), ["/ShowModalDialog", "-BlockExecution", "True", target, .. commandArguments]).ConfigureAwait(true);

                // Assert
                Assert.Equal(ClientExitCode.InvalidOptions, result.ExitCodeAsEnum);
            }
            finally
            {
                RemoveBlockArguments();
            }
        }

        /// <summary>
        /// Confirms an operation needing options refuses to run without them.
        /// </summary>
        /// <param name="operation">The operation switch to run.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("/GetProcessWindowInfo")]
        [InlineData("/SendKeys")]
        [InlineData("/ShellExecuteProcess")]
        [InlineData("/SilentRestart")]
        public async Task Client_ReportsNoOptionsWhenAnOperationNeedingThemHasNone(string operation)
        {
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            ClientResult result = await ClientProcess.RunAsync(operation).ConfigureAwait(true);
            Assert.Equal(ClientExitCode.NoOptions, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms each read-only query succeeds and writes something back.
        /// </summary>
        /// <param name="operation">The operation switch to run.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("/GetUserNotificationState")]
        [InlineData("/GetForegroundWindowProcessId")]
        [InlineData("/GetUserFocusModeState")]
        [InlineData("/GetUserToastNotificationMode")]
        public async Task Client_AnswersAReadOnlyQueryWithSerializedOutput(string operation)
        {
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            ClientResult result = await ClientProcess.RunAsync(operation).ConfigureAwait(true);
            Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
            Assert.NotEmpty(result.StandardOutput.Trim());
        }

        /// <summary>
        /// Confirms the last input time is written as raw ticks, which is the one operation whose
        /// output is not serialized because <c language="csharp">SessionInfo</c> parses it as a number.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_AnswersGetLastInputTimeWithRawTicks()
        {
            ClientResult result = await ClientProcess.RunAsync("/GetLastInputTime").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
            Assert.True(long.TryParse(result.StandardOutput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks), result.Describe());
            Assert.InRange(ticks, 0, TimeSpan.MaxValue.Ticks);
        }

        /// <summary>
        /// Confirms an environment variable can be read back.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReadsAnEnvironmentVariableWithoutChangingIt()
        {
            // Arrange: the user's own value, as the client reads it
            string? before = EnvironmentUtilities.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User);

            // Act
            ClientResult result = await ClientProcess.RunAsync("/GetEnvironmentVariable", "-Variable", "PATH").ConfigureAwait(true);

            // Assert: that value or the sentinel, with the variable unchanged
            Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
            Assert.Equal(before ?? ServerInstance.SuccessSentinel, DataSerialization.DeserializeFromString<string>(result.StandardOutput.Trim()));
            Assert.Equal(before, EnvironmentUtilities.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User));
        }

        /// <summary>
        /// Confirms a value holding an unpaired surrogate comes back with U+FFFD in its place.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the user's environment key is not there.</exception>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReplacesAnUnpairedSurrogateInAnEnvironmentVariable()
        {
            // Arrange: a variable of our own, written without the slow broadcast
            string name = "PSADTClientTests" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            using RegistryKey key = Registry.CurrentUser.OpenSubKey("Environment", writable: true) ?? throw new InvalidOperationException("The user's environment key is not there to write to.");
            key.SetValue(name, "Value \uD83D end");
            try
            {
                // Act
                ClientResult result = await ClientProcess.RunAsync("/GetEnvironmentVariable", "-Variable", name).ConfigureAwait(true);

                // Assert
                Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
                Assert.Equal("Value \uFFFD end", DataSerialization.DeserializeFromString<string>(result.StandardOutput.Trim()));
            }
            finally
            {
                key.DeleteValue(name, throwOnMissingValue: false);
            }
        }

        /// <summary>
        /// Confirms the client reads its arguments from its real standard input when told to, which is how a standalone
        /// client is handed arguments that only the process starting it can write.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_TakesItsArgumentsFromStandardInput()
        {
            ClientResult result = await ClientProcess.RunWithStandardInputAsync(SerializedDictionary(), "/GetEnvironmentVariable", "-ArgumentsFromStandardInput", "True").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
            Assert.NotEmpty(result.StandardOutput.Trim());
        }

        /// <summary>
        /// Confirms the client reads the arguments a standalone launch hands it on its standard input, told to on its command
        /// line by the launch, as the module's standalone operations start it.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_TakesTheArgumentsAStandaloneLaunchHandsItOnStandardInput()
        {
            using ProcessResult result = await ClientProcess.WaitAsync(ClientServerUtilities.StartClientOperationAsync(["/GetEnvironmentVariable"], SerializedDictionary(), runAsActiveUser: null, elevatedTokenType: null)).ConfigureAwait(true);
            Assert.Equal((int)ClientExitCode.Success, result.ExitCode);
            Assert.NotEmpty(result.StdOut);
        }

        /// <summary>
        /// Confirms a ShellExecute launch is reported in the data key under the name the caller gave, which is where a
        /// caller not waiting on the client looks to learn it has started what it was asked to.
        /// </summary>
        /// <remarks>
        /// The name is given beside arguments on standard input, as the module gives it, where the client's own parsing of its
        /// arguments discards it. The key is only ever opened here, never created: created stable, its name would come back
        /// stable for the rest of the logon however the client asked for it.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReportsAShellExecuteLaunchInTheDataKeyUnderTheNameItIsGiven()
        {
            // Arrange
            string name = NewOperationSuccessFlagName();
            Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase) { ["Options"] = DataSerialization.SerializeToString(new UserShellExecuteOptions("cmd.exe", ["/c", "exit 0"], createNoWindow: true)) };
            string arguments = DataSerialization.SerializeToString(new ReadOnlyDictionary<string, string>(values));
            try
            {
                // Act
                ClientResult result = await ClientProcess.RunWithStandardInputAsync(arguments, "/ShellExecuteProcess", "-ArgumentsFromStandardInput", "True", "-OperationSuccessFlagName", name).ConfigureAwait(true);

                // Assert
                Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
                Assert.Equal(1, Registry.GetValue(ClientServerUtilities.UserDataRegistryPath, name, defaultValue: null));
            }
            finally
            {
                ClearOperationSuccess(name);
            }
        }

        /// <summary>
        /// Confirms a ShellExecute launch is reported under the name the caller gave by a client that doesn't recognise its own
        /// path, as one started through a junction or by a short name doesn't, since the name alone says a caller is watching.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReportsAShellExecuteLaunchUnderTheNameItIsGivenWithoutRecognisingItsOwnPath()
        {
            // Arrange. Copied into a directory not named for its framework, the client can't find itself where it looks.
            string name = NewOperationSuccessFlagName();
            using TempDirectory directory = new();
            FileInfo client = CopyClient(directory);
            Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase) { ["Options"] = DataSerialization.SerializeToString(new UserShellExecuteOptions("cmd.exe", ["/c", "exit 0"], createNoWindow: true)) };
            string arguments = DataSerialization.SerializeToString(new ReadOnlyDictionary<string, string>(values));
            try
            {
                // Act
                ClientResult result = await ClientProcess.RunWithStandardInputAsync(client, arguments, "/ShellExecuteProcess", "-ArgumentsFromStandardInput", "True", "-OperationSuccessFlagName", name).ConfigureAwait(true);

                // Assert
                Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
                Assert.Equal(1, Registry.GetValue(ClientServerUtilities.UserDataRegistryPath, name, defaultValue: null));
            }
            finally
            {
                ClearOperationSuccess(name);
            }
        }

        /// <summary>
        /// Confirms a ShellExecute launch is reported nowhere when the caller gave no name to report it under, as such a
        /// caller waits for the client to finish rather than watching for it to start.
        /// </summary>
        /// <remarks>Other runs may report under names of their own meanwhile. Only the name every operation once shared is
        /// checked.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_ReportsAShellExecuteLaunchNowhereWhenGivenNoName()
        {
            // Arrange. A report already under the name every operation once shared would hide a new one made there.
            string options = DataSerialization.SerializeToString(new UserShellExecuteOptions("cmd.exe", ["/c", "exit 0"], createNoWindow: true));
            using CrossRunLock reports = CrossRunLock.Take(OperationReportsLock);
            ClearOperationSuccess(ClientServerUtilities.OperationSuccessRegistryProperty);
            try
            {
                // Act
                ClientResult result = await ClientProcess.RunAsync("/ShellExecuteProcess", "-Options", options).ConfigureAwait(true);

                // Assert
                Assert.Equal(ClientExitCode.Success, result.ExitCodeAsEnum);
                Assert.Null(Registry.GetValue(ClientServerUtilities.UserDataRegistryPath, ClientServerUtilities.OperationSuccessRegistryProperty, defaultValue: null));
            }
            finally
            {
                ClearOperationSuccess(ClientServerUtilities.OperationSuccessRegistryProperty);
            }
        }

        /// <summary>
        /// Confirms an environment operation with no variable named is refused before it acts.
        /// </summary>
        /// <param name="operation">The operation switch to run.</param>
        /// <param name="arguments">The switches that leave only the missing name to refuse.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("/GetEnvironmentVariable")]
        [InlineData("/SetEnvironmentVariable", "-Value", "x", "-Expandable", "False", "-Append", "False", "-Remove", "False")]
        [InlineData("/RemoveEnvironmentVariable")]
        public async Task Client_RefusesAnEnvironmentOperationWithNoVariableNamed(string operation, params string[] arguments)
        {
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            ClientResult result = await ClientProcess.RunAsync([operation, .. arguments]).ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidArguments, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms setting a variable is refused when no value accompanies it, so nothing is written.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_RefusesToSetAnEnvironmentVariableWithNoValue()
        {
            ClientResult result = await ClientProcess.RunAsync("/SetEnvironmentVariable", "-Variable", "PSADTClientTestsNeverSet", "-Expandable", "False", "-Append", "False", "-Remove", "False").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidArguments, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms a silent restart is refused when its options cannot be read. The options are
        /// deliberately unreadable: options that read reach the restart.
        /// </summary>
        /// <remarks>
        /// This is the only place the switch is reached. The restart cannot be run at all, so nothing else would notice the
        /// switch stop dispatching.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task Client_RefusesASilentRestartWhoseOptionsCannotBeRead()
        {
            ClientResult result = await ClientProcess.RunAsync("/SilentRestart", "-Options", "notserializedcontent").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidOptions, result.ExitCodeAsEnum);
        }

        /// <summary>
        /// Confirms token brokering refuses a caller that is not the local system account, which is the
        /// guard standing in front of a primary token being handed to another process.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = "Requires a caller that is not the local system account.", SkipWhen = nameof(TestEnvironment.IsLocalSystem), SkipType = typeof(TestEnvironment))]
        public async Task Client_RefusesToBrokerATokenForACallerThatIsNotLocalSystem()
        {
            Assert.SkipUnless(TestEnvironment.CanRunClient, ClientRequired);
            ClientResult result = await ClientProcess.RunAsync("/TokenBroker", "-PipeName", "PSADTClientTestsNeverConnected").ConfigureAwait(true);
            Assert.Equal(ClientExitCode.InvalidCaller, result.ExitCodeAsEnum);
        }

        #endregion Main and the standalone dispatch, reached by running the executable

        #region Closing applications, reached through a client on a desktop of its own

        /// <summary>
        /// Confirms a process asked to be closed that has no window is ended.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task PromptToCloseApps_EndsAProcessWithNoWindow()
        {
            // Arrange: a process that never runs and has no window
            using TempDirectory directory = new();
            string windowless = NewProcessName();
            using TargetProcess windowlessProcess = TargetProcess.StartSuspended(CopyAs(TargetProcess.Build(directory), directory, windowless));
            await using ClientSession client = await ClientSession.StartAsync().ConfigureAwait(true);
            Assert.True(await client.InitCloseAppsDialogAsync(new ProcessDefinition(windowless)).ConfigureAwait(true));

            // Act
            bool result = await client.PromptToCloseAppsAsync(PromptToCloseTimeout).ConfigureAwait(true);

            // Assert: ended by the client's Process.Kill(), whose exit code is -1
            Assert.True(result);
            Assert.Equal(uint.MaxValue, windowlessProcess.WaitForExitCode());
        }

        /// <summary>
        /// Confirms a process whose name holds an unpaired surrogate is logged with U+FFFD in its place.
        /// </summary>
        /// <remarks>The request names it with a wildcard, keeping the surrogate out.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task PromptToCloseApps_LogsANameWithAnUnpairedSurrogate()
        {
            // Arrange: a process that never runs and has no window
            using TempDirectory directory = new();
            string stem = NewProcessName();
            using TargetProcess process = TargetProcess.StartSuspended(CopyAs(TargetProcess.Build(directory), directory, stem + "\uD83D"));
            await using ClientSession client = await ClientSession.StartAsync().ConfigureAwait(true);
            Assert.True(await client.InitCloseAppsDialogAsync(new ProcessDefinition(stem + "*")).ConfigureAwait(true));

            // Act
            bool result = await client.PromptToCloseAppsAsync(PromptToCloseTimeout).ConfigureAwait(true);
            IReadOnlyCollection<string> messages = await client.CloseAsync().ConfigureAwait(true);

            // Assert
            Assert.True(result);
            Assert.Equal(uint.MaxValue, process.WaitForExitCode());
            Assert.Contains(messages, message => message.Contains(stem + "\uFFFD", StringComparison.Ordinal));
        }

        /// <summary>
        /// Confirms a window the user closes before the client reaches it is passed over rather than counted as a failure,
        /// so a process left without a window is still ended.
        /// </summary>
        /// <remarks>The first window closes the second before closing itself, as a user might while the client works down
        /// its list, and waits for it to go, so the second has always gone by the time the client reaches it.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task PromptToCloseApps_PassesOverAWindowTheUserClosed()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = TargetProcess.Build(directory);
            string first = NewProcessName();
            string second = NewProcessName();
            string windowless = NewProcessName();
            await using ClientSession client = await ClientSession.StartAsync().ConfigureAwait(true);
            using TargetProcess secondProcess = TargetProcess.StartWindowed(CopyAs(image, directory, second), client.Desktop, second);
            using TargetProcess firstProcess = TargetProcess.StartWindowed(CopyAs(image, directory, first), client.Desktop, first, closeFirst: second);
            using TargetProcess windowlessProcess = TargetProcess.StartSuspended(CopyAs(image, directory, windowless));
            Assert.True(await client.InitCloseAppsDialogAsync(new ProcessDefinition(first), new ProcessDefinition(second), new ProcessDefinition(windowless)).ConfigureAwait(true));

            // Act
            bool result = await client.PromptToCloseAppsAsync(PromptToCloseTimeout).ConfigureAwait(true);
            IReadOnlyCollection<string> messages = await client.CloseAsync().ConfigureAwait(true);

            // Assert: one window closed and one passed over, then all ended
            Assert.True(result);
            Assert.Equal(uint.MaxValue, firstProcess.WaitForExitCode());
            Assert.Equal(uint.MaxValue, secondProcess.WaitForExitCode());
            Assert.Equal(uint.MaxValue, windowlessProcess.WaitForExitCode());
            Assert.Contains($"Window [{first}] for process [{first}] was successfully closed.", messages, StringComparer.Ordinal);
            Assert.Contains($"Window [{second}] for process [{second}] was closed by the user.", messages, StringComparer.Ordinal);
        }

        /// <summary>
        /// Confirms a window that cannot be brought to the front is reported, and keeps a process left without a window
        /// from being ended.
        /// </summary>
        /// <remarks>The window drops the focus whenever it gets it.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task PromptToCloseApps_EndsNothingWhenAWindowCannotBeBroughtToTheFront()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = TargetProcess.Build(directory);
            string refusing = NewProcessName();
            string windowless = NewProcessName();
            await using ClientSession client = await ClientSession.StartAsync().ConfigureAwait(true);
            using TargetProcess refusingProcess = TargetProcess.StartWindowed(CopyAs(image, directory, refusing), client.Desktop, refusing, dropsFocus: true);
            using TargetProcess windowlessProcess = TargetProcess.StartSuspended(CopyAs(image, directory, windowless));
            Assert.True(await client.InitCloseAppsDialogAsync(new ProcessDefinition(refusing), new ProcessDefinition(windowless)).ConfigureAwait(true));

            // Act
            bool result = await client.PromptToCloseAppsAsync(PromptToCloseTimeout).ConfigureAwait(true);
            IReadOnlyCollection<string> messages = await client.CloseAsync().ConfigureAwait(true);

            // Assert: the failure reported, and nothing ended
            Assert.True(result);
            Assert.Contains(messages, message => message.StartsWith($"Failed to bring window [{refusing}] for process [{refusing}] to the foreground for closing: ", StringComparison.Ordinal));
            Assert.True(refusingProcess.IsStillRunning());
            Assert.True(windowlessProcess.IsStillRunning());
        }

        /// <summary>
        /// Confirms a window disabled from the start is brought to the front and then reported as refusing to be asked to
        /// close, and keeps a process left without a window from being ended.
        /// </summary>
        /// <remarks>Windows activates and focuses a disabled window it brings to the top.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task PromptToCloseApps_EndsNothingWhenAWindowIsDisabledFromTheStart()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = TargetProcess.Build(directory);
            string refusing = NewProcessName();
            string windowless = NewProcessName();
            await using ClientSession client = await ClientSession.StartAsync().ConfigureAwait(true);
            using TargetProcess refusingProcess = TargetProcess.StartWindowed(CopyAs(image, directory, refusing), client.Desktop, refusing, disabled: TargetProcess.DisabledWhen.Started);
            using TargetProcess windowlessProcess = TargetProcess.StartSuspended(CopyAs(image, directory, windowless));
            Assert.True(await client.InitCloseAppsDialogAsync(new ProcessDefinition(refusing), new ProcessDefinition(windowless)).ConfigureAwait(true));

            // Act
            bool result = await client.PromptToCloseAppsAsync(PromptToCloseTimeout).ConfigureAwait(true);
            IReadOnlyCollection<string> messages = await client.CloseAsync().ConfigureAwait(true);

            // Assert: the refusal reported, and nothing ended
            Assert.True(result);
            Assert.Contains(messages, message => message.StartsWith($"Failed to ask window [{refusing}] for process [{refusing}] to close: ", StringComparison.Ordinal));
            Assert.True(refusingProcess.IsStillRunning());
            Assert.True(windowlessProcess.IsStillRunning());
        }

        /// <summary>
        /// Confirms a window that refuses to be asked to close is reported, and keeps a process left without a window from
        /// being ended.
        /// </summary>
        /// <remarks>The window disables itself on being given the focus, as one opening a modal dialog on being brought to
        /// the front does, so it is disabled by the time it is asked to close.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task PromptToCloseApps_EndsNothingWhenAWindowRefusesToBeAskedToClose()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = TargetProcess.Build(directory);
            string refusing = NewProcessName();
            string windowless = NewProcessName();
            await using ClientSession client = await ClientSession.StartAsync().ConfigureAwait(true);
            using TargetProcess refusingProcess = TargetProcess.StartWindowed(CopyAs(image, directory, refusing), client.Desktop, refusing, disabled: TargetProcess.DisabledWhen.Focused);
            using TargetProcess windowlessProcess = TargetProcess.StartSuspended(CopyAs(image, directory, windowless));
            Assert.True(await client.InitCloseAppsDialogAsync(new ProcessDefinition(refusing), new ProcessDefinition(windowless)).ConfigureAwait(true));

            // Act
            bool result = await client.PromptToCloseAppsAsync(PromptToCloseTimeout).ConfigureAwait(true);
            IReadOnlyCollection<string> messages = await client.CloseAsync().ConfigureAwait(true);

            // Assert: the refusal reported, and nothing ended
            Assert.True(result);
            Assert.Contains(messages, message => message.StartsWith($"Failed to ask window [{refusing}] for process [{refusing}] to close: ", StringComparison.Ordinal));
            Assert.True(refusingProcess.IsStillRunning());
            Assert.True(windowlessProcess.IsStillRunning());
        }

        /// <summary>
        /// Confirms a window still open when its time is up is reported once and not asked again, and keeps a process left
        /// without a window from being ended.
        /// </summary>
        /// <remarks>The window stays open when asked to close, as one asking whether to save first does until its user
        /// answers.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = ClientRequired, SkipUnless = nameof(TestEnvironment.CanRunClient), SkipType = typeof(TestEnvironment))]
        public async Task PromptToCloseApps_EndsNothingWhenAWindowOutlastsItsTimeout()
        {
            // Arrange
            using TempDirectory directory = new();
            string image = TargetProcess.Build(directory);
            string lingering = NewProcessName();
            string windowless = NewProcessName();
            await using ClientSession client = await ClientSession.StartAsync().ConfigureAwait(true);
            using TargetProcess lingeringProcess = TargetProcess.StartWindowed(CopyAs(image, directory, lingering), client.Desktop, lingering, staysOpen: true);
            using TargetProcess windowlessProcess = TargetProcess.StartSuspended(CopyAs(image, directory, windowless));
            Assert.True(await client.InitCloseAppsDialogAsync(new ProcessDefinition(lingering), new ProcessDefinition(windowless)).ConfigureAwait(true));

            // Act: with a short timeout the window outlasts
            bool result = await client.PromptToCloseAppsAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(true);
            IReadOnlyCollection<string> messages = await client.CloseAsync().ConfigureAwait(true);

            // Assert: the timeout reported once, and nothing ended
            Assert.True(result);
            _ = Assert.Single(messages, message => message.Equals($"Timed out waiting for window [{lingering}] for process [{lingering}] to close.", StringComparison.Ordinal));
            Assert.True(lingeringProcess.IsStillRunning());
            Assert.True(windowlessProcess.IsStillRunning());
        }

        #endregion Closing applications, reached through a client on a desktop of its own

        #region Helpers

        /// <summary>
        /// Asserts that an operation is refused with a particular exit code.
        /// </summary>
        /// <param name="expected">The exit code the client exception should carry.</param>
        /// <param name="operation">The operation to run.</param>
        private static void AssertRefused(ClientExitCode expected, Action operation)
        {
            Assert.Equal(expected, (ClientExitCode)Assert.Throws<ClientException>(operation).HResult);
        }

        /// <summary>
        /// Asserts that an asynchronous operation is refused with a particular exit code.
        /// </summary>
        /// <param name="expected">The exit code the client exception should carry.</param>
        /// <param name="operation">The operation to run.</param>
        /// <returns>A task that represents the asynchronous assertion.</returns>
        private static async Task AssertRefusedAsync(ClientExitCode expected, Func<Task> operation)
        {
            Assert.Equal(expected, (ClientExitCode)(await Assert.ThrowsAsync<ClientException>(operation).ConfigureAwait(false)).HResult);
        }

        /// <summary>
        /// Calls the private argument parser.
        /// </summary>
        /// <remarks>
        /// The argument list is wrapped rather than passed straight through. A <c language="csharp">string[]</c> converts
        /// to the <c language="csharp">object[]</c> the caller takes as its parameter array, so handing it over bare
        /// spreads each argument into a parameter of its own instead of arriving as the one array the
        /// method expects.
        /// </remarks>
        /// <param name="argv">The arguments to parse.</param>
        /// <returns>The parsed arguments.</returns>
        private static Task<ReadOnlyDictionary<string, string>> ArgvToDictionaryAsync(string[] argv)
        {
            return NonPublic.CallStatic<ValueTask<ReadOnlyDictionary<string, string>>>(Subject, "ArgvToDictionaryAsync", [argv]).AsTask();
        }

        /// <summary>
        /// Calls the private argument parser with standard input reading from the given reader, and puts it back after.
        /// </summary>
        /// <param name="argv">The arguments to parse.</param>
        /// <param name="standardInput">What standard input reads from while the parser runs.</param>
        /// <returns>The parsed arguments.</returns>
        private static async Task<ReadOnlyDictionary<string, string>> ArgvToDictionaryAsync(string[] argv, TextReader standardInput)
        {
            TextReader original = Console.In;
            Console.SetIn(standardInput);
            try
            {
                return await ArgvToDictionaryAsync(argv).ConfigureAwait(false);
            }
            finally
            {
                Console.SetIn(original);
            }
        }

        /// <summary>
        /// Calls the private reader of the client's own arguments.
        /// </summary>
        /// <param name="argv">The arguments the client was given.</param>
        /// <returns>The client's own arguments.</returns>
        private static string[] GetOwnArguments(string[] argv)
        {
            return NonPublic.CallStatic<string[]>(Subject, "GetOwnArguments", [argv]);
        }

        /// <summary>
        /// Calls the private reader of the command a block intercepted.
        /// </summary>
        /// <param name="commandLine">The client's command line.</param>
        /// <returns>The intercepted command line, if any.</returns>
        private static string? GetInterceptedCommandLine(string commandLine)
        {
            return NonPublic.CallStatic<string?>(Subject, "GetInterceptedCommandLine", commandLine);
        }

        /// <summary>
        /// Calls the private options reader with a dictionary holding one entry.
        /// </summary>
        /// <param name="key">The entry's key.</param>
        /// <param name="value">The entry's value.</param>
        /// <returns>The options.</returns>
        private static string GetOptionsFromArguments(string key, string value)
        {
            Dictionary<string, string> arguments = new(StringComparer.OrdinalIgnoreCase) { [key] = value };
            return NonPublic.CallStatic<string>(Subject, "GetOptionsFromArguments", new ReadOnlyDictionary<string, string>(arguments));
        }

        /// <summary>
        /// Calls the private serializer, onto the end of the given stream.
        /// </summary>
        /// <typeparam name="T">The type to serialize.</typeparam>
        /// <param name="stream">The stream to serialize onto.</param>
        /// <param name="value">The value to serialize.</param>
        private static void SerializeTo<T>(MemoryStream stream, T value)
        {
            _ = NonPublic.CallStaticGeneric<object?>(Subject, "SerializeTo", typeof(T), stream, value);
        }

        /// <summary>
        /// Calls the private string serializer.
        /// </summary>
        /// <typeparam name="T">The type to serialize.</typeparam>
        /// <param name="value">The value to serialize.</param>
        /// <returns>The serialized string.</returns>
        private static string SerializeToString<T>(T value)
        {
            return NonPublic.CallStaticGeneric<string>(Subject, "SerializeToString", typeof(T), value);
        }

        /// <summary>
        /// Calls the private byte deserializer.
        /// </summary>
        /// <typeparam name="T">The type to deserialize.</typeparam>
        /// <param name="input">The bytes to read.</param>
        /// <param name="offset">Where in the bytes to start.</param>
        /// <returns>The deserialized value.</returns>
        private static T DeserializeBytes<T>(byte[] input, int offset)
        {
            return NonPublic.CallStaticGeneric<T>(Subject, "DeserializeBytes", typeof(T), input, offset);
        }

        /// <summary>
        /// Calls the private string deserializer.
        /// </summary>
        /// <typeparam name="T">The type to deserialize.</typeparam>
        /// <param name="input">The string to read.</param>
        /// <returns>The deserialized value.</returns>
        private static T DeserializeString<T>(string input)
        {
            return NonPublic.CallStaticGeneric<T>(Subject, "DeserializeString", typeof(T), input);
        }

        /// <summary>
        /// Calls the private error handler.
        /// </summary>
        /// <param name="exception">The exception to report.</param>
        /// <param name="exitCode">The exit code to report, if any.</param>
        /// <returns>The exit code the handler settled on.</returns>
        private static int InvokeMainErrorHandler(Exception exception, ClientExitCode? exitCode)
        {
            return NonPublic.CallStatic<int>(Subject, "InvokeMainErrorHandler", exception, "message", exitCode);
        }

        /// <summary>
        /// Loads the launcher's build into the current application domain and records there whether the domain has an entry
        /// assembly and whether the build takes itself for the launcher.
        /// </summary>
        private static void ReadLauncherCheckWithoutAnEntryAssembly()
        {
            Type launcher = Assembly.Load(Path.GetFileNameWithoutExtension(LauncherName)).GetType("PSADT.ClientServer.ClientExecutable", throwOnError: true);
            AppDomain.CurrentDomain.SetData("EntryAssemblyIsNull", Assembly.GetEntryAssembly() is null);
            AppDomain.CurrentDomain.SetData("CallerIsClientServerClientLauncher", NonPublic.StaticProperty<bool>(launcher, "CallerIsClientServerClientLauncher"));
        }

        /// <summary>
        /// Serializes a one-entry dictionary the way the client expects an arguments dictionary to
        /// arrive, naming a variable every machine has.
        /// </summary>
        /// <returns>The serialized dictionary.</returns>
        private static string SerializedDictionary()
        {
            Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase) { ["Variable"] = "PATH" };
            return DataSerialization.SerializeToString(new ReadOnlyDictionary<string, string>(values));
        }

        /// <summary>
        /// Takes away the named report of a started operation from the data key, if the key is there, so that one found
        /// afterwards was made by the test.
        /// </summary>
        /// <param name="name">The name of the report.</param>
        private static void ClearOperationSuccess(string name)
        {
            using RegistryKey? data = Registry.CurrentUser.OpenSubKey(ClientServerUtilities.UserDataRegistryPath[(Registry.CurrentUser.Name.Length + 1)..], writable: true);
            data?.DeleteValue(name, throwOnMissingValue: false);
        }

        /// <summary>
        /// Copies the client, and everything beside it, into the given directory.
        /// </summary>
        /// <param name="directory">The directory to copy it into.</param>
        /// <returns>The copy of the client.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client executable is not beside the test assembly.</exception>
        private static FileInfo CopyClient(TempDirectory directory)
        {
            FileInfo client = TestEnvironment.ClientExecutable ?? throw new InvalidOperationException("The client executable was not found beside the test assembly.");
            string source = client.DirectoryName ?? throw new InvalidOperationException("The client executable has no directory.");
            foreach (string subdirectory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                _ = Directory.CreateDirectory(Path.Join(directory.Directory.FullName, subdirectory[(source.Length + 1)..]));
            }
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, Path.Join(directory.Directory.FullName, file[(source.Length + 1)..]));
            }
            return new(Path.Join(directory.Directory.FullName, client.Name));
        }

        /// <summary>
        /// Makes a name to report an operation's start under that no other report has.
        /// </summary>
        /// <returns>The name.</returns>
        private static string NewOperationSuccessFlagName()
        {
            return $"{ClientServerUtilities.OperationSuccessRegistryProperty}_{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
        }

        /// <summary>
        /// Determines whether an application block's arguments are in the machine's volatile client/server key, as they are while
        /// a block is in place on this machine.
        /// </summary>
        /// <returns><see langword="true"/> if they are there; otherwise, <see langword="false"/>.</returns>
        private static bool BlockArgumentsArePresent()
        {
            using RegistryKey? data = Registry.LocalMachine.OpenSubKey(ClientServerUtilities.MachineDataRegistryPath[@"HKEY_LOCAL_MACHINE\".Length..]);
            return data?.GetValue(BlockExecution.RegistryKeyName) is not null;
        }

        /// <summary>
        /// Takes the lock over a block's arguments, skipping the test while a block's arguments are there.
        /// </summary>
        /// <remarks>Arguments there already belong to a block in place on this machine.</remarks>
        /// <returns>The taken lock. The test holds it until it has finished with the key.</returns>
        private static CrossRunLock TakeBlockArguments()
        {
            CrossRunLock? held = CrossRunLock.Take(BlockArgumentsLock);
            try
            {
                Assert.SkipWhen(BlockArgumentsArePresent(), BlockInPlace);
                CrossRunLock taken = held;
                held = null;
                return taken;
            }
            finally
            {
                held?.Dispose();
            }
        }

        /// <summary>
        /// Writes arguments where an application block keeps its dialog's, in the machine's volatile client/server key, making
        /// the key as the module makes it, volatile beneath a stable parent.
        /// </summary>
        /// <remarks>Skips the test when a block's arguments are there already, as <see cref="TakeBlockArguments"/> does.</remarks>
        /// <param name="content">The arguments to write.</param>
        /// <returns>The taken lock. The test holds it until it has removed the arguments.</returns>
        private static CrossRunLock WriteBlockArguments(string content)
        {
            CrossRunLock? held = TakeBlockArguments();
            try
            {
                string dataSubKey = ClientServerUtilities.MachineDataRegistryPath[@"HKEY_LOCAL_MACHINE\".Length..];
                int split = dataSubKey.LastIndexOf('\\');
                using RegistryKey parent = Registry.LocalMachine.CreateSubKey(dataSubKey[..split]);
                using RegistryKey data = parent.CreateSubKey(dataSubKey[(split + 1)..], RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
                data.SetValue(BlockExecution.RegistryKeyName, content);
                CrossRunLock taken = held;
                held = null;
                return taken;
            }
            finally
            {
                held?.Dispose();
            }
        }

        /// <summary>
        /// Takes away the arguments <see cref="WriteBlockArguments"/> wrote.
        /// </summary>
        private static void RemoveBlockArguments()
        {
            using RegistryKey? data = Registry.LocalMachine.OpenSubKey(ClientServerUtilities.MachineDataRegistryPath[@"HKEY_LOCAL_MACHINE\".Length..], writable: true);
            data?.DeleteValue(BlockExecution.RegistryKeyName, throwOnMissingValue: false);
        }

        /// <summary>
        /// Makes a process name no other process on the machine has.
        /// </summary>
        /// <returns>The name.</returns>
        private static string NewProcessName()
        {
            return $"PSADT{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
        }

        /// <summary>
        /// Copies a program into a directory under the given process name.
        /// </summary>
        /// <param name="image">The program to copy.</param>
        /// <param name="directory">The directory to copy it into.</param>
        /// <param name="name">The name to give the copy, which becomes its process's.</param>
        /// <returns>The path of the copy.</returns>
        private static string CopyAs(string image, TempDirectory directory, string name)
        {
            string copy = Path.Join(directory.Directory.FullName, $"{name}.exe");
            File.Copy(image, copy);
            return copy;
        }

        /// <summary>
        /// How long the client waits for each window it asks to close.
        /// </summary>
        private static readonly TimeSpan PromptToCloseTimeout = TimeSpan.FromSeconds(30);

        #endregion Helpers
    }
}
