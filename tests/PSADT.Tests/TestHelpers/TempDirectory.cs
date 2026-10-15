using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// A scratch directory that exists for the lifetime of one test and is removed with it.
    /// </summary>
    /// <remarks>
    /// Tests in this assembly query system state but never change it. Anything that has to be written
    /// is written here, so that rule is enforced by where the file goes rather than by the discipline
    /// of each test. Disposal is best-effort: a file still held open by the code under test must not
    /// turn a passing test into a failing one, so cleanup failures are swallowed and the directory is
    /// left for the operating system to reclaim.
    /// </remarks>
    public sealed class TempDirectory : IDisposable
    {
        /// <summary>
        /// Creates a uniquely named directory beneath the user's temporary directory.
        /// </summary>
        public TempDirectory()
        {
            // A GUID rather than a counter, because xunit runs test collections in parallel and this
            // has to stay unique across them without any shared state.
            Directory = System.IO.Directory.CreateDirectory(Path.Join(
                Path.GetTempPath(),
                $"PSADT.Tests_{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}"));
        }

        /// <summary>
        /// The directory itself.
        /// </summary>
        public DirectoryInfo Directory { get; }

        /// <summary>
        /// The full path of the directory.
        /// </summary>
        public string FullName => Directory.FullName;

        /// <summary>
        /// Combines the given name with this directory's path without creating anything.
        /// </summary>
        /// <param name="name">The file or directory name to append.</param>
        /// <returns>The combined path.</returns>
        public string GetPath(string name)
        {
            return Path.Join(Directory.FullName, name);
        }

        /// <summary>
        /// Writes a file into this directory and returns its path.
        /// </summary>
        /// <param name="name">The name to give the file.</param>
        /// <param name="contents">The text to write.</param>
        /// <returns>The full path of the written file.</returns>
        public string WriteFile(string name, string contents)
        {
            string path = GetPath(name);
            File.WriteAllText(path, contents);
            return path;
        }

        /// <summary>
        /// Creates a subdirectory of this directory and returns it.
        /// </summary>
        /// <param name="name">The name to give the subdirectory.</param>
        /// <returns>The created subdirectory.</returns>
        public DirectoryInfo CreateSubdirectory(string name)
        {
            return Directory.CreateSubdirectory(name);
        }

        /// <summary>
        /// Creates a junction in this directory pointing at the given directory, which is removed before this directory is.
        /// </summary>
        /// <remarks>Written as <c language="text">mklink /J</c> writes one, as .NET has no call to make one. A recursive delete
        /// refuses a junction on either runtime, so each is removed on its own first; neither touches what it points at.</remarks>
        /// <param name="name">The name to give the junction.</param>
        /// <param name="target">The directory it points at.</param>
        /// <returns>The junction's full path.</returns>
        /// <exception cref="Win32Exception">Thrown if the junction could not be made.</exception>
        public string CreateJunction(string name, string target)
        {
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, byte[] lpInBuffer, int nInBufferSize, nint lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, nint lpOverlapped);
            const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
            const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;

            // A mount point's reparse data: the target in NT form to follow, then as given to show.
            string fullTarget = Path.GetFullPath(target).TrimEnd('\\');
            byte[] substituteName = Encoding.Unicode.GetBytes($@"\??\{fullTarget}");
            byte[] printName = Encoding.Unicode.GetBytes(fullTarget);
            byte[] reparseData = new byte[16 + substituteName.Length + 2 + printName.Length + 2];
            BitConverter.GetBytes(IO_REPARSE_TAG_MOUNT_POINT).CopyTo(reparseData, 0);
            BitConverter.GetBytes((ushort)(reparseData.Length - 8)).CopyTo(reparseData, 4);
            BitConverter.GetBytes((ushort)substituteName.Length).CopyTo(reparseData, 10);
            BitConverter.GetBytes((ushort)(substituteName.Length + 2)).CopyTo(reparseData, 12);
            BitConverter.GetBytes((ushort)printName.Length).CopyTo(reparseData, 14);
            substituteName.CopyTo(reparseData, 16);
            printName.CopyTo(reparseData, 16 + substituteName.Length + 2);

            // Set on an empty directory, opened as itself rather than as what it is about to point at.
            string junction = GetPath(name);
            _ = CreateSubdirectory(name);
            junctions.Add(junction);
            using SafeFileHandle handle = PInvoke.CreateFile(junction, (uint)FileSystemRights.Write, FILE_SHARE_MODE.FILE_SHARE_NONE, lpSecurityAttributes: null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT);
            return handle.IsInvalid || DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, reparseData, reparseData.Length, 0, 0, out _, 0) is 0
                ? throw new Win32Exception()
                : junction;
        }

        /// <summary>
        /// Removes the directory and everything in it.
        /// </summary>
        public void Dispose()
        {
            // Each junction goes on its own first, as a recursive delete refuses one.
            foreach (string junction in junctions)
            {
                try
                {
                    System.IO.Directory.Delete(junction);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
                {
                    // Left for the delete below to give up on as well.
                }
            }
            try
            {
                Directory.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                // A handle the test under examination still holds, or an access rule one of the ACL
                // tests applied, must not fail the test that was otherwise passing.
            }
        }

        /// <summary>
        /// The junctions made in this directory, to be removed before it is.
        /// </summary>
        private readonly List<string> junctions = [];
    }
}
