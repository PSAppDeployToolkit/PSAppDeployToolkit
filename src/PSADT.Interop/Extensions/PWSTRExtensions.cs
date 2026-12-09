using PSADT.Interop;
using Windows.Win32.Foundation;

/// <summary>
/// Provides extension methods for working with PWSTR values.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1110:Declare type inside namespace", Justification = "Polyfills aren't meant to be part of a namespace.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0047:Declare types in namespaces", Justification = "Polyfills aren't meant to be part of a namespace.")]
internal static class PWSTRExtensions
{
    /// <summary>
    /// Determines whether the underlying string pointer is null.
    /// </summary>
    /// <remarks>Use this method to validate whether a PWSTR points to a valid string before
    /// performing operations. This can help prevent null reference errors when working with
    /// unmanaged strings.</remarks>
    /// <param name="pwstr">The PWSTR instance to evaluate for a null pointer.</param>
    /// <returns><see langword="true"/> if the underlying pointer is null; otherwise, <see langword="false"/>.</returns>
    internal static bool IsNull(this PWSTR pwstr)
    {
        unsafe
        {
            return pwstr.Value is null;
        }
    }

    /// <summary>
    /// Converts a PWSTR value to a platform-specific pointer type.
    /// </summary>
    /// <remarks>It keeps the bits of an x86 pointer above 2 GB.</remarks>
    /// <param name="pwstr">The PWSTR value to convert to an IntPtr.</param>
    /// <returns>A nint (IntPtr) representing the pointer value of the specified PWSTR.</returns>
    internal static nint ToIntPtr(this PWSTR pwstr)
    {
        unsafe
        {
            return NativeMethods.ToAddress(pwstr.Value);
        }
    }
}
