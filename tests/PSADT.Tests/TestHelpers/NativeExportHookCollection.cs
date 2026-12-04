using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// The collection every test that hooks a native export or redirects the local machine hive belongs to.
    /// </summary>
    /// <remarks>
    /// A <see cref="NativeExportHook"/> rewrites code every thread in the process runs, and
    /// <see cref="RedirectedLocalMachine"/> hides the real hive from all of them, so a test running alongside either
    /// would get the stand-in's answers instead of Windows'. Disabling parallelisation runs this collection on its own
    /// once the parallel ones have finished.
    /// </remarks>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class NativeExportHookCollection
    {
        /// <summary>
        /// The collection's name, for <see cref="CollectionAttribute"/>.
        /// </summary>
        public const string Name = "NativeExportHook";
    }
}
