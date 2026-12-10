using System;
using System.Collections.Concurrent;
using System.IO;
using Microsoft.Win32.SafeHandles;
using Xunit;

[assembly: AssemblyFixture(typeof(PSADT.Tests.TestHelpers.TempDirectoryCleanup))]

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Deletes what a temporary directory couldn't once the test run ends.
    /// </summary>
    /// <remarks>Windows can hold a new program for a moment after it ends. By the run's end it has let go.</remarks>
    public sealed class TempDirectoryCleanup : IDisposable
    {
        /// <summary>
        /// Keeps a handle to a file that couldn't be deleted yet.
        /// </summary>
        /// <param name="deletion">The handle to delete the file through. This now owns it.</param>
        internal static void Defer(SafeFileHandle deletion)
        {
            Deletions.Enqueue(deletion);
        }

        /// <summary>
        /// Keeps a directory that couldn't be deleted yet.
        /// </summary>
        /// <param name="directory">The directory.</param>
        internal static void Defer(DirectoryInfo directory)
        {
            Directories.Enqueue(directory);
        }

        /// <summary>
        /// Deletes what was deferred so far, keeping anything that still can't go.
        /// </summary>
        /// <remarks>Each item is tried once per call. The run's end makes the last call.</remarks>
        internal static void DeleteDeferred()
        {
            int remaining = Deletions.Count;
            while (remaining-- > 0 && Deletions.TryDequeue(out SafeFileHandle deletion))
            {
                try
                {
                    TempDirectory.DeleteThrough(deletion);
                    deletion.Dispose();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Deletions.Enqueue(deletion);
                }
            }
            remaining = Directories.Count;
            while (remaining-- > 0 && Directories.TryDequeue(out DirectoryInfo directory))
            {
                try
                {
                    directory.Delete(recursive: true);
                }
                catch (DirectoryNotFoundException)
                {
                    // It has gone already.
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Directories.Enqueue(directory);
                }
            }
        }

        /// <summary>
        /// Deletes what was deferred, once every test has run.
        /// </summary>
        public void Dispose()
        {
            DeleteDeferred();
        }

        /// <summary>
        /// The handles to files that couldn't be deleted yet.
        /// </summary>
        private static readonly ConcurrentQueue<SafeFileHandle> Deletions = new();

        /// <summary>
        /// The directories that couldn't be deleted yet.
        /// </summary>
        private static readonly ConcurrentQueue<DirectoryInfo> Directories = new();
    }
}
