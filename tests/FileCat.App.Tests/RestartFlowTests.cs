using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>FileCat's own restart (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.7.7) and the question before it. No test starts a process.</summary>
public sealed class RestartFlowTests
{
    private const string AtNextStart = " The language changes when you start FileCat again.";

    [AvaloniaFact]
    public async Task CanRestart_is_the_exit_test()
    {
        using var fixture = new LanguageFixture();
        var (services, vm) = (fixture.Services, fixture.Vm);
        string folder = Directory.CreateDirectory(Path.Combine(services.Paths.LocalDirectory, "restart")).FullName;
        string file = Path.Combine(folder, "bytes.bin");
        File.WriteAllBytes(file, new byte[32]);
        Assert.Null(Refusal(vm));

        // All three at once: the first of them is named, and the next when it is gone.
        services.Settings.AnalysisPreferences = services.Settings.AnalysisPreferences with { AlwaysShowOptions = true };
        services.DiskSpace.Open([folder]);
        var usage = Assert.IsType<DiskSpaceWindow>(services.DiskSpace.Window);
        await fixture.Until(() => usage.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyEnabled && button.Content as string == "Start analysis"));
        usage.GetVisualDescendants().OfType<Button>().First(button => button.Content as string == "Start analysis").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await fixture.Until(() => services.HasTemporaryAnalyses);
        Assert.Null(HexEditorWindow.OpenOrActivate(services, file));
        var editor = HexEditorWindow.OpenWindows.Single(window => window.DisplayName == file);
        try
        {
            editor.GetVisualDescendants().OfType<HexView>().Single().Focus();
            editor.KeyTextInput("a");
            editor.KeyTextInput("b");
            Assert.True(editor.HasUnsavedWork);
            services.Jobs.MaxConcurrent = 0; // Operations wait in the queue.
            var first = services.Jobs.Submit(Copy(file, folder));
            Assert.Equal("An operation is still running.", Refusal(vm));
            var second = services.Jobs.Submit(Copy(file, folder));
            Assert.Equal("2 operations are still running.", Refusal(vm));
            first.Cancel();
            second.Cancel();
            await fixture.Until(() => !services.Jobs.HasActiveWork);
            Assert.Equal("A hex editor window has unsaved changes.", Refusal(vm));
        }
        finally { editor.CloseNow(); }
        Assert.Equal("Disk usage analyses are open and not saved.", Refusal(vm));

