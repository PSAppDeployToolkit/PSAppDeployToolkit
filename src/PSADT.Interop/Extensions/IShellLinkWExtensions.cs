using System;
using PSADT.Interop.Utilities;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

/// <summary>
/// Provides extension methods for the IShellLinkW interface to enhance shell link functionality.
/// </summary>
/// <remarks>This class contains static methods that extend the capabilities of the IShellLinkW interface,
/// particularly for use in unmanaged code contexts. It is important to ensure that any spans used are properly
/// allocated to prevent buffer overflows.</remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1110:Declare type inside namespace", Justification = "Polyfills aren't meant to be part of a namespace.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0047:Declare types in namespaces", Justification = "Polyfills aren't meant to be part of a namespace.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
internal static class IShellLinkWExtensions
{
    /// <summary>
    /// Retrieves the path associated with the specified shell link and stores it in the provided character span.
    /// </summary>
    /// <remarks>This extension method simplifies obtaining the path from an IShellLinkW instance by
    /// allowing direct use of a character span, eliminating the need to manually manage pointers.</remarks>
    /// <param name="this">The instance of the IShellLinkW interface from which to retrieve the path.</param>
    /// <param name="pszFile">A span of characters that receives the path of the shell link. The span must be large enough to hold the
    /// resulting path.</param>
    /// <param name="fFlags">Flags that determine how the path is retrieved. These may modify the behavior of the retrieval process.</param>
    /// <returns><see cref="HRESULT.S_OK"/> when a path was retrieved, or <see cref="HRESULT.S_FALSE"/> when the link has none and <paramref name="pszFile"/> is left empty.</returns>
    internal static HRESULT GetPath(this IShellLinkW @this, Span<char> pszFile, uint fFlags)
    {
        unsafe
        {
            fixed (char* pszFileLocal = pszFile)
            {
                HRESULT res = @this.GetPath(pszFileLocal, pszFile.Length, pfd: null, fFlags);
                return res.Failed ? throw ExceptionUtilities.GetException(res) : res;
            }
        }
    }
}
