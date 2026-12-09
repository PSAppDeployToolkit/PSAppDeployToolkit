using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32.Security;

namespace PSADT.Security
{
    /// <summary>
    /// Provides utility methods for querying and manipulating Windows security tokens.
    /// </summary>
    /// <remarks>This class contains static methods for determining token elevation, administrative status,
    /// retrieving security identifiers (SIDs), and obtaining session IDs from Windows access tokens. All methods
    /// require valid token handles with appropriate access rights. The class is intended for internal use in scenarios
    /// where direct interaction with Windows security tokens is necessary.</remarks>
    internal static class TokenUtilities
    {
        /// <summary>
        /// Reads a fixed-size token information value, rejecting incomplete results.
        /// </summary>
        /// <typeparam name="T">The native information structure.</typeparam>
        /// <param name="tokenHandle">The token opened for querying.</param>
        /// <param name="informationClass">The information class matching the structure.</param>
        /// <returns>The copied information value.</returns>
        /// <exception cref="InvalidOperationException">Windows returned incomplete token information.</exception>
        internal static T GetTokenInformation<T>(SafeAccessTokenHandle tokenHandle, TOKEN_INFORMATION_CLASS informationClass) where T : unmanaged
        {
            Span<byte> buffer = stackalloc byte[Unsafe.SizeOf<T>()];
            _ = NativeMethods.GetTokenInformation(tokenHandle, informationClass, buffer, out uint length);
            return length != buffer.Length
                ? throw new InvalidOperationException("Windows returned incomplete token information.")
                : MemoryMarshal.Read<T>(buffer);
        }

        /// <summary>
        /// Determines whether the specified security token represents a user with administrative privileges.
        /// </summary>
        /// <remarks>The caller is responsible for ensuring that the provided token handle remains valid
        /// for the duration of the call. This method does not take ownership of the handle.</remarks>
        /// <param name="tokenHandle">A handle to the access token to evaluate. The handle must be valid and have appropriate access rights.</param>
        /// <returns>true if the token holds the Administrators group enabled; otherwise, false. A filtered token holds it for deny
        /// only and answers false.</returns>
        internal static bool IsTokenAdministrative(SafeAccessTokenHandle tokenHandle)
        {
            bool tokenHandleAddRef = false;
            try
            {
                tokenHandle.DangerousAddRef(ref tokenHandleAddRef);
                using WindowsIdentity identity = new(tokenHandle.DangerousGetHandle());
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            finally
            {
                if (tokenHandleAddRef)
                {
                    tokenHandle.DangerousRelease();
                }
            }
        }

        /// <summary>
        /// Retrieves the security identifier (SID) associated with the specified token handle.
        /// </summary>
        /// <remarks>This method extracts the user SID from the token handle by querying token
        /// information. The caller must ensure that the token handle is valid and properly initialized before calling
        /// this method.</remarks>
        /// <param name="tokenHandle">A handle to the access token from which the SID is to be retrieved. The handle must be valid and have
        /// appropriate access rights.</param>
        /// <returns>A <see cref="SecurityIdentifier"/> object representing the SID associated with the specified token handle.</returns>
        internal static SecurityIdentifier GetTokenSid(SafeAccessTokenHandle tokenHandle)
        {
            // Get the required buffer size and allocate it.
            _ = NativeMethods.GetTokenInformation(tokenHandle, TOKEN_INFORMATION_CLASS.TokenUser, TokenInformation: null, out uint returnLength);
            Span<byte> buffer = stackalloc byte[(int)returnLength];

            // Now grab the token's SID as requested.
            _ = NativeMethods.GetTokenInformation(tokenHandle, TOKEN_INFORMATION_CLASS.TokenUser, buffer, out _);
            ref readonly TOKEN_USER tokenUser = ref buffer.AsReadOnlyStructure<TOKEN_USER>();
            return tokenUser.User.Sid.ToSecurityIdentifier();
        }

        /// <summary>
        /// Retrieves the session ID associated with a specified token handle.
        /// </summary>
        /// <remarks>This method uses the Windows API to obtain the session ID for the provided token
        /// handle. The caller must ensure that the token handle is valid and has the necessary permissions.</remarks>
        /// <param name="tokenHandle">The handle to the token from which to retrieve the session ID. This handle must have appropriate access
        /// rights.</param>
        /// <returns>The session ID as an unsigned integer.</returns>
        internal static uint GetTokenSessionId(SafeAccessTokenHandle tokenHandle)
        {
            Span<byte> buffer = stackalloc byte[sizeof(uint)];
            _ = NativeMethods.GetTokenInformation(tokenHandle, TOKEN_INFORMATION_CLASS.TokenSessionId, buffer, out _);
            return MemoryMarshal.Read<uint>(buffer);
        }
    }
}
