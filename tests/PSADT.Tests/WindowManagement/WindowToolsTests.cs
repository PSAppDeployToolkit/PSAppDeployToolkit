using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PSADT.Tests.TestHelpers;
using PSADT.WindowManagement;
using Windows.Win32;
using Windows.Win32.Foundation;
using Xunit;

namespace PSADT.Tests.WindowManagement
{
    /// <summary>
    /// Tests the thin wrappers around the window enumeration the rest of this namespace is built on.
    /// </summary>
    /// <remarks>
    /// The reading members are covered, and asking a window to close, which the tests only ever ask of windows
    /// of their own. Bringing a window to the front takes the focus away from whatever the person at the machine
    /// was doing and attaches thread input to do it, which is a change to the machine's state rather than a query
    /// about it. Only its refusal of a window that doesn't answer is tested, on a desktop of its own.
    /// <para>
    /// Nothing asserts that a particular window exists on the machine's desktop, since the set of windows there
    /// depends entirely on what happens to be running; the main-window tests make their own on a private desktop
    /// instead. Nor does anything assume a window enumerated a moment ago is still there:
    /// these wrappers are loud rather than forgiving, and a window closing between being listed and being
    /// asked about produces an exception rather than an empty answer. The tests below allow for that
    /// wherever they walk over what was enumerated.
    /// </para>
    /// </remarks>
    public sealed class WindowToolsTests
    {
        /// <summary>
        /// Verifies that another thread's window that doesn't answer is refused before anything is done to it.
        /// </summary>
        /// <remarks>A hung application's window used to hold the close-apps loop until it answered.</remarks>
        [Fact]
        public void BringWindowToFront_RefusesAWindowThatDoesNotAnswer()
        {
            // Arrange: a window whose thread stops taking messages
            using ManualResetEventSlim created = new();
            using ManualResetEventSlim release = new();
            HWND window = HWND.Null;
            Win32Exception? thrown = null;
            PrivateDesktop.Run(
                () =>
                {
                    window = PrivateDesktop.CreateWindow(HWND.Null, visible: true);
                    created.Set();
                    release.Wait(CancellationToken.None);
                },
                () =>
                {
                    try
                    {
                        created.Wait(CancellationToken.None);

                        // Act
                        thrown = Assert.Throws<Win32Exception>(() => WindowTools.BringWindowToFront(window));
                    }
                    finally
                    {
                        release.Set();
                    }
                });

            // Assert
            Assert.NotNull(thrown);
            Assert.Equal((int)WIN32_ERROR.ERROR_TIMEOUT, thrown.NativeErrorCode);
        }

        /// <summary>
        /// Verifies that the enumeration yields real, distinct handles, since the callers above it look
        /// each one up and would do so twice for a duplicate.
        /// </summary>
        [Fact]
        public void EnumWindows_YieldsDistinctRealHandles()
        {
            // Act
            ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows();

            // Assert
            Assert.DoesNotContain(HWND.Null, windows);
            Assert.Equal(windows.Count, windows.Distinct().Count());
        }

        /// <summary>
        /// Verifies that a desktop with no windows on it yields an empty enumeration rather than a failure.
        /// </summary>
        [Fact]
        public void EnumWindows_YieldsNothingOnAnEmptyDesktop()
        {
            PrivateDesktop.Run(static () => Assert.Empty(WindowTools.EnumWindows()));
        }

        /// <summary>
        /// Verifies that a handle naming no window is reported as such rather than refused, since
        /// answering that is the whole point of the test - it is what lets a caller pass over a window
        /// that has closed since it was enumerated.
        /// </summary>
        [Fact]
        public void IsWindow_ReportsAHandleThatNamesNoWindow()
        {
            Assert.False(WindowTools.IsWindow(InvalidWindowHandle));
            Assert.False(WindowTools.IsWindow(HWND.Null));
        }

        /// <summary>
        /// Verifies that the handles the enumeration yields are windows, since a caller checking one
        /// before using it would otherwise pass over every window on the machine.
        /// </summary>
        /// <remarks>
        /// Asserted of the set rather than of every handle: a window enumerated a moment ago may have
        /// closed by the time it is asked about, and that is exactly the case being catered for.
        /// </remarks>
        [Fact]
        public void IsWindow_ConfirmsEnumeratedWindows()
        {
            // Act
            ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows();

            // Assert
            if (windows.Count > 0)
            {
                Assert.Contains(windows, static window => WindowTools.IsWindow(window));
            }
        }

