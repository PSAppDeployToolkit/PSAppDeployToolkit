using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using PSADT.Interop;
using PSADT.ProcessManagement;
using Windows.Win32.Foundation;

namespace PSADT.WindowManagement
{
    /// <summary>
    /// Represents information about a window in the system.
    /// </summary>
    [DataContract]
    public sealed record class WindowInfo
    {
        /// <summary>
        /// Retrieves information about windows associated with a process, filtered by the specified options.
        /// </summary>
        /// <remarks>This method allows filtering windows based on specific criteria provided in the
        /// <paramref name="options"/> parameter. Use this method to retrieve detailed information about windows
        /// associated with a process, such as their titles, handles, and parent processes.</remarks>
        /// <param name="options">An object containing filtering criteria for the windows to retrieve, including window title, handle, and
        /// parent process filters.</param>
        /// <returns>An enumerable of <see cref="WindowInfo"/> objects representing the windows that match the specified
        /// filters. The enumerable will be empty if no windows match the criteria.</returns>
        internal static IEnumerable<WindowInfo> Get(WindowInfoOptions options)
        {
            return Get(parentProcessFilter: options.ParentProcessFilter is { Count: > 0 } parentProcessFilter ? parentProcessFilter : null, parentProcessIdFilter: options.ParentProcessIdFilter is { Count: > 0 } parentProcessIdFilter ? parentProcessIdFilter : null, parentProcessMainWindowHandleFilter: options.ParentProcessMainWindowHandleFilter is { Count: > 0 } parentProcessMainWindowHandleFilter ? parentProcessMainWindowHandleFilter : null, windowTitleRegex: options.WindowTitleRegex, windowHandleFilter: options.WindowHandleFilter is { Count: > 0 } windowHandleFilter ? windowHandleFilter : null);
        }

        /// <summary>
        /// Retrieves information about visible windows associated with processes, filtered by optional criteria.
        /// </summary>
        /// <remarks>This method enumerates all visible windows and filters them based on the provided
        /// criteria. If multiple filters are specified, windows must satisfy all filters to be included in the
        /// results. The method returns an empty list if no windows match the specified filters. <para> A window closed
        /// between being enumerated and being asked about is passed over rather than reported as a failure. That
        /// happens routinely - the machine's windows come and go while this runs - and it is not a fault: the window is
        /// simply no longer anything to report. Any other failure is still raised. </para></remarks>
        /// <param name="parentProcessFilter">An optional array of process names to filter the results. Only windows associated with processes whose
        /// names match one or more of the specified names will be included.</param>
        /// <param name="parentProcessIdFilter">A collection of process IDs to filter parent processes. Only windows belonging to processes with IDs in this
        /// collection are included. If empty, no filtering by process ID is applied.</param>
        /// <param name="parentProcessMainWindowHandleFilter">A collection of main window handles to filter parent processes. Only windows belonging to processes whose
        /// main window handle is in this collection are included. If empty, no filtering by main window handle is
        /// applied.</param>
        /// <param name="windowTitleRegex">An optional regular expression pattern to filter windows by their titles. Only windows with titles that match the
        /// specified pattern will be included.</param>
        /// <param name="windowHandleFilter">An optional array of window handles (<see cref="nint"/>) to filter the results. Only windows with handles
        /// matching one or more of the specified handles will be included.</param>
        /// <returns>A lazy sequence of <see cref="WindowInfo"/> objects containing details about the visible windows that match
        /// the specified filters. If no filters are provided, all visible windows are included.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Minor Code Smell", "S3236:Caller information arguments should not be provided explicitly", Justification = "This is intentional as we're testing a parameter member.")]
        internal static IEnumerable<WindowInfo> Get(IReadOnlyList<string>? parentProcessFilter = null, IReadOnlyList<uint>? parentProcessIdFilter = null, IReadOnlyList<nint>? parentProcessMainWindowHandleFilter = null, string? windowTitleRegex = null, IReadOnlyList<nint>? windowHandleFilter = null)
        {
            // Internal worker method to properly validate inputs and retrieve window information.
            static IEnumerable<WindowInfo> GetImpl(IReadOnlyList<string>? parentProcessFilter, IReadOnlyList<uint>? parentProcessIdFilter, IReadOnlyList<nint>? parentProcessMainWindowHandleFilter, string? windowTitleRegex, IReadOnlyList<nint>? windowHandleFilter)
            {
                // Take one snapshot of the windows, find each process's main window in it, and keep the processes with one that match the filters.
                Regex? windowTitleRegexObject = windowTitleRegex is not null ? new(windowTitleRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) : null;
                ReadOnlyCollection<HWND> windows = WindowTools.EnumWindows(); ReadOnlyDictionary<uint, HWND> mainWindows = WindowTools.GetMainWindowHandles(windows);
                Dictionary<uint, SystemProcessInformation> processes = SystemProcessInformation.Enumerate().Where(p => mainWindows.TryGetValue(p.ProcessId, out HWND mainWindow) && parentProcessFilter?.Any(f => f.Equals(p.ProcessName, StringComparison.OrdinalIgnoreCase)) is not false && parentProcessIdFilter?.Contains(p.ProcessId) is not false && parentProcessMainWindowHandleFilter?.Contains(mainWindow) is not false).ToDictionary(static p => p.ProcessId);
                foreach (HWND windowHandle in windowHandleFilter is not null ? windows.Where(w => windowHandleFilter.Contains(w) && NativeMethods.IsWindowVisible(w)) : windows.Where(static w => NativeMethods.IsWindowVisible(w)))
                {
                    // Return early if we can't find a process for this window.
                    if (GetWindowThreadProcessIdIfOpen(windowHandle) is not uint parentProcessId)
                    {
                        continue;
                    }
                    if (!processes.TryGetValue(parentProcessId, out SystemProcessInformation? parentProcess))
                    {
                        continue;
                    }

                    // Continue if the window doesn't have any text.
                    if (GetWindowTextIfOpen(windowHandle) is not string windowTitle)
                    {
                        continue;
                    }

                    // Continue if the visible window title doesn't match our filter.
                    if (windowTitleRegexObject?.IsMatch(windowTitle) is false)
                    {
                        continue;
                    }
                    yield return new(windowTitle, windowHandle, parentProcess.ProcessName, parentProcessId, mainWindows[parentProcessId]);
                }
            }

            // Ensure list inputs are not empty if they're not null.
            if (parentProcessFilter is not null)
            {
                ArgumentOutOfRangeException.ThrowIfZero(parentProcessFilter.Count, nameof(parentProcessFilter));
            }
            if (parentProcessIdFilter is not null)
            {
                ArgumentOutOfRangeException.ThrowIfZero(parentProcessIdFilter.Count, nameof(parentProcessIdFilter));
            }
            if (parentProcessMainWindowHandleFilter is not null)
            {
                ArgumentOutOfRangeException.ThrowIfZero(parentProcessMainWindowHandleFilter.Count, nameof(parentProcessMainWindowHandleFilter));
            }
            if (windowTitleRegex is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(windowTitleRegex);
            }
            if (windowHandleFilter is not null)
            {
                ArgumentOutOfRangeException.ThrowIfZero(windowHandleFilter.Count, nameof(windowHandleFilter));
            }
            return GetImpl(parentProcessFilter, parentProcessIdFilter, parentProcessMainWindowHandleFilter, windowTitleRegex, windowHandleFilter);
        }

