using System;
using System.IO;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Xunit;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// Tests the job that ends the processes the test helpers start once the test host has gone.
    /// </summary>
    /// <remarks>
    /// A host that has gone cannot be watched from inside it, so the job is shown to hold what the helpers start, and a
    /// job made the same way is shown to end what it holds once it is closed, as the host going closes this one.
    /// </remarks>
    public sealed class HelperProcessJobTests
    {
        /// <summary>
        /// Verifies that a target is in the job from the moment it is started.
        /// </summary>
        [Fact]
        public void Handle_HoldsATargetFromItsStart()
        {
            // Act
            using TargetProcess subject = TargetProcess.StartSuspended(ImagePath);

            // Assert
            _ = PInvoke.IsProcessInJob(subject.Handle, HelperProcessJob.Handle, out BOOL inJob);
            Assert.True(inJob);
        }

        /// <summary>
        /// Verifies that a job made for the helpers ends what it holds once its last handle is closed.
        /// </summary>
        [Fact]
        public void Create_MakesAJobThatEndsItsProcessesOnceClosed()
        {
            // Arrange
            using TargetProcess subject = TargetProcess.StartSuspended(ImagePath);
            using SafeFileHandle job = HelperProcessJob.Create();
            _ = NativeMethods.AssignProcessToJobObject(job, subject.Handle);

            // Act
            job.Dispose();

            // Assert
            Assert.Equal(WAIT_EVENT.WAIT_OBJECT_0, NativeMethods.WaitForSingleObject(subject.Handle, 30_000));
        }

        /// <summary>
        /// An image to start suspended, which never gets to run.
        /// </summary>
        private static readonly string ImagePath = Path.Join(Environment.SystemDirectory, "rundll32.exe");
    }
}
