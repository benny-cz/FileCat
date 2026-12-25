using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Compare;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Views;

/// <summary>Edits ordered, inert row-presentation rules inside the Appearance Settings draft.</summary>
internal sealed class PanelRulesEditor
{
    private readonly AppearanceCustomization _draft;
    private readonly Action _changed;
    private readonly StackPanel _rows = new() { Spacing = 5 };
    private readonly List<RuleRow> _editors = [];
    private readonly TextBlock _problem = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _sampleName = new() { Text = SettingsMsg.SampleRuleName(".zip"), MaxLength = 256, MinWidth = 180 };
    private readonly ComboBox _sampleKind = new()
    {
        ItemsSource = new[] { SettingsMsg.RuleKindFile, SettingsMsg.RuleKindFolder }, SelectedIndex = 0, MinWidth = 115,
    };
    private readonly TokenBox _sampleAttribute = new(SettingsTokens.RuleAttributes) { SelectedIndex = 0, MinWidth = 135 };
    private readonly ComboBox _sampleNameRule = new()
    {
        ItemsSource = new[] { SettingsMsg.ExactNames, SettingsMsg.CaseFoldedNames }, SelectedIndex = 0, MinWidth = 170,
    };
    private readonly TextBlock _sampleResult = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _sampleSwatch = new() { Padding = new Thickness(5), BorderThickness = new Thickness(1) };

    internal PanelRulesEditor(AppearanceCustomization draft, Action changed)
    {
        _draft = draft;
        _changed = changed;
        AutomationProperties.SetName(_sampleName, SettingsMsg.RuleSampleNameBox);
        AutomationProperties.SetName(_sampleKind, SettingsMsg.RuleSampleKindBox);
        AutomationProperties.SetName(_sampleAttribute, SettingsMsg.RuleSampleAttributeBox);
        AutomationProperties.SetName(_sampleNameRule, SettingsMsg.RuleSampleComparisonBox);
        var add = new Button { Content = SettingsMsg.AddRule };
        add.Click += (_, _) =>
        {
            if (_draft.HighlightRules.Count >= AppearanceCustomizationPolicy.MaxRules)
            { ShowProblem(SettingsMsg.RuleLimitReached(AppearanceCustomizationPolicy.MaxRules)); return; }
            var rule = NewRule(SettingsMsg.NewRuleName);
            rule.Enabled = false;
            _draft.HighlightRules.Add(rule);
            _editors.Add(CreateRow(rule));
            ReorderViews();
            NotifyChanged();
        };
        var reset = new Button { Content = SettingsMsg.ResetRules };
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
        _sampleSwatch.Child = new TextBlock();
        View = new StackPanel { Spacing = 6,
            Children =
            {
                new TextBlock { Text = SettingsMsg.PanelRules, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = SettingsMsg.PanelRulesNote, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap },
                actions, _problem, _rows,
                new TextBlock { Text = SettingsMsg.TryRules, FontWeight = FontWeight.SemiBold },
                sampleChoices, _sampleResult, _sampleSwatch,
                new TextBlock { Text = SettingsMsg.TryRulesNote, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap },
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
            var problem = AppearanceCustomizationPolicy.ValidRule(row.Rule).Problem;
            if (problem.IsEmpty)
                row.Problem.IsVisible = false;
            else { row.Problem.Text = problem; row.Problem.IsVisible = true; }
        }
    }

    internal bool TryGet(out LocalizedText problem, out Control field)
    {
        foreach (var row in _editors)
        {
            (var part, problem) = AppearanceCustomizationPolicy.ValidRule(row.Rule);
            if (problem.IsEmpty) continue;
            row.Problem.Text = problem;
            row.Problem.IsVisible = true;
            row.Expander.IsExpanded = true;
            field = row.FieldFor(part);
            return false;
        }
        problem = LocalizedText.Empty;
        field = _sampleName;
        return true;
    }

    internal void RefreshSample()
    {
        if (_editors.Any(row => AppearanceCustomizationPolicy.ValidRule(row.Rule).Problem.IsEmpty is false))
        { _sampleResult.Text = SettingsMsg.FixRuleFirst; _sampleSwatch.IsVisible = false; return; }
        var name = _sampleName.Text ?? string.Empty;
        if (name.Length > 1024) name = name[..1024];
        var kind = _sampleKind.SelectedIndex == 1 ? EntryKind.Directory : EntryKind.File;
        var flags = _sampleAttribute.Token switch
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
        _sampleResult.Text = matched is { } hit ? SettingsMsg.FirstRuleMatch(hit.Index + 1, hit.Rule.Name) : SettingsMsg.NoRuleMatches;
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
            row.Expander.Header = Header(i, row.Rule);
            var problem = AppearanceCustomizationPolicy.ValidRule(row.Rule).Problem;
            if (problem.IsEmpty) { row.Problem.IsVisible = false; continue; }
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
            row.Expander.Header = Header(i, row.Rule);
            row.Up.IsEnabled = i > 0;
            row.Down.IsEnabled = i + 1 < _editors.Count;
            _rows.Children.Add(row.Expander);
        }
    }

