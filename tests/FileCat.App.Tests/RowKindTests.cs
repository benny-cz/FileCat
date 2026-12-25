using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Metadata;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// What a row, a column or a line is, as a value beside its words (<c>CONVERSION_RULES.md</c> §5). Each decision is made
/// under a pseudo-language: no text that it could read is English there.
/// </summary>
public sealed class RowKindTests
{
    private const string Pseudo = "qps-ploc";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- T-01: what a drive is ----------------------------------------------------------------------------------------

    public static TheoryData<DriveKind, bool, string, string, string> Drives() => new()
    {
        // Kind, ready, the size cell, the location menu's detail, the picture.
        { DriveKind.NotResponding, false, "no response", nameof(DriveKind.NotResponding), nameof(IconKind.Drive) },
        { DriveKind.Unavailable, false, "not ready", nameof(DriveKind.Unavailable), nameof(IconKind.Drive) },
        { DriveKind.CDRom, false, "not ready", "No disc", nameof(IconKind.RemovableDrive) },
        { DriveKind.Removable, false, "not ready", "Not ready", nameof(IconKind.RemovableDrive) },
        { DriveKind.Network, false, "not ready", "Not ready", nameof(IconKind.NetworkDrive) },
        { DriveKind.Fixed, true, "1 KB free", "SYSTEM · 1 KB free", nameof(IconKind.Drive) },
        { DriveKind.Ram, true, "1 KB free", "SYSTEM · 1 KB free", nameof(IconKind.Drive) },
        { DriveKind.Unknown, true, "1 KB free", "SYSTEM · 1 KB free", nameof(IconKind.Drive) },
    };

