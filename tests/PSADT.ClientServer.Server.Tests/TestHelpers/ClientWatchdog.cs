using System;
using System.Reflection;
using System.Threading;

namespace PSADT.ClientServer.Server.Tests.TestHelpers
{
    /// <summary>
    /// Ends a real client that a test is still using once its time is up.
    /// </summary>
    /// <remarks>Every wait on the client then ends, so a hung client fails its test rather than hanging the run. Declare it
    /// before the instance it watches, so it outlasts the instance's disposal.</remarks>
    internal sealed class ClientWatchdog : IDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ClientWatchdog"/> class, giving a test two minutes.
        /// </summary>
        internal ClientWatchdog() : this(TimeSpan.FromMinutes(2))
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientWatchdog"/> class.
        /// </summary>
        /// <param name="timeout">How long the test may use its client.</param>
        internal ClientWatchdog(TimeSpan timeout)
        {
            expiry = new(timeout);
        }

        /// <summary>
        /// Watches an instance, ending its client once the time is up.
        /// </summary>
        /// <param name="instance">The instance to watch.</param>
        /// <returns>The instance, for its test to dispose of.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the instance no longer keeps its client's cancellation where this looks.</exception>
        internal ServerInstance Watch(ServerInstance instance)
        {
            CancellationTokenSource client = ClientCancellation.GetValue(instance) as CancellationTokenSource ?? throw new InvalidOperationException("The instance no longer keeps its client's cancellation in _clientProcessCts.");
            registration.Dispose();
            registration = expiry.Token.Register(static state => EndClient((CancellationTokenSource)state!), client);
            return instance;
        }

        /// <summary>
        /// Stops watching.
        /// </summary>
        public void Dispose()
        {
            registration.Dispose();
            expiry.Dispose();
        }

        /// <summary>
        /// Ends a client by cancelling the token its launch was given.
        /// </summary>
        /// <param name="client">The client's cancellation.</param>
        private static void EndClient(CancellationTokenSource client)
        {
            try
            {
                client.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The test has finished with its client.
            }
        }

        /// <summary>
        /// The registration that ends the watched client.
        /// </summary>
        private CancellationTokenRegistration registration;

        /// <summary>
        /// The field holding an instance's cancellation for its client.
        /// </summary>
        private static readonly FieldInfo ClientCancellation = typeof(ServerInstance).GetField("_clientProcessCts", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("ServerInstance no longer has a _clientProcessCts field.");

        /// <summary>
        /// Cancelled once the test's time is up.
        /// </summary>
        private readonly CancellationTokenSource expiry;
    }
}
