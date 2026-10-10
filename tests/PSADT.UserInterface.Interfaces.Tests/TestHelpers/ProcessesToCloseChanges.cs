using System;
using PSADT.ProcessManagement;

namespace PSADT.UserInterface.Interfaces.Tests.TestHelpers
{
    /// <summary>
    /// Hands a close-applications dialog the changes its process service raises, from the calling thread, as the service's
    /// polling thread does.
    /// </summary>
    /// <remarks>
    /// The change is built by reflection, as its type is internal to the assembly that raises it, and handed to the handler
    /// both the Classic and the Fluent dialog subscribe to the service with.
    /// </remarks>
    internal static class ProcessesToCloseChanges
    {
        /// <summary>
        /// Raises the change the service raises once nothing is left to close.
        /// </summary>
        /// <param name="dialog">The Classic or Fluent close-applications dialog to raise it on.</param>
        public static void RaiseNothingLeft(object dialog)
        {
            Type changeType = typeof(ProcessToClose).Assembly.GetType("PSADT.ProcessManagement.ProcessesToCloseChangedEventArgs", throwOnError: true);
            NonPublic.Call(dialog, "RunningProcessService_ProcessesToCloseChanged", arguments: [null, Activator.CreateInstance(changeType, [Array.Empty<ProcessToClose>()])]);
        }
    }
}
