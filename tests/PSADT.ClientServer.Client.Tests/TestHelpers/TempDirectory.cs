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

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// A scratch directory that exists for the lifetime of one test and is removed with it.
    /// </summary>
    /// <remarks>
    /// Tests in this assembly query system state but never change it. What they do write goes under here:
    /// a fixture for the arguments dictionary given as a file path, the target program built at run time,
    /// and copies of it under names no other process has. Putting them here keeps the rule enforced by
    /// where the files go rather than by the discipline of each test.
    /// </remarks>
    internal sealed class TempDirectory : IDisposable
    {
        /// <summary>
        /// Creates a uniquely named directory beneath the user's temporary directory.
        /// </summary>
        public TempDirectory()
        {
            Directory = System.IO.Directory.CreateDirectory(Path.Join(
                Path.GetTempPath(),
                $"PSADT.ClientServer.Client.Tests_{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}"));
        }

        /// <summary>
        /// The directory itself.
        /// </summary>
        public DirectoryInfo Directory { get; }

        /// <summary>
        /// Writes a file into this directory and returns its full path.
        /// </summary>
        /// <param name="name">The file's name.</param>
        /// <param name="content">What to write.</param>
        /// <returns>The file's full path.</returns>
        public string WriteFile(string name, string content)
        {
            string path = Path.Join(Directory.FullName, name);
            File.WriteAllText(path, content);
            return path;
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
            string junction = Path.Join(Directory.FullName, name);
            _ = Directory.CreateSubdirectory(name);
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
                // A scratch directory that outlives the run is not worth failing a test over.
            }
        }

        /// <summary>
        /// The junctions made in this directory, to be removed before it is.
        /// </summary>
        private readonly List<string> junctions = [];
    }
}
