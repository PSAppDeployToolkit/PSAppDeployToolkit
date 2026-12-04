using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// The collection every test that hooks a native export belongs to.
    /// </summary>
    /// <remarks>
    /// A <see cref="NativeExportHook"/> rewrites code every thread in the process runs, so a test running alongside
    /// one would get the stand-in's answers instead of Windows'. Disabling parallelisation runs this collection on
    /// its own once the parallel ones have finished.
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
