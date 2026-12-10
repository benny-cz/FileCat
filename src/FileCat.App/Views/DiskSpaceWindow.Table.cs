using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.Analysis;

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
            AnalysisKind.Directory => (FolderGlyph, palette.FolderIcon, "Folder"),
            AnalysisKind.File => (FileGlyph, palette.FileIcon, "File"),
            _ => (OtherGlyph, palette.TextMuted, item.Synthetic ? "Group" : "Other entry")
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
