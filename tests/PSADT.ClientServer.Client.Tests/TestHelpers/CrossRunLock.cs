using System;
using System.Threading;
using Xunit;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// A named lock that test runs going at once take turns over, the same one the Pester tests take.
    /// </summary>
    /// <remarks>
    /// A mutex belongs to the thread that took it, and an awaiting test can carry on from another. A thread of its own
    /// therefore takes the lock, holds it and lets it go. A lock a killed run left held is taken as it stands.
    /// </remarks>
    internal sealed class CrossRunLock : IDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="CrossRunLock"/> class, not yet taken.
        /// </summary>
        /// <param name="name">The lock's name.</param>
        private CrossRunLock(string name)
        {
            this.name = name;
            holder = new(Hold) { IsBackground = true };
        }

        /// <summary>
        /// Waits for the named lock and takes it.
        /// </summary>
        /// <param name="name">The lock's name, as the Pester tests give it.</param>
        /// <returns>The taken lock, which lets it go when disposed.</returns>
        /// <exception cref="TimeoutException">Thrown if another run held the lock for more than five minutes.</exception>
        internal static CrossRunLock Take(string name)
        {
            CrossRunLock? taken = new(name);
            try
            {
                taken.holder.Start();
                taken.ready.Wait(TestContext.Current.CancellationToken);
                if (!taken.held)
                {
                    throw new TimeoutException($"Another test run held the lock [{name}] for more than five minutes.");
                }
                CrossRunLock result = taken;
                taken = null;
                return result;
            }
            finally
            {
                taken?.Dispose();
            }
        }

        /// <summary>
        /// Lets the lock go, and waits for its thread to end.
        /// </summary>
        public void Dispose()
        {
            release.Set();
            holder.Join();
            release.Dispose();
            ready.Dispose();
        }

        /// <summary>
        /// Takes the lock, holds it until disposal, then lets it go.
        /// </summary>
        private void Hold()
        {
            using Mutex mutex = new(initiallyOwned: false, name);
            try
            {
                held = mutex.WaitOne(TimeSpan.FromMinutes(5));
            }
            catch (AbandonedMutexException)
            {
                // A run that was killed left it held, and it is now this one's.
                held = true;
            }
            ready.Set();
            if (held)
            {
                // A cancelled wait would leave the lock held.
                release.Wait(CancellationToken.None);
                mutex.ReleaseMutex();
            }
        }

        /// <summary>
        /// The lock's name.
        /// </summary>
        private readonly string name;

        /// <summary>
        /// The thread that takes, holds and lets go of the lock.
        /// </summary>
        private readonly Thread holder;

        /// <summary>
        /// Set once the thread has the lock or has given up on it.
        /// </summary>
        private readonly ManualResetEventSlim ready = new();

        /// <summary>
        /// Set when the lock is to be let go.
        /// </summary>
        private readonly ManualResetEventSlim release = new();

        /// <summary>
        /// Whether the thread took the lock, read once <see cref="ready"/> is set.
        /// </summary>
        private bool held;
    }
}
