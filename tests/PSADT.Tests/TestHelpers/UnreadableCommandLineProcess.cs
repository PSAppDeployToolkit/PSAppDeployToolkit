using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Win32;
using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// A Windows PowerShell that has pointed its own command line at memory nothing can read, ended when the test is done
    /// with it, or by <see cref="HelperProcessJob"/> once the test host has gone.
    /// </summary>
    /// <remarks>The kernel answers that only part of it could be copied, as it does for an isolated process.</remarks>
    internal sealed class UnreadableCommandLineProcess : IDisposable
    {
        /// <summary>
        /// Takes ownership of a started process.
        /// </summary>
        /// <param name="process">The Windows PowerShell process.</param>
        private UnreadableCommandLineProcess(Process process)
        {
            Process = process;
        }

        /// <summary>
        /// The Windows PowerShell process.
        /// </summary>
        public Process Process { get; }

        /// <summary>
        /// Starts the Windows PowerShell, and waits for it to say it has pointed its command line elsewhere.
        /// </summary>
        /// <returns>The running process.</returns>
        /// <exception cref="InvalidOperationException">Thrown if Windows PowerShell could not be started.</exception>
        public static async Task<UnreadableCommandLineProcess> StartAsync()
        {
            ProcessStartInfo startInfo = new(Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(Script))}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // Module paths inherited from PowerShell 7 can break Windows PowerShell, and nothing here needs a module.
            startInfo.EnvironmentVariables.Remove("PSModulePath");
            UnreadableCommandLineProcess? started = new(Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start [{startInfo.FileName}]."));
            try
            {
                HelperProcessJob.Add(started.Process.SafeHandle);
                Assert.Equal("ready", await started.Process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
                UnreadableCommandLineProcess process = started;
                started = null;
                return process;
            }
            finally
            {
                started?.Dispose();
            }
        }

        /// <summary>
        /// Ends the process and waits for it to go.
        /// </summary>
        public void Dispose()
        {
            // Not checked, as one already ended refuses to be ended again.
            _ = PInvoke.TerminateProcess(Process.SafeHandle, 1);
            _ = Process.WaitForExit(30_000);
            Process.Dispose();
        }

        /// <summary>
        /// Points the buffer of the command line in its own process parameters into the first page, which Windows never maps,
        /// then says so and waits to be ended.
        /// </summary>
        /// <remarks>The offsets are those of PEB.ProcessParameters and RTL_USER_PROCESS_PARAMETERS.CommandLine.Buffer at either
        /// pointer size. The call to find the PEB is emitted rather than compiled, so nothing is written to disk.</remarks>
        private const string Script = "$type = [AppDomain]::CurrentDomain.DefineDynamicAssembly([Reflection.AssemblyName]::new('PSADTCommandLine'), 'Run').DefineDynamicModule('PSADTCommandLine').DefineType('Peb', 'Public, Abstract, Sealed'); $type.DefinePInvokeMethod('RtlGetCurrentPeb', 'ntdll.dll', 'Public, Static, PinvokeImpl', 'Standard', [IntPtr], [Type[]]@(), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig'); $parameters = [Runtime.InteropServices.Marshal]::ReadIntPtr($type.CreateType()::RtlGetCurrentPeb(), 4 * [IntPtr]::Size); [Runtime.InteropServices.Marshal]::WriteIntPtr($parameters, 16 + 13 * [IntPtr]::Size, [IntPtr]16); [Console]::Out.WriteLine('ready'); Start-Sleep -Seconds 120";
    }
}
