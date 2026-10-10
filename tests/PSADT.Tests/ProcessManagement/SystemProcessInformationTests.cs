using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using PSADT.ProcessManagement;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests the single kernel snapshot of every process on the machine.
    /// </summary>
    /// <remarks>
    /// The snapshot is walked by an offset from one entry to the next rather than by a fixed stride, and each
    /// entry's name points back into the buffer the answer was read into. A wrong stride or a buffer left free to
    /// move would both still produce entries, so what is asserted here is that the entries describe the machine
    /// the framework describes rather than merely that there are some.
    /// </remarks>
    public sealed class SystemProcessInformationTests
    {
        /// <summary>
        /// Verifies that the snapshot describes this process as the framework does, which is the whole of what the
        /// hand-typed entry is read for.
        /// </summary>
        /// <remarks>
        /// The creation time is the field the framework reads and throws away, and the reason for asking the kernel
        /// directly rather than going through <c language="csharp">Process.GetProcesses()</c>. Holding it up against
        /// <c language="csharp">Process.StartTime</c> for a process whose identity is not in doubt is what proves the
        /// field is being read from where it actually sits rather than from somewhere that happens to look sensible.
        /// </remarks>
        [Fact]
        public void Get_DescribesThisProcessAsTheFrameworkDoes()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            SystemProcessInformation? host = SystemProcessInformation.Get().FirstOrDefault(entry => entry.ProcessId == (uint)current.Id);

            // Assert
            Assert.NotNull(host);
            Assert.Equal(current.ProcessName, host.ProcessName, ignoreCase: true);
            Assert.Equal(current.StartTime, host.CreationTime);
        }

        /// <summary>
        /// Verifies that the whole chain of entries is walked rather than a prefix of it, and that each one is
        /// described rather than left blank, which is what a wrong stride through the answer would produce.
        /// </summary>
        /// <remarks>The idle process is dropped as the entries are read, having an identifier of zero and no image
        /// at all, so every entry that survives to a caller is expected to describe something.</remarks>
        [Fact]
        public void Get_DescribesEveryProcessOnTheMachine()
        {
            // Act
            ReadOnlyCollection<SystemProcessInformation> entries = SystemProcessInformation.Get();

            // Assert: a machine running these has many processes, and no identifier is reported twice
            Assert.True(entries.Count > 10, $"Only {entries.Count} processes were reported.");
            Assert.Equal(entries.Count, entries.Select(static entry => entry.ProcessId).Distinct().Count());
            Assert.All(entries, static entry =>
            {
                Assert.True(entry.ProcessId > 0, "The idle process was reported, which has no image to describe.");
                Assert.False(string.IsNullOrWhiteSpace(entry.ProcessName), $"Process {entry.ProcessId.ToString(CultureInfo.InvariantCulture)} was reported with no name.");
                Assert.True(entry.CreationTime > DateTime.MinValue, $"Process {entry.ProcessId.ToString(CultureInfo.InvariantCulture)} was reported with no creation time.");
            });
        }

        /// <summary>
        /// Verifies that the snapshot and the framework agree about what is running, which they would not if the
        /// entries were being stepped through with the wrong stride.
        /// </summary>
        [Fact]
        public void Get_AgreesWithTheFrameworkOnWhatIsRunning()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            Process[] framework = Process.GetProcesses();
            try
            {
                // Act
                ReadOnlyCollection<SystemProcessInformation> entries = SystemProcessInformation.Get();

                // Assert: processes come and go between the two, so only the overlap is asserted on
                HashSet<uint> reported = [.. entries.Select(static entry => entry.ProcessId)];
                uint[] common = [.. framework.Select(static process => (uint)process.Id).Where(reported.Contains)];
                Assert.True(common.Length > 10, $"Only {common.Length} processes were common to both.");
                Assert.Contains((uint)current.Id, common);
            }
            finally
            {
                foreach (Process process in framework)
                {
                    process.Dispose();
                }
            }
        }
    }
}
