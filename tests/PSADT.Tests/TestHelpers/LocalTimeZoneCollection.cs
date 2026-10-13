using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// The collection every test that moves this process's cached local time zone belongs to.
    /// </summary>
    /// <remarks>
    /// The zone is cached once for the whole process, so a test that moves it moves it for every test running at the
    /// same time, and any of those comparing a local time read before the move with one read after would fail for no
    /// fault of its own. Parallelisation is turned off for this collection alone, so its tests run by themselves once
    /// the rest have finished, which costs the suite only their own few seconds.
    /// </remarks>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class LocalTimeZoneCollection
    {
        /// <summary>
        /// The collection's name, for <see cref="CollectionAttribute"/>.
        /// </summary>
        public const string Name = "LocalTimeZone";
    }
}
