using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using PSADT.Interop;
using PSADT.ProcessManagement;
using PSADT.UserInterface.DialogOptions;
using PSADT.UserInterface.DialogResults;
using PSADT.UserInterface.DialogState;
using PSAppDeployToolkit.Logging;
using Windows.Win32;

namespace PSADT.UserInterface.Interfaces.Fluent
{
    /// <summary>
    /// A fluent implementation of PSAppDeployToolkit's CloseApps dialog.
    /// </summary>
    internal sealed class CloseAppsDialog : FluentDialog, IModalDialog
    {
        /// <summary>
        /// The required data for displaying an app to close on the CloseAppsDialog.
        /// This class is deliberately public as it's required by WPF to be so.
        /// </summary>
        public sealed record class AppToClose
        {
            /// <summary>
            /// Initializes a new instance of the AppToClose class using the specified process information.
            /// </summary>
            /// <remarks>The process name is derived from the file name of the specified path and
            /// converted to lowercase. Both the name and description must be provided and non-empty to ensure valid
            /// initialization.</remarks>
            /// <param name="processToClose">The process information containing the application's path and description. Cannot be null, and its Path
            /// and Description properties must not be null or whitespace.</param>
            /// <exception cref="ArgumentNullException">Thrown if the process's path or description is null.</exception>
            /// <exception cref="ArgumentException">Thrown if the process's description is empty or white space.</exception>
            public AppToClose(ProcessToClose processToClose)
            {
                ArgumentNullException.ThrowIfNull(processToClose.Path);
                ArgumentException.ThrowIfNullOrWhiteSpace(processToClose.Description);
                Name = CultureInfo.InvariantCulture.TextInfo.ToLower(processToClose.Path.Name);
                Description = processToClose.Description;
                Icon = GetAppIcon(processToClose.Path.FullName);
            }

            /// <summary>
            /// The name of the process to close.
            /// </summary>
            public string Name { get; }

            /// <summary>
            /// The description of the process to close.
            /// </summary>
            public string Description { get; }

            /// <summary>
            /// The icon of the process to close.
            /// </summary>
            public BitmapSource Icon { get; }

            /// <summary>
            /// Retrieves the application icon as a BitmapSource from the specified executable file path.
            /// </summary>
            /// <remarks>If the icon has been previously retrieved, it will be fetched from a cache to improve
            /// performance. The method handles exceptions that may occur during the extraction process.</remarks>
            /// <param name="appFilePath">The path to the executable file from which to extract the application icon. This parameter cannot be null or
            /// empty.</param>
            /// <returns>A BitmapSource representing the application icon. If the icon cannot be extracted, a default application
            /// icon is returned.</returns>
            private static BitmapSource GetAppIcon(string appFilePath)
            {
                // Try to get from cache first
                if (!_appIconCache.TryGetValue(appFilePath, out BitmapSource? bitmapSource))
                {
                    // Get the icon as a bitmap from the executable, then turn it into a BitmapSource.
                    Icon? icon;
                    try
                    {
                        icon = System.Drawing.Icon.ExtractAssociatedIcon(appFilePath);
                    }
                    catch (Exception ex) when (ex.Message is not null)
                    {
                        icon = null;
                    }
                    if (icon is null)
                    {
                        using DestroyIconSafeHandle hIcon = SystemIcons.Get(DialogSystemIcon.Application, SHIL_SIZE.SHIL_LARGE);
                        bool hIconAddRef = false;
                        try
                        {
                            hIcon.DangerousAddRef(ref hIconAddRef);
                            bitmapSource = Imaging.CreateBitmapSourceFromHIcon(hIcon.DangerousGetHandle(), Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        }
                        finally
                        {
                            if (hIconAddRef)
                            {
                                hIcon.DangerousRelease();
                            }
                        }
                    }
                    else
                    {
                        using (icon)
                        {
                            bitmapSource = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        }
                    }
                    bitmapSource.Freeze();
                    _appIconCache.Add(appFilePath, bitmapSource);
                }
                return bitmapSource;
            }
        }

