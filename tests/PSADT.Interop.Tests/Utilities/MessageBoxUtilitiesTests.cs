using System;
using PSADT.Interop.Tests.TestHelpers;
using PSADT.Interop.Utilities;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using Xunit;

namespace PSADT.Interop.Tests.Utilities
{
    /// <summary>
    /// Tests the message box that tells a timeout apart from an answer.
    /// </summary>
    /// <remarks>Every box is shown on a desktop nobody sees.</remarks>
    public sealed class MessageBoxUtilitiesTests
    {
        /// <summary>
        /// Verifies that a box nobody answers reports a timeout, whatever buttons it shows.
        /// </summary>
        /// <remarks>A box with only an OK button answers OK however it ends.</remarks>
        /// <param name="uType">The buttons the box shows.</param>
        [Theory]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_OK)]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_OKCANCEL)]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_YESNO)]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_ABORTRETRYIGNORE)]
        public void Show_ReportsATimeoutWhenNobodyAnswers(uint uType)
        {
            // Act
            MESSAGEBOX_RESULT res = default;
            OwnDesktop.Run(() => res = MessageBoxUtilities.Show(nameof(Show_ReportsATimeoutWhenNobodyAnswers), nameof(MessageBoxUtilitiesTests), (MESSAGEBOX_STYLE)uType, 1));

            // Assert
            Assert.Equal(MESSAGEBOX_RESULT.IDTIMEOUT, res);
        }

        /// <summary>
        /// Verifies that a top-most system-modal box nobody answers reports a timeout.
        /// </summary>
        /// <remarks>This is the dialog manager's style for a top-most box.</remarks>
        [Fact]
        public void Show_ReportsATimeoutForATopMostSystemModalBox()
        {
            // Arrange
            const MESSAGEBOX_STYLE uType = MESSAGEBOX_STYLE.MB_OKCANCEL | MESSAGEBOX_STYLE.MB_SETFOREGROUND | MESSAGEBOX_STYLE.MB_SYSTEMMODAL | MESSAGEBOX_STYLE.MB_TOPMOST;

            // Act
            MESSAGEBOX_RESULT res = default;
            OwnDesktop.Run(() => res = MessageBoxUtilities.Show(nameof(Show_ReportsATimeoutForATopMostSystemModalBox), nameof(MessageBoxUtilitiesTests), uType, 1));

            // Assert
            Assert.Equal(MESSAGEBOX_RESULT.IDTIMEOUT, res);
        }

        /// <summary>
        /// Verifies that a timed box Windows would show on another desktop is refused.
        /// </summary>
        /// <remarks>A blank text stops a broken guard from showing anything.</remarks>
        /// <param name="uType">The flag that sends the box elsewhere.</param>
        [Theory]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_SERVICE_NOTIFICATION)]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_DEFAULT_DESKTOP_ONLY)]
        public void Show_RefusesToTimeABoxShownOnAnotherDesktop(uint uType)
        {
            // Act
            ArgumentException exception = Assert.Throws<ArgumentException>(() => MessageBoxUtilities.Show(" ", nameof(MessageBoxUtilitiesTests), (MESSAGEBOX_STYLE)uType, 1000));

            // Assert
            Assert.Equal("uType", exception.ParamName);
        }

        /// <summary>
        /// Verifies that an answer given before the timeout is reported as given.
        /// </summary>
        /// <remarks>The one button of a box with only OK has the identifier IDCANCEL.</remarks>
        /// <param name="uType">The buttons the box shows.</param>
        /// <param name="buttonId">The identifier of the button pressed.</param>
        /// <param name="answer">The answer that button gives.</param>
        [Theory]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_OK, (int)MESSAGEBOX_RESULT.IDCANCEL, (int)MESSAGEBOX_RESULT.IDOK)]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_OKCANCEL, (int)MESSAGEBOX_RESULT.IDOK, (int)MESSAGEBOX_RESULT.IDOK)]
        [InlineData((uint)MESSAGEBOX_STYLE.MB_OKCANCEL, (int)MESSAGEBOX_RESULT.IDCANCEL, (int)MESSAGEBOX_RESULT.IDCANCEL)]
        public void Show_ReportsAnAnswerGivenInTime(uint uType, int buttonId, int answer)
        {
            // Act
            MESSAGEBOX_RESULT res = default;
            OwnDesktop.Run(() => res = PressAfterAWhile(buttonId, () => MessageBoxUtilities.Show(nameof(Show_ReportsAnAnswerGivenInTime), nameof(MessageBoxUtilitiesTests), (MESSAGEBOX_STYLE)uType, 20000)));

            // Assert
            Assert.Equal((MESSAGEBOX_RESULT)answer, res);
        }

        /// <summary>
        /// Verifies that a box with no timeout waits for its answer.
        /// </summary>
        /// <remarks>A second button tells the answer given from a default one.</remarks>
        [Fact]
        public void Show_WaitsForAnAnswerWithoutATimeout()
        {
            // Act
            MESSAGEBOX_RESULT res = default;
            OwnDesktop.Run(() => res = PressAfterAWhile((int)MESSAGEBOX_RESULT.IDCANCEL, static () => MessageBoxUtilities.Show(nameof(Show_WaitsForAnAnswerWithoutATimeout), nameof(MessageBoxUtilitiesTests), MESSAGEBOX_STYLE.MB_OKCANCEL, 0)));

            // Assert
            Assert.Equal(MESSAGEBOX_RESULT.IDCANCEL, res);
        }

        /// <summary>
        /// Shows a box and presses one of its buttons a moment after it appears.
        /// </summary>
        /// <param name="buttonId">The identifier of the button to press.</param>
        /// <param name="show">The call that shows the box.</param>
        /// <returns>What the call answered.</returns>
        private static MESSAGEBOX_RESULT PressAfterAWhile(int buttonId, Func<MESSAGEBOX_RESULT> show)
        {
            // Its own timer identifier leaves the box's timer alone.
            TIMERPROC onTimer = (hWnd, _, idEvent, _) =>
            {
                _ = PInvoke.KillTimer(hWnd, idEvent);
                _ = PInvoke.PostMessage(hWnd, PInvoke.WM_COMMAND, (nuint)buttonId, default);
            };

            // The box is the first window this thread activates.
            bool watching = false;
            HOOKPROC onHook = (code, wParam, lParam) =>
            {
                if (!watching && code == (int)PInvoke.HCBT_ACTIVATE)
                {
                    watching = true;
                    unsafe
                    {
                        _ = PInvoke.SetTimer((HWND)NativeMethods.ToAddress((void*)wParam.Value), PressTimerId, PressDelay, onTimer);
                    }
                }
                return PInvoke.CallNextHookEx(default(HHOOK), code, wParam, lParam);
            };

            // Show the box with the hook in place.
            MESSAGEBOX_RESULT res;
            using (NativeMethods.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_CBT, onHook, PInvoke.GetCurrentThreadId()))
            {
                res = show();
            }
            GC.KeepAlive(onHook);
            GC.KeepAlive(onTimer);
            return res;
        }

        /// <summary>
        /// The identifier of the timer that presses the button.
        /// </summary>
        private const nuint PressTimerId = 2;

        /// <summary>
        /// How many milliseconds to wait before pressing the button.
        /// </summary>
        private const uint PressDelay = 250;
    }
}
