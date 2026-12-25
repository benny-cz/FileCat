using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Remote.Tests;
using FileCat.App.Messages;

namespace FileCat.App.Tests;

public sealed class SftpConnectTests
{
    private sealed record Session(AppServices Services, MainViewModel Vm, MainWindow Window, string Root, FakeSftpServer Server, TabViewModel Remote);

    [Fact]
    public void The_password_prompt_names_the_store_as_the_connection_dialog_does()
    {
        // On Linux the prompt offered "Save in the system keychain" while the dialog said "the desktop keyring".
        Assert.Equal("Save in the desktop keyring", SftpMsg.SaveSecretIn(MainViewModel.SecretStoreOf(HostSystem.Linux)));
        Assert.Equal("Save in the macOS keychain", SftpMsg.SaveSecretIn(MainViewModel.SecretStoreOf(HostSystem.MacOS)));
        Assert.Equal("Save in Windows Credential Manager", SftpMsg.SaveSecretIn(MainViewModel.SecretStoreOf(HostSystem.Windows)));
    }

    [AvaloniaFact]
    public async Task The_password_prompt_says_why_the_saved_password_was_not_used()
    {
        const string locked = "The desktop keyring is locked, so FileCat cannot read passwords saved in it.";
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var profile = new Core.State.RemoteProfile { Host = "files.example", User = "user", SaveSecret = true };
            foreach (string? problem in new[] { locked, null })
            {
                var answer = vm.AskSecretAsync(profile, new Remote.Sftp.SecretRequest(false, false, true, problem is null ? null : LocalizedText.Foreign(problem)));
                TextBox? Password() => window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => AutomationProperties.GetName(t) == "Password");
                await WaitAsync(() => Password()?.IsFocused == true);
                Assert.Equal(problem is not null, window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == locked && t.IsEffectivelyVisible));
                // The keyboard is in the password: a screen reader reads the reason with it.
                Assert.Equal(problem, AutomationProperties.GetHelpText(Password()!));
                await Click(window, "Cancel");
                Assert.Null(await answer);
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public void Connections_may_ask_only_once_someone_works_in_the_window()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            vm.QuietConnect = true; // as after a start that restored the workspace
            Assert.False(services.Sftp.Interaction.AsksNow);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.True(services.Sftp.Interaction.AsksNow);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task A_button_pressed_by_a_screen_reader_or_by_voice_control_is_work_as_well()
    {
        // Seen on Ubuntu, 23 December 2026: Connect pressed through AT-SPI left the panel at "Not connected yet".
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            vm.QuietConnect = true;
            var connect = window.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == "Connect to a server…" && b.IsEffectivelyVisible);
            ((Avalonia.Automation.Provider.IInvokeProvider)Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(connect)).Invoke();
            Assert.True(services.Sftp.Interaction.AsksNow);
            await Click(window, "Cancel");
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static async Task Click(Window window, string text)
    {
        var ct = TestContext.Current.CancellationToken;
        var overlay = window.FindControl<Panel>("OverlayHost")!;
        for (int i = 0; i < 250 && !overlay.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == text && b.IsEffectivelyEnabled); i++)
            await Task.Delay(20, ct);
        overlay.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text && b.IsEffectivelyEnabled)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task WaitAsync(Func<bool> condition, int attempts = 250)
    {
        for (int i = 0; i < attempts && !condition(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
    }

    /// <summary>Connects the first panel to an in-memory server: host key, then password.</summary>
    private static async Task<Session> ConnectAsync(bool nativeWindowsOriginMarks = false)
    {
        var server = new FakeSftpServer();
        server.File("/home/user/remote.txt", "hello");
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(new FakeConnector(server), nativeWindowsOriginMarks);
        Assert.True(services.Providers.TryParse("sftp://user@files.example/~", null, out var location));
        // The server in the first panel; the second keeps the local test folder.
        vm.Workspace.Activate(vm.Workspace.Panels[0]);
        var tab = vm.Workspace.Panels[0].ActiveTab!;
        tab.Navigate(location!);
        await Click(window, "Trust and connect");
        await WaitAsync(() => window.GetVisualDescendants().OfType<TextBox>().Any(t => AutomationProperties.GetName(t) == "Password"));
        var password = window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => AutomationProperties.GetName(t) == "Password");
        Assert.True(password is not null, $"Password prompt did not open at {tab.Location} ({tab.Listing.State}): " + string.Join(" | ", window.GetVisualDescendants()
            .OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).TakeLast(50)));
        password.Text = "secret";
        await Click(window, "Connect");
        // Opening "~" connects first, then shows the home folder by its absolute path.
        await WaitAsync(() => tab.Location is { Scheme: Core.Resources.Schemes.Sftp, Path: "/home/user" } && tab.Listing.State == Core.Listing.ListingState.Complete);
        return new Session(services, vm, window, root, server, tab);
    }

    private static async Task<Job> LastJobAsync(AppServices services, int count)
    {
        await WaitAsync(() => services.Jobs.Jobs.Count >= count);
        var job = services.Jobs.Jobs[count - 1];
        await WaitAsync(() => job.State.IsFinished());
        return job;
    }

    [AvaloniaFact]
    public async Task An_sftp_address_asks_about_the_server_key_and_password_then_lists_the_server()
    {
        var s = await ConnectAsync();
        try
        {
            Assert.False(((OverlayDialogService)s.Vm.Dialogs).IsOpen);
            Assert.Equal(Core.Listing.ListingState.Complete, s.Remote.Listing.State);
            Assert.Equal(["..", "remote.txt"], Enumerable.Range(0, s.Remote.Listing.VisibleCount).Select(i => s.Remote.Listing.GetVisible(i).Name));
            Assert.Equal("sftp://user@files.example/home/user", s.Services.Providers.Display(s.Remote.Location!));
            Assert.Contains("files.example ssh-ed25519 ", File.ReadAllText(Path.Combine(s.Services.Paths.LocalDirectory, "known_hosts")));
        }
        finally
        {
            AccessibilityTests.Close(s.Services, s.Window, s.Root);
        }
    }

    [AvaloniaFact]
    public async Task F4_edits_a_server_file_in_a_session_and_commits_it_explicitly()
    {
        var s = await ConnectAsync(nativeWindowsOriginMarks: true);
        try
        {
            // No real editor in tests: a program that exits at once.
            s.Services.Settings.Editor = new Core.State.ToolDefinition { Name = "none", Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Arguments = ["/c", "exit"] };
            Assert.True(s.Remote.Listing.FocusName("remote.txt"));
            s.Vm.Execute(CommandIds.Edit);
            Core.Edit.EditSessionRecord? session = null;
            await WaitAsync(() => (session = s.Services.EditSessions.FindRemote(s.Remote.Location!.Session!, "/home/user/remote.txt")) is not null);
            Assert.True(session is not null,
                $"F4 did not publish an edit session. Notification: {s.Vm.Notification}; edit root: {s.Services.EditSessions.Root}");
            // The persistent record is published before F4 finishes watching/launching. A second F4 during
            // that preparation is intentionally coalesced; wait for its actual completion before saving.
            await WaitAsync(() => ((ICollection<string>)typeof(MainViewModel).GetField("_preparingEdits", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(s.Vm)!).Count == 0);
            Assert.Empty((ICollection<string>)typeof(MainViewModel).GetField("_preparingEdits", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(s.Vm)!);
            Assert.Equal("hello", File.ReadAllText(session!.WorkingPath));
            Assert.Equal("hello", s.Server.Read("/home/user/remote.txt"));

            File.WriteAllText(session.WorkingPath, "hello, edited");
            s.Vm.Execute(CommandIds.Edit);
            await Click(s.Window, "Commit");
            var job = await LastJobAsync(s.Services, 1);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal("hello, edited", s.Server.Read("/home/user/remote.txt"));
            // Job completion precedes the asynchronous session acknowledgement. LoadAll is a best-effort
            // persisted-record read; don't throw from the wait predicate if it momentarily finds no record.
            // The upload job completes before the separate session acknowledgement. ARM64 hosted
            // runs can take longer than the fixture's usual five-second UI readiness wait.
            await WaitAsync(() => s.Services.EditSessions.LoadAll().FirstOrDefault() is { } current &&
                s.Services.EditSessions.StateOf(current) == Core.Edit.EditState.Unchanged, attempts: 1_000);
            var finalRecord = s.Services.EditSessions.LoadAll().Single();
            var finalState = s.Services.EditSessions.StateOf(finalRecord);
            Assert.True(finalState == Core.Edit.EditState.Unchanged,
                $"Remote bytes were uploaded, but the edit session is {finalState}; job={job.State}, " +
                $"pendingCommits={s.Vm.PendingEditCommitCount}, ioStopped={s.Services.Io.IsStopped}, " +
                $"lastCommitUtc={finalRecord.LastCommitUtc:O}, baseSha256={finalRecord.BaseSha256}, " +
                $"notification={s.Vm.Notification}, commitTrace={s.Vm.EditCommitTrace}.");
        }
        finally
        {
            AccessibilityTests.Close(s.Services, s.Window, s.Root);
        }
    }

    [AvaloniaFact]
    public async Task F7_F8_and_F5_work_on_the_server()
    {
        var s = await ConnectAsync();
        try
        {
            // F7: a folder on the server.
            Assert.Same(s.Remote, s.Vm.ActiveTab);
            s.Vm.Execute(CommandIds.MakeDirectory);
            await WaitAsync(() => s.Window.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsFocused));
            s.Window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsFocused).Text = "made";
            await Click(s.Window, "Create");
            Assert.Equal(JobState.Completed, (await LastJobAsync(s.Services, 1)).State);
            Assert.True(s.Server.Lookup("/home/user/made", false)!.IsDirectory);

            // F5 from the local panel into the server's folder (the target panel).
            var local = s.Vm.Workspace.Panels[1];
            s.Vm.Workspace.Activate(local);
            Assert.True(local.ActiveTab!.Location!.IsFileSystem);
            Assert.Same(local.ActiveTab, s.Vm.ActiveTab);
            await WaitAsync(() => local.ActiveTab!.Listing.State == Core.Listing.ListingState.Complete);
            Assert.True(local.ActiveTab!.Listing.FocusName("a.txt"));
            s.Vm.Execute(CommandIds.Copy);
            await Click(s.Window, "Copy");
            Assert.Equal(JobState.Completed, (await LastJobAsync(s.Services, 2)).State);
            Assert.Equal("alpha", s.Server.Read("/home/user/a.txt"));

            // F8 on the server always deletes permanently, after one confirmation. First let the closed copy dialog
            // return focus to the local panel: it posts that at input priority, which other work can delay under load,
            // so the queue is run rather than waited on. Then move to the server's panel.
            await WaitAsync(() => !((OverlayDialogService)s.Vm.Dialogs).IsOpen);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            s.Vm.Workspace.Activate(s.Vm.Workspace.Panels[0]);
            s.Vm.View.FocusActivePanel();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Same(s.Remote, s.Vm.ActiveTab);
            await WaitAsync(() => s.Remote.Listing.State == Core.Listing.ListingState.Complete && s.Remote.Listing.FocusName("made"));
            Assert.True(s.Remote.Listing.FocusName("made"));
            s.Vm.Execute(CommandIds.Delete);
            await Click(s.Window, "Delete permanently");
            Assert.Equal(JobState.Completed, (await LastJobAsync(s.Services, 3)).State);
            Assert.False(s.Server.Exists("/home/user/made"));
        }
        finally
        {
            AccessibilityTests.Close(s.Services, s.Window, s.Root);
        }
    }
}
