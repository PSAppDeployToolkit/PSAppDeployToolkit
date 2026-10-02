using System;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32.System.JobObjects;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// A job that ends the processes the test helpers start once this test host has gone, however it went.
    /// </summary>
    /// <remarks>
    /// Windows ends what is in a kill-on-close job once the job's last handle closes, and the only handle is the one held
    /// here for the life of the host, so a run that is aborted or crashes cannot leave a helper's process behind. The host
    /// itself is never put in it, as a test may need the host to be outside every job.
    /// </remarks>
    internal static class HelperProcessJob
    {
        /// <summary>
        /// Gets the job, which is made on first use and closed only by this host exiting.
        /// </summary>
        public static SafeFileHandle Handle => Job.Value;

        /// <summary>
        /// Puts a process this host has just created into the job.
        /// </summary>
        /// <remarks>A process created with one in the job as its parent is in it already, and putting it in again does
        /// nothing.</remarks>
        /// <param name="hProcess">The process, with the rights to set its quota and to end it.</param>
        public static void Add(SafeProcessHandle hProcess)
        {
            _ = NativeMethods.AssignProcessToJobObject(Job.Value, hProcess);
        }

        /// <summary>
        /// Makes a job that ends every process in it once its last handle is closed.
        /// </summary>
        /// <returns>The job, which the caller must dispose of.</returns>
        public static SafeFileHandle Create()
        {
            SafeFileHandle? job = NativeMethods.CreateJobObject();
            try
            {
                JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = new() { BasicLimitInformation = new() { LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE } };
                _ = NativeMethods.SetInformationJobObject(job, in limits);
                SafeFileHandle created = job;
                job = null;
                return created;
            }
            finally
            {
                job?.Dispose();
            }
        }

        /// <summary>
        /// The job, made on first use.
        /// </summary>
        private static readonly Lazy<SafeFileHandle> Job = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);
    }
}
