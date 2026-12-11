using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace PSADT.ClientServer.Server.Tests.TestHelpers
{
    /// <summary>
    /// Ends a real client that a test is still using once its time is up.
    /// </summary>
    /// <remarks>A hung client then fails its test rather than hanging the run. Disposing of the watch disposes of the
    /// instance first, so a client that hangs while closing fails too.</remarks>
    internal sealed class ClientWatchdog : IAsyncDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ClientWatchdog"/> class.
        /// </summary>
        /// <param name="instance">The instance to watch.</param>
        /// <param name="timeout">How long the test may use its client.</param>
        private ClientWatchdog(ServerInstance instance, TimeSpan timeout)
        {
            watched = instance;
            timeUp = new(timeout);
        }

        /// <summary>
        /// Ends an instance's client after two minutes.
        /// </summary>
        /// <param name="instance">The instance to watch.</param>
        /// <returns>The watch, to dispose of once the test is done.</returns>
        internal static ClientWatchdog Watch(ServerInstance instance)
        {
            return Watch(instance, TimeSpan.FromMinutes(2));
        }

        /// <summary>
        /// Ends an instance's client once the time given is up.
        /// </summary>
        /// <param name="instance">The instance to watch.</param>
        /// <param name="timeout">How long the test may use its client.</param>
        /// <returns>The watch, to dispose of once the test is done.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the instance no longer keeps its client's cancellation where this looks.</exception>
        internal static ClientWatchdog Watch(ServerInstance instance, TimeSpan timeout)
        {
            // The instance's own cancellation ends its client.
            CancellationTokenSource client = ClientCancellation.GetValue(instance) as CancellationTokenSource ?? throw new InvalidOperationException("The instance no longer keeps its client's cancellation in _clientProcessCts.");
            client.CancelAfter(timeout);
            return new(instance, timeout);
        }

        /// <summary>
        /// Disposes of the instance, then fails if the time ran out first.
        /// </summary>
        /// <remarks>The instance forgives the exit code its ended client leaves, so this is where a hang shows.</remarks>
        /// <returns>A task that represents the asynchronous dispose operation.</returns>
        /// <exception cref="TimeoutException">Thrown if the client was still in use when its time was up.</exception>
        public async ValueTask DisposeAsync()
        {
            // Closing the client can hang as well.
            using (timeUp)
            {
                await watched.DisposeAsync().ConfigureAwait(false);
                if (timeUp.IsCancellationRequested)
                {
                    throw new TimeoutException("The client was still in use when its time was up.");
                }
            }
        }

        /// <summary>
        /// The field holding an instance's cancellation for its client.
        /// </summary>
        private static readonly FieldInfo ClientCancellation = typeof(ServerInstance).GetField("_clientProcessCts", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("ServerInstance no longer has a _clientProcessCts field.");

        /// <summary>
        /// Marks the end of the time the test may use its client.
        /// </summary>
        private readonly CancellationTokenSource timeUp;

        /// <summary>
        /// The instance whose client is watched.
        /// </summary>
        private readonly ServerInstance watched;
    }
}
