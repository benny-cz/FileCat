using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.Compare;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Views;

/// <summary>Edits ordered, inert row-presentation rules inside the Appearance Settings draft.</summary>
internal sealed class PanelRulesEditor
{
    private static readonly string[] Kinds = ["Any", "File", "Folder"];
    private static readonly string[] Attributes = ["None", "Compressed", "Encrypted", "Hidden", "System", "Link"];
    private readonly AppearanceCustomization _draft;
    private readonly Action _changed;
    private readonly StackPanel _rows = new() { Spacing = 5 };
    private readonly List<RuleRow> _editors = [];
    private readonly TextBlock _problem = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _sampleName = new() { Text = "backup.zip", MaxLength = 256, MinWidth = 180 };
    private readonly ComboBox _sampleKind = new() { ItemsSource = new[] { "File", "Folder" }, SelectedIndex = 0, MinWidth = 115 };
    private readonly ComboBox _sampleAttribute = new() { ItemsSource = Attributes, SelectedIndex = 0, MinWidth = 135 };
    private readonly ComboBox _sampleNameRule = new() { ItemsSource = new[] { "Exact names", "Case-folded names" }, SelectedIndex = 0, MinWidth = 170 };
    private readonly TextBlock _sampleResult = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _sampleSwatch = new() { Padding = new Thickness(5), BorderThickness = new Thickness(1) };

