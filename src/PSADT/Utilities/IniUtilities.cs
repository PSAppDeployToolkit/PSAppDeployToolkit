using System;
using System.Buffers;
using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PSADT.Interop;
using PSADT.Interop.Utilities;
using Windows.Win32;

namespace PSADT.Utilities
{
    /// <summary>
    /// Utility methods for interacting with INI files.
    /// </summary>
    public static class IniUtilities
    {
        /// <summary>
        /// Retrieves the value associated with the specified key from a given section in an INI configuration file.
        /// </summary>
        /// <remarks>This method uses the Windows API function GetPrivateProfileString to read values from
        /// INI files. The method does not throw an exception if the file, the section or the key is not found; instead, it
        /// returns null. A value from 4,095 to 32,767 characters is raised as too long for its buffer. Windows cuts a longer one by
        /// a multiple of 32,768 characters and sets no error. That is measured rather than documented.</remarks>
        /// <param name="filepath">The path to the INI configuration file to read from. Must be a valid file path.</param>
        /// <param name="section">The name of the section within the INI file that contains the key. Cannot be null or empty.</param>
        /// <param name="key">The name of the key whose value is to be retrieved. Cannot be null or empty.</param>
        /// <returns>The value associated with the key, trimmed, or null if the file, the section or the key does not
        /// exist.</returns>
        /// <exception cref="DriveNotFoundException">Thrown if <paramref name="filepath"/> isn't a fully qualified path.</exception>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="key"/> is empty or white space.</exception>
        public static string? GetSectionKeyValue(string filepath, string section, string key)
        {
            // Windows would hand back the section's key names for a null key.
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            Span<char> buffer = stackalloc char[4096];
            uint len;
            try
            {
                len = NativeMethods.GetPrivateProfileString(section, key, lpDefault: null, buffer, filepath);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            return buffer[..(int)len].Trim().ToString();
        }

        /// <summary>
        /// Writes a key-value pair to a specified section in an INI file at the given file path.
        /// </summary>
        /// <remarks>This method uses the Windows API to update INI files. Ensure that the application has
        /// the necessary permissions to modify the file. Deleting a section or key is performed by passing null for the
        /// corresponding parameter.</remarks>
        /// <param name="filepath">The path to the INI file to be modified. The file must exist and be writable.</param>
        /// <param name="section">The name of the section within the INI file where the key-value pair will be written. If the section does
        /// not exist, it will be created.</param>
        /// <param name="key">The name of the key to write within the specified section. If null, the entire section is deleted.</param>
        /// <param name="value">The value to assign to the specified key. If null, the key is removed from the section.</param>
        /// <exception cref="ArgumentException">Thrown if the section holds a NUL, a line break or a closing bracket, the key holds a NUL, a line break or an
        /// equals sign or starts with a bracket or semicolon, or the value holds a NUL or a line break.</exception>
        /// <exception cref="DriveNotFoundException">Thrown if <paramref name="filepath"/> isn't a fully qualified path.</exception>
        public static void WriteSectionKeyValue(string filepath, string section, string? key, string? value)
        {
            ThrowIfNotWritableSection(section);
            ThrowIfNotWritable(key, isKey: true, nameof(key)); ThrowIfNotWritable(value, isKey: false, nameof(value));
            _ = NativeMethods.WritePrivateProfileString(section, key, value, filepath);
        }

        /// <summary>
        /// Writes a key-value pair to a specified section in an INI file at the given file path.
        /// </summary>
        /// <remarks>This method uses the Windows API to update INI files. Ensure that the application has
        /// the necessary permissions to modify the file. Deleting a section or key is performed by passing null for the
        /// corresponding parameter.</remarks>
        /// <param name="filepath">The path to the INI file to be modified. The file must exist and be writable.</param>
        /// <param name="section">The name of the section within the INI file where the key-value pair will be written. If the section does
        /// not exist, it will be created.</param>
        /// <param name="key">The name of the key to write within the specified section. If null, the entire section is deleted.</param>
        /// <param name="value">The value to assign to the specified key. If null, the key is removed from the section.</param>
        /// <exception cref="ArgumentException">Thrown if the section is blank or holds a NUL, a line break or a closing bracket, the key holds a NUL, a line
        /// break or an equals sign or starts with a bracket or semicolon, or the value holds a NUL or a line break.</exception>
        /// <exception cref="DriveNotFoundException">Thrown if <paramref name="filepath"/> isn't a fully qualified path.</exception>
        public static void WriteSectionKeyUnverifiedValue(string filepath, string section, string? key, string? value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(section);
            ThrowIfNotWritableSection(section);
            ThrowIfNotWritable(key, isKey: true, nameof(key)); ThrowIfNotWritable(value, isKey: false, nameof(value));
            if (!PInvoke.WritePrivateProfileString(section, key, value, filepath.ThrowIfPathIsNotFullyQualified().ThrowIfFileDirectoryDoesNotExist()))
            {
                throw ExceptionUtilities.GetExceptionForLastWin32Error();
            }
        }

        /// <summary>
        /// Gets all key/value pairs in a section of an INI file.
        /// </summary>
        /// <param name="filepath">Path to the INI file</param>
        /// <param name="section">The section name</param>
        /// <returns>The section's key/value pairs in file order. Keys match without regard to case, and a key given twice keeps
        /// its first value, as Windows reads them.</returns>
        /// <exception cref="ArgumentException">Thrown if the section name is null, empty or white space.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if the INI file holds no such section, including when it holds none.</exception>
        /// <exception cref="FileNotFoundException">Thrown if the INI file does not exist.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the caller may not read the INI file.</exception>
        /// <exception cref="IOException">Thrown if the INI file cannot be read, as when another handle holds it open without sharing.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if Windows fails the read for any other reason.</exception>
        /// <exception cref="DriveNotFoundException">Thrown if <paramref name="filepath"/> isn't a fully qualified path.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Critical Code Smell", "S2302:\"nameof\" should be used", Justification = "This is a false positive.")]
        public static OrderedDictionary GetSection(string filepath, string section)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(section);
            ReadOnlyCollection<string> sections = GetSectionNames(filepath);
            if (!sections.Contains(section, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentOutOfRangeException(nameof(section), section, sections.Count is 0
                    ? $"Section [{section}] was not found in the INI file, which holds no sections."
                    : $"Section [{section}] was not found in the INI file. Sections found: {string.Join(", ", sections)}");
            }

            // Rent the buffer, too large to allocate for every read.
            const int bufferLength = 65536;
            char[] buffer = ArrayPool<char>.Shared.Rent(bufferLength);
            string entries;
            try
            {
                entries = buffer.AsSpan(0, (int)NativeMethods.GetPrivateProfileSection(section, buffer.AsSpan(0, bufferLength), filepath)).ToString();
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer);
            }

            OrderedDictionary dictionary = new(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in entries.Split(['\0'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.IsNullOrWhiteSpace(entry))
                {
                    continue;
                }

                int separatorIndex = entry.IndexOf('=', StringComparison.Ordinal);
                if (separatorIndex <= 0)
                {
                    continue;
                }

                // Windows reads the first of a duplicated key.
                string key = entry[..separatorIndex];
                if (!dictionary.Contains(key))
                {
                    dictionary.Add(key, entry[(separatorIndex + 1)..]);
                }
            }
            return dictionary;
        }

        /// <summary>
        /// Gets all section names from an INI file.
        /// </summary>
        /// <param name="filepath">Path to the INI file</param>
        /// <returns>The section names, which are none for a file holding no sections.</returns>
        private static ReadOnlyCollection<string> GetSectionNames(string filepath)
        {
            // Rent the buffer, too large to allocate for every read.
            const int bufferLength = 65536;
            char[] buffer = ArrayPool<char>.Shared.Rent(bufferLength);
            string names;
            try
            {
                names = buffer.AsSpan(0, (int)NativeMethods.GetPrivateProfileSectionNames(buffer.AsSpan(0, bufferLength), filepath)).ToString();
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer);
            }
            return new(names.Split(['\0'], StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// Writes multiple key/value pairs to a section in an INI file.
        /// </summary>
        /// <param name="filepath">Path to the INI file</param>
        /// <param name="section">The section name</param>
        /// <param name="content">INI content to write. Numbers and other values are written in the invariant culture.</param>
        /// <exception cref="ArgumentException">Thrown if the section holds a NUL, a line break or a closing bracket, or the content contains invalid
        /// keys or values.</exception>
        /// <exception cref="DriveNotFoundException">Thrown if <paramref name="filepath"/> isn't a fully qualified path.</exception>
        public static void WriteSection(string filepath, string section, IDictionary? content)
        {
            ThrowIfNotWritableSection(section);
            if (content is null)
            {
                _ = NativeMethods.WritePrivateProfileSection(section, lpString: null, filepath);
                return;
            }
            StringBuilder entries = new();
            if (content.Count > 0)
            {
                foreach ((string key, string value) in GetWritableEntries(content))
                {
                    _ = entries.Append(key);
                    _ = entries.Append('=');
                    _ = entries.Append(value);
                    _ = entries.Append('\0');
                }
            }
            else
            {
                _ = entries.Append('\0');
            }
            _ = entries.Append('\0');
            _ = NativeMethods.WritePrivateProfileSection(section, entries.ToString(), filepath);
        }

        /// <summary>
        /// Writes key/value pairs into a section of an INI file, leaving the section's other lines as they are.
        /// </summary>
        /// <remarks>Windows updates the first entry of a key the section holds, keeping its spelling. A new key goes at the
        /// section's end, and every entry is checked before any is written.</remarks>
        /// <param name="filepath">Path to the INI file</param>
        /// <param name="section">The section name</param>
        /// <param name="content">INI content to write. Numbers and other values are written in the invariant culture.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="content"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if the section holds a NUL, a line break or a closing bracket, or the content contains invalid
        /// keys or values.</exception>
        /// <exception cref="DriveNotFoundException">Thrown if <paramref name="filepath"/> isn't a fully qualified path.</exception>
        public static void WriteSectionKeyValues(string filepath, string section, IDictionary content)
        {
            ThrowIfNotWritableSection(section);
            ArgumentNullException.ThrowIfNull(content);
            (string Key, string Value)[] entries = GetWritableEntries(content);
            string path = filepath.ThrowIfPathIsNotFullyQualified().ThrowIfFileDirectoryDoesNotExist();
            foreach ((string key, string value) in entries)
            {
                // The NativeMethods wrapper refuses the empty value a null entry writes.
                if (!PInvoke.WritePrivateProfileString(section, key, value, path))
                {
                    throw ExceptionUtilities.GetExceptionForLastWin32Error();
                }
            }
        }

        /// <summary>
        /// Checks the key/value pairs given for a section and renders each as the file will hold it.
        /// </summary>
        /// <param name="content">The key/value pairs to check.</param>
        /// <returns>Each key and value as text, in the order given.</returns>
        /// <exception cref="ArgumentException">Thrown if a key or value is of a type or holds a character an INI file can't keep, or a key is
        /// blank.</exception>
        private static (string Key, string Value)[] GetWritableEntries(IDictionary content)
        {
            (string Key, string Value)[] writable = new (string Key, string Value)[content.Count];
            int index = 0;
            foreach (DictionaryEntry entry in content)
            {
                if (entry.Key is not (string or ValueType))
                {
                    throw new ArgumentException($"Invalid key type: [{entry.Key?.GetType()?.FullName}]. Keys must be of type string, numeric, or boolean.", nameof(content));
                }
                if (Convert.ToString(entry.Key, CultureInfo.InvariantCulture)?.Trim() is not string key || string.IsNullOrWhiteSpace(key))
                {
                    throw new ArgumentException($"Invalid key in content: Key cannot be null, empty, or whitespace. Original key type: [{entry.Key?.GetType()?.FullName}]", nameof(content));
                }
                if (entry.Value is not (string or ValueType or null))
                {
                    throw new ArgumentException($"Invalid value type: [{entry.Value.GetType().FullName}] for key '{entry.Key}'. Values must be null, string, numeric, or boolean.", nameof(content));
                }
                string value = Convert.ToString(entry.Value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                ThrowIfNotWritable(key, isKey: true, nameof(content)); ThrowIfNotWritable(value, isKey: false, nameof(content));
                writable[index++] = (key, value);
            }
            return writable;
        }

        /// <summary>
        /// Refuses a key or value that would write more than itself into an INI file.
        /// </summary>
        /// <param name="text">The key or value, or null for none.</param>
        /// <param name="isKey">Whether it is a key, which has more to refuse.</param>
        /// <param name="paramName">The parameter the text came from.</param>
        /// <exception cref="ArgumentException">Thrown if the text holds a NUL or a line break, or a key holds an equals sign or starts with a
        /// bracket or semicolon.</exception>
        private static void ThrowIfNotWritable(string? text, bool isKey, string paramName)
        {
            if (text?.AsSpan().IndexOfAny(isKey ? "\0\r\n=" : "\0\r\n") >= 0)
            {
                throw new ArgumentException($"The {(isKey ? "key" : "value")} [{text}] holds a character an INI file can't keep.", paramName);
            }

            // Windows reads such a key back as a section or a comment.
            if (isKey && text.AsSpan().TrimStart() is ['[' or ';', ..])
            {
                throw new ArgumentException($"The key [{text}] starts like a section or a comment.", paramName);
            }
        }

        /// <summary>
        /// Refuses a section name that would write more than its own section into an INI file.
        /// </summary>
        /// <param name="section">The section name.</param>
        /// <exception cref="ArgumentException">Thrown if the name holds a NUL, a line break or a closing bracket.</exception>
        private static void ThrowIfNotWritableSection(string section)
        {
            if (section.AsSpan().IndexOfAny("\0\r\n]") >= 0)
            {
                throw new ArgumentException($"The section [{section}] holds a character an INI file can't keep.", nameof(section));
            }
        }

        /// <summary>
        /// Creates an empty INI file that Windows' INI functions read and write as Unicode.
        /// </summary>
        /// <remarks>Windows writes a file it creates itself as ANSI, losing any text the ANSI code page can't hold. A file
        /// starting with a UTF-16 little-endian byte order mark is read and written as Unicode instead.</remarks>
        /// <param name="filepath">The path of the file to create.</param>
        /// <exception cref="ArgumentException">Thrown if the path is null, empty or white space.</exception>
        /// <exception cref="IOException">Thrown if the file already exists or can't be created.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the folder doesn't let the caller create files.</exception>
        public static void CreateFile(string filepath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filepath);
            using FileStream stream = new(filepath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.WriteByte(0xFF);
            stream.WriteByte(0xFE);
        }

        /// <summary>
        /// Determines whether an INI file starts with a UTF-8 byte order mark, which hides its first section from Windows'
        /// INI functions.
        /// </summary>
        /// <remarks>A file that can't be opened or read answers <see langword="false"/>, leaving the INI call that follows to
        /// report it.</remarks>
        /// <param name="filepath">The path of the file to check.</param>
        /// <returns><see langword="true"/> if the file starts with a UTF-8 byte order mark; otherwise,
        /// <see langword="false"/>.</returns>
        /// <exception cref="ArgumentException">Thrown if the path is null, empty or white space.</exception>
        public static bool HasUtf8ByteOrderMark(string filepath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filepath);
            try
            {
                using FileStream stream = new(filepath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int first = stream.ReadByte();
                int second = stream.ReadByte();
                int third = stream.ReadByte();
                return first is 0xEF && second is 0xBB && third is 0xBF;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
                throw;
            }
        }
    }
}
