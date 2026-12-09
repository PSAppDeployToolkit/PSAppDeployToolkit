using System;
using PSADT.Foundation;
using PSADT.Tests.TestHelpers;
using Xunit;

namespace PSADT.Tests.Foundation
{
    /// <summary>
    /// Tests the record of which executable is hosting this library.
    /// </summary>
    /// <remarks>
    /// This is read once, by a field initialiser, from the image of the current process. The module reports it as the
    /// PowerShell host's path, and the classic help console takes its icon from it.
    /// </remarks>
    public sealed class AssemblyManagerTests
    {
        /// <summary>
        /// Verifies that the path recorded is the executable hosting the tests, and that it exists.
        /// </summary>
        [Fact]
        public void CallingProcessPath_IsTheHostingExecutable()
        {
            // Arrange
            string expected = TestEnvironment.TestHostExecutable.FullName;

            // Assert
            Assert.Equal(expected, AssemblyManager.CallingProcessPath.FullName, StringComparer.OrdinalIgnoreCase);
            Assert.True(AssemblyManager.CallingProcessPath.Exists, $"The recorded path {AssemblyManager.CallingProcessPath.FullName} does not exist.");
        }
    }
}
