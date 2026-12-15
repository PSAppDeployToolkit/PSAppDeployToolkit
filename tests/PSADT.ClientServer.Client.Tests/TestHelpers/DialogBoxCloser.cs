using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.Interop.Utilities;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// Runs a program on a desktop of its own, and closes the first dialog box it shows there.
    /// </summary>
    /// <remarks>
    /// Nothing on that desktop is ever shown. A thread on it hooks the opening of dialog boxes before the program starts,
    /// and closes the first one to open. The program is put in <see cref="HelperProcessJob"/> as it starts, and ends once the
    /// test host has gone.
    /// </remarks>
    internal sealed class DialogBoxCloser
    {
        /// <summary>
        /// Called by the hook with the window each event is about.
        /// </summary>
        /// <param name="hWinEventHook">The hook.</param>
        /// <param name="eventType">The event.</param>
        /// <param name="hwnd">The window the event is about.</param>
        /// <param name="idObject">The object the event is about.</param>
        /// <param name="idChild">The child the event is about.</param>
        /// <param name="idEventThread">The thread that raised the event.</param>
        /// <param name="dwmsEventTime">When the event was raised.</param>
        private delegate void WinEventCallback(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);

        /// <summary>
        /// Initializes a new instance of the <see cref="DialogBoxCloser"/> class for a desktop already created for it.
        /// </summary>
        /// <param name="desktop">The desktop the program runs on.</param>
        private DialogBoxCloser(IntPtr desktop)
        {
            this.desktop = desktop;
            callback = (_, _, window, _, _, _, _) => OnDialogStart(window);
        }

        /// <summary>
        /// Runs a program with no arguments, closes the first dialog box it shows, and waits for it to exit.
        /// </summary>
        /// <param name="imagePath">The program to run.</param>
        /// <returns>The program's exit code, and the caption of the box it showed, or <see langword="null"/> where it showed
        /// none.</returns>
        /// <exception cref="Win32Exception">Thrown if the desktop or the hook could not be made, or the box could not be
        /// closed.</exception>
        /// <exception cref="TimeoutException">Thrown if the program did not exit in time, or the hook did not let go.</exception>
        internal static (uint ExitCode, string? Caption) Run(string imagePath)
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CloseDesktop(IntPtr hDesktop);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int PostThreadMessageW(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);
            const uint GENERIC_ALL = 0x10000000;
            const uint WM_QUIT = 0x0012;

            // Without a window station in its name, the program takes this process's.
            string name = $"PSADT.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            IntPtr desktopHandle = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            if (desktopHandle == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            try
            {
                // The hook is in place before the program can show anything.
                DialogBoxCloser closer = new(desktopHandle);
                using ManualResetEventSlim hooked = new();
                Thread listener = new(() => closer.Listen(hooked)) { IsBackground = true };
                listener.Start();
                hooked.Wait(TestContext.Current.CancellationToken);
                if (closer.error is not 0)
                {
                    listener.Join();
                    throw new Win32Exception(closer.error);
                }

                // The listener is still waiting for this quit, under its own thread ID.
                uint exitCode;
                bool released;
                try
                {
                    exitCode = RunOnDesktop(imagePath, name);
                }
                finally
                {
                    _ = PostThreadMessageW(closer.listenerId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                    released = listener.Join(TimeSpan.FromSeconds(30));
                }
                return !released ? throw new TimeoutException("The hook did not let go in time.") : closer.error is not 0 ? throw new Win32Exception(closer.error) : (exitCode, closer.caption);
            }
            finally
            {
                _ = CloseDesktop(desktopHandle);
            }
        }

        /// <summary>
        /// Starts a program with no arguments on the given desktop, and waits for it to exit.
        /// </summary>
        /// <param name="imagePath">The program to run.</param>
        /// <param name="desktopName">The desktop to run it on.</param>
        /// <returns>The program's exit code.</returns>
        /// <exception cref="TimeoutException">Thrown if the program did not exit in time. It is ended first.</exception>
        /// <exception cref="Win32Exception">Thrown if the program could not be started or put in the job. One left outside the
        /// job is ended first.</exception>
        private static uint RunOnDesktop(string imagePath, string desktopName)
        {
            using SafePinnedGCHandle pinnedDesktopName = SafePinnedGCHandle.Alloc($"{desktopName}\0".ToCharArray());
            STARTUPINFOW startupInfo = new() { cb = (uint)Unsafe.SizeOf<STARTUPINFOW>(), lpDesktop = new(pinnedDesktopName.DangerousGetHandle()) };
            Span<char> commandLine = $"\"{imagePath}\"\0".ToCharArray();
            _ = NativeMethods.CreateProcess(imagePath, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW | PROCESS_CREATION_FLAGS.CREATE_DEFAULT_ERROR_MODE, lpEnvironment: null, lpCurrentDirectory: null, in startupInfo, out PROCESS_INFORMATION processInformation);
            using SafeProcessHandle process = new(processInformation.hProcess, ownsHandle: true);
            using SafeFileHandle thread = new(processInformation.hThread, ownsHandle: true);
            try
            {
                HelperProcessJob.Add(process);
            }
            catch (Win32Exception)
            {
                // A process outside the job would outlive the test host.
                _ = PInvoke.TerminateProcess(process, 1);
                throw;
            }
            if (NativeMethods.WaitForSingleObject(process, 30_000) is not WAIT_EVENT.WAIT_OBJECT_0)
            {
                // A refusal to end leaves nothing more to try.
                _ = PInvoke.TerminateProcess(process, 1);
                _ = NativeMethods.WaitForSingleObject(process, 30_000);
                throw new TimeoutException("The program did not exit in time.");
            }
            _ = NativeMethods.GetExitCodeProcess(process, out uint exitCode);
            return exitCode;
        }

        /// <summary>
        /// Hooks the opening of dialog boxes on the desktop, then waits on messages until told to quit.
        /// </summary>
        /// <param name="hooked">Set once the hook is in place, or once it has failed.</param>
        private void Listen(ManualResetEventSlim hooked)
        {
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetThreadDesktop(IntPtr hDesktop);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventCallback pfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int UnhookWinEvent(IntPtr hWinEventHook);
            [DllImport("user32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetMessageW([Out] byte[] lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
            const uint EVENT_SYSTEM_DIALOGSTART = 0x0010;
            const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

            IntPtr hook = IntPtr.Zero;
            try
            {
                if (SetThreadDesktop(desktop) is not 0)
                {
                    hook = SetWinEventHook(EVENT_SYSTEM_DIALOGSTART, EVENT_SYSTEM_DIALOGSTART, IntPtr.Zero, callback, 0, 0, WINEVENT_SKIPOWNPROCESS);
                }
                if (hook == IntPtr.Zero)
                {
                    error = (int)ExceptionUtilities.GetLastWin32Error();
                    return;
                }
                listenerId = PInvoke.GetCurrentThreadId();
            }
            finally
            {
                hooked.Set();
            }

            // Big enough for a message on either architecture.
            byte[] message = new byte[48];

            // The hook is called from within this wait.
            while (GetMessageW(message, IntPtr.Zero, 0, 0) > 0)
            {
                // This thread has no windows to dispatch to.
            }
            _ = UnhookWinEvent(hook);
        }

        /// <summary>
        /// Reads the caption of the first dialog box to open, and asks the box to close.
        /// </summary>
        /// <remarks>The hook calls this from native code. A failure is kept for the caller rather than thrown.</remarks>
        /// <param name="window">The dialog box.</param>
        private void OnDialogStart(IntPtr window)
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
            const uint WM_CLOSE = 0x0010;

            if (caption is not null)
            {
                return;
            }
            char[] text = new char[256];
            caption = new(text, 0, GetWindowTextW(window, text, text.Length));
            if (PostMessageW(window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero) is 0)
            {
                error = (int)ExceptionUtilities.GetLastWin32Error();
            }
        }

        /// <summary>
        /// The caption of the first dialog box to open, or <see langword="null"/> while none has.
        /// </summary>
        private string? caption;

        /// <summary>
        /// The error from setting the hook or closing the box, or zero where neither failed.
        /// </summary>
        private int error;

        /// <summary>
        /// The thread holding the hook, told to quit once the program has exited.
        /// </summary>
        private uint listenerId;

        /// <summary>
        /// What the hook calls, held here to keep it from the collector.
        /// </summary>
        private readonly WinEventCallback callback;

        /// <summary>
        /// The desktop the program runs on.
        /// </summary>
        private readonly IntPtr desktop;
    }
}
