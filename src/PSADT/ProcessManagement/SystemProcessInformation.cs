using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Describes a process as the kernel described it in one answer to a SystemProcessInformation query.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
    internal sealed record class SystemProcessInformation
    {
        /// <summary>
        /// Describes every process on the machine, as the kernel described them all in one answer.
        /// </summary>
        /// <remarks>Used in place of <see cref="Process.GetProcesses()"/> where the creation time is wanted alongside
        /// the identifier. The framework reads that field and throws it away, and <see cref="Process.StartTime"/> goes
        /// back for it by opening the process, by which time the identifier it opens by may belong to another process.
        /// Taken from here the two arrive together, so a caller can tell the process it opened from the one described.</remarks>
        /// <returns>Every process the kernel reported except the idle process, which has no image and an identifier of zero.</returns>
        internal static ReadOnlyCollection<SystemProcessInformation> Get()
        {
            // Internal yielding implementation, so that the collection can be built from it without exposing the enumerator to callers.
            static IEnumerable<SystemProcessInformation> GetImpl()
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
                    if (entry.UniqueProcessId <= 0)
                    {
                        return null;
                    }
                    string imageName = entry.ImageName.ToManagedString();
                    if (imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        imageName = Path.GetFileNameWithoutExtension(imageName);
                    }
                    return new(entry.UniqueProcessId, imageName, DateTime.FromFileTime(entry.CreateTime));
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
            return new([.. GetImpl()]);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="SystemProcessInformation"/> class with the specified process ID, name, and creation time.
        /// </summary>
        /// <param name="processId">The process's identifier.</param>
        /// <param name="processName">The process's name, without the extension its image carries.</param>
        /// <param name="creationTime">When the process started, as a file time.</param>
        private SystemProcessInformation(nint processId, string processName, DateTime creationTime)
        {
            ProcessId = (uint)processId;
            ProcessName = processName;
            CreationTime = creationTime;
        }

        /// <summary>
        /// Gets the process's identifier.
        /// </summary>
        internal readonly uint ProcessId;

        /// <summary>
        /// Gets the process's name, without the extension its image carries.
        /// </summary>
        /// <remarks>Trimmed of its extension so that this reads as <see cref="Process.ProcessName"/>
        /// does, which is what the process definitions were written against.</remarks>
        internal readonly string ProcessName;

        /// <summary>
        /// Gets when the process started.
        /// </summary>
        internal readonly DateTime CreationTime;
    }
}
