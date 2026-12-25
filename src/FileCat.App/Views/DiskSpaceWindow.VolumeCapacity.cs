using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private readonly record struct CapacityContext(LocalizedText Scope, LocalizedText Amount, LocalizedText Details, LocalizedText Coverage, bool Warning);

    private Button VolumeCapacityRibbon(Func<ImmutableDictionary<string, AnalysisVolumeCapacity>> samples,
        Func<ImmutableArray<RootBinding>> roots, Func<UInt128?> fullAllocation, Func<CapacityContext> currentAnalysis)
    {
        var button = new Button { Content = new TextBlock { TextWrapping = TextWrapping.Wrap }, IsVisible = false };
        AutomationProperties.SetAutomationId(button, "AnalysisVolumeCapacity");
        AutomationProperties.SetHelpText(button, DiskUsageWindow2Msg.VolumeCapacityHelp);
        button.Click += async (_, _) => await ShowVolumeCapacityAsync(samples(), roots(), fullAllocation(), currentAnalysis());
        return button;
    }

    private static void RefreshVolumeCapacityRibbon(Button ribbon, ImmutableDictionary<string, AnalysisVolumeCapacity> samples)
    {
        ribbon.IsVisible = samples.Count != 0;
        if (samples.IsEmpty) return;
        string title = DiskUsageWindow2Msg.VolumeCapacityOfLocations(samples.Count);
        if (samples.Count == 1)
        {
            var sample = samples.Values.Single();
            title = DiskUsageWindow2Msg.VolumeCapacityFigures(Counted(sample.UsedBytes), Counted(sample.FreeBytes));
        }
        ((TextBlock)ribbon.Content!).Text = title;
        AutomationProperties.SetName(ribbon, title);
    }

    private async Task ShowVolumeCapacityAsync(ImmutableDictionary<string, AnalysisVolumeCapacity> samples,
        ImmutableArray<RootBinding> roots, UInt128? fullAllocation, CapacityContext currentAnalysis)
    {
        if (samples.IsEmpty) return;
        var content = new StackPanel { Spacing = 8 };
        var current = new StackPanel { Spacing = 4 };
        var coverage = new ReadingStatus(Paragraph(currentAnalysis.Coverage));
        coverage.SetWarning(currentAnalysis.Warning);
        current.Children.Add(Heading(DiskUsageWindow2Msg.CurrentAnalysis));
        current.Children.Add(Paragraph(currentAnalysis.Scope, "Secondary"));
        var amount = MeasureLabel();
        amount.Text = KeepMeasurementUnits(currentAnalysis.Amount);
        current.Children.Add(amount);
        if (!currentAnalysis.Details.IsEmpty) current.Children.Add(Paragraph(KeepMeasurementUnits(currentAnalysis.Details), "Secondary"));
        current.Children.Add(coverage);
        content.Children.Add(Section(current));
        var filesystems = new StackPanel { Spacing = 7 };
        filesystems.Children.Add(Heading(roots.Length == 1 ? DiskUsageWindow2Msg.ContainingFilesystem : DiskUsageWindow2Msg.ContainingFilesystems));
        content.Children.Add(Section(filesystems));
        foreach (var root in roots)
        {
            if (!samples.TryGetValue(root.Id, out var sample)) continue;
            var scope = sample.WholeVolumeVerified ? DiskUsageWindow2Msg.SourceIsFilesystemRootText : DiskUsageWindow2Msg.CapacityOfContainingFilesystemText;
            if (roots.Length != 1) filesystems.Children.Add(Heading(AnalysisNames.Display(root.Label, 120)));
            // I-10: the capacity drawn beside its figures; this analysis's share only where one location's unfiltered On disk
            // view knows its observed allocation.
            filesystems.Children.Add(CapacityBar(sample, roots.Length == 1 ? fullAllocation : null));
            var figures = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10, RowSpacing = 4 };
            filesystems.Children.Add(figures);
            AddFigure(DiskUsageWindow2Msg.ReportedUsed, DiskSpaceViewModel.Bytes(sample.UsedBytes));
            AddFigure(DiskUsageWindow2Msg.ReportedFree, DiskSpaceViewModel.Bytes(sample.FreeBytes));
            AddFigure(DiskUsageWindow2Msg.AvailableToYou, DiskSpaceViewModel.Bytes(sample.AvailableBytes));
            AddFigure(DiskUsageWindow2Msg.ReportedCapacity, DiskSpaceViewModel.Bytes(sample.TotalBytes));
            if (sample.MayShareCapacity)
                filesystems.Children.Add(Paragraph(DiskUsageWindow2Msg.SharedCapacityNote));
            else if (roots.Length == 1 && sample.WholeVolumeVerified && fullAllocation is { } known)
            {
                AddFigure(DiskUsageWindow2Msg.KnownObservedAllocation, DiskSpaceViewModel.Bytes(known));
                // L-08: the label says which way the difference is taken, so "+10 GiB" reads as "reported used is larger".
                AddFigure(DiskUsageWindow2Msg.UsedMinusObserved, VolumeDifference(sample.UsedBytes, known));
                filesystems.Children.Add(Paragraph(DiskUsageWindow2Msg.OnlyObservedAllocationCounted));
            }
            else if (sample.WholeVolumeVerified)
                filesystems.Children.Add(Paragraph(DiskUsageWindow2Msg.DifferenceAvailability));
            filesystems.Children.Add(Paragraph(Fmt.Lines(scope, DiskUsageWindow2Msg.CapacityMeasuredText(DiskSpaceViewModel.LocalTime(sample.ObservedUtc)),
                DiskUsageWindow2Msg.VolumeIdText(sample.VolumeIdentity)), "Secondary"));

            void AddFigure(string label, string value)
            {
                int row = figures.RowDefinitions.Count;
                figures.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var key = Paragraph(label);
                var number = ReadingLabel("Text", FontWeight.SemiBold);
                number.Text = KeepMeasurementUnits(value);
                number.TextAlignment = TextAlignment.Right;
                number.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetRow(key, row);
                Grid.SetRow(number, row);
                Grid.SetColumn(number, 1);
                figures.Children.Add(key);
                figures.Children.Add(number);
            }
        }
        await _dialogs.ShowCustomAsync(DiskUsageWindow2Msg.VolumeCapacity, content, [new DialogButton(DialogContractsMsg.Close, true, IsDefault: true, IsCancel: true)]);

        static Border Section(Control body) => ReadingSurface(body, new Thickness(8, 6), new Thickness(2, 0, 0, 0), "Accent");
        static TextBlock Paragraph(string text, [Technical] string role = "Text")
        {
            var label = ReadingLabel(role);
            label.Text = text;
            return label;
        }
        static TextBlock Heading(string text) => SectionLabel(text);
    }

    /// <summary>
    /// I-10: a stacked bar of one filesystem's reported capacity: this analysis's observed allocation (when
    /// <paramref name="analysis"/> is known), the rest of the reported used space, free space, and what the filesystem
    /// reports as neither (reserved, or other volumes of a shared pool), with a legend that names each part and its size.
    /// The bar adds no figure the list below does not give; its accessible name says the same in words.
    /// </summary>
    internal static Control CapacityBar(AnalysisVolumeCapacity sample, UInt128? analysis)
    {
        UInt128 total = sample.TotalBytes, used = UInt128.Min(sample.UsedBytes, total), free = UInt128.Min(sample.FreeBytes, total - used);
        UInt128 mine = analysis is { } known ? UInt128.Min(known, used) : 0, other = used - mine, rest = total - used - free;
        var parts = new (AnalysisCapacityPart Part, UInt128 Bytes, double Opacity)[]
        {
            (AnalysisCapacityPart.ThisAnalysis, mine, 1), (AnalysisCapacityPart.OtherUsed, other, 1),
            (AnalysisCapacityPart.Free, free, 1), (AnalysisCapacityPart.Neither, rest, 0.35),
        };
        var bar = new Grid { Height = 14, ColumnSpacing = 1 };
        var legend = new WrapPanel { ItemSpacing = 14, LineSpacing = 4 };
        foreach (var part in parts)
        {
            if (part.Bytes == 0 || total == 0) continue;
            // A sliver too thin to see keeps two pixels, so a small share is never drawn as none.
            bar.ColumnDefinitions.Add(new ColumnDefinition(new GridLength((double)part.Bytes / (double)total, GridUnitType.Star)) { MinWidth = 2 });
            var segment = new Border { Opacity = part.Opacity, [!Border.BackgroundProperty] = BrushOf(part.Part) };
            Grid.SetColumn(segment, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(segment);
            var swatch = new Border
            {
                Width = 10, Height = 10, BorderThickness = new Thickness(1), Opacity = part.Opacity, VerticalAlignment = VerticalAlignment.Center,
                [!Border.BackgroundProperty] = BrushOf(part.Part),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("FcAnalysisDivider")
            };
            var name = ReadingLabel("Secondary");
            name.Text = KeepMeasurementUnits(DiskUsageWindow2Msg.CapacityLegend(part.Part, Counted(part.Bytes)));
            legend.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { swatch, name } });
        }
        var frame = new Border
        {
            Child = bar, BorderThickness = new Thickness(1), Margin = new Thickness(0, 2, 0, 0),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("FcAnalysisSurface"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("FcAnalysisDivider")
        };
        var words = analysis is null ? DiskUsageWindow2Msg.CapacityInWordsText(Counted(used), Counted(total), Counted(free))
            : DiskUsageWindow2Msg.CapacityInWordsWithAnalysisText(Counted(used), Counted(total), Counted(mine), Counted(free));
        AutomationProperties.SetName(frame, DiskUsageWindow2Msg.CapacityBarName(words));
        ToolTip.SetTip(frame, words.ToString());
        var shown = new StackPanel { Spacing = 5, Children = { frame, legend } };
        AutomationProperties.SetAutomationId(shown, "AnalysisCapacityBar");
        return shown;

        static DynamicResourceExtension BrushOf(AnalysisCapacityPart part) => part switch
        {
            AnalysisCapacityPart.ThisAnalysis => new("FcAnalysisAccent"),
            AnalysisCapacityPart.OtherUsed => new("FcAnalysisSecondary"),
            AnalysisCapacityPart.Free => new("FcAnalysisSurface"),
            _ => new("FcAnalysisDivider")
        };
    }

    /// <summary>A size as a message takes it; sizes a signed 64-bit count cannot hold do not occur on a volume.</summary>
    private static long Counted(UInt128 bytes) => (long)UInt128.Min(bytes, long.MaxValue);

    private static LocalizedText CapacityScope(LocalizedText label, AnalysisSavedView view) => Fmt.Parts(label,
        view.ShowUnknown ? DiskUsageWindow2Msg.UncertainFilterResultsText
        : !string.IsNullOrWhiteSpace(view.Query) || view.PanelFilter is not null ? DiskUsageWindow2Msg.FilteredResultsText : null);

    /// <summary>L-08: how much more, or less, the filesystem reports as used than the analysis observed.</summary>
    internal static LocalizedText VolumeDifference(UInt128 used, UInt128 known) => used == known ? DiskSpaceViewModel.Bytes(0)
        : used > known ? DiskUsageWindowMsg.AmountMoreText(DiskSpaceViewModel.Bytes(used - known)) : DiskUsageWindowMsg.AmountLessText(DiskSpaceViewModel.Bytes(known - used));

    /// <remarks>
    /// The view must show the whole analysis: "All locations", or (I-10, L-08) the one captured folder a single-location
    /// analysis opens on since M-02, which holds the same totals. Before, that default view never qualified.
    /// </remarks>
    private static bool CanShowVolumeDifference(AnalysisSavedView view, AnalysisPhase phase, ScanPolicy policy, string? singleRootFolder = null) =>
        phase == AnalysisPhase.Finished && policy.BasisIds.Length == 1 &&
        view is { Metric: AnalysisMetric.OnDisk, Grouping: AnalysisGroupingDimension.FolderHierarchy, Root: null, ShowUnknown: false, PanelFilter: null } &&
        (view.Scope == AnalysisTree.RootKey || singleRootFolder is not null && view.Scope == singleRootFolder) && string.IsNullOrWhiteSpace(view.Query);

    private sealed partial class SessionView
    {
        private CapacityContext CurrentAnalysisCapacityContext()
        {
            if (Model.Tree is not { } tree) return new(LocalizedText.Empty,
                DiskUsageWindowMsg.AsSentenceText(DiskUsageMsg.NoMeasurementsYetText), LocalizedText.Empty, LocalizedText.Empty, false);
            var view = Model.PublishedReportView;
            string scope = ResultScopeName(tree, view.Scope);
            var (amount, details) = Model.ScopeReading(compact: false);
            return new(CapacityScope(LocalizedText.Of(MessageArg.Name(scope, 120)), view), amount, details ?? LocalizedText.Empty,
                CoverageHeadline(tree.Snapshot.Coverage, tree.Snapshot.Freshness), HasCoverageWarning(tree.Snapshot.Coverage, tree.Snapshot.Freshness));
        }

        private UInt128? FullVolumeAllocation()
        {
            if (Model.IsIndexedRuntimePreview || Model.Tree is not { } tree || !CanShowVolumeDifference(Model.PublishedReportView,
                tree.Snapshot.Phase, tree.Snapshot.Policy, DiskSpaceViewModel.SingleRootFolder(tree))) return null;
            return tree.Projection.Totals.Known;
        }
    }

    private sealed partial class IndexedSessionView
    {
        private ImmutableDictionary<string, AnalysisVolumeCapacity> CurrentCapacity =>
            _runtimeAcquisition?.RuntimeSession.VolumeCapacities ?? ImmutableDictionary<string, AnalysisVolumeCapacity>.Empty;

        private CapacityContext CurrentAnalysisCapacityContext()
        {
            var view = CapturePublishedView();
            var descriptor = _source.Descriptor;
            return new(CapacityScope(_shownReading.Scope, view), _shownReading.Amount, _shownReading.Facts,
                CoverageHeadline(descriptor.Coverage, descriptor.Freshness), HasCoverageWarning(descriptor.Coverage, descriptor.Freshness));
        }

        private UInt128? FullVolumeAllocation()
        {
            if (_building || _publishing || _navigationCancel is not null) return null;
            var descriptor = _source.Descriptor;
            return CanShowVolumeDifference(CapturePublishedView(), descriptor.Phase, descriptor.Policy)
                ? _explorer.Totals.Known : null;
        }
    }
}

/// <summary>I-10: the parts of a filesystem's reported capacity that the capacity bar and its legend show.</summary>
internal enum AnalysisCapacityPart
{
    ThisAnalysis,
    OtherUsed,
    Free,
    Neither
}
