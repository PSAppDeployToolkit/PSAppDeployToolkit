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
            using ClientWatchdog watchdog = new(TimeSpan.FromMilliseconds(50));
            await using ServerInstance instance = watchdog.Watch(new(new RunAsActiveUser(new NTAccount(@"CONTOSO\jbloggs"), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null), sessionId: 3, isLocalAdmin: true)));
            CancellationTokenSource client = (CancellationTokenSource)(typeof(ServerInstance).GetField("_clientProcessCts", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance) ?? throw new InvalidOperationException("ServerInstance no longer has a _clientProcessCts field."));

            // Act
            bool ended = client.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));

            // Assert
            Assert.True(ended);
        }
    }
}
