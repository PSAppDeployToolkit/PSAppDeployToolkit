using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.Interop.Utilities;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// A process held where its loader has mapped and listed its modules, before any of its image's own code runs, for as long
    /// as this is held.
    /// </summary>
    /// <remarks>
    /// The process is started as this thread's debuggee and run to the breakpoint its loader raises once it has finished, where
    /// it is suspended and let go. Nothing debugs it after that, so unlike a debuggee this can be disposed of on any thread.
    /// </remarks>
    internal sealed class LoadedProcess : IDisposable
    {
        /// <summary>
        /// Takes ownership of a created process.
        /// </summary>
        /// <param name="processInformation">The handles and identifier the process was created with.</param>
        private LoadedProcess(in PROCESS_INFORMATION processInformation)
        {
            Handle = new(processInformation.hProcess, ownsHandle: true);
            thread = new(processInformation.hThread, ownsHandle: true);
            Id = processInformation.dwProcessId;
        }

        /// <summary>
        /// A handle to the process with every right to it.
        /// </summary>
        public SafeProcessHandle Handle { get; }

        /// <summary>
        /// The process's identifier.
        /// </summary>
        public uint Id { get; }

        /// <summary>
        /// Starts the given image and holds it once its loader has listed its modules.
        /// </summary>
        /// <param name="imagePath">The image to start, which must have the caller's architecture.</param>
        /// <returns>The process, held suspended.</returns>
        /// <exception cref="InvalidOperationException">Thrown if this thread already debugs another process.</exception>
        /// <exception cref="Win32Exception">Thrown if the process did not reach its loader's breakpoint in time, or could not be let go.</exception>
        public static LoadedProcess Start(string imagePath)
        {
            // Closing a debug object the thread already had would end its debuggees.
            if (!NativeMethods.DbgUiGetThreadDebugObject().IsNull)
            {
                throw new InvalidOperationException("This thread already debugs another process.");
            }
            STARTUPINFOW startupInfo = new() { cb = (uint)Unsafe.SizeOf<STARTUPINFOW>() };
            Span<char> commandLine = $"\"{imagePath}\"\0".ToCharArray();
            _ = NativeMethods.CreateProcess(imagePath, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, PROCESS_CREATION_FLAGS.DEBUG_ONLY_THIS_PROCESS | PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW, lpEnvironment: null, lpCurrentDirectory: null, in startupInfo, out PROCESS_INFORMATION processInformation);
            LoadedProcess? process = new(in processInformation);
            try
            {
                try
                {
                    HelperProcessJob.Add(process.Handle);
                    process.Hold();
                }
                finally
                {
                    // Closing the debug object ends the process if it was never let go.
                    HANDLE debugObject = NativeMethods.DbgUiGetThreadDebugObject();
                    if (!debugObject.IsNull)
                    {
                        NativeMethods.DbgUiSetThreadDebugObject(HANDLE.Null);
                        using SafeFileHandle handle = new(debugObject, ownsHandle: true);
                    }
                }
                LoadedProcess held = process;
                process = null;
                return held;
            }
            finally
            {
                process?.Dispose();
            }
        }

        /// <summary>
        /// Ends the process.
        /// </summary>
        public void Dispose()
        {
            if (Handle.IsClosed)
            {
                return;
            }
            try
            {
                // A process already ending refuses to be ended again.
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
        /// Runs the process to its loader's breakpoint, suspends it there, and stops debugging it.
        /// </summary>
        /// <exception cref="Win32Exception">Thrown if the process did not reach its loader's breakpoint in time, or could not be let go.</exception>
        private void Hold()
        {
            [DllImport("ntdll.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern NTSTATUS NtSuspendProcess(SafeProcessHandle ProcessHandle);

            uint threadId = RunToLoaderBreakpoint();

            // Suspend it before letting go to keep its own code from running.
            NTSTATUS status = NtSuspendProcess(Handle);
            if (status != NTSTATUS.STATUS_SUCCESS)
            {
                throw ExceptionUtilities.GetException(status);
            }
            if (!Continue(Id, threadId, DBG_CONTINUE))
            {
                throw new Win32Exception();
            }
            _ = NativeMethods.DebugActiveProcessStop(Id);
        }

        /// <summary>
        /// Carries the process on as far as the breakpoint its loader raises once it has finished, where it waits on this thread.
        /// </summary>
        /// <returns>The identifier of the thread waiting at the breakpoint.</returns>
        /// <exception cref="Win32Exception">Thrown if the process exited, or did not reach the breakpoint in time.</exception>
        private static uint RunToLoaderBreakpoint()
        {
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int WaitForDebugEvent([Out] byte[] lpDebugEvent, uint dwMilliseconds);

            byte[] debugEvent = new byte[DebugEventSize];
            int detailsOffset = Marshal.OffsetOf<DebugEventHeader>(nameof(DebugEventHeader.FirstField)).ToInt32();
            while (true)
            {
                if (WaitForDebugEvent(debugEvent, 30_000) is 0)
                {
                    throw new Win32Exception();
                }
                DebugEventHeader header = MemoryMarshal.Read<DebugEventHeader>(debugEvent);
                uint continueStatus = DBG_CONTINUE;
                if (header.DebugEventCode is CREATE_PROCESS_DEBUG_EVENT or LOAD_DLL_DEBUG_EVENT)
                {
                    CloseFile(header.FirstField);
                }
                else if (header.DebugEventCode is EXCEPTION_DEBUG_EVENT)
                {
                    // The exception's code leads the event's details.
                    if (MemoryMarshal.Read<uint>(debugEvent.AsSpan(detailsOffset)) is STATUS_BREAKPOINT)
                    {
                        return header.ThreadId;
                    }
                    continueStatus = DBG_EXCEPTION_NOT_HANDLED;
                }
                else if (header.DebugEventCode is EXIT_PROCESS_DEBUG_EVENT)
                {
                    throw new Win32Exception((int)WIN32_ERROR.ERROR_PROCESS_ABORTED);
                }
                if (!Continue(header.ProcessId, header.ThreadId, continueStatus))
                {
                    throw new Win32Exception();
                }
            }
        }

        /// <summary>
        /// Lets a debuggee's thread carry on from the debug event it stopped at.
        /// </summary>
        /// <param name="processId">The debuggee's identifier.</param>
        /// <param name="threadId">The identifier of the thread that stopped.</param>
        /// <param name="continueStatus">Whether an exception it stopped for was handled.</param>
        /// <returns><see langword="true"/> if it carried on; otherwise, <see langword="false"/>, with the reason left as the last error.</returns>
        private static bool Continue(uint processId, uint threadId, uint continueStatus)
        {
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int ContinueDebugEvent(uint dwProcessId, uint dwThreadId, uint dwContinueStatus);

            return ContinueDebugEvent(processId, threadId, continueStatus) is not 0;
        }

        /// <summary>
        /// Closes the handle to an image file a debug event hands its debugger.
        /// </summary>
        /// <param name="file">The handle, which may be a null handle.</param>
        private static void CloseFile(nint file)
        {
            using SafeFileHandle handle = new(file, ownsHandle: true);
        }

        /// <summary>
        /// The leading members of a debug event, which every event shares.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private readonly struct DebugEventHeader
        {
            /// <summary>
            /// What kind of event it is.
            /// </summary>
            public readonly uint DebugEventCode;

            /// <summary>
            /// The debuggee's identifier.
            /// </summary>
            public readonly uint ProcessId;

            /// <summary>
            /// The identifier of the thread that stopped.
            /// </summary>
            public readonly uint ThreadId;

            /// <summary>
            /// The first member of the event's details, which for a process starting or a module loading is a handle to the image's file.
            /// </summary>
            public readonly nint FirstField;
        }

        /// <summary>
        /// A size every debug event fits in, being 176 bytes on 64-bit Windows.
        /// </summary>
        private const int DebugEventSize = 256;

        /// <summary>
        /// The debug event for a debuggee raising an exception.
        /// </summary>
        private const uint EXCEPTION_DEBUG_EVENT = 1;

        /// <summary>
        /// The debug event for a debuggee starting.
        /// </summary>
        private const uint CREATE_PROCESS_DEBUG_EVENT = 3;

        /// <summary>
        /// The debug event for a debuggee exiting.
        /// </summary>
        private const uint EXIT_PROCESS_DEBUG_EVENT = 5;

        /// <summary>
        /// The debug event for a debuggee loading a module.
        /// </summary>
        private const uint LOAD_DLL_DEBUG_EVENT = 6;

        /// <summary>
        /// The exception a breakpoint raises, as the loader's does once it has finished.
        /// </summary>
        private const uint STATUS_BREAKPOINT = 0x80000003;

        /// <summary>
        /// The status a debuggee carries on with, as though nothing had stopped it.
        /// </summary>
        private const uint DBG_CONTINUE = 0x00010002;

        /// <summary>
        /// The status a debuggee carries on with when the exception it stopped for is its own to handle.
        /// </summary>
        private const uint DBG_EXCEPTION_NOT_HANDLED = 0x80010001;

        /// <summary>
        /// A handle to the process's initial thread.
        /// </summary>
        private readonly SafeFileHandle thread;
    }
}