    [Theory]
    [MemberData(nameof(Drives))]
    public void T01_Consumer_decides_by_the_value(DriveKind kind, bool ready, string cell, string detail, string picture)
    {
        var tag = new DriveTag(@"X:\", ready ? "SYSTEM" : null, kind, ready ? "NTFS" : null, ready ? 1024 : 0, ready ? 4096 : 0, ready);
        var row = new EntryData("X:", EntryKind.Drive) { Tag = tag };
        string Message() => cell switch
        {
            "no response" => ServicesMsg.DriveNotResponding,
            "not ready" => ServicesMsg.DriveNotReady,
            _ => ServicesMsg.DriveFreeSpace(1024),
        };
        Assert.Equal(cell.Replace("1 KB", Fmt.Size(1024, SizeStyle.Compact), StringComparison.Ordinal), Message());
        // A drive that gives no answer is told by its type alone.
        Assert.Equal(detail == kind.ToString() ? tag.DriveType : detail.Replace("1 KB", Fmt.Size(1024, SizeStyle.Compact), StringComparison.Ordinal),
            MainViewModel.DriveDetail(tag));
        using var language = Loc.UseForTest(Pseudo);

        Assert.StartsWith("[", Message(), StringComparison.Ordinal);
        Assert.Equal(Message(), Formatters.SizeCell(row));
        Assert.StartsWith("[", MainViewModel.DriveDetail(tag), StringComparison.Ordinal);
        Assert.Equal(picture, IconProvider.Classify(row).ToString());
    }

    // ---- T-03: what is known about a measured row ------------------------------------------------------------------------

    /// <summary>Every state that a row can have: the two predicates say what the texts say in English.</summary>
    [Fact]
    public void T03_The_values_equal_the_English_words()
    {
        int plain = 0, unknown = 0, rows = 0;
        foreach (var item in MeasuredRows())
        {
            rows++;
            using (Loc.UseForTest("en"))
            {
                Assert.Equal(DiskSpaceViewModel.StatusText(item) == "Observed", DiskSpaceViewModel.IsPlainlyObserved(item));
                foreach (var metric in Enum.GetValues<AnalysisMetric>())
                    Assert.Equal(DiskSpaceViewModel.ValueText(item, metric) == "Unknown", DiskSpaceViewModel.IsAmountUnknown(item));
            }
            if (DiskSpaceViewModel.IsPlainlyObserved(item)) plain++;
            if (DiskSpaceViewModel.IsAmountUnknown(item)) unknown++;
        }
        Assert.True(plain > 0 && unknown > 0 && rows > 1000, $"{plain}, {unknown} of {rows}");
    }

    [Fact]
    public void T03_Consumer_decides_by_the_value()
    {
        using var language = Loc.UseForTest(Pseudo);
        // Only a row that needs no word beside its numbers has no badge; "nothing is known" is a badge of its own.
        Assert.All(MeasuredRows(), item => Assert.Equal(DiskSpaceViewModel.IsPlainlyObserved(item) && !DiskSpaceViewModel.IsAmountUnknown(item),
            DiskSpaceViewModel.StateBadge(item) is null));
    }

    private static IEnumerable<AnalysisTreeItem> MeasuredRows()
    {
        var plain = new AnalysisTreeItem("a", AnalysisTree.RootKey, "A", 1, AnalysisKind.File, false, true, 0, 0, 1, false, false, "file", [], []);
        bool[] both = [false, true];
        return from kind in new[] { AnalysisKind.File, AnalysisKind.Directory, AnalysisKind.Link, AnalysisKind.Special }
               from synthetic in both
               from included in both
               from context in both
               from unknown in both
               from shared in both
               from unverified in both
               from amount in both
               from state in Enum.GetValues<MeasurementState>()
               select plain with
               {
                   Kind = kind, Synthetic = synthetic, IncludedByPolicy = included, IsFilterContext = context, Unknown = unknown,
                   SharedElsewhere = shared, IdentityUnverified = unverified ? 1u : 0u, Value = amount ? 7u : 0u, MetadataState = state,
               };
    }

    // ---- T-04 and T-05: the table's columns and its status line ----------------------------------------------------------

    [Theory]
    [InlineData(AnalysisMetric.FileSize)]
    [InlineData(AnalysisMetric.OnDisk)]
    [InlineData(AnalysisMetric.Files)]
    public void T04_Consumer_decides_by_the_value(AnalysisMetric metric)
    {
        using var language = Loc.UseForTest(Pseudo);
        // The column that shows the chosen measure is named after it, whatever its own title reads; no other column is.
        foreach (var column in Enum.GetValues<AnalysisTableColumn>())
            Assert.Equal(column == AnalysisTableColumn.Measure ? DiskSpaceViewModel.MeasureHeading(metric) : DiskUsageWindow2Msg.TableColumnText(column),
                DiskSpaceWindow.ColumnTitle(column, metric));
    }

    [Theory]
    [InlineData("Loading the next page", "Loading the next page", "")]
    [InlineData("The file was deleted.", "Loading the next page", "The file was deleted.")]
    [InlineData("Loading something else", "Loading the next page", "Loading something else")]
    [InlineData("The file was deleted.", null, "The file was deleted.")]
    public void T05_Consumer_decides_by_the_value(string shown, string? progress, string expected)
    {
        using var language = Loc.UseForTest(Pseudo);
        Assert.Equal(expected, DiskSpaceWindow.StatusAfterProgress(shown, progress));
    }

    // ---- T-08: the advice for an interrupted copy -----------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T08_Consumer_decides_by_the_value(bool advised)
    {
        // The problem's words say nothing about a new transfer; whether they do is a value of the record.
        string folder = Path.Combine(Path.GetTempPath(), "filecat-row-kind");
        var row = new InterruptedJobViewModel(new InterruptedJob("journal", nameof(JobKind.Copy), "Copy", DateTime.UtcNow,
            [Path.Combine(folder, "source")], Location.FileSystem(Path.Combine(folder, "target")).Serialize(), [], [], 0, 1)
            { TransferIntentProblem = LocalizedText.Rendered("¿?"), AdvisesNewTransfer = advised });
        using var language = Loc.UseForTest(Pseudo);

        Assert.True(row.CanReviewNewTransfer);
        int problem = row.Details.IndexOf("¿?", StringComparison.Ordinal);
        Assert.True(problem > 0, row.Details);
        // What follows the problem: nothing (a test language closes its brackets there), or the advice.
        Assert.Equal(advised, !row.Details[(problem + 2)..].Any(char.IsLetter));
    }

    // ---- T-09: the lines of About FileCat --------------------------------------------------------------------------------

    [AvaloniaFact]
    public void T09_Producer_sets_the_value()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        using var language = Loc.UseForTest(Pseudo);
        try
        {
            var facts = AboutDialog.Facts(vm);
            Assert.Equal(Enum.GetValues<AboutFactKey>(), facts.Select(fact => fact.Key));
            Assert.Equal(services.Paths.SettingsDirectory, facts.Single(fact => fact.Key == AboutFactKey.Settings).Value);
            Assert.Equal(services.Paths.LocalDirectory, facts.Single(fact => fact.Key == AboutFactKey.LocalData).Value);
            Assert.Equal(ThemeManager.Current.DisplayName, facts.Single(fact => fact.Key == AboutFactKey.Theme).Value);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    // ---- T-10: what a pasted text holds ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("FileCat-Appearance-1:", nameof(AppearanceTransferKind.Appearance))]
    [InlineData("  FileCat-Workspace-1:", nameof(AppearanceTransferKind.Workspace))]
    [InlineData("FileCat-AppearanceWorkspace-1:", nameof(AppearanceTransferKind.AppearanceAndWorkspace))]
    [InlineData("anything else", null)]
    [InlineData(null, null)]
    public void T10_Consumer_decides_by_the_value(string? text, string? holds)
    {
        using var language = Loc.UseForTest(Pseudo);
        foreach (var wanted in Enum.GetValues<AppearanceTransferKind>())
            Assert.Equal(wanted.ToString() == holds ? null : holds, AppearanceTransferDialog.OtherKind(wanted, text)?.ToString());
    }

    // ---- T-11: the box that a refused byte range sends the focus to ----------------------------------------------------

    [Theory]
    [InlineData("x", "1", nameof(CompareInputField.Offset))]
    [InlineData("-1", "1", nameof(CompareInputField.Offset))]
    [InlineData("0xZ", "1", nameof(CompareInputField.Offset))]
    [InlineData("0", "0", nameof(CompareInputField.Count))]
    [InlineData("0", "one", nameof(CompareInputField.Count))]
    [InlineData("100", "1", nameof(CompareInputField.Offset))]
    [InlineData("0x60", "5", nameof(CompareInputField.Offset))]
    [InlineData(" 0x5f ", " 5 ", null)]
    [InlineData("0", "100", null)]
    public void T11_Consumer_decides_by_the_value(string offset, string count, string? box)
    {
        using var language = Loc.UseForTest(Pseudo);
        Assert.Equal(box, CompareWindow.ByteRangeProblem(offset, count, 100, out long start, out long length)?.Field.ToString());
        if (box is null) Assert.InRange(start + length, 1, 100);
    }

    // ---- T-12: the lines of a transfer's review --------------------------------------------------------------------------

    [AvaloniaFact]
    public void T12_Producer_sets_the_value_and_the_review_emphasizes_by_it()
    {
        using var language = Loc.UseForTest(Pseudo);
        string folder = Path.Combine(Path.GetTempPath(), "filecat-row-kind");
        var source = ItemRef.ForFileSystemPath(Path.Combine(folder, "old name.txt"), EntryKind.File);

        var lines = InterruptedJobText.ApprovalHighlights(JobKind.Copy, Location.FileSystem(folder), [source], 1, "new name.txt",
            new TransferOptions(), QueueMode.Queue, newTransfer: false);

        Assert.Single(lines, line => line.Kind == OverlayLineKind.ExistingItems);
        var names = Assert.Single(lines, line => line.Kind == OverlayLineKind.SourceToTargetName);
        Assert.Contains("old name.txt → new name.txt", names.Text, StringComparison.Ordinal);
        Assert.All(lines.Where(line => line != names), line => Assert.NotEqual(OverlayLineKind.SourceToTargetName, line.Kind));

        // Nothing in the line's words says so in this language: its kind alone makes the two names stand out.
        Assert.Equal(["old name.txt", "new name.txt"], Emphasized(names));
        Assert.Empty(Emphasized(names.Text));

        static string[] Emphasized(OverlayLine line) => (OverlayDialogService.ReviewLine(line).Inlines ?? [])
            .OfType<Run>().Where(run => run.FontWeight == FontWeight.Bold).Select(run => run.Text!).ToArray();
    }

    // ---- T-15: a synchronization that has nothing to do -------------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void T15_Consumer_decides_by_the_value(bool differs)
    {
        using var language = Loc.UseForTest(Pseudo);
        var difference = new TreeDiffEntry("only left.txt", TreeDiffKind.LeftOnly, new EntryData("only left.txt", EntryKind.File), null);
        var window = new SyncWindow(new TreeCompareResult(differs ? [difference] : [], true, 1),
            new SyncContext("owned-left", "owned-right", true, true, true, true, static (_, _, _) => false));
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var run = window.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary"));
            Assert.Equal(differs, run.IsEffectivelyEnabled);
        }
        finally { window.Close(); }
    }

    // ---- T-27: how a screen reader names a row --------------------------------------------------------------------------

    public static TheoryData<EntryKind, string> Rows() => new()
    {
        { EntryKind.Parent, nameof(AutomationRowKind.ParentNavigation) },
        { EntryKind.Drive, nameof(AutomationRowKind.Drive) },
        { EntryKind.Server, nameof(AutomationRowKind.Server) },
        { EntryKind.Share, nameof(AutomationRowKind.Share) },
        { EntryKind.RegistryKey, nameof(AutomationRowKind.RegistryKey) },
        { EntryKind.RegistryValue, nameof(AutomationRowKind.RegistryValue) },
        { EntryKind.Directory, nameof(AutomationRowKind.Folder) },
        { EntryKind.File, nameof(AutomationRowKind.File) },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void T27_Producer_sets_the_value(EntryKind entry, string kind)
    {
        var row = new EntryData("name", entry);
        using var language = Loc.UseForTest(Pseudo);
        Assert.Equal(kind, FileListControl.RowKind(row).ToString());
        Assert.Equal(FileListControl.RowKind(row).DisplayName(), FileListControl.ItemKind(row));
    }

    [Fact]
    public void T27_A_provider_words_its_own_items_whatever_the_words_are()
    {
        using var language = Loc.UseForTest(Pseudo);
        // "folder" as a provider's own word is still the provider's word.
        foreach (string words in new[] { "Deleted file", "folder", "drive" })
        {
            var row = new EntryData("name", EntryKind.File) { Tag = new ProviderWords(words) };
            Assert.Equal(AutomationRowKind.ProviderItem, FileListControl.RowKind(row));
            Assert.Equal(words, FileListControl.ItemKind(row));
        }
        Assert.Equal(AutomationRowKind.File, FileListControl.RowKind(new EntryData("name", EntryKind.File) { Tag = new ProviderWords("") }));
    }

    private sealed class ProviderWords(string kind) : IDisplayDetails
    {
        public string KindText => kind;
        public string DetailsText => "";
    }

    // ---- T-28: the preview's line of size and date ------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task T28_A_picture_replaces_how_the_bytes_were_shown_and_keeps_the_size_and_date()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(prepareFiles: folder =>
            File.WriteAllBytes(Path.Combine(folder, "bytes.bin"), [0, 1, 2, 3, 0, 255, 254, 0]));
        using var language = Loc.UseForTest(Pseudo);
        try
        {
            var tab = vm.ActiveTab!;
            for (int i = 0; i < 250 && !(tab.Listing.State == ListingState.Complete && tab.Listing.FocusName("bytes.bin")); i++) await Task.Delay(20, Ct);
            await vm.ExecuteAsync(CommandIds.QuickView);
            QuickViewPane? pane = null;
            string? Shown() => pane is null ? null : ((TextBlock)Field(pane, "_info").GetValue(pane)!).Text;
            LocalizedText? KeptFacts() => pane is null ? null : (LocalizedText?)Field(pane, "_facts").GetValue(pane);
            string? Facts() => KeptFacts();
            for (int i = 0; i < 250 && !(Facts() is { } facts && Shown() is { } shown && shown.Length > facts.Length); i++)
            {
                await Task.Delay(20, Ct);
                window.CaptureRenderedFrame()?.Dispose();
                pane = window.GetVisualDescendants().OfType<QuickViewPane>().SingleOrDefault(view => view.IsEffectivelyVisible);
            }
            string kept = Facts()!;
            string bytes = Shown()!;
            Assert.Contains(kept, bytes, StringComparison.Ordinal);

            // A picture of this item has arrived.
            Field(pane!, "_pictureKey").SetValue(pane, Field(pane!, "_shownKey").GetValue(pane));
            var caption = LocalizedText.Rendered("PNG, 2 × 2");
            Field(pane!, "_pictureCaption").SetValue(pane, caption);
            typeof(QuickViewPane).GetMethod("ShowPictureIfReady", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pane, null);

            Assert.NotEqual(bytes, Shown());
            Assert.Contains("PNG, 2 × 2", Shown(), StringComparison.Ordinal);
            Assert.Equal(kept, Facts());
            Assert.Equal(Fmt.Parts(KeptFacts(), caption).ToString(), Shown());
        }
        finally { AccessibilityTests.Close(services, window, root); }

        static FieldInfo Field(QuickViewPane pane, string name) => pane.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    }

