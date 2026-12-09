using System;
using System.CodeDom.Compiler;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CSharp;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// A process for a client to be asked to close, which the test started and which nothing else is named after.
    /// </summary>
    /// <remarks>
    /// The client ends whatever it was asked to close that has no window left, so each of these is started from a copy
    /// under a name of its own. The program <see cref="Build"/> makes shows one window, which closes when asked unless
    /// disabled or made to stay open, and can close another window first, as a user might. Its process outlives the window, so the client
    /// always finds it there to end rather than racing it to exit. Each is put in <see cref="HelperProcessJob"/> as it
    /// starts, so one a test leaves running ends once the test host has gone.
    /// </remarks>
    internal sealed class TargetProcess : IDisposable
    {
        /// <summary>
        /// When a window started by <see cref="StartWindowed"/> is disabled, as a window showing a modal dialog is.
        /// </summary>
        internal enum DisabledWhen
        {
            /// <summary>
            /// Never, so the window closes when asked.
            /// </summary>
            Never = 0,

            /// <summary>
            /// From the start, like a window showing a modal dialog.
            /// </summary>
            Started = 1,

            /// <summary>
            /// On being given the focus, so the window can be brought to the front but then refuses to be asked to close.
            /// </summary>
            Focused = 2,
        }

        /// <summary>
        /// Takes ownership of a created process.
        /// </summary>
        /// <param name="processInformation">The handles the process was created with.</param>
        private TargetProcess(in PROCESS_INFORMATION processInformation)
        {
            Handle = new(processInformation.hProcess, ownsHandle: true);
            thread = new(processInformation.hThread, ownsHandle: true);
        }

        /// <summary>
        /// Builds the program that shows the window, into the given directory.
        /// </summary>
        /// <param name="directory">The directory to build it in.</param>
        /// <returns>The path of the built program.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the program did not build.</exception>
        internal static string Build(TempDirectory directory)
        {
            string path = Path.Join(directory.Directory.FullName, "Target.exe");
            using CSharpCodeProvider compiler = new();
            using TempFileCollection tempFiles = new(directory.Directory.FullName);
            CompilerParameters parameters = new() { GenerateExecutable = true, OutputAssembly = path, CompilerOptions = "/target:winexe", TempFiles = tempFiles };
            _ = parameters.ReferencedAssemblies.Add("System.dll");
            CompilerResults results = compiler.CompileAssemblyFromSource(parameters, Source);
            return results.Errors.HasErrors
                ? throw new InvalidOperationException(string.Join(Environment.NewLine, results.Errors.Cast<CompilerError>()))
                : path;
        }

        /// <summary>
        /// Starts a copy of the program on the given desktop, and waits for its window to be shown.
        /// </summary>
        /// <param name="imagePath">The copy to start, whose name becomes the process's.</param>
        /// <param name="desktop">The desktop to show the window on, qualified by its window station.</param>
        /// <param name="title">The window's title.</param>
        /// <param name="closeFirst">The title of a window to close before closing this one, if any.</param>
        /// <param name="disabled">When the window is disabled.</param>
        /// <param name="staysOpen">Whether the window stays open when asked to close, as one asking whether to save first does.</param>
        /// <param name="dropsFocus">Whether the window drops the focus whenever it gets it.</param>
        /// <returns>The started process.</returns>
        /// <exception cref="TimeoutException">Thrown if the window was not shown in time.</exception>
        internal static TargetProcess StartWindowed(string imagePath, string desktop, string title, string? closeFirst = null, DisabledWhen disabled = DisabledWhen.Never, bool staysOpen = false, bool dropsFocus = false)
        {
            string readyName = $@"Local\PSADT.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            using EventWaitHandle ready = new(initialState: false, EventResetMode.ManualReset, readyName);
            TargetProcess process = Start(imagePath, string.Create(CultureInfo.InvariantCulture, $"{readyName} {title} {closeFirst ?? "-"} {disabled} {(staysOpen ? "StaysOpen" : "Closes")} {(dropsFocus ? "DropsFocus" : "KeepsFocus")}"), desktop, PROCESS_CREATION_FLAGS.CREATE_DEFAULT_ERROR_MODE);
            if (!ready.WaitOne(TimeSpan.FromSeconds(30)))
            {
                process.Dispose();
                throw new TimeoutException($"The window [{title}] was not shown in time.");
            }
            return process;
        }

        /// <summary>
        /// Starts a copy of a program suspended, so it never runs and never has a window.
        /// </summary>
        /// <param name="imagePath">The copy to start, whose name becomes the process's.</param>
        /// <returns>The started process.</returns>
        internal static TargetProcess StartSuspended(string imagePath)
        {
            return Start(imagePath, arguments: null, desktop: null, PROCESS_CREATION_FLAGS.CREATE_SUSPENDED | PROCESS_CREATION_FLAGS.CREATE_DEFAULT_ERROR_MODE);
        }

        /// <summary>
        /// Waits for the process to exit and reads what it exited with.
        /// </summary>
        /// <returns>The process's exit code.</returns>
        /// <exception cref="TimeoutException">Thrown if the process did not exit in time.</exception>
        internal uint WaitForExitCode()
        {
            if (NativeMethods.WaitForSingleObject(Handle, 30_000) is not WAIT_EVENT.WAIT_OBJECT_0)
            {
                throw new TimeoutException("The process did not exit in time.");
            }
            _ = NativeMethods.GetExitCodeProcess(Handle, out uint exitCode);
            return exitCode;
        }

        /// <summary>
        /// Determines whether the process is still running a second from now, as one just ended signals only once it has gone.
        /// </summary>
        /// <returns><see langword="true"/> if the process is still running; otherwise, <see langword="false"/>.</returns>
        internal bool IsStillRunning()
        {
            return NativeMethods.WaitForSingleObject(Handle, 1_000) is WAIT_EVENT.WAIT_TIMEOUT;
        }

        /// <summary>
        /// Terminates the process if it is still running, and closes its handles.
        /// </summary>
        public void Dispose()
        {
            if (Handle.IsClosed)
            {
                return;
            }
            try
            {
                // The result is ignored for a process the client already ended.
                _ = PInvoke.TerminateProcess(Handle, 1);
                _ = NativeMethods.WaitForSingleObject(Handle, 30_000);
            }
            finally
            {
                thread.Dispose();
                Handle.Dispose();
            }
        }

        /// <summary>
        /// Gets a handle to the process with every right to it.
        /// </summary>
        internal SafeProcessHandle Handle { get; }

        /// <summary>
        /// Creates a process from the given image.
        /// </summary>
        /// <param name="imagePath">The image to create the process from.</param>
        /// <param name="arguments">What to put on its command line after its quoted path, if anything.</param>
        /// <param name="desktop">The desktop to start it on, or <see langword="null"/> for this process's own.</param>
        /// <param name="flags">How to create it.</param>
        /// <returns>The created process, in the job that ends it once the test host has gone.</returns>
        private static TargetProcess Start(string imagePath, string? arguments, string? desktop, PROCESS_CREATION_FLAGS flags)
        {
            using SafePinnedGCHandle? desktopName = desktop is not null ? SafePinnedGCHandle.Alloc($"{desktop}\0".ToCharArray()) : null;
            STARTUPINFOW startupInfo = new() { cb = (uint)Unsafe.SizeOf<STARTUPINFOW>() };
            if (desktopName is not null)
            {
                startupInfo.lpDesktop = new(desktopName.DangerousGetHandle());
            }
            Span<char> commandLine = (arguments is not null ? $"\"{imagePath}\" {arguments}\0" : $"\"{imagePath}\"\0").ToCharArray();
            _ = NativeMethods.CreateProcess(imagePath, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, flags, lpEnvironment: null, lpCurrentDirectory: null, in startupInfo, out PROCESS_INFORMATION processInformation);
            TargetProcess? process = new(in processInformation);
            try
            {
                HelperProcessJob.Add(process.Handle);
                TargetProcess started = process;
                process = null;
                return started;
            }
            finally
            {
                process?.Dispose();
            }
        }

        /// <summary>
        /// The program each windowed process runs, written for the C# 5 compiler that ships with .NET Framework.
        /// </summary>
        /// <remarks>Arguments: the event to set once the window is shown, the window's title, the title of a window to close
        /// first or "-" for none, when to disable the window as a <see cref="DisabledWhen"/> name, "StaysOpen" or
        /// "Closes" for what the window does when asked to close, and "DropsFocus" or "KeepsFocus" for whether it drops
        /// the focus whenever it gets it. It runs until ended.</remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is C# source, which compiles from either line ending, so the source file's choice cannot change what this does.")]
        private const string Source = """
            using System;
            using System.Runtime.InteropServices;
            using System.Threading;

            internal static class Program
            {
                private delegate IntPtr WindowProcedure(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

                [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
                private struct WNDCLASSW
                {
                    public uint style;
                    public WindowProcedure lpfnWndProc;
                    public int cbClsExtra;
                    public int cbWndExtra;
                    public IntPtr hInstance;
                    public IntPtr hIcon;
                    public IntPtr hCursor;
                    public IntPtr hbrBackground;
                    public string lpszMenuName;
                    public string lpszClassName;
                }

                [StructLayout(LayoutKind.Sequential)]
                private struct MSG
                {
                    public IntPtr hwnd;
                    public uint message;
                    public IntPtr wParam;
                    public IntPtr lParam;
                    public uint time;
                    public int x;
                    public int y;
                }

                [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
                private static extern ushort RegisterClassW(ref WNDCLASSW lpWndClass);

                [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
                private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

                [DllImport("user32.dll")]
                private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

                [DllImport("user32.dll")]
                private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

                [DllImport("user32.dll", CharSet = CharSet.Unicode)]
                private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

                [DllImport("user32.dll")]
                private static extern bool DestroyWindow(IntPtr hWnd);

                [DllImport("user32.dll")]
                private static extern IntPtr SetFocus(IntPtr hWnd);

                [DllImport("user32.dll", CharSet = CharSet.Unicode)]
                private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

                [DllImport("user32.dll", CharSet = CharSet.Unicode)]
                private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

                [DllImport("user32.dll")]
                private static extern bool IsWindow(IntPtr hWnd);

                [DllImport("user32.dll", CharSet = CharSet.Unicode)]
                private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

                [DllImport("user32.dll")]
                private static extern bool TranslateMessage(ref MSG lpMsg);

                [DllImport("user32.dll", CharSet = CharSet.Unicode)]
                private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

                [DllImport("imm32.dll")]
                private static extern bool ImmDisableIME(uint idThread);

                private const uint WM_ACTIVATE = 0x0006;
                private const uint WM_SETFOCUS = 0x0007;
                private const uint WM_CLOSE = 0x0010;
                private const long WA_INACTIVE = 0;
                private const uint WS_POPUP = 0x80000000;
                private const uint WS_CHILD = 0x40000000;
                private const uint WS_VISIBLE = 0x10000000;
                private const uint WS_EX_TOPMOST = 0x00000008;
                private const int SW_SHOWNA = 8;

                private static readonly WindowProcedure Procedure = Handle;
                private static string closeFirst;
                private static bool staysOpen;
                private static bool dropsFocus;
                private static IntPtr child;

                [STAThread]
                private static int Main(string[] args)
                {
                    try
                    {
                        // The text services otherwise add visible windows of their own.
                        ImmDisableIME(0);
                        closeFirst = args[2] == "-" ? null : args[2];
                        staysOpen = args[4] == "StaysOpen";
                        dropsFocus = args[5] == "DropsFocus";
                        IntPtr instance = Marshal.GetHINSTANCE(typeof(Program).Module);
                        WNDCLASSW windowClass = new WNDCLASSW();
                        windowClass.lpfnWndProc = Procedure;
                        windowClass.hInstance = instance;
                        windowClass.lpszClassName = "PSADT.Tests.Target";
                        if (RegisterClassW(ref windowClass) == 0)
                        {
                            return Marshal.GetLastWin32Error();
                        }

                        // The window closing another is kept on top to be reached first.
                        IntPtr window = CreateWindowExW(closeFirst != null ? WS_EX_TOPMOST : 0, "PSADT.Tests.Target", args[1], WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                        if (window == IntPtr.Zero)
                        {
                            return Marshal.GetLastWin32Error();
                        }
                        if (args[3] == "Started")
                        {
                            EnableWindow(window, false);
                        }
                        else if (args[3] == "Focused")
                        {
                            // A child takes the focus whenever the window is activated.
                            child = CreateWindowExW(0, "STATIC", null, WS_CHILD | WS_VISIBLE, 0, 0, 1, 1, window, IntPtr.Zero, instance, IntPtr.Zero);
                            if (child == IntPtr.Zero)
                            {
                                return Marshal.GetLastWin32Error();
                            }
                        }
                        ShowWindow(window, SW_SHOWNA);
                        using (EventWaitHandle ready = EventWaitHandle.OpenExisting(args[0]))
                        {
                            ready.Set();
                        }

                        // The loop outlives the window, leaving a process for the client to end.
                        MSG message;
                        while (GetMessageW(out message, IntPtr.Zero, 0, 0) > 0)
                        {
                            TranslateMessage(ref message);
                            DispatchMessageW(ref message);
                        }
                        return 0;
                    }
                    catch (Exception)
                    {
                        // Handled here to keep a debugger's prompt off the screen.
                        return -2;
                    }
                }

                private static IntPtr Handle(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
                {
                    if (msg == WM_SETFOCUS && dropsFocus)
                    {
                        // The window never keeps the focus.
                        SetFocus(IntPtr.Zero);
                        return IntPtr.Zero;
                    }
                    if (msg == WM_ACTIVATE && child != IntPtr.Zero && (wParam.ToInt64() & 0xFFFF) != WA_INACTIVE)
                    {
                        SetFocus(child);
                        return IntPtr.Zero;
                    }
                    if (msg == WM_SETFOCUS && child != IntPtr.Zero)
                    {
                        // Disabled on taking the focus, like a window opening a modal dialog.
                        EnableWindow(hWnd, false);
                        return IntPtr.Zero;
                    }
                    if (msg == WM_CLOSE && staysOpen)
                    {
                        // Left open, like a window asking whether to save first.
                        return IntPtr.Zero;
                    }
                    if (msg == WM_CLOSE)
                    {
                        // Close the other window first and wait for it to go.
                        IntPtr other = closeFirst != null ? FindWindowW(null, closeFirst) : IntPtr.Zero;
                        if (other != IntPtr.Zero)
                        {
                            PostMessageW(other, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                            for (int i = 0; i < 3000 && IsWindow(other); i++)
                            {
                                Thread.Sleep(10);
                            }
                        }
                        DestroyWindow(hWnd);
                        return IntPtr.Zero;
                    }
                    return DefWindowProcW(hWnd, msg, wParam, lParam);
                }
            }
            """;

        /// <summary>
        /// A handle to the process's initial thread.
        /// </summary>
        private readonly SafeFileHandle thread;
    }
}