        /// <summary>
        /// Instantiates a new CloseApps dialog.
        /// </summary>
        /// <param name="options">Mandatory options needed to construct the window.</param>
        /// <param name="state">Optional state values for the dialog.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD002:Avoid problematic synchronous waits", Justification = "Synchronous wait is necessary for constructor initialization.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls", Justification = "Synchronous wait is necessary for constructor initialization.")]
        internal CloseAppsDialog(CloseAppsDialogOptions options, CloseAppsDialogState state) : base(options, CloseAppsDialogResult.Timeout, options.CustomMessageText, options.CountdownDuration, countdownStopwatch: state.CountdownStopwatch)
        {
            // Set up the context for data binding
            DataContext = this;

            // Store original and alternative texts
            _continueOnProcessClosure = options.ContinueOnProcessClosure;
            _closeAppsNoProcessesMessageText = options.Strings.Fluent.DialogMessageNoProcesses;
            _closeAppsMessageText = options.Strings.Fluent.DialogMessage;
            _buttonLeftText = options.Strings.Fluent.ButtonLeftText;
            _buttonLeftNoProcessesText = options.Strings.Fluent.ButtonLeftTextNoProcesses;
            _deferralsRemaining = options.DeferralsRemaining;
            _deferralDeadline = options.DeferralDeadline;
            _forcedCountdown = options.ForcedCountdown;
            _hideCloseButton = options.HideCloseButton;

            // Set up UI
            FormatMessageWithHyperlinks(MessageTextBlock, _closeAppsNoProcessesMessageText);
            DeferRemainingStackPanel.Visibility = _deferralsRemaining is not null && !options.UnlimitedDeferrals ? Visibility.Visible : Visibility.Collapsed;
            DeferRemainingHeadingTextBlock.Text = options.Strings.Fluent.DeferralsRemaining;
            DeferDeadlineStackPanel.Visibility = _deferralDeadline is not null ? Visibility.Visible : Visibility.Collapsed;
            DeferDeadlineHeadingTextBlock.Text = options.Strings.Fluent.DeferralDeadline;
            CountdownHeadingTextBlock.Text = options.Strings.Fluent.AutomaticStartCountdown;
            CountdownDeferPanelSeparator.Visibility = (_deferralsRemaining is not null || _deferralDeadline is not null) ? Visibility.Visible : Visibility.Collapsed;
            ButtonPanel.Visibility = Visibility.Visible;

            // Configure buttons
            SetButtonContentWithAccelerator(ButtonRight, options.Strings.Fluent.ButtonRightText);
            AutomationProperties.SetName(ButtonRight, options.Strings.Fluent.ButtonRightText);
            ButtonRight.Visibility = _deferralsRemaining is not null || _deferralDeadline is not null ? Visibility.Visible : Visibility.Collapsed;
            ButtonLeft.Visibility = Visibility.Visible;
            SetDefaultButton(ButtonLeft);
            SetAccentButton(ButtonLeft);

            // Set up/process optional values.
            if (state.RunningProcessService is not null)
            {
                _runningProcessService = state.RunningProcessService;
                AppsToCloseCollection.ResetItems(_runningProcessService.ProcessesToClose.Select(static p => new AppToClose(p)), force: true);
                AppsToCloseCollection.CollectionChanged += AppsToCloseCollection_CollectionChanged;
            }
            UpdateRunningProcessesAsync().AsTask().GetAwaiter().GetResult();
            UpdateDeferralValues();
            _logAction = state.LogAction;
        }

        /// <summary>
        /// Determines whether deferrals are currently available.
        /// </summary>
        /// <returns><see langword="true"/> if there are remaining deferrals or a deferral deadline is set; otherwise, <see langword="false"/>.</returns>
        private bool DeferralsAvailable()
        {
            return _deferralsRemaining is not null || _deferralDeadline is not null;
        }