    private static string Header(int index, PanelHighlightRule rule) => rule.Enabled
        ? SettingsMsg.RuleHeader(index + 1, rule.Name) : SettingsMsg.DisabledRuleHeader(index + 1, rule.Name);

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
        { ShowProblem(SettingsMsg.RuleLimitReached(AppearanceCustomizationPolicy.MaxRules)); return; }
        int i = _editors.IndexOf(row) + 1;
        string mark = " " + SettingsMsg.CopyMark;
        var copy = new PanelHighlightRule
        {
            Id = "rule-" + Guid.NewGuid().ToString("N"),
            Name = row.Rule.Name[..Math.Clamp(AppearanceCustomizationPolicy.MaxRuleName - mark.Length, 0, row.Rule.Name.Length)] + mark,
            Enabled = row.Rule.Enabled,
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

    private void ShowProblem([DisplayText] string text) { _problem.Text = text; _problem.IsVisible = true; }
    private void HideProblem() { _problem.Text = string.Empty; _problem.IsVisible = false; }

    private sealed class RuleRow
    {
        internal readonly PanelHighlightRule Rule;
        internal readonly Expander Expander = new();
        internal readonly TextBox Name = new() { MaxLength = AppearanceCustomizationPolicy.MaxRuleName, MinWidth = 180 };
        internal readonly TextBox Glob = new() { MaxLength = 128, MinWidth = 180 };
        internal readonly TextBox Extension = new() { MaxLength = 24, MinWidth = 110 };
        internal readonly TextBox NameColor = new() { MaxLength = 9, Width = 110 };
        internal readonly TextBox IconColor = new() { MaxLength = 9, Width = 110 };
        internal readonly TextBox BackgroundColor = new() { MaxLength = 9, Width = 110 };
        internal readonly TokenBox Kind = new(SettingsTokens.RuleKinds) { MinWidth = 110 };
        internal readonly TokenBox Attribute = new(SettingsTokens.RuleAttributes) { MinWidth = 135 };
        internal readonly CheckBox Enabled = new() { Content = SettingsMsg.RuleEnabled };
        internal readonly Button Up = new() { Content = SettingsMsg.MoveRuleUp };
        internal readonly Button Down = new() { Content = SettingsMsg.MoveRuleDown };
        internal readonly TextBlock Problem = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        internal RuleRow(PanelHighlightRule rule, Action changed)
        {
            Rule = rule;
            Name.Text = rule.Name; Glob.Text = rule.Glob; Extension.Text = rule.Extension;
            NameColor.Text = rule.NameColor; IconColor.Text = rule.IconColor ?? "";
            BackgroundColor.Text = rule.BackgroundColor ?? "";
            Kind.Token = rule.Kind; Attribute.Token = rule.Attribute; Enabled.IsChecked = rule.Enabled;
            AutomationProperties.SetName(Name, SettingsMsg.RuleNameBox(rule.Name));
            AutomationProperties.SetName(Glob, SettingsMsg.RuleGlobBox(rule.Name));
            AutomationProperties.SetName(Extension, SettingsMsg.RuleExtensionBox(rule.Name));
            AutomationProperties.SetName(NameColor, SettingsMsg.RuleNameColorBox(rule.Name));
            AutomationProperties.SetName(IconColor, SettingsMsg.RuleIconColorBox(rule.Name));
            AutomationProperties.SetName(BackgroundColor, SettingsMsg.RuleRowColorBox(rule.Name));
            AutomationProperties.SetName(Kind, SettingsMsg.RuleKindBox(rule.Name));
            AutomationProperties.SetName(Attribute, SettingsMsg.RuleAttributeBox(rule.Name));
            var duplicate = new Button { Content = SettingsMsg.DuplicateItem };
            var delete = new Button { Content = SettingsMsg.DeleteRule };
            Up.Click += (_, _) => Owner?.Move(this, -1);
            Down.Click += (_, _) => Owner?.Move(this, 1);
            duplicate.Click += (_, _) => Owner?.Duplicate(this);
            delete.Click += (_, _) => Owner?.Delete(this);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5,
                Children = { Enabled, Up, Down, duplicate, delete } };
            var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5,
                Children = { Field(SettingsMsg.NameColorField, NameColor), Field(SettingsMsg.IconColorField, IconColor),
                    Field(SettingsMsg.RowColorField, BackgroundColor) } };
            Expander.Content = new StackPanel { Spacing = 5, Margin = new Thickness(5),
                Children = { actions, Field(SettingsMsg.NameField, Name), Field(SettingsMsg.RuleKindField, Kind), Field(SettingsMsg.RuleGlobField, Glob),
                    Field(SettingsMsg.RuleExtensionField, Extension), Field(SettingsMsg.RuleAttributeField, Attribute), colors, Problem } };
            Name.TextChanged += (_, _) => { rule.Name = Name.Text ?? ""; changed(); };
            Glob.TextChanged += (_, _) => { rule.Glob = Glob.Text ?? ""; changed(); };
            Extension.TextChanged += (_, _) => { rule.Extension = Extension.Text ?? ""; changed(); };
            NameColor.TextChanged += (_, _) => { rule.NameColor = NameColor.Text ?? ""; changed(); };
            IconColor.TextChanged += (_, _) => { rule.IconColor = string.IsNullOrEmpty(IconColor.Text) ? null : IconColor.Text; changed(); };
            BackgroundColor.TextChanged += (_, _) => { rule.BackgroundColor = string.IsNullOrEmpty(BackgroundColor.Text) ? null : BackgroundColor.Text; changed(); };
            Kind.SelectionChanged += (_, _) => { rule.Kind = Kind.Token ?? "Any"; changed(); };
            Attribute.SelectionChanged += (_, _) => { rule.Attribute = Attribute.Token ?? "None"; changed(); };
            Enabled.IsCheckedChanged += (_, _) => { rule.Enabled = Enabled.IsChecked == true; changed(); };
        }

        internal PanelRulesEditor? Owner { get; set; }

        internal Control FieldFor(PanelRuleField field) => field switch
        {
            PanelRuleField.Glob => Glob,
            PanelRuleField.Extension => Extension,
            PanelRuleField.Attribute => Attribute,
            PanelRuleField.Kind => Kind,
            PanelRuleField.Background => BackgroundColor,
            PanelRuleField.IconColor => IconColor,
            PanelRuleField.NameColor => NameColor,
            _ => Name,
        };

        private static StackPanel Field([DisplayText] string label, Control control) => new()
        { Spacing = 2, Children = { new TextBlock { Text = label, Classes = { "muted" } }, control } };
    }
}
