using System;
using System.Runtime.InteropServices;
using System.Threading;
using Xunit;

namespace PSADT.Interop.Tests.TestHelpers
{
    /// <summary>
    /// Runs actions on a desktop of their own, out of the user's sight.
    /// </summary>
    internal static class OwnDesktop
    {
        /// <summary>
        /// Runs an action on a thread attached to a desktop of this test's own, where no other window lives.
        /// </summary>
        /// <remarks>A thread with windows can't change desktops, so the action gets a thread of its own.</remarks>
        /// <param name="action">The action to run, which may make windows there.</param>
        internal static void Run(Action action)
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CloseDesktop(IntPtr hDesktop);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetThreadDesktop(IntPtr hDesktop);
            const uint GENERIC_ALL = 0x10000000;
            IntPtr desktop = CreateDesktopW($"PSADT.Interop.Tests.{Guid.NewGuid():N}", IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, desktop);
            try
            {
                Exception? failure = null;
                Thread thread = new(() => failure = SetThreadDesktop(desktop) is not 0 ? Record.Exception(action) : new InvalidOperationException("The thread could not join the test's desktop."))
                {
                    IsBackground = true,
                };
                thread.Start();
                Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The thread was still running after thirty seconds.");
                if (failure is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                }
            }
            finally
            {
                _ = CloseDesktop(desktop);
            }
        }
    }
}
