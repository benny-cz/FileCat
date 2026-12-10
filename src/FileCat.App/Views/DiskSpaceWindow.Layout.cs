using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private void ConfigureAnalysisLayout()
    {
        // Keep command strings available to automation and use the theme's existing control templates.
        Styles.Add(new Style(s => s.Is<Button>())
        {
            Setters =
            {
                new Setter(MinHeightProperty, 32d), new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                new Setter(ContentControl.ContentTemplateProperty, TextTemplate(nameof(ContentControl.Content), DialogLayout.WrappingText))
            }
        });
        Styles.Add(new Style(s => s.OfType<CheckBox>())
        {
            Setters =
            {
                new Setter(MinHeightProperty, 30d),
                new Setter(ContentControl.ContentTemplateProperty, TextTemplate(nameof(ContentControl.Content), DialogLayout.WrappingText))
            }
        });
        Styles.Add(new Style(s => s.OfType<TextBox>()) { Setters = { new Setter(MinHeightProperty, 32d) } });
        // H-01: the controls above the chart are compact (28 px), so the chart and table keep the window.
        foreach (var compact in new Func<Selector?, Selector>[] { s => s.Is<Button>(), s => s.OfType<ComboBox>(), s => s.OfType<TextBox>() })
            Styles.Add(new Style(s => compact(s.OfType<StackPanel>().Class("analysisHeader").Descendant()))
            { Setters = { new Setter(MinHeightProperty, 28d), new Setter(PaddingProperty, new Thickness(8, 2)) } });
        // Links in the summary line (M-01): text in the link color, no button chrome, still reachable with Tab.
        Styles.Add(new Style(s => s.OfType<Button>().Class("analysisLink"))
        {
            Setters =
            {
                new Setter(BackgroundProperty, Brushes.Transparent), new Setter(BorderThicknessProperty, new Thickness(0)),
                new Setter(PaddingProperty, new Thickness(2, 0)), new Setter(MinHeightProperty, 0d),
                new Setter(ForegroundProperty, new DynamicResourceExtension("FcTextLink")), new Setter(CursorProperty, new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand))
            }
        });
        Styles.Add(new Style(s => s.OfType<Button>().Class("analysisLink").Class("warning"))
        { Setters = { new Setter(ForegroundProperty, new DynamicResourceExtension("FcAnalysisWarningText")), new Setter(FontWeightProperty, FontWeight.SemiBold) } });
        Styles.Add(new Style(s => s.OfType<Button>().Class("analysisLink").Class(":pointerover").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.ForegroundProperty, new DynamicResourceExtension("FcText")) } });
        Styles.Add(new Style(s => s.OfType<ComboBox>())
        {
            Setters =
            {
                new Setter(MinHeightProperty, 32d),
                new Setter(ItemsControl.ItemTemplateProperty, WrappingChoice),
                new Setter(ComboBox.SelectionBoxItemTemplateProperty, WrappingChoice)
            }
        });
        Styles.Add(new Style(s => s.OfType<Expander>())
        {
            Setters = { new Setter(HeaderedContentControl.HeaderTemplateProperty,
                TextTemplate(nameof(HeaderedContentControl.Header), DialogLayout.WrappingListText)) }
        });
        Styles.Add(new Style(s => s.OfType<TextBlock>().Class("dialogTitle"))
        {
            Setters = { new Setter(TextBlock.FontSizeProperty, ReadingFont(3)) }
        });
        Styles.Add(new Style(s => s.OfType<Border>().Class("dialogFooter"))
        {
            Setters = { new Setter(Border.PaddingProperty, new Thickness(12, 8)) }
        });
    }

    private static Binding TextTemplate(string property, IDataTemplate template) => new(property)
    {
        RelativeSource = new RelativeSource(RelativeSourceMode.Self),
        Converter = new FuncValueConverter<object?, IDataTemplate?>(content => content is string ? template : null)
    };

    private static readonly IDataTemplate WrappingChoice = new FuncDataTemplate<object>(choice => choice is not Control, (choice, _) => new TextBlock
    {
        Text = choice?.ToString(),
        TextWrapping = TextWrapping.Wrap
    });

    private void KeepTabsInView(Control header, params Control[] stripCommands)
    {
        _tabs.Template = new FuncControlTemplate<TabControl>((tabs, names) =>
        {
            var items = new ItemsPresenter
            {
                Name = "PART_ItemsPresenter", Margin = new Thickness(0, 0, 0, 2),
                [!ItemsPresenter.ItemsPanelProperty] = new TemplateBinding(ItemsControl.ItemsPanelProperty)
            };
            names.Register(items.Name, items);
            // The strip's own commands ("+" and Hide) follow the tabs on their first row (H-01: no separate window row).
            var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(4, 1, 6, 0), VerticalAlignment = VerticalAlignment.Top };
            foreach (var command in stripCommands) { (command.Parent as Panel)?.Children.Remove(command); commands.Children.Add(command); }
            var row = new DockPanel { Margin = new Thickness(6, 2, 0, 0) };
            DockPanel.SetDock(commands, Dock.Right); row.Children.Add(commands); row.Children.Add(items);
            var strip = new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            AutomationProperties.SetName(strip, "Analysis session tabs");
            DockPanel.SetDock(strip, Dock.Top);

            // TabControl owns the content and selection through these template parts.
            var page = new Panel { ClipToBounds = true, Children = { Page("PART_SelectedContentHost2", false), Page("PART_SelectedContentHost", true) } };
            tabs.LayoutUpdated += (_, _) =>
            {
                double reserved = Math.Max(180, FontSize * 6.5);
                double limit = Math.Max(FontSize + 18, ClientSize.Height - header.Bounds.Height - reserved);
                if (!double.IsFinite(strip.MaxHeight) || Math.Abs(strip.MaxHeight - limit) > .5) strip.MaxHeight = limit;
            };
            tabs.SelectionChanged += (_, args) =>
            {
                if (ReferenceEquals(args.Source, tabs) && tabs.SelectedItem is TabItem tab)
                    Dispatcher.UIThread.Post(() => { if (ReferenceEquals(tabs.SelectedItem, tab)) tab.BringIntoView(); }, DispatcherPriority.Loaded);
            };
            return new Border
            {
                [!Border.BackgroundProperty] = new TemplateBinding(BackgroundProperty),
                Child = new DockPanel { Children = { strip, page } }
            };

            ContentPresenter Page(string name, bool visible)
            {
                var presenter = new ContentPresenter
                {
                    Name = name, IsVisible = visible,
                    [!MarginProperty] = new TemplateBinding(TabControl.PaddingProperty),
                    [!ContentPresenter.HorizontalContentAlignmentProperty] = new TemplateBinding(TabControl.HorizontalContentAlignmentProperty),
                    [!ContentPresenter.VerticalContentAlignmentProperty] = new TemplateBinding(TabControl.VerticalContentAlignmentProperty)
                };
                names.Register(name, presenter);
                return presenter;
            }
        });
    }

    private static Binding ReadingFont(double increase) => new(nameof(FontSize))
    {
        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(DiskSpaceWindow) },
        Converter = new FuncValueConverter<double, double>(size => size + increase)
    };

    private static ScrollViewer AnalysisControlsViewport(Control content, string name = "Analysis view controls")
    {
        var viewport = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(viewport, name);
        bool revealQueued = false;
        viewport.GotFocus += (_, _) =>
        {
            viewport.InvalidateMeasure();
            QueueReveal();
        };
        viewport.LostFocus += (_, _) => viewport.InvalidateMeasure();
        viewport.AddHandler(Control.RequestBringIntoViewEvent, (_, args) =>
        {
            if (args.Source is Visual source && TopLevel.GetTopLevel(viewport)?.FocusManager?.GetFocusedElement() is Visual focused &&
                (ReferenceEquals(source, focused) || focused.IsVisualAncestorOf(source))) QueueReveal();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        return viewport;

        void QueueReveal()
        {
            if (revealQueued || !viewport.IsKeyboardFocusWithin) return;
            revealQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (viewport.IsEffectivelyVisible && TopLevel.GetTopLevel(viewport)?.FocusManager?.GetFocusedElement() is Control control &&
                    control is not ScrollViewer && (control is not ItemsControl || control is ComboBox) &&
                    ReferenceEquals(control.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(), viewport))
                {
                    // A caret request may be handled by the editor's own scroller. Reveal the whole
                    // focused command or field here. Lists reveal their own focused rows.
                    DialogLayout.RevealVertically(viewport, control);
                    viewport.BringIntoView();
                }
                revealQueued = false;
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// L-02: the tallest height, up to <paramref name="limit"/>, that ends below a whole row of the viewport's controls,
    /// so no row is cut through the middle; at least the first row. Rows are the lines of a wrapping panel and the other
    /// stacked controls.
    /// </summary>
    internal static double WholeRows(ScrollViewer viewport, double limit)
    {
        if (viewport.Content is not Panel content || !double.IsFinite(limit)) return limit;
        var rows = new SortedDictionary<long, double>();
        foreach (var child in content.Children.Where(child => child.IsVisible))
        {
            IEnumerable<Control> cells = child is WrapPanel wrap ? wrap.Children.Where(cell => cell.IsVisible) : [child];
            foreach (var cell in cells)
            {
                if (cell.TranslatePoint(default, content) is not { } top || cell.Bounds.Height <= 0) continue;
                long key = (long)Math.Round(top.Y);
                rows[key] = Math.Max(rows.GetValueOrDefault(key), top.Y + cell.Bounds.Height);
            }
        }
        if (rows.Count == 0) return limit;
        // A row ends at its tallest control; rows that overlap the next row's top merge into it.
        double best = 0, first = double.NaN, end = 0;
        foreach (var (top, bottom) in rows)
        {
            end = Math.Max(end, bottom);
            if (double.IsNaN(first)) first = end;
            if (end <= limit + .5) best = end;
        }
        return best > 0 ? best : first;
    }

    private double ControlsViewportHeight(double height, double summaryHeight) =>
        Math.Max(Math.Max(52, FontSize * 2 + 12), height / 2 - summaryHeight - 4);

    private sealed class LocationEditorRow : Grid
    {
        private readonly TextBox _path;
        private readonly Button _remove;
        private bool? _stacked;

        internal LocationEditorRow(TextBox path, Button remove)
        {
            _path = path;
            _remove = remove;
            ColumnSpacing = 8;
            RowSpacing = 4;
            ColumnDefinitions = new("*,Auto");
            RowDefinitions = new("Auto,0");
            Children.Add(path);
            Children.Add(remove);
            remove.HorizontalAlignment = HorizontalAlignment.Right;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            bool stacked = availableSize.Width < 12 * _path.FontSize;
            if (_stacked != stacked)
            {
                _stacked = stacked;
                ColumnDefinitions[1].Width = stacked ? new GridLength(0) : GridLength.Auto;
                RowDefinitions[1].Height = stacked ? GridLength.Auto : new GridLength(0);
                ColumnSpacing = stacked ? 0 : 8;
                RowSpacing = stacked ? 4 : 0;
                SetColumn(_remove, stacked ? 0 : 1);
                SetRow(_remove, stacked ? 1 : 0);
            }
            return base.MeasureOverride(availableSize);
        }
    }

    private sealed class RankedColumns : Grid
    {
        private readonly bool _header;
        private bool? _wide;

        internal RankedColumns(bool header)
        {
            _header = header;
            // M-07: mark, name, measure, share of the level, file size, files, state.
            ColumnDefinitions = new("34,5*,3*,3*,3*,2*,3*");
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            bool wide = availableSize.Width >= WideWidth(GetValue(TextElement.FontSizeProperty));
            if (_wide != wide)
            {
                _wide = wide;
                for (int i = 4; i < ColumnDefinitions.Count; i++)
                    ColumnDefinitions[i].Width = wide ? new GridLength(i == 5 ? 2 : 3, GridUnitType.Star) : new GridLength(0);
                ColumnSpacing = wide ? 12 : 6;
                foreach (var child in Children) child.IsVisible = wide || GetColumn(child) < 4;
                if (_header) WideChanged?.Invoke();
            }
            return base.MeasureOverride(availableSize);
        }

        /// <summary>The width from which every column shows, at a text size (M-11 places the inspector by it).</summary>
        internal static double WideWidth(double fontSize) => Math.Max(750, 51 * fontSize);

        /// <summary>Whether every column shows (the header names the value column in full only then).</summary>
        internal bool Wide => _wide == true;
        internal event Action? WideChanged;
    }
}
