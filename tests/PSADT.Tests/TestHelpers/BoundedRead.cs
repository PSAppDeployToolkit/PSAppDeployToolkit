using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Reads a child process's output with a bound on the wait, so that a child that never writes fails the test rather than
    /// stalling the run.
    /// </summary>
    /// <remarks>
    /// .NET Framework's <see cref="StreamReader.ReadLineAsync()"/> takes no token, so the polyfill that takes one checks it only on
    /// entry, and a read waiting on a silent child would otherwise never end there.
    /// </remarks>
    internal static class BoundedRead
    {
        /// <summary>
        /// Reads a line, failing the test if none comes within thirty seconds.
        /// </summary>
        /// <param name="reader">The output to read from.</param>
        /// <returns>The line, or <see langword="null"/> if the output ended first.</returns>
        public static async Task<string?> LineAsync(StreamReader reader)
        {
            Task<string?> reading = reader.ReadLineAsync(TestContext.Current.CancellationToken).AsTask();
            Task finished = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ConfigureAwait(false);
            Assert.True(ReferenceEquals(finished, reading), "Nothing was read within thirty seconds.");
            return await reading.ConfigureAwait(false);
        }
    }
}