    internal PanelRulesEditor(AppearanceCustomization draft, Action changed)
    {
        _draft = draft;
        _changed = changed;
        AutomationProperties.SetName(_sampleName, "Highlight rule example filename");
        AutomationProperties.SetName(_sampleKind, "Highlight rule example kind");
        AutomationProperties.SetName(_sampleAttribute, "Highlight rule example attribute");
        AutomationProperties.SetName(_sampleNameRule, "Highlight rule example name comparison");
        var add = new Button { Content = "Add rule" };
        add.Click += (_, _) =>
        {
            if (_draft.HighlightRules.Count >= AppearanceCustomizationPolicy.MaxRules)
            { ShowProblem("The 64-rule limit is reached."); return; }
            var rule = NewRule("New rule");
            rule.Enabled = false;
            _draft.HighlightRules.Add(rule);
            _editors.Add(CreateRow(rule));
            ReorderViews();
            NotifyChanged();
        };
        var reset = new Button { Content = "Reset rules" };
        reset.Click += (_, _) =>
        {
            _draft.HighlightRules.Clear();
            _editors.Clear();
            ReorderViews();
            NotifyChanged();
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { add, reset } };
        var sampleChoices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { _sampleName, _sampleKind, _sampleAttribute, _sampleNameRule } };
        _sampleSwatch.Child = new TextBlock { Text = "▣  backup.zip" };
        View = new StackPanel { Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Panel highlight rules", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "First enabled match wins. Rules change only file-list appearance; focus, marks and warnings keep their cues.",
                    Classes = { "muted" }, TextWrapping = TextWrapping.Wrap },
                actions, _problem, _rows,
                new TextBlock { Text = "Try a filename and known attribute", FontWeight = FontWeight.SemiBold },
                sampleChoices, _sampleResult, _sampleSwatch,
                new TextBlock { Text = "The sample's comparison choice stands in for a folder. An unknown folder rule leaves filename patterns unmatched.",
                    Classes = { "muted" }, TextWrapping = TextWrapping.Wrap },
            } };
        foreach (var rule in _draft.HighlightRules) _editors.Add(CreateRow(rule));
        ReorderViews();
        _sampleName.TextChanged += (_, _) => RefreshSample();
        _sampleKind.SelectionChanged += (_, _) => RefreshSample();
        _sampleAttribute.SelectionChanged += (_, _) => RefreshSample();
        _sampleNameRule.SelectionChanged += (_, _) => RefreshSample();
        RefreshSample();
    }

    internal Control View { get; }

    internal Control ShowContrastProblem(AppearanceContrastReview.Issue issue)
    {
        var row = _editors.First(editor => editor.Rule.Id == issue.RuleId);
        row.Problem.Text = issue.Message;
        row.Problem.IsVisible = true;
        row.Expander.IsExpanded = true;
        return issue.Token == "IconColor" ? row.IconColor : row.NameColor;
    }

    internal void ClearContrastProblems()
    {
        foreach (var row in _editors)
        {
            if (AppearanceCustomizationPolicy.ValidRule(row.Rule, out string problem))
                row.Problem.IsVisible = false;
            else { row.Problem.Text = problem; row.Problem.IsVisible = true; }
        }
    }

    internal bool TryGet(out string problem, out Control field)
    {
        foreach (var row in _editors)
        {
            if (AppearanceCustomizationPolicy.ValidRule(row.Rule, out problem)) continue;
            row.Problem.Text = problem;
            row.Problem.IsVisible = true;
            row.Expander.IsExpanded = true;
            field = row.FieldFor(problem);
            return false;
        }
        problem = string.Empty;
        field = _sampleName;
        return true;
    }

    internal void RefreshSample()
    {
        if (_editors.Any(row => !AppearanceCustomizationPolicy.ValidRule(row.Rule, out _)))
        { _sampleResult.Text = "Fix the rule shown above to preview matches."; _sampleSwatch.IsVisible = false; return; }
        var name = _sampleName.Text ?? string.Empty;
        if (name.Length > 1024) name = name[..1024];
        var kind = _sampleKind.SelectedIndex == 1 ? EntryKind.Directory : EntryKind.File;
        var flags = (_sampleAttribute.SelectedItem as string) switch
        {
            "Compressed" => EntryFlags.Compressed,
            "Encrypted" => EntryFlags.Encrypted,
            "Hidden" => EntryFlags.Hidden,
            "System" => EntryFlags.System,
            "Link" => EntryFlags.Link,
            _ => EntryFlags.None,
        };
        var item = new EntryData(name, kind) { Flags = flags };
        var key = _sampleNameRule.SelectedIndex == 1 ? NameKey.Wide : NameKey.Exact;
        var matched = new PanelHighlightMatcher(_draft.HighlightRules, key).FirstMatchWithIndex(item);
        _sampleResult.Text = matched is { } hit
            ? $"First match: {hit.Index + 1}. {hit.Rule.Name}"
            : "No rule matches this example; the theme's built-in row colors apply.";
        var palette = ThemeManager.Current;
        string fill = matched?.Rule.BackgroundColor ?? palette.Panel;
        string ink = matched?.Rule.NameColor ?? palette.Text;
        _sampleSwatch.Background = new SolidColorBrush(Color.Parse(fill));
        _sampleSwatch.BorderBrush = new SolidColorBrush(Color.Parse(palette.Border));
        if (_sampleSwatch.Child is TextBlock sample)
        {
            sample.Text = "▣  " + name;
            sample.Foreground = new SolidColorBrush(Color.Parse(ink));
        }
        _sampleSwatch.IsVisible = true;
    }

    private void NotifyChanged()
    {
        HideProblem();
        for (int i = 0; i < _editors.Count; i++)
        {
            var row = _editors[i];
            row.Expander.Header = $"{i + 1}. {row.Rule.Name}" + (row.Rule.Enabled ? "" : " (disabled)");
            if (AppearanceCustomizationPolicy.ValidRule(row.Rule, out string problem))
            { row.Problem.IsVisible = false; continue; }
            row.Problem.Text = problem;
            row.Problem.IsVisible = true;
        }
        _changed();
        RefreshSample();
    }

    private void ReorderViews()
    {
        _rows.Children.Clear();
        for (int i = 0; i < _editors.Count; i++)
        {
            RuleRow row = _editors[i];
            row.Expander.Header = $"{i + 1}. {row.Rule.Name}" + (row.Rule.Enabled ? "" : " (disabled)");
            row.Up.IsEnabled = i > 0;
            row.Down.IsEnabled = i + 1 < _editors.Count;
            _rows.Children.Add(row.Expander);
        }
    }

    private void Move(RuleRow row, int direction)
    {
        int i = _editors.IndexOf(row), next = i + direction;
        if (next < 0 || next >= _editors.Count) return;
        (_editors[i], _editors[next]) = (_editors[next], _editors[i]);
        (_draft.HighlightRules[i], _draft.HighlightRules[next]) = (_draft.HighlightRules[next], _draft.HighlightRules[i]);
        ReorderViews(); NotifyChanged();
    }

    private void Duplicate(RuleRow row)
    {
        if (_draft.HighlightRules.Count >= AppearanceCustomizationPolicy.MaxRules)
        { ShowProblem("The 64-rule limit is reached."); return; }
        int i = _editors.IndexOf(row) + 1;
        var copy = new PanelHighlightRule
        {
            Id = "rule-" + Guid.NewGuid().ToString("N"), Name = row.Rule.Name[..Math.Min(row.Rule.Name.Length, 59)] + " copy", Enabled = row.Rule.Enabled,
            Kind = row.Rule.Kind, Glob = row.Rule.Glob, Extension = row.Rule.Extension, Attribute = row.Rule.Attribute,
            NameColor = row.Rule.NameColor, IconColor = row.Rule.IconColor, BackgroundColor = row.Rule.BackgroundColor,
        };
        _draft.HighlightRules.Insert(i, copy);
        _editors.Insert(i, CreateRow(copy));
        ReorderViews(); NotifyChanged();
    }

    private void Delete(RuleRow row)
    {
        _draft.HighlightRules.Remove(row.Rule);
        _editors.Remove(row);
        ReorderViews(); NotifyChanged();
    }

    private PanelHighlightRule NewRule(string name) => new()
    {
        Id = "rule-" + Guid.NewGuid().ToString("N"), Name = name, NameColor = ThemeManager.Current.Text,
    };

    private RuleRow CreateRow(PanelHighlightRule rule)
    {
        var row = new RuleRow(rule, NotifyChanged) { Owner = this };
        return row;
    }

    private void ShowProblem(string text) { _problem.Text = text; _problem.IsVisible = true; }
    private void HideProblem() { _problem.Text = string.Empty; _problem.IsVisible = false; }

    private sealed class RuleRow
    {
        internal readonly PanelHighlightRule Rule;
        internal readonly Expander Expander = new();
        internal readonly TextBox Name = new() { MaxLength = 64, MinWidth = 180 };
        internal readonly TextBox Glob = new() { MaxLength = 128, MinWidth = 180 };
        internal readonly TextBox Extension = new() { MaxLength = 24, MinWidth = 110 };
        internal readonly TextBox NameColor = new() { MaxLength = 9, Width = 110 };
        internal readonly TextBox IconColor = new() { MaxLength = 9, Width = 110 };
        internal readonly TextBox BackgroundColor = new() { MaxLength = 9, Width = 110 };
        internal readonly ComboBox Kind = new() { ItemsSource = Kinds, MinWidth = 110 };
        internal readonly ComboBox Attribute = new() { ItemsSource = Attributes, MinWidth = 135 };
        internal readonly CheckBox Enabled = new() { Content = "Enabled" };
        internal readonly Button Up = new() { Content = "Move up" };
        internal readonly Button Down = new() { Content = "Move down" };
        internal readonly TextBlock Problem = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        internal RuleRow(PanelHighlightRule rule, Action changed)
        {
            Rule = rule;
            Name.Text = rule.Name; Glob.Text = rule.Glob; Extension.Text = rule.Extension;
            NameColor.Text = rule.NameColor; IconColor.Text = rule.IconColor ?? "";
            BackgroundColor.Text = rule.BackgroundColor ?? "";
            Kind.SelectedItem = rule.Kind; Attribute.SelectedItem = rule.Attribute; Enabled.IsChecked = rule.Enabled;
            foreach (var (field, label) in new[]
            {
                (Name, "Rule name"), (Glob, "Filename glob"), (Extension, "File extension"),
                (NameColor, "Name color"), (IconColor, "Icon color"), (BackgroundColor, "Ordinary row background"),
            }) AutomationProperties.SetName(field, label + " for " + rule.Name);
            AutomationProperties.SetName(Kind, "Item kind for " + rule.Name);
            AutomationProperties.SetName(Attribute, "Known attribute for " + rule.Name);
            var duplicate = new Button { Content = "Duplicate" };
            var delete = new Button { Content = "Delete rule" };
            Up.Click += (_, _) => Owner?.Move(this, -1);
            Down.Click += (_, _) => Owner?.Move(this, 1);
            duplicate.Click += (_, _) => Owner?.Duplicate(this);
            delete.Click += (_, _) => Owner?.Delete(this);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5,
                Children = { Enabled, Up, Down, duplicate, delete } };
            var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5,
                Children = { Field("Name", NameColor), Field("Icon (optional)", IconColor), Field("Row (optional)", BackgroundColor) } };
            Expander.Content = new StackPanel { Spacing = 5, Margin = new Thickness(5),
                Children = { actions, Field("Name", Name), Field("File or folder", Kind), Field("Filename glob (* and ?)", Glob),
                    Field("Extension", Extension), Field("Known attribute", Attribute), colors, Problem } };
            Name.TextChanged += (_, _) => { rule.Name = Name.Text ?? ""; changed(); };
            Glob.TextChanged += (_, _) => { rule.Glob = Glob.Text ?? ""; changed(); };
            Extension.TextChanged += (_, _) => { rule.Extension = Extension.Text ?? ""; changed(); };
            NameColor.TextChanged += (_, _) => { rule.NameColor = NameColor.Text ?? ""; changed(); };
            IconColor.TextChanged += (_, _) => { rule.IconColor = string.IsNullOrEmpty(IconColor.Text) ? null : IconColor.Text; changed(); };
            BackgroundColor.TextChanged += (_, _) => { rule.BackgroundColor = string.IsNullOrEmpty(BackgroundColor.Text) ? null : BackgroundColor.Text; changed(); };
            Kind.SelectionChanged += (_, _) => { rule.Kind = Kind.SelectedItem as string ?? "Any"; changed(); };
            Attribute.SelectionChanged += (_, _) => { rule.Attribute = Attribute.SelectedItem as string ?? "None"; changed(); };
            Enabled.IsCheckedChanged += (_, _) => { rule.Enabled = Enabled.IsChecked == true; changed(); };
        }

        internal PanelRulesEditor? Owner { get; set; }

        internal Control FieldFor(string problem) => problem switch
        {
            var p when p.Contains("glob", StringComparison.OrdinalIgnoreCase) => Glob,
            var p when p.Contains("extension", StringComparison.OrdinalIgnoreCase) => Extension,
            var p when p.Contains("attribute", StringComparison.OrdinalIgnoreCase) => Attribute,
            var p when p.Contains("kind", StringComparison.OrdinalIgnoreCase) => Kind,
            var p when p.Contains("icon color", StringComparison.OrdinalIgnoreCase) => IconColor,
            var p when p.Contains("background", StringComparison.OrdinalIgnoreCase) => BackgroundColor,
            var p when p.Contains("name color", StringComparison.OrdinalIgnoreCase) => NameColor,
            _ => Name,
        };

        private static StackPanel Field(string label, Control control) => new()
        { Spacing = 2, Children = { new TextBlock { Text = label, Classes = { "muted" } }, control } };
    }
}
