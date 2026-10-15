using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32;
using Windows.Win32.System.Threading;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// Runs an executable as this host's debuggee, so that a process ending itself over a failure, by
    /// <c language="csharp">FailFast</c> included, reaches neither Windows Error Reporting nor a just-in-time debugger.
    /// </summary>
    internal static class DebuggedProcess
    {
        /// <summary>
        /// Runs the executable with the given arguments as this host's debuggee and waits for it to exit.
        /// </summary>
        /// <param name="executable">The executable to run.</param>
        /// <param name="arguments">Its arguments, as they go on its command line.</param>
        /// <returns>Its exit code.</returns>
        public static Task<int> RunAsync(string executable, string arguments)
        {
            // Debug events go only to the thread that started the debuggee, so the run is given a thread of its own.
            return Task.Factory.StartNew(() => DebugUntilExit(executable, arguments), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>
        /// Starts the executable as this thread's debuggee and answers its debug events until it exits.
        /// </summary>
        /// <param name="executable">The executable to run.</param>
        /// <param name="arguments">Its arguments, as they go on its command line.</param>
        /// <returns>Its exit code.</returns>
        /// <exception cref="TimeoutException">Thrown if it reported nothing within the time allowed.</exception>
        /// <exception cref="InvalidOperationException">Thrown if it raised an exception nothing in it handled.</exception>
        /// <exception cref="Win32Exception">Thrown if a debug event could not be answered.</exception>
        private static int DebugUntilExit(string executable, string arguments)
        {
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int WaitForDebugEvent(byte[] lpDebugEvent, uint dwMilliseconds);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int ContinueDebugEvent(uint dwProcessId, uint dwThreadId, uint dwContinueStatus);
            [DllImport("ntdll.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern nint DbgUiGetThreadDebugObject();
            [DllImport("ntdll.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern void DbgUiSetThreadDebugObject(nint DebugObject);
            const uint EXCEPTION_DEBUG_EVENT = 1, CREATE_PROCESS_DEBUG_EVENT = 3, EXIT_PROCESS_DEBUG_EVENT = 5, LOAD_DLL_DEBUG_EVENT = 6;
            const uint DBG_CONTINUE = 0x00010002, DBG_EXCEPTION_NOT_HANDLED = 0x80010001;
            const uint EXCEPTION_BREAKPOINT = 0x80000003, STATUS_WX86_BREAKPOINT = 0x4000001F;

            // Where the event's union starts, and where an exception's first-chance flag follows its record.
            int union = IntPtr.Size is 8 ? 16 : 12;
            int firstChance = union + (IntPtr.Size is 8 ? 152 : 80);
            Span<char> commandLine = $"\"{executable}\" {arguments}\0".ToCharArray();
            _ = NativeMethods.CreateProcess(executable, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, PROCESS_CREATION_FLAGS.DEBUG_ONLY_THIS_PROCESS, lpEnvironment: null, lpCurrentDirectory: null, new STARTUPINFOW { cb = (uint)Marshal.SizeOf<STARTUPINFOW>() }, out PROCESS_INFORMATION processInformation);
            using SafeProcessHandle process = new(processInformation.hProcess, ownsHandle: true);
            using SafeWaitHandle thread = new(processInformation.hThread, ownsHandle: true);
            try
            {
                HelperProcessJob.Add(process);
                byte[] debugEvent = new byte[256];
                while (true)
                {
                    if (WaitForDebugEvent(debugEvent, 30_000) is 0)
                    {
                        throw new TimeoutException($"[{executable}] reported nothing within 30 seconds.");
                    }
                    uint eventCode = MemoryMarshal.Read<uint>(debugEvent);
                    uint processId = MemoryMarshal.Read<uint>(debugEvent.AsSpan(4));
                    uint threadId = MemoryMarshal.Read<uint>(debugEvent.AsSpan(8));
                    uint continueStatus = DBG_CONTINUE;
                    if (eventCode is CREATE_PROCESS_DEBUG_EVENT or LOAD_DLL_DEBUG_EVENT)
                    {
                        // Each brings a handle to its image's file, which is the debugger's to close.
                        new SafeFileHandle(MemoryMarshal.Read<nint>(debugEvent.AsSpan(union)), ownsHandle: true).Dispose();
                    }
                    else if (eventCode is EXCEPTION_DEBUG_EVENT)
                    {
                        // Each is the debuggee's to handle, bar the breakpoints a debugger is expected to step past.
                        uint exceptionCode = MemoryMarshal.Read<uint>(debugEvent.AsSpan(union));
                        if (MemoryMarshal.Read<uint>(debugEvent.AsSpan(firstChance)) is 0)
                        {
                            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"[{executable}] raised exception 0x{exceptionCode:X8}, which nothing in it handled."));
                        }
                        if (exceptionCode is not (EXCEPTION_BREAKPOINT or STATUS_WX86_BREAKPOINT))
                        {
                            continueStatus = DBG_EXCEPTION_NOT_HANDLED;
                        }
                    }
                    else if (eventCode is EXIT_PROCESS_DEBUG_EVENT)
                    {
                        _ = ContinueDebugEvent(processId, threadId, DBG_CONTINUE);
                        return MemoryMarshal.Read<int>(debugEvent.AsSpan(union));
                    }
                    if (ContinueDebugEvent(processId, threadId, continueStatus) is 0)
                    {
                        throw new Win32Exception();
                    }
                }
            }
            finally
            {
                // Not checked, as one that has exited refuses to be ended. The debug object this thread was given goes too.
                _ = PInvoke.TerminateProcess(process, 1);
                nint debugObject = DbgUiGetThreadDebugObject();
                DbgUiSetThreadDebugObject(0);
                new SafeWaitHandle(debugObject, ownsHandle: true).Dispose();
            }
        }
    }
}
