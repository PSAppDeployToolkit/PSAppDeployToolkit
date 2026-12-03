#if NET8_0_OR_GREATER
using PSAppDeployToolkit.Tests.TestHelpers;
using Windows.UI.Notifications;
using Xunit;

namespace PSAppDeployToolkit.Tests.WindowsRuntime
{
    /// <summary>
    /// Tests the .NET build's copy of Windows' toast notification mode.
    /// </summary>
    /// <remarks>
    /// <c language="powershell">Get-ADTUserToastNotificationMode</c> casts the number the client reports to this type by its Windows name, and
    /// documents that name as its output. In PowerShell 7 the copy is all there is, so it has to carry both the name and Windows' numbering.
    /// </remarks>
    public sealed class ToastNotificationModeTests
    {
        /// <summary>
        /// Verifies that the copy has Windows' full name, which is what PowerShell resolves the function's type literal by.
        /// </summary>
        [Fact]
        public void ToastNotificationMode_HasTheWindowsName()
        {
            Assert.Equal("Windows.UI.Notifications.ToastNotificationMode", typeof(ToastNotificationMode).FullName);
        }

        /// <summary>
        /// Verifies that each mode keeps Windows' number, as the client reports the number rather than the name.
        /// </summary>
        [Fact]
        public void ToastNotificationMode_KeepsTheWindowsNumbers()
        {
            Assert.Equal(0, (int)ToastNotificationMode.Unrestricted);
            Assert.Equal(1, (int)ToastNotificationMode.PriorityOnly);
            Assert.Equal(2, (int)ToastNotificationMode.AlarmsOnly);
        }

        /// <summary>
        /// Verifies that nothing has been added that Windows does not declare.
        /// </summary>
        [Fact]
        public void ToastNotificationMode_DeclaresNothingElse()
        {
            Assert.Equal(["Unrestricted", "PriorityOnly", "AlarmsOnly"], EnumValues.DeclaredNames<ToastNotificationMode>());
        }
    }
}
#endif
