using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// The collection every test that disables a privilege on this process's own token belongs to.
    /// </summary>
    /// <remarks>
    /// The token is the whole process's, so a test that disables a privilege disables it for every test running at the
    /// same time. Parallelisation is turned off for this collection alone, so its tests run by themselves once the rest
    /// have finished.
    /// </remarks>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ProcessTokenCollection
    {
        /// <summary>
        /// The collection's name, for <see cref="CollectionAttribute"/>.
        /// </summary>
        public const string Name = "ProcessToken";
    }
}
