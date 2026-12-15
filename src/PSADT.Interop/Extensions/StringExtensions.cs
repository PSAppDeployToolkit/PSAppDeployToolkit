using System.Diagnostics;
using System.IO;

/// <summary>
/// Provides extension methods for performing common string validation and manipulation tasks.
/// </summary>
/// <remarks>The methods in this class extend the functionality of string objects, enabling convenient
/// validation and utility operations. These extensions are intended to simplify input checking and other
/// string-related logic throughout an application.</remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1110:Declare type inside namespace", Justification = "Polyfills aren't meant to be part of a namespace.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0047:Declare types in namespaces", Justification = "Polyfills aren't meant to be part of a namespace.")]
internal static class StringExtensions
{
    /// <summary>
    /// Validates that the specified directory path exists and throws an exception if it does not.
    /// </summary>
    /// <remarks>Use this method to ensure a directory exists before performing operations that
    /// require its presence. This helps prevent errors caused by missing directories and provides clear exception
    /// messages for troubleshooting.</remarks>
    /// <param name="value">The directory path to validate. Must not be null, empty, or consist only of white-space characters.</param>
    /// <returns>The original directory path if it exists.</returns>
    /// <exception cref="DirectoryNotFoundException">Thrown if <paramref name="value"/> does not point to an existing directory.</exception>
    [StackTraceHidden]
    internal static string ThrowIfDirectoryDoesNotExist(this string value)
    {
        return !Directory.Exists(value.ToPathWindowsOpens())
            ? throw new DirectoryNotFoundException($"The specified directory '{value}' does not exist.")
            : value;
    }

    /// <summary>
    /// Validates that the specified file path refers to an existing file and throws an exception if the file does
    /// not exist.
    /// </summary>
    /// <remarks>Use this method to ensure a file exists before performing file operations. This
    /// extension method is intended for validating file paths and will throw an exception if the file is missing,
    /// preventing further processing.</remarks>
    /// <param name="value">The path of the file to check for existence. Must not be null, empty, or consist solely of whitespace.</param>
    /// <returns>The original file path if the file exists.</returns>
    /// <exception cref="FileNotFoundException">Thrown if the file specified by <paramref name="value"/> does not exist.</exception>
    [StackTraceHidden]
    internal static string ThrowIfFileDoesNotExist(this string value)
    {
        return !File.Exists(value.ToPathWindowsOpens())
            ? throw new FileNotFoundException($"The specified file '{value}' does not exist.", value)
            : value;
    }

    /// <summary>
    /// Validates that the specified file path is not null or whitespace and that its directory exists.
    /// </summary>
    /// <remarks>Use this method to ensure that a file path is valid and its directory is present
    /// before performing file operations. This helps prevent errors related to missing directories at
    /// runtime.</remarks>
    /// <param name="value">The file path to validate. This value must not be null or consist only of white-space characters.</param>
    /// <returns>The original file path if the file exists or its directory exists; otherwise, an exception is thrown.</returns>
    /// <exception cref="DirectoryNotFoundException">Thrown when the directory for the specified file path does not exist.</exception>
    [StackTraceHidden]
    internal static string ThrowIfFileDirectoryDoesNotExist(this string value)
    {
        // A trailing separator keeps white space ending the folder's name.
        return !File.Exists(value.ToPathWindowsOpens()) && (Path.GetDirectoryName(value) is not string directory || !Directory.Exists(directory.Length is 0 || Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar))
            ? throw new DirectoryNotFoundException($"The specified directory for path '{value}' does not exist.")
            : value;
    }

