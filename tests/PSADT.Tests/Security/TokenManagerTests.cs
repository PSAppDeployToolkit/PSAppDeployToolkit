using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Foundation;
using PSADT.Security;
using PSADT.Tests.TestHelpers;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.Tests.Security
{
    /// <summary>
    /// Tests opening, duplicating and brokering access tokens.
    /// </summary>
    /// <remarks>
    /// Everything exercised here operates on this process's own token. Duplicating it produces a handle
    /// private to this process which is closed when the test ends, so nothing outlives the run. One test
    /// borrows the local system account's token from Winlogon, impersonated for a single call.
    /// <para>
    /// Brokering another user's token is deliberately not exercised. Doing so registers a scheduled task
    /// to launch a broker as the local system account, which is a change to the machine; and it cannot
    /// succeed on a machine with no second session logged on regardless. What is covered is the refusals,
    /// which are the part that matters: a token handed out in error is a privilege escalation, and the
    /// refusals all happen before any part of the brokering is set in motion.
    /// </para>
    /// <para>
    /// The identity check on the <see cref="RunAsActiveUser"/> entry point falls under the same exclusion.
    /// It compares a token that has already been acquired, so reaching it needs an acquisition that
    /// succeeds, which needs the second session and the broker run that are ruled out above.
    /// </para>
    /// </remarks>
    public sealed class TokenManagerTests
    {
        /// <summary>
        /// Restricts token vending to valid desktop sessions.
        /// </summary>
        /// <param name="session">The requested session identifier.</param>
        /// <param name="expected">Whether the session is valid for vending.</param>
        [Theory]
        [InlineData(5u, true)]
        [InlineData(6u, true)]
        [InlineData(0u, false)]
        [InlineData(uint.MaxValue, false)]
        public void SessionIdIsValidForVending_RequiresValidSession(uint session, bool expected)
        {
            Assert.Equal(expected, TokenManager.SessionIdIsValidForVending(session));
        }

        /// <summary>
        /// Reports acquisition eligibility without acquiring a token, which needs both a vendable session
        /// and a caller with a route to one rather than either on its own.
        /// </summary>
        /// <remarks>
        /// The caller half is a fact about the machine the run landed on, so the expectation is derived
        /// rather than fixed. An unelevated caller has no route at all - no process it may open, no broker
        /// it may start, and no WTS - so every session is refused. An elevated run checks the session half, and
        /// an unelevated run checks the caller half. Only runs of both kinds show the two are combined rather than alternatives.
        /// </remarks>
        /// <param name="session">The requested session.</param>
        /// <param name="vendable">Whether the session itself may be vended.</param>
        [Theory]
        [InlineData(5u, true)]
        [InlineData(6u, true)]
        [InlineData(0u, false)]
        [InlineData(uint.MaxValue, false)]
        public void CanGetUserPrimaryToken_RequiresAVendableSessionAndAnEligibleCaller(uint session, bool vendable)
        {
            Assert.Equal(vendable && TestEnvironment.IsElevated, TokenManager.CanGetUserPrimaryToken(session));
        }

        /// <summary>
        /// Reports the absence of a token rather than raising it, on both entry points.
        /// </summary>
        /// <remarks>
        /// The sessions are ineligible ones, refused before any acquisition is tried. A refusal from acquisition
        /// itself has a test of its own, for an unelevated caller.
        /// </remarks>
        /// <param name="session">The ineligible session.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(0u)]
        [InlineData(uint.MaxValue)]
        public async Task TryGetUserPrimaryTokenAsync_ReportsRefusalAsync(uint session)
        {
            RunAsActiveUser user = new(new NTAccount("TokenValidationTest"), new SecurityIdentifier(WellKnownSidType.NullSid, domainSid: null), session, isLocalAdmin: null);
            using (SafeAccessTokenHandle? token = await TokenManager.TryGetUserPrimaryTokenAsync(session).ConfigureAwait(true))
            {
                Assert.Null(token);
            }
            using (SafeAccessTokenHandle? token = await TokenManager.TryGetUserPrimaryTokenAsync(user).ConfigureAwait(true))
            {
                Assert.Null(token);
            }
        }

        /// <summary>
        /// Reports an unelevated caller's refusal as the absence of a token, on both entry points.
        /// </summary>
        /// <remarks>The session can be vended, leaving the refusal to acquisition itself. An elevated caller would go on to
        /// the broker. Only an unelevated one runs this.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task TryGetUserPrimaryTokenAsync_ReportsAnUnelevatedCallersRefusalAsync()
        {
            Assert.SkipWhen(TestEnvironment.IsElevated, "Requires an unelevated caller, so a refusal can't reach the broker.");
            RunAsActiveUser user = new(new NTAccount("TokenValidationTest"), new SecurityIdentifier(WellKnownSidType.NullSid, domainSid: null), 5u, isLocalAdmin: null);
            using (SafeAccessTokenHandle? token = await TokenManager.TryGetUserPrimaryTokenAsync(5u).ConfigureAwait(true))
            {
                Assert.Null(token);
            }
            using (SafeAccessTokenHandle? token = await TokenManager.TryGetUserPrimaryTokenAsync(user).ConfigureAwait(true))
            {
                Assert.Null(token);
            }
        }

        /// <summary>
        /// Rejects undefined elevation before native acquisition or fallback, on every entry point.
        /// </summary>
        /// <remarks>
        /// The entry point that reports a refusal raises it too. An undefined elevation is a caller error, not a refusal.
        /// Only an unelevated caller runs this. A regression then stops at the administrator check, before the broker.
        /// </remarks>
        /// <param name="value">The undefined enum value.</param>
        /// <param name="session">The requested session.</param>
        [Theory]
        [InlineData(-1, 5u)]
        [InlineData(3, 5u)]
        [InlineData(99, 6u)]
        [InlineData(int.MaxValue, 6u)]
        public async Task GetUserPrimaryTokenAsync_RejectsUndefinedElevationAsync(int value, uint session)
        {
            Assert.SkipWhen(TestEnvironment.IsElevated, "Requires an unelevated caller, so a regression can't reach the broker.");
            ElevatedTokenType elevation = (ElevatedTokenType)value;
            ArgumentOutOfRangeException sessionFailure = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            {
                using SafeAccessTokenHandle token = await TokenManager.GetUserPrimaryTokenAsync(session, elevation).ConfigureAwait(false);
            });
            Assert.Equal("elevatedTokenType", sessionFailure.ParamName);
            Assert.Equal(elevation, sessionFailure.ActualValue);
            RunAsActiveUser user = new(new NTAccount("TokenValidationTest"), new SecurityIdentifier(WellKnownSidType.NullSid, domainSid: null), session, isLocalAdmin: null);
            ArgumentOutOfRangeException userFailure = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            {
                using SafeAccessTokenHandle token = await TokenManager.GetUserPrimaryTokenAsync(user, elevation, uiAccess: true).ConfigureAwait(false);
            });
            Assert.Equal("elevatedTokenType", userFailure.ParamName);
            Assert.Equal(elevation, userFailure.ActualValue);
            ArgumentOutOfRangeException tryFailure = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            {
                using SafeAccessTokenHandle? token = await TokenManager.TryGetUserPrimaryTokenAsync(session, elevation).ConfigureAwait(false);
            });
            Assert.Equal("elevatedTokenType", tryFailure.ParamName);
            Assert.Equal(elevation, tryFailure.ActualValue);
        }

        /// <summary>
        /// Verifies that the current process token opens with the rights that were asked for, and is a
        /// usable handle rather than a sentinel.
        /// </summary>
        [Fact]
        public void GetCurrentProcessToken_OpensAUsableHandle()
        {
            // Act
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);

            // Assert
            Assert.False(token.IsInvalid);
            Assert.False(token.IsClosed);
        }

        /// <summary>
        /// Verifies that duplicating the current token yields a usable primary token, which is what every
        /// process launched on a user's behalf is started with.
        /// </summary>
        [Fact]
        public void GetPrimaryToken_DuplicatesTheCurrentToken()
        {
            // Arrange
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE);

            // Act
            using SafeAccessTokenHandle primary = TokenManager.GetPrimaryToken(token);

            // Assert: a distinct primary token, still describing the same account
            Assert.False(primary.IsInvalid);
            Assert.NotEqual(token.DangerousGetHandle(), primary.DangerousGetHandle());
            Assert.Equal(TOKEN_TYPE.TokenPrimary, TokenUtilities.GetTokenInformation<TOKEN_TYPE>(primary, TOKEN_INFORMATION_CLASS.TokenType));
            Assert.Equal(TokenUtilities.GetTokenSid(token), TokenUtilities.GetTokenSid(primary));
        }

        /// <summary>
        /// Verifies that duplication is refused when the source handle was not opened with the right to be
        /// duplicated, rather than yielding a handle that fails on first use.
        /// </summary>
        [Fact]
        public void GetPrimaryToken_RefusesATokenItMayNotDuplicate()
        {
            // Arrange: opened for reading only
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => TokenManager.GetPrimaryToken(token));
        }

        /// <summary>
        /// Verifies that setting interface access on a duplicated token is refused without the privilege
        /// that Windows requires for it, which no account but the local system holds.
        /// </summary>
        /// <remarks>
        /// Worth its own test because the refusal is the library's, made before the attempt. Windows refuses too,
        /// with ERROR_PRIVILEGE_NOT_HELD, but the library's own refusal names the privilege it lacks.
        /// </remarks>
        [Fact(Skip = "The local system account holds the privilege this refusal depends on.", SkipWhen = nameof(TestEnvironment.IsLocalSystem), SkipType = typeof(TestEnvironment))]
        public void GetPrimaryToken_RefusesInterfaceAccessWithoutThePrivilege()
        {
            // Arrange
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE);

            // Act & Assert
            _ = Assert.Throws<UnauthorizedAccessException>(() => TokenManager.GetPrimaryToken(token, uiAccess: true));
        }

        /// <summary>
        /// Verifies that the highest available token is always produced, whether or not the caller's token
        /// is one half of a split pair.
        /// </summary>
        /// <remarks>
        /// A token has a linked counterpart only where user account control split it: an elevated process
        /// is linked to its filtered token and an unelevated member of the administrators group to its
        /// elevated one, but a process running as an account that was never split has no linked token at
        /// all. The point of this member is that it falls back rather than failing, so the assertion is
        /// that a usable token for the same account comes back either way.
        /// </remarks>
        [Fact]
        public void GetHighestPrimaryToken_FallsBackWhenThereIsNoLinkedToken()
        {
            // Arrange
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE);

            // Act
            using SafeAccessTokenHandle highest = GetHighestPrimaryToken(token);

            // Assert
            Assert.False(highest.IsInvalid);
            Assert.Equal(TokenUtilities.GetTokenSid(token), TokenUtilities.GetTokenSid(highest));
        }

        /// <summary>
        /// Verifies that the token linked to the caller's own is the other half of the same account,
        /// where user account control split it into two.
        /// </summary>
        /// <remarks>
        /// A token has a linked counterpart only where it was split: an elevated process is linked to its
        /// filtered token and an unelevated member of the administrators group to its elevated one. A
        /// process running as an account that was never split has none at all, and asking throws - which
        /// is why this is skipped for a token never split, and why <c language="csharp">TokenManager.GetHighestPrimaryToken</c>
        /// exists to paper over the difference.
        /// <para>
        /// The two halves belong to the same account, so the identifier is what ties them together; what
        /// differs between them is whether they are administrative, which is the whole point of the split.
        /// </para>
        /// </remarks>
        [Fact]
        public void GetLinkedToken_IsTheOtherHalfOfASplitToken()
        {
            // Arrange
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE);
            TOKEN_ELEVATION_TYPE elevationType = SkipUnlessSplit(token);

            // Act
            using SafeAccessTokenHandle linked = TokenManager.GetLinkedToken(token);

            // Assert
            Assert.False(linked.IsInvalid);
            Assert.Equal(TokenUtilities.GetTokenSid(token), TokenUtilities.GetTokenSid(linked));
            Assert.Equal(TokenUtilities.GetTokenSessionId(token), TokenUtilities.GetTokenSessionId(linked));
            Assert.Equal(elevationType is TOKEN_ELEVATION_TYPE.TokenElevationTypeFull ? TOKEN_ELEVATION_TYPE.TokenElevationTypeLimited : TOKEN_ELEVATION_TYPE.TokenElevationTypeFull, TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(linked, TOKEN_INFORMATION_CLASS.TokenElevationType));
        }

        /// <summary>
        /// Verifies that the linked token can be turned into a usable primary one, which is the form a
        /// process is actually started with.
        /// </summary>
        /// <remarks>
        /// Only a caller with SeTcbPrivilege enabled is handed the linked token as a primary one; any other
        /// is handed an identification-level copy, which cannot be made primary. In practice that is the
        /// local system account, whose own token is never split, asking for a user's. So this host asks for
        /// its own split token's other half while impersonating that account, as the kernel checks the token
        /// the thread acts with.
        /// </remarks>
        [Fact]
        public void GetLinkedPrimaryToken_ProducesAUsableTokenForTheSameAccount()
        {
            // Arrange
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE);
            _ = SkipUnlessSplit(token);
            Assert.SkipUnless(TestEnvironment.IsElevated, "Requires elevation, to borrow the local system account's token from Winlogon.");
            using SafeAccessTokenHandle localSystem = GetLocalSystemImpersonationToken();

            // Act
            using SafeAccessTokenHandle primary = WindowsIdentity.RunImpersonated(localSystem, () => TokenManager.GetLinkedPrimaryToken(token));

            // Assert
            Assert.False(primary.IsInvalid);
            Assert.Equal(TokenUtilities.GetTokenSid(token), TokenUtilities.GetTokenSid(primary));
            Assert.Equal(TOKEN_TYPE.TokenPrimary, TokenUtilities.GetTokenInformation<TOKEN_TYPE>(primary, TOKEN_INFORMATION_CLASS.TokenType));
            Assert.Equal(TOKEN_ELEVATION_TYPE.TokenElevationTypeLimited, TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(primary, TOKEN_INFORMATION_CLASS.TokenElevationType));
        }

        /// <summary>
        /// Verifies that a caller without SeTcbPrivilege enabled is refused a primary token from the linked
        /// one, as it is handed only an identification-level copy of it.
        /// </summary>
        /// <remarks>
        /// That refusal is what <c language="csharp">TokenManager.GetHighestPrimaryToken</c> falls back from, for every
        /// caller but one with that privilege.
        /// </remarks>
        [Fact]
        public void GetLinkedPrimaryToken_RefusesACallerWithoutSeTcbPrivilege()
        {
            // Arrange
            using SafeAccessTokenHandle token = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE);
            _ = SkipUnlessSplit(token);
            Assert.SkipWhen(PrivilegeManager.GetPrivileges(TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED).Contains(Interop.SE_PRIVILEGE.SeTcbPrivilege), "Requires a caller without SeTcbPrivilege enabled.");

            // Act
            Win32Exception refusal = Assert.Throws<Win32Exception>(() =>
            {
                using SafeAccessTokenHandle primary = TokenManager.GetLinkedPrimaryToken(token);
            });

            // Assert
            Assert.Equal((int)WIN32_ERROR.ERROR_BAD_IMPERSONATION_LEVEL, refusal.NativeErrorCode);
        }

        /// <summary>
        /// Rejects invalid sessions before elevation or caller validation on both entry points.
        /// </summary>
        /// <param name="session">The invalid session identifier.</param>
        /// <param name="elevation">The requested elevation, including an undefined value.</param>
        [Theory]
        [InlineData(0u, ElevatedTokenType.None)]
        [InlineData(uint.MaxValue, ElevatedTokenType.None)]
        [InlineData(0u, (ElevatedTokenType)99)]
        [InlineData(uint.MaxValue, (ElevatedTokenType)99)]
        public async Task GetUserPrimaryTokenAsync_RejectsInvalidSessionFirstAsync(uint session, ElevatedTokenType elevation)
        {
            ArgumentOutOfRangeException sessionFailure = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            {
                using SafeAccessTokenHandle token = await TokenManager.GetUserPrimaryTokenAsync(session, elevation).ConfigureAwait(false);
            });
            Assert.Equal("sessionId", sessionFailure.ParamName);
            Assert.Equal(session, sessionFailure.ActualValue);
            RunAsActiveUser user = new(new NTAccount("TokenValidationTest"), new SecurityIdentifier(WellKnownSidType.NullSid, domainSid: null), session, isLocalAdmin: null);
            ArgumentOutOfRangeException userFailure = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            {
                using SafeAccessTokenHandle token = await TokenManager.GetUserPrimaryTokenAsync(user, elevation, uiAccess: true).ConfigureAwait(false);
            });
            Assert.Equal("sessionId", userFailure.ParamName);
            Assert.Equal(session, userFailure.ActualValue);
        }

        /// <summary>
        /// Verifies that an unelevated caller cannot acquire another user's token through either entry point.
        /// </summary>
        /// <remarks>
        /// Only meaningful unelevated, and safe only unelevated: the refusal for a caller that is not an
        /// administrator occurs before acquisition for valid arguments, so nothing is launched.
        /// </remarks>
        [Fact(Skip = "Requires an unelevated caller.", SkipWhen = nameof(TestEnvironment.IsElevated), SkipType = typeof(TestEnvironment))]
        public async Task GetUserPrimaryTokenAsync_RefusesAnUnelevatedCallerAsync()
        {
            _ = await Assert.ThrowsAsync<UnauthorizedAccessException>(static async () =>
            {
                using SafeAccessTokenHandle token = await TokenManager.GetUserPrimaryTokenAsync(1).ConfigureAwait(false);
            });
            RunAsActiveUser user = new(new NTAccount("TokenValidationTest"), new SecurityIdentifier(WellKnownSidType.NullSid, domainSid: null), 1, isLocalAdmin: null);
            _ = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
            {
                using SafeAccessTokenHandle token = await TokenManager.GetUserPrimaryTokenAsync(user).ConfigureAwait(false);
            });
        }

        /// <summary>
        /// Verifies that the broker is refused at once where its launcher is not on disk, rather than its task registered and
        /// waited on until the connection times out.
        /// </summary>
        /// <remarks>
        /// This test host carries the client/server executables, so the call is made from 32-bit Windows PowerShell with a copy
        /// of this build's assemblies alone, in a folder named as the module names it. Only an elevated caller reaches the broker.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        [Fact(Skip = "Requires 32-bit Windows PowerShell beside a 64-bit .NET Framework test host.", SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task GetUserPrimaryTokenViaBrokerAsync_RefusesAtOnceWithoutItsLauncherAsync()
        {
            // Arrange: this build's assemblies without the executables
            Assert.SkipUnless(TestEnvironment.IsElevated, "Requires elevation, as only an administrator reaches the broker.");
            using TempDirectory directory = new();
            string build = Directory.CreateDirectory(directory.GetPath("net472")).FullName;
            foreach (string assembly in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
            {
                File.Copy(assembly, Path.Join(build, Path.GetFileName(assembly)));
            }

            // Act
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync("""
                    $psadt = [System.AppDomain]::CurrentDomain.GetAssemblies().Where({ $_.GetName().Name -eq 'PSADT' }, 'First')[0]
                    $broker = $psadt.GetType('PSADT.Security.TokenManager', $true).GetMethod('GetUserPrimaryTokenViaBrokerAsync', [System.Reflection.BindingFlags]'NonPublic, Static')
                    $task = $broker.Invoke($null, @([System.UInt32](Get-Process -Id $PID).SessionId, [PSADT.Security.ElevatedTokenType]::None, $false))

                    # Wait on any task it starts, letting a started broker remove its scheduled task.
                    $null = $task.GetAwaiter().GetResult()
                    """, build).ConfigureAwait(true);

            // Assert: refused before any task is registered, by the launcher's own message
            Assert.Equal(typeof(InvalidOperationException).FullName, result.ExceptionType);
            Assert.Contains("isn't there", result.StandardOutput, StringComparison.Ordinal);
        }

        /// <summary>
        /// Gets the local system account's token from this session's Winlogon, duplicated as one a thread can impersonate.
        /// </summary>
        /// <remarks>Winlogon's process and token grant administrators this access, so an elevated host needs no privilege enabled.</remarks>
        /// <returns>An impersonation token for the local system account.</returns>
        private static SafeAccessTokenHandle GetLocalSystemImpersonationToken()
        {
            Process[] winlogons = Process.GetProcessesByName("winlogon");
            try
            {
                Process winlogon = winlogons.Single(static process => (uint)process.SessionId == AccountUtilities.CallerSessionId);
                using SafeProcessHandle hWinlogon = Interop.NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, (uint)winlogon.Id);
                _ = Interop.NativeMethods.OpenProcessToken(hWinlogon, TOKEN_ACCESS_MASK.TOKEN_DUPLICATE | TOKEN_ACCESS_MASK.TOKEN_QUERY, out SafeAccessTokenHandle localSystem);
                using (localSystem)
                {
                    _ = Interop.NativeMethods.DuplicateTokenEx(localSystem, TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_DUPLICATE | TOKEN_ACCESS_MASK.TOKEN_IMPERSONATE, lpTokenAttributes: null, SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation, TOKEN_TYPE.TokenImpersonation, out SafeAccessTokenHandle impersonation);
                    return impersonation;
                }
            }
            finally
            {
                foreach (Process process in winlogons)
                {
                    process.Dispose();
                }
            }
        }

        /// <summary>
        /// Gets the highest available primary token through the private <c language="csharp">TokenManager.GetHighestPrimaryToken</c>.
        /// </summary>
        /// <param name="tokenHandle">The token to start from.</param>
        /// <returns>The primary token, which the caller must dispose of.</returns>
        /// <exception cref="InvalidOperationException">Thrown when TokenManager no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, as only the tests call it.")]
        private static SafeAccessTokenHandle GetHighestPrimaryToken(SafeAccessTokenHandle tokenHandle)
        {
            MethodInfo method = typeof(TokenManager).GetMethod("GetHighestPrimaryToken", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("TokenManager no longer carries GetHighestPrimaryToken for the tests to call.");
            try
            {
                return (SafeAccessTokenHandle?)method.Invoke(obj: null, [tokenHandle, false]) ?? throw new InvalidOperationException("GetHighestPrimaryToken returned no token.");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Skips the test unless user account control split the given token.
        /// </summary>
        /// <remarks>Judged from the token's elevation type rather than from whether asking for its other half throws, so
        /// that a call failing for a token that was split fails the test instead of quietly passing it.</remarks>
        /// <param name="token">The token, opened for query.</param>
        /// <returns>The token's elevation type, which is one of the two a split token has.</returns>
        private static TOKEN_ELEVATION_TYPE SkipUnlessSplit(SafeAccessTokenHandle token)
        {
            TOKEN_ELEVATION_TYPE elevationType = TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(token, TOKEN_INFORMATION_CLASS.TokenElevationType);
            Assert.SkipWhen(elevationType is TOKEN_ELEVATION_TYPE.TokenElevationTypeDefault, "Requires a token user account control split, as one never split has no other half.");
            return elevationType;
        }
    }
}
