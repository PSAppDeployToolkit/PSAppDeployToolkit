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
    /// A Windows PowerShell that has edited its own command line, ended when the test is done with it, or by
    /// <see cref="HelperProcessJob"/> once the test host has gone.
    /// </summary>
    /// <remarks>Each edits its own process parameters, so nothing is written to another process.</remarks>
    internal sealed class EditedCommandLineProcess : IDisposable
    {
        /// <summary>
        /// Takes ownership of a started process.
        /// </summary>
        /// <param name="process">The Windows PowerShell process.</param>
        private EditedCommandLineProcess(Process process)
        {
            Process = process;
        }

        /// <summary>
        /// The Windows PowerShell process.
        /// </summary>
        public Process Process { get; }

        /// <summary>
        /// Starts the Windows PowerShell, and waits for it to say it has edited its command line.
        /// </summary>
        /// <param name="edit">The edit to make.</param>
        /// <returns>The running process.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if the edit is not one of those defined.</exception>
        /// <exception cref="InvalidOperationException">Thrown if Windows PowerShell could not be started.</exception>
        public static async Task<EditedCommandLineProcess> StartAsync(CommandLineEdit edit)
        {
            string script = FindParametersScript + edit switch
            {
                CommandLineEdit.Emptied => EmptyScript,
                CommandLineEdit.Unmapped => PointIntoTheFirstPageScript,
                CommandLineEdit.OutOfUserSpace => PointOutOfUserSpaceScript,
                CommandLineEdit.Misaligned => MisalignScript,
                _ => throw new ArgumentOutOfRangeException(nameof(edit), edit, "The edit is not one of those defined."),
            } + WaitScript;
            ProcessStartInfo startInfo = new(Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(script))}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // Module paths inherited from PowerShell 7 can break Windows PowerShell, and nothing here needs a module.
            startInfo.EnvironmentVariables.Remove("PSModulePath");
            EditedCommandLineProcess? started = new(Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start [{startInfo.FileName}]."));
            try
            {
                HelperProcessJob.Add(started.Process.SafeHandle);
                Assert.Equal("ready", await started.Process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
                EditedCommandLineProcess process = started;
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
        /// Finds its own process parameters, through PEB.ProcessParameters at either pointer size.
        /// </summary>
        /// <remarks>The call to find the PEB is emitted rather than compiled, so nothing is written to disk.</remarks>
        private const string FindParametersScript = "$type = [AppDomain]::CurrentDomain.DefineDynamicAssembly([Reflection.AssemblyName]::new('PSADTCommandLine'), 'Run').DefineDynamicModule('PSADTCommandLine').DefineType('Peb', 'Public, Abstract, Sealed'); $type.DefinePInvokeMethod('RtlGetCurrentPeb', 'ntdll.dll', 'Public, Static, PinvokeImpl', 'Standard', [IntPtr], [Type[]]@(), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig'); $parameters = [Runtime.InteropServices.Marshal]::ReadIntPtr($type.CreateType()::RtlGetCurrentPeb(), 4 * [IntPtr]::Size); ";

        /// <summary>
        /// Sets the length of RTL_USER_PROCESS_PARAMETERS.CommandLine to zero.
        /// </summary>
        private const string EmptyScript = "[Runtime.InteropServices.Marshal]::WriteInt16($parameters, 16 + 12 * [IntPtr]::Size, 0); ";

        /// <summary>
        /// Points the buffer of RTL_USER_PROCESS_PARAMETERS.CommandLine into the first page, which Windows never maps.
        /// </summary>
        private const string PointIntoTheFirstPageScript = "[Runtime.InteropServices.Marshal]::WriteIntPtr($parameters, 16 + 13 * [IntPtr]::Size, [IntPtr]16); ";

        /// <summary>
        /// Points the buffer of RTL_USER_PROCESS_PARAMETERS.CommandLine at the lowest address with the top bit set.
        /// </summary>
        private const string PointOutOfUserSpaceScript = "[Runtime.InteropServices.Marshal]::WriteIntPtr($parameters, 16 + 13 * [IntPtr]::Size, [IntPtr]::new([long]-1 -shl (8 * [IntPtr]::Size - 1))); ";

        /// <summary>
        /// Moves the buffer of RTL_USER_PROCESS_PARAMETERS.CommandLine a byte past where it was.
        /// </summary>
        private const string MisalignScript = "[Runtime.InteropServices.Marshal]::WriteIntPtr($parameters, 16 + 13 * [IntPtr]::Size, [IntPtr]::Add([Runtime.InteropServices.Marshal]::ReadIntPtr($parameters, 16 + 13 * [IntPtr]::Size), 1)); ";

        /// <summary>
        /// Says the edit is made, then waits to be ended.
        /// </summary>
        private const string WaitScript = "[Console]::Out.WriteLine('ready'); Start-Sleep -Seconds 120";
    }
}
