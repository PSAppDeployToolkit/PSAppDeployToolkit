using System;
using System.Globalization;
using System.IO;
using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Tests the scratch directory every test writes to.
    /// </summary>
    public sealed class TempDirectoryTests
    {
        /// <summary>
        /// Verifies that the run's clean-up deletes a program that was running when its directory was disposed.
        /// </summary>
        /// <remarks>Windows holds an ended program for some milliseconds (undocumented, measured). The test waits a second.</remarks>
        [Fact]
        public void Dispose_LeavesARunningProgramForTheRunsCleanUp()
        {
            // Arrange: a copy of PING running from the directory
            TempDirectory? temp = new();
            SuspendedProcess? process = null;
            try
            {
                string directory = temp.FullName;
                string image = temp.GetPath($"PSADT{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}.exe");
                File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
                temp.OpenForDeletion(image);
                process = SuspendedProcess.Start(image);

                // Act
                temp.Dispose();
                temp = null;

                // Assert: kept while it runs, and deleted by the clean-up once it has ended
                Assert.True(File.Exists(image));
                process.Dispose();
                process = null;
                _ = TestContext.Current.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
                TempDirectoryCleanup.DeleteDeferred();
                Assert.False(Directory.Exists(directory));
            }
            finally
            {
                process?.Dispose();
                temp?.Dispose();
            }
        }
    }
}
