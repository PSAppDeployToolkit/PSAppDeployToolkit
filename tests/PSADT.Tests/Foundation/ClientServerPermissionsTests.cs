using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.FileSystem;
using PSADT.Foundation;
using PSADT.Interop;
using PSADT.Security;
using PSADT.Tests.TestHelpers;
using Windows.Win32.Security;
using Xunit;

namespace PSADT.Tests.Foundation
{
    /// <summary>
    /// Tests granting a user the access they need to the client executables.
    /// </summary>
    /// <remarks>
    /// Remediation tests of the module's own directory cover only the cases that find the access already in place,
    /// never its repair. Repairing the directory rewrites its access control, which is a change to the machine that
    /// would outlive the test run and could not be put back accurately - the access it replaces is
    /// whatever the site's own policy left there. Each of those tests therefore asserts up front that the
    /// caller already reaches the client, and skips rather than reaching the repair. One test repairs a file
    /// of its own instead.
    /// <para>
    /// The tests that ask after someone other than the caller are unelevated, which is the only way to do so
    /// without a token being brokered: brokering registers a scheduled task running as the local system
    /// account, which is another change to the machine. That gate is also what makes their refusals
    /// observable, since brokering refuses an unelevated caller before it registers anything. The caller's own
    /// access needs no gate, as it is tested with the caller's own token and so brokers nothing.
    /// </para>
    /// <para>
    /// Remediating a user by identifier alone - the path taken for a user with no session of their own -
    /// is deliberately not covered. It builds an authorization context from the identifier, which cannot
    /// be done for an Entra-joined machine's accounts: there is no domain to expand their group
    /// membership against, and the attempt fails rather than answering.
    /// </para>
    /// </remarks>
    public sealed class ClientServerPermissionsTests
    {
        /// <summary>
        /// The reason a test is skipped when the caller cannot already reach the client.
        /// </summary>
        private const string ClientAccessRequired = "Requires the client/server executables alongside the test assembly, already reachable by the caller.";

        /// <summary>
        /// The reason a test is skipped when the caller is elevated.
        /// </summary>
        private const string UnelevatedRequired = "Requires an unelevated caller, for which no token is brokered.";

        /// <summary>
        /// Whether remediation's token for the caller already reaches every client/server file, which every test here assumes.
        /// </summary>
        /// <remarks>
        /// Asked of the caller's token rather than their identifier, for the same reason the identifier path is not covered at
        /// all. Short-circuits on the presence check because listing the files throws when they are missing.
        /// </remarks>
        private static readonly bool CallerReachesTheClient = TestEnvironment.ClientServerExecutablesPresent && CallerReachesTheClientImpl();

