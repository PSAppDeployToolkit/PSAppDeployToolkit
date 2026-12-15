using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.Security;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Security.Authorization;
using Windows.Win32.Storage.FileSystem;

namespace PSADT.FileSystem
{
    /// <summary>
    /// A class containing utility methods for file system operations.
    /// </summary>
    public static class FileSystemUtilities
    {
        /// <summary>
        /// Gets the security descriptor for the specified file. This is here for PowerShell 7.
        /// </summary>
        /// <param name="fileInfo">The file to get the security descriptor for.</param>
        /// <returns>The security descriptor for the file.</returns>
        public static FileSecurity GetAccessControl(FileInfo fileInfo)
        {
            return fileInfo.GetAccessControl();
        }

        /// <summary>
        /// Gets the security descriptor for the specified file. This is here for PowerShell 7.
        /// </summary>
        /// <param name="fileInfo">The file to get the security descriptor for.</param>
        /// <param name="includeSections">Specifies which sections of the security descriptor to include.</param>
        /// <returns>The security descriptor for the file.</returns>
        public static FileSecurity GetAccessControl(FileInfo fileInfo, AccessControlSections includeSections)
        {
            return fileInfo.GetAccessControl(includeSections);
        }

        /// <summary>
        /// Gets the access control security for a directory. This is here for PowerShell 7.
        /// </summary>
        /// <param name="directoryInfo">The directory to get security information for.</param>
        /// <returns>The security descriptor for the specified directory.</returns>
        public static DirectorySecurity GetAccessControl(DirectoryInfo directoryInfo)
        {
            return directoryInfo.GetAccessControl();
        }

        /// <summary>
        /// Gets the access control security for a directory. This is here for PowerShell 7.
        /// </summary>
        /// <param name="directoryInfo">The directory to get security information for.</param>
        /// <param name="includeSections">Specifies which sections of the security descriptor to include.</param>
        /// <returns>The security descriptor for the specified directory.</returns>
        public static DirectorySecurity GetAccessControl(DirectoryInfo directoryInfo, AccessControlSections includeSections)
        {
            return directoryInfo.GetAccessControl(includeSections);
        }

        /// <summary>
        /// Sets the security access control for a file. This is here for PowerShell 7.
        /// </summary>
        /// <param name="fileInfo">The file to modify.</param>
        /// <param name="fileSecurity">The security access control to apply.</param>
        public static void SetAccessControl(FileInfo fileInfo, FileSecurity fileSecurity)
        {
            fileInfo.SetAccessControl(fileSecurity);
        }

        /// <summary>
        /// Sets access control information for the specified directory. This is here for PowerShell 7.
        /// </summary>
        /// <param name="directoryInfo">The directory for which to set access control information.</param>
        /// <param name="directorySecurity">The access control information to apply to the directory.</param>
        public static void SetAccessControl(DirectoryInfo directoryInfo, DirectorySecurity directorySecurity)
        {
            directoryInfo.SetAccessControl(directorySecurity);
        }

        /// <summary>
        /// Sets the owner of the specified directory, enabling the take-ownership and restore privileges as required.
        /// </summary>
        /// <remarks>The <see cref="SE_PRIVILEGE.SeTakeOwnershipPrivilege"/> is required to reassign
        /// ownership when the caller does not already own the item (for example, when a folder was pre-created by
        /// another account). The <see cref="SE_PRIVILEGE.SeRestorePrivilege"/> is enabled too when held, letting any account
        /// be made the owner. Both privileges are held by the SYSTEM account and members of the local Administrators group.</remarks>
        /// <param name="directoryInfo">The directory whose owner is to be set.</param>
        /// <param name="identity">The identity to set as the owner of the item.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="directoryInfo"/> or <paramref name="identity"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the current process does not hold the required <see cref="SE_PRIVILEGE.SeTakeOwnershipPrivilege"/>.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the identity can't be the owner, such as another account when the current process does not hold the <see cref="SE_PRIVILEGE.SeRestorePrivilege"/>.</exception>
        public static void SetOwner(DirectoryInfo directoryInfo, IdentityReference identity)
        {
            // Confirm we've got the take-ownership privilege so we can reassign ownership of items owned by other accounts.
            ArgumentNullException.ThrowIfNull(directoryInfo); ArgumentNullException.ThrowIfNull(identity);
            if (!PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeTakeOwnershipPrivilege))
            {
                throw new UnauthorizedAccessException("The current process does not have the required SeTakeOwnershipPrivilege to change the owner of the target item.");
            }
            PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeTakeOwnershipPrivilege);

            // Enable the restore privilege if held, letting any account own it.
            if (PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeRestorePrivilege))
            {
                PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeRestorePrivilege);
            }

            // Apply the new owner to the directory.
            DirectorySecurity directorySecurity = GetAccessControl(directoryInfo, AccessControlSections.Owner);
            directorySecurity.SetOwner(identity); directoryInfo.SetAccessControl(directorySecurity);
        }

        /// <summary>
        /// Sets the owner of the specified file, enabling the take-ownership and restore privileges as required.
        /// </summary>
        /// <remarks>The <see cref="SE_PRIVILEGE.SeTakeOwnershipPrivilege"/> is required to reassign
        /// ownership when the caller does not already own the item (for example, when a folder was pre-created by
        /// another account). The <see cref="SE_PRIVILEGE.SeRestorePrivilege"/> is enabled too when held, letting any account
        /// be made the owner. Both privileges are held by the SYSTEM account and members of the local Administrators group.</remarks>
        /// <param name="fileInfo">The file whose owner is to be set.</param>
        /// <param name="identity">The identity to set as the owner of the item.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="fileInfo"/> or <paramref name="identity"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the current process does not hold the required <see cref="SE_PRIVILEGE.SeTakeOwnershipPrivilege"/>.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the identity can't be the owner, such as another account when the current process does not hold the <see cref="SE_PRIVILEGE.SeRestorePrivilege"/>.</exception>
        public static void SetOwner(FileInfo fileInfo, IdentityReference identity)
        {
            // Confirm we've got the take-ownership privilege so we can reassign ownership of items owned by other accounts.
            ArgumentNullException.ThrowIfNull(fileInfo); ArgumentNullException.ThrowIfNull(identity);
            if (!PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeTakeOwnershipPrivilege))
            {
                throw new UnauthorizedAccessException("The current process does not have the required SeTakeOwnershipPrivilege to change the owner of the target item.");
            }
            PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeTakeOwnershipPrivilege);

            // Enable the restore privilege if held, letting any account own it.
            if (PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeRestorePrivilege))
            {
                PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeRestorePrivilege);
            }

            // Apply the new owner to the file.
            FileSecurity fileSecurity = GetAccessControl(fileInfo, AccessControlSections.Owner);
            fileSecurity.SetOwner(identity); fileInfo.SetAccessControl(fileSecurity);
        }

        /// <summary>
        /// Creates a new directory with the specified security, failing if anything already exists at the path.
        /// </summary>
        /// <remarks>Unlike <see cref="Directory.CreateDirectory(string)"/>, this never takes over an existing directory.
        /// The parent directory must already exist.</remarks>
        /// <param name="path">The full path of the directory to create.</param>
        /// <param name="directorySecurity">The security the new directory is created with.</param>
        /// <returns>The new directory.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> or <paramref name="directorySecurity"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="path"/> is empty or consists only of white space.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if the parent directory doesn't exist.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the parent directory refuses the new one.</exception>
        /// <exception cref="Win32Exception">Thrown if anything already exists at <paramref name="path"/>, or the directory can't be created for
        /// another reason.</exception>
        internal static DirectoryInfo CreateNewDirectory(string path, DirectorySecurity directorySecurity)
        {
            // Hand the security descriptor to the call from its pinned array.
            ArgumentException.ThrowIfNullOrWhiteSpace(path); ArgumentNullException.ThrowIfNull(directorySecurity);
            byte[] securityDescriptor = directorySecurity.GetSecurityDescriptorBinaryForm();
            unsafe
            {
                fixed (byte* pSecurityDescriptor = securityDescriptor)
                {
                    _ = NativeMethods.CreateDirectory(path, new SECURITY_ATTRIBUTES { nLength = (uint)sizeof(SECURITY_ATTRIBUTES), lpSecurityDescriptor = pSecurityDescriptor });
                }
            }
            return new(path);
        }

        /// <summary>
        /// Creates a zip archive of a directory's files, including those in its subdirectories.
        /// </summary>
        /// <remarks>Unlike <see cref="ZipFile.CreateFromDirectory(string, string)"/>, this skips junctions, symbolic links and
        /// other reparse points. The archive then holds only what is inside the directory. Empty subdirectories are left out.</remarks>
        /// <param name="sourceDirectory">The directory whose files are archived.</param>
        /// <param name="destinationArchiveFileName">The path of the archive to create. Nothing may exist there yet.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="sourceDirectory"/> or <paramref name="destinationArchiveFileName"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="destinationArchiveFileName"/> is empty or consists only of white space.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if <paramref name="sourceDirectory"/> does not exist.</exception>
        /// <exception cref="IOException">Thrown if anything already exists at <paramref name="destinationArchiveFileName"/>.</exception>
        internal static void CreateZipFromDirectory(DirectoryInfo sourceDirectory, string destinationArchiveFileName)
        {
            // Internal helper to add a directory's files, then those of its subdirectories.
            static void AddDirectory(ZipArchive archive, DirectoryInfo directory, string entryPrefix)
            {
                foreach (FileSystemInfo item in directory.EnumerateFileSystemInfos())
                {
                    // Never follow a junction or symbolic link.
                    if ((item.Attributes & FileAttributes.ReparsePoint) is FileAttributes.ReparsePoint)
                    {
                        continue;
                    }
                    if (item is DirectoryInfo subdirectory)
                    {
                        AddDirectory(archive, subdirectory, $"{entryPrefix}{subdirectory.Name}/");
                    }
                    else
                    {
                        _ = archive.CreateEntryFromFile(item.FullName, entryPrefix + item.Name, CompressionLevel.Optimal);
                    }
                }
            }

            // Create the archive and add the directory's contents to it.
            ArgumentNullException.ThrowIfNull(sourceDirectory); ArgumentException.ThrowIfNullOrWhiteSpace(destinationArchiveFileName);
            using ZipArchive archive = ZipFile.Open(destinationArchiveFileName, ZipArchiveMode.Create);
            AddDirectory(archive, sourceDirectory, string.Empty);
        }

        /// <summary>
        /// Determines whether the specified string starts like a full file path.
        /// </summary>
        /// <param name="path">The string to check. Cannot be <see langword="null"/>, empty or white space.</param>
        /// <returns><see langword="true"/> if the string starts with a UNC path, a drive path such as
        /// <c language="text">C:\</c>, or a POSIX-style drive path such as <c language="text">/c/</c>; otherwise,
        /// <see langword="false"/>. Nothing after the start is checked.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="path"/> is empty or consists only of white space.</exception>
        public static bool IsValidFilePath(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return IsValidFilePath(path.AsSpan());
        }

        /// <summary>
        /// Determines whether the specified characters start like a full file path.
        /// </summary>
        /// <param name="path">The characters to check. Cannot be empty or white space.</param>
        /// <returns><see langword="true"/> if the characters start with a UNC path, a drive path such as
        /// <c language="text">C:\</c>, or a POSIX-style drive path such as <c language="text">/c/</c>; otherwise,
        /// <see langword="false"/>. Nothing after the start is checked.</returns>
        /// <exception cref="ArgumentException">Thrown if <paramref name="path"/> is empty or consists only of white space.</exception>
        public static bool IsValidFilePath(ReadOnlySpan<char> path)
        {
            ArgumentException.ThrowIfEmptyOrWhiteSpace(path);
            return IsValidFilePath(path, 0);
        }

        /// <summary>
        /// Returns true if the path is fixed to a specific drive or UNC path. This method does no
        /// validation of the path (URIs will be returned as relative as a result).
        /// Returns false if the path specified is relative to the current drive or working directory, or is empty or white space.
        /// </summary>
        /// <param name="path">The file path to check. Cannot be <see langword="null"/>.</param>
        /// <remarks>
        /// Handles paths that use the alternate directory separator. It is a frequent mistake to
        /// assume that rooted paths <see cref="Path.IsPathRooted(string)"/> are not relative. This isn't the case.
        /// "C:a" is drive relative- meaning that it will be resolved against the current directory
        /// for C: (rooted, but relative). "C:\a" is rooted and not relative (the current directory
        /// will not be used to modify the path).
        /// </remarks>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> is null.</exception>
        [StackTraceHidden]
        public static bool IsPathFullyQualified(string path)
        {
            return Path.IsPathFullyQualified(path);
        }

        /// <summary>
        /// Returns true if the path is fixed to a specific drive or UNC path. This method does no
        /// validation of the path (URIs will be returned as relative as a result).
        /// Returns false if the path specified is relative to the current drive or working directory, or is empty or white space.
        /// </summary>
        /// <param name="path">The file path to check.</param>
        /// <remarks>
        /// Handles paths that use the alternate directory separator. It is a frequent mistake to
        /// assume that rooted paths <see cref="Path.IsPathRooted(string)"/> are not relative. This isn't the case.
        /// "C:a" is drive relative- meaning that it will be resolved against the current directory
        /// for C: (rooted, but relative). "C:\a" is rooted and not relative (the current directory
        /// will not be used to modify the path).
        /// </remarks>
        [StackTraceHidden]
        public static bool IsPathFullyQualified(ReadOnlySpan<char> path)
        {
            return Path.IsPathFullyQualified(path);
        }

        /// <summary>
        /// Calculates the total logical size, in bytes, of all files within the specified directory and its
        /// subdirectories.
        /// </summary>
        /// <remarks>This method performs a parallel, breadth-first traversal of the directory tree to
        /// optimize performance and minimize memory usage, especially for large directory structures. Reparse points
        /// (such as symbolic links, junctions, and mount points) are skipped to avoid cycles. The method does not
        /// support cancellation or progress reporting. Only the logical file sizes are included; directory sizes and
        /// metadata are excluded. The walk counts directories past MAX_PATH in any host.</remarks>
        /// <param name="rootPath">The full path to the root directory whose contents will be scanned. Cannot be null, empty, or whitespace.
        /// The directory must exist.</param>
        /// <returns>The total logical size, in bytes, of all files within the specified directory and its subdirectories.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="rootPath"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="rootPath"/> is empty or consists only of white space.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if the directory specified by <paramref name="rootPath"/> does not exist.</exception>
        public static long GetLogicalSizeBytes(string rootPath)
        {
            // Internal helper method to trim trailing slashes off paths.
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            static string TrimTrailingSeparators(string path)
            {
                while (path.Length > 3 && (path.EndsWith('\\') || path.EndsWith('/')))
                {
                    path = path[..^1];
                }
                return path;
            }

            // Internal helper giving a full path the extended-length form no host limits to MAX_PATH.
            static string ToExtendedLengthPath(string path)
            {
                return path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ? path : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
            }

            // Note: this is a breadth-first parallel enumeration. It is "fire and forget" in that it does not support cancellation, progress,
            // or partial results. It is optimized for speed and low memory usage on large directory trees with many files and subdirectories.
            rootPath = TrimTrailingSeparators(Path.GetFullPath(rootPath)).ThrowIfDirectoryDoesNotExist();
            using BlockingCollection<string> queue = [TrimTrailingSeparators(ToExtendedLengthPath(rootPath))];
            int workerCount = Math.Max(4, Math.Min(Environment.ProcessorCount * 2, 32));
            long totalBytes = 0; int pendingDirs = 1; int completed = 0;
            _ = Parallel.For(0, workerCount, __ =>
            {
                foreach (string dir in queue.GetConsumingEnumerable(default))
                {
                    try
                    {
                        // Try to enumerate the directory. If it fails, skip it and move on (e.g. due to access denied, deleted/moved, etc.).
                        // Note that we use FindFirstFileEx with FindExInfoBasic and FindExSearchNameMatch to minimize overhead.
                        FindCloseSafeHandle hFind;
                        WIN32_FIND_DATAW data;
                        unsafe
                        {
                            hFind = PInvoke.FindFirstFileEx(dir + "\\*", FINDEX_INFO_LEVELS.FindExInfoBasic, &data, FINDEX_SEARCH_OPS.FindExSearchNameMatch, FIND_FIRST_EX_FLAGS.FIND_FIRST_EX_LARGE_FETCH);
                        }

                        // Process the first result and then continue with FindNextFile in a loop until there are no more results. For each subdirectory, add it to the queue for processing.
                        using (hFind)
                        {
                            if (hFind.IsInvalid)
                            {
                                continue;
                            }
                            do
                            {
                                // Validate the file name and skip "." and ".." entries.
                                string name = data.cFileName.ToString();
                                if (name.Equals(".", StringComparison.Ordinal) || name.Equals("..", StringComparison.Ordinal))
                                {
                                    continue;
                                }

                                // Check if this is a directory or a file. For directories, we add them to the queue for processing. For files, we add their size to the total.
                                if (((FileAttributes)data.dwFileAttributes & FileAttributes.Directory) is FileAttributes.Directory)
                                {
                                    // Skip reparse points (e.g. symbolic links, junctions, mount points) to avoid potential cycles.
                                    if (((FileAttributes)data.dwFileAttributes & FileAttributes.ReparsePoint) is FileAttributes.ReparsePoint)
                                    {
                                        continue;
                                    }

                                    // Increment the pending directory count before adding to the queue.
                                    _ = Interlocked.Increment(ref pendingDirs);
                                    try
                                    {
                                        queue.Add(dir + "\\" + name, default);
                                    }
                                    catch (Exception ex)
                                    {
                                        _ = Interlocked.Decrement(ref pendingDirs);
                                        ExceptionDispatchInfo.Capture(ex).Throw();
                                        throw;
                                    }
                                }
                                else
                                {
                                    ulong size = ((ulong)data.nFileSizeHigh << 32) | data.nFileSizeLow;
                                    if (size != 0)
                                    {
                                        _ = Interlocked.Add(ref totalBytes, unchecked((long)size));
                                    }
                                }
                            }
                            while (PInvoke.FindNextFile(hFind, out data));
                        }
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref pendingDirs) is 0 && Interlocked.Exchange(ref completed, 1) is 0)
                        {
                            queue.CompleteAdding();
                        }
                    }
                }
            });
            return totalBytes;
        }

        /// <summary>
        /// Determines whether the current process has the specified access rights to a given file.
        /// </summary>
        /// <remarks>This method attempts to open the specified file with the requested access rights
        /// using the Windows API. It does not modify the file or its permissions. The result indicates whether the
        /// current process can access the file as requested.</remarks>
        /// <param name="path">A <see cref="FileInfo"/> object representing the file to test. This parameter cannot be null and must refer
        /// to an existing file.</param>
        /// <param name="desiredAccess">The access rights to test for the file. Defaults to <see cref="FileSystemRights.ReadAndExecute"/> if not
        /// specified.</param>
        /// <returns>true if the specified access rights are granted for the file; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> is null.</exception>
        /// <exception cref="FileNotFoundException">Thrown if the file specified by <paramref name="path"/> does not exist.</exception>
        public static bool TestFileAccess(FileInfo path, FileSystemRights desiredAccess = FileSystemRights.ReadAndExecute)
        {
            // Validate that the path exists.
            ArgumentNullException.ThrowIfNull(path);
            if (!path.Exists)
            {
                throw new FileNotFoundException($"The specified file does not exist: {path.FullName}", path.FullName);
            }

            // Set up the required flags for CreateFile, then see if we can open the file.
            FILE_SHARE_MODE dwShareMode = FILE_SHARE_MODE.FILE_SHARE_NONE;
            if ((desiredAccess & FileSystemRights.Read) is FileSystemRights.Read)
            {
                dwShareMode |= FILE_SHARE_MODE.FILE_SHARE_READ;
            }
            if ((desiredAccess & FileSystemRights.Write) is FileSystemRights.Write)
            {
                dwShareMode |= FILE_SHARE_MODE.FILE_SHARE_WRITE;
            }
            if ((desiredAccess & FileSystemRights.Delete) is FileSystemRights.Delete)
            {
                dwShareMode |= FILE_SHARE_MODE.FILE_SHARE_DELETE;
            }
            try
            {
                using SafeFileHandle hFile = NativeMethods.CreateFile(path.FullName, desiredAccess, dwShareMode, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FileAttributes.Normal);
                return !hFile.IsInvalid;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Refused, in use or missing all mean it can't be opened.
                return false;
            }
        }

        /// <summary>
        /// Determines whether the specified security identifier (SID) has the desired access rights to the specified
        /// file or directory.
        /// </summary>
        /// <remarks>This method performs an access check by retrieving the security descriptor of the
        /// specified file or directory and evaluating the access rights for the provided SID. It uses the Windows
        /// Authorization API to perform the access check. A path whose security descriptor the caller can't read answers false.</remarks>
        /// <param name="path">The full path to the file or directory to check access for.</param>
        /// <param name="sid">The security identifier (SID) of the user or group whose access is being checked.</param>
        /// <param name="desiredAccessMask">The access rights to check, specified as a combination of <see cref="FileSystemRights"/> flags.</param>
        /// <returns><see langword="true"/> if the specified SID has the desired access rights to the file or directory;
        /// otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> or <paramref name="sid"/> is null.</exception>
        /// <exception cref="FileNotFoundException">Thrown if <paramref name="path"/> is a file that doesn't exist.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if <paramref name="path"/> is a directory that doesn't exist.</exception>
        public static bool TestEffectiveAccess(FileSystemInfo path, SecurityIdentifier sid, FileSystemRights desiredAccessMask)
        {
            return (GetEffectiveAccess(path, sid, desiredAccessMask) & desiredAccessMask) == desiredAccessMask;
        }

        /// <summary>
        /// Tests whether the specified security token has the desired access rights to the given file or directory
        /// path.
        /// </summary>
        /// <remarks>This method evaluates the effective access rights of the provided security token
        /// against the specified file or directory. It ensures that all requested access rights in <paramref
        /// name="desiredAccessMask"/> are granted for the token to return <see langword="true"/>. A path whose security
        /// descriptor the caller can't read answers false.</remarks>
        /// <param name="path">The file or directory path to check access for. This cannot be null or empty.</param>
        /// <param name="token">The security token representing the user or process whose access is being tested. This cannot be null.</param>
        /// <param name="desiredAccessMask">The access rights to test, specified as a combination of <see
        /// cref="FileSystemRights"/> flags.</param>
        /// <returns><see langword="true"/> if the specified token has all the requested access rights to the path; otherwise,
        /// <see langword="false"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> or <paramref name="token"/> is null.</exception>
        /// <exception cref="ObjectDisposedException">Thrown if <paramref name="token"/> is closed.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="token"/> is invalid.</exception>
        /// <exception cref="FileNotFoundException">Thrown if <paramref name="path"/> is a file that doesn't exist.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if <paramref name="path"/> is a directory that doesn't exist.</exception>
        public static bool TestEffectiveAccess(FileSystemInfo path, SafeAccessTokenHandle token, FileSystemRights desiredAccessMask)
        {
            return (GetEffectiveAccess(path, token, desiredAccessMask) & desiredAccessMask) == desiredAccessMask;
        }

        /// <summary>
        /// Determines the effective access rights for a specified security identifier (SID) on a given file or
        /// directory.
        /// </summary>
        /// <remarks>This method evaluates the effective access rights by considering the specified SID,
        /// the desired access mask, and the security settings of the file or directory at the given path. The result
        /// reflects the actual permissions granted to the SID, taking into account any deny or allow rules in the
        /// access control list (ACL). A path whose security descriptor the caller can't read answers no rights.</remarks>
        /// <param name="path">The file or directory path for which to evaluate access rights.</param>
        /// <param name="sid">The security identifier (SID) of the user or group whose access rights are being evaluated.</param>
        /// <param name="desiredAccessMask">The desired access mask specifying the access rights to evaluate.</param>
        /// <returns>The rights in <paramref name="desiredAccessMask"/> that the SID is granted on the path.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> or <paramref name="sid"/> is null.</exception>
        /// <exception cref="FileNotFoundException">Thrown if <paramref name="path"/> is a file that doesn't exist.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if <paramref name="path"/> is a directory that doesn't exist.</exception>
        public static FileSystemRights GetEffectiveAccess(FileSystemInfo path, SecurityIdentifier sid, FileSystemRights desiredAccessMask)
        {
            ArgumentNullException.ThrowIfNull(sid);
            using SafePinnedGCHandle pSID = SafePinnedGCHandle.Alloc(sid.GetBinaryForm());
            return GetEffectiveAccess(path, pSID, desiredAccessMask, NativeMethods.AuthzInitializeContextFromSid);
        }

        /// <summary>
        /// Determines the effective access rights for a specified file or directory based on the provided security
        /// token and desired access mask.
        /// </summary>
        /// <remarks>This method evaluates the effective access rights by considering the security
        /// descriptor of the specified file or directory and the privileges associated with the provided security
        /// token. The result indicates the access rights that the token is allowed based on the specified desired
        /// access mask. A path whose security descriptor the caller can't read answers no rights.</remarks>
        /// <param name="path">The path to the file or directory for which to determine access rights. This cannot be null or empty.</param>
        /// <param name="token">A valid security token representing the user or group for which to evaluate access rights. This cannot be
        /// null or invalid.</param>
        /// <param name="desiredAccessMask">The desired access rights to evaluate, specified as a combination of <see cref="FileSystemRights"/> flags.</param>
        /// <returns>The rights in <paramref name="desiredAccessMask"/> that the token is granted on the path.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> or <paramref name="token"/> is null.</exception>
        /// <exception cref="ObjectDisposedException">Thrown if <paramref name="token"/> is closed.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="token"/> is invalid.</exception>
        /// <exception cref="FileNotFoundException">Thrown if <paramref name="path"/> is a file that doesn't exist.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if <paramref name="path"/> is a directory that doesn't exist.</exception>
        public static FileSystemRights GetEffectiveAccess(FileSystemInfo path, SafeAccessTokenHandle token, FileSystemRights desiredAccessMask)
        {
            return GetEffectiveAccess(path, token, desiredAccessMask, NativeMethods.AuthzInitializeContextFromToken);
        }

        /// <summary>
        /// Resets the permissions for the specified directory path, enabling inheritance and propagating inheritable
        /// permissions to all child objects.
        /// </summary>
        /// <remarks>This method performs the following actions: <list type="bullet"> <item>Enables
        /// inheritance for the specified directory by setting an empty Discretionary Access Control List (DACL).</item>
        /// <item>Propagates inheritable permissions from the directory to all child objects, effectively replacing
        /// existing child object permissions with the inheritable entries.</item> </list> Use this method to restore
        /// default permission inheritance behavior for a directory and its contents.</remarks>
        /// <param name="path">The absolute path of the directory for which permissions will be reset. The path must exist and cannot be
        /// null, empty, or whitespace.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="path"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="path"/> is empty or consists only of whitespace.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown if the directory specified by <paramref name="path"/> does not exist.</exception>
        public static void ResetPermissionsForPath(string path)
        {
            // Define the flags for setting and getting security information.
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            const OBJECT_SECURITY_INFORMATION getSiFlags = OBJECT_SECURITY_INFORMATION.DACL_SECURITY_INFORMATION;
            const OBJECT_SECURITY_INFORMATION setSiFlags = getSiFlags | OBJECT_SECURITY_INFORMATION.UNPROTECTED_DACL_SECURITY_INFORMATION;

            // Create an empty ACL for the purpose of enabling inheritance, then set it on the path.
            Span<byte> pEmptyAcl = stackalloc byte[Unsafe.SizeOf<ACL>()]; _ = NativeMethods.InitializeAcl(pEmptyAcl, ACE_REVISION.ACL_REVISION);
            _ = NativeMethods.SetNamedSecurityInfo(path.ThrowIfDirectoryDoesNotExist(), SE_OBJECT_TYPE.SE_FILE_OBJECT, setSiFlags, default, default, pEmptyAcl, default);

            // Retrieve the set security descriptor for the path and reapply it to all child objects. This is the same as the
            // "Replace all child object permission entries with inheritable permission entries from this object" checkbox.
            _ = NativeMethods.GetNamedSecurityInfo(path, SE_OBJECT_TYPE.SE_FILE_OBJECT, getSiFlags, out LocalFreeSafeHandle? ppsidOwner, out LocalFreeSafeHandle? ppsidGroup, out LocalFreeSafeHandle? ppDacl, out LocalFreeSafeHandle? ppSacl, out LocalFreeSafeHandle ppSecurityDescriptor);
            using (ppSecurityDescriptor)
            using (ppsidOwner)
            using (ppsidGroup)
            using (ppDacl)
            using (ppSacl)
            {
                _ = NativeMethods.TreeResetNamedSecurityInfo(path, SE_OBJECT_TYPE.SE_FILE_OBJECT, setSiFlags, ppsidOwner, ppsidGroup, ppDacl, ppSacl, KeepExplicit: false);
            }
        }

        /// <summary>
        /// Determines whether the specified file is trusted based on its Authenticode signature.
        /// </summary>
        /// <remarks>This method performs a verification of the file's Authenticode signature using the
        /// WinVerifyTrust API. It does not perform any network communications during the verification
        /// process.</remarks>
        /// <param name="filePath">The path to the file to be verified. This parameter cannot be null or empty, and the file must exist.</param>
        /// <returns>true if the file is trusted; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="filePath"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="filePath"/> is empty.</exception>
        /// <exception cref="FileNotFoundException">Thrown if the specified file does not exist.</exception>
        public static bool IsAuthenticodeTrusted(string filePath)
        {
            return new FileInfo(filePath).IsAuthenticodeTrusted();
        }

        /// <summary>
        /// Determines whether the specified position in the input represents the start of a valid file path.
        /// </summary>
        /// <remarks>This method supports detecting various types of file paths, including UNC paths, DOS
        /// drive paths, and POSIX-style paths. It accounts for escaped arguments in UNC paths and ensures that such
        /// cases are not misinterpreted as valid paths.</remarks>
        /// <param name="input">The input span of characters to analyze.</param>
        /// <param name="position">The zero-based position within <paramref name="input"/> to check for the start of a file path.</param>
        /// <returns><see langword="true"/> if the specified position marks the beginning of a valid file path; otherwise, <see
        /// langword="false"/>.</returns>
        internal static bool IsValidFilePath(ReadOnlySpan<char> input, int position)
        {
            // We're at the start of nothing if we're at the end of the command line.
            if (position >= input.Length)
            {
                return false;
            }

            // Check for UNC path (starts with \\).
            if (position + 1 < input.Length && input[position] == '\\' && input[position + 1] == '\\')
            {
                // If the characters following the initial \\ are more backslashes followed by a quote,
                // it's likely an escaped argument, not a UNC path. Let ParseSingleArgument handle it.
                int p = position + 2;
                while (p < input.Length && input[p] == '\\')
                {
                    p++;
                }
                return p >= input.Length || input[p] != '"';
            }

            // Check for DOS drive path (starts with letter:\ or letter:/).
            if (position + 2 < input.Length && char.IsLetter(input[position]) && input[position + 1] == ':' && (input[position + 2] == '\\' || input[position + 2] == '/'))
            {
                return true;
            }

            // Check for POSIX path (starts with /letter/ where letter is a drive letter).
            return position + 2 < input.Length && input[position] == '/' && char.IsLetter(input[position + 1]) && input[position + 2] == '/';
        }

        /// <summary>
        /// Creates a read-only dictionary that maps NT device paths to their corresponding drive letters.
        /// </summary>
        /// <remarks>This method queries the system for logical drives and their corresponding NT device
        /// paths. It handles exceptions that may occur during the query process, ensuring that only valid paths are
        /// included in the returned dictionary.</remarks>
        /// <returns>A read-only dictionary where each key is an NT device path and each value is the associated drive letter.</returns>
        internal static ReadOnlyDictionary<string, string> MakeNtPathLookupTable()
        {
            Dictionary<string, string> lookupTable = new(StringComparer.OrdinalIgnoreCase) { { @"\Device\Mup", @"\" } };
            IEnumerable<string> drives = Environment.GetLogicalDrives().Select(static l => l.TrimEnd('\\'));
            Span<char> targetPath = stackalloc char[1024];
            foreach (string drive in drives)
            {
                uint length;
                try
                {
                    length = NativeMethods.QueryDosDevice(drive, targetPath);
                }
                catch (Exception ex) when (ex is FileNotFoundException or Win32Exception { NativeErrorCode: (int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER })
                {
                    // Leave out a drive that's gone or whose target is too long.
                    continue;
                }
                foreach (string path in targetPath[..(int)length].ToString().Split(['\0'], StringSplitOptions.RemoveEmptyEntries).Where(path => path.Length > 0 && !lookupTable.ContainsKey(path)))
                {
                    lookupTable.Add(path, drive);
                }
            }
            return new(lookupTable);
        }

        /// <summary>
        /// Renames the file open on the given handle.
        /// </summary>
        /// <remarks>No new open is made, so a handle opened elsewhere since without sharing deletion cannot refuse the rename.</remarks>
        /// <param name="fileHandle">A handle to the file, opened with the DELETE access right.</param>
        /// <param name="destinationPath">The full path to give the file.</param>
        /// <param name="replaceIfExists">Whether a file already at the new path is replaced rather than the rename failing.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051:Remove unused private members", Justification = "Only the tests call this, through reflection.")]
        private static void RenameFile(SafeFileHandle fileHandle, string destinationPath, bool replaceIfExists = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
            Span<byte> fileInformation = new byte[FILE_RENAME_INFO.SizeOf(destinationPath.Length + 1)];
            ref FILE_RENAME_INFO renameInfo = ref Unsafe.As<byte, FILE_RENAME_INFO>(ref MemoryMarshal.GetReference(fileInformation));
            renameInfo.ReplaceIfExists = replaceIfExists; renameInfo.FileNameLength = (uint)(destinationPath.Length * sizeof(char));
            destinationPath.AsSpan().CopyTo(renameInfo.FileName.AsSpan(destinationPath.Length));
            _ = NativeMethods.SetFileInformationByHandle(fileHandle, FILE_INFO_BY_HANDLE_CLASS.FileRenameInfo, fileInformation);
        }

        /// <summary>
        /// Determines the effective access rights for a specified security identifier (SID) on a file or directory.
        /// </summary>
        /// <remarks>This method evaluates the effective access rights for the specified SID by performing
        /// an access check against the security descriptor of the file or directory. The effective access rights are
        /// determined based on the discretionary access control list (DACL) and the specified desired access
        /// mask.</remarks>
        /// <typeparam name="THandle">The type of handle the authorization context is initialized from.</typeparam>
        /// <param name="path">The full path to the file or directory for which to evaluate access rights.</param>
        /// <param name="token">A valid security token representing the user or group for which to evaluate access rights. This cannot be
        /// null or invalid.</param>
        /// <param name="desiredAccessMask">The desired access mask specifying the access rights to evaluate.</param>
        /// <param name="AuthzInitializeContext">A callback function used to initialize the AuthZ client context for access evaluation. This function is
        /// invoked with the provided token and resource manager.</param>
        /// <returns>The rights in <paramref name="desiredAccessMask"/> that the token is granted on the file or directory.</returns>
        /// <exception cref="DirectoryNotFoundException">Thrown if the specified path refers to a directory that does not exist.</exception>
        /// <exception cref="FileNotFoundException">Thrown if the specified path refers to a file that does not exist.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There is no zero value for the enums in question.")]
        private static FileSystemRights GetEffectiveAccess<THandle>(FileSystemInfo path, THandle token, FileSystemRights desiredAccessMask, AuthzInitializeContext<THandle> AuthzInitializeContext) where THandle : SafeHandle
        {
            // Validate that the path exists.
            ArgumentException.ThrowIfNullOrInvalid(token);
            ArgumentNullException.ThrowIfNull(path);
            if (!path.Exists)
            {
                if (path is DirectoryInfo)
                {
                    throw new DirectoryNotFoundException($"The specified directory does not exist: {path.FullName}");
                }
                throw new FileNotFoundException($"The specified file does not exist: {path.FullName}", path.FullName);
            }

            // Retrieve the security descriptor for the file.
            LocalFreeSafeHandle? ppSecurityDescriptor = null;
            LocalFreeSafeHandle? ppsidOwner = null;
            LocalFreeSafeHandle? ppsidGroup = null;
            LocalFreeSafeHandle? ppDacl = null;
            LocalFreeSafeHandle? ppSacl = null;
            try
            {
                _ = NativeMethods.GetNamedSecurityInfo(path.FullName, SE_OBJECT_TYPE.SE_FILE_OBJECT, OBJECT_SECURITY_INFORMATION.DACL_SECURITY_INFORMATION | OBJECT_SECURITY_INFORMATION.OWNER_SECURITY_INFORMATION | OBJECT_SECURITY_INFORMATION.GROUP_SECURITY_INFORMATION, out ppsidOwner, out ppsidGroup, out ppDacl, out ppSacl, out ppSecurityDescriptor);
            }
            catch (UnauthorizedAccessException)
            {
                using (ppSecurityDescriptor)
                using (ppsidOwner)
                using (ppsidGroup)
                using (ppDacl)
                using (ppSacl)
                {
                    return 0;
                    throw;
                }
            }
            using (ppSecurityDescriptor)
            using (ppsidOwner)
            using (ppsidGroup)
            using (ppDacl)
            using (ppSacl)
            {
                // Initialize the AuthZ resource manager and client context.
                _ = NativeMethods.AuthzInitializeResourceManager(AUTHZ_RESOURCE_MANAGER_FLAGS.AUTHZ_RM_FLAG_NO_AUDIT, "PS-Authz", out AuthzFreeResourceManagerSafeHandle hAuthzResourceManager);
                using (hAuthzResourceManager)
                {
                    // Initialize the AuthZ client context.
                    _ = AuthzInitializeContext(token, hAuthzResourceManager, out AuthzFreeContextSafeHandle phAuthzClientContext);
                    using (phAuthzClientContext)
                    {
                        // Prepare the access request and reply structures.
                        AUTHZ_ACCESS_REQUEST req = new() { DesiredAccess = PInvoke.MAXIMUM_ALLOWED };
                        AUTHZ_ACCESS_REPLY reply = new() { ResultListLength = 1 };
                        uint grantedAccessMask, error;
                        unsafe
                        {
                            reply.GrantedAccessMask = &grantedAccessMask;
                            reply.Error = &error;
                        }

                        // Perform the access check.
                        _ = NativeMethods.AuthzAccessCheck(phAuthzClientContext, in req, ppSecurityDescriptor, ref reply, out AuthzFreeHandleSafeHandle phAccessCheckResults);
                        using (phAccessCheckResults)
                        {
                            // Of all the rights granted, answer the ones asked about.
                            return (FileSystemRights)grantedAccessMask & desiredAccessMask;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Represents a callback method that initializes an authorization context for use with the Authz API.
        /// </summary>
        /// <remarks>This delegate is typically used to customize the initialization of authorization
        /// contexts in advanced scenarios, such as when integrating with the Windows Authz API. The caller is
        /// responsible for ensuring that all handles provided remain valid for the duration of the callback.</remarks>
        /// <typeparam name="THandle">The type of handle the authorization context is initialized from.</typeparam>
        /// <param name="Handle">A handle to a security token or object used as the basis for the new authorization context. This handle must
        /// be valid and remain open for the duration of the callback.</param>
        /// <param name="hAuthzResourceManager">A handle to the resource manager with which the authorization context is associated. This handle must be
        /// valid.</param>
        /// <param name="phAuthzClientContext">When this method returns, contains a handle to the newly created authorization client context.</param>
        /// <returns>A BOOL value that is nonzero if the context was successfully initialized; otherwise, zero.</returns>
        private delegate BOOL AuthzInitializeContext<in THandle>(THandle Handle, AuthzFreeResourceManagerSafeHandle hAuthzResourceManager, out AuthzFreeContextSafeHandle phAuthzClientContext) where THandle : SafeHandle;
    }
}
