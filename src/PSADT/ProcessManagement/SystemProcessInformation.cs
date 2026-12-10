using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using PSADT.Interop;
using PSADT.Interop.Exceptions;
using PSADT.Interop.SafeHandles;
using Windows.Win32.Foundation;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Describes a process as the kernel described it in one answer to a SystemProcessInformation query.
    /// </summary>
    /// <remarks>Only what stays fixed for the life of the process is kept, so that an entry never goes stale. Anything else
    /// is read from the process when asked for, and only while it is still the process described.</remarks>
    public sealed record class SystemProcessInformation
    {
        /// <summary>
        /// Describes every process on the machine, as the kernel described them all in one answer.
        /// </summary>
        /// <remarks>Used in place of <see cref="System.Diagnostics.Process.GetProcesses()"/> where the creation time is wanted alongside
        /// the identifier. The framework reads that field and throws it away, and <see cref="System.Diagnostics.Process.StartTime"/> goes
        /// back for it by opening the process, by which time the identifier it opens by may belong to another process.
        /// Taken from here the two arrive together, so a caller can tell the process it opened from the one described.
        /// Nothing is opened to take it, so nothing returned holds a handle.</remarks>
        /// <returns>Every process the kernel reported except the idle process, which has no image and an identifier of zero.</returns>
        public static IReadOnlyList<SystemProcessInformation> Get()
        {
            return new ReadOnlyCollection<SystemProcessInformation>([.. Enumerate()]);
        }

        /// <summary>
        /// Describes every process on the machine as <see cref="Get()"/> does, one entry at a time as the answer is walked.
        /// </summary>
        /// <remarks>For callers that filter or stop early, which need no list of every process built for them. The answer stays
        /// pinned until the enumeration ends.</remarks>
        /// <returns>Every process the kernel reported except the idle process, which has no image and an identifier of zero.</returns>
        internal static IEnumerable<SystemProcessInformation> Enumerate()
        {
            // Internal helper to get the required buffer size for the process information.
            static int GetProcessInformationBufferSize()
            {
                _ = NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessInformation, stackalloc byte[Unsafe.SizeOf<SYSTEM_PROCESS_INFORMATION>()], out uint requiredLength, retrievingLength: true);
                return (int)requiredLength;
            }

            // Internal helper to read an entry due to ref readonly semantics.
            static SystemProcessInformation? ReadEntry(SafePinnedGCHandle pinnedBuffer, int entryOffset, out uint nextEntryOffset)
            {
                ref readonly SYSTEM_PROCESS_INFORMATION entry = ref pinnedBuffer.AsReadOnlyStructure<SYSTEM_PROCESS_INFORMATION>(entryOffset);
                nextEntryOffset = entry.NextEntryOffset;
                return entry.UniqueProcessId > 0
                    ? new(in entry)
                    : null;
            }

            // Rent an appropriately sized buffer, too large to allocate for every snapshot, and ask for the answer. The size
            // is increased a little to allow for processes starting between the two calls, as the handle enumeration does
            // for the same reason. The buffer is pinned because each entry's name points back into it, so it must not be
            // moved while it is read.
            byte[] buffer = ArrayPool<byte>.Shared.Rent(GetProcessInformationBufferSize() * 5 / 4);
            try
            {
                using SafePinnedGCHandle pinnedBuffer = SafePinnedGCHandle.Alloc(buffer);
                _ = NativeMethods.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessInformation, pinnedBuffer, out _);

                // Walk the entries, which are chained by an offset to the next rather than laid out end to end.
                int entryOffset = 0;
                while (true)
                {
                    if (ReadEntry(pinnedBuffer, entryOffset, out uint nextEntryOffset) is SystemProcessInformation processInformation)
                    {
                        yield return processInformation;
                    }
                    if (nextEntryOffset is 0)
                    {
                        break;
                    }
                    entryOffset += (int)nextEntryOffset;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// Gets the command line the process was started with.
        /// </summary>
        /// <remarks>The process is opened to read it, which is refused where it is no longer the one described.</remarks>
        /// <returns>The command line the process was started with, or <see langword="null"/> if it has none, as the kernel's own
        /// processes have not, or nothing but white space.</returns>
        /// <exception cref="ArgumentException">Thrown if the process has gone, or a later process holds its identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not open the process, or it has begun exiting.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="Win32Exception">Thrown if the command line cannot be read, as an isolated process's cannot.</exception>
        /// <exception cref="BadImageFormatException">Thrown if the process has pointed its command line at an address that cannot
        /// be read from at all, such as one out of alignment.</exception>
        public string? GetCommandLine()
        {
            using ValueProcess process = ValueProcess.GetProcessBySystemProcessInformation(this);
            return process.GetCommandLine();
        }

        /// <summary>
        /// Tries to get the command line the process was started with.
        /// </summary>
        /// <param name="commandLine">When this returns <see langword="true"/>, the command line the process was started with.</param>
        /// <returns><see langword="true"/> if the command line was read; <see langword="false"/> if it has none, or for any of the
        /// failures <see cref="GetCommandLine()"/> describes.</returns>
        public bool TryGetCommandLine([NotNullWhen(true)] out string? commandLine)
        {
            try
            {
                commandLine = GetCommandLine();
                return commandLine is not null;
            }
            catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Gone, replaced, refused, or exiting.
                commandLine = null;
                return false;
            }
            catch (Win32Exception ex) when (ex.InnerException is NtStatusException ntStatusException && ntStatusException.NtStatus == NTSTATUS.STATUS_PARTIAL_COPY)
            {
                // None this caller can read.
                commandLine = null;
                return false;
            }
            catch (BadImageFormatException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: (int)WIN32_ERROR.ERROR_NOACCESS })
            {
                // Pointed somewhere nothing can read from.
                commandLine = null;
                return false;
            }
        }

        /// <summary>
        /// Gets the file path of the process's image.
        /// </summary>
        /// <remarks>The process is opened to read it, which is refused where it is no longer the one described.</remarks>
        /// <returns>The full path of the process's image.</returns>
        /// <exception cref="ArgumentException">Thrown if the process has gone, or a later process holds its identifier.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if this caller may not open the process.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the process has exited.</exception>
        /// <exception cref="AggregateException">Thrown if no method of reading the path succeeded, as none does for the kernel's own processes.</exception>
        public FileInfo GetFilePath()
        {
            using ValueProcess process = ValueProcess.GetProcessBySystemProcessInformation(this);
            return process.GetFilePath();
        }

        /// <summary>
        /// Tries to get the file path of the process's image.
        /// </summary>
        /// <param name="filePath">When this returns <see langword="true"/>, the full path of the process's image.</param>
        /// <returns><see langword="true"/> if the path was read; <see langword="false"/> for any of the failures
        /// <see cref="GetFilePath()"/> describes.</returns>
        public bool TryGetFilePath([NotNullWhen(true)] out FileInfo? filePath)
        {
            try
            {
                filePath = GetFilePath();
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or InvalidOperationException or AggregateException)
            {
                filePath = null;
                return false;
            }
        }

        /// <summary>
        /// Creates a new instance of the <see cref="SystemProcessInformation"/> class from the given <see cref="SYSTEM_PROCESS_INFORMATION"/> structure.
        /// </summary>
        /// <param name="systemProcessInformation">The <see cref="SYSTEM_PROCESS_INFORMATION"/> structure to create the instance from.</param>
        private SystemProcessInformation(in SYSTEM_PROCESS_INFORMATION systemProcessInformation)
        {
            ProcessId = (uint)systemProcessInformation.UniqueProcessId;
            // A process can be named with white space alone.
            ProcessName = systemProcessInformation.ImageName.ToExactString();
            if (ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                ProcessName = Path.GetFileNameWithoutExtension(ProcessName);
            }
            ParentProcessId = (uint)systemProcessInformation.InheritedFromUniqueProcessId;
            SessionId = systemProcessInformation.SessionId;
            CreateTimeUtc = DateTime.FromFileTimeUtc(systemProcessInformation.CreateTime);
        }

        /// <summary>
        /// Gets the process's identifier.
        /// </summary>
        /// <remarks>Windows gives an identifier out again once the process holding it has gone, so this names the process only
        /// together with <see cref="CreateTime"/>.</remarks>
        public uint ProcessId { get; }

        /// <summary>
        /// Gets the file name of the process's image, without its path or a .exe extension.
        /// </summary>
        /// <remarks>Trimmed of its extension so that this reads as <see cref="System.Diagnostics.Process.ProcessName"/>
        /// does, which is what the process definitions were written against.</remarks>
        public string ProcessName { get; }

        /// <summary>
        /// Gets the identifier of the process that created this one, which may since have been given to another.
        /// </summary>
        public uint ParentProcessId { get; }

        /// <summary>
        /// Gets the terminal services session the process belongs to.
        /// </summary>
        public uint SessionId { get; }

        /// <summary>
        /// Gets when the process started, in local time.
        /// </summary>
        /// <remarks>Converted each time it is read, so that it agrees with a time converted alongside it after the machine's
        /// zone has changed.</remarks>
        public DateTime CreateTime => CreateTimeUtc.ToLocalTime();

        /// <summary>
        /// Gets when the process started, in UTC, which is what tells it apart from a later process given its identifier.
        /// </summary>
        /// <remarks>Compared in UTC, as a local time read before the machine's zone changes differs from one read after.</remarks>
        internal DateTime CreateTimeUtc { get; }
    }
}
