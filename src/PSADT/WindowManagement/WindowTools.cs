using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using PSADT.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace PSADT.WindowManagement
{
    internal static class WindowTools
    {
        /// <summary>
        /// Enumerates all top-level windows on the screen.
        /// </summary>
        /// <returns>A list of window handles.</returns>
        internal static ReadOnlyCollection<HWND> EnumWindows()
        {
            List<HWND> windows = []; _ = NativeMethods.EnumWindows((hWnd, _) =>
            {
                if (hWnd != HWND.Null)
                {
                    windows.Add(hWnd);
                }
                return true;
            });
            return windows.AsReadOnly();
        }

        /// <summary>
        /// Determines whether the specified handle still identifies an existing window.
        /// </summary>
        /// <remarks>A window can be destroyed at any moment, including between being enumerated and being
        /// asked about, so a handle obtained a moment ago is not necessarily one any more. Unlike the other members
        /// here this one does not refuse a handle of nothing: not being a window is precisely the answer it exists to
        /// give, and a caller checking a handle before using it has no reason to check it for null first.</remarks>
        /// <param name="hWnd">A handle to test.</param>
        /// <returns><see langword="true"/> if the handle identifies an existing window; otherwise, <see langword="false"/>.</returns>
        internal static bool IsWindow(HWND hWnd)
        {
            return PInvoke.IsWindow(hWnd);
        }

        /// <summary>
        /// Retrieves the text of the specified window.
        /// </summary>
        /// <param name="hWnd">A handle to the window.</param>
        /// <returns>The window text.</returns>
        internal static string? GetWindowText(HWND hWnd)
        {
            int textLength = NativeMethods.GetWindowTextLength(hWnd);
            if (textLength > 0)
            {
                Span<char> buffer = stackalloc char[textLength + 1];
                string text = buffer[..NativeMethods.GetWindowText(hWnd, buffer)].Trim().ToString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
            return null;
        }

        /// <summary>
        /// Brings the specified window to the foreground.
        /// </summary>
        /// <remarks>Another thread's window has to answer within five seconds first. Windows refuses one it already reports as
        /// not responding at once.</remarks>
        /// <param name="hWnd">A handle to the window.</param>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if another thread's window doesn't answer in time.</exception>
        internal static void BringWindowToFront(HWND hWnd)
        {
            // AttachThreadInput fails with ERROR_INVALID_PARAMETER when the two threads are the
            // same (a window we own, e.g. a dialog raising itself from its own Loaded handler),
            // so only attach across threads while bringing the window handle to the foreground.
            uint currentThreadId = PInvoke.GetCurrentThreadId();
            uint windowThreadId = NativeMethods.GetWindowThreadProcessId(hWnd, out _);
            bool attachInput = windowThreadId != 0 && windowThreadId != currentThreadId;

            // Each call below waits on the window's thread, which has to be answering.
            if (attachInput)
            {
                _ = NativeMethods.SendMessageTimeout(hWnd, WINDOW_MESSAGE.WM_NULL, default, default, Windows.Win32.UI.WindowsAndMessaging.SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 5000, out _);
            }

            // Minimise the window first to ensure it comes to the front.
            if (!PInvoke.IsIconic(hWnd))
            {
                _ = PInvoke.ShowWindow(hWnd, Windows.Win32.UI.WindowsAndMessaging.SHOW_WINDOW_CMD.SW_MINIMIZE);
            }

            // Restore the window if it's minimized.
            if (PInvoke.IsIconic(hWnd))
            {
                _ = PInvoke.ShowWindow(hWnd, Windows.Win32.UI.WindowsAndMessaging.SHOW_WINDOW_CMD.SW_RESTORE);
            }

            if (attachInput)
            {
                _ = NativeMethods.AttachThreadInput(currentThreadId, windowThreadId, fAttach: true);
            }
            try
            {
                _ = NativeMethods.BringWindowToTop(hWnd);
                _ = NativeMethods.SetForegroundWindow(hWnd, noThrowOnFailure: true);
                _ = NativeMethods.SetActiveWindow(hWnd);
                _ = NativeMethods.SetFocus(hWnd);
            }
            finally
            {
                if (attachInput)
                {
                    _ = NativeMethods.AttachThreadInput(currentThreadId, windowThreadId, fAttach: false);
                }
            }
        }

        /// <summary>
        /// Asks the specified window to close by posting it a close message, as <c language="csharp">Process.CloseMainWindow()</c> does for a process's main window.
        /// </summary>
        /// <remarks>A disabled window, as one showing a modal dialog usually is, is left alone. A window that has closed, or that refuses the message, is raised as a failure.</remarks>
        /// <param name="hWnd">A handle to the window.</param>
        /// <returns><see langword="true"/> if the close message was posted; <see langword="false"/> if the window is disabled.</returns>
        internal static bool PostCloseMessage(HWND hWnd)
        {
            return NativeMethods.IsWindowEnabled(hWnd) && NativeMethods.PostMessage(hWnd, WINDOW_MESSAGE.WM_CLOSE, default);
        }

        /// <summary>
        /// Gets the process ID of the specified window.
        /// </summary>
        /// <param name="hWnd">A handle to the window.</param>
        /// <returns>The process ID.</returns>
        internal static uint GetWindowThreadProcessId(HWND hWnd)
        {
            _ = NativeMethods.GetWindowThreadProcessId(hWnd, out uint processId);
            return processId;
        }

        /// <summary>
        /// Gets the main window of each process with one among the specified windows: its first visible top-level window that has no owner.
        /// </summary>
        /// <remarks>This is the window <c language="csharp">Process.MainWindowHandle</c> reports, found for every process in one pass. A window that has closed since being listed is passed over.</remarks>
        /// <param name="windows">The top-level windows to search, in Z order, as <see cref="EnumWindows"/> lists them.</param>
        /// <returns>The main window of each process that has one, keyed by process identifier.</returns>
        internal static ReadOnlyDictionary<uint, HWND> GetMainWindowHandles(IReadOnlyList<HWND> windows)
        {
            Dictionary<uint, HWND> mainWindows = []; foreach (HWND hWnd in windows)
            {
                if (GetMainWindowProcessIdIfOpen(hWnd) is uint processId)
                {
                    _ = mainWindows.TryAdd(processId, hWnd);
                }
            }
            return new(mainWindows);
        }

        /// <summary>
        /// Gets the process that owns the specified window if the window is visible and has no owner, or null if it is not or has since been closed.
        /// </summary>
        /// <param name="hWnd">A handle to the window, obtained from an enumeration that may since have gone stale.</param>
        /// <returns>The identifier of the process that owns the window, or <see langword="null"/> if the window cannot be a main window.</returns>
        private static uint? GetMainWindowProcessIdIfOpen(HWND hWnd)
        {
            try
            {
                return NativeMethods.IsWindowVisible(hWnd) && NativeMethods.GetWindow(hWnd, Windows.Win32.UI.WindowsAndMessaging.GET_WINDOW_CMD.GW_OWNER) == HWND.Null ? GetWindowThreadProcessId(hWnd) : null;
            }
            catch (Exception ex)
            {
                if (IsWindow(hWnd))
                {
                    ExceptionDispatchInfo.Capture(ex).Throw();
                }
                return null;
                throw;
            }
        }
    }
}
