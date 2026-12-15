using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CSharp;
using Microsoft.Win32.SafeHandles;
using PSADT.Foundation;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Xunit;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// A console program that starts the launcher as a blocked program's creator would.
    /// </summary>
    /// <remarks>
    /// The program <see cref="Build"/> makes reads the launcher's output through a pipe, writes it out, then writes the
    /// launcher's exit code. Given only <c language="text">program</c>, it stands for a relaunched program instead. Each run is on a desktop
    /// of its own, and in <see cref="HelperProcessJob"/>.
    /// </remarks>
    internal static class ConsoleCreator
    {
        /// <summary>
        /// Builds the program into the given directory.
        /// </summary>
        /// <param name="directory">The directory to build it in.</param>
        /// <returns>The path of the built program.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the program did not build.</exception>
        internal static string Build(TempDirectory directory)
        {
            string path = Path.Join(directory.Directory.FullName, "Creator.exe");
            using CSharpCodeProvider compiler = new();
            using TempFileCollection tempFiles = new(directory.Directory.FullName);
            CompilerParameters parameters = new() { GenerateExecutable = true, OutputAssembly = path, CompilerOptions = "/target:exe", TempFiles = tempFiles };
            _ = parameters.ReferencedAssemblies.Add("System.dll");
            CompilerResults results = compiler.CompileAssemblyFromSource(parameters, Source);
            return results.Errors.HasErrors
                ? throw new InvalidOperationException(string.Join(Environment.NewLine, results.Errors.Cast<CompilerError>()))
                : path;
        }

        /// <summary>
        /// Has the program start the launcher for the given command, and waits for it to finish.
        /// </summary>
        /// <param name="creatorPath">The program <see cref="Build"/> made.</param>
        /// <param name="command">The command the launcher relaunches.</param>
        /// <param name="key">The key the program sends once the command writes <c language="text">ready</c>, if any.</param>
        /// <param name="hasConsole">Whether the program has a console for the launcher to share.</param>
        /// <returns>What the program wrote, ending with the launcher's exit code.</returns>
        /// <exception cref="Win32Exception">Thrown if the desktop could not be made.</exception>
        /// <exception cref="TimeoutException">Thrown if the program did not finish in time. It is ended first.</exception>
        internal static async Task<string> RunAsync(string creatorPath, string command, ConsoleSpecialKey? key = null, bool hasConsole = true)
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CloseDesktop(IntPtr hDesktop);
            const uint GENERIC_ALL = 0x10000000;

            // Without a window station in its name, the program takes this process's.
            string name = $"PSADT.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            IntPtr desktopHandle = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            if (desktopHandle == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            try
            {
                // The reader owns the pipe, and the read can outlive a timeout.
                AnonymousPipeServerStream? output = new(PipeDirection.In, HandleInheritability.Inheritable);
                try
                {
                    using SafeProcessHandle process = Start(creatorPath, name, output, command, key, hasConsole);
                    StreamReader reader = new(output);
                    output = null;
                    Task<string> text = ReadAllAsync();
                    using CancellationTokenSource delay = new();
                    if (await Task.WhenAny(text, Task.Delay(Timeout, delay.Token)).ConfigureAwait(false) != text)
                    {
                        // A refusal to end leaves nothing more to try.
                        _ = PInvoke.TerminateProcess(process, 1);

                        // The abandoned read's failure must still be observed.
                        _ = text.ContinueWith(static read => _ = read.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                        throw new TimeoutException("The creator did not finish in time.");
                    }
                    await delay.CancelAsync().ConfigureAwait(false);
                    return await text.ConfigureAwait(false);

                    // Reads to the end, then disposes of the reader and its pipe.
                    async Task<string> ReadAllAsync()
                    {
                        using (reader)
                        {
                            return await reader.ReadToEndAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    output?.Dispose();
                }
            }
            finally
            {
                _ = CloseDesktop(desktopHandle);
            }
        }

        /// <summary>
        /// Starts the program on the given desktop, handing it the pipe's write end as its output.
        /// </summary>
        /// <param name="creatorPath">The program to start.</param>
        /// <param name="desktopName">The desktop to start it on.</param>
        /// <param name="output">The pipe the program writes to.</param>
        /// <param name="command">The command the launcher relaunches.</param>
        /// <param name="key">The key the program sends once the command writes <c language="text">ready</c>, if any.</param>
        /// <param name="hasConsole">Whether the program has a console for the launcher to share.</param>
        /// <returns>The started program, which the caller must dispose of.</returns>
        /// <exception cref="Win32Exception">Thrown if the program could not be started or put in the job. One left outside the
        /// job is ended first.</exception>
        private static SafeProcessHandle Start(string creatorPath, string desktopName, AnonymousPipeServerStream output, string command, ConsoleSpecialKey? key, bool hasConsole)
        {
            nint outputHandle = output.ClientSafePipeHandle.DangerousGetHandle();
            try
            {
                // Only the pipe's write end is inherited by the program.
                using SafePinnedGCHandle handles = SafePinnedGCHandle.Alloc([outputHandle]);
                using SafeProcThreadAttributeListHandle attributes = SafeProcThreadAttributeListHandle.Alloc(1);
                _ = attributes.Update(PROC_THREAD_ATTRIBUTE.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles.AsReadOnlySpan<byte>());
                using SafePinnedGCHandle desktop = SafePinnedGCHandle.Alloc($"{desktopName}\0".ToCharArray());
                STARTUPINFOEXW startupInfo = new() { lpAttributeList = (LPPROC_THREAD_ATTRIBUTE_LIST)attributes.DangerousGetHandle() };
                startupInfo.StartupInfo.cb = (uint)Unsafe.SizeOf<STARTUPINFOEXW>();
                startupInfo.StartupInfo.lpDesktop = new(desktop.DangerousGetHandle());
                startupInfo.StartupInfo.dwFlags = STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES;
                startupInfo.StartupInfo.hStdOutput = (HANDLE)outputHandle;
                startupInfo.StartupInfo.hStdError = (HANDLE)outputHandle;

                // The command goes as Base64 to reach the program unparsed.
                string encodedCommand = Convert.ToBase64String(Encoding.UTF8.GetBytes(command));
                Span<char> commandLine = $"\"{creatorPath}\" create \"{ClientServerUtilities.ClientLauncherCompatiblePath.FullName}\" {key?.ToString() ?? "None"} {encodedCommand}\0".ToCharArray();
                PROCESS_CREATION_FLAGS consoleFlag = hasConsole ? PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW : PROCESS_CREATION_FLAGS.DETACHED_PROCESS;
                _ = NativeMethods.CreateProcess(creatorPath, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: true, PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT | consoleFlag, lpEnvironment: null, lpCurrentDirectory: null, in startupInfo, out PROCESS_INFORMATION processInformation);
                using SafeFileHandle thread = new(processInformation.hThread, ownsHandle: true);
                SafeProcessHandle? process = new(processInformation.hProcess, ownsHandle: true);
                try
                {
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
                    SafeProcessHandle started = process;
                    process = null;
                    return started;
                }
                finally
                {
                    process?.Dispose();
                }
            }
            finally
            {
                output.DisposeLocalCopyOfClientHandle();
            }
        }

        /// <summary>
        /// How long a run may take before it is ended.
        /// </summary>
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

        /// <summary>
        /// The program, written for the C# 5 compiler that ships with .NET Framework.
        /// </summary>
        /// <remarks>Arguments: <c language="text">create</c>, the launcher, the key to send or <c language="text">None</c>, and the command in Base64. As a
        /// relaunched program it writes <c language="text">ready</c>, then exits with 9 once either key reaches it, or with 10 after 20 seconds.</remarks>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is C# source, which compiles from either line ending, so the source file's choice cannot change what this does.")]
        private const string Source = """
            using System;
            using System.ComponentModel;
            using System.IO;
            using System.Runtime.InteropServices;
            using System.Text;
            using System.Threading;
            using Microsoft.Win32.SafeHandles;

            internal static class Program
            {
                [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
                private struct STARTUPINFO
                {
                    public int cb;
                    public string lpReserved;
                    public string lpDesktop;
                    public string lpTitle;
                    public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
                    public short wShowWindow, cbReserved2;
                    public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
                }

                [StructLayout(LayoutKind.Sequential)]
                private struct STARTUPINFOEX
                {
                    public STARTUPINFO StartupInfo;
                    public IntPtr lpAttributeList;
                }

                [StructLayout(LayoutKind.Sequential)]
                private struct PROCESS_INFORMATION
                {
                    public IntPtr hProcess, hThread;
                    public int dwProcessId, dwThreadId;
                }

                [StructLayout(LayoutKind.Sequential)]
                private struct SECURITY_ATTRIBUTES
                {
                    public int nLength;
                    public IntPtr lpSecurityDescriptor;
                    public int bInheritHandle;
                }

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, int nSize);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool SetHandleInformation(IntPtr hObject, int dwMask, int dwFlags);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, int dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

                [DllImport("kernel32.dll")]
                private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

                [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
                private static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, int dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern int WaitForSingleObject(IntPtr hHandle, int dwMilliseconds);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool CloseHandle(IntPtr hObject);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool SetConsoleCtrlHandler(IntPtr HandlerRoutine, bool Add);

                [DllImport("kernel32.dll", SetLastError = true)]
                private static extern bool GenerateConsoleCtrlEvent(int dwCtrlEvent, int dwProcessGroupId);

                private static int Main(string[] args)
                {
                    if (args.Length == 1 && args[0] == "program")
                    {
                        return RunProgram();
                    }
                    return Create(args[1], args[2], Encoding.UTF8.GetString(Convert.FromBase64String(args[3])));
                }

                private static int RunProgram()
                {
                    // Either key reaches this only if the launcher let it through.
                    ManualResetEvent interrupted = new ManualResetEvent(false);
                    Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; interrupted.Set(); };
                    Console.Out.WriteLine("ready");
                    Console.Out.Flush();
                    return interrupted.WaitOne(20000) ? 9 : 10;
                }

                private static int Create(string launcher, string key, string command)
                {
                    // Ctrl+C works normally here and in what starts from here.
                    SetConsoleCtrlHandler(IntPtr.Zero, false);
                    if (key != "None")
                    {
                        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; };
                    }

                    // Read the launcher's output through a pipe, like a capturing creator.
                    SECURITY_ATTRIBUTES security = new SECURITY_ATTRIBUTES();
                    security.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
                    security.bInheritHandle = 1;
                    IntPtr read, write;
                    if (!CreatePipe(out read, out write, ref security, 0) || !SetHandleInformation(read, 1, 0))
                    {
                        throw new Win32Exception();
                    }
                    IntPtr size = IntPtr.Zero;
                    InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                    IntPtr attributes = Marshal.AllocHGlobal(size);
                    IntPtr handles = Marshal.AllocHGlobal(IntPtr.Size);
                    PROCESS_INFORMATION launched;
                    try
                    {
                        Marshal.WriteIntPtr(handles, write);
                        if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size) || !UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x20002), handles, new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                        {
                            throw new Win32Exception();
                        }
                        STARTUPINFOEX startupInfo = new STARTUPINFOEX();
                        startupInfo.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                        startupInfo.StartupInfo.dwFlags = 0x100;
                        startupInfo.StartupInfo.hStdOutput = write;
                        startupInfo.StartupInfo.hStdError = write;
                        startupInfo.lpAttributeList = attributes;
                        if (!CreateProcessW(launcher, new StringBuilder("\"" + launcher + "\" /ShowModalDialog -BlockExecution True " + command), IntPtr.Zero, IntPtr.Zero, true, 0x80000, IntPtr.Zero, null, ref startupInfo, out launched))
                        {
                            throw new Win32Exception();
                        }
                    }
                    finally
                    {
                        DeleteProcThreadAttributeList(attributes);
                        Marshal.FreeHGlobal(attributes);
                        Marshal.FreeHGlobal(handles);
                        CloseHandle(write);
                    }
                    CloseHandle(launched.hThread);

                    // The key goes to everything on this console once the command is ready.
                    using (StreamReader reader = new StreamReader(new FileStream(new SafeFileHandle(read, true), FileAccess.Read)))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            Console.Out.WriteLine(line);
                            if (key != "None" && line == "ready")
                            {
                                GenerateConsoleCtrlEvent(key == "ControlBreak" ? 1 : 0, 0);
                            }
                        }
                    }
                    WaitForSingleObject(launched.hProcess, -1);
                    uint exitCode;
                    GetExitCodeProcess(launched.hProcess, out exitCode);
                    CloseHandle(launched.hProcess);
                    Console.Out.WriteLine("exit=" + exitCode);
                    return 0;
                }
            }
            """;
    }
}
