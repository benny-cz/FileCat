using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Content;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Tests;

[Collection("Shared theme state")]
public sealed class ThemeCustomizationTests
{
    [AvaloniaFact]
    public void Content_font_uses_a_safe_fallback_and_keeps_saved_unavailable_choice()
    {
        string fallback = ContentFontPolicy.Resolve("").Name;
        string preferred = FontManager.Current.SystemFonts.Select(font => font.Name)
            .First(name => AppearanceCustomizationPolicy.ValidFont(name) && ContentFontPolicy.IsMonospaced(name));
        Assert.NotEmpty(ContentFontPolicy.Resolve(preferred).Name);
        var saved = new AppearanceCustomization { ContentFontFamily = "FileCat unavailable family 740191" };
        try
        {
            ThemeManager.ConfigureAppearance(saved, "");
            ThemeManager.Apply("Classic");
            Assert.Equal(fallback, ThemeManager.ContentFontFamily.Name);
            Assert.Equal("FileCat unavailable family 740191", saved.ContentFontFamily);
            Assert.Equal(fallback, ContentFontPolicy.Resolve("FileCat unavailable family 740191").Name);
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply("System");
        }
    }

    [AvaloniaFact]
    public void Changing_content_font_preference_keeps_source_positions_in_open_views()
    {
        string prior = ThemeManager.RequestedName;
        ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
        ThemeManager.Apply("Classic");
        string preferred = FontManager.Current.SystemFonts.Select(font => font.Name)
            .First(name => AppearanceCustomizationPolicy.ValidFont(name) && ContentFontPolicy.IsMonospaced(name));
        byte[] bytes = Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Range(0, 100)
            .Select(i => $"line {i:D2} has enough content to read and select")));
        using var left = new PagedReader(new MemoryContentSource("left.txt", bytes));
        using var right = new PagedReader(new MemoryContentSource("right.txt", bytes));
        var textView = new TextViewer { Height = 150 };
        var hexView = new HexView { Height = 150 };
        var compareView = new HexCompareView { Height = 150 };
        var window = new Window { Width = 900, Height = 520,
            Content = new StackPanel { Children = { textView, hexView, compareView } } };
        try
        {
            byte[] first = new byte[1];
            Assert.Equal(1, left.Read(0, first));
            window.Show();
            textView.SetReader(left, Encoding.UTF8, 0);
            hexView.SetReader(left);
            compareView.SetContent(left, right, null, []);
            window.UpdateLayout();
            textView.ScrollToOffset(430);
            textView.SetSelection(430, 438);
            hexView.GoTo(440, select: true, length: 5);
            Assert.True(compareView.TrySelectRange(0, 445, 5));
            var textSelection = textView.Selection;
            long textTop = textView.TopOffset;
            var hexSelection = hexView.Selection;
            long hexCursor = hexView.CursorOffset;
            var compareSelection = compareView.Selection;
            var appearance = new AppearanceCustomization { ContentFontFamily = preferred };
            ThemeManager.ConfigureAppearance(appearance, "");
            ThemeManager.Apply("Classic");
            window.UpdateLayout();
            Assert.Equal(ContentFontPolicy.Resolve(preferred).Name, ThemeManager.ContentFontFamily.Name);
            Assert.Equal(ThemeManager.ContentFontFamily.Name, Face(textView).FontFamily.Name);
            Assert.Equal(ThemeManager.ContentFontFamily.Name, Face(hexView).FontFamily.Name);
            Assert.Equal(ThemeManager.ContentFontFamily.Name, Face(compareView).FontFamily.Name);
            Assert.Equal(textSelection, textView.Selection);
            Assert.Equal(textTop, textView.TopOffset);
            Assert.Equal(hexSelection, hexView.Selection);
            Assert.Equal(hexCursor, hexView.CursorOffset);
            Assert.Equal(compareSelection, compareView.Selection);
        }
        finally
        {
            window.Close();
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(prior);
        }
    }

    private static Typeface Face(object control) => (Typeface)control.GetType()
        .GetField("_typeface", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;

    [AvaloniaFact]
    public void Appearance_settings_show_the_resolved_content_face_and_multilingual_sample()
    {
        string prior = ThemeManager.RequestedName;
        var saved = new AppSettings { Theme = "Classic" };
        saved.FontFamily = "file:///untrusted/font.ttf";
        saved.Appearance.ContentFontFamily = "FileCat unavailable family 740191";
        try
        {
            ThemeManager.ConfigureAppearance(saved.Appearance, saved.FontFamily);
            ThemeManager.Apply(saved.Theme);
            var editor = new AppearanceEditor(saved);
            var window = new Window { Content = editor.View };
            try
            {
                window.Show();
                var blocks = window.GetVisualDescendants().OfType<TextBlock>().ToArray();
                var resolved = Assert.Single(blocks, block => block.Text?.StartsWith("Resolved here:", StringComparison.Ordinal) == true);
                Assert.Contains("content " + ContentFontPolicy.Resolve("").Name, resolved.Text);
                Assert.Contains("unavailable", resolved.Text);
                Assert.DoesNotContain("file:", resolved.Text);
                var sample = Assert.Single(blocks, block => block.Text?.Contains("汉字", StringComparison.Ordinal) == true);
                Assert.Equal(ContentFontPolicy.Resolve("").Name, sample.FontFamily.Name);
                Assert.True(editor.TryGet(out LocalizedText problem, out _), problem);
            }
            finally { window.Close(); }
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(prior);
        }
    }

    private sealed class ContrastPlatform(Avalonia.Platform.IPlatformSettings inner) : Avalonia.Platform.IPlatformSettings
    {
        internal bool HighContrast { get; set; }
        public Avalonia.Size GetTapSize(Avalonia.Input.PointerType type) => inner.GetTapSize(type);
        public Avalonia.Size GetDoubleTapSize(Avalonia.Input.PointerType type) => inner.GetDoubleTapSize(type);
        public TimeSpan GetDoubleTapTime(Avalonia.Input.PointerType type) => inner.GetDoubleTapTime(type);
        public TimeSpan HoldWaitDuration => inner.HoldWaitDuration;
        public Avalonia.Input.Platform.PlatformHotkeyConfiguration HotkeyConfiguration => inner.HotkeyConfiguration;
        public Avalonia.Platform.PlatformColorValues GetColorValues() => inner.GetColorValues() with
        {
            ContrastPreference = HighContrast ? Avalonia.Platform.ColorContrastPreference.High :
                Avalonia.Platform.ColorContrastPreference.NoPreference,
        };
        public event EventHandler<Avalonia.Platform.PlatformColorValues>? ColorValuesChanged { add { } remove { } }
    }

    [AvaloniaFact]
    public void Os_high_contrast_suspends_user_panel_rules_and_restores_them_afterward()
    {
        var originalPlatform = ThemeManager.Platform;
        string originalTheme = ThemeManager.RequestedName;
        var platform = new ContrastPlatform(Avalonia.Application.Current!.PlatformSettings!);
        ThemeManager.Platform = () => platform;
        var (services, _, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var rule = new PanelHighlightRule
            {
                Id = "rule-" + new string('c', 32), Name = "Compressed", Attribute = "Compressed",
                NameColor = "#111111", BackgroundColor = "#FFFFFF",
            };
            ThemeManager.ConfigureAppearance(new AppearanceCustomization { HighlightRules = [rule] }, "");
            ThemeManager.Apply("Classic");
            var list = window.GetVisualDescendants().OfType<FileListControl>().First();
            var item = new EntryData("backup.zip", EntryKind.File) { Flags = EntryFlags.Compressed };
            Color Name() => ((ISolidColorBrush)list.NameBrush(item, false, false)).Color;
            Assert.Equal(Color.Parse("#111111"), Name());
            platform.HighContrast = true;
            ThemeManager.PlatformColorsChanged();
            Assert.True(ThemeManager.SystemHighContrastActive);
            Assert.Equal(ThemePalette.HighContrast.Name, ThemeManager.Current.Name);
            Assert.NotEqual(Color.Parse("#111111"), Name());
            platform.HighContrast = false;
            ThemeManager.PlatformColorsChanged();
            Assert.False(ThemeManager.SystemHighContrastActive);
            Assert.Equal(Color.Parse("#111111"), Name());
        }
        finally
        {
            ThemeManager.Platform = originalPlatform;
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(originalTheme);
            AccessibilityTests.Close(services, window, root);
        }
    }

    [Fact]
    public void Shipped_palettes_pass_the_editable_surface_contrast_review() =>
        Assert.Null(AppearanceContrastReview.FirstIssue(new AppearanceCustomization()));

    [Fact]
    public void Shipped_palette_text_and_focus_pairs_meet_the_declared_ratios()
    {
        var failures = new List<string>();
        foreach (var palette in ThemePalette.All)
        {
            Color window = Color.Parse(palette.Window);
            Color card = ThemeManager.Opaque(Color.Parse(palette.Card), window);
            void Check(string role, string ink, Color surface, double minimum)
            {
                double ratio = ThemeManager.Contrast(ThemeManager.Opaque(Color.Parse(ink), surface), surface);
                if (ratio < minimum) failures.Add($"{palette.Name} {role}: {ratio:0.00}:1 < {minimum:0.0}:1");
            }
            foreach (var (surfaceName, value) in new[] { ("active", palette.Panel), ("inactive", palette.PanelInactive) })
            {
                Color panel = ThemeManager.Opaque(Color.Parse(value), window);
                Check($"{surfaceName} focus boundary", palette.FocusBorder, panel, 3);
                Check($"{surfaceName} inactive focus boundary", palette.FocusInactiveBorder, panel, 3);
            }
            Check("window text", palette.Text, window, 4.5);
            Check("card text", palette.Text, card, 4.5);
            Check("menu text", palette.Text, ThemeManager.Opaque(Color.Parse(palette.MenuBackground), window), 4.5);
            Check("status text", palette.Text, ThemeManager.Opaque(Color.Parse(palette.StatusBackground), card), 4.5);
            Check("card muted text", palette.TextMuted, card, 4.5);
            Color keyBar = ThemeManager.Opaque(Color.Parse(palette.KeyBarBackground), window);
            Check("key bar label", palette.KeyBarLabel, keyBar, 4.5);
            Check("key bar key", palette.KeyBarKey, keyBar, 4.5);
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [AvaloniaFact]
    public void Appearance_editor_text_and_controls_read_in_every_shipped_palette_and_a_custom_copy()
    {
        string previous = ThemeManager.RequestedName;
        var choices = ThemePalette.All.Select(palette => new AppSettings { Theme = palette.Name }).ToList();
        var custom = new AppSettings { Theme = "user-" + new string('a', 32) };
        custom.Appearance.NamedThemes.Add(new NamedThemeCopy
        {
            Id = custom.Theme, Name = "My reading theme", BaseTheme = "Classic",
            Overrides = new() { ["Panel"] = "#FAFAFA", ["TextArchive"] = "#123456" },
        });
        choices.Add(custom);
        try
        {
            foreach (var settings in choices)
            {
                ThemeManager.ConfigureAppearance(settings.Appearance, settings.FontFamily);
                ThemeManager.Apply(settings.Theme);
                var editor = new AppearanceEditor(settings);
                var window = new Window { Width = 900, Height = 800, Content = editor.View };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var problems = ThemeAudit.Problems(editor.View, settings.Theme);
                    Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(previous);
        }
    }

    /// <summary>
    /// GUI audit 2026-12-17: the A/R/G/B number boxes were 55 px wide, so both spin buttons filled them and the value
    /// itself had no room (and a narrow window clipped the row). Each box must show its number and stay in view.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(900)]
    [InlineData(560)]
    public void Color_channel_boxes_show_their_values_and_stay_in_view(int width)
    {
        string previous = ThemeManager.RequestedName;
        var settings = new AppSettings { Theme = "user-" + new string('b', 32) };
        settings.Appearance.NamedThemes.Add(new NamedThemeCopy { Id = settings.Theme, Name = "Channel check", BaseTheme = "Classic" });
        try
        {
            ThemeManager.ConfigureAppearance(settings.Appearance, settings.FontFamily);
            ThemeManager.Apply(settings.Theme);
            var editor = new AppearanceEditor(settings);
            var window = new Window { Width = width, Height = 800, Content = new ScrollViewer { Content = editor.View } };
            try
            {
                window.Show();
                window.UpdateLayout();
                string[] names = ["Color opacity", "Color red component", "Color green component", "Color blue component"];
                foreach (string name in names)
                {
                    var box = editor.View.GetVisualDescendants().OfType<NumericUpDown>().Single(n => AutomationProperties.GetName(n) == name);
                    Assert.True(box.IsEffectivelyEnabled, name + " is not editable in a named copy.");
                    var value = Assert.Single(box.GetVisualDescendants().OfType<TextBox>());
                    Assert.True(value.Bounds.Width >= 32, $"{name}: the value has {value.Bounds.Width:0.#} px beside the spin buttons.");
                    var right = box.TranslatePoint(new Point(box.Bounds.Width, 0), editor.View)!.Value.X;
                    Assert.True(right <= editor.View.Bounds.Width + 0.5, $"{name} ends at {right:0.#} px, past the editor's {editor.View.Bounds.Width:0.#} px.");
                }
            }
            finally { window.Close(); }
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(previous);
        }
    }

    [Fact]
    public void Rule_color_needs_readable_text_on_dark_and_light_panels_or_an_explicit_fill()
    {
        var rule = new PanelHighlightRule
        {
            Id = "rule-" + new string('d', 32), Name = "Builds", Glob = "*.log", NameColor = "#111111",
        };
        var appearance = new AppearanceCustomization { HighlightRules = [rule] };
        var issue = Assert.IsType<AppearanceContrastReview.Issue>(AppearanceContrastReview.FirstIssue(appearance));
        Assert.Equal(rule.Id, issue.RuleId);
        Assert.Contains("contrast", issue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Try", issue.Message, StringComparison.Ordinal);
        rule.BackgroundColor = "#FFFFFF";
        Assert.Null(AppearanceContrastReview.FirstIssue(appearance));
    }

    [AvaloniaFact]
    public void Settings_rule_editor_validates_previews_duplicates_and_resets_the_unsaved_draft()
    {
        var saved = new AppSettings { Theme = "Classic" };
        ThemeManager.ConfigureAppearance(saved.Appearance, saved.FontFamily);
        ThemeManager.Apply(saved.Theme);
        var editor = new AppearanceEditor(saved);
        var window = new Window { Content = editor.View };
        try
        {
            window.Show();
            void Click(string caption)
            {
                window.UpdateLayout();
                window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == caption)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            Click("Add rule");
            Assert.Empty(saved.Appearance.HighlightRules);
            var expander = window.GetVisualDescendants().OfType<Expander>().Single();
            expander.IsExpanded = true;
            window.UpdateLayout();
            var glob = window.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Filename glob for New rule");
            glob.Text = "bad/name";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(editor.TryGet(out LocalizedText problem, out _));
            Assert.Contains("glob", problem, StringComparison.OrdinalIgnoreCase);
            glob.Text = "*.zip";
            window.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Ordinary row background for New rule")
                .Text = "#FFFFFF";
            window.GetVisualDescendants().OfType<CheckBox>().Single(box => box.Content as string == "Enabled").IsChecked = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(editor.TryGet(out problem, out _), problem);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block =>
                block.Text?.StartsWith("First match: 1.", StringComparison.Ordinal) == true);
            Click("Duplicate");
            Assert.Equal(2, editor.Draft.HighlightRules.Count);
            Assert.Empty(saved.Appearance.HighlightRules);
            Click("Reset rules");
            Assert.Empty(editor.Draft.HighlightRules);
            Assert.False(editor.HasChanges);
            Click("Add rule");
            Assert.True(editor.TryGet(out problem, out _), problem);
            editor.ApplyTo(saved);
            Assert.Single(saved.Appearance.HighlightRules);
        }
        finally
        {
            editor.Restore();
            window.Close();
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply("System");
        }
    }

    [AvaloniaFact]
    public void Panel_rules_color_ordinary_names_but_keep_mark_focus_and_unavailable_ink()
    {
        string before = ThemeManager.RequestedName;
        var (services, _, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var rule = new PanelHighlightRule
            {
                Id = "rule-" + new string('a', 32), Name = "Compressed", Attribute = "Compressed",
                NameColor = "#111111", BackgroundColor = "#F8F8F8",
            };
            ThemeManager.ConfigureAppearance(new AppearanceCustomization { HighlightRules = [rule] }, "");
            ThemeManager.Apply("Classic");
            var list = window.GetVisualDescendants().OfType<FileListControl>().First();
            var entry = new EntryData("backup.zip", EntryKind.File) { Flags = EntryFlags.Compressed };
            Color Name(bool marked = false, bool cursor = false) =>
                ((ISolidColorBrush)list.NameBrush(entry, marked, cursor)).Color;
            Assert.Equal(Color.Parse("#111111"), Name());
            Assert.NotEqual(Color.Parse("#111111"), Name(marked: true));
            Assert.NotEqual(Color.Parse("#111111"), Name(cursor: true));
            Assert.NotEqual(Color.Parse("#111111"), ((ISolidColorBrush)list.NameBrush(
                entry with { Flags = EntryFlags.Compressed | EntryFlags.Unavailable }, false, false)).Color);
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(before);
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Local_panel_uses_its_observed_folder_name_rule_for_filename_globs()
    {
        string before = ThemeManager.RequestedName;
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var tab = vm.ActiveTab!;
            for (int i = 0; i < 250 && tab.HighlightNameKey is null; i++)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            Assert.NotNull(tab.HighlightNameKey);
            var rule = new PanelHighlightRule
            {
                Id = "rule-" + new string('b', 32), Name = "Text files", Glob = "*.txt",
                NameColor = "#111111",
            };
            ThemeManager.ConfigureAppearance(new AppearanceCustomization { HighlightRules = [rule] }, "");
            ThemeManager.Apply("Classic");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var list = window.GetVisualDescendants().OfType<FileListControl>().First(control => ReferenceEquals(control.Tab, tab));
            Assert.Equal(Color.Parse("#111111"), ((ISolidColorBrush)list.NameBrush(
                new EntryData("a.txt", EntryKind.File), false, false)).Color);
            Assert.NotEqual(Color.Parse("#111111"), ((ISolidColorBrush)list.NameBrush(
                new EntryData("a.bin", EntryKind.File), false, false)).Color);
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(before);
            AccessibilityTests.Close(services, window, root);
        }
    }

    /// <summary>
    /// RC rehearsal 2026-12-18 (Ubuntu 24.04, profile upgraded from 1.1.1): a named copy of Classic Dark was described
    /// as "Personal copy of ClassicDark.": the editor printed the base theme's id where the theme picker and
    /// <see cref="ThemeManager.Description"/> name the theme.
    /// </summary>
    [AvaloniaFact]
    public void A_new_named_copy_is_described_by_its_base_theme_name()
    {
        var saved = new AppSettings { Theme = "ClassicDark" };
        try
        {
            ThemeManager.ConfigureAppearance(saved.Appearance, saved.FontFamily);
            ThemeManager.Apply(saved.Theme);
            var editor = new AppearanceEditor(saved);
            var window = new Window { Width = 900, Height = 800, Content = editor.View };
            try
            {
                window.Show();
                window.UpdateLayout();
                window.GetVisualDescendants().OfType<TextBox>()
                    .Single(box => AutomationProperties.GetName(box) == "Theme copy name").Text = "QA Dark";
                window.GetVisualDescendants().OfType<Button>()
                    .Single(button => Equals(button.Content, "Create named copy"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var copy = Assert.Single(editor.Draft.NamedThemes);
                Assert.Equal("ClassicDark", copy.BaseTheme);
                Assert.Equal(copy.Id, editor.SelectedTheme);
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
                Assert.Contains("Personal copy of Classic Dark.", texts);
                Assert.DoesNotContain(texts, text => text is not null && text.Contains("ClassicDark", StringComparison.Ordinal));
            }
            finally { window.Close(); }
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply("System");
        }
    }

    [AvaloniaFact]
    public void Settings_editor_previews_a_preset_and_cancel_restores_without_changing_settings()
    {
        var saved = new AppSettings { Theme = "Classic" };
        byte[] before = JsonSerializer.SerializeToUtf8Bytes(saved, StateJsonContext.Default.AppSettings);
        try
        {
            ThemeManager.ConfigureAppearance(saved.Appearance, saved.FontFamily);
            ThemeManager.Apply(saved.Theme);
            var editor = new AppearanceEditor(saved);
            var window = new Window { Content = editor.View };
            try
            {
                window.Show();
                window.UpdateLayout();
                var theme = window.GetVisualDescendants().OfType<ComboBox>()
                    .Single(box => AutomationProperties.GetName(box) == "Desktop theme");
                theme.SelectedIndex = 1; // Classic
                var colorRole = window.GetVisualDescendants().OfType<ComboBox>()
                    .Single(box => AutomationProperties.GetName(box) == "Theme color role");
                colorRole.SelectedItem = "TextArchive";
                var hex = window.GetVisualDescendants().OfType<TextBox>()
                    .Single(box => AutomationProperties.GetName(box) == "Selected color hex value");
                hex.Text = "#FFFFFF";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.False(editor.TryGet(out LocalizedText contrastProblem, out _));
                Assert.Contains("contrast", contrastProblem, StringComparison.OrdinalIgnoreCase);
                hex.Text = "#123456";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal("Classic", editor.SelectedTheme);
                Assert.Equal("#123456", editor.Draft.PresetOverrides["Classic"]["TextArchive"]);
                Assert.Equal("#123456", ThemeManager.Current.TextArchive);
                Assert.True(editor.HasChanges);
                Assert.True(editor.TryGet(out LocalizedText problem, out _), problem);
                Assert.Equal(before, JsonSerializer.SerializeToUtf8Bytes(saved, StateJsonContext.Default.AppSettings));
                editor.Restore();
                Assert.Equal(ThemePalette.Classic.TextArchive, ThemeManager.Current.TextArchive);
                Assert.Equal(before, JsonSerializer.SerializeToUtf8Bytes(saved, StateJsonContext.Default.AppSettings));
            }
            finally { window.Close(); }
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply("System");
        }
    }

    [Fact]
    public void Every_declared_color_token_changes_only_a_palette_copy()
    {
        foreach (string token in AppearanceCustomizationPolicy.ColorTokens)
        {
            var property = typeof(ThemePalette).GetProperty(token);
            Assert.NotNull(property);
            Assert.Equal(typeof(string), property.PropertyType);
            var changed = ThemeColorOverrides.Apply(ThemePalette.Classic,
                new Dictionary<string, string> { [token] = "#123456" });
            Assert.Equal("#123456", property.GetValue(changed));
            Assert.NotEqual("#123456", property.GetValue(ThemePalette.Classic));
        }
    }

    [AvaloniaFact]
    public void Preset_and_named_copy_overrides_are_resolved_without_changing_the_shipped_base()
    {
        string before = ThemeManager.RequestedName;
        var appearance = new AppearanceCustomization
        {
            PresetOverrides = new() { ["Classic"] = new() { ["TextArchive"] = "#123456" } },
            NamedThemes = [new NamedThemeCopy
            {
                Id = "user-" + new string('a', 32), Name = "My reading theme", BaseTheme = "Classic",
                Overrides = new() { ["Panel"] = "#FAFAFA" },
            }],
        };
        try
        {
            ThemeManager.ConfigureAppearance(appearance, "");
            ThemeManager.Apply("Classic");
            Assert.Equal("#123456", ThemeManager.Current.TextArchive);
            Assert.Contains("user-" + new string('a', 32), ThemeManager.Names);
            ThemeManager.Apply(appearance.NamedThemes[0].Id);
            Assert.Equal("My reading theme", ThemeManager.DisplayName(appearance.NamedThemes[0].Id));
            Assert.Equal("#FAFAFA", ThemeManager.Current.Panel);
            Assert.Equal(ThemePalette.Classic.TextArchive, ThemeManager.Current.TextArchive);
            Assert.Equal("#FFFFFF", ThemePalette.Classic.Panel);
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(before);
        }
    }

    [AvaloniaFact]
    public void Low_contrast_custom_text_never_crashes_theme_resource_building()
    {
        string before = ThemeManager.RequestedName;
        var appearance = new AppearanceCustomization
        {
            PresetOverrides = new() { ["Classic"] = new()
            {
                ["Text"] = "#FFFFFF", ["TextMuted"] = "#FFFFFF", ["TextDim"] = "#FFFFFF",
            } },
        };
        try
        {
            ThemeManager.ConfigureAppearance(appearance, "");
            ThemeManager.Apply("Classic");
            Assert.NotNull(Avalonia.Application.Current!.FindResource("FcActionableDimText"));
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(before);
        }
    }

    [AvaloniaFact]
    public void Applied_appearance_is_a_snapshot_of_the_editable_draft()
    {
        string before = ThemeManager.RequestedName;
        var appearance = new AppearanceCustomization
        {
            PresetOverrides = new() { ["Classic"] = new() { ["TextArchive"] = "#123456" } },
        };
        try
        {
            ThemeManager.ConfigureAppearance(appearance, "");
            ThemeManager.Apply("Classic");
            appearance.PresetOverrides["Classic"]["TextArchive"] = "bad";
            ThemeManager.PlatformColorsChanged();
            Assert.Equal("#123456", ThemeManager.Current.TextArchive);
        }
        finally
        {
            ThemeManager.ConfigureAppearance(new AppearanceCustomization(), "");
            ThemeManager.Apply(before);
        }
    }

    [AvaloniaFact]
    public void Malformed_hand_edited_appearance_uses_backup_and_keeps_primary_read_only()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-appearance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Directory.CreateDirectory(paths.SettingsDirectory);
            var backup = new AppSettings();
            backup.Appearance.PresetOverrides["Classic"] = new() { ["TextArchive"] = "#123456" };
            File.WriteAllBytes(paths.SettingsFile + ".bak",
                JsonSerializer.SerializeToUtf8Bytes(backup, StateJsonContext.Default.AppSettings));
            File.WriteAllText(paths.SettingsFile,
                """{"SchemaVersion":1,"Appearance":{"SchemaVersion":1,"PresetOverrides":{"Classic":{"TextArchive":"javascript:bad"}}}}""");
            byte[] primary = File.ReadAllBytes(paths.SettingsFile);
            using (var services = AppServices.CreateForPaths(paths))
            {
                Assert.True(services.SettingsReadOnly);
                Assert.Equal("#123456", services.Settings.Appearance.PresetOverrides["Classic"]["TextArchive"]);
                Assert.NotNull(services.AppearanceWarning);
            }
            Assert.Equal(primary, File.ReadAllBytes(paths.SettingsFile));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
