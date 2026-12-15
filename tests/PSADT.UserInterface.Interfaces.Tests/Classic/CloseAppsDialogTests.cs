using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PSADT.ProcessManagement;
using PSADT.UserInterface.DialogOptions;
using PSADT.UserInterface.DialogResults;
using PSADT.UserInterface.DialogState;
using PSADT.UserInterface.Interfaces.Classic;
using PSADT.UserInterface.Interfaces.Tests.TestHelpers;
using PSAppDeployToolkit.Foundation;
using PSAppDeployToolkit.Logging;
using Xunit;

namespace PSADT.UserInterface.Interfaces.Tests.Classic
{
    /// <summary>
    /// Tests the Classic dialog that asks a user to close applications before a deployment starts.
    /// </summary>
    /// <remarks>
    /// The most conditional dialog in the project: what it shows depends on whether anything is
    /// running, whether deferrals are left, whether a deadline has passed and whether a countdown is
    /// forced, and several of those interact. The tests pick those apart one at a time.
    /// <para>
    /// The process list is real rather than stubbed - the monitoring service enumerates what is actually
    /// running, and there is no way in to substitute that. So the two states are reached by naming
    /// processes whose presence is known either way: the test host itself, which is certainly running,
    /// and a name nothing could be running under. Nothing is ever started or stopped.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "RCS1046:Asynchronous method name should end with 'Async'", Justification = "Test names describe the scenario under test; the async suffix would obscure them.")]
    public sealed class CloseAppsDialogTests
    {
        /// <summary>
        /// Verifies that an ampersand in the application name is shown as given.
        /// </summary>
        /// <remarks>The label shows its text with access keys off.</remarks>
        /// <param name="title">The application title as the deployment supplied it.</param>
        [Theory]
        [InlineData("AT&T Connect")]
        [InlineData("Research & Development Suite")]
        [InlineData("Already && Escaped")]
        [InlineData("No ampersands here")]
        [InlineData("&Leading")]
        [InlineData("Trailing&")]
        public async Task Constructor_ShowsAmpersandsInTheApplicationNameAsGiven(string title)
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["AppTitle"] = title;

            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Label label = FormControls.Find<Label>(dialog, "labelAppName");
            Assert.Equal(title, label.Text);
            Assert.False(label.UseMnemonic);
        }

        /// <summary>
        /// Verifies that every label shows an ampersand as written, not as an access key.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Constructor_ShowsAmpersandsInEveryLabel()
        {
            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            Assert.All(FormControls.All<Label>(dialog), static label => Assert.False(label.UseMnemonic, label.Name));
        }

        /// <summary>
        /// Verifies that a deployment watching nothing has no close-applications section at all.
        /// </summary>
        /// <remarks>
        /// Watching nothing and watching something that turns out not to be running are different
        /// states: the first has no list to show ever, so the section is taken out of the layout, while
        /// the second keeps it in place because a process could start while the dialog is open.
        /// </remarks>
        [Fact]
        public async Task Constructor_RemovesTheProcessSectionWhenNothingIsBeingWatched()
        {
            // Act
            await using CloseAppsDialogState state = new(closeProcesses: null, NoOpLogAsync);
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            Assert.False(FormControls.Holds(dialog, "flowLayoutPanelCloseApps"));
        }

        /// <summary>
        /// Verifies that watching something not currently running keeps the section but hides it.
        /// </summary>
        [Fact]
        public async Task Constructor_KeepsTheProcessSectionHiddenWhenNothingIsRunning()
        {
            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            Assert.True(FormControls.Holds(dialog, "flowLayoutPanelCloseApps"));
            Assert.False(FormControls.IsSetVisible(FormControls.Find<FlowLayoutPanel>(dialog, "flowLayoutPanelCloseApps")));
            Assert.True(FormControls.IsSetVisible(FormControls.Find<Button>(dialog, "buttonContinue")));
            Assert.False(FormControls.Find<Button>(dialog, "buttonCloseProcesses").Enabled);
        }

