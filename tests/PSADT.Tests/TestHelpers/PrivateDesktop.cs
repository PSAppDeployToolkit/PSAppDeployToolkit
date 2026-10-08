using System;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Runs test bodies on a desktop of their own, which is never shown and holds no windows but theirs.
    /// </summary>
    /// <remarks>
    /// Each thread has its IME disabled first, since the text services otherwise add visible, unowned windows of
    /// their own to the desktop. A thread's windows are destroyed when it exits.
    /// </remarks>
    public static class PrivateDesktop
    {
        /// <summary>
        /// Runs each action on a thread of its own attached to one new desktop, and waits for them all to finish.
        /// </summary>
        /// <param name="actions">The actions to run alongside each other.</param>
        /// <exception cref="Win32Exception">Thrown if the desktop could not be created.</exception>
        /// <exception cref="TimeoutException">Thrown if an action did not finish within 30 seconds.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Everything an action can throw has to cross back to the calling thread, including assertion failures, so the catch is deliberately unfiltered and the exception is rethrown with its original stack trace.")]
        public static void Run(params Action[] actions)
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CloseDesktop(IntPtr hDesktop);
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetThreadDesktop(IntPtr hDesktop);
            [DllImport("imm32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int ImmDisableIME(uint idThread);
            const uint GENERIC_ALL = 0x10000000;

            ArgumentNullException.ThrowIfNull(actions);
            IntPtr desktop = CreateDesktopW($"PSADT.Tests.{Guid.NewGuid():N}", IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            if (desktop == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            try
            {
                ExceptionDispatchInfo?[] failures = new ExceptionDispatchInfo?[actions.Length];
                Thread[] threads = new Thread[actions.Length];
                for (int i = 0; i < actions.Length; i++)
                {
                    int index = i;
                    threads[index] = new(() =>
                    {
                        try
                        {
                            if (SetThreadDesktop(desktop) is 0)
                            {
                                throw new Win32Exception();
                            }
                            if (ImmDisableIME(0) is 0)
                            {
                                throw new InvalidOperationException("The IME could not be disabled for the thread.");
                            }
                            actions[index]();
                        }
                        catch (Exception ex)
                        {
                            failures[index] = ExceptionDispatchInfo.Capture(ex);
                        }
                    })
                    {
                        IsBackground = true,
                    };
                    threads[index].Start();
                }

                // In the background and waited on for a time, so an action that hangs fails its test rather than holding the host open.
                foreach (Thread thread in threads)
                {
                    if (!thread.Join(TimeSpan.FromSeconds(30)))
                    {
                        throw new TimeoutException("An action on the private desktop did not finish within 30 seconds.");
                    }
                }
                foreach (ExceptionDispatchInfo? failure in failures)
                {
                    failure?.Throw();
                }
            }
            finally
            {
                _ = CloseDesktop(desktop);
            }
        }
    }
}
