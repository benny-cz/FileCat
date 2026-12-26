using System.Text;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Diagnostics;
using FileCat.Core.HiddenData;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Platform.Windows;
using FileCat.Recovery;
using FileCat.Tests;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// The marks that keep a value in its place are for the screen (docs/design/localization/RIGHT_TO_LEFT.md §5.6). These tests
/// stand where a text leaves it: the clipboard, a saved report, the log, and what a screen reader and the system are told.
/// </summary>
public sealed class BoundaryIsolateTests
{
    private const string Mirrored = "qps-plocm";
    private const string Folder = "/תיקייה", FileName = "דוח.txt";

    /// <summary>A sentence of a window with a path in it.</summary>
    private static LocalizedText Shown() => ReportsMsg.SavedAsText(new PathValue(Folder + "/" + FileName, PathSyntax.Slash));

    private static bool HasIsolate(string? text) => text is not null && TextDirection.StripIsolates(text) != text;

    private static string? Name(Control control) => ControlAutomationPeer.CreatePeerForElement(control).GetName();

    [AvaloniaFact]
    public async Task Clipboard_text_holds_no_isolate()
    {
        using var language = Loc.UseForTest(Mirrored);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var clipboard = window.Clipboard!;
            string shown = Shown();
            Assert.True(HasIsolate(shown));
            string plain = TextDirection.StripIsolates(shown);
            Assert.Contains(Folder + "/" + FileName, plain, StringComparison.Ordinal);

            await TextClipboard.SetTextAsync(clipboard, shown);
            Assert.Equal(plain, await clipboard.TryGetTextAsync());

            // What is the person's own is copied as it is.
            await TextClipboard.SetExactAsync(clipboard, shown);
            Assert.Equal(shown, await clipboard.TryGetTextAsync());

            // The notification's own button.
            vm.Notify(Shown());
            Dispatcher.UIThread.RunJobs();
            Assert.True(HasIsolate(vm.Notification));
            window.FindControl<Button>("NotificationCopyButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(plain, await clipboard.TryGetTextAsync());
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>A person can select a shown text and copy it with the control's own command.</summary>
    [AvaloniaFact]
    public async Task Text_copied_out_of_a_control_holds_no_isolate()
    {
        using var language = Loc.UseForTest(Mirrored);
        string shown = Shown(), plain = TextDirection.StripIsolates(shown);
        var block = new SelectableTextBlock { Text = shown };
        var readOnly = new TextBox { Text = shown, IsReadOnly = true };
        var own = new TextBox { Text = shown };
        var window = new Window { Content = new StackPanel { Children = { block, readOnly, own } } };
        window.Show();
        try
        {
            block.SelectAll();
            block.Copy();
            await Copied(plain);
            readOnly.SelectAll();
            readOnly.Copy();
            await Copied(plain);
            own.SelectAll();
            own.Copy();
            await Copied(shown);
        }
        finally { window.Close(); }

        async Task Copied(string expected)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected, await window.Clipboard!.TryGetTextAsync());
            await window.Clipboard!.ClearAsync();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(ReportLanguageLineTests.Builders), MemberType = typeof(ReportLanguageLineTests))]
    public async Task Saved_report_holds_no_isolate(string builder)
    {
        using var language = Loc.UseForTest(Mirrored);
        string report = ReportLanguageLineTests.Report(builder);
        string root = Directory.CreateTempSubdirectory("filecat-saved-report-").FullName;
        var window = new ReportWindow(LocalizedText.Rendered("Report"), FileName, _ => Task.FromResult(report));
        window.Show();
        try
        {
            await SupplementaryReportWindowTests.Until(() => window.Text == report);
            string target = Path.Combine(root, "saved.txt");
            SupplementaryReportWindowTests.InstallPicker(window, () => Task.FromResult<Avalonia.Platform.Storage.IStorageFile?>(SupplementaryReportWindowTests.Chosen(target)));
            await SupplementaryReportWindowTests.Save(window);
            string saved = await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken);
            Assert.False(HasIsolate(saved));
            Assert.Equal(TextDirection.StripIsolates(report).ReplaceLineEndings("\n").TrimEnd('\n'), saved.ReplaceLineEndings("\n").TrimEnd('\n'));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The report that the list of operations saves goes past the window.</summary>
    [Fact]
    public void Saved_report_of_an_operation_holds_no_isolate()
    {
        using var language = Loc.UseForTest(Mirrored);
        string root = Directory.CreateTempSubdirectory("filecat-saved-report-").FullName;
        try
        {
            var job = new Job(new JobRequest { Kind = JobKind.Move, Destination = Core.Resources.Location.FileSystem(Path.Combine(root, FileName)) }, Shown(), "local", [], []);
            string target = Path.Combine(root, "saved.txt");
            Assert.Null(OperationReport.SaveAtomic(target, OperationReport.Capture(job), TestContext.Current.CancellationToken));
            string saved = File.ReadAllText(target);
            Assert.False(HasIsolate(saved));
            // The report writes a path as JSON does, so the name's letters stand there by their numbers.
            Assert.Contains(System.Text.Json.JsonSerializer.Serialize("fs:" + Path.Combine(root, FileName)), saved, StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>Without marks in what the window shows, the tests above would prove nothing.</summary>
    [Fact]
    public void Shown_reports_hold_isolates()
    {
        using var language = Loc.UseForTest(Mirrored);
        Assert.InRange(ReportLanguageLineTests.Builders.Count(builder => HasIsolate(ReportLanguageLineTests.Report(builder.Data))), 6, int.MaxValue);
    }

    [Theory]
    [InlineData(AnalysisReportFormat.Html)]
    [InlineData(AnalysisReportFormat.Markdown)]
    public async Task Html_report_holds_bdi_elements_and_no_isolate(AnalysisReportFormat format)
    {
        using var language = Loc.UseForTest(Mirrored);
        var none = System.Collections.Immutable.ImmutableDictionary<MeasurementState, ulong>.Empty;
        var totals = new AnalysisTotals(4, 0, 0, none, true);
        var logical = new AnalysisLogicalTotals(4, 1, none);
        var path = new AnalysisPathMetadata(1, "r", 0, FileName, AnalysisKind.File, "o", null, null, null, MeasurementState.Known, true, "utf8", [], null, null);
        var header = new AnalysisReportHeader(AnalysisMetric.OnDisk, AnalysisReportScope.FilteredView, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            NamespaceCoverage.CompleteUnderPolicy, AnalysisFreshness.Observed, AnalysisTaint.OrdinarySensitive, totals, logical, Shown(), 1);
        using var output = new MemoryStream();
        await AnalysisHumanReport.WriteAsync(output, header, Rows(), format, false, TestContext.Current.CancellationToken);
        string text = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains(format == AnalysisReportFormat.Html ? FileName : FileName.Replace(".", @"\.", StringComparison.Ordinal), text, StringComparison.Ordinal);
        Assert.False(HasIsolate(text));
        Assert.Equal(format == AnalysisReportFormat.Html, text.Contains("<bdi", StringComparison.Ordinal));

        async IAsyncEnumerable<AnalysisReportRow> Rows()
        {
            await Task.CompletedTask;
            yield return new AnalysisReportRow(path, Folder, totals, logical, NamespaceIncomplete: false, HasChargesElsewhere: false);
        }
    }

    [Fact]
    public void Log_line_holds_no_isolate()
    {
        using var language = Loc.UseForTest(Mirrored);
        var error = Fault.New<IOException>(Shown());
        Assert.True(HasIsolate(error.Message));
        string line = AppLog.Record(DateTime.UnixEpoch, LogLevel.Warning, Shown().ToEnglish(), error, diagnosticMode: true);
        Assert.Contains(FileName, line, StringComparison.Ordinal);
        Assert.False(HasIsolate(line));
    }

    [Theory]
    [InlineData("_Copy \u2068דוח.txt\u2069…", "Copy דוח.txt…")]
    [InlineData("文件(_F)", "文件")]
    [InlineData("a__b", "a_b")]
    [InlineData("Copy", "Copy")]
    public void Name_set_from_a_visible_text_holds_no_isolate_and_no_marker(string shown, string expected) => Assert.Equal(expected, AccessibleText.From(shown));

    [AvaloniaFact]
    public void Name_derived_from_a_controls_own_text_holds_no_isolate()
    {
        using var language = Loc.UseForTest(Mirrored);
        string shown = Shown(), plain = TextDirection.StripIsolates(shown);
        Control[] named =
        [
            new Button { Content = shown }, new CheckBox { Content = shown }, new RadioButton { Content = Shown() }, new ListBoxItem { Content = shown }, new ComboBoxItem { Content = shown },
            new MenuItem { Header = shown }, new TabItem { Header = shown }, new Expander { Header = shown }, new TreeViewItem { Header = shown },
        ];
        foreach (var control in named) Assert.Equal((control.GetType(), plain), (control.GetType(), Name(control)));
        Assert.Equal("Copy " + plain, Name(new MenuItem { Header = "_Copy " + shown }));

        // A row of a list is called what its item says of itself. A record that says nothing would name its fields.
        Assert.Equal(plain, Name(new ListBoxItem { Content = new NamedRow(shown) }));
        Assert.Null(AutomationProperties.GetName(new ListBoxItem { Content = new FieldsOfARow(shown) }));

        // The row of an operation changes while it is shown, so it says its name without marks itself.
        var row = new ViewModels.JobViewModel(new Job(new JobRequest { Kind = JobKind.Move, Destination = Location.FileSystem(Folder + "/" + FileName) }, Shown(), "local", [], []));
        row.Refresh();
        Assert.Contains(FileName, row.ToString(), StringComparison.Ordinal);
        Assert.False(HasIsolate(row.ToString()));
        Assert.Null(AutomationProperties.GetName(new ListBoxItem { Content = row }));

        // It follows the text, and a text without marks needs no name of its own.
        var button = new Button { Content = shown };
        button.Content = "Open " + shown;
        Assert.Equal("Open " + plain, Name(button));
        button.Content = "Close";
        Assert.Equal("Close", Name(button));
        Assert.Null(AutomationProperties.GetName(button));

        // A name that the view has given stays, whether it came before the text or after.
        var before = new Button();
        AutomationProperties.SetName(before, "Copy the report");
        before.Content = shown;
        Assert.Equal("Copy the report", Name(before));
        button.Content = shown;
        AutomationProperties.SetName(button, "Copy the report");
        button.Content = "Open " + shown;
        Assert.Equal("Copy the report", Name(button));
        button.Content = "Close";
        Assert.Equal("Copy the report", Name(button));
    }

    private sealed record NamedRow(string Text) { public override string ToString() => Text; }
    private sealed record FieldsOfARow(string Text);

    private sealed class ChangingRow(string text) : System.ComponentModel.INotifyPropertyChanged
    {
        public string Text { get; private set; } = text;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void Change(string text) { Text = text; PropertyChanged?.Invoke(this, new(nameof(Text))); }
        public override string ToString() => "not what is drawn";
    }

    /// <summary>Avalonia calls a row what its template drew, when that is one text, and only then what the item says.</summary>
    [AvaloniaFact]
    public void Name_of_a_row_drawn_as_one_text_holds_no_isolate_and_follows_the_text()
    {
        using var language = Loc.UseForTest(Mirrored);
        string shown = Shown(), plain = TextDirection.StripIsolates(shown);
        var changing = new ChangingRow(shown);
        var list = new ListBox
        {
            ItemsSource = new object[] { changing, new ChangingRow("Close") },
            ItemTemplate = new FuncDataTemplate<ChangingRow>((_, _) => new TextBlock { [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(ChangingRow.Text)) }),
        };
        var window = new Window { Content = list, Width = 600, Height = 200 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            ListBoxItem first = (ListBoxItem)list.ContainerFromIndex(0)!, second = (ListBoxItem)list.ContainerFromIndex(1)!;
            Assert.Equal((plain, "Close"), (Name(first), Name(second)));
            Assert.Equal(shown, Assert.IsType<TextBlock>(first.Presenter!.Child).Text);
            Assert.Null(AutomationProperties.GetName(second));
            changing.Change("Open " + shown);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Open " + plain, Name(first));
            changing.Change("Close");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Close", Name(first));
            Assert.Null(AutomationProperties.GetName(first));
        }
        finally { window.Close(); }
    }

    /// <summary>The name of a place stands in titles and sentences, which write out a mark that they find in a name.</summary>
    [AvaloniaFact]
    public void Names_of_places_hold_no_isolate()
    {
        using var language = Loc.UseForTest(Mirrored);
        var (services, _, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string file = OperatingSystem.IsWindows() ? @"C:\תיקייה\דוח.txt" : Folder + "/" + FileName;
            var results = services.ResultSets.Create(ToolsMsg.FlatTitle(FileName), Shown());
            List<Location> places = [HiddenDataProvider.Of(file), ResultSetProvider.LocationOf(results), RecoveryProvider.ForImage(file), RecoveryProvider.ForImage(file, 2)];
            if (OperatingSystem.IsWindows())
            {
                services.Providers.Register(new WindowsRegistryProvider());
                if (!services.Providers.TryGet(Schemes.Journal, out _)) services.Providers.Register(new UsnJournalProvider());
                places.AddRange([new(Schemes.Registry, ""), new(Schemes.Registry, @"HKEY_CURRENT_USER\Software"), new(Schemes.Journal, @"C:\")]);
            }
            foreach (var place in places)
            {
                var provider = services.Providers.For(place);
                string path = provider.GetDisplayPath(place), name = provider.GetDisplayName(place);
                Assert.False(HasIsolate(path), path);
                Assert.False(HasIsolate(name), name);
            }
            Assert.Contains(FileName, results.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("\\u", LocalizedText.Of(MessageArg.Name(services.Providers.For(places[1]).GetDisplayPath(places[1]))).ToString(), StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public void Names_help_and_titles_set_from_shown_texts_hold_no_isolate()
    {
        using var language = Loc.UseForTest(Mirrored);
        string shown = Shown(), plain = TextDirection.StripIsolates(shown);
        var box = new TextBox();
        AutomationProperties.SetName(box, shown);
        AutomationProperties.SetHelpText(box, shown);
        AutomationProperties.SetItemStatus(box, shown);
        var peer = ControlAutomationPeer.CreatePeerForElement(box);
        Assert.Equal((plain, plain, plain), (peer.GetName(), peer.GetHelpText(), AutomationProperties.GetItemStatus(box)));

        // Avalonia reads the help of a control without one from its tooltip.
        var button = new Button();
        ToolTip.SetTip(button, shown);
        Assert.Equal(plain, ControlAutomationPeer.CreatePeerForElement(button).GetHelpText());
        ToolTip.SetTip(button, "Copies the report");
        Assert.Equal("Copies the report", ControlAutomationPeer.CreatePeerForElement(button).GetHelpText());

        var window = new Window { Title = shown };
        Assert.Equal((plain, plain), (window.Title, Name(window)));
    }

    /// <summary>Every message that is only spoken, that becomes a name or that is compared with typed words.</summary>
    [Fact]
    public void Accessible_roles_are_rendered_without_isolates()
    {
        using var language = Loc.UseForTest(Mirrored);
        int spoken = 0, unmarked = 0;
        foreach (var message in CatalogForTests.All("FileCat.Core").Concat(CatalogForTests.All("FileCat.App")).Where(m => m.Placeholders.Count > 0))
        {
            bool isSpoken = message.Role is "accessibleName" or "accessibleHelp" or "announcement", isUnmarked = message.Role is "proposedName" or "typedWord" or "keywords";
            if (!isSpoken && !isUnmarked) continue;
            foreach (string key in message.VariantKeys)
                for (int step = 1; step <= message.Steps; step++)
                {
                    string text = CatalogForTests.Sample(message, key, step).ToString();
                    Assert.False(HasIsolate(text), $"{message.Id}{key}: {text}");
                }
            if (isSpoken) spoken++;
            else unmarked++;
        }
        Assert.InRange(spoken, 100, int.MaxValue);
        Assert.InRange(unmarked, 10, int.MaxValue);

        // The same values in a text of a window have them.
        Assert.True(HasIsolate(CatalogForTests.Sample(CatalogForTests.Find("App.Reports.SavedAs"), "", 1).ToString()));
    }
}
