using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop.Utilities;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Runs code while the local machine hive reads from a scratch key beneath the current user's.
    /// </summary>
    /// <remarks>
    /// <c language="csharp">RegOverridePredefKey</c> maps the hive for the whole process and hides the real one until
    /// the mapping is removed. Its users therefore belong to <see cref="NativeExportHookCollection"/>, which runs alone,
    /// and run only the call under test inside it.
    /// </remarks>
    internal static class RedirectedLocalMachine
    {
        /// <summary>
        /// Runs a function with the local machine hive mapped onto a scratch key, then removes the key.
        /// </summary>
        /// <typeparam name="T">The function's result type.</typeparam>
        /// <param name="populate">Writes what the function should find, given the key standing in for the hive.</param>
        /// <param name="function">The function to run.</param>
        /// <returns>The function's result.</returns>
        internal static T Run<T>(Action<RegistryKey> populate, Func<T> function)
        {
            string subKeyName = $@"{ParentSubKeyName}\{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            try
            {
                using RegistryKey root = Registry.CurrentUser.CreateSubKey(subKeyName);
                populate(root);
                Override(root.Handle);
                try
                {
                    return function();
                }
                finally
                {
                    // A null key restores the real hive.
                    using SafeRegistryHandle none = new(IntPtr.Zero, ownsHandle: false);
                    Override(none);
                }
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(subKeyName, throwOnMissingSubKey: false);
            }
        }

        /// <summary>
        /// Maps the local machine hive onto a key, or restores it.
        /// </summary>
        /// <param name="replacement">The key to map the hive onto, or a null handle to restore it.</param>
        private static void Override(SafeRegistryHandle replacement)
        {
            [DllImport("advapi32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern WIN32_ERROR RegOverridePredefKey(HKEY hKey, SafeRegistryHandle hNewHKey);

            WIN32_ERROR result = RegOverridePredefKey(HKEY.HKEY_LOCAL_MACHINE, replacement);
            if (result is not WIN32_ERROR.NO_ERROR)
            {
                throw ExceptionUtilities.GetException(result);
            }
        }

        /// <summary>
        /// The one key every scratch key is created beneath.
        /// </summary>
        private const string ParentSubKeyName = @"SOFTWARE\PSAppDeployToolkit.Tests";
    }
}
