using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Management.Automation;
using PSADT.PowerShellTestFixture;
using PSAppDeployToolkit.Attributes;
using PSAppDeployToolkit.Tests.TestHelpers;
using Xunit;

namespace PSAppDeployToolkit.Tests.Attributes
{
    /// <summary>
    /// Tests the attribute that resolves text for a file or directory parameter against PowerShell's location.
    /// </summary>
    /// <param name="powerShell">The hosted engine, shared across the collection.</param>
    [Collection(PowerShellCollection.Name)]
    public sealed class FileSystemInfoTransformationAttributeTests(PowerShellFixture powerShell)
    {
        /// <summary>
        /// Verifies that an object is handed back as it is.
        /// </summary>
        [Fact]
        public void Transform_LeavesAnObjectAsItIs()
        {
            // Arrange
            FileInfo file = new(typeof(FileSystemInfoTransformationAttributeTests).Assembly.Location);

            // Act & Assert
            Assert.Same(file, Transform(file));
        }

        /// <summary>
        /// Verifies that text needing nothing from PowerShell's location is handed back as it is.
        /// </summary>
        /// <param name="text">The text to transform.</param>
        [Theory]
        [InlineData(@"C:\dir\file.txt")]
        [InlineData(@"\\server\share\file.txt")]
        [InlineData("")]
        [InlineData(" ")]
        public void Transform_LeavesAFullOrBlankPathAsItIs(string text)
        {
            Assert.Same(text, Transform(text));
        }

        /// <summary>
        /// Verifies that nothing is handed back as nothing.
        /// </summary>
        [Fact]
        public void Transform_LeavesNullAsItIs()
        {
            Assert.Null(Transform(inputData: null));
        }

        /// <summary>
        /// Verifies that a relative path is taken from PowerShell's location, not the process's directory.
        /// </summary>
        [Fact]
        public void Transform_ResolvesARelativePathAgainstPowerShellsLocation()
        {
            // Arrange: PowerShell's location differs from the process's directory
            using TempDirectory location = new();
            Assert.NotEqual(location.FullName, Environment.CurrentDirectory, StringComparer.OrdinalIgnoreCase);

            // Act
            ReadOnlyCollection<PSObject> written = InvokeAt(location.FullName, "Get-TransformedPath -File 'name.txt'");

            // Assert
            Assert.Equal(location.GetPath("name.txt"), Assert.Single(written).BaseObject);
        }

        /// <summary>
        /// Verifies that each relative path in a list is resolved.
        /// </summary>
        [Fact]
        public void Transform_ResolvesEachPathInAList()
        {
            // Arrange
            using TempDirectory location = new();

            // Act
            ReadOnlyCollection<PSObject> written = InvokeAt(location.FullName, "Get-TransformedPath -Files 'first.txt', 'second.txt'");

            // Assert
            Assert.Equal([location.GetPath("first.txt"), location.GetPath("second.txt")], written.Select(static path => path.BaseObject));
        }

        /// <summary>
        /// Verifies that a path outside the file system is refused.
        /// </summary>
        [Fact]
        public void Transform_RefusesAPathOutsideTheFileSystem()
        {
            // Arrange
            using TempDirectory location = new();

            // Act
            ReadOnlyCollection<PSObject> written = InvokeAt(location.FullName, "try { Get-TransformedPath -File 'HKLM:\\SOFTWARE' } catch { $_.Exception.GetType().Name; $_.Exception.Message }");

            // Assert
            Assert.Equal("ParameterBindingArgumentTransformationException", written[0].BaseObject);
            Assert.Contains("The path 'HKLM:\\SOFTWARE' is not in the file system.", (string)written[1].BaseObject, StringComparison.Ordinal);
        }

        /// <summary>
        /// Runs a script against a function taking the attribute, from the given location.
        /// </summary>
        /// <param name="location">The location PowerShell runs the script from.</param>
        /// <param name="script">The script to run.</param>
        /// <returns>What the script wrote out.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "MA0136:Raw String contains an implicit end of line character", Justification = "The literal is PowerShell source, which parses either line ending, so the source file's choice cannot change what this does.")]
        private ReadOnlyCollection<PSObject> InvokeAt(string location, string script)
        {
            return powerShell.InvokeInRunspace($$"""
                function Get-TransformedPath
                {
                    param
                    (
                        [Parameter(Mandatory = $true, ParameterSetName = 'File')]
                        [PSAppDeployToolkit.Attributes.FileSystemInfoTransformation()]
                        [System.IO.FileInfo]$File,

                        [Parameter(Mandatory = $true, ParameterSetName = 'Files')]
                        [PSAppDeployToolkit.Attributes.FileSystemInfoTransformation()]
                        [System.IO.FileInfo[]]$Files
                    )
                    $PSBoundParameters[$PSCmdlet.ParameterSetName].FullName
                }
                Push-Location -LiteralPath '{{location.Replace("'", "''", StringComparison.Ordinal)}}'
                try
                {
                    {{script}}
                }
                finally
                {
                    Pop-Location
                }
                """);
        }

        /// <summary>
        /// Transforms the input without an engine, for input that never needs one.
        /// </summary>
        /// <param name="inputData">The input to transform.</param>
        /// <returns>What the attribute gave back.</returns>
        private static object? Transform(object? inputData)
        {
            return new FileSystemInfoTransformationAttribute().Transform(engineIntrinsics: null!, inputData);
        }
    }
}
