using System.Collections.Immutable;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using PSADT.CodeAnalysis.Tests.TestHelpers;
using Xunit;

namespace PSADT.CodeAnalysis.Tests
{
    /// <summary>
    /// Tests the analyzer that reports wide constants in <c language="csharp">or</c> patterns on native-sized
    /// integers. Every test compiles a snippet in memory and runs the analyzer over it.
    /// </summary>
    /// <remarks>
    /// Roslyn 5.12 compiled <c language="csharp">value is 0 or -1</c> on an <c language="csharp">nint</c> without
    /// widening the -1, and the .NET Framework build of a handle guard then let INVALID_HANDLE_VALUE through. The
    /// same shape on an <c language="csharp">nuint</c> goes wrong on .NET instead.
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "RCS1046:Add suffix 'Async' to asynchronous method name", Justification = "Test names describe the scenario under test; the async suffix would obscure them.")]
    public sealed class NativeIntegerOrPatternAnalyzerTests
    {
        /// <summary>
        /// Verifies that the analyzer advertises one rule under the repository's ID, as a warning that is on by
        /// default, so the build treats it as an error.
        /// </summary>
        [Fact]
        public void SupportedDiagnostics_DeclaresASingleEnabledWarning()
        {
            // Act
            DiagnosticDescriptor descriptor = Assert.Single(new NativeIntegerOrPatternAnalyzer().SupportedDiagnostics);

            // Assert
            Assert.Equal("PSADT0001", descriptor.Id);
            Assert.Equal(DiagnosticSeverity.Warning, descriptor.DefaultSeverity);
            Assert.True(descriptor.IsEnabledByDefault);
        }

        /// <summary>
        /// Verifies that each shape the compiler got wrong is reported, on the constant it widened badly.
        /// </summary>
        /// <param name="parameterType">The type of the value being matched.</param>
        /// <param name="expression">The pattern-matching expression.</param>
        /// <param name="constant">The constant the diagnostic is expected on.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("nint", "v is 0 or -1", "-1")]
        [InlineData("nint", "v is -1 or 0", "-1")]
        [InlineData("nint", "v is 5 or -1", "-1")]
        [InlineData("nint", "v is not (0 or -1)", "-1")]
        [InlineData("nint", "v is (0 or -1) and not 5", "-1")]
        [InlineData("nint", "v is 0 or (-1 and not 5)", "-1")]
        [InlineData("nint?", "v is 0 or -1", "-1")]
        [InlineData("Holder", "v is { Value: 0 or -1 }", "-1")]
        [InlineData("object", "v is (nint)0 or (nint)(-1)", "(nint)(-1)")]
        [InlineData("nuint", "v is 0 or 0xFFFFFFFF", "0xFFFFFFFF")]
        [InlineData("nuint", "v is 0 or 0x80000000", "0x80000000")]
        [InlineData("Holder", "v is { UValue: 0 or 0xFFFFFFFF }", "0xFFFFFFFF")]
        public async Task AnalyzeBinaryPattern_ReportsAWideConstantInAnOrPattern(string parameterType, string expression, string constant)
        {
            // Act
            string[] located = await AnalyzerHarness.AnalyzeLocatedTextAsync(Wrap(parameterType, expression)).ConfigureAwait(true);

            // Assert
            Assert.Equal([constant], located);
        }

        /// <summary>
        /// Verifies that a switch expression arm is reported too. Roslyn 5.12 happens to compile this shape
        /// correctly, but the rule doesn't rely on which shapes one compiler version gets right.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task AnalyzeBinaryPattern_ReportsASwitchExpressionArm()
        {
            // Act
            string[] located = await AnalyzerHarness.AnalyzeLocatedTextAsync(Wrap("nint", "v switch { 0 or -1 => true, _ => false }")).ConfigureAwait(true);

            // Assert
            Assert.Equal(["-1"], located);
        }

        /// <summary>
        /// Verifies that every wide constant in a chain is reported once, including the ones a nested
        /// <c language="csharp">or</c> owns.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task AnalyzeBinaryPattern_ReportsEachConstantInAChainOnce()
        {
            // Act
            string[] located = await AnalyzerHarness.AnalyzeLocatedTextAsync(Wrap("nint", "v is -1 or 0 or -2 or not (-3 or 4)")).ConfigureAwait(true);

            // Assert
            Assert.Equal(["-1", "-2", "-3"], located);
        }

        /// <summary>
        /// Verifies that the message names the constant and the type, so the report says what to rewrite.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task AnalyzeBinaryPattern_NamesTheConstantAndTheType()
        {
            // Act
            ImmutableArray<Diagnostic> diagnostics = await AnalyzerHarness.AnalyzeAsync(Wrap("nint?", "v is 0 or -1")).ConfigureAwait(true);

            // Assert
            Diagnostic diagnostic = Assert.Single(diagnostics);
            Assert.Equal("PSADT0001", diagnostic.Id);
            Assert.Equal("The constant '-1' in this 'or' pattern on 'nint' may be compiled without widening, so compare with '==' instead", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Verifies that shapes the compiler widens correctly, and constants it can't widen wrongly, are left
        /// alone. The last case is the rewrite the message recommends.
        /// </summary>
        /// <param name="parameterType">The type of the value being matched.</param>
        /// <param name="expression">The expression to analyze.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData("nint", "v is -1")]
        [InlineData("nint", "v is not -1")]
        [InlineData("nint", "v is not 0 and not -1")]
        [InlineData("nint", "v is 0 or 1")]
        [InlineData("nint", "v is 0 or 2147483647")]
        [InlineData("nint", "v is < -5 or > 5")]
        [InlineData("nuint", "v is 0 or 0x7FFFFFFF")]
        [InlineData("int", "v is 0 or -1")]
        [InlineData("long", "v is 0 or -1")]
        [InlineData("uint", "v is 0 or 0xFFFFFFFF")]
        [InlineData("nint", "v == 0 || v == -1")]
        public async Task AnalyzeBinaryPattern_LeavesSafeShapesAlone(string parameterType, string expression)
        {
            // Act
            ImmutableArray<Diagnostic> diagnostics = await AnalyzerHarness.AnalyzeAsync(Wrap(parameterType, expression)).ConfigureAwait(true);

            // Assert
            Assert.Empty(diagnostics);
        }

        /// <summary>
        /// Wraps an expression in a method taking a value of the given type, beside a struct with native-sized
        /// integer fields for property patterns to match.
        /// </summary>
        /// <param name="parameterType">The type of the method's parameter, named <c language="csharp">v</c>.</param>
        /// <param name="expression">The expression the method returns.</param>
        /// <returns>The source of a compilation unit.</returns>
        private static string Wrap(string parameterType, string expression)
        {
            return $$"""
                public struct Holder
                {
                    public nint Value;
                    public nuint UValue;
                }

                public static class Snippet
                {
                    public static bool Match({{parameterType}} v) => {{expression}};
                }
                """;
        }
    }
}
