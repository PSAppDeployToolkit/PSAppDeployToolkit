using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace PSADT.CodeAnalysis
{
    /// <summary>
    /// Reports a constant outside 0 to <see cref="int.MaxValue"/> in an <c language="csharp">or</c> pattern on a native-sized integer.
    /// </summary>
    /// <remarks>
    /// Roslyn 5.12 compiles such a constant without widening it to native size. .NET Framework then matches an
    /// <c language="csharp">nint</c> against the constant zero-extended, and .NET matches an <c language="csharp">nuint</c>
    /// against it sign-extended, so the pattern misses the value it names and matches another. Equality comparisons
    /// are compiled correctly.
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class NativeIntegerOrPatternAnalyzer : DiagnosticAnalyzer
    {
        /// <summary>
        /// The ID of the diagnostic this analyzer reports.
        /// </summary>
        internal const string DiagnosticId = "PSADT0001";

        /// <summary>
        /// The descriptor for the diagnostic this analyzer reports.
        /// </summary>
        private static readonly DiagnosticDescriptor Rule = new(
            DiagnosticId,
            title: "Avoid wide constants in 'or' patterns on native-sized integers",
            messageFormat: "The constant '{0}' in this 'or' pattern on '{1}' may be compiled without widening, so compare with '==' instead",
            category: "Reliability",
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Roslyn 5.12 compiles a constant outside 0 to int.MaxValue in an 'or' pattern on nint or nuint without widening it, so the pattern matches the wrong value on .NET Framework or on .NET.");

        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        /// <inheritdoc />
        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterOperationAction(AnalyzeBinaryPattern, OperationKind.BinaryPattern);
        }

        /// <summary>
        /// Checks both sides of an <c language="csharp">or</c> pattern.
        /// </summary>
        /// <param name="context">The context for the binary pattern being analyzed.</param>
        private static void AnalyzeBinaryPattern(OperationAnalysisContext context)
        {
            if (context.Operation is not IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.Or } pattern)
            {
                return;
            }
            ReportWideConstants(context, pattern.LeftPattern);
            ReportWideConstants(context, pattern.RightPattern);
        }

        /// <summary>
        /// Reports each wide constant under one side of an <c language="csharp">or</c> pattern.
        /// </summary>
        /// <remarks>
        /// A nested <c language="csharp">or</c> is analyzed on its own, so it isn't descended into here.
        /// </remarks>
        /// <param name="context">The context for the enclosing <c language="csharp">or</c> pattern.</param>
        /// <param name="pattern">The side of the pattern to check.</param>
        private static void ReportWideConstants(OperationAnalysisContext context, IPatternOperation pattern)
        {
            if (pattern is IConstantPatternOperation constant && GetNativeIntegerType(constant.NarrowedType) is ITypeSymbol nativeType && IsWide(constant.Value.ConstantValue))
            {
                context.ReportDiagnostic(Diagnostic.Create(Rule, constant.Syntax.GetLocation(), constant.Syntax.ToString(), nativeType.ToDisplayString()));
            }
            else if (pattern is INegatedPatternOperation negated)
            {
                ReportWideConstants(context, negated.Pattern);
            }
            else if (pattern is IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.And } conjunction)
            {
                ReportWideConstants(context, conjunction.LeftPattern);
                ReportWideConstants(context, conjunction.RightPattern);
            }
        }

        /// <summary>
        /// Gets the native-sized integer type a pattern narrows to, looking through a nullable.
        /// </summary>
        /// <param name="type">The type the pattern narrows to.</param>
        /// <returns>The native-sized integer type, or <see langword="null"/> when the type is not one.</returns>
        private static ITypeSymbol? GetNativeIntegerType(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = nullable.TypeArguments[0];
            }
            return type.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr ? type : null;
        }

        /// <summary>
        /// Determines whether a constant lies outside 0 to <see cref="int.MaxValue"/>, where widening it with zeros
        /// and with its sign give different values.
        /// </summary>
        /// <param name="constantValue">The constant value of the pattern.</param>
        /// <returns><see langword="true"/> when the constant is outside that range; otherwise, <see langword="false"/>.</returns>
        private static bool IsWide(Optional<object?> constantValue)
        {
            return constantValue.HasValue && constantValue.Value switch
            {
                int signed => signed < 0,
                uint unsigned => unsigned > int.MaxValue,
                long signed => signed is < 0 or > int.MaxValue,
                ulong unsigned => unsigned > int.MaxValue,
                _ => false,
            };
        }
    }
}
