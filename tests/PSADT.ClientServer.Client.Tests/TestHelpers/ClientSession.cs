using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PSADT.ClientServer.Payloads;
using PSADT.Interop;
using PSADT.Interop.SafeHandles;
using PSADT.ProcessManagement;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace PSADT.ClientServer.Client.Tests.TestHelpers
{
    /// <summary>
    /// A client started on a desktop of its own and spoken to over the pipes a server would use.
    /// </summary>
    /// <remarks>
    /// The server starts its client on the user's desktop, where closing windows would close the user's, so this starts
    /// one on a desktop nothing is ever shown on. Anything the client is asked to close is started on that desktop too,
    /// which <see cref="Desktop"/> names.
    /// </remarks>
    internal sealed class ClientSession : IAsyncDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ClientSession"/> class around a desktop already created for it.
        /// </summary>
        /// <param name="desktop">The desktop the client is started on, which this closes.</param>
        /// <param name="desktopPath">The desktop's name, qualified by its window station.</param>
        private ClientSession(IntPtr desktop, string desktopPath)
        {
            desktopHandle = desktop;
            Desktop = desktopPath;
        }

        /// <summary>
        /// Starts a client on a new desktop and opens a session with it, as the server would.
        /// </summary>
        /// <returns>The open session, which the caller must dispose of.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the client executable is not beside the test assembly, or the client did not open.</exception>
        /// <exception cref="Win32Exception">Thrown if the desktop could not be created.</exception>
        /// <exception cref="TimeoutException">Thrown if the client was ended for not opening in time.</exception>
        internal static async Task<ClientSession> StartAsync()
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);
            const uint GENERIC_ALL = 0x10000000;

            if (TestEnvironment.ClientExecutable is not FileInfo executable)
            {
                throw new InvalidOperationException("The client executable was not found beside the test assembly.");
            }
            string name = $"PSADT.Tests.{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
            IntPtr desktop = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
            if (desktop == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            ClientSession session = new(desktop, $@"{GetWindowStationName()}\{name}");
            try
            {
                session.Launch(executable.FullName);
                await session.WaitForClientAsync(session.ioEncryption.PerformKeyExchangeOnOwnThreadAsync(session.output, session.input)).ConfigureAwait(false);
                await session.WaitForClientAsync(session.logEncryption.PerformKeyExchangeOnOwnThreadAsync(session.output, session.input)).ConfigureAwait(false);
                session.logReader = Task.Factory.StartNew(session.ReadLog, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                return await session.InvokeAsync<bool>(PipeCommand.Open).ConfigureAwait(false)
                    ? session
                    : throw new InvalidOperationException("The client did not open.");
            }
            catch
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Tells the client which processes it will be asked to close.
        /// </summary>
        /// <param name="processDefinitions">The processes to close.</param>
        /// <returns>What the client answered.</returns>
        internal Task<bool> InitCloseAppsDialogAsync(params ProcessDefinition[] processDefinitions)
        {
            return InvokeAsync<InitCloseAppsDialogPayload, bool>(PipeCommand.InitCloseAppsDialog, new(processDefinitions));
        }

        /// <summary>
        /// Asks the client to close the processes it was told of.
        /// </summary>
        /// <param name="timeout">How long the client waits for each window to close.</param>
        /// <returns>What the client answered.</returns>
        internal Task<bool> PromptToCloseAppsAsync(TimeSpan timeout)
        {
            return InvokeAsync<PromptToCloseAppsPayload, bool>(PipeCommand.PromptToCloseApps, new(timeout));
        }

        /// <summary>
        /// Asks the client to close and waits for it and its log to end.
        /// </summary>
        /// <returns>Everything the client logged.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The drain is started by this session, which owns it.")]
        internal async Task<IReadOnlyCollection<string>> CloseAsync()
        {
            // Closed as the server would, without waiting on a stuck client.
            if (client is not null)
            {
                if (logReader is not null && NativeMethods.WaitForSingleObject(client, 0) is WAIT_EVENT.WAIT_TIMEOUT)
                {
                    try
                    {
                        await ioEncryption.WriteEncryptedAsync(output, [(byte)PipeCommand.Close]).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        // The client left before the write, and the wait below sees that.
                    }
                }
                if (NativeMethods.WaitForSingleObject(client, 30_000) is WAIT_EVENT.WAIT_TIMEOUT)
                {
                    // The result is ignored for a client that is already leaving.
                    _ = PInvoke.TerminateProcess(client, 1);
                    _ = NativeMethods.WaitForSingleObject(client, 30_000);
                }
            }

            // The log ends once the client has gone.
            if (logReader is not null)
            {
                await logReader.ConfigureAwait(false);
            }
            return messages;
        }

        /// <summary>
        /// Closes the client as <see cref="CloseAsync"/> does, then everything the session holds.
        /// </summary>
        /// <returns>A task that represents the asynchronous dispose operation.</returns>
        public async ValueTask DisposeAsync()
        {
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int CloseDesktop(IntPtr hDesktop);

            try
            {
                _ = await CloseAsync().ConfigureAwait(false);
            }
            finally
            {
                client?.Dispose();
                ioEncryption.Dispose();
                logEncryption.Dispose();
                output.Dispose();
                input.Dispose();
                log.Dispose();
                _ = CloseDesktop(desktopHandle);
            }
        }

        /// <summary>
        /// Gets the desktop the client runs on, qualified by its window station, for anything it is to close to be started on.
        /// </summary>
        internal string Desktop { get; }

        /// <summary>
        /// Gets what the client has logged so far.
        /// </summary>
        internal IReadOnlyCollection<string> Messages => messages;

        /// <summary>
        /// Starts the client on the desktop, handing it the client's ends of the three pipes and nothing else.
        /// </summary>
        /// <param name="executable">The client executable.</param>
        private void Launch(string executable)
        {
            nint inputHandle = output.ClientSafePipeHandle.DangerousGetHandle();
            nint outputHandle = input.ClientSafePipeHandle.DangerousGetHandle();
            nint logHandle = log.ClientSafePipeHandle.DangerousGetHandle();
            try
            {
                // Only these handles are inherited by the client.
                using SafePinnedGCHandle handles = SafePinnedGCHandle.Alloc([inputHandle, outputHandle, logHandle]);
                using SafeProcThreadAttributeListHandle attributes = SafeProcThreadAttributeListHandle.Alloc(1);
                _ = attributes.Update(PROC_THREAD_ATTRIBUTE.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles.AsReadOnlySpan<byte>());
                using SafePinnedGCHandle desktop = SafePinnedGCHandle.Alloc($"{Desktop}\0".ToCharArray());
                STARTUPINFOEXW startupInfo = new() { lpAttributeList = (LPPROC_THREAD_ATTRIBUTE_LIST)attributes.DangerousGetHandle() };
                startupInfo.StartupInfo.cb = (uint)Unsafe.SizeOf<STARTUPINFOEXW>();
                startupInfo.StartupInfo.lpDesktop = new(desktop.DangerousGetHandle());
                Span<char> commandLine = string.Create(CultureInfo.InvariantCulture, $"\"{executable}\" /ClientServer -InputPipe {(long)inputHandle} -OutputPipe {(long)outputHandle} -LogPipe {(long)logHandle}\0").ToCharArray();
                _ = NativeMethods.CreateProcess(executable, ref commandLine, lpProcessAttributes: null, lpThreadAttributes: null, bInheritHandles: true, PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT | PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW, lpEnvironment: null, lpCurrentDirectory: null, in startupInfo, out PROCESS_INFORMATION processInformation);
                using SafeFileHandle thread = new(processInformation.hThread, ownsHandle: true);
                client = new(processInformation.hProcess, ownsHandle: true);
            }
            finally
            {
                output.DisposeLocalCopyOfClientHandle();
                input.DisposeLocalCopyOfClientHandle();
                log.DisposeLocalCopyOfClientHandle();
            }
        }

        /// <summary>
        /// Sends a command with no payload and reads the client's answer.
        /// </summary>
        /// <typeparam name="TResult">The type the client answers with.</typeparam>
        /// <param name="command">The command to send.</param>
        /// <returns>The client's answer.</returns>
        private async Task<TResult> InvokeAsync<TResult>(PipeCommand command)
        {
            await ioEncryption.WriteEncryptedAsync(output, [(byte)command]).ConfigureAwait(false);
            return await ReadAnswerAsync<TResult>().ConfigureAwait(false);
        }

        /// <summary>
        /// Sends a command with a payload and reads the client's answer.
        /// </summary>
        /// <typeparam name="TPayload">The type of the payload.</typeparam>
        /// <typeparam name="TResult">The type the client answers with.</typeparam>
        /// <param name="command">The command to send.</param>
        /// <param name="payload">The payload to send after it.</param>
        /// <returns>The client's answer.</returns>
        private async Task<TResult> InvokeAsync<TPayload, TResult>(PipeCommand command, TPayload payload) where TPayload : IClientServerPayload
        {
            byte[] payloadBytes = DataSerialization.SerializeToBytes(payload);
            byte[] request = new byte[payloadBytes.Length + 1];
            request[0] = (byte)command;
            payloadBytes.CopyTo(request, 1);
            await ioEncryption.WriteEncryptedAsync(output, request).ConfigureAwait(false);
            return await ReadAnswerAsync<TResult>().ConfigureAwait(false);
        }

        /// <summary>
        /// Reads the client's answer to the command just sent.
        /// </summary>
        /// <typeparam name="TResult">The type the client answers with.</typeparam>
        /// <returns>The client's answer.</returns>
        private async Task<TResult> ReadAnswerAsync<TResult>()
        {
            Task<byte[]> answer = ioEncryption.ReadEncryptedOnOwnThreadAsync(input);
            await WaitForClientAsync(answer).ConfigureAwait(false);
            return NonPublic.CallStaticGeneric<TResult>(typeof(ServerInstance), "DeserializeResponse", typeof(TResult), await answer.ConfigureAwait(false));
        }

        /// <summary>
        /// Waits for a step the client takes part in, ending the client if the step has not finished within <see cref="ClientTimeout"/>.
        /// </summary>
        /// <remarks>Ending the client ends the read the step is waiting on, so a client that never answers fails a test rather than hanging it.</remarks>
        /// <param name="step">The step, started by this session.</param>
        /// <returns>A task that completes once the step has.</returns>
        /// <exception cref="TimeoutException">Thrown if the client was ended for not finishing the step in time.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Each step is started by this session, which owns it.")]
        private async Task WaitForClientAsync(Task step)
        {
            using CancellationTokenSource delay = new();
            if (await Task.WhenAny(step, Task.Delay(ClientTimeout, delay.Token)).ConfigureAwait(false) == step)
            {
                await delay.CancelAsync().ConfigureAwait(false);
                await step.ConfigureAwait(false);
                return;
            }
            if (client is not null)
            {
                // Disposal then finds the client gone rather than writing to it.
                _ = PInvoke.TerminateProcess(client, 1);
                _ = NativeMethods.WaitForSingleObject(client, 30_000);
            }
            try
            {
                await step.ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"The client did not answer within {ClientTimeout}, so it was ended."), ex);
            }
        }

        /// <summary>
        /// Drains the client's log until it has gone, as a client writing to a full pipe stops answering.
        /// </summary>
        private void ReadLog()
        {
            while (true)
            {
                byte[] frame;
                try
                {
                    frame = logEncryption.ReadEncryptedBlocking(log);
                }
                catch (EndOfStreamException)
                {
                    return;
                }
                if (frame.Length > 0)
                {
                    messages.Enqueue(DataSerialization.DeserializeFromBytes<LogMessagePayload>(frame).Message);
                }
            }
        }

        /// <summary>
        /// Gets the name of this process's window station, which the desktop is created in.
        /// </summary>
        /// <returns>The window station's name.</returns>
        /// <exception cref="Win32Exception">Thrown if the name could not be read.</exception>
        private static string GetWindowStationName()
        {
            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern IntPtr GetProcessWindowStation();
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GetUserObjectInformationW(IntPtr hObj, int nIndex, [Out] char[] pvInfo, int nLength, out int lpnLengthNeeded);
            const int UOI_NAME = 2;

            char[] name = new char[256];
            return GetUserObjectInformationW(GetProcessWindowStation(), UOI_NAME, name, name.Length * sizeof(char), out int lengthNeeded) is 0
                ? throw new Win32Exception()
                : new(name, 0, (lengthNeeded / sizeof(char)) - 1);
        }

        /// <summary>
        /// How long the client is given to finish each step, far longer than any test needs.
        /// </summary>
        private static readonly TimeSpan ClientTimeout = TimeSpan.FromMinutes(2);

        /// <summary>
        /// The pipe the server writes commands to.
        /// </summary>
        private readonly AnonymousPipeServerStream output = new(PipeDirection.Out, HandleInheritability.Inheritable);

        /// <summary>
        /// The pipe the server reads answers from.
        /// </summary>
        private readonly AnonymousPipeServerStream input = new(PipeDirection.In, HandleInheritability.Inheritable);

        /// <summary>
        /// The pipe the server reads the client's log from.
        /// </summary>
        private readonly AnonymousPipeServerStream log = new(PipeDirection.In, HandleInheritability.Inheritable);

        /// <summary>
        /// The encryption for commands and answers.
        /// </summary>
        private readonly ServerPipeEncryption ioEncryption = new();

        /// <summary>
        /// The encryption for the client's log.
        /// </summary>
        private readonly ServerPipeEncryption logEncryption = new();

        /// <summary>
        /// What the client has logged.
        /// </summary>
        private readonly ConcurrentQueue<string> messages = new();

        /// <summary>
        /// The desktop the client runs on.
        /// </summary>
        private readonly IntPtr desktopHandle;

        /// <summary>
        /// The client process, once started.
        /// </summary>
        private SafeProcessHandle? client;

        /// <summary>
        /// The drain of the client's log, once the session is encrypted.
        /// </summary>
        private Task? logReader;
    }
}
