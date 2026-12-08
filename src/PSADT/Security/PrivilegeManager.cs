using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32.Foundation;
using Windows.Win32.Security;

namespace PSADT.Security
{
    /// <summary>
    /// Utility methods for working with security tokens.
    /// </summary>
    internal static class PrivilegeManager
    {
        /// <summary>
        /// Retrieves a read-only collection of privileges associated with the current process.
        /// </summary>
        /// <remarks>This method queries the current process's token to determine its associated
        /// privileges. The returned collection is immutable and reflects the privileges at the time of the
        /// query.</remarks>
        /// <param name="attributes">Optional attributes used to filter the privileges. If specified, only privileges matching the given <see
        /// cref="TOKEN_PRIVILEGES_ATTRIBUTES"/> will be included in the result.</param>
        /// <returns>A <see cref="ReadOnlyCollection{T}"/> containing the privileges of the current process. If no privileges are
        /// available, the collection will be empty.</returns>
        internal static ReadOnlyCollection<SE_PRIVILEGE> GetPrivileges(TOKEN_PRIVILEGES_ATTRIBUTES? attributes = null)
        {
            using SafeAccessTokenHandle hToken = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            return GetPrivileges(hToken, attributes);
        }

        /// <summary>
        /// Determines whether the current caller possesses the specified privilege.
        /// </summary>
        /// <remarks>Use this method to verify that the executing account has a particular privilege
        /// before performing operations that require elevated permissions.</remarks>
        /// <param name="privilege">The privilege to check for in the current caller's set of privileges.</param>
        /// <returns>true if the current caller has the specified privilege; otherwise, false.</returns>
        internal static bool HasPrivilege(SE_PRIVILEGE privilege)
        {
            using SafeAccessTokenHandle hToken = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            return HasPrivilege(hToken, privilege);
        }

        /// <summary>
        /// Enables the specified privilege for the current process if it is not already enabled.
        /// </summary>
        /// <remarks>This method checks whether the given privilege is enabled for the current process and
        /// enables it if it is not. The caller must have appropriate access rights to adjust process privileges. This
        /// operation may require administrative permissions depending on the privilege being enabled.</remarks>
        /// <param name="privilege">The privilege to enable for the current process. This value specifies which system privilege should be
        /// checked and enabled if necessary.</param>
        internal static void EnablePrivilegeIfDisabled(SE_PRIVILEGE privilege)
        {
            using SafeAccessTokenHandle hToken = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_ADJUST_PRIVILEGES);
            EnablePrivilegeIfDisabled(hToken, privilege);
        }

        /// <summary>
        /// Retrieves a read-only collection of privileges associated with the specified token.
        /// </summary>
        /// <remarks>This method queries the privileges of the provided token and optionally filters them
        /// based on the specified attributes. If no attributes are provided, all privileges associated with the token
        /// are returned.</remarks>
        /// <param name="token">A <see cref="SafeAccessTokenHandle"/> representing the token from which privileges are retrieved.</param>
        /// <param name="attributes">Optional attributes used to filter the privileges. If specified, only privileges matching the given <see
        /// cref="TOKEN_PRIVILEGES_ATTRIBUTES"/> will be included in the result.</param>
        /// <returns>A <see cref="ReadOnlyCollection{T}"/> containing the privileges associated with the token.</returns>
        /// <exception cref="InvalidProgramException">Thrown if a privilege name retrieved from the token cannot be mapped to a known <see cref="SE_PRIVILEGE"/> value.</exception>
        private static ReadOnlyCollection<SE_PRIVILEGE> GetPrivileges(SafeAccessTokenHandle token, TOKEN_PRIVILEGES_ATTRIBUTES? attributes = null)
        {
            // Internal worker function to retrieve the privilege name from the token attributes.
            static SE_PRIVILEGE GetPrivilege(in LUID_AND_ATTRIBUTES attr, Span<char> buffer)
            {
                _ = NativeMethods.LookupPrivilegeName(in attr.Luid, buffer, out uint retLength);
                string privilegeName = buffer[..(int)retLength].Trim().ToString();
                return !Enum.TryParse(privilegeName, ignoreCase: true, out SE_PRIVILEGE privilege)
                    ? throw new InvalidProgramException($"Failed to map privilege name [{privilegeName}] to a known SE_PRIVILEGE value.")
                    : privilege;
            }

            // Get the size of the buffer required to hold the token privileges.
            _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenPrivileges, TokenInformation: null, out uint returnLength);
            Span<byte> buffer = stackalloc byte[(int)returnLength];

