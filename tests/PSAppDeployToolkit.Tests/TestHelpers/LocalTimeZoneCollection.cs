using PSADT.PowerShellTestFixture;
using Xunit;

namespace PSAppDeployToolkit.Tests.TestHelpers
{
    /// <summary>
    /// The collection every test that moves this process's cached local time zone belongs to.
    /// </summary>
    /// <remarks>
    /// The zone is cached once for the whole process, so a test that moves it moves it for every test running at the
    /// same time. Parallelisation is turned off for this collection alone, so its tests run by themselves once the rest
    /// have finished. It carries a PowerShell engine of its own for the tests that open a session.
    /// </remarks>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class LocalTimeZoneCollection : ICollectionFixture<PowerShellFixture>
    {
        /// <summary>
        /// The collection's name, for <see cref="CollectionAttribute"/>.
        /// </summary>
        public const string Name = "LocalTimeZone";
    }
}
