using System;
using System.IO;
using System.Runtime.ExceptionServices;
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
        /// <exception cref="UnauthorizedAccessException">Thrown if another account made the lock and keeps this one out.</exception>
        /// <exception cref="IOException">Thrown if Windows can't make or open the lock.</exception>
        /// <exception cref="WaitHandleCannotBeOpenedException">Thrown if something other than a mutex has the lock's name.</exception>
        internal static CrossRunLock Take(string name)
        {
            CrossRunLock? taken = new(name);
            try
            {
                taken.holder.Start();
                taken.ready.Wait(TestContext.Current.CancellationToken);
                if (taken.failure is not null)
                {
                    ExceptionDispatchInfo.Capture(taken.failure).Throw();
                }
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
            // Take raises a failure to open the lock on the test's own thread.
            using Mutex? mutex = Open();
            if (mutex is null)
            {
                ready.Set();
                return;
            }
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
        /// Opens the lock's mutex, keeping a failure to open it for <see cref="Take"/>.
        /// </summary>
        /// <returns>The mutex, or <see langword="null"/> if it could not be opened.</returns>
        private Mutex? Open()
        {
            try
            {
                return new(initiallyOwned: false, name);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
            {
                failure = ex;
                return null;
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

        /// <summary>
        /// The failure to make or open the lock, read once <see cref="ready"/> is set.
        /// </summary>
        private Exception? failure;
    }
}
