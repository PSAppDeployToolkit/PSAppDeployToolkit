using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace PSADT.CodeAnalysis.Tests.TestHelpers
{
    /// <summary>
    /// Compiles a snippet in memory and runs <see cref="NativeIntegerOrPatternAnalyzer"/> over it.
    /// </summary>
    internal static class AnalyzerHarness
    {
        /// <summary>
        /// The ID Roslyn reports in place of an analyzer that threw. Left unchecked, a faulting analyzer
        /// would look the same as one that found nothing.
        /// </summary>
        private const string AnalyzerFailureDiagnosticId = "AD0001";

        /// <summary>
        /// The assemblies every snippet compiles against.
        /// </summary>
        private static readonly ImmutableArray<MetadataReference> References =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
#if !NETFRAMEWORK
            MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("System.Runtime").Location),
#endif
        ];

        /// <summary>
        /// Runs the analyzer over a snippet, which must compile without errors.
        /// </summary>
        /// <param name="source">The C# source to compile.</param>
        /// <returns>Every diagnostic the analyzer reported, in source order.</returns>
        internal static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source)
        {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            CSharpCompilation compilation = CSharpCompilation.Create("AnalyzerTests", [CSharpSyntaxTree.ParseText(source, cancellationToken: cancellationToken)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.Empty(compilation.GetDiagnostics(cancellationToken).Where(static diagnostic => diagnostic.Severity is DiagnosticSeverity.Error));
            CompilationWithAnalyzers compilationWithAnalyzers = compilation.WithAnalyzers([new NativeIntegerOrPatternAnalyzer()], new CompilationWithAnalyzersOptions(new AnalyzerOptions([]), onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: false));
            ImmutableArray<Diagnostic> diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
            Assert.Empty(diagnostics.Where(static diagnostic => diagnostic.Id.Equals(AnalyzerFailureDiagnosticId, StringComparison.Ordinal)));
            return [.. diagnostics.OrderBy(static diagnostic => diagnostic.Location.SourceSpan.Start)];
        }

        /// <summary>
        /// Runs the analyzer over a snippet and gets the source text each diagnostic is reported on.
        /// </summary>
        /// <param name="source">The C# source to compile.</param>
        /// <returns>The text under each diagnostic's location, in source order.</returns>
        internal static async Task<string[]> AnalyzeLocatedTextAsync(string source)
        {
            ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(source).ConfigureAwait(false);
            return [.. diagnostics.Select(diagnostic => source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length))];
        }
    }
}