        /// <summary>
        /// Verifies that a handle of nothing at all is refused rather than being asked about, since it
        /// cannot name a window and a caller passing one has lost track of what it holds.
        /// </summary>
        [Fact]
        public void GetWindowText_RefusesAHandleOfNothing()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => WindowTools.GetWindowText(HWND.Null));
        }

        /// <summary>
        /// Verifies that a handle of nothing at all is refused rather than being attributed to a process.
        /// </summary>
        [Fact]
        public void GetWindowThreadProcessId_RefusesAHandleOfNothing()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => WindowTools.GetWindowThreadProcessId(HWND.Null));
        }

        /// <summary>
        /// Verifies that a handle that names no window fails loudly rather than being reported as a window
        /// with no text, which a caller would then treat as an untitled window it could act on.
        /// </summary>
        [Fact]
        public void GetWindowText_FailsForAHandleThatNamesNoWindow()
        {
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, Assert.Throws<Win32Exception>(static () => WindowTools.GetWindowText(InvalidWindowHandle)).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a handle that names no window is not attributed to a process.
        /// </summary>
        [Fact]
        public void GetWindowThreadProcessId_FailsForAHandleThatNamesNoWindow()
        {
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, Assert.Throws<Win32Exception>(static () => WindowTools.GetWindowThreadProcessId(InvalidWindowHandle)).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that a window's text, where there is any, has had its surrounding space removed and is
        /// never blank - the distinction the wrapper exists to make, since a window titled with spaces is
        /// no more use to a caller than one with no title at all.
        /// </summary>
        [Fact]
        public void GetWindowText_ReportsTrimmedTextOrNothing()
        {
            Assert.All(TextOfEveryWindowStillOpen(), static text =>
            {
                Assert.False(string.IsNullOrWhiteSpace(text));
                Assert.Equal(text.Trim(), text);
            });
        }

        /// <summary>
        /// Verifies that a padded title comes back trimmed and a blank one as nothing.
        /// </summary>
        [Fact]
        public void GetWindowText_TrimsAPaddedTitleAndGivesNothingForABlankOne()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND padded = PrivateDesktop.CreateWindow(HWND.Null, visible: false, title: "  padded  ");
                HWND blank = PrivateDesktop.CreateWindow(HWND.Null, visible: false, title: "   ");

                // Act & Assert
                Assert.Equal("padded", WindowTools.GetWindowText(padded));
                Assert.Null(WindowTools.GetWindowText(blank));
            });
        }

        /// <summary>
        /// Verifies that each enumerated window is attributed to a process, since a window that belongs to
        /// nothing cannot be shown to a person as something to close.
        /// </summary>
        [Fact]
        public void GetWindowThreadProcessId_AttributesEnumeratedWindows()
        {
            // Act
            List<uint> attributed = [];
            foreach (HWND window in WindowTools.EnumWindows())
            {
                uint processId = 0;
                if (Record.Exception(() => processId = WindowTools.GetWindowThreadProcessId(window)) is null)
                {
                    attributed.Add(processId);
                }
            }

            // Assert
            Assert.All(attributed, static processId => Assert.True(processId > 0, "A window was attributed to a process with no identifier."));
        }

        /// <summary>
        /// Verifies that owned and hidden windows are passed over for the visible, unowned window beneath them.
        /// </summary>
        [Fact]
        public void GetMainWindowHandles_PassesOverOwnedAndHiddenWindows()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: an owned window sits above its owner, and a new window above those already there
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true);
                HWND owned = PrivateDesktop.CreateWindow(main, visible: true);
                HWND hidden = PrivateDesktop.CreateWindow(HWND.Null, visible: false);
                ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows();
                Assert.InRange(windows.IndexOf(owned), 0, windows.IndexOf(main) - 1);
                Assert.InRange(windows.IndexOf(hidden), 0, windows.IndexOf(main) - 1);

                // Act & Assert
                Assert.Equal(main, Assert.Contains(PInvoke.GetCurrentProcessId(), WindowTools.GetMainWindowHandles(windows)));
            });
        }

        /// <summary>
        /// Verifies that a process whose windows are all owned or hidden is left out, as one with no main window.
        /// </summary>
        [Fact]
        public void GetMainWindowHandles_LeavesOutAProcessWithoutAVisibleUnownedWindow()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND hidden = PrivateDesktop.CreateWindow(HWND.Null, visible: false);
                _ = PrivateDesktop.CreateWindow(hidden, visible: true);

                // Act & Assert
                Assert.DoesNotContain(PInvoke.GetCurrentProcessId(), WindowTools.GetMainWindowHandles(WindowTools.EnumWindows()));
            });
        }

        /// <summary>
        /// Verifies that a main window is listed under the process that created it, and under no other.
        /// </summary>
        [Fact]
        public void GetMainWindowHandles_ListsAMainWindowUnderItsOwnProcess()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true);

                // Act
                KeyValuePair<uint, HWND> entry = Assert.Single(WindowTools.GetMainWindowHandles(WindowTools.EnumWindows()));

                // Assert
                Assert.Equal(PInvoke.GetCurrentProcessId(), entry.Key);
                Assert.Equal(main, entry.Value);
            });
        }

        /// <summary>
        /// Verifies that the candidate highest in the Z order is a process's main window when it has more than one, as
        /// the framework's own search finds it.
        /// </summary>
        [Fact]
        public void GetMainWindowHandles_ChoosesTheHighestCandidate()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: a new window sits above those already there
                HWND lower = PrivateDesktop.CreateWindow(HWND.Null, visible: true);
                HWND upper = PrivateDesktop.CreateWindow(HWND.Null, visible: true);
                ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows();
                Assert.InRange(windows.IndexOf(upper), 0, windows.IndexOf(lower) - 1);

                // Act & Assert
                Assert.Equal(upper, Assert.Contains(PInvoke.GetCurrentProcessId(), WindowTools.GetMainWindowHandles(windows)));
            });
        }

        /// <summary>
        /// Verifies that a window that closed after being listed is passed over, so the main window beneath it is still
        /// found.
        /// </summary>
        [Fact]
        public void GetMainWindowHandles_PassesOverAWindowThatHasClosed()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: a candidate above the main window, closed once the windows have been listed
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true);
                HWND closed = PrivateDesktop.CreateWindow(HWND.Null, visible: true);
                ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows();
                Assert.InRange(windows.IndexOf(closed), 0, windows.IndexOf(main) - 1);
                PrivateDesktop.DestroyWindow(closed);

                // Act & Assert
                Assert.Equal(main, Assert.Contains(PInvoke.GetCurrentProcessId(), WindowTools.GetMainWindowHandles(windows)));
            });
        }

        /// <summary>
        /// Verifies that a handle of nothing at all is refused rather than being asked to close.
        /// </summary>
        [Fact]
        public void PostCloseMessage_RefusesAHandleOfNothing()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => WindowTools.PostCloseMessage(HWND.Null));
        }

        /// <summary>
        /// Verifies that a handle that names no window fails loudly rather than being reported as a disabled window,
        /// which a caller would put down to a modal dialog.
        /// </summary>
        [Fact]
        public void PostCloseMessage_FailsForAHandleThatNamesNoWindow()
        {
            Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, Assert.Throws<Win32Exception>(static () => WindowTools.PostCloseMessage(InvalidWindowHandle)).NativeErrorCode);
        }

        /// <summary>
        /// Verifies that an enabled window is posted a close message.
        /// </summary>
        [Fact]
        public void PostCloseMessage_PostsACloseMessageToAnEnabledWindow()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND window = PrivateDesktop.CreateWindow(HWND.Null, visible: false);

                // Act
                bool posted = WindowTools.PostCloseMessage(window);

                // Assert: taking it off the queue again means the window never acts on it
                Assert.True(posted);
                Assert.True(TakePostedMessage(window, PInvoke.WM_CLOSE));
            });
        }

        /// <summary>
        /// Verifies that a disabled window, as one showing a modal dialog usually is, is left alone rather than posted a
        /// close message it would act on with the dialog still open.
        /// </summary>
        [Fact]
        public void PostCloseMessage_LeavesADisabledWindowAlone()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND window = PrivateDesktop.CreateWindow(HWND.Null, visible: false);
                DisableWindow(window);

                // Act
                bool posted = WindowTools.PostCloseMessage(window);

                // Assert
                Assert.False(posted);
                Assert.False(TakePostedMessage(window, PInvoke.WM_CLOSE));
            });
        }

        /// <summary>
        /// A handle that is not nothing, but names no window either.
        /// </summary>
        private static readonly HWND InvalidWindowHandle = (HWND)(nint)int.MaxValue;

        /// <summary>
        /// The text of every enumerated window that was still open by the time it was asked, and that had
        /// any text to report.
        /// </summary>
        /// <returns>The window titles.</returns>
        private static IReadOnlyList<string> TextOfEveryWindowStillOpen()
        {
            List<string> titles = [];
            foreach (HWND window in WindowTools.EnumWindows())
            {
                string? title = null;
                if (Record.Exception(() => title = WindowTools.GetWindowText(window)) is null && title is not null)
                {
                    titles.Add(title);
                }
            }
            return titles;
        }

        /// <summary>
        /// Disables a window, as showing a modal dialog over it would.
        /// </summary>
        /// <param name="window">The window to disable.</param>
        private static void DisableWindow(HWND window)
        {
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int EnableWindow(IntPtr hWnd, int bEnable);
            _ = EnableWindow(window, 0);
        }

        /// <summary>
        /// Takes a message posted to a window off the calling thread's queue, if one is waiting there.
        /// </summary>
        /// <param name="window">A window the calling thread created.</param>
        /// <param name="message">The message to take.</param>
        /// <returns><see langword="true"/> if the message was waiting; otherwise, <see langword="false"/>.</returns>
        private static bool TakePostedMessage(HWND window, uint message)
        {
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int PeekMessageW(byte[] lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
            const uint PM_REMOVE = 0x0001;
            return PeekMessageW(new byte[64], window, message, message, PM_REMOVE) is not 0;
        }
    }
}
