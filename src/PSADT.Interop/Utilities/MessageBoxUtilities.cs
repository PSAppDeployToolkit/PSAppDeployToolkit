using System;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PSADT.Interop.Utilities
{
    /// <summary>
    /// Shows message boxes that tell a timeout apart from an answer.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
    internal static class MessageBoxUtilities
    {
        /// <summary>
        /// Shows a message box that gives up once its timeout passes.
        /// </summary>
        /// <remarks>A timer on the box's own thread ends it when time runs out. A box with only an OK button answers OK
        /// either way. The timer sets a flag that tells the two apart.</remarks>
        /// <param name="lpText">The text to show.</param>
        /// <param name="lpCaption">The caption of the box.</param>
        /// <param name="uType">The contents and behaviour of the box.</param>
        /// <param name="dwTimeout">How many milliseconds to wait for an answer, or zero to wait for ever.</param>
        /// <returns>The button chosen, or <see cref="MESSAGEBOX_RESULT.IDTIMEOUT"/> if time ran out first.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="lpText"/> or <paramref name="lpCaption"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="lpText"/> or <paramref name="lpCaption"/> is blank, or a
        /// timed box would be shown away from this thread.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if the box can't be shown, timed or ended, or a more specific
        /// exception for its error.</exception>
        internal static MESSAGEBOX_RESULT Show(string lpText, string lpCaption, MESSAGEBOX_STYLE uType, uint dwTimeout)
        {
            // Without a timeout there's nothing to end.
            if (dwTimeout is 0)
            {
                return NativeMethods.MessageBoxTimeout(lpText, lpCaption, uType, 0);
            }

            // A box shown on another desktop is out of the hook's reach.
            if ((uType & MESSAGEBOX_STYLE.MB_SERVICE_NOTIFICATION) == MESSAGEBOX_STYLE.MB_SERVICE_NOTIFICATION || (uType & MESSAGEBOX_STYLE.MB_SERVICE_NOTIFICATION_NT3X) == MESSAGEBOX_STYLE.MB_SERVICE_NOTIFICATION_NT3X || (uType & MESSAGEBOX_STYLE.MB_DEFAULT_DESKTOP_ONLY) == MESSAGEBOX_STYLE.MB_DEFAULT_DESKTOP_ONLY)
            {
                throw new ArgumentException("A timed box can't be shown on another desktop.", nameof(uType));
            }

            // No exception may leave a callback that Windows makes.
            bool timedOut = false;
            WIN32_ERROR failure = WIN32_ERROR.NO_ERROR;
            TIMERPROC onTimer = (hWnd, _, idEvent, _) =>
            {
                _ = PInvoke.KillTimer(hWnd, idEvent);
                if (PInvoke.EndDialog(hWnd, (nint)MESSAGEBOX_RESULT.IDTIMEOUT))
                {
                    timedOut = true;
                }
                else
                {
                    failure = ExceptionUtilities.GetLastWin32Error();
                }
            };

            // The box is the first window this thread activates.
            bool watching = false;
            HOOKPROC onHook = (code, wParam, lParam) =>
            {
                if (!watching && code == (int)PInvoke.HCBT_ACTIVATE)
                {
                    watching = true;
                    HWND hWnd;
                    unsafe
                    {
                        hWnd = (HWND)NativeMethods.ToAddress((void*)wParam.Value);
                    }
                    if (PInvoke.SetTimer(hWnd, TimerId, dwTimeout, onTimer) is 0)
                    {
                        // Close the box rather than let it wait for ever.
                        failure = ExceptionUtilities.GetLastWin32Error();
                        _ = PInvoke.EndDialog(hWnd, (nint)MESSAGEBOX_RESULT.IDTIMEOUT);
                    }
                }
                return PInvoke.CallNextHookEx(default(HHOOK), code, wParam, lParam);
            };

            // Show the box with the hook in place.
            MESSAGEBOX_RESULT res;
            using (NativeMethods.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_CBT, onHook, PInvoke.GetCurrentThreadId()))
            {
                res = NativeMethods.MessageBoxTimeout(lpText, lpCaption, uType, 0);
            }

            // Both procedures stay alive until the box has gone.
            GC.KeepAlive(onHook);
            GC.KeepAlive(onTimer);
            _ = failure.ThrowOnFailure();
            return timedOut ? MESSAGEBOX_RESULT.IDTIMEOUT : res;
        }

        /// <summary>
        /// The identifier of the timer set on the box.
        /// </summary>
        private const nuint TimerId = 1;
    }
}
