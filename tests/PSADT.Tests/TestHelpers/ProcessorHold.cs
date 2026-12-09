using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using Windows.Win32.System.Threading;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Keeps a thread of this process from running until disposed of, by pinning it to one processor at idle priority beside a
    /// thread spinning there at the highest priority.
    /// </summary>
    /// <remarks>
    /// A thread runs its own exit, so one held here and terminated has not gone straight after: measured, it went no sooner
    /// than 1.2 ms after the terminate, against a median of 0.1 to 0.3 ms left alone, as Windows lifts a starved thread now
    /// and then. The spinner is native code, so a garbage collection cannot pause it. The held thread keeps the processor and
    /// priority it was given, and everything else in this process needs another processor.
    /// </remarks>
    internal sealed class ProcessorHold : IDisposable
    {
        /// <summary>
        /// Takes ownership of a spinner that has been started.
        /// </summary>
        /// <param name="spinner">The spinning thread.</param>
        /// <param name="spinRoutine">The code it runs.</param>
        private ProcessorHold(SafeWaitHandle spinner, SafeVirtualAllocHandle spinRoutine)
        {
            this.spinner = spinner;
            this.spinRoutine = spinRoutine;
        }

        /// <summary>
        /// Whether this process may run on more than one processor, as holding a thread on one needs.
        /// </summary>
        public static bool IsPossible { get; } = CountProcessors() > 1;

        /// <summary>
        /// Pins the given thread to the last processor this process may use at idle priority, and starts a thread spinning
        /// there at the highest priority.
        /// </summary>
        /// <param name="thread">The thread to hold, with the rights to query and set its information.</param>
        /// <returns>The hold, which releases the thread once disposed of.</returns>
        /// <exception cref="Win32Exception">Thrown if either thread's processor or priority could not be set.</exception>
        /// <exception cref="PlatformNotSupportedException">Thrown if no spin routine is written for this process's architecture.</exception>
        public static ProcessorHold Begin(SafeWaitHandle thread)
        {
            UIntPtr processor = LastProcessor();
            Pin(thread, processor, THREAD_PRIORITY_IDLE);
            ProcessorHold? hold = Spin(GetSpinRoutine());
            try
            {
                Pin(hold.spinner, processor, THREAD_PRIORITY_HIGHEST);
                ProcessorHold held = hold;
                hold = null;
                return held;
            }
            finally
            {
                hold?.Dispose();
            }
        }

        /// <summary>
        /// Ends the spinner, which lets the held thread run again.
        /// </summary>
        public void Dispose()
        {
            if (spinner.IsClosed)
            {
                return;
            }
            End(spinner);
            spinner.Dispose();
            spinRoutine.Dispose();
        }

        /// <summary>
        /// Starts a thread running the given code, as the name query's own thread is started, so that ending it can never leave
        /// the loader lock held.
        /// </summary>
        /// <param name="code">The code, which must never return.</param>
        /// <returns>A hold owning the thread and its code, which ends the thread once disposed of.</returns>
        private static ProcessorHold Spin(byte[] code)
        {
            SafeVirtualAllocHandle? routine = SafeVirtualAllocHandle.Alloc(code.Length, VIRTUAL_ALLOCATION_TYPE.MEM_COMMIT | VIRTUAL_ALLOCATION_TYPE.MEM_RESERVE, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE);
            try
            {
                _ = routine.Write(code);
                using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
                _ = NativeMethods.FlushInstructionCache(currentProcess, routine, (nuint)code.Length);
                _ = NativeMethods.NtCreateThreadEx(out SafeWaitHandle started, THREAD_ACCESS_RIGHTS.THREAD_ALL_ACCESS, currentProcess, routine, CreateFlags: THREAD_CREATE_FLAGS.THREAD_CREATE_FLAGS_SKIP_THREAD_ATTACH);
                ProcessorHold hold = new(started, routine);
                routine = null;
                return hold;
            }
            finally
            {
                routine?.Dispose();
            }
        }

        /// <summary>
        /// Ends a spinner and waits for it to go, so the code it runs can be freed.
        /// </summary>
        /// <param name="spinner">The spinner.</param>
        private static void End(SafeWaitHandle spinner)
        {
            _ = NativeMethods.NtTerminateThread(spinner, NTSTATUS.STATUS_SUCCESS);
            _ = NativeMethods.WaitForSingleObject(spinner, PInvoke.INFINITE);
        }

        /// <summary>
        /// Restricts a thread to one processor and sets its priority.
        /// </summary>
        /// <param name="thread">The thread.</param>
        /// <param name="processor">The processor, as an affinity mask with one bit set.</param>
        /// <param name="priority">The priority.</param>
        /// <exception cref="Win32Exception">Thrown if the processor or priority could not be set.</exception>
        private static void Pin(SafeWaitHandle thread, UIntPtr processor, int priority)
        {
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern UIntPtr SetThreadAffinityMask(SafeWaitHandle hThread, UIntPtr dwThreadAffinityMask);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetThreadPriority(SafeWaitHandle hThread, int nPriority);

            if (SetThreadAffinityMask(thread, processor) == UIntPtr.Zero || SetThreadPriority(thread, priority) is 0)
            {
                throw new Win32Exception();
            }
        }

        /// <summary>
        /// Gets the last processor this process may run on, as an affinity mask with that one bit set.
        /// </summary>
        /// <returns>The processor's affinity mask.</returns>
        private static UIntPtr LastProcessor()
        {
            ulong affinity = GetAffinity();
            ulong processor = 1UL << 63;
            while ((affinity & processor) is 0)
            {
                processor >>= 1;
            }
            return (UIntPtr)processor;
        }

        /// <summary>
        /// Counts the processors this process may run on.
        /// </summary>
        /// <returns>The number of processors.</returns>
        private static int CountProcessors()
        {
            int count = 0;
            for (ulong affinity = GetAffinity(); affinity is not 0; affinity &= affinity - 1)
            {
                count++;
            }
            return count;
        }

        /// <summary>
        /// Gets the processors this process may run on.
        /// </summary>
        /// <returns>The process's affinity mask.</returns>
        private static ulong GetAffinity()
        {
            using Process current = Process.GetCurrentProcess();

            // Keep the top processor's bit without overflowing or sign-extending it.
            return Environment.Is64BitProcess ? unchecked((ulong)current.ProcessorAffinity.ToInt64()) : unchecked((uint)current.ProcessorAffinity.ToInt32());
        }

        /// <summary>
        /// Gets an instruction that branches to itself, for the processor architecture this process runs as.
        /// </summary>
        /// <returns>The instruction's bytes.</returns>
        /// <exception cref="PlatformNotSupportedException">Thrown if no spin routine is written for this process's architecture.</exception>
        private static byte[] GetSpinRoutine()
        {
            Architecture processArchitecture = RuntimeInformation.ProcessArchitecture;
            return processArchitecture is Architecture.X64 or Architecture.X86 ? [0xEB, 0xFE] : processArchitecture is Architecture.Arm64 ? [0x00, 0x00, 0x00, 0x14] : throw new PlatformNotSupportedException("Unsupported architecture: " + processArchitecture);
        }

        /// <summary>
        /// The idle thread priority.
        /// </summary>
        private const int THREAD_PRIORITY_IDLE = -15;

        /// <summary>
        /// The highest thread priority short of time-critical.
        /// </summary>
        private const int THREAD_PRIORITY_HIGHEST = 2;

        /// <summary>
        /// The spinning thread.
        /// </summary>
        private readonly SafeWaitHandle spinner;

        /// <summary>
        /// The code the spinning thread runs, freed once it has gone.
        /// </summary>
        private readonly SafeVirtualAllocHandle spinRoutine;
    }
}