        /// <summary>
        /// Gets the process that owns the specified window, or null if the window has since been closed.
        /// </summary>
        /// <param name="windowHandle">A handle to the window, obtained from an enumeration that may since have gone stale.</param>
        /// <returns>The owning process's identifier, or <see langword="null"/> if the window no longer exists.</returns>
        private static uint? GetWindowThreadProcessIdIfOpen(HWND windowHandle)
        {
            if (!WindowTools.IsWindow(windowHandle))
            {
                return null;
            }
            try
            {
                return WindowTools.GetWindowThreadProcessId(windowHandle);
            }
            catch (Exception ex)
            {
                if (WindowTools.IsWindow(windowHandle))
                {
                    ExceptionDispatchInfo.Capture(ex).Throw();
                }
                return null;
                throw;
            }
        }

        /// <summary>
        /// Gets the text of the specified window, or null if it has none or has since been closed.
        /// </summary>
        /// <param name="windowHandle">A handle to the window, obtained from an enumeration that may since have gone stale.</param>
        /// <returns>The window's text, or <see langword="null"/> if it has none or no longer exists.</returns>
        private static string? GetWindowTextIfOpen(HWND windowHandle)
        {
            if (!WindowTools.IsWindow(windowHandle))
            {
                return null;
            }
            try
            {
                return WindowTools.GetWindowText(windowHandle);
            }
            catch (Exception ex)
            {
                if (WindowTools.IsWindow(windowHandle))
                {
                    ExceptionDispatchInfo.Capture(ex).Throw();
                }
                return null;
                throw;
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowInfo"/> record.
        /// </summary>
        /// <param name="windowTitle">The title of the window.</param>
        /// <param name="windowHandle">The handle to the window.</param>
        /// <param name="parentProcess">The name of the parent process that owns the window, which can be blank.</param>
        /// <param name="parentProcessId">The ID of the parent process.</param>
        /// <param name="parentProcessMainWindowHandle">The handle to the main window of the parent process.</param>
        private WindowInfo(string windowTitle, nint windowHandle, string parentProcess, uint parentProcessId, nint parentProcessMainWindowHandle)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(windowTitle);
            ArgumentNullException.ThrowIfNull(parentProcess);
            WindowTitle = windowTitle.ReplaceUnpairedSurrogates();
            WindowHandle = windowHandle;
            ParentProcess = parentProcess.ReplaceUnpairedSurrogates();
            ParentProcessId = parentProcessId;
            ParentProcessMainWindowHandle = parentProcessMainWindowHandle;
        }

        /// <summary>
        /// Gets the title of the window.
        /// </summary>
        [DataMember]
        public readonly string WindowTitle;

        /// <summary>
        /// Gets the handle to the window.
        /// </summary>
        [DataMember]
        public readonly nint WindowHandle;

        /// <summary>
        /// Gets the name of the parent process that owns the window.
        /// </summary>
        [DataMember]
        public readonly string ParentProcess;

        /// <summary>
        /// Gets the ID of the parent process.
        /// </summary>
        [DataMember]
        public readonly uint ParentProcessId;

        /// <summary>
        /// Gets the handle to the main window of the parent process.
        /// </summary>
        [DataMember]
        public readonly nint ParentProcessMainWindowHandle;
    }
}
