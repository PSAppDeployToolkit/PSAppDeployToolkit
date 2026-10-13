namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// How an <see cref="EditedCommandLineProcess"/> edits its own command line.
    /// </summary>
    internal enum CommandLineEdit
    {
        /// <summary>
        /// Its length set to zero, as a program hiding a secret may, which the kernel answers as no command line at all.
        /// </summary>
        Emptied = 0,

        /// <summary>
        /// Its buffer pointed into the first page, which Windows never maps, so the kernel can copy only part of it, as it can of
        /// an isolated process's.
        /// </summary>
        Unmapped = 1,

        /// <summary>
        /// Its buffer pointed at the lowest address with the top bit set, above any user code may read, which the kernel refuses
        /// to read from at all.
        /// </summary>
        OutOfUserSpace = 2,

        /// <summary>
        /// Its buffer moved a byte past where it was, out of the alignment its characters need, which the kernel refuses to read
        /// from at all.
        /// </summary>
        Misaligned = 3,
    }
}
