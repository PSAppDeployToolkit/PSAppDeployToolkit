using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PSADT.Invoke.Tests.TestHelpers
{
    /// <summary>
    /// A job that ends the processes the test helpers start once this test host has gone, however it went.
    /// </summary>
    /// <remarks>
    /// Windows ends what is in a kill-on-close job once the job's last handle closes, and the only handle is the one held
    /// here for the life of the host. A process in the job starts its children in it too, so putting a helper in it covers
    /// everything that helper starts. The host itself is never put in it. The launcher wraps no job calls, so they are
    /// declared here.
    /// </remarks>
    internal static class HelperProcessJob
    {
        /// <summary>
        /// Gets the job, which is made on first use and closed only by this host exiting.
        /// </summary>
        public static SafeFileHandle Handle => Job.Value;

        /// <summary>
        /// Puts a process this host has just started into the job.
        /// </summary>
        /// <param name="hProcess">The process, with the rights to set its quota and to end it.</param>
        /// <exception cref="Win32Exception">Thrown if the process could not be put in the job.</exception>
        public static void Add(SafeProcessHandle hProcess)
        {
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int AssignProcessToJobObject(SafeFileHandle hJob, SafeProcessHandle hProcess);

            if (AssignProcessToJobObject(Job.Value, hProcess) is 0)
            {
                throw new Win32Exception();
            }
        }

        /// <summary>
        /// Makes a job that ends every process in it once its last handle is closed.
        /// </summary>
        /// <returns>The job, which the caller must dispose of.</returns>
        /// <exception cref="Win32Exception">Thrown if the job could not be made or set up.</exception>
        public static SafeFileHandle Create()
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern SafeFileHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetInformationJobObject(SafeFileHandle hJob, int JobObjectInformationClass, in ExtendedLimitInformation lpJobObjectInformation, int cbJobObjectInformationLength);

            SafeFileHandle job = CreateJobObjectW(IntPtr.Zero, lpName: null);
            ExtendedLimitInformation limits = new(JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE);
            if (job.IsInvalid || SetInformationJobObject(job, JobObjectExtendedLimitInformation, in limits, Marshal.SizeOf<ExtendedLimitInformation>()) is 0)
            {
                Win32Exception failure = new();
                job.Dispose();
                throw failure;
            }
            return job;
        }

        /// <summary>
        /// The information class for a job's extended limits.
        /// </summary>
        private const int JobObjectExtendedLimitInformation = 9;

        /// <summary>
        /// The limit that ends every process in a job once its last handle is closed.
        /// </summary>
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        /// <summary>
        /// The job, made on first use.
        /// </summary>
        private static readonly Lazy<SafeFileHandle> Job = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>
        /// A job's extended limits, laid out as Windows reads them, of which only the limit flags are given here.
        /// </summary>
        /// <param name="limitFlags">The limits that apply.</param>
        [StructLayout(LayoutKind.Sequential)]
        private readonly struct ExtendedLimitInformation(uint limitFlags)
        {
            public readonly long PerProcessUserTimeLimit;
            public readonly long PerJobUserTimeLimit;
            public readonly uint LimitFlags = limitFlags;
            public readonly nuint MinimumWorkingSetSize;
            public readonly nuint MaximumWorkingSetSize;
            public readonly uint ActiveProcessLimit;
            public readonly nuint Affinity;
            public readonly uint PriorityClass;
            public readonly uint SchedulingClass;
            public readonly ulong ReadOperationCount;
            public readonly ulong WriteOperationCount;
            public readonly ulong OtherOperationCount;
            public readonly ulong ReadTransferCount;
            public readonly ulong WriteTransferCount;
            public readonly ulong OtherTransferCount;
            public readonly nuint ProcessMemoryLimit;
            public readonly nuint JobMemoryLimit;
            public readonly nuint PeakProcessMemoryUsed;
            public readonly nuint PeakJobMemoryUsed;
        }
    }
}