    // ---- T-29: the lines of a value's tooltip ----------------------------------------------------------------------------

    [AvaloniaFact]
    public void T29_Consumer_decides_by_the_value()
    {
        using var language = Loc.UseForTest(Pseudo);
        // The words of a line do not say what it is.
        var tip = new ValueTip("Zone", "Internet", [new("0x00000003"), new("¿?", TipLineKind.Code), new("¿? again", TipLineKind.Source), "Source: nobody"]);

        Assert.Equal([("0x00000003", ""), ("¿?", "tipCode"), ("¿? again", "tipSource"), ("Source: nobody", "")],
            tip.Children.OfType<TextBlock>().Skip(2).Select(line => (line.Text!, string.Join(' ', line.Classes))));
        string first = Fmt.LabelValue(LocalizedText.Rendered("Zone"), LocalizedText.Rendered("Internet")).ToString();
        Assert.Equal(first + "\n0x00000003\n¿?\n¿? again\nSource: nobody", tip.Text);
    }

    // ---- T-55: a command's group in the command search ------------------------------------------------------------------

    /// <summary>The group that a command belongs to is one of the words that it is looked up by, in the words that are shown.</summary>
    [Fact]
    public void T55_A_command_is_listed_by_the_shown_name_of_its_group()
    {
        using var language = Loc.UseForTest(Pseudo);
        var registry = CommandRegistry.CreateDefault();
        foreach (var group in Enum.GetValues<CommandCategory>())
        {
            var command = registry.All.First(command => command.Category == group);
            var entry = new CommandSearch.Entry(command.Id, "¿?", command.Category.DisplayName(), null, null, []);
            Assert.Same(entry, Assert.Single(CommandSearch.Rank(group.DisplayName(), [entry], [])));
        }
    }
}
