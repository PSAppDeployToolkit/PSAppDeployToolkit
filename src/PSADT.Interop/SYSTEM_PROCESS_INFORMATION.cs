using System.Runtime.InteropServices;
using Windows.Win32.Foundation;

namespace PSADT.Interop
{
    /// <summary>
    /// One process in the answer to a SystemProcessInformation query.
    /// </summary>
    /// <remarks>
    /// Hand-written because the one the metadata describes is the sanitised shape the public header declares, which
    /// gives up on everything between NumberOfThreads and ImageName and calls it a reserved run of 48 bytes. CreateTime
    /// is in there, and it is the whole reason this is queried: it is what tells a process apart from a later one given
    /// its identifier, and it arrives here in the same answer as the identifier, which is what makes the pair worth
    /// anything.
    /// <para>
    /// The fields are declared rather than reached by arithmetic so that the two architectures lay themselves out. They
    /// agree as far as ImageName and part company after it, since a UNICODE_STRING is 8 bytes in a 32-bit process and
    /// 16 in a 64-bit one, putting UniqueProcessId at 0x44 in the one and 0x50 in the other. Laid out correctly this
    /// occupies 0xB8 bytes in a 32-bit process and 0x100 in a 64-bit one, which is asserted rather than assumed.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "These values are precisely as they're defined in the Win32 API.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct SYSTEM_PROCESS_INFORMATION
    {
        /// <summary>
        /// The offset from this entry to the next, or zero at the last.
        /// </summary>
        internal readonly uint NextEntryOffset;

        /// <summary>
        /// The number of threads in the process.
        /// </summary>
        internal readonly uint NumberOfThreads;

        /// <summary>
        /// The process's private working set, in bytes.
        /// </summary>
        internal readonly long WorkingSetPrivateSize;

        /// <summary>
        /// The number of hard page faults the process has taken.
        /// </summary>
        internal readonly uint HardFaultCount;

        /// <summary>
        /// The highest number of threads the process has had at once.
        /// </summary>
        internal readonly uint NumberOfThreadsHighWatermark;

        /// <summary>
        /// The cycles the process has been given.
        /// </summary>
        internal readonly ulong CycleTime;

        /// <summary>
        /// When the process started, as a file time.
        /// </summary>
        internal readonly long CreateTime;

        /// <summary>
        /// The time the process has spent in user mode.
        /// </summary>
        internal readonly long UserTime;

        /// <summary>
        /// The time the process has spent in kernel mode.
        /// </summary>
        internal readonly long KernelTime;

        /// <summary>
        /// The file name of the process's image, without its path.
        /// </summary>
        /// <remarks>Empty for the idle process, which has no image.</remarks>
        internal readonly UNICODE_STRING ImageName;

        /// <summary>
        /// The process's base scheduling priority.
        /// </summary>
        internal readonly int BasePriority;

        /// <summary>
        /// The process's identifier.
        /// </summary>
        internal readonly nint UniqueProcessId;

        /// <summary>
        /// The identifier of the process that created this one, which may since have been given to another.
        /// </summary>
        internal readonly nint InheritedFromUniqueProcessId;

        /// <summary>
        /// The number of handles the process holds.
        /// </summary>
        internal readonly uint HandleCount;

        /// <summary>
        /// The terminal services session the process belongs to.
        /// </summary>
        internal readonly uint SessionId;

        /// <summary>
        /// The address of the process's object, where the caller is allowed to be told it.
        /// </summary>
        internal readonly nuint UniqueProcessKey;

        /// <summary>
        /// The largest the process's virtual address space has been, in bytes.
        /// </summary>
        internal readonly nuint PeakVirtualSize;

        /// <summary>
        /// The size of the process's virtual address space, in bytes.
        /// </summary>
        internal readonly nuint VirtualSize;

        /// <summary>
        /// The number of page faults the process has taken.
        /// </summary>
        internal readonly uint PageFaultCount;

        /// <summary>
        /// The largest the process's working set has been, in bytes.
        /// </summary>
        internal readonly nuint PeakWorkingSetSize;

        /// <summary>
        /// The size of the process's working set, in bytes.
        /// </summary>
        internal readonly nuint WorkingSetSize;

        /// <summary>
        /// The most paged pool the process has been charged for, in bytes.
        /// </summary>
        internal readonly nuint QuotaPeakPagedPoolUsage;

        /// <summary>
        /// The paged pool the process is charged for, in bytes.
        /// </summary>
        internal readonly nuint QuotaPagedPoolUsage;

        /// <summary>
        /// The most non-paged pool the process has been charged for, in bytes.
        /// </summary>
        internal readonly nuint QuotaPeakNonPagedPoolUsage;

        /// <summary>
        /// The non-paged pool the process is charged for, in bytes.
        /// </summary>
        internal readonly nuint QuotaNonPagedPoolUsage;

        /// <summary>
        /// The page file space the process is charged for, in bytes.
        /// </summary>
        internal readonly nuint PagefileUsage;

        /// <summary>
        /// The most page file space the process has been charged for, in bytes.
        /// </summary>
        internal readonly nuint PeakPagefileUsage;

        /// <summary>
        /// The private memory committed to the process, in bytes, despite the name; Microsoft's documentation says pages.
        /// </summary>
        internal readonly nuint PrivatePageCount;

        /// <summary>
        /// The number of read operations the process has performed.
        /// </summary>
        internal readonly long ReadOperationCount;

        /// <summary>
        /// The number of write operations the process has performed.
        /// </summary>
        internal readonly long WriteOperationCount;

        /// <summary>
        /// The number of operations the process has performed that were neither reads nor writes.
        /// </summary>
        internal readonly long OtherOperationCount;

        /// <summary>
        /// The number of bytes the process has read.
        /// </summary>
        internal readonly long ReadTransferCount;

        /// <summary>
        /// The number of bytes the process has written.
        /// </summary>
        internal readonly long WriteTransferCount;

        /// <summary>
        /// The number of bytes the process has transferred other than by reading or writing.
        /// </summary>
        internal readonly long OtherTransferCount;
    }
}
