namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// How an <see cref="EditedLoaderProcess"/> edits what its loader records for its own image.
    /// </summary>
    internal enum LoaderEdit
    {
        /// <summary>
        /// The image base its PEB records set to zero, which leaves no image for the loader to name.
        /// </summary>
        ImageBaseCleared = 0,

        /// <summary>
        /// The buffer of the loader's name for the image pointed into the first page, which Windows never maps, so it can be
        /// copied only in part, as a process's that has begun exiting can.
        /// </summary>
        NameUnmapped = 1,

        /// <summary>
        /// The buffer of the loader's name for the image pointed at the lowest address with the top bit set, above any user code
        /// may read, which cannot be read from at all.
        /// </summary>
        NameOutOfUserSpace = 2,

        /// <summary>
        /// PEB.Ldr pointed at a copy of the loader's data that lists no modules, as a process's does before its loader has listed
        /// any. The loader keeps its own.
        /// </summary>
        NoModulesListed = 3,

        /// <summary>
        /// PEB.Ldr pointed at a copy of the loader's data that lists ntdll ahead of the image, as a process's can while its loader
        /// is starting. The loader keeps its own.
        /// </summary>
        NtdllListedFirst = 4,
    }
}
