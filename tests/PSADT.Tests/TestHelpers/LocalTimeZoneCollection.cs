using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// The collection every test that moves this process's cached local time zone belongs to.
    /// </summary>
    /// <remarks>
    /// The zone is cached once for the whole process. A test that moves it moves it for every test running then. This
    /// collection's tests run by themselves once the rest have finished.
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
