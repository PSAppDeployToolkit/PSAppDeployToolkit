using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// A process held on its way out: ended, with its exit code, but not yet signalled, for as long as this is held.
    /// </summary>
    /// <remarks>
    /// The process is this thread's debuggee, and a debuggee's last thread waits at its exit for its debugger to carry
    /// on, so until then the process cannot finish and Windows refuses to end it again. Debug events go only to the
    /// thread that started the debuggee, so this must be disposed of on the thread that started it.
    /// </remarks>
    internal sealed class ExitingProcess : IDisposable
    {
        /// <summary>
        /// Takes ownership of a created process.
        /// </summary>
        /// <param name="processInformation">The handles and identifier the process was created with.</param>
        private ExitingProcess(in PROCESS_INFORMATION processInformation)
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
        /// Starts a process as this thread's debuggee, ends it with the given exit code, and holds it at its exit.
        /// </summary>
        /// <param name="exitCode">The exit code to end it with.</param>
        /// <returns>The process, held on its way out.</returns>
        /// <exception cref="InvalidOperationException">Thrown if this thread already debugs another process.</exception>
        /// <exception cref="Win32Exception">Thrown if the process did not reach its exit in time.</exception>
        public static ExitingProcess Start(uint exitCode)
        {
            // Only a debug object made here is released, as closing one the thread already had would end its other debuggees.
            if (!NativeMethods.DbgUiGetThreadDebugObject().IsNull)
            {
                throw new InvalidOperationException("This thread already debugs another process.");
            }
            STARTUPINFOW startupInfo = new() { cb = (uint)Unsafe.SizeOf<STARTUPINFOW>() };
            Span<char> commandLine = $"\"{ImagePath}\"\0".ToCharArray();
            _ = NativeMethods.CreateProcess(ImagePath, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: false, PROCESS_CREATION_FLAGS.DEBUG_ONLY_THIS_PROCESS | PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW, lpEnvironment: null, lpCurrentDirectory: null, in startupInfo, out PROCESS_INFORMATION processInformation);
            ExitingProcess? process = new(in processInformation);
            try
            {
                process.RunToExit(exitCode);
                ExitingProcess held = process;
                process = null;
                return held;
            }
            finally
            {
                process?.Dispose();
            }
        }

        /// <summary>
        /// Lets the process finish, and releases this thread's debug object.
        /// </summary>
        public void Dispose()
        {
            if (Handle.IsClosed)
            {
                return;
            }
            try
            {
                // Closing the debug object also ends the process if it never reached its exit.
                if (exitThreadId is not 0)
                {
                    _ = Continue(Id, exitThreadId);
                }
                HANDLE debugObject = NativeMethods.DbgUiGetThreadDebugObject();
                if (!debugObject.IsNull)
                {
                    NativeMethods.DbgUiSetThreadDebugObject(HANDLE.Null);
                    using SafeFileHandle handle = new(debugObject, ownsHandle: true);
                }
                _ = NativeMethods.WaitForSingleObject(Handle, 30_000);
            }
            finally
            {
                thread.Dispose();
                Handle.Dispose();
            }
        }

        /// <summary>
        /// Ends the process as soon as it exists, and carries it on as far as its exit, where it waits on this thread.
        /// </summary>
        /// <param name="exitCode">The exit code to end it with.</param>
        /// <exception cref="Win32Exception">Thrown if the process did not reach its exit in time.</exception>
        private void RunToExit(uint exitCode)
        {
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int WaitForDebugEvent([Out] byte[] lpDebugEvent, uint dwMilliseconds);

            byte[] debugEvent = new byte[DebugEventSize];
            while (true)
            {
                if (WaitForDebugEvent(debugEvent, 30_000) is 0)
                {
                    throw new Win32Exception();
                }
                DebugEventHeader header = MemoryMarshal.Read<DebugEventHeader>(debugEvent);
                if (header.DebugEventCode is EXIT_PROCESS_DEBUG_EVENT)
                {
                    exitThreadId = header.ThreadId;
                    return;
                }
                if (header.DebugEventCode is CREATE_PROCESS_DEBUG_EVENT or LOAD_DLL_DEBUG_EVENT)
                {
                    CloseFile(header.FirstField);
                }
                if (header.DebugEventCode is CREATE_PROCESS_DEBUG_EVENT)
                {
                    _ = NativeMethods.TerminateProcess(Handle, exitCode);
                }
                if (!Continue(header.ProcessId, header.ThreadId))
                {
                    throw new Win32Exception();
                }
            }
        }

        /// <summary>
        /// Lets a debuggee's thread carry on from the debug event it stopped at, as though nothing had stopped it.
        /// </summary>
        /// <param name="processId">The debuggee's identifier.</param>
        /// <param name="threadId">The identifier of the thread that stopped.</param>
        /// <returns><see langword="true"/> if it carried on; otherwise, <see langword="false"/>, with the reason left as the last error.</returns>
        private static bool Continue(uint processId, uint threadId)
        {
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int ContinueDebugEvent(uint dwProcessId, uint dwThreadId, uint dwContinueStatus);

            return ContinueDebugEvent(processId, threadId, DBG_CONTINUE) is not 0;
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
        /// The image the process is created from, which never gets to run.
        /// </summary>
        private static readonly string ImagePath = Path.Join(Environment.SystemDirectory, "rundll32.exe");

        /// <summary>
        /// A size every debug event fits in, being 176 bytes on 64-bit Windows.
        /// </summary>
        private const int DebugEventSize = 256;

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
        /// The status a debuggee carries on with, as though nothing had stopped it.
        /// </summary>
        private const uint DBG_CONTINUE = 0x00010002;

        /// <summary>
        /// A handle to the process's initial thread.
        /// </summary>
        private readonly SafeFileHandle thread;

        /// <summary>
        /// The identifier of the thread waiting at the process's exit, once it is.
        /// </summary>
        private uint exitThreadId;
    }
}
