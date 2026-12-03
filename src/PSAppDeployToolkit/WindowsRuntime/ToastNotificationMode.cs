// IDE0130 wants the namespace to follow the folder. It cannot here: PowerShell finds this type by namespace and
// name, as Get-ADTUserToastNotificationMode names Windows' own type, so the namespace is the contract.
#pragma warning disable IDE0130

#if NET8_0_OR_GREATER
namespace Windows.UI.Notifications
{
    /// <summary>
    /// Specifies the notification mode, which determines the set of notifications that are shown to the user.
    /// </summary>
    /// <remarks>
    /// A copy of <see href="https://learn.microsoft.com/uwp/api/windows.ui.notifications.toastnotificationmode">Windows.UI.Notifications.ToastNotificationMode</see>,
    /// name for name and value for value, for the .NET build only. PowerShell 7 shares one Windows SDK projection between every module in a
    /// process, so the module ships none, but <c language="powershell">Get-ADTUserToastNotificationMode</c> still returns this type by its
    /// Windows name. Windows PowerShell keeps using Windows' own type.
    /// </remarks>
    public enum ToastNotificationMode
    {
        /// <summary>
        /// All notifications are allowed, including push notifications and other types of system notifications.
        /// </summary>
        Unrestricted = 0,

        /// <summary>
        /// Only notifications marked as priority are shown.
        /// </summary>
        PriorityOnly = 1,

        /// <summary>
        /// Only alarm notifications are shown.
        /// </summary>
        AlarmsOnly = 2,
    }
}
#endif