        /// <summary>
        /// Verifies that a running application is listed for the user to close.
        /// </summary>
        /// <remarks>
        /// The test host is used as the running application because it is the one process a test can be
        /// certain about. What is listed is the description the deployment gave, not the executable
        /// name, since that is what a user would recognise.
        /// </remarks>
        [Fact]
        public async Task Constructor_ListsWhatIsRunning()
        {
            // Act
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            ListBox list = FormControls.Find<ListBox>(dialog, "listBoxCloseProcesses");
            Assert.Equal(RunningApplicationDescription, Assert.Single(list.Items));
            Assert.True(FormControls.Find<Button>(dialog, "buttonCloseProcesses").Enabled);
        }

        /// <summary>
        /// Verifies that hiding the close button also takes away the way past it.
        /// </summary>
        /// <remarks>
        /// The pair is the point. This option is for a deployment that will not let the user close the
        /// applications itself, so leaving Continue enabled would let them past a requirement the
        /// deployment means to enforce.
        /// </remarks>
        [Fact]
        public async Task Constructor_DisablesContinueAsWellWhenTheCloseButtonIsHidden()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["HideCloseButton"] = true;

            // Act
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.False(FormControls.Find<Button>(dialog, "buttonCloseProcesses").Enabled);
            Assert.False(FormControls.Find<Button>(dialog, "buttonContinue").Enabled);
        }

        /// <summary>
        /// Verifies that a countdown running out with Close hidden and no deferral left closes the applications, rather than
        /// waiting on buttons the user can't press.
        /// </summary>
        [Fact]
        public async Task ExpiredCountdown_ClosesApplicationsWithCloseHiddenAndNoDeferralLeft()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["HideCloseButton"] = true;
            table["CountdownDuration"] = TimeSpan.Zero;
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Act
            DialogHost.Run(() => NonPublic.Call(dialog, "CountdownTimer_Tick", null, EventArgs.Empty));

            // Assert
            Assert.Equal(CloseAppsDialogResult.Close, dialog.DialogResult);
        }

        /// <summary>
        /// Verifies that a countdown running out with Close hidden defers while a deferral is left.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ExpiredCountdown_DefersWithCloseHiddenWhileADeferralIsLeft()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["HideCloseButton"] = true;
            table["CountdownDuration"] = TimeSpan.Zero;
            table["DeferralsRemaining"] = 3u;
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Act
            DialogHost.Run(() => NonPublic.Call(dialog, "CountdownTimer_Tick", null, EventArgs.Empty));

            // Assert
            Assert.Equal(CloseAppsDialogResult.Defer, dialog.DialogResult);
        }

        /// <summary>
        /// Verifies that a forced countdown running out defers while a deferral is left.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ExpiredForcedCountdown_DefersWhenADeferralIsAvailable()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["ForcedCountdown"] = true;
            table["CountdownDuration"] = TimeSpan.Zero;
            table["DeferralsRemaining"] = 3u;
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Act
            DialogHost.Run(() => NonPublic.Call(dialog, "CountdownTimer_Tick", null, EventArgs.Empty));

            // Assert
            Assert.Equal(CloseAppsDialogResult.Defer, dialog.DialogResult);
        }

        /// <summary>
        /// Verifies that a deployment offering no deferrals has no deferral section and cannot defer.
        /// </summary>
        [Fact]
        public async Task Constructor_RemovesTheDeferralSectionWhenNothingCanBeDeferred()
        {
            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            Assert.False(FormControls.Holds(dialog, "flowLayoutPanelDeferral"));
            Assert.False(FormControls.Find<Button>(dialog, "buttonDefer").Enabled);
        }

        /// <summary>
        /// Verifies that the number of deferrals left is shown and deferring is offered.
        /// </summary>
        [Fact]
        public async Task Constructor_ShowsHowManyDeferralsAreLeft()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["DeferralsRemaining"] = 3u;

            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.Equal("deferrals remaining 3", FormControls.Find<Label>(dialog, "labelDeferDeadline").Text);
            Assert.True(FormControls.Find<Button>(dialog, "buttonDefer").Enabled);
        }

        /// <summary>
        /// Verifies that running out of deferrals takes the option away.
        /// </summary>
        [Fact]
        public async Task Constructor_RefusesToDeferWhenNoneAreLeft()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["DeferralsRemaining"] = 0u;

            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.False(FormControls.Find<Button>(dialog, "buttonDefer").Enabled);
        }

        /// <summary>
        /// Verifies that unlimited deferrals means the count is not shown.
        /// </summary>
        /// <remarks>
        /// A number is only worth showing when it is running out. With the section left empty it is
        /// dropped altogether, which is what the emptiness check afterwards is for.
        /// </remarks>
        [Fact]
        public async Task Constructor_ShowsNoCountWhenDeferralsAreUnlimited()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["DeferralsRemaining"] = 3u;
            table["UnlimitedDeferrals"] = true;

            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.False(FormControls.Holds(dialog, "flowLayoutPanelDeferral"));
        }

        /// <summary>
        /// Verifies that a deadline still in the future is shown and deferring is offered.
        /// </summary>
        [Fact]
        public async Task Constructor_OffersDeferralUntilTheDeadlinePasses()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["DeferralDeadline"] = DateTime.Now.AddDays(1);

            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.Contains("deferral deadline", FormControls.Find<Label>(dialog, "labelDeferDeadline").Text, StringComparison.Ordinal);
            Assert.True(FormControls.Find<Button>(dialog, "buttonDefer").Enabled);
        }

        /// <summary>
        /// Verifies that a deadline already past takes the option away.
        /// </summary>
        [Fact]
        public async Task Constructor_RefusesToDeferOnceTheDeadlineHasPassed()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["DeferralDeadline"] = DateTime.Now.AddDays(-1);

            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.False(FormControls.Find<Button>(dialog, "buttonDefer").Enabled);
        }

        /// <summary>
        /// Verifies that no countdown means the countdown panel is taken out of the layout.
        /// </summary>
        [Fact]
        public async Task Constructor_RemovesTheCountdownWhenThereIsNone()
        {
            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            Assert.False(FormControls.Holds(dialog, "flowLayoutPanelCountdown"));
        }

        /// <summary>
        /// Verifies that the countdown says it will close applications when there are some to close.
        /// </summary>
        /// <remarks>
        /// The countdown means different things depending on what is running, so it carries different
        /// wording: with applications listed it is counting down to closing them, and with none it is
        /// counting down to continuing. Telling a user their applications are about to be closed when
        /// none are open would be alarming and wrong, which is what makes the pair worth checking.
        /// </remarks>
        [Fact]
        public async Task Constructor_SaysItIsCountingDownToCloseWhenSomethingIsRunning()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["CountdownDuration"] = TimeSpan.FromMinutes(5);

            // Act
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.Equal("counting down to close (Install)", FormControls.Find<Label>(dialog, "labelCountdownMessage").Text);
        }

        /// <summary>
        /// Verifies that the countdown shows the CountdownDefer text when there is nothing to close.
        /// </summary>
        [Fact]
        public async Task Constructor_SaysItIsCountingDownToDeferWhenNothingIsRunning()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["CountdownDuration"] = TimeSpan.FromMinutes(5);

            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.Equal("counting down to defer (Install)", FormControls.Find<Label>(dialog, "labelCountdownMessage").Text);
        }

        /// <summary>
        /// Verifies that a forced countdown shows the CountdownDefer text even with applications running.
        /// </summary>
        /// <remarks>
        /// A forced countdown keeps that text whatever is listed. This is the case where the wording
        /// and the list disagree.
        /// </remarks>
        [Fact]
        public async Task Constructor_SaysItIsCountingDownToDeferWhenTheCountdownIsForced()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["CountdownDuration"] = TimeSpan.FromMinutes(5);
            table["ForcedCountdown"] = true;

            // Act
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.Equal("counting down to defer (Install)", FormControls.Find<Label>(dialog, "labelCountdownMessage").Text);
        }

        /// <summary>
        /// Verifies that a countdown with Close hidden shows the CountdownDefer text while a deferral is left.
        /// </summary>
        /// <remarks>Time running out then defers, though the real text says the deployment will continue.</remarks>
        [Fact]
        public async Task Constructor_SaysItIsCountingDownToDeferWithCloseHiddenWhileADeferralIsLeft()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["CountdownDuration"] = TimeSpan.FromMinutes(5);
            table["HideCloseButton"] = true;
            table["DeferralsRemaining"] = 3u;

            // Act
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.Equal("counting down to defer (Install)", FormControls.Find<Label>(dialog, "labelCountdownMessage").Text);
        }

        /// <summary>
        /// Verifies that a countdown with Close hidden says it will close the applications when no deferral is left.
        /// </summary>
        [Fact]
        public async Task Constructor_SaysItIsCountingDownToCloseWithCloseHiddenAndNoDeferralLeft()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["CountdownDuration"] = TimeSpan.FromMinutes(5);
            table["HideCloseButton"] = true;

            // Act
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Assert
            Assert.Equal("counting down to close (Install)", FormControls.Find<Label>(dialog, "labelCountdownMessage").Text);
        }

        /// <summary>
        /// Verifies that an update listing applications keeps the CountdownDefer text with Close hidden while a deferral is left.
        /// </summary>
        [Fact]
        public async Task ProcessesToCloseChanged_KeepsTheDeferralWordingWithCloseHiddenWhileADeferralIsLeft()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["CountdownDuration"] = TimeSpan.FromMinutes(5);
            table["HideCloseButton"] = true;
            table["DeferralsRemaining"] = 3u;
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);
            object change = ListingWhatIsRunning(state);

            // Act
            string label = DialogHost.Run(() =>
            {
                NonPublic.Call(dialog, "UpdateProcessesToClose", change);
                return FormControls.Find<Label>(dialog, "labelCountdownMessage").Text;
            });

            // Assert
            Assert.Equal("counting down to defer (Install)", label);
        }

        /// <summary>
        /// Verifies that an update listing applications keeps a forced countdown's wording.
        /// </summary>
        /// <remarks>
        /// The constructor gives a forced countdown the CountdownDefer text even with applications running. An update has to
        /// agree, or the label changes meaning whenever the list does.
        /// </remarks>
        [Fact]
        public async Task ProcessesToCloseChanged_KeepsAForcedCountdownsWording()
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["CountdownDuration"] = TimeSpan.FromMinutes(5);
            table["ForcedCountdown"] = true;
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);
            object change = ListingWhatIsRunning(state);

            // Act
            string label = DialogHost.Run(() =>
            {
                NonPublic.Call(dialog, "UpdateProcessesToClose", change);
                return FormControls.Find<Label>(dialog, "labelCountdownMessage").Text;
            });

            // Assert
            Assert.Equal("counting down to defer (Install)", label);
        }

        /// <summary>
        /// Verifies that no custom message means the custom message label is taken out of the layout.
        /// </summary>
        [Fact]
        public async Task Constructor_RemovesTheCustomMessageWhenThereIsNone()
        {
            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            Assert.False(FormControls.Holds(dialog, "labelCustomMessage"));
        }

        /// <summary>
        /// Verifies that each button records the answer it stands for.
        /// </summary>
        /// <remarks>
        /// Unlike the custom dialog, the answers here are fixed values rather than the button captions,
        /// because a caller acts on them: close means the deployment closes the applications itself,
        /// defer means it stops and comes back later, and continue means it proceeds regardless.
        /// </remarks>
        /// <param name="name">The designer's name for the button to click.</param>
        /// <param name="expectedResult">The answer that click should record.</param>
        [Theory]
        [InlineData("buttonCloseProcesses", "Close")]
        [InlineData("buttonDefer", "Defer")]
        [InlineData("buttonContinue", "Continue")]
        public async Task ButtonClick_RecordsTheAnswerItStandsFor(string name, string expectedResult)
        {
            // Arrange: deferrals present so that every button is in the layout to be clicked.
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["DeferralsRemaining"] = 3u;
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Act
            DialogHost.Run(() => FormControls.Click(FormControls.Find<Button>(dialog, name)));

            // Assert
            Assert.Equal(expectedResult, dialog.DialogResult.ToString());
            Assert.True(NonPublic.Field<bool>(dialog, "canClose"));
        }

        /// <summary>
        /// Verifies that the dialog starts out reporting a timeout.
        /// </summary>
        [Fact]
        public async Task Constructor_StartsOutReportingATimeout()
        {
            // Act
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Assert
            Assert.Equal(CloseAppsDialogResult.Timeout, dialog.DialogResult);
        }

        /// <summary>
        /// Verifies that a change in what is running that reaches a dialog already closed is let go, rather than
        /// thrown back at the thread that raised it.
        /// </summary>
        /// <remarks>
        /// The service raises each change from its polling thread, and the dialog only stops listening as it closes,
        /// so a change can be on its way in as the window goes. Windows Forms refuses to marshal to a window that has
        /// gone, and that refusal used to end the polling, then stand in for the user's answer once it was stopped.
        /// </remarks>
        [Fact]
        public async Task ProcessesToCloseChanged_LetsGoOfAChangeArrivingAfterTheDialogHasClosed()
        {
            // Arrange: a dialog that had a window and has since closed.
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);
            DialogHost.Run(() =>
            {
                _ = dialog.Handle;
                dialog.Dispose();
            });

            // Act: raised from another thread, as the service raises it.
            Exception? thrown = await Record.ExceptionAsync(() => Task.Run(() => ProcessesToCloseChanges.RaiseNothingLeft(dialog), TestContext.Current.CancellationToken));

            // Assert
            Assert.Null(thrown);
        }

        /// <summary>
        /// Verifies that a change in what is running is queued for the dialog rather than waited on, so a dialog that
        /// closes before getting to it costs the thread that raised it nothing.
        /// </summary>
        /// <remarks>
        /// Raised while the dialog's thread is busy, a change waits in that thread's queue. Marshalled synchronously,
        /// the raising thread waited with it, and the dialog closing without getting to it failed that wait with an
        /// <see cref="ObjectDisposedException"/>, ending the polling the same way.
        /// </remarks>
        [Fact]
        public async Task ProcessesToCloseChanged_QueuesAChangeRatherThanWaitingOnTheDialog()
        {
            // Arrange: a dialog with a window, whose thread is kept busy until it closes the dialog.
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);
            _ = DialogHost.Run(() => dialog.Handle);
            TaskCompletionSource<bool> busy = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ManualResetEventSlim release = new(initialState: false);
            Task closed = DialogHost.RunAsync(() =>
            {
                _ = busy.TrySetResult(true);
                release.Wait(TestContext.Current.CancellationToken);
                dialog.Dispose();
                return Task.CompletedTask;
            });

            // Act: raised from another thread while the dialog's thread is busy
            Task raised;
            bool returnedWhileBusy;
            try
            {
                // Awaiting the work raises if the dialog's thread never started it.
                Task started = await Task.WhenAny(busy.Task, closed);
                await started;
                raised = Task.Run(() => ProcessesToCloseChanges.RaiseNothingLeft(dialog), TestContext.Current.CancellationToken);
                returnedWhileBusy = await Task.WhenAny(raised, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)) == raised;
            }
            finally
            {
                release.Set();
                await closed;
            }

            // Assert: the raising thread was not held up, and the dialog closing on the change reached nobody.
            _ = await Task.WhenAny(raised);
            Assert.True(returnedWhileBusy, "The thread raising the change waited on the dialog's busy thread.");
            Assert.Null(raised.Exception);
        }

        /// <summary>
        /// Verifies that an update that fails is reported to the dialog manager's handler for unhandled exceptions, as a
        /// failed update to the Fluent dialog is, rather than lost.
        /// </summary>
        /// <remarks>
        /// Once queued, the update runs on the dialog's thread with nothing waiting on it, so that handler is the only
        /// place left to hear of a failure. In the client it ends the process, which is how a fault in a dialog is known.
        /// </remarks>
        [Fact]
        public async Task ProcessesToCloseChanged_ReportsAFailedUpdateToTheDialogManager()
        {
            // Arrange: a dialog with a window, whose log refuses entries from here on.
            InvalidOperationException failure = new("The log refused the entry.");
            bool refuseEntries = false;
            await using CloseAppsDialogState state = NothingRunning((_, _, _) => refuseEntries ? new ValueTask(Task.FromException(failure)) : default);
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);
            _ = DialogHost.Run(() => dialog.Handle);
            refuseEntries = true;

            // Act: raised from another thread, as the service raises it.
            Exception? reported = await DialogHost.ExpectUnhandledExceptionAsync(failure, () => Task.Run(() => ProcessesToCloseChanges.RaiseNothingLeft(dialog), TestContext.Current.CancellationToken));

            // Assert
            Assert.Same(failure, reported);
        }

        /// <summary>
        /// Verifies that a second update in what is running, arriving while the first is logging, leaves the list as the
        /// second has it rather than holding both.
        /// </summary>
        /// <remarks>
        /// Each update logs the change before it finishes, and the dialog's thread takes the next update while that log is
        /// awaited. Updates that set the list across that wait interleave, and one listing the same application twice shows
        /// it twice.
        /// </remarks>
        [Fact]
        public async Task ProcessesToCloseChanged_LeavesTheListAsTheLatestUpdateHasIt()
        {
            // Arrange: a dialog listing the test host, whose log holds each entry from here on until it is released
            List<TaskCompletionSource<bool>> heldEntries = [];
            bool holdEntries = false;
            await using CloseAppsDialogState state = SomethingRunning((_, _, _) =>
            {
                if (!holdEntries)
                {
                    return default;
                }
                TaskCompletionSource<bool> entry = new();
                heldEntries.Add(entry);
                return new ValueTask(entry.Task);
            });
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);
            object change = ListingWhatIsRunning(state);
            holdEntries = true;

            // Act: a second update while the first's log is held, then both released
            DialogHost.Run(() =>
            {
                NonPublic.Call(dialog, "UpdateProcessesToClose", change);
                NonPublic.Call(dialog, "UpdateProcessesToClose", change);
            });
            foreach (TaskCompletionSource<bool> entry in heldEntries)
            {
                _ = entry.TrySetResult(true);
            }

            // Assert: read on the dialog's thread, after the updates have finished there
            object[] listed = DialogHost.Run(() => FormControls.Find<ListBox>(dialog, "listBoxCloseProcesses").Items.Cast<object>().ToArray());
            Assert.Equal(2, heldEntries.Count);
            Assert.Equal(RunningApplicationDescription, Assert.Single(listed));
        }

        /// <summary>
        /// Verifies that loading catches up on a change in what is running that the dialog wasn't yet listening for.
        /// </summary>
        /// <remarks>
        /// The dialog lists what is running when it is built and listens for changes once it loads, and the service raises
        /// a change only once. The list is emptied here to stand in for one that went stale in between.
        /// </remarks>
        [Fact]
        public async Task FormLoad_CatchesUpOnAChangeRaisedBeforeTheDialogListened()
        {
            // Arrange: a dialog built while the test host ran, whose list has since gone stale
            await using CloseAppsDialogState state = SomethingRunning();
            using CloseAppsDialog dialog = Build(SampleOptions.CloseAppsDialog(), state);

            // Act: loaded like a first showing, then closed to unhook everything
            object[] listed = DialogHost.Run(() =>
            {
                ListBox list = FormControls.Find<ListBox>(dialog, "listBoxCloseProcesses");
                list.Items.Clear();
                NonPublic.Call(dialog, "Form_Load", dialog, EventArgs.Empty);
                object[] items = [.. list.Items.Cast<object>()];
                NonPublic.Call(dialog, "Form_FormClosed", dialog, new FormClosedEventArgs(CloseReason.None));
                return items;
            });

            // Assert
            Assert.Equal(RunningApplicationDescription, Assert.Single(listed));
        }

        /// <summary>
        /// Verifies that loading continues on its own when nothing was running from the start and the dialog is set to
        /// continue once the applications close.
        /// </summary>
        /// <remarks>
        /// The last application can close before the dialog is built, after the service has raised its one change. The
        /// list is then empty from the start, and no later change would continue the dialog.
        /// </remarks>
        /// <param name="continueOnProcessClosure">Whether the dialog is set to continue once the applications close.</param>
        /// <param name="expectedResult">The answer the dialog should hold once loaded.</param>
        [Theory]
        [InlineData(true, "Continue")]
        [InlineData(false, "Timeout")]
        public async Task FormLoad_ContinuesWhenNothingWasRunningFromTheStart(bool continueOnProcessClosure, string expectedResult)
        {
            // Arrange
            Hashtable table = SampleOptions.CloseAppsDialog();
            table["ContinueOnProcessClosure"] = continueOnProcessClosure;
            await using CloseAppsDialogState state = NothingRunning();
            using CloseAppsDialog dialog = Build(table, state);

            // Act: loaded like a first showing, then closed to unhook everything
            DialogHost.Run(() =>
            {
                NonPublic.Call(dialog, "Form_Load", dialog, EventArgs.Empty);
                NonPublic.Call(dialog, "Form_FormClosed", dialog, new FormClosedEventArgs(CloseReason.None));
            });

            // Assert
            Assert.Equal(expectedResult, dialog.DialogResult.ToString());
        }

        /// <summary>
        /// The description given to the process the tests use as a running application.
        /// </summary>
        private const string RunningApplicationDescription = "The Test Host";

        /// <summary>
        /// A state watching a process that is certainly running, namely the one running the tests.
        /// </summary>
        /// <returns>The state, which the caller owns.</returns>
        private static CloseAppsDialogState SomethingRunning()
        {
            return SomethingRunning(NoOpLogAsync);
        }

        /// <summary>
        /// A state watching a process that is certainly running, namely the one running the tests, logging through the
        /// given action.
        /// </summary>
        /// <param name="logAction">The action the state logs through.</param>
        /// <returns>The state, which the caller owns.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the test host has no main module.</exception>
        private static CloseAppsDialogState SomethingRunning(Func<string, LogSeverity, string, ValueTask> logAction)
        {
            // Its full path leaves out any other copy of the host.
            using Process current = Process.GetCurrentProcess();
            return new([new ProcessDefinition(current.MainModule?.FileName ?? throw new InvalidOperationException("The test host has no main module."), RunningApplicationDescription)], logAction);
        }

        /// <summary>
        /// Builds the change the process service raises to list what the state's service finds running now.
        /// </summary>
        /// <remarks>Built by reflection, as the change and the service are internal to the assembly that raises it.</remarks>
        /// <param name="state">The state whose service to ask.</param>
        /// <returns>The change.</returns>
        private static object ListingWhatIsRunning(CloseAppsDialogState state)
        {
            object service = NonPublic.Field<object>(state, "RunningProcessService");
            IReadOnlyList<ProcessToClose> running = NonPublic.Property<IReadOnlyList<ProcessToClose>>(service, "ProcessesToClose");
            Type changeType = typeof(ProcessToClose).Assembly.GetType("PSADT.ProcessManagement.ProcessesToCloseChangedEventArgs", throwOnError: true);
            return Activator.CreateInstance(changeType, [running]);
        }

        /// <summary>
        /// A state watching a process nothing could be running under.
        /// </summary>
        /// <returns>The state, which the caller owns.</returns>
        private static CloseAppsDialogState NothingRunning()
        {
            return NothingRunning(NoOpLogAsync);
        }

        /// <summary>
        /// A state watching a process nothing could be running under, logging through the given action.
        /// </summary>
        /// <param name="logAction">The action the state logs through.</param>
        /// <returns>The state, which the caller owns.</returns>
        private static CloseAppsDialogState NothingRunning(Func<string, LogSeverity, string, ValueTask> logAction)
        {
            return new([new ProcessDefinition("psadt-no-such-process-4f2b9c", "Nothing At All")], logAction);
        }

        /// <summary>
        /// Builds a close-applications dialog on the shared apartment from the given options and state.
        /// </summary>
        /// <param name="table">The options to build it from.</param>
        /// <param name="state">The state to build it with.</param>
        /// <returns>The dialog, which the caller owns.</returns>
        private static CloseAppsDialog Build(Hashtable table, CloseAppsDialogState state)
        {
            return DialogHost.Run(() => new CloseAppsDialog(new CloseAppsDialogOptions(DeploymentType.Install, table), state));
        }

        /// <summary>
        /// A logging action that records nothing, since none of these tests are about what was logged.
        /// </summary>
        /// <param name="message">The message that would have been logged.</param>
        /// <param name="severity">The severity it would have been logged at.</param>
        /// <param name="source">The command that would have logged it.</param>
        /// <returns>A completed task.</returns>
        private static ValueTask NoOpLogAsync(string message, LogSeverity severity, string source)
        {
            return default;
        }
    }
}
