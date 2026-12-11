using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Interop.SafeHandles;
using PSADT.Security;
using PSADT.TerminalServices;
using PSADT.Tests.TestHelpers;
using Windows.Win32.Security;
using Windows.Win32.System.RemoteDesktop;
using Xunit;

namespace PSADT.Tests.TerminalServices
{
    /// <summary>
    /// Tests what the machine reports about its logon sessions.
    /// </summary>
    /// <remarks>
    /// Almost everything here asks about the caller's own session by identifier rather than enumerating
    /// them all, and that is deliberate rather than incidental. Describing somebody else's session, for an
    /// elevated caller, brokers a token for that user - which registers a scheduled task to launch a
    /// broker as the local system account - and, for the console session, may repair the permissions the
    /// client needs and then launch a client process in it. All of those change the machine, so they are
    /// out of bounds here.
    /// <para>
    /// Enumerating every session is covered, but only for an unelevated caller: none of that machinery is
    /// reachable without administrative rights, so the enumeration is a plain read.
    /// </para>
    /// <para>
    /// The tests of the caller's own session skip where another account owns it.
    /// </para>
    /// </remarks>
    public sealed class SessionInfoTests
    {
        /// <summary>
        /// Whether describing the caller's own session would broker a token through a scheduled task.
        /// </summary>
        public static bool CallerSessionNeedsBroker { get; } = GetCallerSessionNeedsBroker();

        /// <summary>
        /// Verifies that the session the caller sits in is described, and describes whoever is signed into it.
        /// </summary>
        /// <remarks>
        /// The caller may be SYSTEM or a different account started through runas. Session ownership must
        /// be checked against the session's account rather than assumed from the process identity.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task GetAsync_DescribesTheCallersOwnSessionAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Assert: it is the session the caller is sitting in, whoever owns it
            Assert.Equal(AccountUtilities.CallerSessionId, session.SessionId);
            Assert.True(session.IsCurrentSession);

            // Assert: and it describes the account signed into it
            Assert.False(string.IsNullOrWhiteSpace(session.NTAccount.Value));
            SecurityIdentifier expectedSid = (SecurityIdentifier)session.NTAccount.Translate(typeof(SecurityIdentifier));
            Assert.Equal(expectedSid, session.SID);
            if (AccountUtilities.CallerIsLocalSystem)
            {
                // The local system account owns no session of its own, so one it was handed back describes
                // the person signed in there instead - still a real account, just not this one.
                Assert.NotEqual(AccountUtilities.CallerSid, session.SID);
            }
            else if (expectedSid.Equals(AccountUtilities.CallerSid))
            {
                Assert.Equal(AccountUtilities.CallerUsername.Value, session.NTAccount.Value, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(AccountUtilities.CallerIsAdmin || CallerLinkedTokenIsAdministrative(), session.IsLocalAdmin);
            }
        }

        /// <summary>
        /// Verifies that the account name is split into its user and domain parts consistently with the
        /// qualified name, since a client is launched with them separately.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task GetAsync_SplitsTheAccountNameAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Assert
            Assert.Equal($@"{session.DomainName}\{session.UserName}", session.NTAccount.Value, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that the session state flags cannot contradict each other, since callers branch on
        /// them to decide whether there is anybody to prompt.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task GetAsync_ReportsConsistentSessionStateAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Assert: an active session is by definition a valid one, and has nobody disconnected from it
            Assert.Contains(session.ConnectState, EnumValues.Declared<Interop.WTS_CONNECTSTATE_CLASS>());
            if (session.IsActiveUserSession)
            {
                Assert.True(session.IsValidUserSession);
                Assert.Null(session.DisconnectTime);
            }

            // Assert: a client build number is only meaningful alongside a client name
            if (session.ClientName is null)
            {
                Assert.Null(session.ClientBuildNumber);
            }
        }

        /// <summary>
        /// Verifies that the times reported are in the past and plausible, since a deployment decides
        /// whether to defer based on how long somebody has been idle.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task GetAsync_ReportsPlausibleTimesAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Assert
            Assert.True(session.LogonTime <= DateTime.Now, "The session reports having been signed in to in the future.");
            if (session.IdleTime is TimeSpan idle)
            {
                Assert.True(idle >= TimeSpan.Zero, "The session reports a negative idle time.");
            }
            if (session.DisconnectTime is DateTime disconnected)
            {
                Assert.True(disconnected >= session.LogonTime, "The session reports being disconnected before it was signed in to.");
            }
        }

