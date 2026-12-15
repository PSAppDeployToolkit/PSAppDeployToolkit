using System;
using System.Globalization;
using System.IO;
using System.Management.Automation.Runspaces;
using System.Reflection;
using PSADT.PowerShellTestFixture.Tests.TestHelpers;
using Xunit;

namespace PSADT.PowerShellTestFixture.Tests
{
    /// <summary>
    /// Tests that adopting the fixture's runspace on a thread gives back whatever that thread had.
    /// </summary>
    /// <remarks>
    /// The same reasoning as the database scope beside this. Everything else the fixture does announces its own
    /// failure; putting the thread back as it was found does not, and a thread left pointing at a runspace it no
    /// longer owns produces failures nowhere near the test that caused them - the fixture's own disposal already
    /// guards against a stale pointer for exactly that reason.
    /// </remarks>
    /// <param name="powerShell">The hosted engine, shared across the collection.</param>
    [Collection(PowerShellCollection.Name)]
    public sealed class PowerShellFixtureTests(PowerShellFixture powerShell)
    {
        /// <summary>
        /// Ensures the broker deployment contains dependencies not referenced by the fixture itself.
        /// </summary>
        /// <param name="fileName">The runtime dependency required by the client.</param>
        [Theory]
        [InlineData("PSADT.ClientServer.Server.dll")]
        [InlineData("PSADT.UserInterface.dll")]
        [InlineData("PSADT.UserInterface.Interfaces.dll")]
        [InlineData("PSADT.WindowsRuntime.dll")]
        [InlineData("Fluence.Wpf.dll")]
        [InlineData("Microsoft.Bcl.Cryptography.dll")]
        [InlineData("System.Formats.Asn1.dll")]
        public void ClientDeployment_ContainsBrokerRuntimeDependencies(string fileName)
        {
            string? fixtureDirectory = Path.GetDirectoryName(powerShell.ScriptModulePath);
            Assert.NotNull(fixtureDirectory);
            string clientDirectory = Path.GetFullPath(Path.Join(fixtureDirectory, "..", "net472"));
            Assert.True(File.Exists(Path.Join(clientDirectory, fileName)), $"Missing client runtime dependency: {fileName}");
        }

        /// <summary>
        /// Verifies that a module whose path holds straight and curly quotes is imported.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown if the fixture no longer imports through ImportModule.</exception>
        [Fact]
        public void ImportModule_TakesAPathHoldingQuotes()
        {
            // Arrange: a module of its own, in a folder whose name holds three kinds of single quote
            string name = "PSADTFixtureQuoted" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            string directory = Path.Join(Path.GetTempPath(), "PSADT'\u2018\u2019" + name);
            _ = Directory.CreateDirectory(directory);
            try
            {
                string module = Path.Join(directory, name + ".psm1");
                File.WriteAllText(module, "function Get-FixtureQuotedAnswer { 42 }");
                MethodInfo import = typeof(PowerShellFixture).GetMethod("ImportModule", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("The fixture no longer imports through ImportModule.");

                // Act
                _ = import.Invoke(powerShell, [module]);

                // Assert
                Assert.Equal(42, powerShell.InvokeInRunspace($"Get-FixtureQuotedAnswer; Remove-Module -Name '{name}'")[0].BaseObject);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        /// <summary>
        /// Verifies that leaving the scope gives the thread back the default runspace it had, having none.
        /// </summary>
        /// <remarks>
        /// The usual case: a test thread arrives with no default runspace, and has to leave with none. A scope
        /// that left the fixture's runspace behind would change which path the code under test takes in every
        /// test that ran afterwards on that thread, without failing anything itself.
        /// </remarks>
        [Fact]
        public void Enter_GivesTheThreadBackTheDefaultRunspaceItHad()
        {
            // Arrange
            Runspace? previous = Runspace.DefaultRunspace;

            // Act
            using (IDisposable scope = powerShell.Enter())
            {
                Assert.Same(powerShell.Runspace, Runspace.DefaultRunspace);
            }

            // Assert
            Assert.Same(previous, Runspace.DefaultRunspace);
        }

        /// <summary>
        /// Verifies that a thread which already had a default runspace gets that one back rather than nothing.
        /// </summary>
        /// <remarks>
        /// The other half, and the half an implementation that cleared rather than restored would get wrong.
        /// A second runspace is opened to stand in for one, because the fixture's own is what the scope replaces
        /// it with and the two have to be told apart.
        /// </remarks>
        [Fact]
        public void Enter_GivesBackARunspaceTheThreadAlreadyHad()
        {
            // Arrange
            // CreateDefault2 needs only the engine, unlike the default runspace's full set of snap-ins.
            using Runspace other = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
            other.Open();
            Runspace? previous = Runspace.DefaultRunspace;
            Runspace.DefaultRunspace = other;

            // Act and assert
            try
            {
                using (IDisposable scope = powerShell.Enter())
                {
                    Assert.Same(powerShell.Runspace, Runspace.DefaultRunspace);
                }

                // Assert
                Assert.Same(other, Runspace.DefaultRunspace);
            }
            finally
            {
                // Put the thread back as it was found, whatever the assertions made of it.
                Runspace.DefaultRunspace = previous;
            }
        }
    }
}