        /// <summary>
        /// Verifies that the answer for the computer account matches its rights over the client/server files, and that
        /// asking leaves their access control untouched.
        /// </summary>
        /// <remarks>
        /// Uses the effective rights actually granted rather than assuming the checkout grants access. A computer outside
        /// a domain has no such account, and the answer is then false. Unlike remediation, this check never brokers a
        /// token or repairs permissions. Every file of the build carries the same rights. Needing all of them rather than
        /// any goes untested.
        /// </remarks>
        [Fact(Skip = "Requires the client/server executables alongside the test assembly.", SkipUnless = nameof(TestEnvironment.ClientServerExecutablesPresent), SkipType = typeof(TestEnvironment))]
        public void SystemAccountHasAccess_RequiresReadAndExecuteOnEveryFileWithoutChangingAccessControl()
        {
            // Arrange
            FileInfo[] files = ClientServerUtilities.ClientServerDirectory.GetFiles("*", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            SecurityIdentifier? computer = null;
            try
            {
                computer = (SecurityIdentifier)new NTAccount(Environment.MachineName + "$").Translate(typeof(SecurityIdentifier));
            }
            catch (IdentityNotMappedException)
            {
                // This computer is outside a domain.
            }
            FileSystemRights granted = computer is null ? 0 : FileSystemRights.ReadAndExecute;
            Dictionary<FileInfo, string> accessControl = [];
            foreach (FileInfo file in files)
            {
                if (computer is not null)
                {
                    granted &= FileSystemUtilities.GetEffectiveAccess(file, computer, FileSystemRights.ReadAndExecute);
                }
                accessControl.Add(file, FileSystemUtilities.GetAccessControl(file, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            }

            // Act
            bool actual = ClientServerPermissions.SystemAccountHasAccess();

            // Assert
            Assert.Equal((granted & FileSystemRights.ReadAndExecute) is FileSystemRights.ReadAndExecute, actual);
            foreach (KeyValuePair<FileInfo, string> entry in accessControl)
            {
                Assert.Equal(entry.Value, FileSystemUtilities.GetAccessControl(entry.Key, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            }
        }

        /// <summary>
        /// Verifies that a token is not brokered when neither acquisition route is eligible, and that
        /// the caller is told so rather than being left to wait on a broker that cannot start.
        /// </summary>
        /// <remarks>
        /// The regression this exists for: the target being someone other than the caller used to send the
        /// code brokering regardless of whether brokering was available, which on a module installed to a
        /// network path meant waiting out a scheduled task the local system account could never start.
        /// <para>
        /// Session zero is ineligible for process-token acquisition, and the unelevated caller cannot
        /// broker a token. The caller's real account is retained so only session eligibility changes.
        /// </para>
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task RemediateAsync_RefusesSessionWhenNoAcquisitionRouteIsEligibleAsync()
        {
            // Arrange
            Assert.SkipUnless(CallerReachesTheClient, ClientAccessRequired);
            Assert.SkipUnless(!TestEnvironment.IsElevated, UnelevatedRequired);
            Assert.SkipUnless(AccountUtilities.CallerSessionId is not 0, "Requires an interactive caller session.");
            RunAsActiveUser otherSession = new(AccountUtilities.CallerUsername, AccountUtilities.CallerSid, 0, AccountUtilities.CallerIsAdmin);

            // Act & Assert
            _ = await Assert.ThrowsAsync<NotSupportedException>(() => ClientServerPermissions.RemediateAsync(otherSession).AsTask()).ConfigureAwait(true);
        }

        /// <summary>
        /// Refuses another user on a perfectly good session when the caller has no route to a token.
        /// </summary>
        /// <remarks>
        /// The companion to the session case above, holding the session valid and varying the caller
        /// instead: eligibility is the conjunction of the two, so a run that only ever refused an
        /// ineligible session would leave half of it unasserted.
        /// <para>
        /// This used to expect the refusal to come out of acquisition itself, because a valid session
        /// alone was enough to send the code brokering and the administrator check inside it was what
        /// turned the caller away. Eligibility is now settled before anything is attempted, which is the
        /// point of the change and is why this can no longer assert on the identity check: that needs a
        /// token to have been acquired, so it is reachable only with a second session logged on and a
        /// broker allowed to run, and a test may arrange neither.
        /// </para>
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task RemediateAsync_RefusesAnotherUserWhenTheCallerHasNoTokenRouteAsync()
        {
            Assert.SkipUnless(CallerReachesTheClient, ClientAccessRequired);
            Assert.SkipUnless(!TestEnvironment.IsElevated, UnelevatedRequired);
            Assert.SkipUnless(AccountUtilities.CallerSessionId is not (0 or uint.MaxValue), "Requires an interactive caller session.");
            RunAsActiveUser mismatchedUser = new(AccountUtilities.CallerUsername,
                new SecurityIdentifier(WellKnownSidType.NullSid, domainSid: null), AccountUtilities.CallerSessionId, AccountUtilities.CallerIsAdmin);

            _ = await Assert.ThrowsAsync<NotSupportedException>(() => ClientServerPermissions.RemediateAsync(mismatchedUser).AsTask()).ConfigureAwait(true);
        }

        /// <summary>
        /// Verifies that the caller's own access is tested with the caller's own token, which needs no
        /// brokering and is exact for the session actually running.
        /// </summary>
        /// <remarks>
        /// Without the TCB privilege, an elevated caller's linked token is an identification token. That is measured
        /// rather than documented. A brokered token is a primary one.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task RemediateAsync_AcceptsTheCallerWithoutBrokeringAsync()
        {
            // Arrange
            Assert.SkipUnless(CallerReachesTheClient, ClientAccessRequired);

            // Act
            await ClientServerPermissions.RemediateAsync(AccountUtilities.CallerRunAsActiveUser).ConfigureAwait(true);
            using SafeAccessTokenHandle? token = await GetEffectiveAccessTokenAsync(AccountUtilities.CallerRunAsActiveUser).ConfigureAwait(true);

            // Assert: a token of the same kind from the same logon
            Assert.NotNull(token);
            using SafeAccessTokenHandle expected = GetRemediationToken();
            TOKEN_STATISTICS used = TokenUtilities.GetTokenInformation<TOKEN_STATISTICS>(token, TOKEN_INFORMATION_CLASS.TokenStatistics);
            TOKEN_STATISTICS own = TokenUtilities.GetTokenInformation<TOKEN_STATISTICS>(expected, TOKEN_INFORMATION_CLASS.TokenStatistics);
            Assert.Equal(own.TokenType, used.TokenType);
            Assert.Equal(own.AuthenticationId, used.AuthenticationId);

            // The very same token where it is the process's own
            if (own.TokenType is TOKEN_TYPE.TokenPrimary)
            {
                Assert.Equal(own.TokenId, used.TokenId);
            }
        }

        /// <summary>
        /// Verifies that an extra path which does not exist is named as missing, rather than being silently
        /// skipped or reported as an access failure.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task RemediateAsync_RefusesAnExtraPathThatDoesNotExistAsync()
        {
            // Arrange
            Assert.SkipUnless(CallerReachesTheClient, ClientAccessRequired);
            FileInfo missing = new(Path.Join(Path.GetTempPath(), "PSADT.Tests.NoSuchAsset.png"));

            // Act
            FileNotFoundException ex = await Assert.ThrowsAsync<FileNotFoundException>(() => ClientServerPermissions.RemediateAsync(AccountUtilities.CallerRunAsActiveUser, [missing]).AsTask()).ConfigureAwait(true);

            // Assert
            Assert.Equal(missing.FullName, ex.FileName);
        }

        /// <summary>
        /// Verifies that access control is left exactly as it was found when the access asked for is
        /// already held, which is the case every run on a healthy machine takes.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task RemediateAsync_LeavesAccessControlUntouchedWhenAccessIsAlreadyHeldAsync()
        {
            // Arrange
            Assert.SkipUnless(CallerReachesTheClient, ClientAccessRequired);
            FileInfo probe = ClientServerUtilities.ClientCompatiblePath;
            string before = FileSystemUtilities.GetAccessControl(probe, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);

            // Act
            await ClientServerPermissions.RemediateAsync(AccountUtilities.CallerRunAsActiveUser).ConfigureAwait(true);

            // Assert
            Assert.Equal(before, FileSystemUtilities.GetAccessControl(probe, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        }

        /// <summary>
        /// Verifies that the caller's access is answered from their own token rather than their identifier, whatever
        /// their elevation.
        /// </summary>
        /// <remarks>
        /// The extra file grants read and execute to the caller's logon identifier alone, which only a token carries, so
        /// an answer worked out from the identifier would find no access and repair the file.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task RemediateAsync_AnswersTheCallerFromTheirTokenRatherThanTheirIdentifierAsync()
        {
            // Arrange
            Assert.SkipUnless(CallerReachesTheClient, ClientAccessRequired);
            using SafeAccessTokenHandle token = GetRemediationToken();
            SecurityIdentifier? logonSid = GetLogonSid(token);
            Assert.SkipUnless(logonSid is not null, "Requires a caller whose token carries a logon identifier.");
            using TempDirectory temp = new();
            FileInfo extra = new(temp.WriteFile("logon-only.txt", "contents"));
            FileSecurity logonOnly = new();
            logonOnly.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            logonOnly.AddAccessRule(new(logonSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            FileSystemUtilities.SetAccessControl(extra, logonOnly);
            string before = FileSystemUtilities.GetAccessControl(extra, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);

            // Act
            await ClientServerPermissions.RemediateAsync(AccountUtilities.CallerRunAsActiveUser, [extra]).ConfigureAwait(true);

            // Assert
            Assert.Equal(before, FileSystemUtilities.GetAccessControl(extra, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        }

        /// <summary>
        /// Verifies that an elevated caller's access is answered from the limited token its clients can run with.
        /// </summary>
        /// <remarks>The extra file grants read and execute to Administrators alone, as Intune's content cache does. The
        /// elevated token holds that and the limited one doesn't, so only an answer from the limited one repairs the file.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task RemediateAsync_AnswersAnElevatedCallerFromItsLimitedTokenAsync()
        {
            // Arrange
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            Assert.SkipUnless(TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(token, TOKEN_INFORMATION_CLASS.TokenElevationType) is TOKEN_ELEVATION_TYPE.TokenElevationTypeFull, "Requires an elevated caller whose token is split.");
            Assert.SkipUnless(CallerReachesTheClient, ClientAccessRequired);
            using SafeAccessTokenHandle limited = TokenManager.GetLinkedToken(token);
            using TempDirectory temp = new();
            FileInfo extra = new(temp.WriteFile("administrators-only.txt", "contents"));
            FileSecurity administratorsOnly = new();
            administratorsOnly.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            administratorsOnly.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, domainSid: null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            administratorsOnly.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null), FileSystemRights.FullControl, AccessControlType.Allow));
            FileSystemUtilities.SetAccessControl(extra, administratorsOnly);
            Assert.False(FileSystemUtilities.TestEffectiveAccess(extra, limited, FileSystemRights.ReadAndExecute));

            // Act
            await ClientServerPermissions.RemediateAsync(AccountUtilities.CallerRunAsActiveUser, [extra]).ConfigureAwait(true);

            // Assert
            Assert.True(FileSystemUtilities.TestEffectiveAccess(extra, limited, FileSystemRights.ReadAndExecute));
        }

        /// <summary>
        /// Gets the token remediation tests a user's access with, from the private method that picks it.
        /// </summary>
        /// <param name="runAsActiveUser">The user whose token is wanted.</param>
        /// <returns>The token, or <see langword="null"/> where none can be had.</returns>
        /// <exception cref="InvalidOperationException">Thrown when ClientServerPermissions no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, and which token it picks is what the test checks.")]
        private static async Task<SafeAccessTokenHandle?> GetEffectiveAccessTokenAsync(RunAsActiveUser runAsActiveUser)
        {
            MethodInfo method = typeof(ClientServerPermissions).GetMethod("GetEffectiveAccessTokenAsync", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("ClientServerPermissions no longer carries GetEffectiveAccessTokenAsync for the tests to call.");
            return method.Invoke(obj: null, [runAsActiveUser, ElevatedTokenType.None]) is ValueTask<SafeAccessTokenHandle> pending
                ? await pending.ConfigureAwait(true)
                : throw new InvalidOperationException("GetEffectiveAccessTokenAsync no longer hands back a token.");
        }

        /// <summary>
        /// Determines whether remediation's token for the caller reaches every client/server file.
        /// </summary>
        /// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
        private static bool CallerReachesTheClientImpl()
        {
            using SafeAccessTokenHandle token = GetRemediationToken();
            return ReachesEveryClientServerFile(token);
        }

        /// <summary>
        /// Opens the token remediation tests the caller with, as <see cref="ClientServerPermissions"/> chooses it.
        /// </summary>
        /// <remarks>An elevated caller is tested with its limited token.</remarks>
        /// <returns>The token, which the caller must dispose of.</returns>
        private static SafeAccessTokenHandle GetRemediationToken()
        {
            SafeAccessTokenHandle? token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            try
            {
                if (TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(token, TOKEN_INFORMATION_CLASS.TokenElevationType) is not TOKEN_ELEVATION_TYPE.TokenElevationTypeFull)
                {
                    SafeAccessTokenHandle res = token;
                    token = null;
                    return res;
                }
                return TokenManager.GetLinkedToken(token);
            }
            finally
            {
                token?.Dispose();
            }
        }

        /// <summary>
        /// Determines whether a token reaches every file remediation checks, so remediating with it repairs none of them.
        /// </summary>
        /// <param name="token">The token to check with.</param>
        /// <returns><see langword="true"/> if it reaches them all; otherwise, <see langword="false"/>.</returns>
        private static bool ReachesEveryClientServerFile(SafeAccessTokenHandle token)
        {
            return Array.TrueForAll(ClientServerUtilities.ClientServerDirectory.GetFiles("*", SearchOption.AllDirectories), file => FileSystemUtilities.TestEffectiveAccess(file, token, FileSystemRights.ReadAndExecute));
        }

        /// <summary>
        /// Reads the logon identifier out of a token's groups.
        /// </summary>
        /// <param name="token">The token to read, opened for querying.</param>
        /// <returns>The logon identifier, or <see langword="null"/> if the token carries none.</returns>
        private static SecurityIdentifier? GetLogonSid(SafeAccessTokenHandle token)
        {
            // A TOKEN_GROUPS holds its count, then its groups from the next pointer-aligned offset.
            const uint SE_GROUP_LOGON_ID = 0xC0000000;
            _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenGroups, TokenInformation: null, out uint length);
            Span<byte> buffer = stackalloc byte[(int)length];
            _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenGroups, buffer, out _);
            int count = MemoryMarshal.Read<int>(buffer);
            for (int i = 0; i < count; i++)
            {
                ref readonly SID_AND_ATTRIBUTES group = ref buffer[(IntPtr.Size + (i * Unsafe.SizeOf<SID_AND_ATTRIBUTES>()))..].AsReadOnlyStructure<SID_AND_ATTRIBUTES>();
                if ((group.Attributes & SE_GROUP_LOGON_ID) == SE_GROUP_LOGON_ID)
                {
                    return group.Sid.ToSecurityIdentifier();
                }
            }
            return null;
        }
    }
}
