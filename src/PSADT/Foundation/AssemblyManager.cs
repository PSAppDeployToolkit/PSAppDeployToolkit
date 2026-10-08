using System.IO;
using PSADT.ProcessManagement;
using Windows.Win32;

namespace PSADT.Foundation
{
    /// <summary>
    /// Provides utility methods and fields for managing assembly-related file system operations, including permission
    /// remediation and assembly path discovery.
    /// </summary>
    /// <remarks>This class is intended for internal use to facilitate file system permission checks and
    /// access to assembly locations required by the application. It is not intended to be used directly by external
    /// consumers.</remarks>
    internal static class AssemblyManager
    {
        /// <summary>
        /// Gets the file path of the process that initiated the current execution context.
        /// </summary>
        internal static readonly FileInfo CallingProcessPath = ProcessUtilities.GetProcessImageName(PInvoke.GetCurrentProcessId());
    }
}