        /// <summary>
        /// Updates the deferral values displayed in the dialog.
        /// </summary>
        private void UpdateDeferralValues()
        {
            // First handle default case - if no deferral settings, just disable the button
            if (!DeferralsAvailable())
            {
                ButtonRight.IsEnabled = false;
                return;
            }

            // Handle deferral values
            if (_deferralsRemaining is not null)
            {
                // Only enable the button if there are deferrals remaining
                ButtonRight.IsEnabled = _deferralsRemaining > 0;

                // Update text value
                DeferRemainingValueTextBlock.Text = _deferralsRemaining.Value.ToString(CultureInfo.CurrentCulture);

                // Update accessibility properties
                AutomationProperties.SetName(DeferRemainingValueTextBlock, _deferralsRemaining.Value.ToString(CultureInfo.CurrentCulture));

                // Update text color based on remaining deferrals
                if (_deferralsRemaining is 0)
                {
                    DeferRemainingValueTextBlock.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
                    DeferRemainingValueTextBlock.FontWeight = FontWeights.ExtraBold;
                }
                else if (_deferralsRemaining <= 1)
                {
                    DeferRemainingValueTextBlock.SetResourceReference(ForegroundProperty, "SystemFillColorCautionBrush");
                    DeferRemainingValueTextBlock.FontWeight = FontWeights.ExtraBold;
                }
            }
            if (_deferralDeadline is not null)
            {
                // Set button state based on deadline, leaving it off where no deferrals remain.
                TimeSpan timeRemaining = _deferralDeadline.Value - DateTime.Now;
                bool beforeDeadline = timeRemaining > TimeSpan.Zero;
                ButtonRight.IsEnabled = ButtonRight.IsEnabled && beforeDeadline;

                // Update text content
                DateTimeOffset deferralDeadlineOffset = new(_deferralDeadline.Value);
                string displayText = deferralDeadlineOffset.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
                if (beforeDeadline)
                {
                    if (timeRemaining < TimeSpan.FromDays(1))
                    {
                        // Less than 1 day remaining - use caution color
                        DeferDeadlineValueTextBlock.SetResourceReference(ForegroundProperty, "SystemFillColorCautionBrush");
                        DeferDeadlineValueTextBlock.FontWeight = FontWeights.ExtraBold;
                    }
                }
                else
                {
                    DeferDeadlineValueTextBlock.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
                    DeferDeadlineValueTextBlock.FontWeight = FontWeights.ExtraBold;
                }
                DeferDeadlineValueTextBlock.Text = displayText;
                AutomationProperties.SetName(DeferDeadlineValueTextBlock, displayText);
            }
        }

        /// <summary>
        /// Handles the event that occurs when the list of processes to close is updated, refreshing the collection of
        /// applications to be closed.
        /// </summary>
        /// <remarks>This method is invoked on the UI thread to ensure thread safety when updating the
        /// user interface. It resets the collection of applications to close based on the latest process
        /// information.</remarks>
        /// <param name="sender">The source of the event, typically the service that monitors running processes.</param>
        /// <param name="e">An object containing event data, including the updated list of processes to close.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD001:Avoid legacy thread switching APIs", Justification = "Standalone WPF STA thread; JoinableTaskFactory not applicable.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "This is necessary here.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1046:Asynchronous method name should end with 'Async'", Justification = "This method is not awaitable.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0155:Do not use async void methods", Justification = "This is necessary here.")]
        private async void RunningProcessService_ProcessesToCloseChanged(object? sender, ProcessesToCloseChangedEventArgs e)
        {
            await Dispatcher.InvokeAsync(() => AppsToCloseCollection.ResetItems(e.ProcessesToClose.Select(static p => new AppToClose(p)))).Task.ConfigureAwait(false);
        }

        /// <summary>
        /// Handles the event when the collection of apps to close changes.
        /// </summary>
        private async ValueTask UpdateRunningProcessesAsync()
        {
            // Update the UI based on the changes in the collection.
            AutomationProperties.SetName(CloseAppsListView, $"Applications to Close: {AppsToCloseCollection.Count} items");
            UpdateRowDefinition();
            if (AppsToCloseCollection.Count > 0)
            {
                FormatMessageWithHyperlinks(MessageTextBlock, _closeAppsMessageText);
                CloseAppsStackPanel.Visibility = Visibility.Visible;
                if (!_hideCloseButton)
                {
                    SetButtonContentWithAccelerator(ButtonLeft, _buttonLeftText);
                    AutomationProperties.SetName(ButtonLeft, _buttonLeftText);
                    ButtonLeft.IsEnabled = true;
                }
                else
                {
                    SetButtonContentWithAccelerator(ButtonLeft, _buttonLeftNoProcessesText);
                    AutomationProperties.SetName(ButtonLeft, _buttonLeftNoProcessesText);
                    ButtonLeft.IsEnabled = false;
                }
                if (_logAction is not null)
                {
                    await _logAction($"The running processes have changed. Updating the apps to close: ['{string.Join("', '", AppsToCloseCollection.Select(static a => a.Description))}']...", LogSeverity.Info);
                }
            }
            else
            {
                FormatMessageWithHyperlinks(MessageTextBlock, _closeAppsNoProcessesMessageText);
                SetButtonContentWithAccelerator(ButtonLeft, _buttonLeftNoProcessesText);
                AutomationProperties.SetName(ButtonLeft, _buttonLeftNoProcessesText);
                CloseAppsStackPanel.Visibility = Visibility.Collapsed;
                ButtonLeft.IsEnabled = true;
                if (_logAction is not null)
                {
                    await _logAction("Previously detected running processes are no longer running.", LogSeverity.Info);
                }

                // Only auto-close once the window has been loaded; otherwise WPF throws
                // "Cannot set Visibility... after a Window has closed" when ShowDialog() runs.
                // Continue only if no later update has listed anything since.
                if (_continueOnProcessClosure && IsLoaded && AppsToCloseCollection.Count is 0)
                {
                    ButtonLeft.RaiseEvent(new(ButtonBase.ClickEvent));
                }
            }
        }