    /// <summary>
    /// Gives an exact path ending in white space in its \\?\ form on .NET Framework.
    /// </summary>
    /// <remarks>For a path Windows gave whole, such as an image name. .NET Framework trims white space from the end of a plain
    /// path. Every other path comes back unchanged, on .NET too.</remarks>
    /// <param name="value">The path to keep whole.</param>
    /// <returns>A path naming the same file or directory.</returns>
    internal static string KeepTrailingWhiteSpace(this string value)
    {
#if NETFRAMEWORK
        if (!string.IsNullOrWhiteSpace(value) && char.IsWhiteSpace(value[^1]) && !value.StartsWith(@"\\?\", System.StringComparison.Ordinal) && Path.IsPathFullyQualified(value))
        {
            return value.StartsWith(@"\\", System.StringComparison.Ordinal) ? @"\\?\UNC\" + value[2..] : @"\\?\" + value;
        }
#endif
        return value;
    }

    /// <summary>
    /// Validates that the specified path is fully qualified and throws an exception if it is not.
    /// </summary>
    /// <remarks>Use this method to ensure that a path is absolute before performing file or directory
    /// operations. This helps prevent runtime errors caused by invalid or relative paths.</remarks>
    /// <param name="value">The path to validate. This must be a non-null string representing a file or directory path.</param>
    /// <returns>The original path if it is fully qualified.</returns>
    /// <exception cref="DriveNotFoundException">Thrown if the specified path is not fully qualified.</exception>
    [StackTraceHidden]
    internal static string ThrowIfPathIsNotFullyQualified(this string value)
    {
        return !Path.IsPathFullyQualified(value)
            ? throw new DriveNotFoundException($"The specified path '{value}' is not fully qualified.")
            : value;
    }

    /// <summary>
    /// Gives a string with each unpaired surrogate replaced by U+FFFD.
    /// </summary>
    /// <remarks>Text that holds none comes back as it is.</remarks>
    /// <param name="value">The string to check.</param>
    /// <returns>The string, with each unpaired surrogate replaced.</returns>
    internal static string ReplaceUnpairedSurrogates(this string value)
    {
        // A copy is made only once one turns up.
        char[]? chars = null;
        int index = 0;
        while (index < value.Length)
        {
            if (char.IsSurrogatePair(value, index))
            {
                index += 2;
                continue;
            }
            if (char.IsSurrogate(value[index]))
            {
                chars ??= value.ToCharArray();
                chars[index] = '\uFFFD';
            }
            index++;
        }
        return chars is null ? value : new(chars);
    }

    /// <summary>
    /// Gives a path as Windows would open it, in a form .NET Framework keeps whole.
    /// </summary>
    /// <remarks>Windows trims trailing spaces and periods from a plain path, and .NET Framework trims other white space too.
    /// Every path on .NET comes back unchanged, as does a path too long for Windows to resolve.</remarks>
    /// <param name="value">The path a caller gave.</param>
    /// <returns>A path naming what Windows would open for <paramref name="value"/>.</returns>
    private static string ToPathWindowsOpens(this string value)
    {
#if NETFRAMEWORK
        if (string.IsNullOrWhiteSpace(value) || !char.IsWhiteSpace(value[^1]) || value.StartsWith(@"\\?\", System.StringComparison.Ordinal) || !Path.IsPathFullyQualified(value))
        {
            return value;
        }

        // Windows resolves the path's segments and trims what it ignores.
        string full;
        try
        {
            char[] buffer = new char[PSADT.Interop.NativeMethods.GetFullPathName(value, [])];
            full = new(buffer, 0, (int)PSADT.Interop.NativeMethods.GetFullPathName(value, buffer));
        }
        catch (PathTooLongException)
        {
            // Windows opens nothing at a path too long to resolve.
            return value;
        }
        if (!char.IsWhiteSpace(full[^1]))
        {
            return value;
        }

        // A device path takes the same form, and a share keeps its own.
        string tail = full.StartsWith(@"\\.\", System.StringComparison.Ordinal) ? full[4..] : full;
        return tail.StartsWith(@"\\", System.StringComparison.Ordinal) ? @"\\?\UNC\" + tail[2..] : @"\\?\" + tail;
#else
        return value;
#endif
    }
}
