using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.FileSystem;
using PSADT.Security;
using Windows.Win32.Security;

namespace PSADT.Foundation
{
    /// <summary>
    /// Provides functionality to ensure that the specified user has the necessary file system permissions to access and execute the client/server assemblies.
    /// </summary>
    internal static class ClientServerPermissions
    {
        /// <summary>
        /// Ensures that the specified user has the required file system permissions for a set of file paths.
        /// </summary>
        /// <remarks>This method verifies and, if necessary, updates the file system permissions for the
        /// specified user on the provided file paths. If the user already has the required permissions, no changes are
        /// made.</remarks>
        /// <param name="runAsActiveUser">The user for whom the file system permissions will be remediated. This parameter cannot be <see
        /// langword="null"/>.</param>
        /// <param name="extraPaths">An optional list of additional file paths to include in the remediation process. All paths must point to
        /// existing files.</param>
        /// <param name="elevatedTokenType">An optional parameter specifying the type of elevated token to use when checking permissions.
        /// The default value is <see cref="ElevatedTokenType.None"/>.</param>
        /// <exception cref="FileNotFoundException">Thrown if any path in <paramref name="extraPaths"/> or the default assemblies does not exist.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the permissions cannot be modified for any path due to insufficient privileges or if the file is located on a network share.</exception>
        /// <exception cref="NotSupportedException">Thrown if <paramref name="runAsActiveUser"/> is another user whose session token cannot be brokered, as a client cannot be launched for them either.</exception>
        internal static async ValueTask RemediateAsync(RunAsActiveUser runAsActiveUser, IReadOnlyList<FileInfo>? extraPaths = null, ElevatedTokenType elevatedTokenType = ElevatedTokenType.None)
        {
            // Test the user's access with their token where one can be had, and with their identifier where one can't.
            // Only a user with no session of their own legitimately has no token; for anyone else its absence means the
            // brokering was refused, and nothing could use the answer anyway as launching a client for them needs it too.
            using SafeAccessTokenHandle? hPrimaryToken = await GetEffectiveAccessTokenAsync(runAsActiveUser, elevatedTokenType).ConfigureAwait(false);
            if (hPrimaryToken is null && runAsActiveUser.SessionId != uint.MaxValue)
            {
                throw new NotSupportedException("Cannot remediate another user's session as their token cannot be brokered in this execution context.");
            }
            Func<FileInfo, bool> testEffectiveAccess = hPrimaryToken is null
                ? (path) => FileSystemUtilities.TestEffectiveAccess(path, runAsActiveUser.SID, _requiredPermissions)
                : (path) => FileSystemUtilities.TestEffectiveAccess(path, hPrimaryToken, _requiredPermissions);

            // Test each individual file and remediate ACLs as required, using the minimum read/execute we require.
            FileSystemAccessRule fileSystemAccessRule = new(runAsActiveUser.SID, _requiredPermissions, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow);
            foreach (FileInfo path in extraPaths?.Count > 0 ? _assemblies.Concat(extraPaths) : _assemblies)
            {
                if (!path.Exists)
                {
                    throw new FileNotFoundException($"The system could not find file [{path.FullName}] as it does not exist.", path.FullName);
                }
                try
                {
                    if (testEffectiveAccess(path))
                    {
                        continue;
                    }
                }
                catch (FileNotFoundException ex)
                {
                    throw new FileNotFoundException($"The Win32 API call could not find file [{path.FullName}] as it does not exist.", path.FullName, ex);
                }
                FileSecurity fileSecurity = FileSystemUtilities.GetAccessControl(path, AccessControlSections.Access);
                fileSecurity.AddAccessRule(fileSystemAccessRule);
                try
                {
                    FileSystemUtilities.SetAccessControl(path, fileSecurity);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
                {
                    throw new InvalidOperationException($"Failed to grant [{runAsActiveUser.NTAccount}] the permissions [{_requiredPermissions}] to file [{path.FullName}]. This can occur when the caller can't modify permissions, such as when the file is located on a network share.", ex);
                }
            }
        }

        /// <summary>
        /// Determines whether the Local System account has the required file system permissions for all client/server assembly
        /// files on a network path, where it reaches them as this computer's account.
        /// </summary>
        /// <remarks>A computer outside a domain has no account there, so the answer is false.</remarks>
        /// <returns>True if the computer account has the required permissions; otherwise, false.</returns>
        internal static bool SystemAccountHasAccess()
        {
            return GetComputerAccountSid() is SecurityIdentifier computer && _assemblies.All(path => FileSystemUtilities.TestEffectiveAccess(path, computer, _requiredPermissions));
        }

        /// <summary>
        /// Gets the identifier of this computer's account in its domain.
        /// </summary>
        /// <returns>The identifier, or <see langword="null"/> for a computer outside a domain.</returns>
        private static SecurityIdentifier? GetComputerAccountSid()
        {
            try
            {
                return (SecurityIdentifier)new NTAccount(Environment.MachineName + "$").Translate(typeof(SecurityIdentifier));
            }
            catch (IdentityNotMappedException)
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the token that the specified user's effective access should be tested with.
        /// </summary>
        /// <remarks>Ordered by cost. Our own token is exact for our own session and opens with a single call, so it is
        /// preferred over brokering another user's, which registers and runs a scheduled task and is worth avoiding
        /// wherever the answer would be the same.</remarks>
        /// <param name="runAsActiveUser">The user whose access is to be tested.</param>
        /// <param name="elevatedTokenType">The type of elevated token to request when one has to be brokered.</param>
        /// <returns>The user's token, or <see langword="null"/> if they have no session of their own or their token cannot be brokered.</returns>
        private static async ValueTask<SafeAccessTokenHandle?> GetEffectiveAccessTokenAsync(RunAsActiveUser runAsActiveUser, ElevatedTokenType elevatedTokenType)
        {
            // Our own token needs nothing brokered, and describes our own session exactly.
            if (runAsActiveUser == AccountUtilities.CallerRunAsActiveUser)
            {
                SafeAccessTokenHandle? hToken = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
                try
                {
                    if (TokenUtilities.GetTokenInformation<TOKEN_ELEVATION_TYPE>(hToken, TOKEN_INFORMATION_CLASS.TokenElevationType) is not TOKEN_ELEVATION_TYPE.TokenElevationTypeFull)
                    {
                        SafeAccessTokenHandle res = hToken; hToken = null;
                        return res;
                    }

                    // Test the limited token an elevated caller's clients can run with.
                    return TokenManager.GetLinkedToken(hToken);
                }
                finally
                {
                    hToken?.Dispose();
                }
            }

            // A user with no session of their own has no token to get, and nor has one whose token cannot be
            // reached from here. Either way the identifier is left to test with.
            return await TokenManager.TryGetUserPrimaryTokenAsync(runAsActiveUser, elevatedTokenType).ConfigureAwait(false);
        }

        /// <summary>
        /// Every file under the client/server directory.
        /// </summary>
        private static readonly FrozenSet<FileInfo> _assemblies = ClientServerUtilities.ClientServerDirectory.GetFiles("*", SearchOption.AllDirectories).ToFrozenSet();

        /// <summary>
        /// Represents the required file system permissions for the operation.
        /// </summary>
        /// <remarks>This field specifies the minimum permissions needed to access and execute files. It
        /// is set to <see cref="FileSystemRights.ReadAndExecute"/>, which allows reading and executing files but not
        /// modifying them.</remarks>
        private const FileSystemRights _requiredPermissions = FileSystemRights.ReadAndExecute;
    }
}
