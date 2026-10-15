using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32.Security;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Makes copies of this process's token for a test to impersonate without its privileges.
    /// </summary>
    /// <remarks>A copy keeps the host's integrity level, so it is refused only what an access list refuses it.</remarks>
    internal static class PrivilegeFreeToken
    {
        /// <summary>
        /// Makes an impersonation token from this process's own with its privileges disabled, so that SeDebugPrivilege does not
        /// open a process regardless of its access list.
        /// </summary>
        /// <returns>The token, which the caller must dispose of.</returns>
        public static SafeAccessTokenHandle Create()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate | TokenAccessLevels.Query);
            _ = NativeMethods.DuplicateTokenEx(identity.AccessToken, TOKEN_ACCESS_MASK.TOKEN_ALL_ACCESS, lpTokenAttributes: null, SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation, TOKEN_TYPE.TokenImpersonation, out SafeAccessTokenHandle? token);
            try
            {
                _ = NativeMethods.AdjustTokenPrivileges(token, DisableAllPrivileges: true, NewState: default, PreviousState: default, out _);
                SafeAccessTokenHandle privilegeFree = token;
                token = null;
                return privilegeFree;
            }
            finally
            {
                token?.Dispose();
            }
        }
    }
}
