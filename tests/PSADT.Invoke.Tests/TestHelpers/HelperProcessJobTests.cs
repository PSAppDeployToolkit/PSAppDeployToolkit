using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace PSADT.Invoke.Tests.TestHelpers
{
    /// <summary>
    /// Tests the job that ends the processes the test helpers start once the test host has gone.
    /// </summary>
    /// <remarks>
    /// A host that has gone cannot be watched from inside it, so the job is shown to take a process, and a job made the
    /// same way is shown to end what it holds once it is closed, as the host going closes this one. The subject is a ping,
    /// which runs long enough to be looked at and is ended here either way.
    /// </remarks>
    [Collection(InheritedHandleCollection.Name)]
    public sealed class HelperProcessJobTests
    {
        /// <summary>
        /// Verifies that a process put in the job is in it.
        /// </summary>
        [Fact]
        public void Add_PutsTheProcessInTheJob()
        {
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int IsProcessInJob(SafeProcessHandle ProcessHandle, SafeFileHandle JobHandle, out int Result);

            // Arrange
            using Process ping = StartPing();
            try
            {
                // Act
                HelperProcessJob.Add(ping.SafeHandle);

                // Assert
                Assert.NotEqual(0, IsProcessInJob(ping.SafeHandle, HelperProcessJob.Handle, out int inJob));
                Assert.NotEqual(0, inJob);
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a job made for the helpers ends what it holds once its last handle is closed.
        /// </summary>
        [Fact]
        public void Create_MakesAJobThatEndsItsProcessesOnceClosed()
        {
            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int AssignProcessToJobObject(SafeFileHandle hJob, SafeProcessHandle hProcess);

            // Arrange
            using Process ping = StartPing();
            try
            {
                using SafeFileHandle job = HelperProcessJob.Create();
                Assert.NotEqual(0, AssignProcessToJobObject(job, ping.SafeHandle));

                // Act
                job.Dispose();

                // Assert
                Assert.True(ping.WaitForExit(30_000), "The job did not end the process once closed.");
            }
            finally
            {
                if (!ping.WaitForExit(0))
                {
                    ping.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that the ping inherits no handle this process has open.
        /// </summary>
        [Fact]
        public void StartPing_InheritsNoHandle()
        {
            // Arrange: an inheritable handle, as a launcher test holds one
            string path = Path.GetTempFileName();
            try
            {
                using FileStream held = new(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Inheritable);
                using Process ping = StartPing();
                held.Dispose();
                try
                {
                    // Act: an open refusing to share fails while the ping holds a copy
                    using FileStream alone = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

                    // Assert
                    Assert.True(alone.CanWrite);
                }
                finally
                {
                    if (!ping.WaitForExit(0))
                    {
                        ping.Kill();
                        _ = ping.WaitForExit(30_000);
                    }
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        /// <summary>
        /// Starts a ping that would run for two minutes, with no window.
        /// </summary>
        /// <remarks>Started by the shell, it inherits no handle another test has open.</remarks>
        /// <returns>The ping, which the caller must end and dispose of.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the ping did not start.</exception>
        private static Process StartPing()
        {
            return Process.Start(new ProcessStartInfo(Path.Join(Environment.SystemDirectory, "PING.EXE"), "-n 120 127.0.0.1") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden }) ?? throw new InvalidOperationException("The ping did not start.");
        }
    }
}
