using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.Security;
using PSADT.Tests.TestHelpers;
using Windows.Win32.Security;
using Xunit;

namespace PSADT.Tests.Security
{
    /// <summary>
    /// Tests the privilege queries against the token this process is running with.
    /// </summary>
    /// <remarks>
    /// Nothing here touches another account's token. Where a privilege is adjusted it is adjusted on this
    /// process's own token, which is discarded when the test host exits, so the machine is unchanged
    /// either way.
    /// <para>
    /// Two privileges anchor the assertions, chosen so that they hold whether or not the run is elevated:
    /// <c language="csharp">SeChangeNotifyPrivilege</c>, which every account holds and which is enabled by default, and
    /// <c language="csharp">SeCreateTokenPrivilege</c>, which is granted to the local system account alone - not to
    /// administrators - and so is absent from any token these tests will see.
    /// </para>
    /// </remarks>
    public sealed class PrivilegeManagerTests
    {
        /// <summary>
        /// Verifies that the caller's privileges are readable and that every one of them maps onto the
        /// enumeration, which is what would break first if Windows added a privilege.
        /// </summary>
        /// <remarks>
        /// The names are read off the token as strings and mapped onto the enumeration by name, so a
        /// privilege the enumeration does not know about would make the whole call throw rather than skip
        /// the one it could not place.
        /// </remarks>
        [Fact]
        public void GetPrivileges_ReadsEveryPrivilegeOnTheToken()
        {
            // Act
            ReadOnlyCollection<SE_PRIVILEGE> privileges = PrivilegeManager.GetPrivileges();

            // Assert
            Assert.NotEmpty(privileges);
            Assert.All(privileges, static privilege => Assert.Contains(privilege, EnumValues.Declared<SE_PRIVILEGE>()));
        }

        /// <summary>
        /// Verifies that filtering by attribute narrows the answer rather than widening it, so a caller
        /// asking only for the enabled privileges cannot be handed a disabled one.
        /// </summary>
        [Fact]
        public void GetPrivileges_FilteringByAttributeNarrowsTheAnswer()
        {
            // Act
            ReadOnlyCollection<SE_PRIVILEGE> all = PrivilegeManager.GetPrivileges();
            ReadOnlyCollection<SE_PRIVILEGE> enabled = PrivilegeManager.GetPrivileges(TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED);

            // Assert
            Assert.All(enabled, privilege => Assert.Contains(privilege, all));
            Assert.True(enabled.Count <= all.Count, "Filtering by attribute reported more privileges than were held.");
        }

        /// <summary>
        /// Verifies that the privilege every account holds is reported as held, which is the one assertion
        /// about privileges that is true for any caller on any machine.
        /// </summary>
        [Fact]
        public void HasPrivilege_ReportsThePrivilegeEveryAccountHolds()
        {
            Assert.True(PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeChangeNotifyPrivilege));
        }

