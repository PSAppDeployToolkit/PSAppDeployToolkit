using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using PSADT.ProcessManagement;
using PSADT.UserInterface.DialogOptions;
using PSADT.UserInterface.DialogResults;
using PSADT.UserInterface.DialogState;
using PSAppDeployToolkit.Logging;

namespace PSADT.UserInterface.Interfaces.Classic
{
    /// <summary>
    /// Close applications dialog form.
    /// </summary>
    internal sealed partial class CloseAppsDialog : ClassicDialog, IModalDialog
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="CloseAppsDialog"/> class.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is necessary here.")]
        internal CloseAppsDialog() : this(null!, null!)
        {
            if (LicenseManager.UsageMode is LicenseUsageMode.Runtime)
            {
                throw new NotSupportedException("This constructor cannot be used in runtime mode.");
            }
        }

        /// <summary>
        /// Initializes a new instance of the CloseAppsDialog class using the specified dialog options and state
        /// information.
        /// </summary>
        /// <remarks>This constructor sets up the dialog's user interface elements and behavior based on
        /// the provided options and state. It applies user-defined settings, manages the visibility and enabled state
        /// of controls, and configures process and deferral displays according to the current application
        /// context.</remarks>
        /// <param name="options">The options that configure the dialog's appearance and behavior, including messages, button visibility,
        /// countdown settings, and deferral options. Cannot be null.</param>
        /// <param name="state">The current state of the dialog, including the running process service and any logging actions to be used
        /// during the dialog's operation.</param>
        internal CloseAppsDialog(CloseAppsDialogOptions options, CloseAppsDialogState state) : base(options, CloseAppsDialogResult.Timeout)
        {
            // Initialise the form and reset the control order.
            // The designer tries to add its controls ahead of the base's.
            InitializeComponent();
            SuspendLayout();
            flowLayoutPanelBase.SuspendLayout();
            flowLayoutPanelDialog.SuspendLayout();

            // Apply options to the form if we have any (i.e. not in the designer).
            if (options is not null)
            {
                // Set up main options.
                labelWelcomeMessage.Text = StripFormattingTags(options.Strings.Classic.WelcomeMessage);
                labelAppName.Text = StripFormattingTags(AmpersandRegex.Replace(options.AppTitle, "&&"));
                labelCloseProcessesMessage.Text = StripFormattingTags(options.Strings.Classic.CloseAppsMessage);
                labelDeferralExpiryMessage.Text = StripFormattingTags(options.Strings.Classic.ExpiryMessage);
                labelDeferWarningMessage.Text = StripFormattingTags(options.Strings.Classic.ExpiryWarning);
                buttonCloseProcesses.Text = StripFormattingTags(options.Strings.Classic.ButtonClose);
                buttonDefer.Text = StripFormattingTags(options.Strings.Classic.ButtonDefer);
                buttonContinue.Text = StripFormattingTags(options.Strings.Classic.ButtonContinue);
                toolTipButtonContinue.RemoveAll();
                hideCloseButton = options.HideCloseButton;
                forcedCountdown = options.ForcedCountdown;
                countdownDuration = options.CountdownDuration;
                countdownClose = StripFormattingTags(options.Strings.Classic.CountdownClose);
                countdownDefer = StripFormattingTags(options.Strings.Classic.CountdownDefer);
                buttonContinueToolTipText = StripFormattingTags(options.Strings.Classic.ButtonContinueTooltip);
                continueOnProcessClosure = options.ContinueOnProcessClosure;

                // Set up the picturebox.
                SetPictureBox(pictureBanner, options);

                // Set the custom message text if we have one.
                if (options.CustomMessageText is not null)
                {
                    ArgumentException.ThrowIfNullOrWhiteSpace(options.CustomMessageText);
                    labelCustomMessage.Text = StripFormattingTags(options.CustomMessageText);
                }
                else
                {
                    flowLayoutPanelDialog.Controls.Remove(labelCustomMessage);
                }

                // Set up the process service.
                listBoxCloseProcesses.Items.Clear();
                if (state.RunningProcessService is not null)
                {
                    // Get the current running apps and amend the form accordingly.
                    object[] runningApps = [.. (runningProcessService = state.RunningProcessService).ProcessesToClose.Select(static p => p.Description)];
                    if (runningApps.Length > 0)
                    {
                        toolTipButtonContinue.SetToolTip(buttonContinue, buttonContinueToolTipText);
                        listBoxCloseProcesses.Items.AddRange(runningApps);
                        if (hideCloseButton)
                        {
                            buttonCloseProcesses.Enabled = false;
                            buttonContinue.Enabled = false;
                        }
                    }
                    else
                    {
                        flowLayoutPanelCloseApps.Visible = false;
                        buttonCloseProcesses.Enabled = false;
                        buttonCloseProcesses.Visible = false;
                    }
                }
                else
                {
                    flowLayoutPanelDialog.Controls.Remove(flowLayoutPanelCloseApps);
                    buttonCloseProcesses.Enabled = false;
                    buttonCloseProcesses.Visible = false;
                }

                // Set up our deferrals display.
                if (!((options.DeferralsRemaining is null) && (options.DeferralDeadline is null)))
                {
                    labelDeferDeadline.Text = null;
                    if (options.DeferralsRemaining is not null && !options.UnlimitedDeferrals)
                    {
                        labelDeferDeadline.Text = StripFormattingTags($"{options.Strings.Classic.DeferralsRemaining} {options.DeferralsRemaining}".Trim());
                        if (options.DeferralsRemaining <= 0)
                        {
                            buttonDefer.Enabled = false;
                        }
                    }
                    if (options.DeferralDeadline is not null)
                    {
                        labelDeferDeadline.Text = StripFormattingTags($"{labelDeferDeadline.Text}{Environment.NewLine}{options.Strings.Classic.DeferralDeadline} {options.DeferralDeadline.Value.ToString(DateTimeFormatInfo.CurrentInfo.RFC1123Pattern, CultureInfo.CurrentCulture) + options.DeferralDeadline.Value.ToString("zzz", CultureInfo.CurrentCulture)}".Trim());
                        if (options.DeferralDeadline <= DateTime.Now)
                        {
                            buttonDefer.Enabled = false;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(labelDeferDeadline.Text))
                    {
                        flowLayoutPanelDialog.Controls.Remove(flowLayoutPanelDeferral);
                    }
                }
                else
                {
                    flowLayoutPanelDialog.Controls.Remove(flowLayoutPanelDeferral);
                    buttonDefer.Enabled = false;
                }

                // Set the countdown timer.
                if (countdownDuration is not null)
                {
                    countdownTimer.Interval = 1000;
                    countdownStopwatch = state.CountdownStopwatch;
                    labelCountdownMessage.Text = listBoxCloseProcesses.Items.Count > 0 ? GetCountdownMessageForApps() : countdownDefer;
                }
                else
                {
                    flowLayoutPanelDialog.Controls.Remove(flowLayoutPanelCountdown);
                }

                // Set up the log action.
                logAction = state.LogAction;
            }

            // Resume the dialog now that we've applied any options.
            flowLayoutPanelDialog.ResumeLayout(performLayout: false);
            flowLayoutPanelDialog.PerformLayout();
            flowLayoutPanelBase.ResumeLayout(performLayout: false);
            flowLayoutPanelBase.PerformLayout();
            ResumeLayout();
            PerformLayout();
        }

        /// <summary>
        /// Handles the form's load event to perform initialization tasks and set up event handlers required for the
        /// form's operation.
        /// </summary>
        /// <remarks>This method ensures that base class initialization is performed, subscribes to
        /// process change notifications, and starts the countdown timer if it is available and not already running. It
        /// is intended to be called automatically when the form is loaded. A change the service raised before then is
        /// caught up on here, as the service only raises one once.</remarks>
        /// <param name="sender">The source of the event, typically the form or control that triggered the load event.</param>
        /// <param name="e">An EventArgs instance containing the event data associated with the load event.</param>
        private protected override void Form_Load(object? sender, EventArgs e)
        {
            // Perform the base event.
            base.Form_Load(sender, e);

            // Initialize the running process service and set up event handlers.
            runningProcessService?.ProcessesToCloseChanged += RunningProcessService_ProcessesToCloseChanged;

            // Catch up on any change raised before the handler was hooked.
            if (runningProcessService?.ProcessesToClose is IReadOnlyList<ProcessToClose> processesToClose && !processesToClose.Select(static p => p.Description).SequenceEqual(listBoxCloseProcesses.Items.Cast<string>(), StringComparer.OrdinalIgnoreCase))
            {
                UpdateProcessesToClose(new(processesToClose));
            }
            else if (continueOnProcessClosure && listBoxCloseProcesses.Items.Count is 0)
            {
                // Continue now if nothing was running when the dialog was built.
                ButtonRight_Click(buttonContinue, EventArgs.Empty);
            }

            // Start the counterdown timer if we have one.
            if (countdownStopwatch is not null)
            {
                if (!countdownStopwatch.IsRunning)
                {
                    countdownStopwatch.Start();
                }
                countdownTimer.Start();
            }
        }

        /// <summary>
        /// Handles the FormClosed event by disposing the countdown timer and unhooking event handlers.
        /// </summary>
        /// <remarks>Disposes managed resources that must be released before the designer-generated
        /// Dispose method runs.</remarks>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private protected override void Form_FormClosed(object? sender, FormClosedEventArgs e)
        {
            // Unhook the event handlers.
            runningProcessService?.ProcessesToCloseChanged -= RunningProcessService_ProcessesToCloseChanged;

            // Stop our timer so it can be disposed of properly by the form.
            countdownTimer.Stop();

            // Call through to the base method to ensure it's processed also.
            base.Form_FormClosed(sender, e);
        }

        /// <summary>
        /// Handles the click event for the left button, closing the dialog and indicating that the application should
        /// be closed.
        /// </summary>
        /// <remarks>Sets the dialog result to indicate that the application should close before invoking
        /// the base implementation.</remarks>
        /// <param name="sender">The source of the event, typically the button that was clicked.</param>
        /// <param name="e">An object that contains the event data.</param>
        private protected override void ButtonLeft_Click(object? sender, EventArgs e)
        {
            DialogResult = CloseAppsDialogResult.Close;
            base.ButtonLeft_Click(sender, e);
        }

        /// <summary>
        /// Handles the click event for the middle button and sets the dialog result to indicate that the action should
        /// be deferred.
        /// </summary>
        /// <remarks>This method sets the dialog result to <see cref="CloseAppsDialogResult.Defer"/>
        /// before invoking the base implementation. Use this to defer the current dialog action when the middle button
        /// is clicked.</remarks>
        /// <param name="sender">The source of the event, typically the button that was clicked.</param>
        /// <param name="e">An object that contains the event data.</param>
        private protected override void ButtonMiddle_Click(object? sender, EventArgs e)
        {
            DialogResult = CloseAppsDialogResult.Defer;
            base.ButtonMiddle_Click(sender, e);
        }

        /// <summary>
        /// Handles the event when the right button is clicked, indicating that the user wishes to continue with the
        /// operation.
        /// </summary>
        /// <remarks>Sets the dialog result to indicate continuation before invoking the base
        /// implementation of the click event.</remarks>
        /// <param name="sender">The source of the event, typically the button that was clicked.</param>
        /// <param name="e">An EventArgs object that contains the event data.</param>
        private protected override void ButtonRight_Click(object? sender, EventArgs e)
        {
            DialogResult = CloseAppsDialogResult.Continue;
            base.ButtonRight_Click(sender, e);
        }

        /// <summary>
        /// Handles the timer tick event for the countdown, updating the countdown display and performing the
        /// appropriate action when the countdown reaches zero.
        /// </summary>
        /// <remarks>This method ensures that the countdown label is updated on the UI thread and triggers
        /// the correct action based on the countdown's completion and dialog state. It is intended for use with a timer
        /// that periodically updates the countdown in a user interface.</remarks>
        /// <param name="sender">The source of the event, typically the timer that triggered the tick event.</param>
        /// <param name="e">An EventArgs object that contains the event data.</param>
        /// <exception cref="InvalidProgramException">Thrown if the countdown timer ticks but the required countdown duration or stopwatch is not set. This indicates a programming error in the dialog's implementation.</exception>
        private void CountdownTimer_Tick(object? sender, EventArgs e)
        {
            if (countdownDuration is null)
            {
                throw new InvalidProgramException("Countdown timer ticked but no duration was set. This should never happen.");
            }
            if (countdownStopwatch is null)
            {
                throw new InvalidProgramException("Countdown timer ticked but no stopwatch was set. This should never happen.");
            }
            TimeSpan remaining = countdownDuration.Value - countdownStopwatch.Elapsed;
            if (remaining < TimeSpan.Zero)
            {
                remaining = TimeSpan.Zero;
            }
            labelCountdown.Text = FormatTime(remaining);
            if (remaining <= TimeSpan.Zero)
            {
                // With Close hidden, time running out defers where it can and closes the apps otherwise.
                bool closeHidden = hideCloseButton && listBoxCloseProcesses.Items.Count > 0;
                if (forcedCountdown && (runningProcessService is null || (listBoxCloseProcesses.Items.Count is 0 && !hideCloseButton)))
                {
                    buttonContinue.PerformClick();
                }
                else if ((forcedCountdown || closeHidden) && buttonDefer.Enabled)
                {
                    ButtonMiddle_Click(buttonDefer, EventArgs.Empty);
                }
                else if (closeHidden)
                {
                    ButtonLeft_Click(buttonCloseProcesses, EventArgs.Empty);
                }
                else if (buttonCloseProcesses.CanFocus)
                {
                    buttonCloseProcesses.PerformClick();
                }
                else
                {
                    buttonContinue.PerformClick();
                }
            }
        }

        /// <summary>
        /// Handles the event that occurs when the list of processes to be closed changes, queuing the update of the user
        /// interface on the dialog's thread.
        /// </summary>
        /// <param name="sender">The source of the event, typically the service instance that monitors running processes.</param>
        /// <param name="e">An object containing event data, including the updated list of processes that need to be closed.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0058:Expression value is never used", Justification = "We can't suppress a mix of object/void returns.")]
        private void RunningProcessService_ProcessesToCloseChanged(object? sender, ProcessesToCloseChangedEventArgs e)
        {
            // Queue the update rather than make the service's thread wait.
            try
            {
                BeginInvoke(() => UpdateProcessesToClose(e));
            }
            catch (InvalidOperationException) when (!IsHandleCreated)
            {
                // The dialog closed between the change being raised and reaching it, leaving nothing to update.
            }
        }

        /// <summary>
        /// Updates the user interface to reflect the current state of running processes that require user action.
        /// </summary>
        /// <remarks>This method updates UI elements to display the current processes that must be closed
        /// by the user. If there are processes to close, it lists them and enables the relevant controls. If no
        /// processes remain, it updates the UI to indicate that no action is required and may automatically continue if
        /// configured. The dialog is set before the change is logged, as the dialog's thread takes the next update while
        /// the log is awaited. As with the Fluent dialog's update, a failure is rethrown on this thread for the dialog
        /// manager's unhandled exception handler rather than lost in a task nobody awaits.</remarks>
        /// <param name="e">An object containing event data, including the updated list of processes that need to be closed.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "A failure has to reach the dialog manager's unhandled exception handler, as the Fluent dialog's does.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1046:Asynchronous method name should end with 'Async'", Justification = "This method is not awaitable.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0155:Do not use async void methods", Justification = "A failure has to reach the dialog manager's unhandled exception handler, as the Fluent dialog's does.")]
        private async void UpdateProcessesToClose(ProcessesToCloseChangedEventArgs e)
        {
            listBoxCloseProcesses.Items.Clear();
            if (e.ProcessesToClose.Count > 0)
            {
                object[] runningApps = [.. e.ProcessesToClose.Select(static p => p.Description)];
                toolTipButtonContinue.SetToolTip(buttonContinue, buttonContinueToolTipText);
                listBoxCloseProcesses.Items.AddRange(runningApps);
                labelCountdownMessage.Text = GetCountdownMessageForApps();
                flowLayoutPanelCloseApps.Visible = true;
                buttonCloseProcesses.Enabled = true;
                buttonCloseProcesses.Visible = true;
                if (hideCloseButton)
                {
                    buttonCloseProcesses.Enabled = false;
                    buttonContinue.Enabled = false;
                }
                if (logAction is not null)
                {
                    await logAction($"The running processes have changed. Updating the apps to close: ['{string.Join("', '", runningApps)}']...", LogSeverity.Info);
                }
            }
            else
            {
                toolTipButtonContinue.RemoveAll();
                labelCountdownMessage.Text = countdownDefer;
                flowLayoutPanelCloseApps.Visible = false;
                buttonCloseProcesses.Enabled = false;
                buttonCloseProcesses.Visible = false;
                buttonContinue.Enabled = true;
                if (logAction is not null)
                {
                    await logAction("Previously detected running processes are no longer running.", LogSeverity.Info);
                }

                // Continue only if no later update has listed anything since.
                if (continueOnProcessClosure && listBoxCloseProcesses.Items.Count is 0)
                {
                    buttonContinue.PerformClick();
                }
            }
        }

        /// <summary>
        /// Gets the countdown message for when applications are listed, worded for how the countdown ends.
        /// </summary>
        /// <remarks>It ends in a deferral when forced, or with Close hidden while a deferral is left.</remarks>
        /// <returns>The deferral message for a countdown that ends in one, otherwise the closing message.</returns>
        private string? GetCountdownMessageForApps()
        {
            return forcedCountdown || (hideCloseButton && buttonDefer.Enabled) ? countdownDefer : countdownClose;
        }

        /// <summary>
        /// The service object used to update running processes within this form.
        /// </summary>
        private readonly RunningProcessService? runningProcessService;

        /// <summary>
        /// Text used on the continue button's tooltip.
        /// </summary>
        private readonly string? buttonContinueToolTipText;

        /// <summary>
        /// Indicates whether the continue button should be implied when all processes have closed.
        /// </summary>
        private readonly bool continueOnProcessClosure;

        /// <summary>
        /// The stopwatch to keep track of the elapsed time.
        /// </summary>
        private readonly Stopwatch? countdownStopwatch;

        /// <summary>
        /// The time span until the automatic restart is required.
        /// </summary>
        private readonly TimeSpan? countdownDuration;

        /// <summary>
        /// The string to display on the countdown when there's no apps to close.
        /// </summary>
        private readonly string? countdownDefer;

        /// <summary>
        /// The string to display on the countdown when there's apps to close.
        /// </summary>
        private readonly string? countdownClose;

        /// <summary>
        /// Whether the countdown is considered "forced" or not.
        /// </summary>
        private readonly bool forcedCountdown;

        /// <summary>
        /// Indicates whether the close button should be hidden.
        /// </summary>
        private readonly bool hideCloseButton;

        /// <summary>
        /// Represents the delegate used for logging operations with severity.
        /// </summary>
        /// <remarks>This delegate is invoked to write log messages with optional severity.</remarks>
        private readonly Func<string, LogSeverity, ValueTask>? logAction;

        /// <summary>
        /// A regular expression used to replace single ampersands with double ampersands, while preserving existing double ampersands. This is necessary because in Windows Forms, a single ampersand is used to denote an accelerator key (e.g., "&amp;File" would display as "File" with 'F' underlined), while a double ampersand is displayed as a literal ampersand character. The regex uses negative lookbehind and lookahead assertions to ensure that only single ampersands that are not already part of a double ampersand sequence are replaced, allowing for correct display of text that includes ampersands without unintended accelerator keys.
        /// </summary>
        private static readonly Regex AmpersandRegex = new("(?<!&)&(?!&)", RegexOptions.Compiled);
    }
}
