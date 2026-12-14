using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using PSADT.Tests.TestHelpers;
using PSADT.WindowManagement;
using Windows.Win32.Foundation;
using Xunit;

namespace PSADT.Tests.WindowManagement
{
    /// <summary>
    /// Tests the description of a single window, and finding the visible windows belonging to processes with the
    /// filters a caller narrows them by.
    /// </summary>
    /// <remarks>
    /// A description is what a caller receives for each window found and what it passes back to act on one, so it
    /// crosses the boundary between finding and doing. It is built from values already read off the window, so what
    /// is worth pinning is that it keeps them and that two descriptions of the same window compare equal - which is
    /// what lets a caller tell whether the set of windows has changed. Only finding windows builds one, so the tests
    /// of the description itself reach its constructor by reflection.
    /// <para>
    /// Nothing here asserts that a particular window is found on the machine's desktop: what is on screen there
    /// depends entirely on what is running, and a run on a build agent may see nothing at all. So those tests fall
    /// into two groups - the filters that must be refused, which hold on any machine, and the shape of whatever is
    /// found, which holds whether that is one window or none. The rest make their own windows on a private desktop,
    /// where what is found is exactly what they made.
    /// </para>
    /// <para>
    /// The refusals are worth pinning for a reason beyond the message: finding windows returns an iterator, and a
    /// method whose validation lives in the iterator body would defer every one of those checks until the
    /// caller began enumerating - by which point the caller has lost the context the mistake was made in.
    /// The tests below never enumerate, so a check that moved into the iterator would stop being seen.
    /// </para>
    /// </remarks>
    public sealed class WindowInfoTests
    {
        /// <summary>
        /// Verifies that every value handed in is the value read back.
        /// </summary>
        [Fact]
        public void WindowInfo_KeepsWhatItIsGiven()
        {
            // Act
            WindowInfo window = NewWindowInfo("A window title", 0x1234, "notepad", 4321, 0x5678);

            // Assert
            Assert.Equal("A window title", window.WindowTitle);
            Assert.Equal(0x1234, window.WindowHandle);
            Assert.Equal("notepad", window.ParentProcess);
            Assert.Equal(4321u, window.ParentProcessId);
            Assert.Equal(0x5678, window.ParentProcessMainWindowHandle);
        }

        /// <summary>
        /// Verifies that two descriptions of the same window are equal, since a caller watching for a
        /// change compares one set against another rather than window by window.
        /// </summary>
        [Fact]
        public void Equality_IsByEveryValue()
        {
            // Arrange
            WindowInfo window = NewWindowInfo("A window title", 0x1234, "notepad", 4321, 0x5678);

            // Assert
            Assert.Equal(window, NewWindowInfo("A window title", 0x1234, "notepad", 4321, 0x5678));
            Assert.NotEqual(window, NewWindowInfo("Another title", 0x1234, "notepad", 4321, 0x5678));
            Assert.NotEqual(window, NewWindowInfo("A window title", 0x9999, "notepad", 4321, 0x5678));
            Assert.NotEqual(window, NewWindowInfo("A window title", 0x1234, "wordpad", 4321, 0x5678));
            Assert.NotEqual(window, NewWindowInfo("A window title", 0x1234, "notepad", 9999, 0x5678));
            Assert.NotEqual(window, NewWindowInfo("A window title", 0x1234, "notepad", 4321, 0x9999));
        }

        /// <summary>
        /// Verifies that equal descriptions hash alike, so a set of them behaves.
        /// </summary>
        [Fact]
        public void GetHashCode_AgreesWithEquality()
        {
            Assert.Equal(
                NewWindowInfo("A window title", 0x1234, "notepad", 4321, 0x5678).GetHashCode(),
                NewWindowInfo("A window title", 0x1234, "notepad", 4321, 0x5678).GetHashCode());
        }

        /// <summary>
        /// Verifies that a window record rejects a blank title, since a window with no text is skipped by
        /// the enumerator and should never reach the record.
        /// </summary>
        /// <param name="windowTitle">The blank title to reject.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void WindowInfo_RejectsABlankTitle(string windowTitle)
        {
            _ = Assert.Throws<ArgumentException>(() => NewWindowInfo(windowTitle, 1, "notepad", 100, 2));
        }

        /// <summary>
        /// Verifies that a window record keeps the blank owning process name an image named ".exe" gives.
        /// </summary>
        /// <param name="parentProcess">The blank process name to keep.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void WindowInfo_KeepsABlankParentProcess(string parentProcess)
        {
            Assert.Equal(parentProcess, NewWindowInfo("Untitled - Notepad", 1, parentProcess, 100, 2).ParentProcess);
        }

