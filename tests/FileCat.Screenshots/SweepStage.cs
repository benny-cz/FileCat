using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Screenshots;

/// <summary>
/// One window of FileCat over a throwaway profile, brought into the state that one item of a sweep pictures. Everything
/// is done as a person does it, with commands, keys and the pointer, wherever that is possible.
/// </summary>
internal sealed class SweepStage : IDisposable
{
    /// <summary>The pages of Settings. A new one fails the sweep until it is counted here.</summary>
    public const int SettingsPages = 7;

    /// <summary>Commands that ask for marked items when nothing is marked.</summary>
    private static readonly string[] NeedMarks = [CommandIds.CompareFiles, CommandIds.ReviewMarks, CommandIds.MarkNone, CommandIds.UnmarkSameExt, CommandIds.UnmarkSameName];

    private static readonly List<Window> Opened = [];

    private readonly SweepOptions _options;
    private readonly string _profile, _sample;
    private readonly AppServices _services;
    private readonly MainViewModel _view;
    private readonly MainWindow _window;

    private SweepStage(SweepOptions options, string profile, string sample)
    {
        (_options, _profile, _sample) = (options, profile, sample);
        _services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: profile));
        if (options.Density is { } density) _services.Settings.RowDensity = density;
        if (options.ListFont is { } listFont) _services.Settings.FontSize = listFont;
        if (options.ContentFont is { } contentFont) _services.Settings.ContentFontSize = contentFont;
        ThemeManager.Apply(options.Theme);
        _services.Icons.Native = NativeIconSource.TryCreate(_services.Shell, () => _services.AllowedShellPictures);
        _services.Shell = new QuietShell(_services.Shell);
        _view = new MainViewModel(_services) { LaunchAdministratorWindow = (_, _) => { }, LaunchAdministratorFileRetry = (_, _) => Task.CompletedTask };
        _window = new MainWindow(_view, null) { Width = options.Width, Height = options.Height };
        if (options.MinSize) (_window.Width, _window.Height) = (_window.MinWidth, _window.MinHeight);
    }

    private TabViewModel Tab => _view.Workspace.Panels[0].ActiveTab!;

    // ---- The child process ------------------------------------------------------------------------------------

    /// <summary>Draws the items of a part, one line of the results file for each.</summary>
    public static int RunPart(SweepPart part)
    {
        // The parent keeps this end open; when it is gone, nobody waits for the pictures any more.
        new Thread(() => { while (Console.In.Read() >= 0) { } Environment.Exit(3); }) { IsBackground = true }.Start();
        LocalizedApplication.Configure(AppBuilder.Configure<ShotApp>().UseSkia()
            // Popups are windows of their own, as on a desktop: one may be wider than the window it belongs to.
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, OverlayPopups = part.Items[0].KeepsFocus })).SetupWithoutStarting();
        FileCat.Core.Platform.PlatformFactory.WindowsFactory = () => new FileCat.Platform.Windows.WindowsPlatform();
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Opened.Add(window));
        // The ordinary window, also on a runner whose jobs have an administrator's or root's rights.
        using var _ = ProcessAuthority.Assume(elevatedOrRoot: false);
        var data = SweepData.Read(Sweep.Beside(SweepData.FileName));
        string sample = Path.Combine(part.Folder, "sample");
        foreach (var item in part.Items)
        {
            var clock = Stopwatch.StartNew();
            var files = new List<string>();
            var pictures = new List<LayoutPicture>();
            string? problem = null;
            try
            {
                if (!SampleFolder.IsWhole(sample))
                {
                    if (Directory.Exists(sample)) Directory.Delete(sample, recursive: true);
                    SampleFolder.Create(sample);
                }
                using var stage = new SweepStage(part.Options, Path.Combine(part.Folder, "profile" + item.Number), sample);
                foreach (var (id, window) in stage.Show(item))
                {
                    if (window != stage._window && part.Options.MinSize) Shrink(window);
                    Settle(window);
                    pictures.Add(LayoutMeasure.Measure(window, id, data.Holds, stage.CommandOf));
                    string file = Path.Combine(part.Options.Output, $"part-{item.Number}-{files.Count}.png");
                    Save(window, file);
                    files.Add(file);
                }
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                problem = failure.ToString().ReplaceLineEndings(" ");
            }
            File.AppendAllText(part.Results, JsonSerializer.Serialize(new SweepResult(item.Number, files, pictures, problem, clock.ElapsedMilliseconds)) + "\n");
        }
        return 0;
    }

    /// <summary>The command of a menu item: its tag names it, or it shows the command's title.</summary>
    private (string Id, bool IsBound)? CommandOf(MenuItem item)
    {
        var commands = _services.Commands;
        string? id = item.Tag is string tag && commands.Get(tag) is not null ? tag
            : commands.All.FirstOrDefault(command => ContextMenuFactory.HeaderOf(command.ShownTitle).Equals(item.Header))?.Id;
        return id is null ? null : (id, _services.Keymap.GetChords(id).Count > 0);
    }

    /// <summary>Gives a window its own smallest size, where it has one.</summary>
    private static void Shrink(TopLevel top)
    {
        if (top is not Window window) return;
        if (window.MinWidth > 0) window.Width = window.MinWidth;
        if (window.MinHeight > 0) window.Height = window.MinHeight;
    }

    // ---- What an item shows -----------------------------------------------------------------------------------

    private IEnumerable<(string Id, TopLevel Window)> Show(SweepItem item)
    {
        if (item is { Kind: "scene", Name: "interrupted" }) LeaveInterruptedCopy();
        Start();
        switch (item.Kind)
        {
            case "main": break;
            case "menu": OpenMenu(item.Name); break;
            case "context": OpenContextMenu(item.Name); break;
            // In a window too narrow for the box the same list opens in a dialog.
            case "search": if (!_window.FocusCommandSearch()) _view.Execute(CommandIds.Palette); break;
            case "settings": OpenSettings(int.Parse(item.Name, System.Globalization.CultureInfo.InvariantCulture)); break;
            case "combo":
                OpenSettings(1);
                Dialog().GetVisualDescendants().OfType<ComboBox>().First(box => box.IsEffectivelyVisible).IsDropDownOpen = true;
                break;
            case "tip": OpenTooltip(item.Name); break;
            case "cmd": Run(item.Name); break;
            default: return Scene(item);
        }
        return Pictures(item.Id);
    }

    /// <summary>The main window, then each window of its own that has opened meanwhile.</summary>
    private IEnumerable<(string Id, TopLevel Window)> Pictures(string id)
    {
        Settle(_window);
        yield return (id, _window);
        int number = 0;
        foreach (var other in Opened.Where(window => window != _window && window.IsVisible).ToList())
            yield return (++number == 1 ? id + "-window" : $"{id}-window{number}", other);
    }

    /// <summary>Opens the window: the location at the left with the cursor on its first file, the other one at the right.</summary>
    private void Start()
    {
        _view.Initialize(null);
        var panels = _view.Workspace.Panels;
        bool isSample = _options.Left == "sample:";
        if (isSample)
        {
            // Else the tab's last folder would be the home folder of whoever runs the sweep, and Back would picture it.
            string before = Path.Combine(_sample, SampleFolder.Folders[0]);
            Open(Tab, before);
            Pump(() => Tab.Location?.Path == before && Tab.Listing.State is ListingState.Complete, 30_000);
        }
        Open(panels[0].ActiveTab!, isSample ? Path.Combine(_sample, SampleFolder.Files[0].Name) : _options.Left);
        if (panels.Count > 1) Open(panels[1].ActiveTab!, _options.Right ?? (isSample ? Path.Combine(_sample, SampleFolder.Folders[1]) : _options.Left));
        _window.Show();
        _view.Workspace.Activate(panels[0]);
        Pump(() => panels.All(panel => panel.ActiveTab?.Listing.State is ListingState.Complete or ListingState.Failed), 30_000);
        if (Tab.Listing.TryGetFocused(out var row) && row.Kind == EntryKind.Parent && Tab.Listing.VisibleCount > 1) Tab.Listing.SetFocus(1);
        Settle(_window);
    }

    private static void Open(TabViewModel tab, string where)
    {
        if (File.Exists(where)) tab.Navigate(Location.FileSystem(Path.GetDirectoryName(where)!), Path.GetFileName(where));
        else if (Directory.Exists(where)) tab.Navigate(Location.FileSystem(Path.GetFullPath(where)));
        else if (tab.Services.Providers.TryParse(where, null, out var parsed) && parsed is not null) tab.Navigate(parsed);
        else throw new ArgumentException($"\"{where}\" is no location.");
    }

    private void Run(string id)
    {
        if (NeedMarks.Contains(id))
            for (int i = 0; i < 2; i++)
            {
                _view.Execute(CommandIds.MarkToggleDown);
                Pump(() => false, 50);
            }
        _view.Execute(id);
    }

    /// <summary>A menu of the menu bar, found by its place in the menus' model: its caption is another one in each language.</summary>
    private void OpenMenu(string name)
    {
        string[] route = name.Split('-', 2);
        int index = Array.FindIndex(MainMenuModel.Layout, menu => menu.Header.ToEnglish().Replace("_", "") == route[0]);
        var top = (MenuItem)_window.FindControl<Menu>("MainMenu")!.Items[index]!;
        // The marks of the access keys show from the moment that Alt is held, not in a menu that the mouse opened.
        if (_options.AccessKeys) _window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        top.Open();
        Settle(_window);
        if (route.Length == 1) return;
        int inner = MainMenuModel.Layout[index].Items.OfType<MainMenuModel.Submenu>().ToList().FindIndex(sub => sub.Header.ToEnglish().Replace("_", "").Replace(' ', '-') == route[1]);
        top.Items.OfType<MenuItem>().Where(entry => entry.HasSubMenu).ElementAt(inner).Open();
    }

    private void OpenContextMenu(string name)
    {
        var panels = _window.GetVisualDescendants().OfType<PanelView>().ToList();
        var list = panels[0].GetVisualDescendants().OfType<FileListControl>().First();
        switch (name)
        {
            case "item": RightClick(list, list.FocusedRowBounds()!.Value.Center); break;
            case "header": RightClick(list, new Point(60, 8)); break;
            case "tab": RightClick(panels[0].GetVisualDescendants().OfType<Button>().First(button => button.Tag is TabViewModel)); break;
            case "path": RightClick(panels[0].GetVisualDescendants().OfType<PathLine>().First(), new Point(20, 8)); break;
            // The second panel shows an empty folder, so most of its list is empty space.
            default:
                var empty = panels[^1].GetVisualDescendants().OfType<FileListControl>().First();
                RightClick(empty, new Point(empty.Bounds.Width / 2, empty.Bounds.Height - 40));
                break;
        }
    }

    private void RightClick(Control control, Point? at = null)
    {
        var point = control.TranslatePoint(at ?? new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), _window)!.Value;
        _window.MouseMove(point, RawInputModifiers.None);
        _window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        _window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
    }

    private void OpenSettings(int page)
    {
        _view.Execute(CommandIds.Settings);
        Settle(_window);
        var tabs = Dialog().GetVisualDescendants().OfType<TabControl>().First();
        if (tabs.ItemCount != SettingsPages) throw new InvalidOperationException($"Settings has {tabs.ItemCount} pages; the sweep pictures {SettingsPages}.");
        tabs.SelectedIndex = page - 1;
        Settle(_window);
    }

    private DialogLayer Dialog() =>
        _window.GetVisualDescendants().OfType<DialogLayer>().LastOrDefault() ?? throw new InvalidOperationException("No dialog has opened.");

    /// <summary>The tooltip of a button of the tool bar or the key bar. A button that is off has its tooltip on what is around it.</summary>
    private void OpenTooltip(string name)
    {
        var buttons = _window.GetVisualDescendants().OfType<Button>().ToList();
        Control target = name switch
        {
            "toolbar-more" => buttons.First(button => button.Name == "ToolbarMore"),
            _ when name.StartsWith("key-F", StringComparison.Ordinal) =>
                buttons.Where(button => button.Classes.Contains("fkey")).ElementAt(int.Parse(name["key-F".Length..], System.Globalization.CultureInfo.InvariantCulture) - 1),
            _ when name.EndsWith("-history", StringComparison.Ordinal) =>
                buttons.First(button => button.Classes.Contains("historyDropdown") && (string?)button.Tag == name["toolbar-".Length..^"-history".Length]),
            _ => buttons.First(button => button.Classes.Contains("toolbar") && (string?)button.Tag == name["toolbar-".Length..]),
        };
        if (target is Button { IsEffectivelyEnabled: false, Parent: Border around } && ToolTip.GetTip(around) is not null) target = around;
        // It opens at the pointer.
        _window.MouseMove(target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), _window)!.Value, RawInputModifiers.None);
        Pump(() => false, 50);
        ToolTip.SetShowOnDisabled(target, true);
        ToolTip.SetIsOpen(target, true);
    }

    // ---- Scenes that no command opens -------------------------------------------------------------------------

    private IEnumerable<(string Id, TopLevel Window)> Scene(SweepItem item)
    {
        switch (item.Name)
        {
            case "copy-paused":
                // Not the sample's own file: that one is a hole, which is copied at once.
                string whole = Path.Combine(Directory.CreateDirectory(Path.Combine(_profile, "copy-source")).FullName, "kilo.7z");
                File.WriteAllBytes(whole, new byte[4 << 20]);
                var job = SlowCopy(_services, whole);
                Pump(() => job.State == JobState.Running && job.BytesDone > 0, 10_000);
                job.Pause();
                Pump(() => job.State == JobState.Paused, 10_000);
                if (job.State != JobState.Paused) throw new InvalidOperationException($"The copy is {job.State}, not paused.");
                ShowJobs();
                yield return (item.Id, _window);
                _view.Operations.IsOpen = !_view.Operations.IsOpen;
                ShowJobs();
                yield return (item.Id + "-details", _window);
                break;
            case var counts when counts.StartsWith("counts-", StringComparison.Ordinal):
                // The status row counts what is marked: a number for each plural form that a language can have.
                for (int left = int.Parse(counts["counts-".Length..], System.Globalization.CultureInfo.InvariantCulture); left > 0; left--)
                {
                    _view.Execute(CommandIds.MarkToggleDown);
                    Pump(() => false, 50);
                }
                yield return (item.Id, _window);
                break;
            case "file-menu":
                OpenMenu("File");
                yield return (item.Id, _window);
                break;
            case "decision-waiting":
                string there = Directory.CreateDirectory(CopyTarget).FullName;
                File.WriteAllText(Path.Combine(there, "bravo.md"), "Another file of this name.");
                File.SetLastWriteTime(Path.Combine(there, "bravo.md"), SampleFolder.FolderTime);
                var asking = SlowCopy(_services, Path.Combine(_sample, "bravo.md"));
                Pump(() => asking.State == JobState.AwaitingDecision, 10_000);
                ShowJobs();
                yield return (item.Id, _window);
                break;
            case "interrupted":
                Pump(() => _view.Operations.HasInterrupted, 10_000);
                yield return (item.Id, _window);
                break;
            case "language-offer":
                _view.LanguageOffer = new LanguageOfferViewModel(_view, OtherLanguage);
                yield return (item.Id, _window);
                break;
            case "restart-prompt":
                _ = _view.OfferRestartAsync(OtherLanguage);
                yield return (item.Id, _window);
                break;
            case "quick-search-no-match":
                foreach (char letter in "zzzz") Tab.QuickSearchType(letter.ToString());
                yield return (item.Id, _window);
                break;
            default:
                // The arrangement of now, saved under a name, and opened from another one.
                var saved = _view.Workspace.ToState(null);
                saved.Name = "Reports";
                JsonFileStore.Save(Path.Combine(_services.Paths.WorkspacesDirectory, "Reports.json"), saved, StateJsonContext.Default.WorkspaceState);
                _view.Execute(CommandIds.AddPanel);
                Settle(_window);
                _ = _view.OpenNamedWorkspaceAsync("Reports");
                yield return (item.Id, _window);
                break;
        }
    }

    /// <summary>A language that nobody can take for the one of the pictures: its texts are marked, and they run from right to left where the window's own do not.</summary>
    private static UiLanguage OtherLanguage =>
        LanguageRegistry.TryGet(Loc.Language.Id == "qps-plocm" ? "qps-ploc" : "qps-plocm", out var other) ? other
        : throw new InvalidOperationException("This build has no test language. Build it with -p:FileCatTestLanguages=true.");

    private string CopyTarget => Path.Combine(_profile, "copy-target");

    /// <summary>A copy that takes long enough to be looked at.</summary>
    private Job SlowCopy(AppServices services, string file) => services.Jobs.Submit(new JobRequest
    {
        Kind = JobKind.Copy,
        Sources = [ItemRef.ForFileSystemPath(file, EntryKind.File)],
        Destination = Location.FileSystem(Directory.CreateDirectory(CopyTarget).FullName),
        Options = new TransferOptions { RateLimit = 1 << 20 },
    });

    /// <summary>The Operations view refreshes with a timer that runs too rarely offscreen.</summary>
    private void ShowJobs()
    {
        Settle(_window);
        foreach (var job in _view.Operations.Jobs) job.Refresh();
        Settle(_window);
    }

    /// <summary>A copy that the last FileCat on this profile did not end: a finished one whose journal has lost its end.</summary>
    private void LeaveInterruptedCopy()
    {
        using var before = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: _profile));
        var job = SlowCopy(before, Path.Combine(_sample, "golf.csv"));
        Pump(() => job.State.IsFinished(), 20_000);
        string journal = Directory.GetFiles(before.Paths.JournalDirectory, "job-*.fcj").Single();
        File.WriteAllLines(journal, File.ReadAllLines(journal).Where(line => !line.Contains("\"t\":\"end\"", StringComparison.Ordinal)));
    }

    // ---- Time and pictures ------------------------------------------------------------------------------------

    /// <summary>Runs the interface's work until the condition holds or the time is up.</summary>
    private static void Pump(Func<bool> done, int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Runs the interface's work until the window and its popups have come to rest: nothing was laid out for a while, and
    /// two more frames change nothing. What fills in later, from a background task, is waited for in the first moments.
    /// </summary>
    private static void Settle(TopLevel top)
    {
        const int least = 600, quiet = 300, most = 6_000;
        var clock = Stopwatch.StartNew();
        long changed = 0;
        int frames = 0;
        void Updated(object? sender, EventArgs e) => (changed, frames) = (clock.ElapsedMilliseconds, 0);
        var watched = new HashSet<Layoutable>();
        try
        {
            while (clock.ElapsedMilliseconds < most && frames < 2)
            {
                foreach (var part in PopupsOf(top).Prepend(top))
                    if (watched.Add(part)) part.LayoutUpdated += Updated;
                Dispatcher.UIThread.RunJobs();
                if (clock.ElapsedMilliseconds >= least && clock.ElapsedMilliseconds - changed >= quiet)
                {
                    frames++;
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                }
                Thread.Sleep(10);
            }
        }
        finally
        {
            foreach (var part in watched) part.LayoutUpdated -= Updated;
        }
    }

    /// <summary>The popups that stand open over a window, those of a popup after it.</summary>
    private static List<PopupRoot> PopupsOf(TopLevel top)
    {
        var found = new List<PopupRoot>();
        void Add(TopLevel owner)
        {
            foreach (var popup in owner.OpenedPopups.ToList())
                if (popup.Child is { } content && TopLevel.GetTopLevel(content) is PopupRoot root && !found.Contains(root))
                {
                    found.Add(root);
                    Add(root);
                }
        }
        Add(top);
        return found;
    }

    /// <summary>One picture of the window with its popups in their places, also where they reach beyond the window.</summary>
    private static void Save(TopLevel window, string file)
    {
        var origin = window.PointToScreen(default);
        var layers = new List<(Bitmap Frame, PixelPoint At)>();
        foreach (var layer in PopupsOf(window).Cast<TopLevel>().Prepend(window))
            if (layer.CaptureRenderedFrame() is { } frame) layers.Add((frame, layer.PointToScreen(default) - new PixelVector(origin.X, origin.Y)));
        if (layers.Count == 0) throw new InvalidOperationException("The window gave no picture.");
        int left = layers.Min(layer => layer.At.X), top = layers.Min(layer => layer.At.Y);
        using var whole = new RenderTargetBitmap(new PixelSize(layers.Max(layer => layer.At.X + layer.Frame.PixelSize.Width) - left, layers.Max(layer => layer.At.Y + layer.Frame.PixelSize.Height) - top));
        using (var context = whole.CreateDrawingContext())
            foreach (var (frame, at) in layers)
                context.DrawImage(frame, new Rect(at.X - left, at.Y - top, frame.PixelSize.Width, frame.PixelSize.Height));
        whole.Save(file, PngBitmapEncoderOptions.Default);
        foreach (var (frame, _) in layers) frame.Dispose();
    }

    public void Dispose()
    {
        foreach (var job in _services.Jobs.Jobs) job.Cancel();
        Pump(() => !_services.Jobs.HasActiveWork, 5_000);
        foreach (var window in Opened.Where(window => window != _window).ToList()) window.Close();
        _window.Close();
        Dispatcher.UIThread.RunJobs();
        Opened.Clear();
        foreach (var tab in _view.Workspace.Panels.SelectMany(panel => panel.Tabs).ToList()) tab.Dispose();
        _services.Dispose();
        try { Directory.Delete(_profile, recursive: true); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { } // It goes with the part's folder.
    }
}
