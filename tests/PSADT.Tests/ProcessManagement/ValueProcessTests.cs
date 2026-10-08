using System;
using System.Diagnostics;
using PSADT.ProcessManagement;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests a process that holds its own handle and compares by which process it is.
    /// </summary>
    /// <remarks>
    /// The test host is the subject wherever opening is all that happens, since it is certain to be running and
    /// certain to let this caller open it. Ending one is tried on a PING started for the purpose, because the only
    /// process a test may end is one it started itself.
    /// </remarks>
    public sealed class ValueProcessTests
    {
        /// <summary>
        /// Verifies that opening a process by its identifier yields that process.
        /// </summary>
        [Fact]
        public void Open_YieldsTheProcessAsked()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act
            using ValueProcess opened = ValueProcess.Open(current.Id);

            // Assert
            Assert.Equal(current.Id, opened.Id);
            Assert.Equal(current.ProcessName, opened.ProcessName, ignoreCase: true);
        }

        /// <summary>
        /// Verifies that a process opened to be ended can be, which it could not if the handle it holds had been
        /// opened without the right to do so.
        /// </summary>
        [Fact]
        public void OpenToEnd_YieldsAProcessThatCanBeEnded()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                // Act
                using (ValueProcess opened = ValueProcess.OpenToEnd(child.Id))
                {
                    opened.Kill();
                }

                // Assert
                Assert.True(child.WaitForExit(30000), "The process was not ended.");
            }
            finally
            {
                if (!ProcessUtilities.HasProcessExited(child.Id))
                {
                    child.Kill();
                }
            }
        }

        /// <summary>
        /// Verifies that a process opened to be waited on can be waited on.
        /// </summary>
        [Fact]
        public void OpenToWait_YieldsAProcessThatCanBeWaitedOn()
        {
            // Arrange
            using Process? child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);

            // Act & Assert
            using ValueProcess opened = ValueProcess.OpenToWait(child.Id);
            Assert.True(opened.WaitForExit(30000), "The wait did not complete.");
        }

        /// <summary>
        /// Verifies that an identifier no process can have is refused rather than opened.
        /// </summary>
        /// <param name="processId">The identifier to refuse.</param>
        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void Open_RefusesAnIdentifierNoProcessCanHave(int processId)
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => ValueProcess.Open(processId));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => ValueProcess.OpenToWait(processId));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => ValueProcess.OpenToEnd(processId));
        }

        /// <summary>
        /// Verifies that two openings of one process are equal, and agree on their hash, since that is what this
        /// type exists to do and a <see cref="Process"/> on its own does not.
        /// </summary>
        [Fact]
        public void Equality_IsByWhichProcessItIs()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();

            // Act: two separate openings of the same process
            using ValueProcess first = ValueProcess.Open(current.Id);
            using ValueProcess second = ValueProcess.Open(current.Id);

            // Assert: separate objects, separate handles, same process
            Assert.NotSame(first, second);
            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
            Assert.True(first == second);
            Assert.False(first != second);
        }

        /// <summary>
        /// Verifies that two openings of one process go on comparing equal once either has been disposed of.
        /// </summary>
        /// <remarks>
        /// This is why what the process is gets read and kept when it is opened rather than asked of the base class
        /// on demand. Everything the base class answers comes from the handle, and it stops answering once that has
        /// been closed, so an equality built on it would throw for anything a hashed container happened to still be
        /// holding. The assertion on the identifier below is there to show that is not hypothetical.
        /// </remarks>
        [Fact]
        public void Equality_SurvivesDisposal()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess first = ValueProcess.Open(current.Id);
            ValueProcess second = ValueProcess.Open(current.Id);

            // Act
            second.Dispose();

            // Assert: the base class has stopped answering, and the comparison has not
            _ = Assert.Throws<InvalidOperationException>(() => _ = second.Id);
            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
        }

        /// <summary>
        /// Verifies that two different processes are not equal.
        /// </summary>
        [Fact]
        public void Equality_DistinguishesDifferentProcesses()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using Process? child = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Assert.NotNull(child);
            try
            {
                // Act
                using ValueProcess host = ValueProcess.Open(current.Id);
                using ValueProcess other = ValueProcess.Open(child.Id);

                // Assert
                Assert.NotEqual(host, other);
                Assert.False(host == other);
                Assert.True(host != other);
            }
            finally
            {
                child.Kill();
            }
        }

        /// <summary>
        /// Verifies that a plain process is never equal to one of these, since nothing was read from it while its
        /// identifier was pinned to say which process it is.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Assertions", "xUnit2024:Do not use boolean asserts for simple equality tests", Justification = "The operators are what is under test here, and Assert.NotNull would never reach them.")]
        [Fact]
        public void Equality_RejectsAProcessThatIsNotOneOfThese()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using ValueProcess opened = ValueProcess.Open(current.Id);

            // Act & Assert
            Assert.False(opened.Equals(current));
            Assert.False(opened.Equals(other: null));
            Assert.False(opened == null);
            Assert.True(opened != null);
        }

        /// <summary>
        /// Verifies that disposing of one closes the handle it was given, so that nothing has to be closed twice or
        /// is left open by the caller.
        /// </summary>
        [Fact]
        public void Dispose_ClosesTheHandleItWasGiven()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            ValueProcess opened = ValueProcess.Open(current.Id);
            Assert.False(opened.SafeHandle.IsClosed);

            // Act
            opened.Dispose();

            // Assert
            _ = Assert.Throws<InvalidOperationException>(() => _ = opened.Id);
        }
    }
}
