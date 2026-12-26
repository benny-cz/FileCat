using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Views;

/// <summary>One unsaved Settings draft for desktop palettes and fonts. The preview changes resources, not settings bytes.</summary>
internal sealed class AppearanceEditor
{
    private sealed record FontChoice([Technical] string Value, [DisplayText] string Label)
    {
        public override string ToString() => Label;
    }

    private readonly AppSettings _saved;
    private readonly AppearanceCustomization _draft;
    private readonly ComboBox _themes = new() { MinWidth = 240 };
    private readonly ComboBox _tokens = new() { MinWidth = 200 };
    private readonly TextBox _hex = new() { Width = 125, MaxLength = 9 };
    private readonly Border _swatch = new() { Width = 48, Height = 28, BorderThickness = new Thickness(1), Classes = { "appearanceColorSwatch" } };
    private readonly NumericUpDown _alpha = Channel(), _red = Channel(), _green = Channel(), _blue = Channel();
    private readonly TextBox _copyName = new() { MaxLength = 48, MinWidth = 200 };
    private readonly TextBlock _description = Note("");
    private readonly TextBlock _problem = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _sample = new() { Spacing = 3 };
    private readonly PanelRulesEditor _rulesEditor;
    private readonly ComboBox _interfaceFont = new() { MinWidth = 230 };
    private readonly ComboBox _listFont = new() { MinWidth = 230 };
    private readonly ComboBox _contentFont = new() { MinWidth = 230 };
    private readonly TextBlock _resolvedFonts = Note("");
    // l10n: technical (sample characters of several scripts, the same in every language)
    private readonly TextBlock _fontSample = new()
    {
        Text = "Aa 0O 1l iW Ω Ж 汉字 العربية",
        TextWrapping = TextWrapping.Wrap,
        FontSize = 17,
    };
    private readonly HashSet<string> _installedFonts;
    private readonly Button _resetColor = new() { Content = SettingsMsg.ResetColor };
    private readonly Button _resetTheme = new() { Content = SettingsMsg.ResetTheme };
    private readonly Button _renameCopy = new() { Content = SettingsMsg.RenameThemeCopy };
    private readonly Button _deleteCopy = new() { Content = SettingsMsg.DeleteThemeCopy };
    private bool _syncing;
    private string _selectedTheme;
    private (string Theme, string Interface, string List, string Content)? _fontSampleKey;

