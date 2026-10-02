using Windows.Win32;
using Windows.Win32.Foundation;
using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Tests the job that ends the processes the test helpers start once the test host has gone.
    /// </summary>
    /// <remarks>
    /// A host that has gone cannot be watched from inside it, so the job is shown to hold what the helpers start.
    /// </remarks>
    public sealed class HelperProcessJobTests
    {
        /// <summary>
        /// Verifies that a suspended process is in the job from the moment it is started.
        /// </summary>
        [Fact]
        public void Handle_HoldsASuspendedProcessFromItsStart()
        {
            // Act
            using SuspendedProcess subject = SuspendedProcess.Start();

            // Assert
            _ = PInvoke.IsProcessInJob(subject.Handle, HelperProcessJob.Handle, out BOOL inJob);
            Assert.True(inJob);
        }

        /// <summary>
        /// Verifies that a suspended process given another as its parent is in the job too.
        /// </summary>
        [Fact]
        public void Handle_HoldsASuspendedProcessStartedUnderAnother()
        {
            // Act
            using SuspendedProcess parent = SuspendedProcess.Start();
            using SuspendedProcess subject = SuspendedProcess.Start(parent);

            // Assert
            _ = PInvoke.IsProcessInJob(subject.Handle, HelperProcessJob.Handle, out BOOL inJob);
            Assert.True(inJob);
        }
    }
}
