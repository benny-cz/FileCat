using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.Analysis;

namespace FileCat.App.Controls.DiskSpace;

/// <summary>
/// The chart's legend as a strip of named swatches (M-01), shared by memory and indexed views: every category shows at
/// once beside the color choice, and the strip scrolls sideways when it is wider than the chart.
/// </summary>
public sealed class AnalysisColorLegend : Border
{
    private AnalysisColorDimension _dimension;
    private DateTimeOffset _observed;
    private bool _initialized;
    public AnalysisColorLegend()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Center;
        AttachedToVisualTree += (_, _) => { ThemeManager.ThemeChanged += Rebuild; Rebuild(); };
        DetachedFromVisualTree += (_, _) => ThemeManager.ThemeChanged -= Rebuild;
    }
    /// <summary>Review round 2, L7: how modification ages are counted, in the color choice's help as well as its tooltip.</summary>
    internal const string AgeNote = "Modification age counts from the capture time shown beside this choice, in days of 24 hours, by each entry's own timestamp: a folder's contents can have different ages.";
    public static ComboBox CreateSelector()
    {
        var selector = new ComboBox { ItemsSource = new[] { "Color: file type", "Color: depth", "Color: modification age" }, SelectedIndex = 0, MinWidth = 190 };
        AutomationProperties.SetName(selector, "Chart color dimension");
        AutomationProperties.SetHelpText(selector, "Color changes the legend and tile appearance only. " + AgeNote);
        ToolTip.SetTip(selector, new RichTip("Chart colors", detail: "Color changes the legend and tile appearance only. Area, totals, focus and marks keep their recorded meaning. " + AgeNote + " Timestamp uncertainty is included. Growth colors require a comparison view."));
        return selector;
    }
    /// <summary>The legend's title: the color dimension and, for ages, the capture time they count from.</summary>
    public string Title { get; private set; } = "";
    public void SetView(AnalysisColorDimension dimension, DateTimeOffset observed)
    {
        if (_initialized && _dimension == dimension && _observed == observed) return;
        _dimension = dimension; _observed = observed; _initialized = true; Rebuild();
    }
    private void Rebuild()
    {
        if (!_initialized) return;
        var p = ThemeManager.Current; Color panel = AnalysisChartPalette.Panel(p);
        Title = "Colors: " + AnalysisChartColors.Title(_dimension) + (_dimension == AnalysisColorDimension.ModifiedAge ?
            " · captured " + _observed.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) : "");
        string? note = _dimension == AnalysisColorDimension.ModifiedAge ? "Entry timestamps; folder contents can have different ages. Day = 24 hours." : null;
        Background = new SolidColorBrush(panel); CornerRadius = new CornerRadius(4); Padding = new Thickness(6, 2);
        AutomationProperties.SetName(this, Title);
        ToolTip.SetTip(this, new RichTip(Title, detail: note ?? "Each swatch names the category its color marks."));
        var entries = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(2) };
        // Review round 2, L7: ages count from the capture time, so it shows beside the color choice, not only in a tooltip;
        // an old recorded inventory's ages are then not read as ages from today.
        if (_dimension == AnalysisColorDimension.ModifiedAge)
        {
            var captured = new TextBlock { Text = "Ages from " + _observed.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
                VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(AnalysisChartPalette.On(panel, Color.Parse(p.Text))) };
            AutomationProperties.SetName(captured, "Ages counted from the capture time, " + _observed.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture));
            entries.Children.Add(captured);
        }
        foreach (var category in AnalysisChartColors.Legend(_dimension))
        {
            // H-02: each swatch is a 20 px rounded chip in the category's fill that carries its name.
            var paint = AnalysisChartPalette.For(category.Key, p);
            var entry = new Border
            {
                MinHeight = 20, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 1), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(paint.Fill), BorderBrush = new SolidColorBrush(paint.Border), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = category.Label, Foreground = new SolidColorBrush(paint.Text), VerticalAlignment = VerticalAlignment.Center }
            };
            AutomationProperties.SetName(entry, category.Label); entries.Children.Add(entry);
        }
        Child = new ScrollViewer { Content = entries, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}
