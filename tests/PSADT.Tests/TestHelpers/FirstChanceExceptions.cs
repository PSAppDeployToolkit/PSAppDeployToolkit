using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Records the exceptions a call raises, whether or not they are caught, which is how a test shows that work was skipped
    /// rather than tried and its failure passed over.
    /// </summary>
    internal static class FirstChanceExceptions
    {
        /// <summary>
        /// Makes the given call, recording each exception raised on this thread while it runs.
        /// </summary>
        /// <typeparam name="T">The type of what the call returns.</typeparam>
        /// <param name="call">The call to make.</param>
        /// <param name="thrown">Where each exception is recorded, by its type and message.</param>
        /// <returns>What the call returned.</returns>
        public static T Record<T>(Func<T> call, List<string> thrown)
        {
            List<Exception> exceptions = [];
            try
            {
                return Record(call, exceptions);
            }
            finally
            {
                thrown.AddRange(exceptions.ConvertAll(static exception => $"{exception.GetType().Name}: {exception.Message}"));
            }
        }

        /// <summary>
        /// Makes the given call, keeping each exception raised on this thread while it runs.
        /// </summary>
        /// <typeparam name="T">The type of what the call returns.</typeparam>
        /// <param name="call">The call to make.</param>
        /// <param name="thrown">Where each exception is kept, in the order raised.</param>
        /// <returns>What the call returned.</returns>
        public static T Record<T>(Func<T> call, List<Exception> thrown)
        {
            int threadId = Environment.CurrentManagedThreadId;
            void RecordException(object? sender, FirstChanceExceptionEventArgs e)
            {
                if (Environment.CurrentManagedThreadId == threadId)
                {
                    thrown.Add(e.Exception);
                }
            }

            AppDomain.CurrentDomain.FirstChanceException += RecordException;
            try
            {
                return call();
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= RecordException;
            }
        }
    }
}
