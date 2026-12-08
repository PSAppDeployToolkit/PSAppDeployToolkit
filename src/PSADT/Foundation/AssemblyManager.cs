using System.IO;
using PSADT.ProcessManagement;
using Windows.Win32;

namespace PSADT.Foundation
{
    /// <summary>
    /// Provides the path of the process the toolkit is running in.
    /// </summary>
    /// <remarks>This class is intended for internal use. It is not intended to be used directly by external
    /// consumers.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
    internal static class AssemblyManager
    {
        /// <summary>
        /// Gets the file path of the process that initiated the current execution context.
        /// </summary>
        internal static readonly FileInfo CallingProcessPath = ProcessUtilities.GetProcessImageName(PInvoke.GetCurrentProcessId());
    }
}