        /// <summary>
        /// Verifies that the caller's session counts as a user's, unless it is the services session or the remote
        /// desktop listener.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task GetAsync_IdentifiesTheConsoleAndServiceSessionsAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Assert: matched exactly as the type itself matches them, so the two cannot drift apart
            bool isWindowStation = session.SessionName is string name
                && (name.Equals("Services", StringComparison.Ordinal) || name.Equals("RDP-Tcp", StringComparison.Ordinal));
            Assert.Equal(!isWindowStation, session.IsUserSession);
        }

        /// <summary>
        /// Verifies that how the session is being reached is described consistently, since a deployment
        /// decides whether it may show something to a person based on it.
        /// </summary>
        /// <remarks>
        /// Nothing asserts which of these the run landed on: a session may be at the machine's own
        /// console, arriving over a remote connection, or neither, and all are valid. What is asserted is
        /// that the descriptions cannot contradict each other - a session cannot be at the console and
        /// reached remotely at the same time, and one reached remotely has a protocol to say so.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task GetAsync_DescribesHowTheSessionIsReachedAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Assert: the two cannot both be true
            Assert.False(session.IsConsoleSession && session.IsRdpSession);

            // Assert: a session reached remotely reports a protocol other than the console's
            Assert.Equal(session.ClientProtocolType is not Interop.WTS_PROTOCOL_TYPE.Console, session.IsRdpSession);

            // Assert: and a client directory is only reported alongside a client that has one
            if (session.ClientDirectory is not null)
            {
                Assert.False(string.IsNullOrWhiteSpace(session.ClientDirectory.FullName));
                Assert.NotNull(session.ClientName);
            }
        }

        /// <summary>
        /// Verifies that a session identifier nothing is using reports nothing rather than failing.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task GetAsync_ReportsNothingForASessionThatDoesNotExistAsync()
        {
            Assert.Null(await SessionInfo.GetAsync(uint.MaxValue).ConfigureAwait(true));
        }

        /// <summary>
        /// Verifies that session zero is not described, since it has no interactive user for a session
        /// description to be about.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task GetAsync_DoesNotDescribeTheServicesSessionAsync()
        {
            Assert.Null(await SessionInfo.GetAsync(0).ConfigureAwait(true));
        }

        /// <summary>
        /// Verifies that enumerating every session reports each one once with a user named. Only the caller's is
        /// marked current.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = "Describing another user's session as an administrator brokers a token and launches a client, which changes the machine.", SkipWhen = nameof(TestEnvironment.IsElevated), SkipType = typeof(TestEnvironment))]
        public async Task GetAsync_EnumeratesEverySessionOnceAsync()
        {
            // Act
            IReadOnlyList<SessionInfo> sessions = await SessionInfo.GetAsync().ConfigureAwait(true);

            // Assert: each session appears once
            Assert.Equal(sessions.Count, sessions.Select(static s => s.SessionId).Distinct().Count());

            // Assert: and every one of them names somebody
            Assert.All(sessions, static session =>
            {
                Assert.False(string.IsNullOrWhiteSpace(session.UserName));
                Assert.NotNull(session.SID);
            });

            // Assert: with exactly one of them being the caller's, where the caller has one at all
            using Process current = Process.GetCurrentProcess();
            Assert.All(sessions.Where(static s => s.IsCurrentSession), session => Assert.Equal((uint)current.SessionId, session.SessionId));
        }

        /// <summary>
        /// Verifies that the description of the session carries over into a user to run as unchanged.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task ToRunAsActiveUser_CarriesOverTheSessionAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Act
            PSADT.Foundation.RunAsActiveUser user = session.ToRunAsActiveUser();

            // Assert
            Assert.Equal(session.NTAccount.Value, user.NTAccount.Value);
            Assert.Equal(session.SID, user.SID);
            Assert.Equal(session.SessionId, user.SessionId);
            Assert.Equal(session.IsLocalAdmin, user.IsLocalAdmin);
        }

        /// <summary>
        /// Verifies that the session describes itself in a form worth putting in a log, since that is
        /// where it ends up.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task ToString_NamesTheUserAndSessionAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Act
            string described = session.ToString();

            // Assert: the user, and the session on a line of its own
            Assert.Contains(session.UserName, described, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"SessionId           : {session.SessionId}{Environment.NewLine}"), described, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that the identity reported for the caller's session resolves to the same account the
        /// framework knows the caller as, so nothing is lost translating between the two forms.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker))]
        public async Task GetAsync_IdentityRoundTripsThroughTheAccountNameAsync()
        {
            // Arrange
            SessionInfo? session = await SessionInfo.GetAsync(AccountUtilities.CallerSessionId).ConfigureAwait(true);
            Assert.SkipWhen(session is null, NoInteractiveUserSkipReason);

            // Act & Assert
            Assert.Equal(session.SID, (SecurityIdentifier)session.NTAccount.Translate(typeof(SecurityIdentifier)));
        }

        /// <summary>
        /// Verifies that a client directory this runtime can't hold as a path counts as not available, rather than failing
        /// the session's description.
        /// </summary>
        /// <remarks>The client picks this value. .NET Framework refuses these paths, and later runtimes keep them.</remarks>
        /// <param name="clientDirectory">The client directory the session reports.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The constructor is deliberately private, so the test reaches it by reflection rather than widening it.")]
        [Theory]
        [InlineData(@"C:\Client|Dir")]
        [InlineData(@"C:\Client\dir:x")]
        public void Constructor_TakesAClientDirectoryThisRuntimeCannotHold(string clientDirectory)
        {
            // Arrange
            ConstructorInfo constructor = Assert.Single(typeof(SessionInfo).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance), static candidate => candidate.GetParameters().Any(static parameter => string.Equals(parameter.Name, "clientDirectory", StringComparison.Ordinal)));
            object?[] arguments = [AccountUtilities.CallerUsername, AccountUtilities.CallerSid, "User", "Domain", 1u, null, WTS_CONNECTSTATE_CLASS.WTSActive, false, false, false, false, true, true, null, DateTime.Now, null, null, null, default(Interop.WTS_PROTOCOL_TYPE), clientDirectory, null];

            // Act
            SessionInfo session = (SessionInfo)constructor.Invoke(arguments);

            // Assert
