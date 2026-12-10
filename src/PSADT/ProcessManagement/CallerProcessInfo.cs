using System;
using System.Diagnostics;
using System.Linq;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.Interop;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Facts about the current process that cannot change while it runs, each worked out once when first asked for.
    /// </summary>
    /// <remarks>Each is worked out lazily rather than in a static constructor. A failure is kept and thrown again to every
    /// later caller of that fact alone.</remarks>
    internal static class CallerProcessInfo
    {
        /// <summary>
        /// Gets a value indicating whether the current process is running with ServiceUI anywhere as a parent process.
        /// </summary>
        internal static bool UsingServiceUI => UsingServiceUIValue.Value;

        /// <summary>
        /// Gets the architecture the current process runs as under WOW64, or <c language="csharp">IMAGE_FILE_MACHINE_UNKNOWN</c>
        /// if it is not running under WOW64.
        /// </summary>
        internal static Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE Wow64Machine => Wow64MachineValue.Value;

        /// <summary>
        /// The value behind <see cref="UsingServiceUI"/>.
        /// </summary>
        private static readonly Lazy<bool> UsingServiceUIValue = new(static () =>
        {
            return AccountUtilities.CallerIsLocalSystem && ProcessUtilities.GetParentProcesses().Any(static process =>
            {
                // Dispose of each parent once checked, releasing any handle it holds.
                using (process)
                {
                    if (process.HasExited)
                    {
                        return false;
                    }
                    try
                    {
                        return ProcessVersionInfo.GetVersionInfo((uint)process.Id).InternalName?.Equals("ServiceUI", StringComparison.OrdinalIgnoreCase) is true;
                    }
                    catch (NotSupportedException)
                    {
                        try
                        {
                            // Trimmed like ProcessVersionInfo's values, matching a padded name alike.
                            return FileVersionInfo.GetVersionInfo(process.GetFilePath().FullName).InternalName?.Trim().Equals("ServiceUI", StringComparison.OrdinalIgnoreCase) is true;
                        }
                        catch
                        {
                            return false;
                            throw;
                        }
                    }
                    catch
                    {
                        return false;
                        throw;
                    }
                }
            });
        });

        /// <summary>
        /// The value behind <see cref="Wow64Machine"/>.
        /// </summary>
        private static readonly Lazy<Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE> Wow64MachineValue = new(static () =>
        {
            using SafeProcessHandle currentProcess = NativeMethods.GetCurrentProcess();
            _ = NativeMethods.IsWow64Process2(currentProcess, out Windows.Win32.System.SystemInformation.IMAGE_FILE_MACHINE processMachine, out _);
            return processMachine;
        });
    }
}
