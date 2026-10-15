using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Security.Authorization;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Replaces the access list of a process a test started, so that this caller is refused what it would otherwise be given.
    /// </summary>
    /// <remarks>An access list does not stop SeDebugPrivilege, so a test relying on the refusal asks without it.</remarks>
    internal static class ProcessAccessList
    {
        /// <summary>
        /// Replaces a process's access list with one granting this caller nothing but the given rights, not even those an
        /// owner is given without asking.
        /// </summary>
        /// <param name="hProcess">A handle to the process, opened with the right to change its access list.</param>
        /// <param name="accessRights">The rights to grant.</param>
        public static void GrantOnly(SafeProcessHandle hProcess, PROCESS_ACCESS_RIGHTS accessRights)
        {
            // An owner may read and change the access list unless an entry for the owner's rights says otherwise.
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);
            RawAcl acl = new(GenericAcl.AclRevision, 2);
            acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, (int)accessRights, identity.User, isCallback: false, opaque: null));
            acl.InsertAce(1, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, 0, new SecurityIdentifier("S-1-3-4"), isCallback: false, opaque: null));
            byte[] binaryForm = new byte[acl.BinaryLength];
            acl.GetBinaryForm(binaryForm, 0);
            unsafe
            {
                fixed (byte* pAcl = binaryForm)
                {
                    Assert.Equal(WIN32_ERROR.ERROR_SUCCESS, PInvoke.SetSecurityInfo((HANDLE)hProcess.DangerousGetHandle(), SE_OBJECT_TYPE.SE_KERNEL_OBJECT, OBJECT_SECURITY_INFORMATION.DACL_SECURITY_INFORMATION, psidOwner: default, psidGroup: default, pDacl: (ACL*)pAcl, pSacl: null));
                }
            }
        }
    }
}
