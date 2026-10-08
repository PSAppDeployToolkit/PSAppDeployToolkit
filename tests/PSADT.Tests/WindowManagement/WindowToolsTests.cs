using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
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
    /// Only the reading members are covered. Bringing a window to the front takes the focus away from
    /// whatever the person at the machine was doing and attaches thread input to do it, which is a change
    /// to the machine's state rather than a query about it.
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
            Assert.NotNull(Record.Exception(static () => WindowTools.GetWindowText(InvalidWindowHandle)));
        }

        /// <summary>
        /// Verifies that a handle that names no window is not attributed to a process.
        /// </summary>
        [Fact]
        public void GetWindowThreadProcessId_FailsForAHandleThatNamesNoWindow()
        {
            Assert.NotNull(Record.Exception(static () => WindowTools.GetWindowThreadProcessId(InvalidWindowHandle)));
        }

        /// <summary>
        /// Verifies that a window's text, where there is any, has had its surrounding space removed and is
        /// never blank - the distinction the wrapper exists to make, since a window titled with spaces is
        /// no more use to a caller than one with no title at all.
        /// </summary>
        [Fact]
        public void GetWindowText_ReportsTrimmedTextOrNothing()
        {
            Assert.All(TextOfEveryWindowStillOpen(), static text => Assert.Equal(text.Trim(), text));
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
        /// Verifies that a process identifier of zero is refused, since it names the idle process, which has no
        /// windows, and a caller passing one has lost track of the process it meant.
        /// </summary>
        [Fact]
        public void GetMainWindowHandle_RefusesAProcessIdOfZero()
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => WindowTools.GetMainWindowHandle(0));
        }

        /// <summary>
        /// Verifies that owned and hidden windows are passed over for the visible, unowned window beneath them.
        /// </summary>
        [Fact]
        public void GetMainWindowHandle_PassesOverOwnedAndHiddenWindows()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: an owned window sits above its owner, and a new window above those already there
                HWND main = CreateTestWindow(HWND.Null, visible: true);
                HWND owned = CreateTestWindow(main, visible: true);
                HWND hidden = CreateTestWindow(HWND.Null, visible: false);
                ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows();
                Assert.InRange(windows.IndexOf(owned), 0, windows.IndexOf(main) - 1);
                Assert.InRange(windows.IndexOf(hidden), 0, windows.IndexOf(main) - 1);

                // Act & Assert
                Assert.Equal(main, WindowTools.GetMainWindowHandle(PInvoke.GetCurrentProcessId()));
            });
        }

        /// <summary>
        /// Verifies that a desktop with no windows on it is reported as holding no main window rather than raised.
        /// </summary>
        [Fact]
        public void GetMainWindowHandle_ReportsNothingOnAnEmptyDesktop()
        {
            PrivateDesktop.Run(static () => Assert.Equal(HWND.Null, WindowTools.GetMainWindowHandle(PInvoke.GetCurrentProcessId())));
        }

        /// <summary>
        /// Verifies that a process whose windows are all owned or hidden is reported as having no main window.
        /// </summary>
        [Fact]
        public void GetMainWindowHandle_ReportsNothingWithoutAVisibleUnownedWindow()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND hidden = CreateTestWindow(HWND.Null, visible: false);
                _ = CreateTestWindow(hidden, visible: true);

                // Act & Assert
                Assert.Equal(HWND.Null, WindowTools.GetMainWindowHandle(PInvoke.GetCurrentProcessId()));
            });
        }

        /// <summary>
        /// Verifies that a window is only reported as the main window of the process that created it.
        /// </summary>
        [Fact]
        public void GetMainWindowHandle_ReportsNothingForAnotherProcess()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND main = CreateTestWindow(HWND.Null, visible: true);

                // Act & Assert
                Assert.Equal(main, WindowTools.GetMainWindowHandle(PInvoke.GetCurrentProcessId()));
                Assert.Equal(HWND.Null, WindowTools.GetMainWindowHandle(SystemProcessId));
            });
        }

        /// <summary>
        /// Verifies that the candidate highest in the Z order is reported when a process has more than one, as the
        /// framework's own search does.
        /// </summary>
        [Fact]
        public void GetMainWindowHandle_ReportsTheHighestCandidate()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: a new window sits above those already there
                HWND lower = CreateTestWindow(HWND.Null, visible: true);
                HWND upper = CreateTestWindow(HWND.Null, visible: true);
                ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows();
                Assert.InRange(windows.IndexOf(upper), 0, windows.IndexOf(lower) - 1);

                // Act & Assert
                Assert.Equal(upper, WindowTools.GetMainWindowHandle(PInvoke.GetCurrentProcessId()));
            });
        }

        /// <summary>
        /// Verifies that windows closing while the search runs are passed over rather than failing it.
        /// </summary>
        /// <remarks>
        /// A second thread creates and destroys windows above the main window until a search meets one that closed
        /// after being checked for, which shows up as an exception the search swallowed.
        /// </remarks>
        [Fact]
        public void GetMainWindowHandle_PassesOverWindowsThatCloseDuringTheSearch()
        {
            // Arrange
            using ManualResetEventSlim searched = new();
            List<Exception> swallowed = [];

            // Act
            PrivateDesktop.Run(
                () =>
                {
                    int threadId = Environment.CurrentManagedThreadId;
                    void RecordException(object? sender, FirstChanceExceptionEventArgs e)
                    {
                        if (Environment.CurrentManagedThreadId == threadId)
                        {
                            swallowed.Add(e.Exception);
                        }
                    }

                    AppDomain.CurrentDomain.FirstChanceException += RecordException;
                    try
                    {
                        uint processId = PInvoke.GetCurrentProcessId();
                        HWND main = CreateTestWindow(HWND.Null, visible: true);
                        Stopwatch elapsed = Stopwatch.StartNew();
                        while (swallowed.Count is 0 && elapsed.Elapsed < TimeSpan.FromSeconds(30))
                        {
                            Assert.Equal(main, WindowTools.GetMainWindowHandle(processId));
                        }
                    }
                    finally
                    {
                        AppDomain.CurrentDomain.FirstChanceException -= RecordException;
                        searched.Set();
                    }
                },
                () =>
                {
                    while (!searched.IsSet)
                    {
                        DestroyTestWindow(CreateTestWindow(HWND.Null, visible: false));
                    }
                });

            // Assert
            Assert.SkipWhen(swallowed.Count is 0, "No window closed between being checked for and being asked about.");
            Assert.All(swallowed, static exception => Assert.Equal((int)WIN32_ERROR.ERROR_INVALID_WINDOW_HANDLE, Assert.IsType<Win32Exception>(exception).NativeErrorCode));
        }

        /// <summary>
        /// The identifier of the System process, which has no windows.
        /// </summary>
        private const uint SystemProcessId = 4;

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
        /// Creates a window on the calling thread, shown without being activated if it is to be visible.
        /// </summary>
        /// <param name="owner">The window that owns the new one, or <see cref="HWND.Null"/> for none.</param>
        /// <param name="visible">Whether the window is shown.</param>
        /// <returns>A handle to the new window.</returns>
        /// <exception cref="Win32Exception">Thrown if the window could not be created.</exception>
        private static HWND CreateTestWindow(HWND owner, bool visible)
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string? lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            const uint WS_POPUP = 0x80000000;
            HWND window = (HWND)CreateWindowExW(0, "STATIC", lpWindowName: null, WS_POPUP, 0, 0, 1, 1, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (window == HWND.Null)
            {
                throw new Win32Exception();
            }
            if (visible)
            {
                // Activating it would have the text services add visible windows of their own.
                _ = PInvoke.ShowWindow(window, Windows.Win32.UI.WindowsAndMessaging.SHOW_WINDOW_CMD.SW_SHOWNA);
            }
            return window;
        }

        /// <summary>
        /// Destroys a window the calling thread created.
        /// </summary>
        /// <param name="window">The window to destroy.</param>
        /// <exception cref="Win32Exception">Thrown if the window could not be destroyed.</exception>
        private static void DestroyTestWindow(HWND window)
        {
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DestroyWindow(IntPtr hWnd);
            if (DestroyWindow(window) is 0)
            {
                throw new Win32Exception();
            }
        }
    }
}
