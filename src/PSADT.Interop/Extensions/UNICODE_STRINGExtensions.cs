using System;
using Windows.Win32.Foundation;

/// <summary>
/// Provides extension methods for working with the UNICODE_STRING structure.
/// </summary>
/// <remarks>This class contains methods intended to facilitate interoperability between managed code and
/// native code that uses the UNICODE_STRING structure. These methods help convert and manipulate UNICODE_STRING
/// instances in a manner suitable for .NET applications.</remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1110:Declare type inside namespace", Justification = "Polyfills aren't meant to be part of a namespace.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0047:Declare types in namespaces", Justification = "Polyfills aren't meant to be part of a namespace.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
internal static class UNICODE_STRINGExtensions
{
    /// <summary>
    /// Converts the specified UNICODE_STRING structure to a managed string.
    /// </summary>
    /// <remarks>White space at either end and trailing nulls are trimmed.</remarks>
    /// <param name="unicodeString">The UNICODE_STRING structure to convert to a managed string.</param>
    /// <returns>A managed string representation of the specified UNICODE_STRING.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the structure's buffer is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the structure's length is zero.</exception>
    /// <exception cref="FormatException">Thrown if the structure holds only white space or nulls.</exception>
    internal static string ToManagedString(this UNICODE_STRING unicodeString)
    {
        return unicodeString.Buffer.ToIntPtr().ToStringUni(unicodeString.Length / sizeof(char));
    }

    /// <summary>
    /// Converts the specified UNICODE_STRING structure to a managed string exactly as Windows gave it.
    /// </summary>
    /// <remarks>Nothing is trimmed, and white space alone or no characters at all are kept.</remarks>
    /// <param name="unicodeString">The UNICODE_STRING structure to convert to a managed string.</param>
    /// <returns>Every character the structure's length counts, or an empty string for none.</returns>
    internal static unsafe string ToExactString(this UNICODE_STRING unicodeString)
    {
        return new ReadOnlySpan<char>(unicodeString.Buffer.Value, unicodeString.Length / sizeof(char)).ToString();
    }
}
