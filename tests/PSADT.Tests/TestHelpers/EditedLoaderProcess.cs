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
    /// A Windows PowerShell that has edited what its loader records for its own image, ended when the test is done with it, or
    /// by <see cref="HelperProcessJob"/> once the test host has gone.
    /// </summary>
    /// <remarks>Each edits its own PEB or loader data, so nothing is written to another process.</remarks>
    internal sealed class EditedLoaderProcess : IDisposable
    {
        /// <summary>
        /// Takes ownership of a started process.
        /// </summary>
        /// <param name="process">The Windows PowerShell process.</param>
        private EditedLoaderProcess(Process process)
        {
            Process = process;
        }

        /// <summary>
        /// The Windows PowerShell process.
        /// </summary>
        public Process Process { get; }

        /// <summary>
        /// The image every edited process is started from.
        /// </summary>
        public static string ImagePath { get; } = Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        /// <summary>
        /// Starts the Windows PowerShell, and waits for it to say it has made the edit.
        /// </summary>
        /// <param name="edit">The edit to make.</param>
        /// <returns>The running process.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if the edit is not one of those defined.</exception>
        /// <exception cref="InvalidOperationException">Thrown if Windows PowerShell could not be started.</exception>
        public static async Task<EditedLoaderProcess> StartAsync(LoaderEdit edit)
        {
            string script = FindImageEntryScript + edit switch
            {
                LoaderEdit.ImageBaseCleared => ClearImageBaseScript,
                LoaderEdit.NameUnmapped => PointNameIntoTheFirstPageScript,
                LoaderEdit.NameOutOfUserSpace => PointNameOutOfUserSpaceScript,
                LoaderEdit.NoModulesListed => ListNoModulesScript,
                LoaderEdit.NtdllListedFirst => ListNtdllFirstScript,
                _ => throw new ArgumentOutOfRangeException(nameof(edit), edit, "The edit is not one of those defined."),
            } + WaitScript;
            ProcessStartInfo startInfo = new(ImagePath, $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(script))}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // Module paths inherited from PowerShell 7 can break Windows PowerShell, and nothing here needs a module.
            startInfo.EnvironmentVariables.Remove("PSModulePath");
            EditedLoaderProcess? started = new(Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start [{startInfo.FileName}]."));
            try
            {
                HelperProcessJob.Add(started.Process.SafeHandle);
                Assert.Equal("ready", await started.Process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
                EditedLoaderProcess process = started;
                started = null;
                return process;
            }
            finally
            {
                started?.Dispose();
            }
        }

        /// <summary>
        /// Reads the version resource of a copy of the image, which with no MUI file beside it is the one the process has in memory.
        /// </summary>
        /// <param name="directory">The directory to copy the image into.</param>
        /// <returns>The copy's version information.</returns>
        public static FileVersionInfo GetImageVersionInfo(TempDirectory directory)
        {
            string image = directory.GetPath(Path.GetFileName(ImagePath));
            File.Copy(ImagePath, image);
            return FileVersionInfo.GetVersionInfo(image);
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
        /// Finds its own PEB, and the loader's entry for its image: the first in PEB_LDR_DATA.InLoadOrderModuleList, checked
        /// against PEB.ImageBaseAddress, at either pointer size.
        /// </summary>
        /// <remarks>The call to find the PEB is emitted rather than compiled, so nothing is written to disk.</remarks>
        private const string FindImageEntryScript = "$type = [AppDomain]::CurrentDomain.DefineDynamicAssembly([Reflection.AssemblyName]::new('PSADTLoader'), 'Run').DefineDynamicModule('PSADTLoader').DefineType('Peb', 'Public, Abstract, Sealed'); $type.DefinePInvokeMethod('RtlGetCurrentPeb', 'ntdll.dll', 'Public, Static, PinvokeImpl', 'Standard', [IntPtr], [Type[]]@(), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig'); $peb = $type.CreateType()::RtlGetCurrentPeb(); $entry = [Runtime.InteropServices.Marshal]::ReadIntPtr([Runtime.InteropServices.Marshal]::ReadIntPtr($peb, 3 * [IntPtr]::Size), 8 + [IntPtr]::Size); if ([Runtime.InteropServices.Marshal]::ReadIntPtr($entry, 6 * [IntPtr]::Size) -ne [Runtime.InteropServices.Marshal]::ReadIntPtr($peb, 2 * [IntPtr]::Size)) { [Console]::Out.WriteLine('The first loader entry is not the image.'); exit 1 }; ";

        /// <summary>
        /// Sets PEB.ImageBaseAddress to zero.
        /// </summary>
        private const string ClearImageBaseScript = "[Runtime.InteropServices.Marshal]::WriteIntPtr($peb, 2 * [IntPtr]::Size, [IntPtr]::Zero); ";

        /// <summary>
        /// Points the buffer of the image entry's FullDllName into the first page, which Windows never maps.
        /// </summary>
        private const string PointNameIntoTheFirstPageScript = "[Runtime.InteropServices.Marshal]::WriteIntPtr($entry, 10 * [IntPtr]::Size, [IntPtr]16); ";

        /// <summary>
        /// Points the buffer of the image entry's FullDllName at the lowest address with the top bit set.
        /// </summary>
        private const string PointNameOutOfUserSpaceScript = "[Runtime.InteropServices.Marshal]::WriteIntPtr($entry, 10 * [IntPtr]::Size, [IntPtr]::new([long]-1 -shl (8 * [IntPtr]::Size - 1))); ";

        /// <summary>
        /// Points PEB.Ldr at a copy of the loader's data that lists no modules.
        /// </summary>
        private const string ListNoModulesScript = "$listed = @(); " + PointLoaderDataAtACopyScript;

        /// <summary>
        /// Points PEB.Ldr at a copy of the loader's data that lists ntdll, the loader's second entry, ahead of the image.
        /// </summary>
        private const string ListNtdllFirstScript = "$ntdll = [Runtime.InteropServices.Marshal]::ReadIntPtr($entry); if ([Runtime.InteropServices.Marshal]::PtrToStringUni([Runtime.InteropServices.Marshal]::ReadIntPtr($ntdll, 12 * [IntPtr]::Size), [Runtime.InteropServices.Marshal]::ReadInt16($ntdll, 11 * [IntPtr]::Size) / 2) -ne 'ntdll.dll') { [Console]::Out.WriteLine('The second loader entry is not ntdll.'); exit 1 }; $listed = @($ntdll, $entry); " + PointLoaderDataAtACopyScript;

        /// <summary>
        /// Points PEB.Ldr at a copy of the loader's data whose three lists hold, in order, copies of the entries in <c language="powershell">$listed</c>.
        /// EnumProcessModules counts an entry only with more of it than its image base and names, so each copy takes the first 32
        /// pointers' worth of the real one, within it at either size. Built first, then swapped in with one write.
        /// </summary>
        private const string PointLoaderDataAtACopyScript = "$p = [IntPtr]::Size; $copies = @(foreach ($listedEntry in $listed) { $entryCopy = [Runtime.InteropServices.Marshal]::AllocHGlobal(64 * $p); [Runtime.InteropServices.Marshal]::Copy([byte[]]::new(64 * $p), 0, $entryCopy, 64 * $p); $fields = [byte[]]::new(32 * $p); [Runtime.InteropServices.Marshal]::Copy($listedEntry, $fields, 0, $fields.Length); [Runtime.InteropServices.Marshal]::Copy($fields, 0, $entryCopy, $fields.Length); $entryCopy }); $ldr = [Runtime.InteropServices.Marshal]::AllocHGlobal(12 * $p); $data = [byte[]]::new(12 * $p); [Runtime.InteropServices.Marshal]::Copy([Runtime.InteropServices.Marshal]::ReadIntPtr($peb, 3 * $p), $data, 0, $data.Length); [Runtime.InteropServices.Marshal]::Copy($data, 0, $ldr, $data.Length); foreach ($list in 0, 1, 2) { $links = @([IntPtr]::Add($ldr, 8 + $p + 2 * $p * $list)); foreach ($entryCopy in $copies) { $links += [IntPtr]::Add($entryCopy, 2 * $p * $list) }; $links += $links[0]; for ($i = 1; $i -lt $links.Count; $i++) { [Runtime.InteropServices.Marshal]::WriteIntPtr($links[$i - 1], $links[$i]); [Runtime.InteropServices.Marshal]::WriteIntPtr($links[$i], $p, $links[$i - 1]) } }; [Runtime.InteropServices.Marshal]::WriteIntPtr($peb, 3 * $p, $ldr); ";

        /// <summary>
        /// Says the edit is made, then waits to be ended.
        /// </summary>
        private const string WaitScript = "[Console]::Out.WriteLine('ready'); Start-Sleep -Seconds 120";
    }
}