    internal AppearanceEditor(AppSettings saved)
    {
        _saved = saved;
        _draft = JsonSerializer.Deserialize(
            JsonSerializer.SerializeToUtf8Bytes(saved.Appearance, StateJsonContext.Default.AppearanceCustomization),
            StateJsonContext.Default.AppearanceCustomization)!;
        _selectedTheme = saved.Theme;
        _installedFonts = FontManager.Current.SystemFonts.Select(f => f.Name)
            .Where(name => AppearanceCustomizationPolicy.ValidFont(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        AutomationProperties.SetName(_themes, SettingsMsg.DesktopThemeBox);
        AutomationProperties.SetName(_tokens, SettingsMsg.ColorRoleBox);
        AutomationProperties.SetName(_hex, SettingsMsg.ColorValueBox);
        AutomationProperties.SetName(_alpha, SettingsMsg.OpacityBox);
        AutomationProperties.SetName(_red, SettingsMsg.RedBox);
        AutomationProperties.SetName(_green, SettingsMsg.GreenBox);
        AutomationProperties.SetName(_blue, SettingsMsg.BlueBox);
        AutomationProperties.SetName(_copyName, SettingsMsg.ThemeCopyNameBox);
        AutomationProperties.SetName(_swatch, SettingsMsg.ColorPreviewName);
        AutomationProperties.SetName(_interfaceFont, SettingsMsg.InterfaceFontBox);
        AutomationProperties.SetName(_listFont, SettingsMsg.ListFontBox);
        AutomationProperties.SetName(_contentFont, SettingsMsg.ContentFontBox);
        // The names of the colors are identifiers, as the settings file and the messages about contrast write them.
        _tokens.ItemsSource = AppearanceCustomizationPolicy.ColorTokens.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        // l10n: technical (the identifier of a color, which the list holds)
        _tokens.SelectedItem = "Text";
        RefreshThemeChoices();
        RefreshFontChoices(_interfaceFont, saved.FontFamily);
        RefreshFontChoices(_listFont, _draft.ListFontFamily);
        RefreshFontChoices(_contentFont, _draft.ContentFontFamily);

        _themes.SelectionChanged += (_, _) =>
        {
            if (_syncing || _themes.SelectedIndex < 0) return;
            _selectedTheme = ThemeIds()[_themes.SelectedIndex];
            ShowTheme();
            Preview();
        };
        _tokens.SelectionChanged += (_, _) => { if (!_syncing) ShowColor(); };
        _hex.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            if (!AppearanceCustomizationPolicy.ValidColor(_hex.Text))
            {
                ShowProblem(SettingsMsg.UseColorForm);
                return;
            }
            if (CurrentOverrides(create: true) is not { } overrides) return;
            string token = (string)_tokens.SelectedItem!;
            string color = _hex.Text!;
            string baseColor = ColorOf(BasePalette(), token);
            if (string.Equals(color, baseColor, StringComparison.OrdinalIgnoreCase)) overrides.Remove(token);
            else overrides[token] = color;
            if (overrides.Count == 0 && SelectedCopy() is null) _draft.PresetOverrides.Remove(_selectedTheme);
            HideProblem();
            ShowColorPicker(color);
            Preview();
        };
        foreach (NumericUpDown channel in new[] { _alpha, _red, _green, _blue })
            channel.ValueChanged += (_, _) =>
            {
                if (_syncing) return;
                byte a = (byte)(_alpha.Value ?? 255), r = (byte)(_red.Value ?? 0),
                    g = (byte)(_green.Value ?? 0), b = (byte)(_blue.Value ?? 0);
                _hex.Text = a == 255 ? string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}")
                    : string.Create(CultureInfo.InvariantCulture, $"#{a:X2}{r:X2}{g:X2}{b:X2}");
            };
        _resetColor.Click += (_, _) =>
        {
            if (CurrentOverrides(create: false) is { } overrides && _tokens.SelectedItem is string token)
            {
                overrides.Remove(token);
                if (overrides.Count == 0 && SelectedCopy() is null) _draft.PresetOverrides.Remove(_selectedTheme);
            }
            ShowColor(); Preview();
        };
        _resetTheme.Click += (_, _) =>
        {
            if (SelectedCopy() is { } copy) copy.Overrides.Clear();
            else _draft.PresetOverrides.Remove(_selectedTheme);
            ShowColor(); Preview();
        };
        var createCopy = new Button { Content = SettingsMsg.CreateThemeCopy };
        createCopy.Click += (_, _) =>
        {
            if (_draft.NamedThemes.Count >= AppearanceCustomizationPolicy.MaxNamedThemes)
            { ShowProblem(SettingsMsg.ThemeCopyLimit); return; }
            string baseId = BasePalette().Name;
            string proposed = (_copyName.Text ?? "").Trim();
            if (proposed.Length == 0) proposed = SettingsMsg.CopyOfTheme(ThemePalette.Find(baseId)!.DisplayName);
            if (!UniqueName(proposed)) { ShowProblem(SettingsMsg.UniqueThemeName); _copyName.Focus(); return; }
            var copy = new NamedThemeCopy
            {
                Id = "user-" + Guid.NewGuid().ToString("N"), Name = proposed, BaseTheme = baseId,
                Overrides = CurrentOverrides(create: false) is { } overrides
                    ? new Dictionary<string, string>(overrides, StringComparer.Ordinal) : new(StringComparer.Ordinal),
            };
            _draft.NamedThemes.Add(copy);
            _selectedTheme = copy.Id;
            RefreshThemeChoices(); ShowTheme(); Preview();
        };
        _renameCopy.Click += (_, _) =>
        {
            if (SelectedCopy() is not { } copy) return;
            string name = (_copyName.Text ?? "").Trim();
            if (!UniqueName(name, copy.Id)) { ShowProblem(SettingsMsg.UniqueThemeName); _copyName.Focus(); return; }
            copy.Name = name;
            RefreshThemeChoices(); ShowTheme(); HideProblem();
        };
        _deleteCopy.Click += (_, _) =>
        {
            if (SelectedCopy() is not { } copy) return;
            _draft.NamedThemes.Remove(copy);
            _selectedTheme = copy.BaseTheme;
            RefreshThemeChoices(); ShowTheme(); Preview();
        };
        foreach (ComboBox font in new[] { _interfaceFont, _listFont, _contentFont })
            font.SelectionChanged += (_, _) =>
            {
                if (_syncing) return;
                _draft.ListFontFamily = SelectedFont(_listFont);
                _draft.ContentFontFamily = SelectedFont(_contentFont);
                Preview();
            };

        _rulesEditor = new PanelRulesEditor(_draft, Preview);
        // Wraps in a narrow window instead of clipping the last channels.
        var picker = new WrapPanel { ItemSpacing = 5, LineSpacing = 4,
            Children = { _swatch, _hex, ChannelField(SettingsMsg.OpacityChannel, _alpha), ChannelField(SettingsMsg.RedChannel, _red),
                ChannelField(SettingsMsg.GreenChannel, _green), ChannelField(SettingsMsg.BlueChannel, _blue) } };
        var themeActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { createCopy, _renameCopy, _deleteCopy, _resetTheme } };
        var colorActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { _resetColor } };
        var panel = new StackPanel { Spacing = 7, MaxWidth = 620 };
        panel.Children.Add(Label(SettingsMsg.ThemeLabel)); panel.Children.Add(_themes); panel.Children.Add(_description);
        panel.Children.Add(Label(SettingsMsg.ThemeCopyLabel)); panel.Children.Add(_copyName); panel.Children.Add(themeActions);
        panel.Children.Add(Label(SettingsMsg.SemanticColor)); panel.Children.Add(_tokens); panel.Children.Add(picker);
        panel.Children.Add(colorActions); panel.Children.Add(_problem);
        panel.Children.Add(Label(SettingsMsg.LiveSample)); panel.Children.Add(_sample);
        panel.Children.Add(_rulesEditor.View);
        panel.Children.Add(Label(SettingsMsg.InterfaceFontLabel)); panel.Children.Add(_interfaceFont);
        panel.Children.Add(Label(SettingsMsg.ListFontLabel)); panel.Children.Add(_listFont);
        panel.Children.Add(Label(SettingsMsg.ContentFontLabel)); panel.Children.Add(_contentFont);
        panel.Children.Add(_resolvedFonts);
        panel.Children.Add(_fontSample);
        panel.Children.Add(Note(SettingsMsg.FontNote));
        View = panel;
        View.AttachedToVisualTree += (_, _) =>
        {
            ThemeManager.ThemeChanged += OnThemeChanged;
            OnThemeChanged();
        };
        View.DetachedFromVisualTree += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
        ShowTheme();
        UpdateSample(ThemePalette.Find(saved.Theme) ?? ThemeManager.Current);
        UpdateFontSample();
    }

    internal Control View { get; }
    internal string SelectedTheme => _selectedTheme;
    internal AppearanceCustomization Draft => _draft;

    internal bool HasChanges => _selectedTheme != _saved.Theme || SelectedFont(_interfaceFont) != _saved.FontFamily ||
        !JsonSerializer.SerializeToUtf8Bytes(_draft, StateJsonContext.Default.AppearanceCustomization)
            .AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(_saved.Appearance, StateJsonContext.Default.AppearanceCustomization)) ||
        SelectedCopy() is { } copy && (_copyName.Text ?? "") != copy.Name ||
        !AppearanceCustomizationPolicy.ValidColor(_hex.Text);

    internal bool TryGet(out LocalizedText problem, out Control field)
    {
        problem = LocalizedText.Empty;
        field = _hex;
        if (!AppearanceCustomizationPolicy.ValidColor(_hex.Text))
        { problem = SettingsMsg.UseColorFormForSelectedText; return false; }
        if (SelectedCopy() is { } copy && (_copyName.Text ?? "") != copy.Name)
        {
            if (!UniqueName((_copyName.Text ?? "").Trim(), copy.Id))
            { problem = SettingsMsg.UniqueThemeCopyNameText; field = _copyName; return false; }
            copy.Name = (_copyName.Text ?? "").Trim();
            RefreshThemeChoices();
        }
        if (!_rulesEditor.TryGet(out problem, out field)) return false;
        var result = AppearanceCustomizationPolicy.Validate(_draft, out problem);
        if (result != AppearanceValidationResult.Valid) { field = _themes; return false; }
        if (AppearanceContrastReview.FirstIssue(_draft) is { } contrast)
        {
            problem = contrast.Message;
            if (contrast.RuleId is not null) field = _rulesEditor.ShowContrastProblem(contrast);
            else
            {
                if (contrast.ThemeId is { } themeId && _selectedTheme != themeId)
                { _selectedTheme = themeId; RefreshThemeChoices(); ShowTheme(); }
                if (contrast.Token is { } token && AppearanceCustomizationPolicy.ColorTokens.Contains(token))
                    _tokens.SelectedItem = token;
                ShowProblem(problem);
                field = _hex;
            }
            return false;
        }
        foreach (var (font, use) in new[] { (_interfaceFont, FontUse.Interface), (_listFont, FontUse.PanelList), (_contentFont, FontUse.Content) })
        {
            string family = SelectedFont(font);
            string original = font == _interfaceFont ? _saved.FontFamily :
                font == _listFont ? _saved.Appearance.ListFontFamily : _saved.Appearance.ContentFontFamily;
            if (family.Length > 0 && !_installedFonts.Contains(family) && family != original)
            { problem = SettingsMsg.FontUnavailableText(use); field = font; return false; }
        }
        string content = SelectedFont(_contentFont);
        if (content.Length > 0 && _installedFonts.Contains(content) && !ContentFontPolicy.IsMonospaced(content))
        { problem = SettingsMsg.MonospacedFontNeededText; field = _contentFont; return false; }
        return true;
    }

    internal void ApplyTo(AppSettings settings)
    {
        settings.Theme = _selectedTheme;
        settings.FontFamily = SelectedFont(_interfaceFont);
        settings.Appearance = _draft;
    }

    internal void Restore()
    {
        ThemeManager.ConfigureAppearance(_saved.Appearance, _saved.FontFamily);
        ThemeManager.Apply(_saved.Theme);
    }

    private void Preview()
    {
        if (AppearanceCustomizationPolicy.Validate(_draft, out _) != AppearanceValidationResult.Valid)
        { UpdateFontSample(); return; }
        _rulesEditor.ClearContrastProblems();
        if (AppearanceContrastReview.FirstIssue(_draft) is { } contrast)
        {
            if (contrast.RuleId is not null) _rulesEditor.ShowContrastProblem(contrast);
            else ShowProblem(contrast.Message);
            UpdateFontSample();
            return;
        }
        HideProblem();
        ThemeManager.ConfigureAppearance(_draft, SelectedFont(_interfaceFont));
        ThemeManager.Apply(_selectedTheme);
        UpdateSample(ThemeManager.Current);
        UpdateFontSample();
        _rulesEditor.RefreshSample();
    }

    private void RefreshThemeChoices()
    {
        _syncing = true;
        string[] ids = ThemeIds();
        _themes.ItemsSource = ids.Select(id => (id == "System" ? ServicesMsg.SystemThemeText :
            _draft.NamedThemes.FirstOrDefault(copy => copy.Id == id) is { } copy ? LocalizedText.Of(MessageArg.Name(copy.Name, ushort.MaxValue))
                : ThemeName(id)).ToString()).ToArray();
        _themes.SelectedIndex = Math.Max(0, Array.IndexOf(ids, _selectedTheme));
        _syncing = false;
    }

    private static LocalizedText ThemeName([Technical] string id) => ThemePalette.Find(id)?.DisplayName ?? LocalizedText.Of(MessageArg.Code(id));

    [return: Technical]
    private string[] ThemeIds() => ["System", .. ThemePalette.All.Select(p => p.Name), .. _draft.NamedThemes.Select(copy => copy.Id)];

    private NamedThemeCopy? SelectedCopy() => _draft.NamedThemes.FirstOrDefault(copy => copy.Id == _selectedTheme);

    private ThemePalette BasePalette() => ThemePalette.Find(SelectedCopy()?.BaseTheme ?? _selectedTheme) ?? ThemeManager.Current;

    private Dictionary<string, string>? CurrentOverrides(bool create)
    {
        if (SelectedCopy() is { } copy) return copy.Overrides;
        if (!AppearanceCustomizationPolicy.PresetIds.Contains(_selectedTheme)) return null;
        if (_draft.PresetOverrides.TryGetValue(_selectedTheme, out var existing)) return existing;
        if (!create) return null;
        var created = new Dictionary<string, string>(StringComparer.Ordinal);
        _draft.PresetOverrides[_selectedTheme] = created;
        return created;
    }

    private void ShowTheme()
    {
        _description.Text = _selectedTheme == "System" ? SettingsMsg.FollowsComputerColors :
            SelectedCopy() is { } copy ? SettingsMsg.CopyOfThemeNote(ThemeName(copy.BaseTheme)) : BasePalette().Description.ToString();
        _syncing = true;
        _copyName.Text = SelectedCopy()?.Name ?? string.Empty;
        _syncing = false;
        bool editable = _selectedTheme != "System";
        _hex.IsEnabled = _tokens.IsEnabled = _resetColor.IsEnabled = _resetTheme.IsEnabled = editable;
        _alpha.IsEnabled = _red.IsEnabled = _green.IsEnabled = _blue.IsEnabled = editable;
        _renameCopy.IsEnabled = _deleteCopy.IsEnabled = SelectedCopy() is not null;
        ShowColor();
    }

    private void ShowColor()
    {
        if (_tokens.SelectedItem is not string token) return;
        var palette = ThemeColorOverrides.Apply(BasePalette(), CurrentOverrides(create: false));
        string color = ColorOf(palette, token);
        _syncing = true;
        _hex.Text = color;
        _syncing = false;
        ShowColorPicker(color);
        HideProblem();
    }

    private static string ColorOf(ThemePalette palette, string token) =>
        (string?)typeof(ThemePalette).GetProperty(token)?.GetValue(palette) ?? "#000000";

    private void ShowColorPicker(string color)
    {
        var parsed = Color.Parse(color);
        _swatch.Background = new SolidColorBrush(parsed);
        _syncing = true;
        _alpha.Value = parsed.A; _red.Value = parsed.R; _green.Value = parsed.G; _blue.Value = parsed.B;
        _syncing = false;
    }

    private void UpdateSample(ThemePalette palette)
    {
        _sample.Children.Clear();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(SamplePanel(palette.Panel, palette.TextDirectory,
            (SettingsMsg.SampleRowFolder, palette.TextDirectory, palette.Panel),
            (SettingsMsg.SampleRowFocused(".zip"), palette.FocusText, palette.FocusBackground),
            (SettingsMsg.SampleRowMarked(".txt"), palette.TextMarked, palette.MarkedBackground),
            (SettingsMsg.SampleRowCompressed(".bin"), palette.TextCompressed, palette.Panel),
            (SettingsMsg.SampleRowEncrypted(".dat"), palette.TextEncrypted, palette.Panel)));
        row.Children.Add(SamplePanel(palette.PanelInactive, palette.Text,
            (SettingsMsg.SampleRowInactive, palette.Text, palette.PanelInactive),
            (SettingsMsg.SampleRowWarning, palette.Warning, palette.PanelInactive),
            (SettingsMsg.SampleRowSearchHit, ThemeManager.OnColor(palette.SearchHit), palette.SearchHit)));
        _sample.Children.Add(row);
    }

    private void OnThemeChanged()
    {
        // A system contrast change or another theme preview can replace resources while Settings is open.
        // The sample uses explicit brushes, so rebuild it from the palette that is actually on screen.
        UpdateSample(ThemeManager.Current);
        _rulesEditor.RefreshSample();
        _fontSampleKey = null;
        UpdateFontSample();
    }

    private static Border SamplePanel(string background, string foreground, params (string Text, string Ink, string Fill)[] rows)
    {
        var content = new StackPanel { Spacing = 1 };
        foreach (var (text, ink, fill) in rows)
            content.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse(fill)), Padding = new Thickness(4, 2),
                Child = new TextBlock { Text = text, Foreground = new SolidColorBrush(Color.Parse(ink)) },
            });
        return new Border
        {
            MinWidth = 175, Background = new SolidColorBrush(Color.Parse(background)),
            BorderBrush = new SolidColorBrush(Color.Parse(foreground)), BorderThickness = new Thickness(1),
            Padding = new Thickness(4), Child = content,
        };
    }

    private bool UniqueName(string proposed, string? exceptId = null) => AppearanceCustomizationPolicy.ValidThemeName(proposed) &&
        !AppearanceCustomizationPolicy.PresetIds.Any(id => id.Equals(proposed, StringComparison.OrdinalIgnoreCase)) &&
        !proposed.Equals("System", StringComparison.OrdinalIgnoreCase) &&
        !_draft.NamedThemes.Any(copy => copy.Id != exceptId && copy.Name.Equals(proposed, StringComparison.OrdinalIgnoreCase));

    // Wide enough for "255" beside both spin buttons: at 55 px the buttons took the whole box and hid the value.
    private static NumericUpDown Channel() => new()
    { Minimum = 0, Maximum = 255, Increment = 1, FormatString = "0", MinWidth = ChannelMinWidth };

    internal const double ChannelMinWidth = 112;

    /// <summary>A channel's letter and its number box, kept together when the color row wraps.</summary>
    private static StackPanel ChannelField([DisplayText] string letter, NumericUpDown box) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 5,
        Children = { new TextBlock { Text = letter, VerticalAlignment = VerticalAlignment.Center }, box },
    };

    private void RefreshFontChoices(ComboBox picker, string current)
    {
        var values = new List<FontChoice> { new("", SettingsMsg.DefaultFont) };
        values.AddRange(_installedFonts.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .Select(name => new FontChoice(name, name)));
        if (current.Length > 0 && !_installedFonts.Contains(current))
            values.Insert(1, new FontChoice(current, SettingsMsg.UnavailableFont(current)));
        picker.ItemsSource = values;
        picker.SelectedItem = values.First(choice => choice.Value == current);
    }

    private static string SelectedFont(ComboBox picker) => (picker.SelectedItem as FontChoice)?.Value ?? string.Empty;

    private void UpdateFontSample()
    {
        string interfaceChoice = SelectedFont(_interfaceFont);
        string listChoice = SelectedFont(_listFont);
        string contentChoice = SelectedFont(_contentFont);
        var key = (_selectedTheme, interfaceChoice, listChoice, contentChoice);
        if (_fontSampleKey == key) return;
        _fontSampleKey = key;
        string baseId = _draft.NamedThemes.FirstOrDefault(copy => copy.Id == _selectedTheme)?.BaseTheme ?? _selectedTheme;
        var selectedPalette = ThemePalette.Find(baseId) ?? ThemeManager.Current;
        var fallback = selectedPalette.FontFamily is { } family ? new FontFamily(family) : FontFamily.Default;
        var interfaceFamily = interfaceChoice.Length > 0 && AppearanceCustomizationPolicy.ValidFont(interfaceChoice)
            ? new FontFamily(interfaceChoice + ", " + fallback.Name) : fallback;
        var listFamily = listChoice.Length > 0 && AppearanceCustomizationPolicy.ValidFont(listChoice)
            ? new FontFamily(listChoice + ", " + interfaceFamily.Name) : interfaceFamily;
        var contentFamily = ContentFontPolicy.Resolve(contentChoice);
        _fontSample.FontFamily = contentFamily;
        bool contentFallsBack = contentChoice.Length > 0 &&
            (!_installedFonts.Contains(contentChoice) || !ContentFontPolicy.IsMonospaced(contentChoice));
        string shownInterface = ActualFamily(interfaceFamily), shownList = ActualFamily(listFamily);
        _resolvedFonts.Text = contentFallsBack ? SettingsMsg.FontsResolvedFallback(shownInterface, shownList, contentFamily.Name)
            : SettingsMsg.FontsResolved(shownInterface, shownList, contentFamily.Name);
    }

    private static string ActualFamily(FontFamily requested)
    {
        try { return new Typeface(requested).GlyphTypeface.FamilyName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return FontFamily.Default.Name; }
    }

    private void ShowProblem([DisplayText] string text) { _problem.Text = text; _problem.IsVisible = true; }
    private void HideProblem() { _problem.Text = string.Empty; _problem.IsVisible = false; }
    private static TextBlock Label([DisplayText] string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };
    private static TextBlock Note([DisplayText] string text) => new() { Text = text, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
}