#if NETFRAMEWORK
            Assert.Null(session.ClientDirectory);
#else
            Assert.Equal(clientDirectory, session.ClientDirectory?.FullName);
#endif
        }

        /// <summary>
        /// The reason a test of the caller's own session is skipped where that session is not described, spelled once.
        /// </summary>
        /// <remarks>A session with no interactive user is not described at all, which is covered separately.</remarks>
        private const string NoInteractiveUserSkipReason = "Requires the caller's session to have an interactive user to describe.";

        /// <summary>
        /// The reason a test of the caller's own session is skipped where describing it would broker a token.
        /// </summary>
        private const string BrokerSkipReason = "Describing a session another account owns as an administrator brokers a token through a scheduled task, which changes the machine.";

        /// <summary>
        /// Works out whether the caller's token is filtered from an administrative one.
        /// </summary>
        /// <returns><see langword="true"/> if the caller's token is limited and its linked token holds Administrators.</returns>
        private static bool CallerLinkedTokenIsAdministrative()
        {
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            if (TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(token, TOKEN_INFORMATION_CLASS.TokenElevationType) is not TOKEN_ELEVATION_TYPE.TokenElevationTypeLimited)
            {
                return false;
            }
            using SafeAccessTokenHandle linked = TokenManager.GetLinkedToken(token);
            return TokenUtilities.IsTokenAdministrative(linked);
        }

        /// <summary>
        /// Works out whether describing the caller's own session would broker a token.
        /// </summary>
        /// <returns><see langword="true"/> for an administrator other than SYSTEM in a session another account owns.</returns>
        private static bool GetCallerSessionNeedsBroker()
        {
            // Only an administrator other than SYSTEM brokers for another account.
            if (!AccountUtilities.CallerIsAdmin || AccountUtilities.CallerIsLocalSystem)
            {
                return false;
            }

            // A session nobody is signed into isn't described at all.
            string? userName = ReadCallerSessionString(WTS_INFO_CLASS.WTSUserName);
            return !string.IsNullOrWhiteSpace(userName) && new NTAccount(ReadCallerSessionString(WTS_INFO_CLASS.WTSDomainName) ?? string.Empty, userName) != AccountUtilities.CallerUsername;
        }

        /// <summary>
        /// Reads a piece of text Windows records for the caller's own session.
        /// </summary>
        /// <param name="infoClass">The piece of text to read.</param>
        /// <returns>The text, or <see langword="null"/> where there is none.</returns>
        private static string? ReadCallerSessionString(WTS_INFO_CLASS infoClass)
        {
            _ = Interop.NativeMethods.WTSQuerySessionInformation(AccountUtilities.CallerSessionId, infoClass, out SafeWtsHandle buffer);
            using (buffer)
            {
                return buffer.ReadNullTerminatedString();
            }
        }

        /// <summary>
        /// Tests that a session's idle time is measured between instants rather than between local times, which a change of
        /// offset between its last input and now would skew.
        /// </summary>
        /// <remarks>
        /// The session is described with the zone half a day behind UTC, and again with it fourteen hours ahead, as clearing the
        /// cache once the machine's zone has changed does. This is nested to keep the class's tests in its file, and in a
        /// collection of its own because every other test would see the zone move.
        /// </remarks>
        [Collection(LocalTimeZoneCollection.Name)]
        public sealed class AcrossAZoneChange
        {
            /// <summary>
            /// Verifies that the session's idle time comes out the same whatever the local zone, as one taken between local times
            /// would not where the offset changed between its last input and now.
            /// </summary>
            /// <remarks>The idle time of the console's own session comes from GetLastInputInfo instead, so this needs the test host
            /// in another session, as a remote one is. <c language="csharp">DateTime.Now</c> keeps the machine's offset where
            /// <c language="csharp">DateTime.FromFileTime</c> takes the moved one, so arithmetic on the two is hours out under one
            /// zone or the other.</remarks>
            /// <returns>A task that represents the asynchronous test.</returns>
            [Fact(Skip = BrokerSkipReason, SkipWhen = nameof(CallerSessionNeedsBroker), SkipType = typeof(SessionInfoTests))]
            public async Task GetAsync_MeasuresIdleTimeWhateverTheLocalZoneAsync()
            {
                // Arrange
                uint sessionId = AccountUtilities.CallerSessionId;
                using CachedLocalTimeZone zone = CachedLocalTimeZone.Begin(CachedLocalTimeZone.Behind);

                // Act
                DateTime before = DateTime.UtcNow;
                DateTime firstInput = GetLastInputTime(sessionId);
                SessionInfo? behind = await SessionInfo.GetAsync(sessionId).ConfigureAwait(true);
                zone.MoveTo(CachedLocalTimeZone.Ahead);
                SessionInfo? ahead = await SessionInfo.GetAsync(sessionId).ConfigureAwait(true);
                DateTime lastInput = GetLastInputTime(sessionId);
                DateTime after = DateTime.UtcNow;

                // Assert: each is bounded by the reads either side
                Assert.SkipWhen(behind is null || ahead is null, NoInteractiveUserSkipReason);
                Assert.SkipWhen(behind.IsConsoleSession, "The console's own session is given its idle time by GetLastInputInfo.");
                Assert.InRange(Assert.NotNull(behind.IdleTime), before - lastInput, after - firstInput);
                Assert.InRange(Assert.NotNull(ahead.IdleTime), before - lastInput, after - firstInput);
            }

            /// <summary>
            /// Gets when the session last had input, as Windows records it.
            /// </summary>
            /// <param name="sessionId">The session to ask about.</param>
            /// <returns>The time of the session's last input, in UTC.</returns>
            private static DateTime GetLastInputTime(uint sessionId)
            {
                _ = Interop.NativeMethods.WTSQuerySessionInformation(sessionId, WTS_INFO_CLASS.WTSSessionInfoEx, out SafeWtsHandle pBuffer);
                using (pBuffer)
                {
                    return DateTime.FromFileTimeUtc(pBuffer.AsReadOnlyStructure<WTSINFOEXW>().Data.WTSInfoExLevel1.LastInputTime);
                }
            }
        }
    }
}