            // Retrieve the token privileges and filter them based on the specified attributes before returning them.
            _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenPrivileges, buffer, out _);
            ref readonly TOKEN_PRIVILEGES tokenPrivileges = ref buffer.AsReadOnlyStructure<TOKEN_PRIVILEGES>();
            const int bufferOffset = sizeof(uint); int increment = Unsafe.SizeOf<LUID_AND_ATTRIBUTES>();
            List<SE_PRIVILEGE> privileges = new((int)tokenPrivileges.PrivilegeCount);
            Span<char> charSpan = stackalloc char[1024];
            if (attributes is not null)
            {
                for (int i = 0; i < tokenPrivileges.PrivilegeCount; i++)
                {
                    ref readonly LUID_AND_ATTRIBUTES attr = ref buffer[(bufferOffset + (increment * i))..].AsReadOnlyStructure<LUID_AND_ATTRIBUTES>();
                    if ((attr.Attributes & attributes.Value) == attributes.Value)
                    {
                        privileges.Add(GetPrivilege(in attr, charSpan));
                    }
                }
            }
            else
            {
                for (int i = 0; i < tokenPrivileges.PrivilegeCount; i++)
                {
                    ref readonly LUID_AND_ATTRIBUTES attr = ref buffer[(bufferOffset + (increment * i))..].AsReadOnlyStructure<LUID_AND_ATTRIBUTES>();
                    privileges.Add(GetPrivilege(in attr, charSpan));
                }
            }
            return privileges.AsReadOnly();
        }

        /// <summary>
        /// Determines whether the specified access token includes the given privilege.
        /// </summary>
        /// <remarks>Use this method to verify that an access token possesses a particular privilege
        /// before performing operations that require it.</remarks>
        /// <param name="token">A safe handle to the access token to evaluate. The token must be valid and opened with appropriate access
        /// rights.</param>
        /// <param name="privilege">The privilege to check for in the access token. This should be a valid value of the SE_PRIVILEGE
        /// enumeration.</param>
        /// <param name="attributes">Optional attributes to filter the privileges. If specified, only privileges matching these attributes will be considered.</param>
        /// <returns>true if the access token contains the specified privilege; otherwise, false.</returns>
        /// <exception cref="InvalidProgramException">Thrown when the size of the LUID structure is unexpected.</exception>
        private static bool HasPrivilege(SafeAccessTokenHandle token, SE_PRIVILEGE privilege, TOKEN_PRIVILEGES_ATTRIBUTES? attributes = null)
        {
            // Internal worker function to perform LUID equality at a value level.
            static bool PrivilegeValuesAreEqual(in LUID left, in LUID right)
            {
                return Unsafe.SizeOf<LUID>() == sizeof(ulong)
                    ? Unsafe.As<LUID, ulong>(ref Unsafe.AsRef(in left)) == Unsafe.As<LUID, ulong>(ref Unsafe.AsRef(in right))
                    : throw new InvalidProgramException("Unexpected LUID size; expected 8 bytes.");
            }

            // Get the size of the buffer required to hold the token privileges.
            _ = NativeMethods.LookupPrivilegeValue(privilege, out LUID luid);
            _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenPrivileges, TokenInformation: null, out uint returnLength);
            Span<byte> buffer = stackalloc byte[(int)returnLength];

            // Retrieve the token privileges and filter them based on the specified attributes before returning them.
            _ = NativeMethods.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenPrivileges, buffer, out _);
            ref readonly TOKEN_PRIVILEGES tokenPrivileges = ref buffer.AsReadOnlyStructure<TOKEN_PRIVILEGES>();
            const int bufferOffset = sizeof(uint); int increment = Unsafe.SizeOf<LUID_AND_ATTRIBUTES>();
            if (attributes is not null)
            {
                for (int i = 0; i < tokenPrivileges.PrivilegeCount; i++)
                {
                    ref readonly LUID_AND_ATTRIBUTES attr = ref buffer[(bufferOffset + (increment * i))..].AsReadOnlyStructure<LUID_AND_ATTRIBUTES>();
                    if ((attr.Attributes & attributes.Value) == attributes.Value && PrivilegeValuesAreEqual(in attr.Luid, in luid))
                    {
                        return true;
                    }
                }
            }
            else
            {
                for (int i = 0; i < tokenPrivileges.PrivilegeCount; i++)
                {
                    ref readonly LUID_AND_ATTRIBUTES attr = ref buffer[(bufferOffset + (increment * i))..].AsReadOnlyStructure<LUID_AND_ATTRIBUTES>();
                    if (PrivilegeValuesAreEqual(in attr.Luid, in luid))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Determines whether the specified privilege is enabled for the current process.
        /// </summary>
        /// <remarks>This method requires the calling process to have the necessary permissions to query
        /// the process token. It uses the current process's token to check the privilege status.</remarks>
        /// <param name="privilege">The privilege to check for its enabled status in the current process.</param>
        /// <returns>true if the specified privilege is enabled; otherwise, false.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051:Remove unused private members", Justification = "Only the tests call this, through reflection.")]
        private static bool IsPrivilegeEnabled(SE_PRIVILEGE privilege)
        {
            using SafeAccessTokenHandle hToken = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY);
            return HasPrivilege(hToken, privilege, TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED);
        }

        /// <summary>
        /// Enables the specified system privilege for the current process.
        /// </summary>
        /// <remarks>This method requires the calling process to have permission to adjust its own
        /// privileges. Enabling certain privileges may be necessary to perform operations that require elevated rights,
        /// such as accessing system resources or modifying security settings.</remarks>
        /// <param name="privilege">The privilege to enable, specified as a value of the SE_PRIVILEGE enumeration.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051:Remove unused private members", Justification = "Only the tests call this, through reflection.")]
        private static void EnablePrivilege(SE_PRIVILEGE privilege)
        {
            using SafeAccessTokenHandle hToken = TokenManager.GetCurrentProcessToken(TOKEN_ACCESS_MASK.TOKEN_QUERY | TOKEN_ACCESS_MASK.TOKEN_ADJUST_PRIVILEGES);
            EnablePrivilege(hToken, privilege);
        }

        /// <summary>
        /// Enables the specified privilege for the provided access token, allowing the associated process to perform
        /// actions that require that privilege.
        /// </summary>
        /// <remarks>Enabling a privilege may be necessary for operations that require elevated
        /// permissions, such as modifying system settings or accessing protected resources. This method does not add
        /// privileges to the token; it only enables privileges that are already present.</remarks>
        /// <param name="token">A handle to the access token for which the privilege will be enabled. The token must have the specified
        /// privilege available.</param>
        /// <param name="privilege">The privilege to enable, specified as a value of the SE_PRIVILEGE enumeration.</param>
        /// <exception cref="UnauthorizedAccessException">Thrown if the specified privilege is not available in the provided access token.</exception>
        private static void EnablePrivilege(SafeAccessTokenHandle token, SE_PRIVILEGE privilege)
        {
            if (!HasPrivilege(token, privilege))
            {
                throw new UnauthorizedAccessException($"The current process does not have the [{privilege}] privileges available.");
            }
            _ = NativeMethods.LookupPrivilegeValue(privilege, out LUID luid);
            TOKEN_PRIVILEGES tp = new()
            {
                PrivilegeCount = 1,
                Privileges = new()
                {
                    e0 = new()
                    {
                        Luid = luid,
                        Attributes = TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED,
                    },
                },
            };
            _ = NativeMethods.AdjustTokenPrivileges(token, in tp);
        }

        /// <summary>
        /// Enables the specified privilege for the current process if it is not already enabled.
        /// </summary>
        /// <remarks>This method checks whether the given privilege is enabled for the current process and
        /// enables it if it is not. The caller must have appropriate access rights to adjust process privileges. This
        /// operation may require administrative permissions depending on the privilege being enabled.</remarks>
        /// <param name="token">A handle to the access token for which the privilege will be enabled if it is not already enabled.
        /// The token must have the specified privilege available and appropriate access rights to adjust privileges.</param>
        /// <param name="privilege">The privilege to enable for the current process. This value specifies which system privilege should be
        /// checked and enabled if necessary.</param>
        private static void EnablePrivilegeIfDisabled(SafeAccessTokenHandle token, SE_PRIVILEGE privilege)
        {
            if (!HasPrivilege(token, privilege, TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED))
            {
                EnablePrivilege(token, privilege);
            }
        }
    }
}
