using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    // M-07: the cells both table views share (memory and private index).
    private static readonly Geometry FolderGlyph = Geometry.Parse("M0,2 L5,2 L6.5,3.5 L14,3.5 L14,12 L0,12 Z");
    private static readonly Geometry FileGlyph = Geometry.Parse("M2,0 L9,0 L12,3 L12,14 L2,14 Z M9,0 L9,3 L12,3");
    private static readonly Geometry OtherGlyph = Geometry.Parse("M1,7 A6,6 0 1 1 13,7 A6,6 0 1 1 1,7 Z");

    /// <summary>A folder, file or other glyph in the theme's icon colors, so folders and files read apart.</summary>
    private static Control EntryIcon(AnalysisTreeItem item)
    {
        var palette = ThemeManager.Current;
        (Geometry glyph, string color, string label) = item.Kind switch
        {
            AnalysisKind.Directory => (FolderGlyph, palette.FolderIcon, DiskUsageWindow2Msg.EntryKind(item.Kind)),
            AnalysisKind.File => (FileGlyph, palette.FileIcon, DiskUsageWindow2Msg.EntryKind(item.Kind)),
            _ => (OtherGlyph, palette.TextMuted, item.Synthetic ? DiskUsageWindow2Msg.EntryGroup : DiskUsageWindow2Msg.EntryKind(item.Kind))
        };
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = glyph, Width = 14, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
            Fill = item.Kind == AnalysisKind.File ? null : new SolidColorBrush(Color.Parse(color)),
            Stroke = new SolidColorBrush(Color.Parse(color)), StrokeThickness = item.Kind == AnalysisKind.File ? 1.2 : 0
        };
        AutomationProperties.SetName(icon, label);
        return icon;
    }

    /// <summary>The share column: a bar as long as the share, under the share in figures (or "unknown").</summary>
    private static Control ShareCell(int? tenths, string text)
    {
        var palette = ThemeManager.Current;
        var cell = new Grid { VerticalAlignment = VerticalAlignment.Stretch, ColumnDefinitions = new("*,Auto") };
        var track = new Grid { VerticalAlignment = VerticalAlignment.Center, Height = 6, Margin = new Thickness(0, 0, 6, 0) };
        if (tenths is { } share)
        {
            var accent = Color.Parse(palette.ActiveAccent);
            track.ColumnDefinitions = new ColumnDefinitions { new(Math.Max(share, 0), GridUnitType.Star), new(Math.Max(1000 - share, 0), GridUnitType.Star) };
            var bar = new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(accent) };
            track.Children.Add(bar);
            track.Background = new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B));
        }
        cell.Children.Add(track);
        var figure = new TextBlock { Text = text, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MinWidth = 52 };
        Grid.SetColumn(figure, 1); cell.Children.Add(figure);
        Grid.SetColumn(cell, 3);
        AutomationProperties.SetName(cell, text);
        return cell;
    }

    /// <summary>The status line once a page is there: the progress that was announced for it goes, any other message stays.</summary>
    internal static string? StatusAfterProgress(string? shown, string? progress) => shown == progress ? "" : shown;

    /// <summary>A column's title. The value column is named after the measure that the view shows (M-03).</summary>
    internal static LocalizedText ColumnTitle(AnalysisTableColumn column, AnalysisMetric metric) =>
        column == AnalysisTableColumn.Measure ? DiskSpaceViewModel.MeasureHeading(metric) : DiskUsageWindow2Msg.TableColumnText(column);

    /// <summary>The column that an order of the private-index table belongs to.</summary>
    private static AnalysisTableColumn OrderColumn(AnalysisHierarchySort order) => order switch
    {
        AnalysisHierarchySort.FileSize => AnalysisTableColumn.FileSize,
        AnalysisHierarchySort.Files => AnalysisTableColumn.Files,
        AnalysisHierarchySort.Name => AnalysisTableColumn.Name,
        AnalysisHierarchySort.MetadataState => AnalysisTableColumn.State,
        _ => AnalysisTableColumn.Measure,
    };

    /// <summary>The column that an order of the memory table or of a grouped view belongs to.</summary>
    private static AnalysisTableColumn OrderColumn(AnalysisTableSort order) => order switch
    {
        AnalysisTableSort.FileSize => AnalysisTableColumn.FileSize,
        AnalysisTableSort.FilePaths => AnalysisTableColumn.Files,
        AnalysisTableSort.Name => AnalysisTableColumn.Name,
        AnalysisTableSort.MeasurementState => AnalysisTableColumn.State,
        _ => AnalysisTableColumn.Measure,
    };

    /// <summary>What a screen reader says of a column's header; <paramref name="descending"/> is null while another column orders the table.</summary>
    private static string OrderHeaderName(LocalizedText column, bool? descending) => descending switch
    {
        true => DiskUsageWindow2Msg.OrderByColumnDescending(column),
        false => DiskUsageWindow2Msg.OrderByColumnAscending(column),
        null => DiskUsageWindow2Msg.OrderByColumn(column),
    };

    /// <summary>An entry's name in a row; a folder that macOS shows as one file says so.</summary>
    private static LocalizedText EntryCaption(string name, bool package) =>
        package ? DiskUsageWindow2Msg.PackageNameText(name) : LocalizedText.Of(MessageArg.Name(name, 4096));

    /// <summary>The figure of the share column. An entry of unknown size says so; one charged elsewhere or not measured has no share to show.</summary>
    private static LocalizedText ShareCellText(AnalysisTreeItem item, int? share) => share is { } known ? DiskSpaceViewModel.ShareText(known)
        : item.Unknown && item.Value == 0 ? DiskUsageWindow2Msg.ShareUnknownText : LocalizedText.Empty;

    /// <summary>M-19: a row reads its name, the measure and value, its share, then what is not plain about it.</summary>
    private static LocalizedText RowName(AnalysisTreeItem item, LocalizedText caption, AnalysisMetric metric, int? share) => Fmt.List(new[]
    {
        caption, DiskUsageWindow2Msg.RowMeasureText(DiskSpaceViewModel.MeasureHeading(metric), DiskSpaceViewModel.ValueText(item, metric)),
        share is { } known ? DiskUsageWindow2Msg.RowShareText(known / 1000.0) : item.Unknown && item.Value == 0 ? DiskUsageWindow2Msg.RowShareUnknownText : null,
        DiskUsageWindow2Msg.RowFileSizeText(DiskSpaceViewModel.LogicalText(item)), DiskSpaceViewModel.FilesPhrase(item),
        DiskSpaceViewModel.IsPlainlyObserved(item) ? null : DiskSpaceViewModel.StatusText(item)
    }.OfType<LocalizedText>(), ListKind.Plain);

    /// <summary>The figures of a row in one line, for its tooltip.</summary>
    private static LocalizedText RowFigures(AnalysisTreeItem item, AnalysisMetric metric) => DiskUsageWindow2Msg.RowFiguresText(DiskSpaceViewModel.MeasureHeading(metric),
        DiskSpaceViewModel.ValueText(item, metric), DiskSpaceViewModel.LogicalText(item), DiskSpaceViewModel.FilePathsText(item), DiskSpaceViewModel.StatusText(item));

    /// <summary>A row's state as a small badge in the state column.</summary>
    private static Control StateBadge(string text)
    {
        var palette = ThemeManager.Current;
        var badge = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse(palette.TextMuted)),
            Child = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }
        };
        AutomationProperties.SetName(badge, text);
        Grid.SetColumn(badge, 6);
        return badge;
    }
}
