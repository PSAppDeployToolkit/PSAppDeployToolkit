using System;
using System.Threading.Tasks;

namespace PSADT.ClientServer.Server.Tests.TestHelpers
{
    /// <summary>
    /// Presents a call that returns a task as an action that drops the task.
    /// </summary>
    /// <remarks>
    /// Handed to <c language="csharp">Assert.Throws</c>, only an exception thrown before a task exists fails or passes the
    /// assertion. A faulted task is dropped unread.
    /// </remarks>
    internal static class SynchronousCall
    {
        /// <summary>
        /// Wraps a call that returns a task as an action.
        /// </summary>
        /// <param name="call">The call to make.</param>
        /// <returns>An action that makes the call and drops the task it returns.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0134:Observe result of async calls", Justification = "Dropping the task is the point. The tests using this assert that the exception arrives before a task does.")]
        internal static Action Of(Func<Task> call)
        {
            return () => _ = call();
        }
    }
}
