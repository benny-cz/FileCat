using System.Diagnostics;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Core.State;
using FileCat.Remote.Sftp;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class TransferDestinationValidationTests
{
    [AvaloniaTheory]
    [InlineData("Only files matching:", "*.txt")]
    [InlineData("Speed limit (MB/s):", "0.1")]
    public async Task Enter_in_a_transfer_option_starts_the_ready_copy(string fieldName, string value)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string source = Path.Combine(root, "files", "a.txt");
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            var pending = OperationDialogs.ShowTransferAsync(vm, new TransferDialogInput(JobKind.Copy,
                [ItemRef.ForFileSystemPath(source, EntryKind.File)], LocalizedText.Foreign("1 file"),
                target + Path.DirectorySeparatorChar, null, 0, false)
                { BaseLocation = vm.ActiveTab?.Location });
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<Expander>()
                .Single(e => Equals(e.Header, "Options")).IsExpanded = true;
            window.UpdateLayout();
            var field = window.GetVisualDescendants().OfType<TextBox>()
                .Single(c => AutomationProperties.GetName(c) == fieldName);
            var start = window.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, "Copy"));
            field.Text = value;
            await Until(() => start.IsEnabled);
            Assert.True(field.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var result = Assert.IsType<TransferDialogResult>(await pending.WaitAsync(
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.False(result.Queue);
            Assert.Equal(target, result.ResolvedDestination!.Path.TrimEnd(Path.DirectorySeparatorChar));
            if (fieldName == "Speed limit (MB/s):") Assert.True(result.Options.RateLimit > 0);
            else Assert.NotNull(result.Options.Filter);
            Assert.Empty(services.Jobs.Jobs);

            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++)
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                Assert.True(ready(), "The transfer form did not settle.");
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Windows_panel_move_reviews_an_explicit_case_change(bool directory, bool distinctTarget)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && DesktopReleaseFeatures.DestinationPanelReview,
            "Use a Windows H staging build.");
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: true);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string folder = Directory.CreateDirectory(Path.Combine(root, "move-review")).FullName;
            if (distinctTarget)
            {
                using var enable = Process.Start(new ProcessStartInfo("fsutil.exe")
                {
                    ArgumentList = { "file", "setCaseSensitiveInfo", folder, "enable" },
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                })!;
                string details = await enable.StandardOutput.ReadToEndAsync(ct) + await enable.StandardError.ReadToEndAsync(ct);
                await enable.WaitForExitAsync(ct);
                Assert.SkipUnless(enable.ExitCode == 0, "Needs a case-sensitive NTFS folder. " + details.Trim());
            }
            string source = Path.Combine(folder, "item"), target = Path.Combine(folder, "ITEM");
            if (directory) File.WriteAllText(Path.Combine(Directory.CreateDirectory(source).FullName, "child"), "source");
            else File.WriteAllText(source, "source");
            if (distinctTarget) File.WriteAllText(target, "existing");
            // NTFS refreshes a folder's times in its parent's entry lazily; an explicit time settles both copies before
            // the panels list it, so a refresh between listing and review cannot make the row stale.
            if (directory) Directory.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(-1));

            var tab = vm.ActiveTab!;
            var targetTab = vm.Workspace.Panels.Single(panel => panel != tab.Panel).ActiveTab!;
            tab.Navigate(Location.FileSystem(folder));
            targetTab.Navigate(Location.FileSystem(folder));
            await Until(() => tab.Listing.State == ListingState.Complete && targetTab.Listing.State == ListingState.Complete);
            Assert.True(tab.Listing.FocusName("item"));
            Assert.True(tab.Listing.TryGetFocused(out var focused));
            Assert.Equal("item", focused.Name);

            var operation = vm.ExecuteAsync(CommandIds.Move);
            await Until(() => vm.Dialogs.IsOpen);
            window.UpdateLayout();
            var controls = window.GetVisualDescendants().ToArray();
            var destination = controls.OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Destination");
            var mapping = controls.OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Destination interpretation");
            var move = controls.OfType<Button>().Single(button => Equals(button.Content, "Move"));
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.Text?.Contains("already in this folder", StringComparison.Ordinal) == true));
            Assert.False(move.IsEnabled);
            Assert.Empty(services.Jobs.Jobs);

            mapping.SelectedIndex = 2;
            destination.Text = target;
            await Until(() => move.IsEnabled);
            move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await operation;
            var job = Assert.Single(services.Jobs.Jobs);
            if (distinctTarget)
            {
                await Until(() => job.Decision is not null || job.State.IsFinished());
                var pending = Assert.IsType<PendingDecision>(job.Decision);
                var conflict = Assert.IsType<ConflictRequest>(pending.Request);
                Assert.False(conflict.SameItem);
                Assert.True(pending.TryResolve(new(DecisionAction.Skip)));
            }
            await Until(() => job.State.IsFinished() && !services.Jobs.HasActiveWork);
            if (distinctTarget)
            {
                Assert.Equal(JobState.CompletedWithIssues, job.State);
                Assert.Equal("source", File.ReadAllText(source));
                Assert.Equal("existing", File.ReadAllText(target));
                return;
            }
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(["ITEM"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
            Assert.Equal("source", File.ReadAllText(directory ? Path.Combine(target, "child") : target));

            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20, ct);
                Assert.True(ready());
            }
        }
        finally
        {
            ((OverlayDialogService)vm.Dialogs).CancelAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Desktop_copy_reviews_the_visible_mark_as_an_exact_name_and_writes_only_that_copy()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "review-source")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(root, "review-target")).FullName;
            File.WriteAllBytes(Path.Combine(source, "a.bin"), [0x41, 0, 0x61]);
            File.WriteAllBytes(Path.Combine(source, "b.bin"), [0x42, 0, 0x62]);
            var tab = vm.ActiveTab!;
            var targetTab = vm.Workspace.Panels.Single(panel => panel != tab.Panel).ActiveTab!;
            tab.Navigate(Location.FileSystem(source));
            targetTab.Navigate(Location.FileSystem(target));
            await Until(() => tab.Listing.State == ListingState.Complete && targetTab.Listing.State == ListingState.Complete);
            tab.Listing.MarkNames(["a.bin", "b.bin"], true);
            Assert.True(Mask.TryParse("a.bin", out var filter, out _));
            tab.Listing.Filter = filter;
            await Until(() => tab.Listing.ViewSpecVersion == tab.Listing.AppliedViewSpecVersion);

            var operation = vm.ExecuteAsync(CommandIds.Copy);
            await Until(() => vm.Dialogs.IsOpen);
            window.UpdateLayout();
            var controls = window.GetVisualDescendants().ToArray();
            var input = controls.OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Destination");
            string exact = Path.Combine(target, "only-label");
            input.Text = exact;
            var include = controls.OfType<CheckBox>().Single(box => box.Content?.ToString()?.Contains("hidden by the filter") == true);
            include.IsChecked = false;
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.Text?.Contains("Choose Into folder or Use exact name") == true));
            var copy = controls.OfType<Button>().Single(button => Equals(button.Content, "Copy"));
            Assert.False(copy.IsEnabled);
            Assert.Empty(services.Jobs.Jobs);
            var mapping = controls.OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Destination interpretation");
            mapping.SelectedIndex = 2;
            await Until(() => copy.IsEnabled);
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await operation;
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished());
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal([exact], Directory.GetFileSystemEntries(target));
            Assert.Equal(new byte[] { 0x41, 0, 0x61 }, File.ReadAllBytes(exact));
            var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(services.Paths.JournalDirectory, "*.fcj")));
            var begin = Assert.Single(journal, record => record.Type == "begin");
            Assert.Equal("only-label", begin.Get("newName"));
            Assert.Equal(1, begin.Node["sourceCount"]!.GetValue<int>());
            Assert.Equal("Completed", journal[^1].Get("state"));
        }
        finally
        {
            ((OverlayDialogService)vm.Dialogs).CancelAll();
            AccessibilityTests.Close(services, window, root);
        }

        static async Task Until(Func<bool> ready)
        {
            for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.True(ready());
        }
    }

    [AvaloniaTheory]
    [InlineData(RemoteProtocols.Sftp)]
    [InlineData(RemoteProtocols.Ftp)]
    [InlineData(RemoteProtocols.FtpExplicitTls)]
    [InlineData(RemoteProtocols.FtpImplicitTls)]
    public async Task Remote_replace_warning_follows_destination_and_conflict_choice(string protocol)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var profile = new RemoteProfile
            {
                Host = "owned.invalid", User = "test", Protocol = protocol,
                Port = RemoteProtocols.DefaultPort(protocol),
            };
            services.Settings.RemoteProfiles.Add(profile);
            var remote = SftpProvider.At(profile, "/owned");
            string local = Directory.CreateDirectory(Path.Combine(root, "local-target")).FullName;
            var pending = OperationDialogs.ShowTransferAsync(vm, new TransferDialogInput(JobKind.Copy,
                [ItemRef.ForFileSystemPath(Path.Combine(root, "files", "a.txt"), EntryKind.File)],
                LocalizedText.Foreign("1 file"), "/owned", null, 0, false)
            {
                BaseLocation = remote, InitialLocation = remote,
            });
            await Until(() => vm.Dialogs.IsOpen);
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<Expander>()
                .Single(e => Equals(e.Header, "Options")).IsExpanded = true;
            window.UpdateLayout();
            var warning = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => AutomationProperties.GetAutomationId(t) == "Remote replacement concurrency warning");
            var spokenWarnings = new List<string>();
            var warningPeer = ControlAutomationPeer.CreatePeerForElement(warning);
            warningPeer.PropertyChanged += (_, e) =>
            {
                if (e.Property == AutomationElementIdentifiers.NameProperty)
                    spokenWarnings.Add((string)e.NewValue!);
            };
            var conflicts = window.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => c.ItemsSource?.Cast<object>().Any(item => Equals(item, "Replace if the incoming item is newer")) == true);
            var destination = window.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == "Destination");
            Assert.False(warning.IsVisible);
            await Until(() => window.GetVisualDescendants().OfType<Button>()
                .Any(b => Equals(b.Content, "Copy") && b.IsEnabled));

            conflicts.SelectedIndex = 2;
            await Until(() => warning.IsVisible);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(OperationDialogs.RemoteReplacementWarning, warning.Text);
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(warning));
            Assert.Equal(warning.Text, AutomationProperties.GetHelpText(conflicts));
            await Until(() => spokenWarnings.Count == 1);
            Assert.Equal([OperationDialogs.RemoteReplacementWarning], spokenWarnings);
            conflicts.SelectedIndex = 3;
            Assert.True(warning.IsVisible);
            await Until(() => spokenWarnings.Count == 2);
            Assert.Equal(2, spokenWarnings.Count);
            conflicts.SelectedIndex = 4;
            Assert.False(warning.IsVisible);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, spokenWarnings.Count);
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(conflicts)));

            conflicts.SelectedIndex = 2;
            Assert.True(warning.IsVisible);
            await Until(() => spokenWarnings.Count == 3);
            Assert.Equal(3, spokenWarnings.Count);
            destination.Text = local + Path.DirectorySeparatorChar;
            await Until(() => !warning.IsVisible);
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(conflicts)));
            ((OverlayDialogService)vm.Dialogs).CancelAll();
            Assert.Null(await pending);
            Assert.Empty(services.Jobs.Jobs);

            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20, ct);
                Assert.True(ready(), "The remote replacement warning did not settle.");
            }
        }
        finally
        {
            ((OverlayDialogService)vm.Dialogs).CancelAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Main_commands_cannot_stack_a_second_review_behind_an_open_copy_form()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var listing = vm.ActiveTab!.Listing;
            for (int i = 0; i < 250 && listing.State != FileCat.Core.Listing.ListingState.Complete; i++)
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.Equal(FileCat.Core.Listing.ListingState.Complete, listing.State);
            listing.SetFocus(1);
            Assert.True(vm.GetAvailability(CommandIds.Copy).Enabled);
            var firstReview = vm.ExecuteAsync(CommandIds.Copy);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            for (int i = 0; i < 250 && !dialogs.IsOpen; i++)
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.True(dialogs.IsOpen);
            window.UpdateLayout();
            var destination = window.GetVisualDescendants().OfType<TextBox>()
                .Single(c => AutomationProperties.GetName(c) == "Destination");
            Assert.Single(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("backdrop"));

            // An AX action can invoke an obscured button directly. It must not create
            // another review or delete anything while the first review owns focus.
            var secondCopy = vm.ExecuteAsync(CommandIds.Copy);
            var secondDelete = vm.ExecuteAsync(CommandIds.DeletePermanent);
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.True(secondCopy.IsCompletedSuccessfully);
            Assert.True(secondDelete.IsCompletedSuccessfully);
            Assert.False(firstReview.IsCompleted);
            Assert.Same(destination, window.GetVisualDescendants().OfType<TextBox>()
                .Single(c => AutomationProperties.GetName(c) == "Destination"));
            Assert.Single(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("backdrop"));
            Assert.Empty(services.Jobs.Jobs);
            Assert.True(File.Exists(Path.Combine(root, "files", "a.txt")));

            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await firstReview;
            Assert.False(dialogs.IsOpen);
        }
        finally
        {
            ((OverlayDialogService)vm.Dialogs).CancelAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Invalid_filter_stays_in_the_same_form_until_queue_options_are_corrected()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string source = Path.Combine(root, "files", "a.txt");
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            var pending = OperationDialogs.ShowTransferAsync(vm, new TransferDialogInput(JobKind.Copy,
                [ItemRef.ForFileSystemPath(source, EntryKind.File)], LocalizedText.Foreign("1 file"),
                target + Path.DirectorySeparatorChar, null, 0, false)
                { BaseLocation = vm.ActiveTab?.Location });
            var dialogs = (OverlayDialogService)vm.Dialogs;
            for (int i = 0; i < 250 && !dialogs.IsOpen; i++)
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.True(dialogs.IsOpen);
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<Expander>()
                .Single(e => Equals(e.Header, "Options")).IsExpanded = true;
            window.UpdateLayout();
            var filter = window.GetVisualDescendants().OfType<TextBox>()
                .Single(c => AutomationProperties.GetName(c) == "Only files matching:");
            var queue = window.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, "Queue"));
            var error = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Transfer options error");
            for (int i = 0; i < 250 && !queue.IsEnabled; i++)
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.True(queue.IsEnabled);
            filter.Text = "@missing";
            queue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialogs.IsOpen);
            Assert.False(pending.IsCompleted);
            Assert.True(error.IsVisible);
            Assert.Contains("Filter:", error.Text);
            Assert.Equal(error.Text, AutomationProperties.GetHelpText(filter));
            Assert.Same(filter, window.GetVisualDescendants().OfType<TextBox>()
                .Single(c => AutomationProperties.GetName(c) == "Only files matching:"));

            filter.Text = "*.txt";
            for (int i = 0; i < 250 && error.IsVisible; i++)
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.False(error.IsVisible);
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(filter)));
            queue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = Assert.IsType<TransferDialogResult>(await pending);
            Assert.True(result.Queue);
            Assert.NotNull(result.Options.Filter);
            Assert.Empty(services.Jobs.Jobs);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaTheory]
    [InlineData("NaN", "0.0625")]
    [InlineData("Infinity", "0,0625")]
    [InlineData("-1", "0.0625")]
    [InlineData("0.0000001", "0,0625")]
    [InlineData("100000000000000000000", "0.0625")]
    public async Task Invalid_speed_stays_in_the_same_form_and_local_or_dot_decimal_can_be_corrected(
        string invalidSpeed, string correctedSpeed)
    {
        var priorCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("cs-CZ");
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string source = Path.Combine(root, "files", "a.txt");
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            var pending = OperationDialogs.ShowTransferAsync(vm, new TransferDialogInput(JobKind.Copy,
                [ItemRef.ForFileSystemPath(source, EntryKind.File)], LocalizedText.Foreign("1 file"),
                target + Path.DirectorySeparatorChar, null, 0, false)
                { BaseLocation = vm.ActiveTab?.Location });
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            var options = window.GetVisualDescendants().OfType<Expander>()
                .Single(e => Equals(e.Header, "Options"));
            options.IsExpanded = true;
            window.UpdateLayout();
            var speed = window.GetVisualDescendants().OfType<TextBox>()
                .Single(c => AutomationProperties.GetName(c) == "Speed limit (MB/s):");
            var start = window.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, "Copy"));
            var error = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Transfer options error");
            await Until(() => start.IsEnabled);
            speed.Text = invalidSpeed;
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialogs.IsOpen);
            Assert.False(pending.IsCompleted);
            Assert.True(error.IsVisible);
            Assert.Contains("Speed limit", error.Text);
            Assert.Equal(error.Text, AutomationProperties.GetHelpText(speed));
            Assert.Same(speed, window.GetVisualDescendants().OfType<TextBox>()
                .Single(c => AutomationProperties.GetName(c) == "Speed limit (MB/s):"));

            speed.Text = correctedSpeed;
            await Until(() => !error.IsVisible);
            Assert.False(error.IsVisible);
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(speed)));
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = Assert.IsType<TransferDialogResult>(await pending);
            Assert.Equal(65536, result.Options.RateLimit);
            Assert.False(result.Queue);
            Assert.Empty(services.Jobs.Jobs);

            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++)
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                Assert.True(ready(), "The transfer form did not settle.");
            }
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
            CultureInfo.CurrentCulture = priorCulture;
        }
    }

    [AvaloniaFact]
    public async Task Unsupported_destination_keeps_options_and_both_submission_buttons_in_the_form()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string source = Path.Combine(root, "files", "a.txt");
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            var input = new TransferDialogInput(JobKind.Copy, [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                LocalizedText.Foreign("1 file"), target + Path.DirectorySeparatorChar, null, 0, false) { BaseLocation = vm.ActiveTab?.Location };
            var pending = OperationDialogs.ShowTransferAsync(vm, input);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            var destination = Named<TextBox>("Destination");
            var error = Named<TextBlock>("Destination validation error");
            var start = ActionButton("Copy");
            var queue = ActionButton("Queue");
            var options = window.GetVisualDescendants().OfType<Expander>().Single(e => Equals(e.Header, "Options"));
            options.IsExpanded = true;
            window.UpdateLayout();
            var combos = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            var conflict = combos.Single(c => c.ItemsSource?.Cast<object>().Any(x => x as string == "Replace if the incoming item is newer") == true);
            var verify = combos.Single(c => c.ItemsSource?.Cast<object>().Any(x => x as string == "Read back and compare content") == true);
            var filter = Named<TextBox>("Only files matching:");
            var speed = Named<TextBox>("Speed limit (MB/s):");
            conflict.SelectedIndex = 3;
            verify.SelectedIndex = 1;
            filter.Text = "*.txt";
            speed.Text = "2";

            destination.Text = "This PC";
            await Until(() => error.IsVisible && !start.IsEnabled && !queue.IsEnabled);
            Assert.Contains("destination", error.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(error.Text!, AutomationProperties.GetHelpText(destination));
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            queue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialogs.IsOpen);
            Assert.False(pending.IsCompleted);
            Assert.Equal(3, conflict.SelectedIndex);
            Assert.Equal(1, verify.SelectedIndex);
            Assert.Equal("*.txt", filter.Text);
            Assert.Equal("2", speed.Text);

            destination.Text = target + Path.DirectorySeparatorChar;
            await Until(() => start.IsEnabled && queue.IsEnabled);
            Assert.False(error.IsVisible);
            queue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = Assert.IsType<TransferDialogResult>(await pending);
            Assert.True(result.Queue);
            Assert.Equal(target, result.ResolvedDestination!.Path.TrimEnd(Path.DirectorySeparatorChar));
            Assert.Null(result.NewName);
            Assert.Equal(ConflictPolicy.ReplaceIfNewer, result.Options.Conflicts);
            Assert.Equal(VerifyMode.ReadBack, result.Options.Verify);
            Assert.Equal(2L * 1024 * 1024, result.Options.RateLimit);
            Assert.Empty(services.Jobs.Jobs);

            T Named<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
                .Single(c => AutomationProperties.GetName(c) == name || AutomationProperties.GetAutomationId(c) == name);
            Button ActionButton(string label) => window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20, ct);
                Assert.True(ready(), "Destination validation did not settle.");
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task A_single_item_name_uses_the_mapping_shown_before_start()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string parent = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            string newName = "renamed.txt";
            var input = new TransferDialogInput(JobKind.Move,
                [ItemRef.ForFileSystemPath(Path.Combine(root, "files", "a.txt"), EntryKind.File)], LocalizedText.Foreign("1 file"),
                Path.Combine(parent, newName), null, 0, false) { BaseLocation = vm.ActiveTab?.Location };
            var pending = OperationDialogs.ShowTransferAsync(vm, input);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            var start = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Move"));
            await Until(() => start.IsEnabled);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), b =>
                b.Text?.Contains("→ as “" + newName + "”", StringComparison.Ordinal) == true);
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = Assert.IsType<TransferDialogResult>(await pending);
            Assert.False(result.Queue);
            Assert.Equal(parent, result.ResolvedDestination!.Path);
            Assert.Equal(newName, result.NewName);
            Assert.Empty(services.Jobs.Jobs);

            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
                Assert.True(ready(), "The destination mapping did not settle.");
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Cancel_does_not_wait_for_a_blocked_destination_probe()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            vm.TransferDestinationDirectoryExists = path =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
                return Directory.Exists(path);
            };
            var pending = OperationDialogs.ShowTransferAsync(vm, new TransferDialogInput(JobKind.Copy,
                [ItemRef.ForFileSystemPath(Path.Combine(root, "files", "a.txt"), EntryKind.File)], LocalizedText.Foreign("1 file"),
                target + Path.DirectorySeparatorChar, null, 0, false) { BaseLocation = vm.ActiveTab?.Location });
            var dialogs = (OverlayDialogService)vm.Dialogs;
            for (int i = 0; i < 250 && !entered.IsSet; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.True(entered.IsSet);
            dialogs.CancelAll();
            var completed = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
            Assert.Same(pending, completed);
            Assert.Null(await pending);
            Assert.False(release.IsSet);
            Assert.Empty(services.Jobs.Jobs);
        }
        finally
        {
            release.Set();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task A_delayed_destination_probe_does_not_block_correction_or_cancel()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            vm.TransferDestinationDirectoryExists = path =>
            {
                if (Path.GetFileName(path) == "slow")
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(10));
                }
                return Directory.Exists(path);
            };
            var input = new TransferDialogInput(JobKind.Copy,
                [ItemRef.ForFileSystemPath(Path.Combine(root, "files", "a.txt"), EntryKind.File)], LocalizedText.Foreign("1 file"),
                target + Path.DirectorySeparatorChar, null, 0, false) { BaseLocation = vm.ActiveTab?.Location };
            var pending = OperationDialogs.ShowTransferAsync(vm, input);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            var destination = window.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Destination");
            var start = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy"));
            destination.Text = Path.Combine(target, "slow");
            await Until(() => entered.IsSet);
            Assert.False(start.IsEnabled);
            destination.Text = target + Path.DirectorySeparatorChar;
            await Until(() => start.IsEnabled);
            Assert.False(release.IsSet);
            dialogs.CancelAll();
            Assert.Null(await pending);
            release.Set();
            Assert.Empty(services.Jobs.Jobs);

            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20, ct);
                Assert.True(ready(), "The transfer form did not respond before the old destination probe returned.");
            }
        }
        finally
        {
            release.Set();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task A_removed_slow_destination_and_invalid_localized_speed_cannot_submit_stale_mapping()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("cs-CZ");
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string source = Path.Combine(root, "files", "a.txt");
            string first = Directory.CreateDirectory(Path.Combine(root, "slow")).FullName;
            string current = Directory.CreateDirectory(Path.Combine(root, "current")).FullName;
            vm.TransferDestinationDirectoryExists = path =>
            {
                if (string.Equals(path.TrimEnd(Path.DirectorySeparatorChar), first,
                        StringComparison.Ordinal))
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(10));
                }
                return Directory.Exists(path);
            };
            var pending = OperationDialogs.ShowTransferAsync(vm, new TransferDialogInput(JobKind.Copy,
                [ItemRef.ForFileSystemPath(source, EntryKind.File)], LocalizedText.Foreign("1 file"),
                current + Path.DirectorySeparatorChar, null, 0, false)
                { BaseLocation = vm.ActiveTab?.Location });
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            var destination = window.GetVisualDescendants().OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Destination");
            var options = window.GetVisualDescendants().OfType<Expander>().Single(e =>
                Equals(e.Header, "Options"));
            options.IsExpanded = true;
            window.UpdateLayout();
            var speed = window.GetVisualDescendants().OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Speed limit (MB/s):");
            var filter = window.GetVisualDescendants().OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Only files matching:");
            var start = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy"));
            var queue = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Queue"));
            var error = window.GetVisualDescendants().OfType<TextBlock>().Single(b =>
                AutomationProperties.GetAutomationId(b) == "Transfer options error");
            filter.Text = "*.txt";
            speed.Text = "0,0625x";
            destination.Text = first + Path.DirectorySeparatorChar;
            await Until(() => entered.IsSet);
            Assert.False(start.IsEnabled);
            Assert.False(queue.IsEnabled);
            Directory.Delete(first);
            destination.Text = current + Path.DirectorySeparatorChar;
            await Until(() => start.IsEnabled && queue.IsEnabled);
            Assert.False(release.IsSet);

            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialogs.IsOpen);
            Assert.True(error.IsVisible);
            Assert.Contains("Speed limit", error.Text);
            Assert.Equal(current + Path.DirectorySeparatorChar, destination.Text);
            Assert.Equal("*.txt", filter.Text);
            speed.Text = "0,0625";
            await Until(() => !error.IsVisible);
            queue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var accepted = Assert.IsType<TransferDialogResult>(await pending);
            Assert.True(accepted.Queue);
            Assert.Equal(current, accepted.ResolvedDestination!.Path.TrimEnd(Path.DirectorySeparatorChar));
            Assert.Null(accepted.NewName);
            Assert.Equal(65536, accepted.Options.RateLimit);
            Assert.NotNull(accepted.Options.Filter);
            release.Set();
            await Task.Delay(100, ct);
            Assert.Empty(services.Jobs.Jobs);
            Assert.Equal("alpha", File.ReadAllText(source));

            async Task Until(Func<bool> ready)
            {
                for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20, ct);
                Assert.True(ready(), "Current transfer mapping or options did not settle.");
            }
        }
        finally
        {
            release.Set();
            ((OverlayDialogService)vm.Dialogs).CancelAll();
            AccessibilityTests.Close(services, window, root);
            CultureInfo.CurrentCulture = previousCulture;
        }
    }
}
