using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PSADT.Collections;
using PSADT.ProcessManagement;
using PSADT.Tests.TestHelpers;
using Xunit;

namespace PSADT.Tests.ProcessManagement
{
    /// <summary>
    /// Tests the summary of a running process that a close-applications prompt is built from.
    /// </summary>
    /// <remarks>
    /// This is the last thing between a matched process and a person being asked to close it, so what
    /// matters is that everything the prompt shows is populated: a name, a description worth reading, and
    /// a path that actually exists.
    /// </remarks>
    public sealed class ProcessToCloseTests
    {
        /// <summary>
        /// Verifies that a matched process carries over into the summary with everything the prompt needs.
        /// </summary>
        [Fact]
        public void ProcessToClose_CarriesOverTheMatchedProcess()
        {
            // Arrange
            using Process current = Process.GetCurrentProcess();
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(current.ProcessName, "A supplied description")]);
            Assert.NotNull(running);
            RunningProcessInfo? host = running.FirstOrDefault(info => info.Process.Id == current.Id);
            Assert.NotNull(host);

            // Act
            ProcessToClose toClose = new(host);

            // Assert
            Assert.Equal(current.ProcessName, toClose.Name);
            Assert.Equal("A supplied description", toClose.Description);
            Assert.Equal(host.FileName.FullName, toClose.Path.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.True(toClose.Path.Exists, $"The reported path {toClose.Path.FullName} does not exist.");
        }

        /// <summary>
        /// Verifies that a process named with white space alone, or with nothing, carries its name over.
        /// </summary>
        /// <param name="imageName">The name the copy of PING runs under.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(" .exe")]
        [InlineData(".exe")]
        public async Task ProcessToClose_CarriesOverABlankNameAsync(string imageName)
        {
            // Arrange: a copy of PING in a folder of its own, found by a wildcard there
            using TempDirectory temp = new();
            string image = temp.GetPath(imageName);
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            temp.OpenForDeletion(image);
            RunningPing.CopyMessageResources(Path.Join(Environment.SystemDirectory, "PING.EXE"), image);
            using RunningPing ping = await RunningPing.StartAsync(image, temp.CreateSubdirectory("held").FullName).ConfigureAwait(true);
            using DisposableList<RunningProcessInfo>? running = RunningProcessInfo.Get([new(Path.Join(temp.FullName, "*"))]);
            Assert.NotNull(running);
            RunningProcessInfo found = Assert.Single(running);

            // Act
            ProcessToClose toClose = new(found);

            // Assert
            Assert.Equal(Path.GetFileNameWithoutExtension(imageName), toClose.Name);
        }
    }
}
