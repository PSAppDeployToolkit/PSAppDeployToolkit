using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Describes a process as the kernel described it in one answer to a SystemProcessInformation query.
    /// </summary>
    /// <remarks>Only what stays fixed for the life of the process is kept, so that an entry never goes stale.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
    internal sealed record class SystemProcessInformation
    {
        /// <summary>
        /// Describes every process on the machine, as the kernel described them all in one answer.
        /// </summary>
        /// <remarks>Used in place of <see cref="System.Diagnostics.Process.GetProcesses()"/> where the creation time is wanted alongside
        /// the identifier. The framework reads that field and throws it away, and <see cref="System.Diagnostics.Process.StartTime"/> goes
        /// back for it by opening the process, by which time the identifier it opens by may belong to another process.
        /// Taken from here the two arrive together, so a caller can tell the process it opened from the one described.</remarks>
        /// <returns>Every process the kernel reported except the idle process, which has no image and an identifier of zero.</returns>
        internal static IEnumerable<SystemProcessInformation> Get()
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
        /// Creates a new instance of the <see cref="SystemProcessInformation"/> class from the given <see cref="SYSTEM_PROCESS_INFORMATION"/> structure.
        /// </summary>
        /// <param name="systemProcessInformation">The <see cref="SYSTEM_PROCESS_INFORMATION"/> structure to create the instance from.</param>
        private SystemProcessInformation(in SYSTEM_PROCESS_INFORMATION systemProcessInformation)
        {
            CreateTime = DateTime.FromFileTime(systemProcessInformation.CreateTime);
            ProcessName = systemProcessInformation.ImageName.ToManagedString();
            if (ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                ProcessName = Path.GetFileNameWithoutExtension(ProcessName);
            }
            ProcessId = systemProcessInformation.UniqueProcessId;
            InheritedFromProcessId = systemProcessInformation.InheritedFromUniqueProcessId;
            SessionId = systemProcessInformation.SessionId;
        }

        /// <summary>
        /// When the process started, as a file time.
        /// </summary>
        internal readonly DateTime CreateTime;

        /// <summary>
        /// The file name of the process's image, without its path or a .exe extension.
        /// </summary>
        /// <remarks>Trimmed of its extension so that this reads as <see cref="System.Diagnostics.Process.ProcessName"/>
        /// does, which is what the process definitions were written against.</remarks>
        internal readonly string ProcessName;

        /// <summary>
        /// The process's identifier.
        /// </summary>
        internal readonly nint ProcessId;

        /// <summary>
        /// The identifier of the process that created this one, which may since have been given to another.
        /// </summary>
        internal readonly nint InheritedFromProcessId;

        /// <summary>
        /// The terminal services session the process belongs to.
        /// </summary>
        internal readonly uint SessionId;
    }
}