        /// <summary>
        /// Verifies that an unpaired surrogate in the owning process name becomes U+FFFD.
        /// </summary>
        [Fact]
        public void WindowInfo_ReplacesAnUnpairedSurrogateInTheParentProcess()
        {
            Assert.Equal("app\uFFFD", NewWindowInfo("Untitled - Notepad", 1, "app\uD83D", 100, 2).ParentProcess);
        }

        /// <summary>
        /// Verifies that a description with no title or process at all is refused, since neither a window with no
        /// title nor one belonging to nothing is something a caller can act on.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void WindowInfo_RefusesANullTitleOrProcess()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => NewWindowInfo(null!, 0x1234, "notepad", 4321, 0x5678));
            _ = Assert.Throws<ArgumentNullException>(static () => NewWindowInfo("A window title", 0x1234, null!, 4321, 0x5678));
        }

        /// <summary>
        /// Verifies that a window record survives serialisation with its pointer-sized handles intact,
        /// which is how a window found in the user's session is reported back.
        /// </summary>
        [Fact]
        public void WindowInfo_DataContractRoundTripsTheHandles()
        {
            // Arrange
            WindowInfo original = NewWindowInfo("Untitled - Notepad", int.MaxValue, "notepad", 1234, -1);
            DataContractSerializer serializer = new(typeof(WindowInfo));

            // Act
            using MemoryStream stream = new();
            serializer.WriteObject(stream, original);
            stream.Position = 0;
            object? deserialized = serializer.ReadObject(stream);
            Assert.NotNull(deserialized);
            WindowInfo restored = (WindowInfo)deserialized;

            // Assert
            Assert.Equal(original, restored);
            Assert.Equal(original.WindowHandle, restored.WindowHandle);
            Assert.Equal(original.ParentProcessMainWindowHandle, restored.ParentProcessMainWindowHandle);
        }

