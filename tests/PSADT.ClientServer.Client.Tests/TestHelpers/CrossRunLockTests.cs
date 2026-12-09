using System;
using System.Globalization;
using System.Threading;
using Xunit;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// Tests the lock that test runs going at once take turns over.
    /// </summary>
    /// <remarks>Each lock is named for the test alone, and other runs are stood in for by threads of their own.</remarks>
    public sealed class CrossRunLockTests
    {
        /// <summary>
        /// Verifies that a taken lock keeps other runs out until it is disposed.
        /// </summary>
        [Fact]
        public void Take_HoldsTheLockUntilDisposed()
        {
            // Arrange
            string name = NewLockName();

            // Act
            bool takenWhileHeld;
            using (CrossRunLock.Take(name))
            {
                takenWhileHeld = CanTake(name);
            }

            // Assert
            Assert.False(takenWhileHeld);
            Assert.True(CanTake(name));
        }

        /// <summary>
        /// Verifies that a lock a killed run left held is taken as it stands.
        /// </summary>
        [Fact]
        public void Take_TakesALockAKilledRunLeftHeld()
        {
            // Arrange: a thread that ends while holding a mutex abandons it
            string name = NewLockName();
            using Mutex abandoned = new(initiallyOwned: false, name);
            Thread abandoner = new(() => _ = abandoned.WaitOne());
            abandoner.Start();
            abandoner.Join();

            // Act
            bool takenWhileHeld;
            using (CrossRunLock.Take(name))
            {
                takenWhileHeld = CanTake(name);
            }

            // Assert
            Assert.False(takenWhileHeld);
        }

        /// <summary>
        /// Verifies that a failure to open the lock reaches the caller rather than ending the host.
        /// </summary>
        /// <remarks>An event already holding the name keeps a mutex from being made.</remarks>
        [Fact]
        public void Take_RaisesAFailureToOpenTheLock()
        {
            // Arrange
            string name = NewLockName();
            using EventWaitHandle squatter = new(initialState: false, EventResetMode.ManualReset, name);

            // Act & Assert
            _ = Assert.Throws<WaitHandleCannotBeOpenedException>(() => { using CrossRunLock taken = CrossRunLock.Take(name); });
        }

        /// <summary>
        /// Determines whether another thread can take the named lock within a second.
        /// </summary>
        /// <param name="name">The lock's name.</param>
        /// <returns><see langword="true"/> if it can; otherwise, <see langword="false"/>.</returns>
        private static bool CanTake(string name)
        {
            bool taken = false;
            Thread other = new(() =>
            {
                using Mutex mutex = new(initiallyOwned: false, name);
                try
                {
                    taken = mutex.WaitOne(TimeSpan.FromSeconds(1));
                }
                catch (AbandonedMutexException)
                {
                    // Abandoned means taken all the same.
                    taken = true;
                }
                if (taken)
                {
                    mutex.ReleaseMutex();
                }
            });
            other.Start();
            other.Join();
            return taken;
        }

        /// <summary>
        /// Makes a lock name no other test or run uses.
        /// </summary>
        /// <returns>The name.</returns>
        private static string NewLockName()
        {
            return $@"Global\PSADT.Tests.Lock.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
        }
    }
}
