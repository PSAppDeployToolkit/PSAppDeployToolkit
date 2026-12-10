using System;
using System.Reflection;
using System.Threading;

namespace PSADT.ClientServer.Server.Tests.TestHelpers
{
    /// <summary>
    /// Ends a real client that a test is still using once its time is up.
    /// </summary>
    /// <remarks>A hung client then fails its test rather than hanging the run. The timer runs until the instance is
    /// disposed of.</remarks>
    internal static class ClientWatchdog
    {
        /// <summary>
        /// Ends an instance's client after two minutes.
        /// </summary>
        /// <param name="instance">The instance to watch.</param>
        internal static void Watch(ServerInstance instance)
        {
            Watch(instance, TimeSpan.FromMinutes(2));
        }

        /// <summary>
        /// Ends an instance's client once the time given is up.
        /// </summary>
        /// <param name="instance">The instance to watch.</param>
        /// <param name="timeout">How long the test may use its client.</param>
        /// <exception cref="InvalidOperationException">Thrown if the instance no longer keeps its client's cancellation where this looks.</exception>
        internal static void Watch(ServerInstance instance, TimeSpan timeout)
        {
            // The instance's own cancellation ends its client.
            CancellationTokenSource client = ClientCancellation.GetValue(instance) as CancellationTokenSource ?? throw new InvalidOperationException("The instance no longer keeps its client's cancellation in _clientProcessCts.");
            client.CancelAfter(timeout);
        }

        /// <summary>
        /// The field holding an instance's cancellation for its client.
        /// </summary>
        private static readonly FieldInfo ClientCancellation = typeof(ServerInstance).GetField("_clientProcessCts", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("ServerInstance no longer has a _clientProcessCts field.");
    }
}
