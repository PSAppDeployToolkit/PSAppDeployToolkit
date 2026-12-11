using Xunit;

namespace PSADT.Invoke.Tests.TestHelpers
{
    /// <summary>
    /// The collection for tests whose launches inherit handles, and the test that holds one open.
    /// </summary>
    /// <remarks>A launch that inherits handles takes a copy of the one the check holds.</remarks>
    [CollectionDefinition(Name)]
    public sealed class InheritedHandleCollection
    {
        /// <summary>
        /// The collection's name, for <see cref="CollectionAttribute"/>.
        /// </summary>
        public const string Name = "InheritedHandle";
    }
}
