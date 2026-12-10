using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static TextBlock ReadingLabel(string role = "Text", FontWeight weight = FontWeight.Normal) => new()
    {
        TextWrapping = TextWrapping.Wrap,
        LineSpacing = 2,
        FontWeight = weight,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("FcAnalysis" + role)
    };

    private static Border ReadingSurface(Control content, Thickness padding, Thickness border, string line = "Divider") => new()
    {
        Child = content,
        Padding = padding,
        BorderThickness = border,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("FcAnalysisSurface"),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("FcAnalysis" + line)
    };

    private static bool HasCoverageWarning(NamespaceCoverage coverage, AnalysisFreshness freshness) =>
        coverage != NamespaceCoverage.CompleteUnderPolicy || freshness != AnalysisFreshness.Observed;

    private sealed class ReadingStatus : Border
    {
        internal ReadingStatus(TextBlock label)
        {
            Child = label;
            HorizontalAlignment = HorizontalAlignment.Left;
            SetWarning(false);
        }

        internal void SetWarning(bool warning)
        {
            if (_warning == warning) return;
            _warning = warning;
            var label = (TextBlock)Child!;
            string ink = warning ? "FcAnalysisWarningText" : "FcAnalysisSecondary";
            _foreground?.Dispose();
            _background?.Dispose();
            _border?.Dispose();
            _foreground = label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(ink));
            label.FontWeight = warning ? FontWeight.SemiBold : FontWeight.Normal;
            _background = Bind(BackgroundProperty, new DynamicResourceExtension(warning ? "FcAnalysisWarningSurface" : "FcAnalysisSurface"));
            _border = Bind(BorderBrushProperty, new DynamicResourceExtension(ink));
            BorderThickness = new Thickness(warning ? 2 : 0, 0, 0, 0);
            Padding = warning ? new Thickness(5, 0, 4, 0) : default;
        }

        private bool? _warning;
        private IDisposable? _foreground, _background, _border;
    }

    private static TextBlock MeasureLabel()
    {
        var label = ReadingLabel("Text", FontWeight.Bold);
        label.Bind(TextBlock.FontSizeProperty, ReadingFont(4));
        return label;
    }

    private static TextBlock SectionLabel(string text)
    {
        var label = ReadingLabel("Accent", FontWeight.SemiBold);
        label.Text = text;
        label.Bind(TextBlock.FontSizeProperty, ReadingFont(2));
        return label;
    }

    private static string KeepMeasurementUnits(string text) =>
        Regex.Replace(text, @"(?<=\d) (?=(?:[KMGTPEZY]i)?B\b)", "\u00a0", RegexOptions.CultureInvariant);

    private static void ShowReadingLabel(TextBlock label, string text)
    {
        label.Text = text;
        label.IsVisible = text.Length != 0;
    }

    private sealed class SelectionReading : StackPanel
    {
        private readonly TextBlock _name = ReadingLabel("Accent", FontWeight.SemiBold);
        private readonly TextBlock _amount = MeasureLabel(), _coverage = ReadingLabel(), _details = ReadingLabel(), _notes = ReadingLabel("Secondary");
        private readonly ReadingStatus _warning;
        private AnalysisTreeItem? _item;
        private AnalysisMetric _metric;
        private string _plainNotes = "";
        private string _displayName = "";

        internal SelectionReading()
        {
            Spacing = 5;
            _warning = new(_coverage);
            _warning.SetWarning(true);
            Children.Add(_name);
            // I-11 (plan §2.2): an outcome such as "Folder contents were not read" comes above the amount it qualifies, in
            // every inspector, as the copied text has it.
            Children.Add(_warning);
            Children.Add(_amount);
            Children.Add(_details);
            Children.Add(_notes);
            Show(null, default, "Choose an entry in either chart or the table.");
        }

        internal string PlainText => _item is null ? _plainNotes :
            _displayName + (_item.IncludedByPolicy
                ? "\n\n" + DiskSpaceViewModel.InspectorMeasurements(_item, _metric) + "\n\n" : "\n") + _plainNotes;

        internal void Show(AnalysisTreeItem? item, AnalysisMetric metric, string notes, string? displayName = null)
        {
            _item = item;
            _metric = metric;
            _plainNotes = notes;
            _displayName = displayName ?? (item is null ? "" : AnalysisNames.Display(item.Name));
            var (coverage, amount, details) = item is { IncludedByPolicy: true }
                ? DiskSpaceViewModel.InspectorReading(item, metric) : ("", "", "");
            ShowReadingLabel(_name, _displayName);
            ShowReadingLabel(_amount, KeepMeasurementUnits(amount));
            ShowReadingLabel(_coverage, coverage);
            _warning.IsVisible = coverage.Length != 0;
            ShowReadingLabel(_details, KeepMeasurementUnits(details));
            ShowReadingLabel(_notes, notes);
        }

        internal SelectionReading Copy()
        {
            var reading = new SelectionReading();
            reading.Show(_item, _metric, _plainNotes, _displayName);
            return reading;
        }
    }

    /// <summary>The "Analysis actions ▾" menu of the approved plan (M-01).</summary>
    private sealed class AnalysisActions() : AnalysisCommandMenu("Analysis actions",
        "Saved analyses, comparisons, imports, exports, history, candidate recipes and resource limits.");

    /// <summary>
    /// A labeled menu button (M-01). Its items mirror the buttons and check boxes kept in <see cref="Commands"/>, a panel
    /// that is never shown: every command keeps its own wiring, enabled state and help, and the menu is rebuilt each
    /// time it opens. Choosing an item, or closing the menu, gives the keyboard back to the button.
    /// </summary>
    internal class AnalysisCommandMenu : Button
    {
        protected override Type StyleKeyOverride => typeof(Button);
        private readonly MenuFlyout _menu = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
        public WrapPanel Commands { get; } = new();
        internal string Label { get; }

        public AnalysisCommandMenu(string label, string help)
        {
            Label = label;
            Content = label + " ▾";
            AutomationProperties.SetName(this, label);
            AutomationProperties.SetHelpText(this, help);
            ToolTip.SetTip(this, new RichTip(label, detail: help));
            Flyout = _menu;
            _menu.Opening += (_, _) => Rebuild();
            // A menu closed by Esc, by its own items or by the program gives the keyboard back here; one dismissed by a
            // press elsewhere leaves it where that press put it.
            _menu.Opened += (_, _) =>
            {
                _pointerDismissed = false; _watched = TopLevel.GetTopLevel(this);
                _watched?.AddHandler(PointerPressedEvent, NotePointerPress, RoutingStrategies.Tunnel, handledEventsToo: true);
            };
            _menu.Closed += (_, _) =>
            {
                _watched?.RemoveHandler(PointerPressedEvent, NotePointerPress); _watched = null;
                if (_pointerDismissed) return;
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible && IsEffectivelyEnabled) Focus(NavigationMethod.Tab); }, DispatcherPriority.Input);
            };
        }

        private TopLevel? _watched;
        private bool _pointerDismissed;
        private void NotePointerPress(object? sender, PointerPressedEventArgs e) => _pointerDismissed = true;

        public void Collapse() => _menu.Hide();
        internal bool IsMenuOpen => _menu.IsOpen;

        /// <summary>The shown command with this caption, or null when the menu does not offer it now.</summary>
        internal Control? MenuCommand(string caption) => Commands.Children.Select(Inner)
            .FirstOrDefault(command => command is { IsVisible: true } && Caption(command) == caption);

        /// <summary>The captions the menu shows now, in order.</summary>
        internal IReadOnlyList<string> Captions => Commands.Children.Where(child => child.IsVisible).Select(Inner)
            .Where(command => command is { IsVisible: true }).Select(command => Caption(command!)).ToArray();

        private static Control? Inner(Control child) => child is Border { Child: Control inner } ? inner : child;
        private static string Caption(Control command) => (command as ContentControl)?.Content as string ?? AutomationProperties.GetName(command) ?? "";

        private void Rebuild() => _menu.ItemsSource = Commands.Children.Select(child => Mirror(child, () => { _menu.Hide(); Focus(NavigationMethod.Tab); }))
            .OfType<MenuItem>().ToList();

        /// <summary>
        /// A menu item that runs a shown command exactly as its button or check box would (M-01, M-12), with the same
        /// caption, enabled state and help; null for a hidden command. <paramref name="chosen"/> runs first (closing the
        /// menu and placing the keyboard), the command once the menu has gone, so a dialog it opens returns the
        /// keyboard there.
        /// </summary>
        internal static MenuItem? Mirror(Control child, Action chosen)
        {
            if (!child.IsVisible || Inner(child) is not { IsVisible: true } command) return null;
            var item = new MenuItem { Header = Caption(command), IsEnabled = command.IsEffectivelyEnabled };
            if (AutomationProperties.GetHelpText(command) is { Length: > 0 } help)
            { ToolTip.SetTip(item, help); ToolTip.SetShowOnDisabled(item, true); }
            if (command is CheckBox box)
            {
                item.ToggleType = MenuItemToggleType.CheckBox; item.IsChecked = box.IsChecked == true;
                item.Click += (_, _) => { chosen(); box.IsChecked = box.IsChecked != true; };
            }
            else if (command is Button button)
                item.Click += (_, _) =>
                {
                    chosen();
                    Dispatcher.UIThread.Post(() => { if (button.IsEffectivelyEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); });
                };
            else return null;
            return item;
        }
    }

    /// <summary>
    /// The Coverage details link. Below its summary it may list what the scan could not read (M-05); an item's action
    /// ends the dialog with the work to do, which runs once the dialog has closed.
    /// </summary>
    private Button CoverageDetails(Func<string?> details, Func<DialogCloser, Control?>? unread = null,
        Func<DialogCloser, Task<Control?>>? unreadAsync = null) => ActionButton("Coverage details", async () =>
    {
        if (_dialogs.IsOpen) return;
        var closer = new DialogCloser();
        // The private-index view reads its unread items from the recorded issues when the details open.
        string? text = details(); var items = unread?.Invoke(closer) ?? (unreadAsync is null ? null : await unreadAsync(closer));
        if (_dialogs.IsOpen) return;
        if (text is not { Length: > 0 } && items is null) return;
        var summary = new TextBlock { Text = text ?? "", TextWrapping = TextWrapping.Wrap };
        Control content = items is null ? summary : new StackPanel { Spacing = 14, Children = { summary, items } };
        // L-05: an information dialog closes with the standard "Close".
        if (await _dialogs.ShowCustomAsync("Coverage details", content,
            [new("Close", true, IsDefault: true, IsCancel: true)], closer: closer) is Func<Task> next)
            await next();
    }, "Read measurement coverage, scan boundaries, issues and storage information.");

    private static string CoverageHeadline(NamespaceCoverage coverage, AnalysisFreshness freshness, bool compact = false)
    {
        string coverageLabel = coverage switch
        {
            NamespaceCoverage.CompleteUnderPolicy => compact ? "Complete under policy" : "Complete under the scan policy",
            NamespaceCoverage.Partial => compact ? "Partial results" : "Partial results · some contents were not observed",
            _ => "Coverage is unknown"
        };
        string? freshnessLabel = freshness switch
        {
            AnalysisFreshness.SourceUnavailable => compact ? "Source unavailable" : "Source unavailable · showing recorded observations",
            AnalysisFreshness.IdentityMismatch => compact ? "Source changed" : "Source changed · showing recorded observations",
            AnalysisFreshness.PossiblyStale => "Results may be stale",
            _ => null
        };
        return freshnessLabel is null ? coverageLabel : coverage == NamespaceCoverage.CompleteUnderPolicy ? freshnessLabel : freshnessLabel + " · " + coverageLabel;
    }

    private static string ResultScopeName(AnalysisTree tree, string scope) => scope == AnalysisTree.RootKey &&
        tree.Snapshot.Roots.Length == 1 && tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy
            ? tree.Snapshot.Roots[0].Label : tree.NameOf(scope);

}
