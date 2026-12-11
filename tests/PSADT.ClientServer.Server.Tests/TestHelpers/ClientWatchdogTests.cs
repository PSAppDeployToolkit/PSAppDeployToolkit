using System;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using PSADT.Foundation;
using Xunit;

namespace PSADT.ClientServer.Server.Tests.TestHelpers
{
    /// <summary>
    /// Tests the watchdog that ends a real client a test is still using.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "RCS1046:Add suffix 'Async' to asynchronous method name", Justification = "Test names describe the scenario under test; the async suffix would obscure them.")]
    public sealed class ClientWatchdogTests
    {
        /// <summary>
        /// Verifies that a watched instance's client is cancelled once the time is up.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Watch_EndsTheClientOnceTheTimeIsUp()
        {
            // Arrange
            await using ServerInstance instance = new(new RunAsActiveUser(new NTAccount(@"CONTOSO\jbloggs"), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null), sessionId: 3, isLocalAdmin: true));
            CancellationTokenSource client = Assert.IsType<CancellationTokenSource>(typeof(ServerInstance).GetField("_clientProcessCts", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance));

            // Act: the watch ends the client, then reports it once disposed of
            bool ended = false;
            TimeoutException failure = await Assert.ThrowsAsync<TimeoutException>(async () =>
            {
                ClientWatchdog watchdog = ClientWatchdog.Watch(instance, TimeSpan.FromMilliseconds(50));
                await using (watchdog.ConfigureAwait(true))
                {
                    ended = client.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
                }
            }).ConfigureAwait(true);

            // Assert
            Assert.True(ended);
            Assert.Equal("The client was still in use when its time was up.", failure.Message);
        }

        /// <summary>
        /// Verifies that a watch disposed of in time disposes of its instance quietly.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task DisposeAsync_DisposesOfTheInstanceInTime()
        {
            // Arrange
            await using ServerInstance instance = new(new RunAsActiveUser(new NTAccount(@"CONTOSO\jbloggs"), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null), sessionId: 3, isLocalAdmin: true));

            // Act
            await ClientWatchdog.Watch(instance).DisposeAsync().ConfigureAwait(true);

            // Assert
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => instance.OpenAsync().AsTask()).ConfigureAwait(true);
        }
    }
}
