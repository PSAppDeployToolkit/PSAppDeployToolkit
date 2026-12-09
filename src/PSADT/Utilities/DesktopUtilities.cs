using System;
using System.IO;
using System.Linq;
using PSADT.AccountManagement;
using PSADT.Interop;
using PSADT.ProcessManagement;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PSADT.Utilities
{
    /// <summary>
    /// Provides methods for interacting with the Windows Explorer.
    /// </summary>
    internal static class DesktopUtilities
    {
        /// <summary>
        /// Notifies the system that file associations have changed and refreshes the desktop environment.
        /// </summary>
        /// <remarks>Call this method after making changes to file associations or related system settings
        /// to ensure that the desktop and shell reflect the updates. This method triggers a system-wide notification,
        /// which may cause open Explorer windows and desktop icons to refresh.</remarks>
        internal static void RefreshDesktop()
        {
            // Update desktop icons using SHChangeNotify. This covers the bulk of things.
            NativeMethods.SHChangeNotify(SHCNE_ID.SHCNE_ASSOCCHANGED, SHCNF_FLAGS.SHCNF_FLUSH);

            // Refresh the taskbar. See https://stackoverflow.com/questions/70260518/how-can-i-refresh-the-taskbar-programatically-in-windows-10-and-higher for details.
            _ = NativeMethods.SendNotifyMessage(HWND.HWND_BROADCAST, WINDOW_MESSAGE.WM_SETTINGCHANGE, lParam: "TraySettings");

            // Terminate the StartMenuExperienceHost to refresh the start menu. Windows restarts this process instantly. Each is
            // opened against its entry, so an identifier another process has taken since is refused rather than ended.
            foreach (SystemProcessInformation entry in SystemProcessInformation.Enumerate().Where(static entry => entry.ProcessName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) && entry.SessionId == AccountUtilities.CallerSessionId))
            {
                try
                {
                    using ValueProcess process = ValueProcess.GetProcessBySystemProcessInformation(entry, PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE);
                    process.Kill();
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException)
                {
                    // Gone, replaced, or not this caller's to end.
                    continue;
                    throw;
                }
            }
        }

        /// <summary>
        /// Notifies all top-level windows that the environment variables have changed by broadcasting a system setting
        /// change message.
        /// </summary>
        /// <remarks>This method is intended for use when environment variables are modified at runtime
        /// and other applications or components need to be informed of the change. It does not update environment
        /// variables for already running processes; it only sends a notification to allow interested parties to respond
        /// accordingly.</remarks>
        internal static void RefreshEnvironmentVariables()
        {
            // Notify all top-level windows that the environment variables have changed.
            _ = NativeMethods.SendNotifyMessage(HWND.HWND_BROADCAST, WINDOW_MESSAGE.WM_SETTINGCHANGE);
            _ = NativeMethods.SendNotifyMessage(HWND.HWND_BROADCAST, WINDOW_MESSAGE.WM_SETTINGCHANGE, lParam: "Environment");
        }

        /// <summary>
        /// Refreshes the desktop icons and updates the environment variables in the system.
        /// </summary>
        internal static void RefreshDesktopAndEnvironmentVariables()
        {
            // Update desktop icons using SHChangeNotify.
            RefreshDesktop();

            // Notify all top-level windows that the environment variables have changed.
            RefreshEnvironmentVariables();
        }

        /// <summary>
        /// Gets the user notification state.
        /// </summary>
        /// <returns>The user notification state.</returns>
        internal static Interop.QUERY_USER_NOTIFICATION_STATE GetUserNotificationState()
        {
            _ = NativeMethods.SHQueryUserNotificationState(out Windows.Win32.UI.Shell.QUERY_USER_NOTIFICATION_STATE state);
            return (Interop.QUERY_USER_NOTIFICATION_STATE)state;
        }

        /// <summary>
        /// Minimizes all open windows on the desktop.
        /// </summary>
        /// <remarks>This method sends a command to the system shell to minimize all currently open windows. It is equivalent to the "Show Desktop" functionality in Windows.
        /// A shell that doesn't answer within five seconds leaves the windows as they are.</remarks>
        internal static void MinimizeAllWindows()
        {
            SendTrayCommand(NativeMethods.MIN_ALL);
        }

        /// <summary>
        /// Restores all minimized windows on the desktop to their previous state.
        /// </summary>
        /// <remarks>This method sends a system command to undo the "Minimize All Windows" action, effectively restoring all previously minimized windows. It has no effect if no windows are currently minimized.
        /// A shell that doesn't answer within five seconds leaves the windows as they are.</remarks>
        internal static void RestoreAllWindows()
        {
            SendTrayCommand(NativeMethods.MIN_ALL_UNDO);
        }

        /// <summary>
        /// Sends the taskbar a command, waiting no longer than five seconds for it.
        /// </summary>
        /// <param name="command">The command to send.</param>
        private static void SendTrayCommand(nuint command)
        {
            try
            {
                _ = NativeMethods.SendMessageTimeout(GetTrayWindowHandle(), WINDOW_MESSAGE.WM_COMMAND, command, default, SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 5000, out _);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_TIMEOUT)
            {
                // A hung taskbar leaves the windows as they are.
            }
        }

        /// <summary>
        /// Retrieves the process ID of the application associated with the current foreground window.
        /// </summary>
        /// <remarks>This method uses the Windows API to determine the process ID of the foreground
        /// window. It is intended for internal use and may require appropriate permissions to access window
        /// information.</remarks>
        /// <returns>The process ID of the application owning the foreground window.</returns>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if no window is in the foreground.</exception>
        internal static uint GetForegroundWindowProcessId()
        {
            _ = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out uint pid);
            return pid;
        }

        /// <summary>
        /// Retrieves the time elapsed since the last user input event.
        /// </summary>
        /// <remarks>This method uses system-level APIs to determine the time of the last user input, such
        /// as keyboard or mouse activity. The returned value may be useful for detecting user inactivity or
        /// implementing idle timeouts.</remarks>
        /// <returns>A <see cref="TimeSpan"/> representing the duration since the last user input event. The value is calculated
        /// based on the system's tick count.</returns>
        internal static TimeSpan GetLastInputTime()
        {
            // Get the last input information using User32 API.
            _ = NativeMethods.GetLastInputInfo(out LASTINPUTINFO lastInputInfo);
            ulong now64 = PInvoke.GetTickCount64();
            ulong last32 = lastInputInfo.dwTime;

            // Project 32-bit last-input onto the 64-bit timeline.
            ulong base64 = now64 & ~0xFFFF_FFFFUL;
            ulong last64 = base64 | last32;
            if (last64 > now64)
            {
                last64 -= 1UL << 32;
            }
            return TimeSpan.FromMilliseconds(now64 - last64);
        }

        /// <summary>
        /// Gets the full path to the user profiles directory on the system.
        /// </summary>
        /// <remarks>This method retrieves the path to the user profiles directory using the Windows Shell
        /// API. Callers should handle the potential exception if the directory path cannot be determined.</remarks>
        /// <returns>A string that represents the absolute path to the user profiles directory. The returned path is guaranteed
        /// to be non-null and non-empty if the operation succeeds.</returns>
        internal static DirectoryInfo GetUserProfilesDirectory()
        {
            _ = NativeMethods.SHGetKnownFolderPath(in PInvoke.FOLDERID_UserProfiles, KNOWN_FOLDER_FLAG.KF_FLAG_DEFAULT, hToken: null, out CoTaskMemFreePWSTRSafeHandle ppszPath);
            using (ppszPath)
            {
                return new(ppszPath.DangerousValue.ToString());
            }
        }

        /// <summary>
        /// Retrieves the window handle for the Windows taskbar (system tray).
        /// </summary>
        /// <remarks>This method is intended for internal use when interacting with the Windows shell. The
        /// returned handle can be used with other Windows API functions that require a reference to the taskbar
        /// window.</remarks>
        /// <returns>A handle to the taskbar window.</returns>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if the taskbar is not found, as when no shell is running.</exception>
        private static HWND GetTrayWindowHandle()
        {
            return NativeMethods.FindWindow("Shell_TrayWnd");
        }
    }
}
