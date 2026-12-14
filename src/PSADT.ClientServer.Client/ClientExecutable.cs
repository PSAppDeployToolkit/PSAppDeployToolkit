using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PSADT.AccountManagement;
using PSADT.ClientServer.Payloads;
using PSADT.Collections;
using PSADT.DeviceManagement;
using PSADT.Foundation;
using PSADT.Interop;
using PSADT.ProcessManagement;
using PSADT.Security;
using PSADT.UserInterface;
using PSADT.UserInterface.DialogOptions;
using PSADT.UserInterface.DialogState;
using PSADT.UserInterface.Interfaces;
using PSADT.Utilities;
using PSADT.WindowManagement;
using PSADT.WindowsRuntime.UI.Notifications;
using PSADT.WindowsRuntime.UI.Shell;
using PSAppDeployToolkit.Foundation;
using PSAppDeployToolkit.Logging;
using Windows.UI.Notifications;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace PSADT.ClientServer
{
    /// <summary>
    /// Provides the main entry point for the PSAppDeployToolkit User Interface Display Server application.
    /// </summary>
    /// <remarks>This application is designed to be used in conjunction with the PSAppDeployToolkit PowerShell
    /// module and should not be directly invoked by end-users. It processes command-line arguments to display various
    /// types of dialogs based on the provided options. If no arguments are supplied, the application displays an error
    /// message and exits with an appropriate exit code. The application also validates the provided arguments and
    /// ensures they conform to the expected format before executing the requested operation.</remarks>
    internal static class ClientExecutable
    {
        /// <summary>
        /// Initializes the application by setting the unhandled exception handlers and the dependency resolver.
        /// </summary>
        /// <remarks>This method is automatically called when the module is loaded, ensuring that any
        /// unhandled exceptions are managed appropriately. Nothing here loads another assembly.</remarks>
        [ModuleInitializer]
        internal static void Init()
        {
            // Repeated handler to serialise the exception and write it to the event logs.
            static void UnhandledExceptionHandler(Exception ex)
            {
                Console.Error.WriteLine(SerializeExceptionToString(ex));
                Environment.FailFast($"An unhandled exception occurred that resulted in client termination.{Environment.NewLine}Exception Info: {ex}", ex);
            }

            // Exception handler for the dialog thread.
            AppDomain.CurrentDomain.SetData("PSADT.UserInterface.DialogManager.UnhandledExceptionHandler", (Action<Exception>)UnhandledExceptionHandler);

            // Exception handler for the main thread.
            AppDomain.CurrentDomain.UnhandledException += static (_, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                {
                    UnhandledExceptionHandler(ex);
                }
                Environment.FailFast("An unhandled exception occurred and no further information is available.");
            };

            // Redirect dependency versions like the config does, even without it.
            string applicationDirectory = Path.GetDirectoryName(AssemblyInfo.Location) ?? string.Empty;
            AppDomain.CurrentDomain.AssemblyResolve += (_, args) => ResolveFromApplicationDirectory(applicationDirectory, args);
        }

        /// <summary>
        /// Eagerly loads all referenced assemblies located in the application directory.
        /// </summary>
        /// <remarks>Performs a breadth-first traversal of all assembly references, loading only those
        /// assemblies that exist in the same directory as the current assembly. Dynamic assemblies and Windows Runtime
        /// assemblies are skipped. <see cref="Main"/> calls this once the handlers are in place.</remarks>
        /// <exception cref="InvalidOperationException">The application directory cannot be determined from the assembly location.</exception>
        private static void LoadReferencedAssemblies()
        {
            string applicationDirectory = Path.GetDirectoryName(AssemblyInfo.Location) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(applicationDirectory))
            {
                throw new InvalidOperationException("Failed to determine the application directory from the assembly location.");
            }
            HashSet<string> attemptedReferences = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> queuedAssemblies = new(StringComparer.OrdinalIgnoreCase);
            Queue<Assembly> queue = new();
            EnqueueIfNeeded(AssemblyInfo);
            while (queue.Count > 0)
            {
                foreach (AssemblyName referencedAssemblyName in queue.Dequeue().GetReferencedAssemblies())
                {
                    // Skip over any invalid or already seen assembly names.
                    if (referencedAssemblyName.ContentType is AssemblyContentType.WindowsRuntime)
                    {
                        continue;
                    }
                    if (referencedAssemblyName.Name is not string simpleName)
                    {
                        continue;
                    }
                    if (referencedAssemblyName.FullName is not string requestedFullName)
                    {
                        continue;
                    }
                    if (!attemptedReferences.Add(requestedFullName))
                    {
                        continue;
                    }

                    // Load the assembly and enqueue if it's adjacent to this binary.
                    if (File.Exists(Path.Join(applicationDirectory, simpleName + ".dll")) || File.Exists(Path.Join(applicationDirectory, simpleName + ".exe")))
                    {
                        EnqueueIfNeeded(Assembly.Load(referencedAssemblyName));
                    }
                }
            }

            // Local function to enqueue assemblies if they haven't been seen before.
            void EnqueueIfNeeded(Assembly assembly)
            {
                if (assembly.IsDynamic)
                {
                    return;
                }
                if (assembly.FullName is not string fullName)
                {
                    return;
                }
                if (queuedAssemblies.Add(fullName))
                {
                    queue.Enqueue(assembly);
                }
            }
        }

        /// <summary>
        /// Binds a request for an older version of a dependency to the newer one beside this binary, as the configuration
        /// file's binding redirects do.
        /// </summary>
        /// <remarks>
        /// A process started by an 8.3 name reads no binding redirects on .NET Framework. Only a later version from the
        /// same signer is offered.
        /// </remarks>
        /// <param name="applicationDirectory">The directory this binary was loaded from.</param>
        /// <param name="args">The binding that failed.</param>
        /// <returns>The newer assembly beside this binary, or <see langword="null"/> where there is none to offer.</returns>
        private static Assembly? ResolveFromApplicationDirectory(string applicationDirectory, ResolveEventArgs args)
        {
            AssemblyName requested = new(args.Name);
            string candidate = Path.Join(applicationDirectory, requested.Name + ".dll");
            if (requested.Version is null || !File.Exists(candidate))
            {
                return null;
            }
            AssemblyName available;
            try
            {
                available = AssemblyName.GetAssemblyName(candidate);
            }
            catch (BadImageFormatException)
            {
                return null;
            }
            return available.Version is not null && available.Version > requested.Version && available.GetPublicKeyToken().AsSpan().SequenceEqual(requested.GetPublicKeyToken())
                ? Assembly.Load(available)
                : null;
        }

        /// <summary>
        /// The asynchronous main entry point for the application.
        /// </summary>
        /// <param name="argv">A string array containing the command-line arguments passed to the application.</param>
        private static async Task<int> Main(string[] argv)
        {
            // Detect what mode the executable has been asked to run in.
            try
            {
                // A load failure here reaches the handlers below.
                LoadReferencedAssemblies();

                // Determine the mode of operation based on the provided arguments.
                if (argv.Length is 0)
                {
                    string productVersion = AssemblyInfo.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? throw new ClientException("Failed to retrieve assembly version information.", ClientExitCode.Unknown);
                    string helpTitle = $"{AssemblyInfo.GetCustomAttribute<AssemblyTitleAttribute>()?.Title ?? throw new ClientException("Failed to retrieve assembly title information.", ClientExitCode.Unknown)} {new Version(productVersion.Split('+')[0])}";
                    string helpMessage = string.Join(
                        Environment.NewLine,
                        helpTitle,
                        string.Empty,
                        AssemblyInfo.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? throw new ClientException("Failed to retrieve assembly copyright information.", ClientExitCode.Unknown),
                        string.Empty,
                        "This application is designed to be used with the PSAppDeployToolkit PowerShell module and should not be directly invoked.",
                        string.Empty,
                        "If you're an end-user or employee of your organization, please report this message to your helpdesk for further assistance.");
                    _ = await DialogManager.ShowDialogBoxAsync(helpTitle, helpMessage, DialogBoxButtons.Ok, DialogBoxDefaultButton.First, DialogBoxIcon.Stop, TopMost: true, default).ConfigureAwait(false);
                    throw new ClientException("No arguments were provided to the display server.", ClientExitCode.NoArguments);
                }
                // Only the client's own arguments choose the mode.
                return GetOwnArguments(argv).Any(static arg => arg.Equals("/ClientServer", StringComparison.Ordinal))
                    ? await EnterClientServerModeAsync(await ArgvToDictionaryAsync(argv).ConfigureAwait(false)).ConfigureAwait(false)
                    : await EnterStandaloneModeAsync(argv).ConfigureAwait(false);
            }
            catch (ClientException ex)
            {
                // We've caught our own error. Write it out, the error handler will get the exit code out of it.
                return InvokeMainErrorHandler(ex, string.Create(CultureInfo.InvariantCulture, $"Failed to perform the requested operation with error code [{ex.HResult:X8}]."));
                throw;
            }
            catch (Exception ex)
            {
                // This block catches an assembly that won't load, or anything else unforeseen.
                return InvokeMainErrorHandler(ex, string.Create(CultureInfo.InvariantCulture, $"An unexpected exception occurred with HRESULT [{ex.HResult:X8}]."), ClientExitCode.Unknown);
                throw;
            }
        }

        /// <summary>
        /// Enters client-server mode by establishing communication through the input, output and log pipes.
        /// </summary>
        /// <remarks>This method initializes anonymous pipe clients for the three pipes using the provided pipe handles. A
        /// required pipe handle that is missing, invalid, or can't be opened throws a <see cref="ClientException"/>.</remarks>
        /// <param name="arguments">A read-only dictionary containing the pipe handles required for communication. The dictionary must include
        /// the keys <c language="text">"InputPipe"</c>, <c language="text">"OutputPipe"</c> and <c language="text">"LogPipe"</c>, each mapped to a valid,
        /// non-empty pipe handle string.</param>
        /// <exception cref="ClientException">Thrown when a required pipe handle is missing, invalid, or cannot be opened.</exception>
        private static async ValueTask<int> EnterClientServerModeAsync(ReadOnlyDictionary<string, string> arguments)
        {
            // Get the pipe handles from the arguments.
            if (!arguments.TryGetValue("OutputPipe", out string? outputPipeHandle) || string.IsNullOrWhiteSpace(outputPipeHandle))
            {
                throw new ClientException("The specified OutputPipe handle was null or invalid.", ClientExitCode.NoOutputPipe);
            }
            if (!arguments.TryGetValue("InputPipe", out string? inputPipeHandle) || string.IsNullOrWhiteSpace(inputPipeHandle))
            {
                throw new ClientException("The specified InputPipe handle was null or invalid.", ClientExitCode.NoInputPipe);
            }
            if (!arguments.TryGetValue("LogPipe", out string? logPipeHandle) || string.IsNullOrWhiteSpace(logPipeHandle))
            {
                throw new ClientException("The specified LogPipe handle was null or invalid.", ClientExitCode.NoLogPipe);
            }

            // Establish the pipe objects.
            AnonymousPipeClientStream outputPipeClient;
            AnonymousPipeClientStream inputPipeClient;
            AnonymousPipeClientStream logPipeClient;
            try
            {
                outputPipeClient = new(PipeDirection.Out, outputPipeHandle);
            }
            catch (Exception ex)
            {
                throw new ClientException("Failed to open a pipe client for the specified OutputHandle.", ClientExitCode.InvalidOutputPipe, ex);
            }
            try
            {
                inputPipeClient = new(PipeDirection.In, inputPipeHandle);
            }
            catch (Exception ex)
            {
                throw new ClientException("Failed to open a pipe client for the specified InputHandle.", ClientExitCode.InvalidInputPipe, ex);
            }
            try
            {
                logPipeClient = new(PipeDirection.Out, logPipeHandle);
            }
            catch (Exception ex)
            {
                throw new ClientException("Failed to open a pipe client for the specified LogHandle.", ClientExitCode.InvalidLogPipe, ex);
            }

            // Start reading data from the pipes. We only return from here when the server's pipe closes on us.
            try
            {
                // Ensure everything is properly disposed of.
                using (outputPipeClient) using (inputPipeClient) using (logPipeClient)
                using (ClientPipeEncryption ioEncryption = new())
                using (ClientPipeEncryption logEncryption = new())
                using (SemaphoreSlim logWriteLock = new(1, 1))
                {
                    // Perform ECDH key exchange for encrypted communication, on a thread of its own as each step waits on the server.
                    try
                    {
                        await ioEncryption.PerformKeyExchangeOnOwnThreadAsync(outputPipeClient, inputPipeClient).ConfigureAwait(false);
                        await logEncryption.PerformKeyExchangeOnOwnThreadAsync(outputPipeClient, inputPipeClient).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        throw new ClientException("Failed to establish encrypted communication with the server process.", ClientExitCode.EncryptionError, ex);
                    }

                    // Set up writer helper methods.
                    async ValueTask WriteSuccessAsync<T>(T result)
                    {
                        using MemoryStream response = new();
                        try
                        {
                            response.WriteByte((byte)ResponseMarker.Success);
                            SerializeTo(response, result);
                            await ioEncryption.WriteEncryptedAsync(outputPipeClient, response.GetBuffer().AsSpan(0, (int)response.Length)).ConfigureAwait(false);
                        }
                        finally
                        {
                            CryptographicUtilities.SecureZeroMemory(response.GetBuffer());
                        }
                    }
                    async ValueTask WriteErrorAsync(Exception ex)
                    {
                        using MemoryStream response = new();
                        try
                        {
                            response.WriteByte((byte)ResponseMarker.Error);
                            SerializeExceptionTo(response, ex);
                            await ioEncryption.WriteEncryptedAsync(outputPipeClient, response.GetBuffer().AsSpan(0, (int)response.Length)).ConfigureAwait(false);
                        }
                        finally
                        {
                            CryptographicUtilities.SecureZeroMemory(response.GetBuffer());
                        }
                    }
                    async ValueTask WriteLogAsync(string message, LogSeverity severity, string source)
                    {
                        using MemoryStream data = new();
                        try
                        {
                            // Frames are written one at a time, each numbered as it is encrypted.
                            SerializeTo(data, new LogMessagePayload(message.ReplaceUnpairedSurrogates(), severity, source));
                            await logWriteLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                            try
                            {
                                await logEncryption.WriteEncryptedAsync(logPipeClient, data.GetBuffer().AsSpan(0, (int)data.Length)).ConfigureAwait(false);
                            }
                            finally
                            {
                                _ = logWriteLock.Release();
                            }
                        }
                        finally
                        {
                            CryptographicUtilities.SecureZeroMemory(data.GetBuffer());
                        }
                    }

                    // Continuously loop until EndOfStreamException says the server closed the pipe.
                    CloseAppsDialogStateManager closeAppsDialogStateManager = new();
                    await using (closeAppsDialogStateManager.ConfigureAwait(false))
                    {
                        while (true)
                        {
                            try
                            {
                                // Read and decrypt the request: [1-byte command][serialized payload]. The wait lasts until the server's
                                // next command, so it is made on a thread of its own rather than parking one of the default pool's.
                                byte[] requestBytes = await ioEncryption.ReadEncryptedOnOwnThreadAsync(inputPipeClient).ConfigureAwait(false);
                                PipeCommand command = (PipeCommand)requestBytes[0]; const int payloadOffset = 1;
                                try
                                {
                                    switch (command)
                                    {
                                        case PipeCommand.Open:
                                            {
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.Close:
                                            {
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                return (int)ClientExitCode.Success;
                                            }

                                        case PipeCommand.InitCloseAppsDialog:
                                            {
                                                await closeAppsDialogStateManager.ResetAsync(DeserializeBytes<InitCloseAppsDialogPayload>(requestBytes, payloadOffset).ProcessDefinitions, WriteLogAsync).ConfigureAwait(false);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.PromptToCloseApps:
                                            {
                                                // If we're here without a RunningProcessService, the InitCloseAppsDialog command was not called properly.
                                                if (closeAppsDialogStateManager.State is not CloseAppsDialogState closeAppsDialogState || closeAppsDialogState.RunningProcessService is not RunningProcessService runningProcessService)
                                                {
                                                    throw new ClientException("The PromptToCloseApps command can only be called when ProcessDefinitions were provided to the InitCloseAppsDialog command.", ClientExitCode.InvalidRequest);
                                                }

                                                // Get all the windows that haven't failed on us and start closing them.
                                                TimeSpan promptToSaveTimeout = DeserializeBytes<PromptToCloseAppsPayload>(requestBytes, payloadOffset).Timeout;
                                                List<nint> failures = [];
                                                while (true)
                                                {
                                                    // Get the current list of running processes from the service, breaking if we're down to zero.
                                                    using DisposableList<RunningProcessInfo>? runningProcesses = runningProcessService.GetRunningProcesses();
                                                    if (runningProcesses is null)
                                                    {
                                                        break;
                                                    }
                                                    if (WindowInfo.Get(parentProcessIdFilter: [.. runningProcesses.Select(static rp => (uint)rp.Process.Id)]).Where(w => w.WindowHandle == w.ParentProcessMainWindowHandle && !failures.Contains(w.WindowHandle)).ToArray() is not { Length: > 0 } windows)
                                                    {
                                                        // If we didn't have any failures and we've still got running processes, they're processes without windows, so just kill them before returning.
                                                        if (failures.Count is 0)
                                                        {
                                                            await closeAppsDialogState.LogAction("Stopping remaining processes without open windows...", LogSeverity.Info).ConfigureAwait(false);
                                                            foreach (RunningProcessInfo runningProcess in runningProcesses)
                                                            {
                                                                await closeAppsDialogState.LogAction($"Stopping process {runningProcess.Process.ProcessName}...", LogSeverity.Info).ConfigureAwait(false);
                                                                runningProcess.Process.Kill();

                                                                // A killed process stuck in I/O it can't cancel may never go.
                                                                using CancellationTokenSource stopWait = new(TimeSpan.FromSeconds(10));
                                                                try
                                                                {
                                                                    await runningProcess.Process.WaitForExitAsync(stopWait.Token).ConfigureAwait(false);
                                                                }
                                                                catch (OperationCanceledException) when (stopWait.IsCancellationRequested)
                                                                {
                                                                    await closeAppsDialogState.LogAction($"Process {runningProcess.Process.ProcessName} had not stopped ten seconds after being killed.", LogSeverity.Warning).ConfigureAwait(false);
                                                                }
                                                            }
                                                        }
                                                        break;
                                                    }

                                                    // Start gracefully closing each open window.
                                                    foreach (WindowInfo window in windows)
                                                    {
                                                        // Take the process from the list just read, with its real handle.
                                                        if (runningProcesses.FirstOrDefault(rp => rp.Process.Id == window.ParentProcessId)?.Process is not ValueProcess process)
                                                        {
                                                            continue;
                                                        }

                                                        // Just continue if the window has already been closed by the user.
                                                        if (!WindowTools.IsWindow((HWND)window.WindowHandle))
                                                        {
                                                            await closeAppsDialogState.LogAction($"Window [{window.WindowTitle}] for process [{process.ProcessName}] was closed by the user.", LogSeverity.Info).ConfigureAwait(false);
                                                            continue;
                                                        }

                                                        // Bring the window to the front and attempt to close out it.
                                                        await closeAppsDialogState.LogAction($"Closing window with title [{window.WindowTitle}] for process [{process.ProcessName}], prompting to save if necessary.", LogSeverity.Info).ConfigureAwait(false);
                                                        try
                                                        {
                                                            WindowTools.BringWindowToFront((HWND)window.WindowHandle);
                                                        }
                                                        catch (Exception ex)
                                                        {
                                                            // Only a window that is still there failed us.
                                                            if (WindowTools.IsWindow((HWND)window.WindowHandle))
                                                            {
                                                                await closeAppsDialogState.LogAction($"Failed to bring window [{window.WindowTitle}] for process [{process.ProcessName}] to the foreground for closing: {ex}", LogSeverity.Error).ConfigureAwait(false);
                                                                failures.Add(window.WindowHandle);
                                                            }
                                                            else
                                                            {
                                                                await closeAppsDialogState.LogAction($"Window [{window.WindowTitle}] for process [{process.ProcessName}] was closed by the user while being brought to the foreground.", LogSeverity.Info).ConfigureAwait(false);
                                                            }
                                                            continue;
                                                            throw;
                                                        }
                                                        try
                                                        {
                                                            if (!WindowTools.PostCloseMessage((HWND)window.WindowHandle))
                                                            {
                                                                throw new ClientException("The window is disabled, as it usually is while it shows a modal dialog.", ClientExitCode.PromptToSaveFailure);
                                                            }
                                                        }
                                                        catch (Exception ex)
                                                        {
                                                            // Only a window that is still there failed us.
                                                            if (WindowTools.IsWindow((HWND)window.WindowHandle))
                                                            {
                                                                await closeAppsDialogState.LogAction($"Failed to ask window [{window.WindowTitle}] for process [{process.ProcessName}] to close: {ex}", LogSeverity.Error).ConfigureAwait(false);
                                                                failures.Add(window.WindowHandle);
                                                            }
                                                            else
                                                            {
                                                                await closeAppsDialogState.LogAction($"Window [{window.WindowTitle}] for process [{process.ProcessName}] was closed by the user while being asked to close.", LogSeverity.Info).ConfigureAwait(false);
                                                            }
                                                            continue;
                                                            throw;
                                                        }

                                                        // Spin until the window is closed or we time out.
                                                        Stopwatch promptToCloseStopwatch = Stopwatch.StartNew();
                                                        while (true)
                                                        {
                                                            if (!WindowInfo.Get(parentProcessIdFilter: [(uint)process.Id], windowHandleFilter: [window.WindowHandle]).Any())
                                                            {
                                                                await closeAppsDialogState.LogAction($"Window [{window.WindowTitle}] for process [{process.ProcessName}] was successfully closed.", LogSeverity.Info).ConfigureAwait(false);
                                                                break;
                                                            }
                                                            if (promptToCloseStopwatch.Elapsed >= promptToSaveTimeout)
                                                            {
                                                                // Counted as failed, sparing a user who may still be saving.
                                                                await closeAppsDialogState.LogAction($"Timed out waiting for window [{window.WindowTitle}] for process [{process.ProcessName}] to close.", LogSeverity.Warning).ConfigureAwait(false);
                                                                failures.Add(window.WindowHandle);
                                                                break;
                                                            }
                                                            await Task.Delay(2000, default).ConfigureAwait(false);
                                                        }
                                                    }
                                                }
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.ShowModalDialog:
                                            {
                                                ShowModalDialogPayload payload = DeserializeBytes<ShowModalDialogPayload>(requestBytes, payloadOffset);
                                                await WriteSuccessAsync(payload.Options switch
                                                {
                                                    CloseAppsDialogOptions closeAppsDialogOptions => await DialogManager.ShowCloseAppsDialogAsync(payload.DialogStyle, closeAppsDialogOptions, closeAppsDialogStateManager.State ?? throw new ClientException("A required CloseAppsDialogState was not provided for the CloseAppsDialog.", ClientExitCode.NoCloseAppsDialogState)).ConfigureAwait(false),
                                                    InputDialogOptions secureInputDialogOptions when payload.DialogType is DialogType.SecureInputDialog => await DialogManager.ShowSecureInputDialogAsync(payload.DialogStyle, secureInputDialogOptions).ConfigureAwait(false),
                                                    InputDialogOptions inputDialogOptions => await DialogManager.ShowInputDialogAsync(payload.DialogStyle, inputDialogOptions).ConfigureAwait(false),
                                                    ListSelectionDialogOptions listSelectionDialogOptions => await DialogManager.ShowListSelectionDialogAsync(payload.DialogStyle, listSelectionDialogOptions).ConfigureAwait(false),
                                                    CustomDialogOptions customDialogOptions => await DialogManager.ShowCustomDialogAsync(payload.DialogStyle, customDialogOptions).ConfigureAwait(false),
                                                    DialogBoxOptions dialogBoxOptions => await DialogManager.ShowDialogBoxAsync(dialogBoxOptions).ConfigureAwait(false),
                                                    HelpConsoleOptions helpConsoleOptions => await DialogManager.ShowHelpConsoleAsync(helpConsoleOptions).ConfigureAwait(false),
                                                    RestartDialogOptions restartDialogOptions => await DialogManager.ShowRestartDialogAsync(payload.DialogStyle, restartDialogOptions).ConfigureAwait(false),
                                                    ProgressDialogOptions or _ => throw new ClientException($"The specified DialogType [{payload.DialogType}] is not supported for the ShowModalDialog command.", ClientExitCode.UnsupportedDialog),
                                                }).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.ShowProgressDialog:
                                            {
                                                ShowProgressDialogPayload payload = DeserializeBytes<ShowProgressDialogPayload>(requestBytes, payloadOffset);
                                                await DialogManager.ShowProgressDialogAsync(payload.DialogStyle, payload.Options).ConfigureAwait(false);
                                                await WriteSuccessAsync(DialogManager.ProgressDialogOpen()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.ProgressDialogOpen:
                                            {
                                                await WriteSuccessAsync(DialogManager.ProgressDialogOpen()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.UpdateProgressDialog:
                                            {
                                                UpdateProgressDialogPayload payload = DeserializeBytes<UpdateProgressDialogPayload>(requestBytes, payloadOffset);
                                                await DialogManager.UpdateProgressDialogAsync(payload.Message, payload.DetailMessage, payload.Percentage, payload.Alignment).ConfigureAwait(false);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.CloseProgressDialog:
                                            {
                                                await DialogManager.CloseProgressDialogAsync().ConfigureAwait(false);
                                                await WriteSuccessAsync(!DialogManager.ProgressDialogOpen()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.ShowNotifyIcon:
                                            {
                                                await DialogManager.ShowNotifyIconAsync(DeserializeBytes<ShowNotifyIconPayload>(requestBytes, payloadOffset).Options).ConfigureAwait(false);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.NotifyIconOpen:
                                            {
                                                await WriteSuccessAsync(DialogManager.NotifyIconOpen()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.UpdateNotifyIcon:
                                            {
                                                await DialogManager.UpdateNotifyIconAsync(DeserializeBytes<UpdateNotifyIconPayload>(requestBytes, payloadOffset).MessageText).ConfigureAwait(false);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.ShowBalloonTip:
                                            {
                                                await DialogManager.ShowBalloonTipAsync(DeserializeBytes<ShowBalloonTipPayload>(requestBytes, payloadOffset).Options).ConfigureAwait(false);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.CloseNotifyIcon:
                                            {
                                                await DialogManager.CloseNotifyIconAsync().ConfigureAwait(false);
                                                await WriteSuccessAsync(!DialogManager.NotifyIconOpen()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.MinimizeAllWindows:
                                            {
                                                DesktopUtilities.MinimizeAllWindows();
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.RestoreAllWindows:
                                            {
                                                DesktopUtilities.RestoreAllWindows();
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.SendKeys:
                                            {
                                                await DialogManager.SendKeysAsync(DeserializeBytes<SendKeysPayload>(requestBytes, payloadOffset).Options).ConfigureAwait(false);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.GetProcessWindowInfo:
                                            {
                                                await WriteSuccessAsync(new ReadOnlyCollection<WindowInfo>([.. WindowInfo.Get(DeserializeBytes<GetProcessWindowInfoPayload>(requestBytes, payloadOffset).Options)])).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.RefreshDesktopAndEnvironmentVariables:
                                            {
                                                DesktopUtilities.RefreshDesktopAndEnvironmentVariables();
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.GetUserNotificationState:
                                            {
                                                await WriteSuccessAsync(DesktopUtilities.GetUserNotificationState()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.GetForegroundWindowProcessId:
                                            {
                                                await WriteSuccessAsync(DesktopUtilities.GetForegroundWindowProcessId()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.GetEnvironmentVariable:
                                            {
                                                // The writer can't encode an unpaired surrogate.
                                                await WriteSuccessAsync(EnvironmentUtilities.GetEnvironmentVariable(DeserializeBytes<EnvironmentVariablePayload>(requestBytes, payloadOffset).Name, EnvironmentVariableTarget.User)?.ReplaceUnpairedSurrogates() ?? ServerInstance.SuccessSentinel).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.SetEnvironmentVariable:
                                            {
                                                EnvironmentVariablePayload payload = DeserializeBytes<EnvironmentVariablePayload>(requestBytes, payloadOffset);
                                                EnvironmentUtilities.SetEnvironmentVariable(payload.Name, payload.Value, EnvironmentVariableTarget.User, payload.Expandable, payload.Append, payload.Remove);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.RemoveEnvironmentVariable:
                                            {
                                                EnvironmentUtilities.RemoveEnvironmentVariable(DeserializeBytes<EnvironmentVariablePayload>(requestBytes, payloadOffset).Name, EnvironmentVariableTarget.User);
                                                await WriteSuccessAsync(result: true).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.ShellExecuteProcess:
                                            {
                                                using ProcessResult result = await ShellExecuteProcessAsync(DeserializeBytes<ShellExecuteProcessPayload>(requestBytes, payloadOffset).Options).ConfigureAwait(false);
                                                await WriteSuccessAsync(result).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.GetUserFocusModeState:
                                            {
                                                await WriteSuccessAsync(GetUserFocusModeState()).ConfigureAwait(false);
                                                break;
                                            }

                                        case PipeCommand.GetUserToastNotificationMode:
                                            {
                                                await WriteSuccessAsync(GetUserToastNotificationMode()).ConfigureAwait(false);
                                                break;
                                            }

                                        default:
                                            throw new ClientException($"The specified command [{command}] is not recognised.", ClientExitCode.InvalidCommand);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    // Something we weren't expecting occurred. Write the error response.
                                    await WriteErrorAsync(ex).ConfigureAwait(false);
                                    continue;
                                    throw;
                                }
                                finally
                                {
                                    // Every command has read what it needs by now, so the decrypted request can go.
                                    CryptographicUtilities.SecureZeroMemory(requestBytes);
                                }
                            }
                            catch (EndOfStreamException)
                            {
                                break;
                            }
                        }
                    }
                    return (int)ClientExitCode.Success;
                }
            }
            catch (Exception ex) when (ex is not ClientException)
            {
                // A ClientException already carries the exit code that names the failure (e.g. the key exchange), so let
                // it pass through rather than rewrapping it and reporting every failure here as a generic pipe error.
                throw new ClientException("Failed to read or write from the pipe.", ClientExitCode.PipeReadWriteError, ex);
            }
        }

        /// <summary>
        /// Parses and executes a standalone command-line operation based on the specified arguments.
        /// </summary>
        /// <remarks>This method is intended for use in standalone or command-line scenarios where a
        /// single operation is performed per invocation. Supported operations include showing dialogs, managing
        /// environment variables, interacting with windows, and system actions such as restarting the computer. The
        /// specific operation is determined by the presence of recognized command-line switches in the arguments
        /// array.</remarks>
        /// <param name="argv">An array of command-line arguments that specify the operation to perform and any required options.</param>
        /// <returns>An integer exit code indicating the result of the operation. Returns 0 for success or a nonzero value for
        /// error conditions.</returns>
        /// <exception cref="ClientException">Thrown if required arguments are missing, invalid, or if the specified arguments do not correspond to a
        /// supported operation.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if a block's intercepted command can't be started, or a more specific exception for
        /// its error.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "MA0099:Use Explicit enum value instead of 0", Justification = "There's no zero value for this enum.")]
        private static async ValueTask<int> EnterStandaloneModeAsync(string[] argv)
        {
            // Parse the arguments and execute the requested operation.
            foreach (string arg in argv)
            {
                if (arg.Equals("/ShowModalDialog", StringComparison.Ordinal))
                {
                    // Start what a block intercepted once its arguments are gone.
                    if (IsLapsedBlockExecution(argv))
                    {
                        return await StartInterceptedCommandAsync().ConfigureAwait(false);
                    }

                    // Read only the client's own arguments, not an intercepted command's.
                    string[] ownArguments = GetOwnArguments(argv);
                    ReadOnlyDictionary<string, string> arguments = await ArgvToDictionaryAsync(ownArguments).ConfigureAwait(false);

                    // Return early if this is a BlockExecution dialog and we're running as SYSTEM.
                    if (AccountUtilities.CallerIsLocalSystem && IsBlockExecution(ownArguments))
                    {
                        return await StartInterceptedCommandAsync().ConfigureAwait(false);
                    }

                    // Confirm we have a DialogType and that it's valid.
                    if (!arguments.TryGetValue("DialogType", out string? dialogTypeStr) || string.IsNullOrWhiteSpace(dialogTypeStr))
                    {
                        throw new ClientException("A required DialogType was not specified on the command line.", ClientExitCode.NoDialogType);
                    }
                    if (!Enum.TryParse(dialogTypeStr, ignoreCase: true, out DialogType dialogType))
                    {
                        throw new ClientException($"The specified DialogType of [{dialogTypeStr}] is invalid.", ClientExitCode.InvalidDialog);
                    }

                    // Confirm we've got a DialogStyle and that it's valid.
                    if (!arguments.TryGetValue("DialogStyle", out string? dialogStyleStr) || string.IsNullOrWhiteSpace(dialogStyleStr))
                    {
                        throw new ClientException("A required DialogStyle was not specified on the command line.", ClientExitCode.NoDialogStyle);
                    }
                    if (!Enum.TryParse(dialogStyleStr, ignoreCase: true, out DialogStyle dialogStyle))
                    {
                        throw new ClientException($"The specified DialogStyle of [{dialogStyleStr}] is invalid.", ClientExitCode.InvalidDialogStyle);
                    }

                    // Deserialize the options to the correct type based on DialogType and show the dialog.
                    Console.WriteLine(SerializeToString(dialogType switch
                    {
                        DialogType.CustomDialog => await DialogManager.ShowCustomDialogAsync(dialogStyle, DeserializeString<CustomDialogOptions>(GetOptionsFromArguments(arguments))).ConfigureAwait(false),
                        DialogType.DialogBox => await DialogManager.ShowDialogBoxAsync(DeserializeString<DialogBoxOptions>(GetOptionsFromArguments(arguments))).ConfigureAwait(false),
                        DialogType.HelpConsole => await DialogManager.ShowHelpConsoleAsync(DeserializeString<HelpConsoleOptions>(GetOptionsFromArguments(arguments))).ConfigureAwait(false),
                        DialogType.InputDialog => await DialogManager.ShowInputDialogAsync(dialogStyle, DeserializeString<InputDialogOptions>(GetOptionsFromArguments(arguments))).ConfigureAwait(false),
                        DialogType.ListSelectionDialog => await DialogManager.ShowListSelectionDialogAsync(dialogStyle, DeserializeString<ListSelectionDialogOptions>(GetOptionsFromArguments(arguments))).ConfigureAwait(false),
                        DialogType.RestartDialog => await DialogManager.ShowRestartDialogAsync(dialogStyle, DeserializeString<RestartDialogOptions>(GetOptionsFromArguments(arguments))).ConfigureAwait(false),
                        DialogType.SecureInputDialog or DialogType.CloseAppsDialog or DialogType.ProgressDialog or _ => throw new ClientException($"The specified DialogType of [{dialogType}] is not supported by the current implementation.", ClientExitCode.UnsupportedDialog),
                    }));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/GetProcessWindowInfo", StringComparison.Ordinal))
                {
                    Console.WriteLine(SerializeToString(new ReadOnlyCollection<WindowInfo>([.. WindowInfo.Get(DeserializeString<WindowInfoOptions>(GetOptionsFromArguments(await ArgvToDictionaryAsync(argv).ConfigureAwait(false))))])));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/GetUserNotificationState", StringComparison.Ordinal))
                {
                    Console.WriteLine(SerializeToString(DesktopUtilities.GetUserNotificationState()));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/GetForegroundWindowProcessId", StringComparison.Ordinal))
                {
                    Console.WriteLine(SerializeToString(DesktopUtilities.GetForegroundWindowProcessId()));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/RefreshDesktopAndEnvironmentVariables", StringComparison.Ordinal))
                {
                    DesktopUtilities.RefreshDesktopAndEnvironmentVariables();
                    Console.WriteLine(SerializeToString(result: true));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/MinimizeAllWindows", StringComparison.Ordinal))
                {
                    DesktopUtilities.MinimizeAllWindows();
                    Console.WriteLine(SerializeToString(result: true));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/RestoreAllWindows", StringComparison.Ordinal))
                {
                    DesktopUtilities.RestoreAllWindows();
                    Console.WriteLine(SerializeToString(result: true));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/SendKeys", StringComparison.Ordinal))
                {
                    await DialogManager.SendKeysAsync(DeserializeString<SendKeysOptions>(GetOptionsFromArguments(await ArgvToDictionaryAsync(argv).ConfigureAwait(false)))).ConfigureAwait(false);
                    Console.WriteLine(SerializeToString(result: true));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/GetEnvironmentVariable", StringComparison.Ordinal))
                {
                    if (await ArgvToDictionaryAsync(argv).ConfigureAwait(false) is not ReadOnlyDictionary<string, string> arguments || !arguments.TryGetValue("Variable", out string? variable) || string.IsNullOrWhiteSpace(variable))
                    {
                        throw new ClientException("A required Variable was not specified on the command line.", ClientExitCode.InvalidArguments);
                    }
                    // The writer can't encode an unpaired surrogate.
                    Console.WriteLine(SerializeToString(EnvironmentUtilities.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User)?.ReplaceUnpairedSurrogates() ?? ServerInstance.SuccessSentinel));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/SetEnvironmentVariable", StringComparison.Ordinal))
                {
                    if (await ArgvToDictionaryAsync(argv).ConfigureAwait(false) is not ReadOnlyDictionary<string, string> arguments || !arguments.TryGetValue("Variable", out string? variable) || string.IsNullOrWhiteSpace(variable))
                    {
                        throw new ClientException("A required Variable was not specified on the command line.", ClientExitCode.InvalidArguments);
                    }
                    if (!arguments.TryGetValue("Value", out string? value) || string.IsNullOrWhiteSpace(value))
                    {
                        throw new ClientException("A required Value was not specified on the command line.", ClientExitCode.InvalidArguments);
                    }
                    if (!arguments.TryGetValue("Expandable", out string? expandableStr) || !bool.TryParse(expandableStr, out bool expandable))
                    {
                        throw new ClientException("The 'Expandable' argument is required and cannot be null or whitespace.", ClientExitCode.InvalidArguments);
                    }
                    if (!arguments.TryGetValue("Append", out string? appendStr) || !bool.TryParse(appendStr, out bool append))
                    {
                        throw new ClientException("The 'Append' argument is required and cannot be null or whitespace.", ClientExitCode.InvalidArguments);
                    }
                    if (!arguments.TryGetValue("Remove", out string? removeStr) || !bool.TryParse(removeStr, out bool remove))
                    {
                        throw new ClientException("The 'Remove' argument is required and cannot be null or whitespace.", ClientExitCode.InvalidArguments);
                    }
                    EnvironmentUtilities.SetEnvironmentVariable(variable, value, EnvironmentVariableTarget.User, expandable, append, remove);
                    Console.WriteLine(SerializeToString(result: true));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/RemoveEnvironmentVariable", StringComparison.Ordinal))
                {
                    if (!(await ArgvToDictionaryAsync(argv).ConfigureAwait(false)).TryGetValue("Variable", out string? variable) || string.IsNullOrWhiteSpace(variable))
                    {
                        throw new ClientException("A required Variable was not specified on the command line.", ClientExitCode.InvalidArguments);
                    }
                    EnvironmentUtilities.RemoveEnvironmentVariable(variable, EnvironmentVariableTarget.User);
                    Console.WriteLine(SerializeToString(result: true));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/SilentRestart", StringComparison.Ordinal))
                {
                    // Parse the command line arguments and perform the requested operation.
                    RestartOnExitOptions restartOnExitData = DeserializeString<RestartOnExitOptions>(GetOptionsFromArguments(await ArgvToDictionaryAsync(argv).ConfigureAwait(false)));
                    ClientServerUtilities.SetOperationSuccessFlag();
                    await Task.Delay(restartOnExitData.Countdown, default).ConfigureAwait(false);
                    await DeviceUtilities.RestartComputerAsync(restartOnExitData.Reason, restartOnExitData.NoForceCloseApps).ConfigureAwait(false);
                    Console.WriteLine(SerializeToString(result: true));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/GetLastInputTime", StringComparison.Ordinal))
                {
                    Console.WriteLine(DesktopUtilities.GetLastInputTime().Ticks);
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/TokenBroker", StringComparison.Ordinal))
                {
                    // Confirm we're running as the SYSTEM account before proceeding.
                    if (!AccountUtilities.CallerIsLocalSystem)
                    {
                        throw new ClientException("Token brokering can only be performed when running as the Local System account.", ClientExitCode.InvalidCaller);
                    }

                    // Read our arguments and make sure they're all valid.
                    if (await ArgvToDictionaryAsync(argv).ConfigureAwait(false) is not ReadOnlyDictionary<string, string> arguments || !arguments.TryGetValue("PipeName", out string? pipeName) || string.IsNullOrWhiteSpace(pipeName))
                    {
                        throw new ClientException("The 'PipeName' argument is required and cannot be null or whitespace.", ClientExitCode.InvalidArguments);
                    }
                    if (!arguments.TryGetValue("ProcessId", out string? processIdStr) || !uint.TryParse(processIdStr, out uint processId))
                    {
                        throw new ClientException("The 'ProcessId' argument is required and cannot be null or whitespace.", ClientExitCode.InvalidArguments);
                    }
                    if (!arguments.TryGetValue("SessionId", out string? sessionIdStr) || !uint.TryParse(sessionIdStr, out uint sessionId))
                    {
                        throw new ClientException("The 'SessionId' argument is required and cannot be null or whitespace.", ClientExitCode.InvalidArguments);
                    }
                    if (!arguments.TryGetValue("UIAccess", out string? uiAccessStr) || !bool.TryParse(uiAccessStr, out bool uiAccess))
                    {
                        throw new ClientException("The 'UIAccess' argument is required and cannot be null or whitespace.", ClientExitCode.InvalidArguments);
                    }

                    // Confirm we've got a ElevatedTokenType and that it's valid.
                    if (!arguments.TryGetValue("ElevatedTokenType", out string? elevatedTokenTypeStr) || string.IsNullOrWhiteSpace(elevatedTokenTypeStr))
                    {
                        throw new ClientException("A required ElevatedTokenType was not specified on the command line.", ClientExitCode.InvalidArguments);
                    }
                    if (!Enum.TryParse(elevatedTokenTypeStr, ignoreCase: true, out ElevatedTokenType elevatedTokenType))
                    {
                        throw new ClientException($"The specified ElevatedTokenType of [{elevatedTokenTypeStr}] is invalid.", ClientExitCode.InvalidArguments);
                    }

                    // Confirm the session Id is greater than 0; we never want to broker SYSTEM tokens.
                    if (sessionId == 0)
                    {
                        throw new ClientException("Brokering of the Local System session token is not permitted.", ClientExitCode.InvalidArguments);
                    }

                    // Connect to the named pipe server, bound the connect with the same timeout the server waits for us.
                    using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.None);
                    await pipe.ConnectAsync((int)ClientServerUtilities.ClientOperationTimeout.TotalMilliseconds, CancellationToken.None).ConfigureAwait(false);

                    // Duplicate the token to the specified process ID.
                    // The copy belongs to that process, and this one must not close it.
                    SafeFileHandle hDupToken;
                    using (SafeAccessTokenHandle hPrimaryToken = await TokenManager.GetUserPrimaryTokenAsync(sessionId, elevatedTokenType, uiAccess).ConfigureAwait(false))
                    using (SafeProcessHandle hSourceProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_DUP_HANDLE, bInheritHandle: false, processId))
                    using (SafeProcessHandle hCurrentProcess = NativeMethods.GetCurrentProcess())
                    {
                        _ = NativeMethods.DuplicateHandle(hCurrentProcess, hPrimaryToken, hSourceProcess, out hDupToken, 0, bInheritHandle: false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS);
                        hDupToken.SetHandleAsInvalid();
                    }

                    // Write the duplicated token to the pipe.
                    using (hDupToken)
                    {
                        if (IntPtr.Size is 8)
                        {
                            pipe.WriteByte(8); await pipe.WriteAsync(BitConverter.GetBytes(hDupToken.DangerousGetHandle().ToInt64()), 0, 8, default).ConfigureAwait(false);
                        }
                        else
                        {
                            pipe.WriteByte(4); await pipe.WriteAsync(BitConverter.GetBytes(hDupToken.DangerousGetHandle().ToInt32()), 0, 4, default).ConfigureAwait(false);
                        }
                    }
                    await pipe.FlushAsync(default).ConfigureAwait(false); pipe.WaitForPipeDrain();
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/ShellExecuteProcess", StringComparison.Ordinal))
                {
                    using ProcessResult result = await ShellExecuteProcessAsync(DeserializeString<UserShellExecuteOptions>(GetOptionsFromArguments(await ArgvToDictionaryAsync(argv).ConfigureAwait(false)))).ConfigureAwait(false);
                    Console.WriteLine(SerializeToString(result));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/GetUserFocusModeState", StringComparison.Ordinal))
                {
                    Console.WriteLine(SerializeToString(GetUserFocusModeState()));
                    return (int)ClientExitCode.Success;
                }
                if (arg.Equals("/GetUserToastNotificationMode", StringComparison.Ordinal))
                {
                    Console.WriteLine(SerializeToString(GetUserToastNotificationMode()));
                    return (int)ClientExitCode.Success;
                }
            }
            throw new ClientException("The specified arguments were unable to be resolved into a type of operation.", ClientExitCode.InvalidMode);
        }

        /// <summary>
        /// Executes a process using the specified shell execution options and returns the result asynchronously.
        /// </summary>
        /// <param name="options">The options that define how the process should be launched, including executable path, arguments, and user
        /// context.</param>
        /// <returns>A ProcessResult object containing the outcome of the executed process, or one holding the success code when the
        /// shell carried out the request without starting a process.</returns>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if the process can't be started, or a more specific exception for its
        /// error.</exception>
        private static Task<ProcessResult> ShellExecuteProcessAsync(UserShellExecuteOptions options)
        {
            return ProcessManager.LaunchAsync(options.ToLaunchInfo())?.Task is not Task<ProcessResult> task
                ? Task.FromResult(new ProcessResult(ClientServerUtilities.ShellExecuteProcessSuccessCode))
                : task;
        }

        /// <summary>
        /// Retrieves the current focus mode state for the user.
        /// </summary>
        /// <remarks>Focus mode is a Windows feature that helps minimize distractions by suppressing
        /// notifications and other interruptions. The return value indicates whether focus mode is currently active for
        /// the user, or if the state could not be determined due to an error or unsupported environment.</remarks>
        /// <returns>1 if focus mode is active; 0 if focus mode is inactive; -1 if the focus mode state could not be determined.</returns>
        private static int GetUserFocusModeState()
        {
            return !ShellUtilities.TryGetFocusSessionActive(out bool? active) ? -1 : active.Value ? 1 : 0;
        }

        /// <summary>
        /// Retrieves the current toast notification mode for the user.
        /// </summary>
        /// <remarks>The returned value may be -1 if the notification mode is unavailable or cannot be
        /// retrieved. Callers should check for this value to handle such cases appropriately.</remarks>
        /// <returns>A value of the <see cref="ToastNotificationMode"/> enumeration that indicates the user's toast notification
        /// mode. Returns a value of -1 if the mode cannot be determined.</returns>
        private static int GetUserToastNotificationMode()
        {
            return !NotificationsUtilities.TryGetNotificationMode(out ToastNotificationMode? mode) ? -1 : (int)mode.Value;
        }

        /// <summary>
        /// Starts the command an Image File Execution Options block intercepted, past the block, and waits for it to exit.
        /// </summary>
        /// <remarks>The command line is started exactly as its creator gave it, and Windows finds the program it names. The command
        /// shares its creator's console, and Ctrl+C and Ctrl+Break are left to it.</remarks>
        /// <returns>The intercepted command's exit code.</returns>
        /// <exception cref="ClientException">Thrown if the block intercepted no command, or one naming no program.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">Thrown if the intercepted command can't be started, or a more specific exception for
        /// its error.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the launch hands back no process to wait on.</exception>
        private static async ValueTask<int> StartInterceptedCommandAsync()
        {
            string commandLine = GetInterceptedCommandLine(Environment.CommandLine) ?? throw new ClientException("The block intercepted no command to start.", ClientExitCode.InvalidArguments);
            if (CommandLineUtilities.CommandLineToArgumentList(commandLine) is not [string program, ..] || string.IsNullOrWhiteSpace(program))
            {
                throw new ClientException($"The intercepted command [{commandLine}] names no program to start.", ClientExitCode.InvalidArguments);
            }

            // The client outlasts a Ctrl+C or Ctrl+Break to report the command's exit code.
            _ = TryAttachToCreatorConsole();
            Console.CancelKeyPress += IgnoreCancelKeyPress;
            try
            {
                using ProcessResult result = await (ProcessManager.LaunchAsync(new(program, workingDirectory: Environment.CurrentDirectory, bypassIfeo: true, commandLine: commandLine)) ?? throw new InvalidOperationException("Failed to launch the process.")).ConfigureAwait(false);
                return result.ExitCode;
            }
            finally
            {
                Console.CancelKeyPress -= IgnoreCancelKeyPress;
            }
        }

        /// <summary>
        /// Attaches a client with no console to its creator's console.
        /// </summary>
        /// <returns><see langword="true"/> if the client attached; otherwise, <see langword="false"/>.</returns>
        private static bool TryAttachToCreatorConsole()
        {
            try
            {
                return NativeMethods.AttachConsole(PInvoke.ATTACH_PARENT_PROCESS);
            }
            catch (UnauthorizedAccessException)
            {
                // A console variant has its creator's console already.
                return false;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is (int)WIN32_ERROR.ERROR_INVALID_HANDLE)
            {
                // The creator has no console to share.
                return false;
            }
            catch (ArgumentException)
            {
                // The creator has exited.
                return false;
            }
        }

        /// <summary>
        /// Converts an array of command-line arguments into a read-only dictionary of key-value pairs.
        /// </summary>
        /// <remarks>Each switch is paired with its value by <see cref="ParseArguments"/>. The dictionary is read from standard
        /// input instead when the <see cref="ClientServerUtilities.ArgumentsFromStandardInputSwitch"/> switch
        /// says to. The BlockExecution switch has it read from the machine's volatile client/server key instead.</remarks>
        /// <param name="argv">An array of strings representing command-line arguments. Each key must be prefixed with a hyphen ('-') and
        /// followed by its corresponding value as a separate argument.</param>
        /// <returns>A <see cref="ReadOnlyDictionary{TKey, TValue}"/> containing the parsed key-value pairs from the input
        /// arguments.</returns>
        /// <exception cref="ClientException">Thrown if any argument key is not followed by a valid value, such as when the value is null, empty, whitespace, or resembles another key, if
        /// either switch is given neither true nor false, or if a block's arguments are not in that key.</exception>
        private static async ValueTask<ReadOnlyDictionary<string, string>> ArgvToDictionaryAsync(string[] argv)
        {
            // Read the arguments from standard input when told to.
            ReadOnlyDictionary<string, string> arguments = ParseArguments(argv);
            if (arguments.TryGetValue(ClientServerUtilities.ArgumentsFromStandardInputSwitch, out string? argumentsFromStandardInputStr))
            {
                if (!bool.TryParse(argumentsFromStandardInputStr, out bool argumentsFromStandardInput))
                {
                    throw new ClientException($"The specified {ClientServerUtilities.ArgumentsFromStandardInputSwitch} of [{argumentsFromStandardInputStr}] is invalid.", ClientExitCode.InvalidArguments);
                }
                if (argumentsFromStandardInput)
                {
                    return DeserializeString<ReadOnlyDictionary<string, string>>(await Console.In.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false));
                }
            }

            // An application block's dialog is told so, and reads the arguments the block keeps in the machine's volatile key.
            if (arguments.TryGetValue("BlockExecution", out string? blockExecutionStr))
            {
                if (!bool.TryParse(blockExecutionStr, out bool blockExecution))
                {
                    throw new ClientException($"The specified BlockExecution of [{blockExecutionStr}] is invalid.", ClientExitCode.InvalidArguments);
                }
                if (blockExecution)
                {
                    using RegistryKey? dataKey = OpenMachineDataKey();
                    return dataKey?.GetValue(BlockExecution.RegistryKeyName) is not string blockExecutionContent
                        ? throw new ClientException($"The block's arguments are not in [{ClientServerUtilities.MachineDataRegistryPath}\\{BlockExecution.RegistryKeyName}].", ClientExitCode.InvalidArguments)
                        : DeserializeString<ReadOnlyDictionary<string, string>>(blockExecutionContent);
                }
            }
            return arguments;
        }

        /// <summary>
        /// Pairs each switch in an array of command-line arguments with the value that follows it, reading nothing a switch names.
        /// </summary>
        /// <remarks>Each key in the input must start with a hyphen ('-'), and its value must immediately follow as a separate
        /// argument. Arguments that are not switches are passed over.</remarks>
        /// <param name="argv">An array of strings representing command-line arguments.</param>
        /// <returns>A <see cref="ReadOnlyDictionary{TKey, TValue}"/> of each switch's name and value, matched without regard to case.</returns>
        /// <exception cref="ClientException">Thrown if a switch names nothing, is not followed by a valid value, or is given more than once.</exception>
        private static ReadOnlyDictionary<string, string> ParseArguments(string[] argv)
        {
            // Loop through arguments and match argument names to their values.
            Dictionary<string, string> arguments = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].StartsWith('-'))
                {
                    continue;
                }
                string key = argv[i][1..].Trim();
                if (string.IsNullOrWhiteSpace(key))
                {
                    throw new ClientException($"The argument [{argv[i]}] does not name anything.", ClientExitCode.InvalidArguments);
                }
                string? value = (i + 1 < argv.Length) ? argv[i + 1].Trim() : null;
                if (value is null || string.IsNullOrWhiteSpace(value) || value.StartsWith('-') || value.StartsWith('/'))
                {
                    throw new ClientException($"The argument [{argv[i]}] has an invalid value.", ClientExitCode.InvalidArguments);
                }
                if (arguments.ContainsKey(key))
                {
                    throw new ClientException($"The argument [{argv[i]}] was specified more than once.", ClientExitCode.InvalidArguments);
                }
                arguments.Add(key, value);
            }

            // This data should never change once read, so return read-only.
            return new(arguments);
        }

        /// <summary>
        /// Gets the arguments the client was given for itself, up to any command an Image File Execution Options block
        /// intercepted.
        /// </summary>
        /// <param name="argv">The arguments the client was given.</param>
        /// <returns>A block's own arguments when they come first and more follow; otherwise, all of them.</returns>
        private static string[] GetOwnArguments(string[] argv)
        {
            return argv.Length > BlockExecutionArguments.Length && argv.Take(BlockExecutionArguments.Length).SequenceEqual(BlockExecutionArguments, StringComparer.Ordinal)
                ? [.. argv.Take(BlockExecutionArguments.Length)]
                : argv;
        }

        /// <summary>
        /// Gets the command an Image File Execution Options block intercepted, exactly as its creator gave it.
        /// </summary>
        /// <remarks>Windows starts a block's debugger with its creator's command line after the debugger value and one space.
        /// Everything after the block's own arguments and that space is the intercepted command.</remarks>
        /// <param name="commandLine">The client's command line, as Windows gave it.</param>
        /// <returns>The intercepted command line, or <see langword="null"/> if a block's own arguments don't follow the
        /// program, or only blanks follow them.</returns>
        private static string? GetInterceptedCommandLine(string commandLine)
        {
            // Pass over the program the way Windows reads it, quoted or up to the first blank.
            int position = 0;
            if (commandLine.StartsWith('"'))
            {
                position = commandLine.IndexOf('"', 1) + 1;
                if (position is 0)
                {
                    return null;
                }
            }
            else
            {
                while (position < commandLine.Length && commandLine[position] is not (' ' or '\t'))
                {
                    position++;
                }
            }

            // Pass over each of the block's own arguments and the blanks before it.
            foreach (string argument in BlockExecutionArguments)
            {
                while (position < commandLine.Length && commandLine[position] is ' ' or '\t')
                {
                    position++;
                }
                if (!commandLine.AsSpan(position).StartsWith(argument.AsSpan(), StringComparison.Ordinal))
                {
                    return null;
                }
                position += argument.Length;
            }

            // The creator's command line follows the one space Windows put before it.
            if (position >= commandLine.Length || commandLine[position] is not (' ' or '\t'))
            {
                return null;
            }
            string interceptedCommandLine = commandLine[(position + 1)..];
            return !string.IsNullOrWhiteSpace(interceptedCommandLine) ? interceptedCommandLine : null;
        }

        /// <summary>
        /// Determines whether the client's own arguments say it is an application block's dialog.
        /// </summary>
        /// <param name="ownArguments">The client's own arguments, as <see cref="GetOwnArguments"/> gives them.</param>
        /// <returns><see langword="true"/> if the BlockExecution switch is given true; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ClientException">Thrown if the arguments are not well formed.</exception>
        private static bool IsBlockExecution(string[] ownArguments)
        {
            return ParseArguments(ownArguments).TryGetValue("BlockExecution", out string? blockExecutionStr) && bool.TryParse(blockExecutionStr, out bool blockExecution) && blockExecution;
        }

        /// <summary>
        /// Determines whether the client was started by an Image File Execution Options block whose arguments have gone.
        /// </summary>
        /// <remarks>A block keeps its arguments in the volatile <see cref="ClientServerUtilities.MachineDataRegistryPath"/> key.
        /// Finding them gone means a reboot has ended the deployment that set it. Only the block's own arguments are read.</remarks>
        /// <param name="argv">The arguments the client was given.</param>
        /// <returns><see langword="true"/> if a command was intercepted, the BlockExecution switch says this is a block, and the
        /// block's arguments are not in that key; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ClientException">Thrown if the switches before the intercepted command are not well formed.</exception>
        private static bool IsLapsedBlockExecution(string[] argv)
        {
            string[] ownArguments = GetOwnArguments(argv);
            if (ownArguments.Length == argv.Length || !IsBlockExecution(ownArguments))
            {
                return false;
            }
            using RegistryKey? dataKey = OpenMachineDataKey();
            return dataKey?.GetValue(BlockExecution.RegistryKeyName) is null;
        }

        /// <summary>
        /// Opens the machine's volatile client/server key, where an application block keeps its arguments, in the 64-bit view.
        /// </summary>
        /// <remarks>The module stores the arguments in that view whatever its host's bitness.</remarks>
        /// <returns>The key, or <see langword="null"/> if it isn't there.</returns>
        private static RegistryKey? OpenMachineDataKey()
        {
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            return machine.OpenSubKey(ClientServerUtilities.MachineDataRegistrySubKey);
        }

        /// <summary>
        /// Retrieves the value of the "Options" key from the provided arguments dictionary.
        /// </summary>
        /// <remarks>This method ensures that the "Options" key exists and its value is valid. If the key
        /// is missing or the value is invalid, a <see cref="ClientException"/> is thrown.</remarks>
        /// <param name="arguments">A read-only dictionary containing key-value pairs of command-line arguments. Must include a valid "Options"
        /// key.</param>
        /// <returns>The value associated with the "Options" key in the dictionary.</returns>
        /// <exception cref="ClientException">Thrown if the "Options" key is missing, null, or contains only whitespace.</exception>
        private static string GetOptionsFromArguments(ReadOnlyDictionary<string, string> arguments)
        {
            // Confirm we have options and they're not null/invalid.
            return !arguments.TryGetValue("Options", out string? options)
                ? throw new ClientException("The required options were not specified on the command line.", ClientExitCode.NoOptions)
                : string.IsNullOrWhiteSpace(options)
                ? throw new ClientException("The specified options are null or invalid.", ClientExitCode.InvalidOptions)
                : options;
        }

        /// <summary>
        /// Deserializes the specified byte span into an object of type <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">The type of the object to deserialize.</typeparam>
        /// <param name="input">The binary XML the serializer wrote for the object to deserialize. Cannot be empty.</param>
        /// <param name="offset">The zero-based byte offset in the input span where deserialization should begin.</param>
        /// <returns>An object of type <typeparamref name="T"/> deserialized from the input bytes.</returns>
        /// <exception cref="ClientException">Thrown if nothing follows <paramref name="offset"/>, or if an error occurs during deserialization, such as invalid input format or type mismatch.</exception>
        private static T DeserializeBytes<T>(byte[] input, int offset)
        {
            if (input.Length <= offset)
            {
                throw new ClientException($"The request carries no payload to read as {typeof(T).Name}.", ClientExitCode.InvalidRequest);
            }
            try
            {
                return DataSerialization.DeserializeFromBytes<T>(input, offset);
            }
            catch (Exception ex)
            {
                throw new ClientException("An error occurred while deserializing the provided input.", ClientExitCode.InvalidOptions, ex);
            }
        }

        /// <summary>
        /// Deserializes the specified string into an object of type <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">The type of the object to deserialize.</typeparam>
        /// <param name="input">The string representation of the object to deserialize. Cannot be null or empty.</param>
        /// <returns>An object of type <typeparamref name="T"/> deserialized from the input string.</returns>
        /// <exception cref="ClientException">Thrown if an error occurs during deserialization, such as invalid input format or type mismatch.</exception>
        private static T DeserializeString<T>(string input)
        {
            try
            {
                return DataSerialization.DeserializeFromString<T>(input);
            }
            catch (Exception ex)
            {
                throw new ClientException("An error occurred while deserializing the provided input.", ClientExitCode.InvalidOptions, ex);
            }
        }

        /// <summary>
        /// Serializes the specified object onto the end of a stream, after whatever the stream already holds.
        /// </summary>
        /// <typeparam name="T">The type of the object to serialize.</typeparam>
        /// <param name="stream">The stream to write the serialized object to.</param>
        /// <param name="result">The object to be serialized. Cannot be null.</param>
        /// <exception cref="ClientException">Thrown if an error occurs during serialization. The exception includes details about the failure.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Critical Code Smell", "S2302:\"nameof\" should be used", Justification = "This is a false positive.")]
        private static void SerializeTo<T>(MemoryStream stream, T result)
        {
            try
            {
                DataSerialization.SerializeTo(stream, result);
            }
            catch (Exception ex)
            {
                throw new ClientException("An error occurred while serializing the provided result.", ClientExitCode.InvalidResult, ex);
            }
        }

        /// <summary>
        /// Serializes the specified object into a string representation.
        /// </summary>
        /// <typeparam name="T">The type of the object to serialize.</typeparam>
        /// <param name="result">The object to be serialized. Cannot be null.</param>
        /// <returns>A string representation of the serialized object.</returns>
        /// <exception cref="ClientException">Thrown if an error occurs during serialization. The exception includes details about the failure.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Critical Code Smell", "S2302:\"nameof\" should be used", Justification = "This is a false positive.")]
        private static string SerializeToString<T>(T result)
        {
            try
            {
                return DataSerialization.SerializeToString(result);
            }
            catch (Exception ex)
            {
                throw new ClientException("An error occurred while serializing the provided result.", ClientExitCode.InvalidResult, ex);
            }
        }

        /// <summary>
        /// Serializes an exception onto the end of a stream, sending a stand-in for one the serializer refuses.
        /// </summary>
        /// <param name="stream">The stream to write the serialized exception to.</param>
        /// <param name="exception">The exception to serialize.</param>
        /// <exception cref="ClientException">Thrown if even the stand-in can't be serialized.</exception>
        private static void SerializeExceptionTo(MemoryStream stream, Exception exception)
        {
            long start = stream.Length;
            try
            {
                DataSerialization.SerializeTo(stream, exception);
            }
            catch (Exception ex) when (ex is System.Runtime.Serialization.SerializationException or System.Text.EncoderFallbackException)
            {
                // Drop whatever the refused exception left before writing its stand-in.
                stream.SetLength(start);
                SerializeTo(stream, GetStandInException(exception));
            }
        }

        /// <summary>
        /// Serializes an exception into a string, sending a stand-in for one the serializer refuses.
        /// </summary>
        /// <param name="exception">The exception to serialize.</param>
        /// <returns>A string representation of the serialized exception.</returns>
        /// <exception cref="ClientException">Thrown if even the stand-in can't be serialized.</exception>
        private static string SerializeExceptionToString(Exception exception)
        {
            try
            {
                return DataSerialization.SerializeToString(exception);
            }
            catch (Exception ex) when (ex is System.Runtime.Serialization.SerializationException or System.Text.EncoderFallbackException)
            {
                return SerializeToString(GetStandInException(exception));
            }
        }

        /// <summary>
        /// Gets an exception of a type the serializer knows, carrying all another can say.
        /// </summary>
        /// <remarks>Its message is the original's full text, which names its type and holds its stack. An unpaired surrogate in
        /// it becomes U+FFFD.</remarks>
        /// <param name="exception">The exception the serializer refused.</param>
        /// <returns>The stand-in, typed as <see cref="Exception"/> so the serializer records its own type.</returns>
        private static Exception GetStandInException(Exception exception)
        {
            return new InvalidOperationException(exception.ToString().ReplaceUnpairedSurrogates());
        }

        /// <summary>
        /// Handles an unhandled exception by reporting the error and determining the process exit code.
        /// </summary>
        /// <remarks>If the current process is a launcher, the method terminates the process immediately
        /// using Environment.FailFast. Otherwise, it writes the serialized exception to the standard error
        /// stream.</remarks>
        /// <param name="exception">The exception that triggered the error handler. Cannot be null.</param>
        /// <param name="message">A descriptive message to include in the error report.</param>
        /// <param name="exitCode">An optional exit code to use when terminating the process. If null, the exception's HResult is used.</param>
        /// <returns>An integer representing the process exit code. Returns the specified exit code if provided; otherwise,
        /// returns the HResult of the exception.</returns>
        private static int InvokeMainErrorHandler(Exception exception, string message, ClientExitCode? exitCode = null)
        {
            if (CallerIsClientServerClientLauncher)
            {
                Environment.FailFast($"{message.TrimEnd('.')}.{Environment.NewLine}Exception Info: {exception}", exception);
            }
            try
            {
                Console.Error.WriteLine(SerializeExceptionToString(exception));
            }
            catch (Exception inner)
            {
                Environment.FailFast($"An unexpected exception occurred while serializing main exception.{Environment.NewLine}Exception Info: {inner}{Environment.NewLine}Caller Exception: {exception}", inner);
                throw;
            }
            return (int?)exitCode ?? exception.HResult;
        }

        /// <summary>
        /// Gets a value indicating whether the current caller is the GUI executable component of the client-server architecture.
        /// </summary>
        /// <remarks>Worked out when read, adding nothing to what runs before
        /// <c language="csharp">Main</c>. Like the launcher's paths, it uses the path this process was started by. The kernel's
        /// path follows a junction they keep.</remarks>
        private static bool CallerIsClientServerClientLauncher
        {
            get
            {
                // A host with no managed entry point, such as Windows PowerShell, is never the launcher.
                if (Assembly.GetEntryAssembly() is not Assembly entryAssembly)
                {
                    return false;
                }

                // Read like the launcher's paths, expanding any short name.
                string callingProcessPath = new FileInfo(entryAssembly.Location).FullName;
                return callingProcessPath.Equals(ClientServerUtilities.ClientLauncherDefaultPath.FullName, StringComparison.OrdinalIgnoreCase)
                    || callingProcessPath.Equals(ClientServerUtilities.ClientLauncherCompatiblePath.FullName, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// The <see cref="Assembly"/> containing the <see cref="ClientExecutable"/> type.
        /// </summary>
        private static readonly Assembly AssemblyInfo = typeof(ClientExecutable).Assembly;

        /// <summary>
        /// The arguments an application block's debugger gives the client, ahead of the command it intercepted.
        /// </summary>
        /// <remarks>The module writes the same ones into every block's debugger value.</remarks>
        private static readonly string[] BlockExecutionArguments = ["/ShowModalDialog", "-BlockExecution", "True"];

        /// <summary>
        /// Keeps the client running through a Ctrl+C or Ctrl+Break meant for a relaunched command.
        /// </summary>
        private static readonly ConsoleCancelEventHandler IgnoreCancelKeyPress = static (sender, e) => e.Cancel = true;

        /// <summary>
        /// Owns the current close applications dialog state for the client-server command loop.
        /// </summary>
        private sealed class CloseAppsDialogStateManager : IAsyncDisposable
        {
            /// <summary>
            /// Gets the currently active close applications dialog state.
            /// </summary>
            internal CloseAppsDialogState? State { get; private set; }

            /// <summary>
            /// Replaces the currently active close applications dialog state.
            /// </summary>
            /// <param name="processDefinitions">The process definitions to track for close applications dialogs.</param>
            /// <param name="logAction">The delegate used to write log messages to the server.</param>
            internal async ValueTask ResetAsync(IReadOnlyList<ProcessDefinition>? processDefinitions, Func<string, LogSeverity, string, ValueTask> logAction)
            {
                await DisposeAsync().ConfigureAwait(false);
                State = new(processDefinitions, logAction);
            }

            /// <summary>
            /// Disposes of the currently active close applications dialog state.
            /// </summary>
            public async ValueTask DisposeAsync()
            {
                if (State is not null)
                {
                    await using (State.ConfigureAwait(false))
                    {
                        State = null;
                    }
                }
            }
        }
    }
}