        // The person is told, and nothing is stopped.
        var telling = vm.TellRestartRefusedAsync(Reason(vm));
        var card = await fixture.CardWith("OK");
        Assert.StartsWith("FileCat\n", LanguageFixture.TextOf(card), StringComparison.Ordinal);
        Assert.Contains("Disk usage analyses are open and not saved." + AtNextStart, LanguageFixture.TextOf(card), StringComparison.Ordinal);
        fixture.Press("OK");
        await telling;
        Assert.True(services.HasTemporaryAnalyses);
        services.DiskSpace.Dispose();
    }

    [Fact]
    public void Start_info_for_an_AppImage_the_host_and_a_plain_executable()
    {
        var plain = AppRestart.BuildStartInfo(Inputs with { ProcessPath = "/opt/filecat/FileCat" });
        Assert.Equal(("/opt/filecat/FileCat", false), (plain.FileName, plain.UseShellExecute));
        Assert.Equal(["--restarted-from", "4711"], plain.ArgumentList);
        foreach (string none in new[] { "", null! })
            Assert.Equal("/opt/filecat/FileCat", AppRestart.BuildStartInfo(Inputs with { ProcessPath = "/opt/filecat/FileCat", AppImage = none }).FileName);

        // The folder that an AppImage runs from is gone when it has ended.
        var image = AppRestart.BuildStartInfo(Inputs with { ProcessPath = "/tmp/.mount_FileCat/usr/bin/FileCat", AppImage = "/home/a b/FileCat.AppImage" });
        Assert.Equal("/home/a b/FileCat.AppImage", image.FileName);
        Assert.Equal(["--restarted-from", "4711"], image.ArgumentList);

        foreach (string host in new[] { "/usr/share/dotnet/dotnet", "/tools/dotnet.exe", "/tools/DOTNET.EXE" })
        {
            var hosted = AppRestart.BuildStartInfo(Inputs with { ProcessPath = host });
            Assert.Equal(host, hosted.FileName);
            Assert.Equal(["/app/FileCat.dll", "--restarted-from", "4711"], hosted.ArgumentList);
        }
        Assert.Throws<InvalidOperationException>(() => AppRestart.BuildStartInfo(Inputs with { ProcessPath = null }));
    }

    [Fact]
    public void Command_line_holds_profile_data_scratch_and_instance_as_started()
    {
        string data = Path.GetFullPath("/data root"), scratch = Path.GetFullPath("/scratch");
        var start = AppRestart.BuildStartInfo(Inputs with { Profile = "my work", DataRoot = data, AnalysisScratch = scratch, NewInstance = true });
        Assert.Equal(["--profile", "my work", "--data", data, "--analysis-scratch", scratch, "--new-instance", "--restarted-from", "4711"], start.ArgumentList);
        // Without a value the option names FileCat's own folder.
        Assert.Equal(["--analysis-scratch", "--restarted-from", "4711"], AppRestart.BuildStartInfo(Inputs with { AnalysisScratch = "" }).ArgumentList);

        // What is written here is read the same way by the next process.
        var read = StartupOptions.Parse([.. start.ArgumentList]);
        Assert.Equal(("my work", data, scratch, true, 4711), (read.Profile, read.DataRoot, read.AnalysisScratchParent, read.NewInstance, read.RestartedFrom));
        Assert.Empty(read.Locations);
        Assert.Equal("", StartupOptions.Parse(["--analysis-scratch", "--restarted-from", "4711"]).AnalysisScratchParent);
    }

    [AvaloniaFact]
    public void Fresh_named_slot_is_passed_with_new_instance()
    {
        using var fixture = new LanguageFixture();
        using var primary = WorkspaceAutosaveSlot.Open(fixture.Services.Paths); // Another session owns the usual workspace.
        var second = WorkspaceAutosaveSlot.Open(fixture.Services.Paths);
        string name = Path.GetFileNameWithoutExtension(second.WorkspacePath);
        fixture.Vm.ConfigureWorkspaceAutosave(second, requireSlot: true);
        var start = Assert.Single(Restart(fixture));
        Assert.Equal(["--new-instance", "--workspace", name, "--restarted-from", OwnId], OptionsOf(start));
    }

    [AvaloniaFact]
    public void Primary_slot_ignores_the_startup_workspace_name()
    {
        using var fixture = new LanguageFixture();
        fixture.Vm.ConfigureWorkspaceAutosave(WorkspaceAutosaveSlot.Open(fixture.Services.Paths), requireSlot: true);
        var start = Assert.Single(Restart(fixture, "--workspace", "of the start"));
        Assert.Equal(["--restarted-from", OwnId], OptionsOf(start));
    }

    [AvaloniaFact]
    public async Task Workspace_save_failure_cancels_restart()
    {
        using var fixture = new LanguageFixture(prepare: paths => Directory.CreateDirectory(paths.WorkspaceFile));
        AppRestart.Request(fixture.Window);
        fixture.Layout();
        Assert.True(fixture.Window.IsVisible);
        Assert.False(AppRestart.Requested);
        var card = await fixture.CardWith("OK");
        Assert.Contains("FileCat couldn't save the current workspace." + AtNextStart, LanguageFixture.TextOf(card), StringComparison.Ordinal);
        fixture.Press("OK");
        await fixture.Until(() => !fixture.Vm.Dialogs.IsOpen);
        Assert.Empty(StartedBy(AppRestart.StartIfRequested));
        // An exit that a person asks for is not held up by it.
        fixture.Window.Close();
        fixture.Layout();
        Assert.False(fixture.Window.IsVisible);
    }

    [AvaloniaFact]
    public void No_location_layout_reset_language_override_or_administrator_option_is_passed()
    {
        using var fixture = new LanguageFixture();
        var start = Assert.Single(Restart(fixture, "--left", "/one", "--right", "/two", "/three", "--reset-layout", "--profile", "p", StartupOptions.ReopenFolderArgument, "/four", "volume", StartupOptions.RestartedFromArgument, "1"));
        Assert.Equal(["--profile", "p", "--restarted-from", OwnId], OptionsOf(start));
        Assert.DoesNotContain(start.ArgumentList, argument => argument.StartsWith(LanguageArguments.Option, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void New_process_is_started_last_in_the_exit_handler()
    {
        using var fixture = new LanguageFixture();
        var paths = fixture.Services.Paths;
        fixture.Vm.ConfigureWorkspaceAutosave(WorkspaceAutosaveSlot.Open(paths), requireSlot: true);
        bool isUsualWorkspaceFree = false, isLayoutSaved = false;
        AppRestart.Request(fixture.Window);
        fixture.Layout();
        Assert.False(fixture.Window.IsVisible);
        Assert.True(AppRestart.Requested);
        int starts = 0;
        using (AppRestart.UseStarterForTest(_ =>
        {
            starts++;
            using var next = WorkspaceAutosaveSlot.Open(paths);
            isUsualWorkspaceFree = next.IsPrimary;
            isLayoutSaved = File.Exists(paths.WorkspaceFile);
            return true;
        })) App.EndSession(fixture.Vm);
        Assert.Equal((1, true, true), (starts, isUsualWorkspaceFree, isLayoutSaved));
        Assert.False(AppRestart.Requested);
    }

    [AvaloniaFact]
    public async Task Refused_close_clears_the_request()
    {
        using var fixture = new LanguageFixture();
        fixture.Services.Jobs.MaxConcurrent = 0;
        string file = Path.Combine(fixture.Services.Paths.LocalDirectory, "started.txt");
        File.WriteAllText(file, "x");
        var job = fixture.Services.Jobs.Submit(Copy(file, fixture.Services.Paths.LocalDirectory)); // It was started after the test.
        AppRestart.Request(fixture.Window);
        Assert.False(AppRestart.Requested);
        Assert.True(fixture.Window.IsVisible);
        await fixture.CardWith("Keep FileCat open");
        fixture.Press("Keep FileCat open");
        await fixture.Until(() => !fixture.Vm.Dialogs.IsOpen);
        Assert.False(job.State.IsFinished());
        Assert.Empty(StartedBy(AppRestart.StartIfRequested));
        job.Cancel();
    }

    [AvaloniaFact]
    public void Failed_start_is_logged_and_nothing_else_happens()
    {
        using var fixture = new LanguageFixture();
        string previous = AppLog.CurrentLogFile, folder = Path.Combine(fixture.Services.Paths.LocalDirectory, "restart-log");
        try
        {
            AppLog.Initialize(folder);
            foreach (var starter in new Func<ProcessStartInfo, bool>[] { _ => throw new Win32Exception(2), _ => throw new InvalidOperationException("none"), _ => false })
            {
                AppRestart.Request(new Window());
                using (AppRestart.UseStarterForTest(starter)) AppRestart.StartIfRequested();
                Assert.False(AppRestart.Requested);
            }
            string[] lines = [.. File.ReadAllLines(AppLog.CurrentLogFile).Where(line => line.Contains("Restart: ", StringComparison.Ordinal))];
            Assert.Equal(3, lines.Length);
        }
        finally { if (previous.Length > 0) AppLog.Initialize(Path.GetDirectoryName(previous)!); }
    }

    [Fact]
    public void New_process_waits_for_the_old_one_before_the_instance_check()
    {
        var steps = new List<string>();
        bool isForwarded = AppRestart.TryForward(StartupOptions.Parse(["--restarted-from", "4711"]), _ =>
        {
            steps.Add("instance check");
            return true;
        }, id =>
        {
            steps.Add($"asks for {id}");
            return new AppRestart.RunningProcess(OwnName, limit =>
            {
                steps.Add($"waits {limit.TotalSeconds:0} s");
                return false; // It is still there; the start goes on as any second one does.
            });
        });
        Assert.True(isForwarded);
        Assert.Equal(["asks for 4711", "waits 10 s", "instance check"], steps);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("1.5")]
    [InlineData("99999999999")]
    [InlineData("")]
    public void Restarted_from_ignores_a_value_that_is_no_process_of_this_program(string value)
    {
        var options = StartupOptions.Parse(["--restarted-from", value, "--profile", "p"]);
        Assert.Null(options.RestartedFrom);
        Assert.Equal("p", options.Profile);
        Assert.Empty(options.Locations);
        Assert.False(AppRestart.TryForward(options, _ => false, _ => throw new InvalidOperationException("Nobody asks for a process.")));

        // No such process, and an ID that has gone to another program.
        var valid = StartupOptions.Parse(["--restarted-from", "4711"]);
        Assert.False(AppRestart.TryForward(valid, _ => false, _ => throw new ArgumentException("no such process")));
        Assert.False(AppRestart.TryForward(valid, _ => false, _ => new AppRestart.RunningProcess("another-program", _ => throw new InvalidOperationException("It is not waited for."))));
        // This process itself is not waited for either.
        Assert.False(AppRestart.TryForward(StartupOptions.Parse(["--restarted-from", OwnId]), _ => false, _ => throw new InvalidOperationException("Nobody asks for it.")));
    }

    [AvaloniaFact]
    public async Task Later_marks_the_row_after_restart()
    {
        using var fixture = new LanguageFixture();
        var showing = fixture.OpenSettings();
        fixture.Select("cs");
        fixture.Press("OK");
        await fixture.CardWith("Later");
        fixture.Press("Later");
        await showing;
        Assert.False(AppRestart.Requested);

        showing = fixture.OpenSettings();
        Assert.Equal("Čeština (Preview) (after restart)", fixture.ClosedText);
        Assert.Equal("FileCat uses Čeština after a restart.", fixture.Note);
        fixture.Press("OK"); // Nothing has changed since, so nothing is asked again.
        await showing;
        Assert.False(fixture.Vm.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public async Task Prompt_paragraph_and_buttons_take_the_new_language_and_its_direction()
    {
        using var fixture = new LanguageFixture();
        Assert.True(LanguageRegistry.TryGet("qps-plocm", out var mirrored));
        var asking = fixture.Vm.OfferRestartAsync(mirrored);
        string inNew, now, later;
        using (Loc.UseForTest("qps-plocm"))
            (inNew, now, later) = (Messages.LanguageMsg.FileCatUsesLanguageAfterRestart(mirrored.Endonym), Messages.LanguageMsg.RestartNow, Messages.LanguageMsg.Later);
        var card = await fixture.CardWith(now);
        TextBlock[] paragraphs = [.. card.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Text == inNew || text.Text!.StartsWith("FileCat uses ", StringComparison.Ordinal))];
        Assert.Equal([inNew, Messages.LanguageMsg.FileCatUsesLanguageAfterRestart(mirrored.Endonym)], paragraphs.Select(text => text.Text));
        Assert.Equal([FlowDirection.RightToLeft, FlowDirection.LeftToRight], paragraphs.Select(text => text.FlowDirection));
        Assert.Equal([later, now], LanguageFixture.ButtonsOf(card).Select(button => button.Content as string));
        Assert.All(LanguageFixture.ButtonsOf(card), button => Assert.Equal(FlowDirection.RightToLeft, button.FlowDirection));
        // The button that has the focus says for a screen reader what it is about, without the marks that hold the language's name in place.
        Assert.Contains((char)0x2068, paragraphs[0].Text!);
        Assert.Equal(TextDirection.StripIsolates(paragraphs[0].Text + " " + paragraphs[1].Text), AutomationProperties.GetHelpText(LanguageFixture.ButtonsOf(card).Last()));
        fixture.Press(later);
        await asking;
    }

    [AvaloniaFact]
    public async Task Override_gives_the_one_button_message_instead()
    {
        using var fixture = new LanguageFixture(argument: "en");
        foreach (string choice in new[] { "de", LanguageChoice.FollowsSystem }) // after every OK that changed the row, whatever it selects
        {
            var following = fixture.Vm.FollowLanguageChoiceAsync(choice);
            var card = await fixture.CardWith("OK");
            Assert.Single(LanguageFixture.ButtonsOf(card));
            string endonym = choice == "de" ? "Deutsch" : "English";
            string message = $"FileCat uses {endonym} when it is started without that setting.";
            Assert.Contains(message, LanguageFixture.TextOf(card), StringComparison.Ordinal);
            Assert.Equal(message, AutomationProperties.GetHelpText(LanguageFixture.ButtonsOf(card).Single()));
            fixture.Press("OK");
            await following;
        }
        Assert.False(AppRestart.Requested);
    }

    private static RestartInputs Inputs => new(AppImage: null, ProcessPath: "/app/FileCat", EntryAssembly: "/app/FileCat.dll", Profile: null, DataRoot: null,
        AnalysisScratch: null, NewInstance: false, NamedWorkspace: null, ProcessId: 4711);

    private static string OwnId => Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string OwnName
    {
        get
        {
            using var self = Process.GetCurrentProcess();
            return self.ProcessName;
        }
    }

    /// <summary>The first cause that keeps FileCat open, or null; the test that the window's own closing uses agrees each time.</summary>
    private static string? Refusal(MainViewModel vm)
    {
        bool canRestart = AppRestart.CanRestart(vm, out var reason);
        Assert.Equal(vm.CanCloseImmediately(reviewAnalyses: true), canRestart);
        Assert.Equal(canRestart, reason.IsEmpty);
        return canRestart ? null : reason.ToString();
    }

    private static LocalizedText Reason(MainViewModel vm)
    {
        AppRestart.CanRestart(vm, out var reason);
        return reason;
    }

    /// <summary>The options of a start; the tests can run in the host dotnet, which gets the program's file first.</summary>
    private static IEnumerable<string> OptionsOf(ProcessStartInfo start) => start.ArgumentList.Skip(start.ArgumentList[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? 1 : 0);

    private static JobRequest Copy(string file, string folder) => new()
    {
        Kind = JobKind.Copy,
        Sources = [ItemRef.ForFileSystemPath(file, EntryKind.File)],
        Destination = Location.FileSystem(Path.Combine(folder, "copies")),
    };

    /// <summary>Restarts a FileCat that was started with these options, and returns what it would start.</summary>
    private static IReadOnlyList<ProcessStartInfo> Restart(LanguageFixture fixture, params string[] startedWith)
    {
        var previous = App.StartupOptions;
        App.StartupOptions = StartupOptions.Parse(startedWith);
        try
        {
            AppRestart.Request(fixture.Window);
            fixture.Layout();
            Assert.False(fixture.Window.IsVisible);
            return StartedBy(() => App.EndSession(fixture.Vm));
        }
        finally { App.StartupOptions = previous; }
    }

    private static IReadOnlyList<ProcessStartInfo> StartedBy(Action end)
    {
        var started = new List<ProcessStartInfo>();
        using (AppRestart.UseStarterForTest(start =>
        {
            started.Add(start);
            return true;
        })) end();
        return started;
    }
}
