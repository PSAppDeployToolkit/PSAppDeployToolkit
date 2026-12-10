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

            // Act
            ClientWatchdog.Watch(instance, TimeSpan.FromMilliseconds(50));
            bool ended = client.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));

            // Assert
            Assert.True(ended);
        }
    }
}