        /// <summary>
        /// Handles changes to the collection of applications to close by updating the list of running processes
        /// accordingly.
        /// </summary>
        /// <remarks>This method is invoked whenever the collection of applications to close is modified,
        /// ensuring that the running processes are kept in sync with the current collection state.</remarks>
        /// <param name="sender">The source of the event, typically the collection that was modified.</param>
        /// <param name="e">An object that provides data about the type of change that occurred in the collection.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "This is OK here.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1046:Asynchronous method name should end with 'Async'", Justification = "This method is not awaitable.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0155:Do not use async void methods", Justification = "This is OK here.")]
        private async void AppsToCloseCollection_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            await UpdateRunningProcessesAsync();
        }

        /// <summary>
        /// Handles the Loaded event for the FluentDialog, performing additional initialization and event handler setup
        /// after the base dialog has loaded.
        /// </summary>
        /// <remarks>This method ensures that the running process service is properly initialized and
        /// subscribes to process change notifications when the dialog is loaded. A change the service raised before then
        /// is caught up on here. It is intended to be called as part of the dialog's loading sequence and should not be
        /// invoked directly.</remarks>
        /// <param name="sender">The source of the Loaded event, typically the FluentDialog instance being initialized.</param>
        /// <param name="e">The event data associated with the Loaded event.</param>
        private protected override void FluentDialog_Loaded(object? sender, RoutedEventArgs e)
        {
            // Call the base method to ensure proper loading.
            base.FluentDialog_Loaded(sender, e);

            // Initialize the running process service and set up event handlers.
            _runningProcessService?.ProcessesToCloseChanged += RunningProcessService_ProcessesToCloseChanged;

            // Catch up on any change raised before the handler was hooked.
            // The reset updates the dialog the same way a change does.
            if (_runningProcessService?.ProcessesToClose is IReadOnlyList<ProcessToClose> processesToClose && !processesToClose.Select(static p => p.Description).SequenceEqual(AppsToCloseCollection.Select(static a => a.Description), StringComparer.OrdinalIgnoreCase))
            {
                AppsToCloseCollection.ResetItems(processesToClose.Select(static p => new AppToClose(p)));
            }
            else if (_continueOnProcessClosure && AppsToCloseCollection.Count is 0)
            {
                // Defensive: if we entered the dialog with zero processes already and ContinueOnProcessClosure
                // is set, fire the auto-continue now that the window is loaded. This is a backstop in case
                // the upstream short-circuit in DialogManager is bypassed.
                ButtonLeft.RaiseEvent(new(ButtonBase.ClickEvent));
            }
        }

        /// <summary>
        /// Handles the click event for the left button in the dialog, setting the dialog result based on the button's
        /// name.
        /// </summary>
        /// <remarks>This method sets the dialog result to either 'Close' or 'Continue' depending on the
        /// button's name before invoking the base class's click handler.</remarks>
        /// <param name="sender">The source of the event, typically the button that was clicked.</param>
        /// <param name="e">The event data associated with the click event.</param>
        private protected override void ButtonLeft_Click(object? sender, RoutedEventArgs e)
        {
            // Set the result and call base method to handle window closure.
            DialogResult = AutomationProperties.GetName(ButtonLeft).Equals(_buttonLeftText, StringComparison.Ordinal) ? CloseAppsDialogResult.Close : CloseAppsDialogResult.Continue;
            base.ButtonLeft_Click(sender, e);
        }

        /// <summary>
        /// Handles the click event for the right button by setting the dialog result to indicate that the action should
        /// be deferred and then closing the dialog.
        /// </summary>
        /// <remarks>This method overrides the base implementation to customize the dialog result before
        /// invoking the base method. Use this event handler to respond to user actions that require deferring the
        /// current operation.</remarks>
        /// <param name="sender">The source of the event, typically the button that was clicked.</param>
        /// <param name="e">The event data associated with the click event.</param>
        private protected override void ButtonRight_Click(object? sender, RoutedEventArgs e)
        {
            // Set the result and call base method to handle window closure.
            DialogResult = CloseAppsDialogResult.Defer;
            base.ButtonRight_Click(sender, e);
        }

