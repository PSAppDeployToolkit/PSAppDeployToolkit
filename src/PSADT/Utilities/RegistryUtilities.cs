using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace PSADT.Utilities
{
    /// <summary>
    /// Registry utilities using CsWin32.
    /// </summary>
    public static class RegistryUtilities
    {
        /// <summary>
        /// Retrieves the last write time of the specified registry key.
        /// </summary>
        /// <remarks>This method opens the registry key specified by the fullKeyPath and queries its last
        /// write time. Ensure that the provided key path is valid and accessible.</remarks>
        /// <param name="fullKeyPath">The full path of the registry key whose last write time is to be retrieved. This parameter cannot be null or
        /// empty.</param>
        /// <returns>A DateTime representing the last write time of the specified registry key.</returns>
        public static DateTime GetRegistryKeyLastWriteTime(string fullKeyPath)
        {
            using SafeRegistryHandle hKey = OpenRegistryKey(fullKeyPath);
            return GetRegistryKeyLastWriteTime(hKey);
        }

        /// <summary>
        /// Retrieves the last write time of the specified registry key using a SafeRegistryHandle.
        /// </summary>
        /// <param name="handle">A SafeRegistryHandle representing the registry key.</param>
        /// <returns>A DateTime representing the last write time of the specified registry key.</returns>
        public static DateTime GetRegistryKeyLastWriteTime(SafeRegistryHandle handle)
        {
            _ = NativeMethods.RegQueryInfoKey(handle, lpClass: null, out _, out _, out _, out _, out _, out _, out _, out _, out FILETIME lastWriteTime);
            return lastWriteTime.ToDateTime();
        }

        /// <summary>
        /// Retrieves the names of the subkeys of the specified registry key.
        /// </summary>
        /// <remarks>Unlike .NET Framework's <see cref="RegistryKey.GetSubKeyNames()"/>, this keeps going when another process
        /// adds or removes a subkey while it runs. It reads names until the registry reports there are no more, the way .NET
        /// does. .NET Framework counts the subkeys first and throws when fewer remain to be read.</remarks>
        /// <param name="key">The registry key whose subkeys are to be listed.</param>
        /// <returns>A read-only list of the names of the key's subkeys.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="key"/> is <see langword="null"/>.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "We need this to be able to refer to it in the document comments.")]
        public static IReadOnlyList<string> GetSubKeyNames(RegistryKey key)
        {
            return new ReadOnlyCollection<string>([.. EnumerateSubKeyNames(key)]);
        }

        /// <summary>
        /// Retrieves the names of the values of the specified registry key.
        /// </summary>
        /// <remarks>Unlike .NET Framework's <see cref="RegistryKey.GetValueNames()"/>, this keeps going when another process
        /// adds or removes a value while it runs. It reads names until the registry reports there are no more, the way .NET
        /// does. .NET Framework counts the values first and throws when fewer remain to be read.</remarks>
        /// <param name="key">The registry key whose values are to be listed.</param>
        /// <returns>A read-only list of the names of the key's values. The default value, when set, has an empty name.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="key"/> is <see langword="null"/>.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "We need this to be able to refer to it in the document comments.")]
        public static IReadOnlyList<string> GetValueNames(RegistryKey key)
        {
            return new ReadOnlyCollection<string>([.. EnumerateValueNames(key)]);
        }

        /// <summary>
        /// Retrieves a read-only registry key corresponding to the specified registry path.
        /// </summary>
        /// <remarks>The returned registry key is opened in read-only mode. The method supports both full
        /// and abbreviated hive names. The caller is responsible for disposing the returned <see cref="RegistryKey"/>
        /// when it is no longer needed.</remarks>
        /// <param name="keyPath">The full registry key path, including the hive name (e.g., "HKEY_LOCAL_MACHINE\Software\MyApp"). Abbreviated
        /// hive names such as "HKLM" are also supported. Cannot be null or empty.</param>
        /// <param name="writable">Indicates whether the returned <see cref="RegistryKey"/> should be opened with write access.</param>
        /// <returns>A read-only <see cref="RegistryKey"/> object representing the specified registry key.</returns>
        /// <exception cref="FormatException">Thrown if <paramref name="keyPath"/> is null, empty, not in a valid format, specifies an unrecognized hive,
        /// or if the specified registry key does not exist.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the specified registry key does not exist.</exception>
        internal static RegistryKey GetRegistryKeyForPath(string keyPath, bool writable = false)
        {
            keyPath = keyPath.Replace(@"Microsoft.PowerShell.Core\Registry::", newValue: null, StringComparison.OrdinalIgnoreCase);
            int firstBackslashIndex = keyPath.IndexOf('\\', StringComparison.Ordinal);
            if (firstBackslashIndex == -1)
            {
                throw new FormatException("Invalid registry key format.");
            }
            string hiveName = keyPath[..firstBackslashIndex];
            RegistryKey baseKey = hiveName switch
            {
                "HKEY_LOCAL_MACHINE" or "HKLM" => Registry.LocalMachine,
                "HKEY_CURRENT_USER" or "HKCU" => Registry.CurrentUser,
                "HKEY_CLASSES_ROOT" or "HKCR" => Registry.ClassesRoot,
                "HKEY_USERS" or "HKU" => Registry.Users,
                "HKEY_CURRENT_CONFIG" or "HKCC" => Registry.CurrentConfig,
                _ => throw new FormatException($"Invalid registry hive: {hiveName}"),
            };
            return baseKey.OpenSubKey(keyPath[(firstBackslashIndex + 1)..], writable) ?? throw new InvalidOperationException("The specified registry key does not exist.");
        }

        /// <summary>
        /// Enumerates the names of the subkeys of the specified registry key, reading each one as it is needed.
        /// </summary>
        /// <remarks>Names are read by index until the registry reports there are no more. A subkey added or removed while
        /// this runs can be missed or seen twice, but the enumeration itself never fails because of it.</remarks>
        /// <param name="key">The registry key whose subkeys are to be enumerated.</param>
        /// <returns>The names of the key's subkeys.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="key"/> is <see langword="null"/>.</exception>
        internal static IEnumerable<string> EnumerateSubKeyNames(RegistryKey key)
        {
            // Internal implementation to read each name until there are no more.
            static IEnumerable<string> EnumerateSubKeyNamesImpl(SafeRegistryHandle hKey)
            {
                char[] name = new char[MaxKeyNameLength + 1];
                for (uint index = 0; GetSubKeyName(hKey, index, name) is string subKeyName; index++)
                {
                    yield return subKeyName;
                }
            }
            ArgumentNullException.ThrowIfNull(key);
            return EnumerateSubKeyNamesImpl(key.Handle);
        }

        /// <summary>
        /// Enumerates the names of the values of the specified registry key, reading each one as it is needed.
        /// </summary>
        /// <remarks>Names are read by index until the registry reports there are no more. A value added or removed while
        /// this runs can be missed or seen twice, but the enumeration itself never fails because of it.</remarks>
        /// <param name="key">The registry key whose values are to be enumerated.</param>
        /// <returns>The names of the key's values.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="key"/> is <see langword="null"/>.</exception>
        internal static IEnumerable<string> EnumerateValueNames(RegistryKey key)
        {
            // Internal implementation to read each name until there are no more.
            static IEnumerable<string> EnumerateValueNamesImpl(SafeRegistryHandle hKey)
            {
                char[] name = new char[MaxValueNameLength + 1];
                for (uint index = 0; GetValueName(hKey, index, name) is string valueName; index++)
                {
                    yield return valueName;
                }
            }
            ArgumentNullException.ThrowIfNull(key);
            return EnumerateValueNamesImpl(key.Handle);
        }

        /// <summary>
        /// Opens a registry key specified by its full path and returns a handle to the key.
        /// </summary>
        /// <remarks>The method validates the input path, determines the appropriate registry hive, and
        /// opens the specified subkey with read-only access. The caller is responsible for disposing of the returned
        /// <see cref="SafeRegistryHandle"/> to release the associated resources.</remarks>
        /// <param name="fullKeyPath">The full path of the registry key to open, including the hive name (e.g.,
        /// "HKEY_LOCAL_MACHINE\Software\Example").</param>
        /// <param name="openFlags">The access flags to use when opening the registry key. Defaults to <see cref="REG_SAM_FLAGS.KEY_READ"/>.</param>
        /// <returns>A <see cref="SafeRegistryHandle"/> representing the opened registry key.</returns>
        /// <exception cref="FormatException">Thrown if <paramref name="fullKeyPath"/> is null, empty, or not in a valid registry key format.</exception>
        private static SafeRegistryHandle OpenRegistryKey(string fullKeyPath, REG_SAM_FLAGS openFlags = REG_SAM_FLAGS.KEY_READ)
        {
            // Split hive and subkey so we know what root hive we're accessing.
            ArgumentException.ThrowIfNullOrWhiteSpace(fullKeyPath);
            string[] parts = fullKeyPath.Replace(@"Microsoft.PowerShell.Core\Registry::", newValue: null, StringComparison.OrdinalIgnoreCase).Split(['\\'], 2);
            if (parts.Length < 2)
            {
                throw new FormatException("Invalid registry key format.");
            }
            string hiveName = parts[0];
            string subKeyPath = parts[1];

            // Open the registry key and return it to the caller.
            using SafeRegistryHandle hKeyRoot = GetRegistryHiveHandle(hiveName);
            _ = NativeMethods.RegOpenKeyEx(hKeyRoot, subKeyPath, openFlags, out SafeRegistryHandle hKey);
            return hKey;
        }

        /// <summary>
        /// Retrieves a handle to the specified registry hive.
        /// </summary>
        /// <param name="hiveName">The name of the registry hive to retrieve. Supported values are <c language="text">"HKEY_LOCAL_MACHINE"</c>,
        /// <c language="text">"HKEY_CURRENT_USER"</c>, <c language="text">"HKEY_CLASSES_ROOT"</c>, <c language="text">"HKEY_USERS"</c>, and <c language="text">"HKEY_CURRENT_CONFIG"</c>.</param>
        /// <returns>A <see cref="SafeRegistryHandle"/> representing the handle to the specified
        /// registry hive.</returns>
        /// <exception cref="FormatException">Thrown if <paramref name="hiveName"/> is not one of the supported registry hive names.</exception>
        private static SafeRegistryHandle GetRegistryHiveHandle(string hiveName)
        {
            return hiveName switch
            {
                "HKEY_LOCAL_MACHINE" => new(HKEY.HKEY_LOCAL_MACHINE, ownsHandle: false),
                "HKEY_CURRENT_USER" => new(HKEY.HKEY_CURRENT_USER, ownsHandle: false),
                "HKEY_CLASSES_ROOT" => new(HKEY.HKEY_CLASSES_ROOT, ownsHandle: false),
                "HKEY_USERS" => new(HKEY.HKEY_USERS, ownsHandle: false),
                "HKEY_CURRENT_CONFIG" => new(HKEY.HKEY_CURRENT_CONFIG, ownsHandle: false),
                _ => throw new FormatException($"Invalid registry hive: {hiveName}"),
            };
        }

        /// <summary>
        /// Reads the name of the subkey at the specified index.
        /// </summary>
        /// <remarks>The end of the subkeys is reported by the native call as a failure, so it is caught here and
        /// returned as an absent name. Nothing else is: a key that could not be read has to stay distinguishable from a
        /// key that simply has no more subkeys.</remarks>
        /// <param name="hKey">A handle to the registry key to read.</param>
        /// <param name="index">The zero-based index of the subkey.</param>
        /// <param name="buffer">A buffer large enough for the longest key name.</param>
        /// <returns>The name of the subkey, or <see langword="null"/> if there are no more.</returns>
        private static string? GetSubKeyName(SafeRegistryHandle hKey, uint index, char[] buffer)
        {
            try
            {
                _ = NativeMethods.RegEnumKeyEx(hKey, index, buffer, out uint length, lpClass: null, out _, out _);
                return new string(buffer, 0, (int)length);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_NO_MORE_ITEMS)
            {
                return null;
            }
        }

        /// <summary>
        /// Reads the name of the value at the specified index.
        /// </summary>
        /// <remarks>The end of the values is reported by the native call as a failure, so it is caught here and
        /// returned as an absent name. Nothing else is: a key that could not be read has to stay distinguishable from a
        /// key that simply has no more values.</remarks>
        /// <param name="hKey">A handle to the registry key to read.</param>
        /// <param name="index">The zero-based index of the value.</param>
        /// <param name="buffer">A buffer large enough for the longest value name.</param>
        /// <returns>The name of the value, or <see langword="null"/> if there are no more.</returns>
        private static string? GetValueName(SafeRegistryHandle hKey, uint index, char[] buffer)
        {
            try
            {
                _ = NativeMethods.RegEnumValue(hKey, index, buffer, out uint length, out _, [], out _);
                return new string(buffer, 0, (int)length);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_NO_MORE_ITEMS)
            {
                return null;
            }
        }

        /// <summary>
        /// The longest name a registry key can have, in characters.
        /// </summary>
        private const int MaxKeyNameLength = 255;

        /// <summary>
        /// The longest name a registry value can have, in characters.
        /// </summary>
        private const int MaxValueNameLength = 16383;
    }
}