        /// <summary>
        /// Verifies that a privilege no ordinary account is granted is reported as not held.
        /// </summary>
        [Fact(Skip = "The local system account holds this privilege.", SkipWhen = nameof(TestEnvironment.IsLocalSystem), SkipType = typeof(TestEnvironment))]
        public void HasPrivilege_ReportsAPrivilegeTheCallerDoesNotHold()
        {
            Assert.False(PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeCreateTokenPrivilege));
        }

        /// <summary>
        /// Verifies that the set of privileges reported as held matches the set the full listing contains,
        /// so the two ways of asking cannot drift apart.
        /// </summary>
        [Fact]
        public void HasPrivilege_AgreesWithTheFullListing()
        {
            // Arrange
            IReadOnlyList<SE_PRIVILEGE> privileges = PrivilegeManager.GetPrivileges();

            // Act & Assert
            Assert.All(privileges, static privilege => Assert.True(PrivilegeManager.HasPrivilege(privilege), $"{privilege} was listed but reported as not held."));
        }

        /// <summary>
        /// Verifies that a privilege reported as enabled is one the caller holds, since a privilege cannot
        /// be enabled without being present.
        /// </summary>
        [Fact]
        public void IsPrivilegeEnabled_ImpliesThePrivilegeIsHeld()
        {
            // Act & Assert
            Assert.All(
                PrivilegeManager.GetPrivileges().Where(static privilege => IsPrivilegeEnabled(privilege)),
                static privilege => Assert.True(PrivilegeManager.HasPrivilege(privilege), $"{privilege} was reported enabled but not held."));
        }

        /// <summary>
        /// Verifies that the privilege every account holds is enabled, and that asking for it to be
        /// enabled when it already is changes nothing and reports no error.
        /// </summary>
        [Fact]
        public void EnablePrivilegeIfDisabled_IsHarmlessForAnEnabledPrivilege()
        {
            // Arrange: this one is enabled on every token by default
            Assert.True(IsPrivilegeEnabled(SE_PRIVILEGE.SeChangeNotifyPrivilege));

            // Act & Assert
            Assert.Null(Record.Exception(static () => PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeChangeNotifyPrivilege)));
            Assert.True(IsPrivilegeEnabled(SE_PRIVILEGE.SeChangeNotifyPrivilege));
        }

        /// <summary>
        /// Verifies that enabling a privilege a token holds but has disabled leaves it enabled, which is the
        /// path every caller that needs a privilege takes.
        /// </summary>
        /// <remarks>Done on a copy of this process's token with every privilege disabled, leaving the host's own alone.</remarks>
        [Fact]
        public void EnablePrivilege_EnablesAHeldPrivilegeThatIsDisabled()
        {
            // Arrange
            using SafeAccessTokenHandle token = PrivilegeFreeToken.Create();
            Assert.False(HasPrivilege(token, SE_PRIVILEGE.SeChangeNotifyPrivilege, TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED));

            // Act
            EnablePrivilege(token, SE_PRIVILEGE.SeChangeNotifyPrivilege);

            // Assert
            Assert.True(HasPrivilege(token, SE_PRIVILEGE.SeChangeNotifyPrivilege, TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED));
        }

        /// <summary>
        /// Verifies that enabling a privilege the caller does not hold is refused, rather than appearing
        /// to succeed and leaving the caller believing it has a right it does not.
        /// </summary>
        /// <remarks>
        /// This is the failure worth being loud about: <c language="csharp">AdjustTokenPrivileges</c> reports success even
        /// when it could not enable everything it was asked to, so a caller that trusted the return value
        /// would proceed without the right it thinks it has.
        /// </remarks>
        [Fact(Skip = "The local system account holds this privilege.", SkipWhen = nameof(TestEnvironment.IsLocalSystem), SkipType = typeof(TestEnvironment))]
        public void EnablePrivilege_RefusesAPrivilegeTheCallerDoesNotHold()
        {
            _ = Assert.Throws<UnauthorizedAccessException>(static () => EnablePrivilege(SE_PRIVILEGE.SeCreateTokenPrivilege));
        }

        /// <summary>
        /// Verifies that a privilege the caller does not hold is refused by the conditional overload too,
        /// rather than being treated as already satisfied.
        /// </summary>
        [Fact(Skip = "The local system account holds this privilege.", SkipWhen = nameof(TestEnvironment.IsLocalSystem), SkipType = typeof(TestEnvironment))]
        public void EnablePrivilegeIfDisabled_RefusesAPrivilegeTheCallerDoesNotHold()
        {
            _ = Assert.Throws<UnauthorizedAccessException>(static () => PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeCreateTokenPrivilege));
        }

        /// <summary>
        /// Asks the private <c language="csharp">PrivilegeManager.IsPrivilegeEnabled</c> whether a privilege is enabled.
        /// </summary>
        /// <param name="privilege">The privilege to ask about.</param>
        /// <returns>Whether the privilege is enabled for this process.</returns>
        /// <exception cref="InvalidOperationException">Thrown when PrivilegeManager no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, as only the tests call it.")]
        private static bool IsPrivilegeEnabled(SE_PRIVILEGE privilege)
        {
            MethodInfo method = typeof(PrivilegeManager).GetMethod("IsPrivilegeEnabled", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("PrivilegeManager no longer carries IsPrivilegeEnabled for the tests to call.");
            return Invoke(method, privilege) is true;
        }

        /// <summary>
        /// Enables a privilege through the private <c language="csharp">PrivilegeManager.EnablePrivilege</c>, raising what it raises.
        /// </summary>
        /// <param name="privilege">The privilege to enable.</param>
        /// <exception cref="InvalidOperationException">Thrown when PrivilegeManager no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, as only the tests call it.")]
        private static void EnablePrivilege(SE_PRIVILEGE privilege)
        {
            MethodInfo method = typeof(PrivilegeManager).GetMethod("EnablePrivilege", BindingFlags.NonPublic | BindingFlags.Static, binder: null, [typeof(SE_PRIVILEGE)], modifiers: null)
                ?? throw new InvalidOperationException("PrivilegeManager no longer carries EnablePrivilege for the tests to call.");
            _ = Invoke(method, privilege);
        }

        /// <summary>
        /// Enables a privilege on a token through the private <c language="csharp">PrivilegeManager.EnablePrivilege</c>, raising what it
        /// raises.
        /// </summary>
        /// <param name="token">The token to enable it on.</param>
        /// <param name="privilege">The privilege to enable.</param>
        /// <exception cref="InvalidOperationException">Thrown when PrivilegeManager no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, and the tests reach it this way.")]
        private static void EnablePrivilege(SafeAccessTokenHandle token, SE_PRIVILEGE privilege)
        {
            MethodInfo method = typeof(PrivilegeManager).GetMethod("EnablePrivilege", BindingFlags.NonPublic | BindingFlags.Static, binder: null, [typeof(SafeAccessTokenHandle), typeof(SE_PRIVILEGE)], modifiers: null)
                ?? throw new InvalidOperationException("PrivilegeManager no longer carries EnablePrivilege for a token for the tests to call.");
            _ = Invoke(method, token, privilege);
        }

        /// <summary>
        /// Asks the private <c language="csharp">PrivilegeManager.HasPrivilege</c> whether a token holds a privilege with the given attributes.
        /// </summary>
        /// <param name="token">The token to ask about.</param>
        /// <param name="privilege">The privilege to ask about.</param>
        /// <param name="attributes">The attributes it must have.</param>
        /// <returns>Whether the token holds it with those attributes.</returns>
        /// <exception cref="InvalidOperationException">Thrown when PrivilegeManager no longer carries the method.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The method is private, and the tests reach it this way.")]
        private static bool HasPrivilege(SafeAccessTokenHandle token, SE_PRIVILEGE privilege, TOKEN_PRIVILEGES_ATTRIBUTES attributes)
        {
            MethodInfo method = typeof(PrivilegeManager).GetMethod("HasPrivilege", BindingFlags.NonPublic | BindingFlags.Static, binder: null, [typeof(SafeAccessTokenHandle), typeof(SE_PRIVILEGE), typeof(TOKEN_PRIVILEGES_ATTRIBUTES?)], modifiers: null)
                ?? throw new InvalidOperationException("PrivilegeManager no longer carries HasPrivilege for a token for the tests to call.");
            return Invoke(method, token, privilege, attributes) is true;
        }

        /// <summary>
        /// Calls a static method by reflection and rethrows whatever it raised.
        /// </summary>
        /// <param name="method">The method to call.</param>
        /// <param name="arguments">The arguments to pass it.</param>
        /// <returns>Whatever the method returned.</returns>
        private static object? Invoke(MethodInfo method, params object?[] arguments)
        {
            try
            {
                return method.Invoke(obj: null, arguments);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Tests that read this process's own token and need it to stay put while they do.
        /// </summary>
        /// <remarks>
        /// Another test enabling or disabling a privilege between two reads would change the answer.
        /// </remarks>
        [Collection(ProcessTokenCollection.Name)]
        public sealed class WhileTheProcessTokenStaysPut
        {
            /// <summary>
            /// Verifies that the privileges reported as enabled are exactly those the attribute-filtered
            /// listing contains, so a caller can use either and get the same answer.
            /// </summary>
            /// <remarks>Checked both ways round. Every token holds some privileges it hasn't enabled.</remarks>
            [Fact]
            public void IsPrivilegeEnabled_AgreesWithTheFilteredListing()
            {
                // Arrange
                ReadOnlyCollection<SE_PRIVILEGE> enabled = PrivilegeManager.GetPrivileges(TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED);

                // Act & Assert
                Assert.All(enabled, static privilege => Assert.True(IsPrivilegeEnabled(privilege), $"{privilege} was listed as enabled but reported as disabled."));
                Assert.All(PrivilegeManager.GetPrivileges().Except(enabled), static privilege => Assert.False(IsPrivilegeEnabled(privilege), $"{privilege} was left out of the enabled listing but reported as enabled."));
            }
        }
    }
}