        /// <summary>
        /// Handles the timer tick event for the countdown, evaluating whether the countdown duration has elapsed and
        /// determining the appropriate dialog result based on the current application state.
        /// </summary>
        /// <remarks>This method overrides the base timer tick behavior to implement custom logic for
        /// handling countdown expiration in the dialog. It uses the Dispatcher to ensure that any UI updates, such as
        /// setting the dialog result and closing the dialog, are performed on the main UI thread.</remarks>
        /// <param name="state">An optional state object associated with the timer tick event. This parameter can be used to provide
        /// additional context for the event handler, but may be null.</param>
        private protected override void CountdownTimer_Tick(object? state)
        {
            // Call the base timer and test local expiration.
            base.CountdownTimer_Tick(state);
            if (_countdownStopwatch.Elapsed >= _countdownDuration)
            {
                // With Close hidden, time running out defers where it can and closes the apps otherwise.
                bool closeHidden = _hideCloseButton && AppsToCloseCollection.Count > 0;
                DialogResult = _forcedCountdown && (_runningProcessService is null || (AutomationProperties.GetName(ButtonLeft).Equals(_buttonLeftNoProcessesText, StringComparison.Ordinal) && !_hideCloseButton))
                    ? CloseAppsDialogResult.Continue
                    : (_forcedCountdown || closeHidden) && ButtonRight.IsEnabled
                    ? CloseAppsDialogResult.Defer
                    : closeHidden || AutomationProperties.GetName(ButtonLeft).Equals(_buttonLeftText, StringComparison.Ordinal)
                    ? CloseAppsDialogResult.Close
                    : CloseAppsDialogResult.Continue;
                CloseDialog();
            }
        }

        /// <summary>
        /// The message to display when there's no apps to close.
        /// </summary>
        private readonly string _closeAppsNoProcessesMessageText;

        /// <summary>
        /// The message to display when there's apps to close.
        /// </summary>
        private readonly string _closeAppsMessageText;

        /// <summary>
        /// The text for the right button when there's no apps to close.
        /// </summary>
        private readonly string _buttonLeftNoProcessesText;

        /// <summary>
        /// The text for the left button when there's apps to close.
        /// </summary>
        private readonly string _buttonLeftText;

        /// <summary>
        /// The service object for processing running applications.
        /// </summary>
        private readonly RunningProcessService? _runningProcessService;

        /// <summary>
        /// A collection of running apps on the device that require closing.
        /// This property is deliberately public as it's required by WPF to be so.
        /// </summary>
        public ResettableObservableCollection<AppToClose> AppsToCloseCollection { get; } = [];

        /// <summary>
        /// The deadline for deferral, if applicable.
        /// </summary>
        private readonly DateTime? _deferralDeadline;

        /// <summary>
        /// The number of deferrals remaining, if applicable.
        /// </summary>
        private readonly uint? _deferralsRemaining;

        /// <summary>
        /// Indicates whether the continue button should be implied when all processes have closed.
        /// </summary>
        private readonly bool _continueOnProcessClosure;

        /// <summary>
        /// Indicates whether the countdown is forced.
        /// </summary>
        private readonly bool _forcedCountdown;

        /// <summary>
        /// Indicates whether the close button should be hidden.
        /// </summary>
        /// <remarks>This field determines if the close button is visible or not. It is intended for
        /// internal use and should not be modified directly.</remarks>
        private readonly bool _hideCloseButton;

        /// <summary>
        /// Represents the delegate used for logging operations with severity.
        /// </summary>
        /// <remarks>This delegate is invoked to write log messages with optional severity.</remarks>
        private readonly Func<string, LogSeverity, ValueTask> _logAction;

        /// <summary>
        /// App/process icon cache for improved performance
        /// </summary>
        private static readonly Dictionary<string, BitmapSource> _appIconCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Releases the managed resources used by the dialog.
        /// </summary>
        public override void Dispose()
        {
            if (Disposed)
            {
                return;
            }
            _runningProcessService?.ProcessesToCloseChanged -= RunningProcessService_ProcessesToCloseChanged;
            AppsToCloseCollection.CollectionChanged -= AppsToCloseCollection_CollectionChanged;
            base.Dispose();
        }
    }
}
