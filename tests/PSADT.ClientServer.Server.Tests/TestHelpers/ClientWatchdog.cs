using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace PSADT.ClientServer.Server.Tests.TestHelpers
{
    /// <summary>
    /// Ends a real client that a test is still using once its time is up.
    /// </summary>
    /// <remarks>A hung client fails its test rather than hanging the run. Disposing of the watch disposes of the
    /// instance first. A client that hangs while closing fails too.</remarks>
    internal sealed class ClientWatchdog : IAsyncDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ClientWatchdog"/> class.
        /// </summary>
        /// <param name="instance">The instance to watch.</param>
        /// <param name="client">The instance's cancellation for its client.</param>
        /// <param name="timeout">How long the test may use its client.</param>
        private ClientWatchdog(ServerInstance instance, CancellationTokenSource client, TimeSpan timeout)
        {
            watched = instance;
            timeUp = new(timeout);

            // The client ends only once the time is marked as up.
            expiry = timeUp.Token.Register(() => EndClient(client));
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
            return new(instance, client, timeout);
        }

        /// <summary>
        /// Disposes of the instance, then fails if the time ran out first.
        /// </summary>
        /// <remarks>The instance forgives its ended client's exit code. A hang shows here instead.</remarks>
        /// <returns>A task that represents the asynchronous dispose operation.</returns>
        /// <exception cref="TimeoutException">Thrown if the client was still in use when its time was up.</exception>
        public async ValueTask DisposeAsync()
        {
            // Closing the client can hang as well.
            using (timeUp)
            {
                using (expiry)
                {
                    await watched.DisposeAsync().ConfigureAwait(false);
                }
                if (timeUp.IsCancellationRequested)
                {
                    throw new TimeoutException("The client was still in use when its time was up.");
                }
            }
        }

        /// <summary>
        /// Ends a client through its instance's cancellation.
        /// </summary>
        /// <param name="client">The instance's cancellation for its client.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls, even when the calling method must become async", Justification = "A cancellation registration's callback can't await.")]
        private static void EndClient(CancellationTokenSource client)
        {
            try
            {
                client.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The instance has already let its client go.
            }
        }

        /// <summary>
        /// The field holding an instance's cancellation for its client.
        /// </summary>
        private static readonly FieldInfo ClientCancellation = typeof(ServerInstance).GetField("_clientProcessCts", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("ServerInstance no longer has a _clientProcessCts field.");

        /// <summary>
        /// Ends the client once the time is up.
        /// </summary>
        private readonly CancellationTokenRegistration expiry;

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