        /// <summary>
        /// Verifies that an empty filter list is refused as soon as it is passed, for each of the filters
        /// that takes one.
        /// </summary>
        /// <remarks>
        /// An empty list is a caller that meant to narrow the search and lost the contents of what it was
        /// narrowing by, which would otherwise read as "do not narrow at all" and return everything.
        /// </remarks>
        [Fact]
        public void Get_RefusesAnEmptyFilterImmediately()
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => WindowInfo.Get(parentProcessFilter: []));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => WindowInfo.Get(parentProcessIdFilter: []));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => WindowInfo.Get(parentProcessMainWindowHandleFilter: []));
            _ = Assert.Throws<ArgumentOutOfRangeException>(static () => WindowInfo.Get(windowHandleFilter: []));
        }

        /// <summary>
        /// Verifies that a title pattern with no content is refused as soon as it is passed, since one
        /// matches every window and cannot be what the caller meant.
        /// </summary>
        /// <param name="windowTitleRegex">The blank pattern to refuse.</param>
        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void Get_RefusesABlankTitlePatternImmediately(string windowTitleRegex)
        {
            _ = Assert.Throws<ArgumentException>(() => WindowInfo.Get(windowTitleRegex: windowTitleRegex));
        }

        /// <summary>
        /// Verifies that omitting every filter is allowed, since that is how a caller asks for all of the
        /// visible windows.
        /// </summary>
        [Fact]
        public void Get_AllowsNoFiltersAtAll()
        {
            Assert.Null(Record.Exception(static () => _ = WindowInfo.Get().ToList()));
        }

        /// <summary>
        /// Verifies that every window reported is described completely, since each one may be shown to a
        /// person and acted on afterwards.
        /// </summary>
        [Fact]
        public void Get_DescribesEveryWindowItReports()
        {
            Assert.All(WindowInfo.Get(), static window =>
            {
                Assert.False(string.IsNullOrWhiteSpace(window.WindowTitle));
                Assert.NotEqual(0, window.WindowHandle);
                Assert.False(string.IsNullOrWhiteSpace(window.ParentProcess));
                Assert.True(window.ParentProcessId > 0, "A window was attributed to a process with no identifier.");
            });
        }

        /// <summary>
        /// Verifies that a window handle nothing owns matches nothing, which is the filter doing its work
        /// rather than being ignored.
        /// </summary>
        [Fact]
        public void Get_ReportsNothingForAHandleThatOwnsNoWindow()
        {
            Assert.Empty(WindowInfo.Get(windowHandleFilter: [int.MaxValue]));
        }

        /// <summary>
        /// Verifies that a title pattern nothing can match reports nothing.
        /// </summary>
        [Fact]
        public void Get_ReportsNothingForATitleThatCannotMatch()
        {
            Assert.Empty(WindowInfo.Get(windowTitleRegex: "^PSADTNoSuchWindowTitleForTesting$"));
        }

        /// <summary>
        /// Verifies that a process name nothing is running under matches nothing.
        /// </summary>
        [Fact]
        public void Get_ReportsNothingForAProcessThatIsNotRunning()
        {
            Assert.Empty(WindowInfo.Get(parentProcessFilter: ["PSADTNoSuchProcessNameForTesting"]));
        }

        /// <summary>
        /// Verifies that a title holding an unpaired surrogate is reported with U+FFFD in its place.
        /// </summary>
        /// <remarks>The binary XML writer refuses an unpaired surrogate.</remarks>
        [Fact]
        public void Get_ReplacesAnUnpairedSurrogateInATitle()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: a title cut inside an emoji's pair
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true, "PSADT \uD83D window");

                // Act
                WindowInfo window = Assert.Single(WindowInfo.Get(windowHandleFilter: [(nint)main]));

                // Assert
                Assert.Equal("PSADT \uFFFD window", window.WindowTitle);
            });
        }

        /// <summary>
        /// Verifies that narrowing by process name reports only that process's windows, so a caller asking
        /// about one application is not shown another's.
        /// </summary>
        /// <remarks>This process's window is the only one on the desktop, so a filter left unapplied would find it for the kernel's process too.</remarks>
        [Fact]
        public void Get_NarrowsByProcessName()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                using Process current = Process.GetCurrentProcess();
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true, "PSADT main window");

                // Act & Assert: found by this process's name, not the kernel's
                Assert.Equal((nint)main, Assert.Single(WindowInfo.Get(parentProcessFilter: [current.ProcessName])).WindowHandle);
                Assert.Empty(WindowInfo.Get(parentProcessFilter: ["System"]));
            });
        }

        /// <summary>
        /// Verifies that narrowing by process identifier reports only that process's windows.
        /// </summary>
        /// <remarks>This process's window is the only one on the desktop, so a filter left unapplied would find it for the kernel's process too.</remarks>
        [Fact]
        public void Get_NarrowsByProcessIdentifier()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                using Process current = Process.GetCurrentProcess();
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true, "PSADT main window");

                // Act & Assert: found by this process's identifier, not the kernel's
                Assert.Equal((nint)main, Assert.Single(WindowInfo.Get(parentProcessIdFilter: [(uint)current.Id])).WindowHandle);
                Assert.Empty(WindowInfo.Get(parentProcessIdFilter: [4]));
            });
        }

        /// <summary>
        /// Verifies that each titled window of a process with a main window is described with that process and its
        /// main window, in Z order.
        /// </summary>
        [Fact]
        public void Get_DescribesTheWindowsOfAProcessWithAMainWindow()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: a main window and an owned window sitting above it
                using Process current = Process.GetCurrentProcess();
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true, "PSADT main window");
                HWND owned = PrivateDesktop.CreateWindow(main, visible: true, "PSADT owned window");

                // Act
                IReadOnlyList<WindowInfo> windows = [.. WindowInfo.Get(parentProcessIdFilter: [(uint)current.Id])];

                // Assert
                Assert.Equal<nint[]>([owned, main], [.. windows.Select(static w => w.WindowHandle)]);
                Assert.Equal<string[]>(["PSADT owned window", "PSADT main window"], [.. windows.Select(static w => w.WindowTitle)]);
                Assert.All(windows, w =>
                {
                    Assert.Equal(current.ProcessName, w.ParentProcess);
                    Assert.Equal((uint)current.Id, w.ParentProcessId);
                    Assert.Equal((nint)main, w.ParentProcessMainWindowHandle);
                });
            });
        }

        /// <summary>
        /// Verifies that the windows of a process with no main window are left out, however visible and titled they are.
        /// </summary>
        [Fact]
        public void Get_LeavesOutAProcessWithoutAMainWindow()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: a titled window whose owner is hidden, so the process has no main window
                using Process current = Process.GetCurrentProcess();
                HWND hidden = PrivateDesktop.CreateWindow(HWND.Null, visible: false);
                _ = PrivateDesktop.CreateWindow(hidden, visible: true, "PSADT owned window");

                // Act & Assert
                Assert.Empty(WindowInfo.Get(parentProcessIdFilter: [(uint)current.Id]));
            });
        }

        /// <summary>
        /// Verifies that narrowing by main window handle keeps the windows of the process with that main window, and
        /// that a handle which is not a main window matches nothing.
        /// </summary>
        [Fact]
        public void Get_NarrowsByMainWindowHandle()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true, "PSADT main window");
                HWND owned = PrivateDesktop.CreateWindow(main, visible: true, "PSADT owned window");

                // Act & Assert
                Assert.Equal<nint[]>([owned, main], [.. WindowInfo.Get(parentProcessMainWindowHandleFilter: [main]).Select(static w => w.WindowHandle)]);
                Assert.Empty(WindowInfo.Get(parentProcessMainWindowHandleFilter: [owned]));
            });
        }

        /// <summary>
        /// Verifies that a window is described with its process's main window even when the handle filter leaves that
        /// main window out, since the main window is found among all of the windows rather than those asked about.
        /// </summary>
        [Fact]
        public void Get_FindsTheMainWindowOutsideTheHandleFilter()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true, "PSADT main window");
                HWND owned = PrivateDesktop.CreateWindow(main, visible: true, "PSADT owned window");

                // Act
                WindowInfo window = Assert.Single(WindowInfo.Get(windowHandleFilter: [owned]));

                // Assert
                Assert.Equal((nint)owned, window.WindowHandle);
                Assert.Equal((nint)main, window.ParentProcessMainWindowHandle);
            });
        }

        /// <summary>
        /// Verifies that each filter on the options object is passed through to the same filtering, since it is the form
        /// the module hands filters over in.
        /// </summary>
        /// <remarks>Each filter is given a value that finds windows and one that finds none, so a filter dropped or swapped
        /// on the way through either finds a window it shouldn't or misses one.</remarks>
        [Fact]
        public void Get_AppliesTheFiltersOnTheOptions()
        {
            PrivateDesktop.Run(static () =>
            {
                // Arrange: a main window and an owned window sitting above it
                using Process current = Process.GetCurrentProcess();
                HWND main = PrivateDesktop.CreateWindow(HWND.Null, visible: true, "PSADT main window");
                HWND owned = PrivateDesktop.CreateWindow(main, visible: true, "PSADT owned window");
                static nint[] Found(string? title = null, nint[]? handles = null, string[]? names = null, uint[]? ids = null, nint[]? mainWindows = null)
                {
                    WindowInfoOptions options = new(
                        windowTitleRegex: title,
                        windowHandleFilter: handles is not null ? new ReadOnlyCollection<nint>(handles) : null,
                        parentProcessFilter: names is not null ? new ReadOnlyCollection<string>(names) : null,
                        parentProcessIdFilter: ids is not null ? new ReadOnlyCollection<uint>(ids) : null,
                        parentProcessMainWindowHandleFilter: mainWindows is not null ? new ReadOnlyCollection<nint>(mainWindows) : null);
                    return [.. WindowInfo.Get(options).Select(static w => w.WindowHandle)];
                }

                // Act & Assert: by title, handle, process name, process identifier and main window, each both ways
                Assert.Equal([main], Found(title: "^PSADT main window$"));
                Assert.Empty(Found(title: "^PSADTNoSuchWindowTitleForTesting$"));
                Assert.Equal([owned], Found(handles: [owned]));
                Assert.Empty(Found(handles: [1]));
                Assert.Equal([owned, main], Found(names: [current.ProcessName]));
                Assert.Empty(Found(names: ["System"]));
                Assert.Equal([owned, main], Found(ids: [(uint)current.Id]));
                Assert.Empty(Found(ids: [4]));
                Assert.Equal([owned, main], Found(mainWindows: [main]));
                Assert.Empty(Found(mainWindows: [owned]));
            });
        }

        /// <summary>
        /// Builds a description through its constructor, which otherwise only finding windows calls.
        /// </summary>
        /// <param name="windowTitle">The title of the window.</param>
        /// <param name="windowHandle">The handle to the window.</param>
        /// <param name="parentProcess">The name of the process that owns the window.</param>
        /// <param name="parentProcessId">The identifier of the process that owns the window.</param>
        /// <param name="parentProcessMainWindowHandle">The handle to the main window of the process that owns the window.</param>
        /// <returns>The description.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the constructor cannot be found.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "The constructor is deliberately private, so the tests reach it by reflection rather than widening it.")]
        private static WindowInfo NewWindowInfo(string windowTitle, nint windowHandle, string parentProcess, uint parentProcessId, nint parentProcessMainWindowHandle)
        {
            ConstructorInfo constructor = typeof(WindowInfo).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, binder: null, [typeof(string), typeof(nint), typeof(string), typeof(uint), typeof(nint)], modifiers: null) ?? throw new InvalidOperationException("The WindowInfo constructor was not found.");
            try
            {
                return (WindowInfo)constructor.Invoke([windowTitle, windowHandle, parentProcess, parentProcessId, parentProcessMainWindowHandle]);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                // Raise what the constructor raised, as a direct call would.
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }
}
