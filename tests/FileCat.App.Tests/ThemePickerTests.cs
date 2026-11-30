using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>View → Theme…: every theme tried on FileCat itself, kept with Enter, undone with Esc.</summary>
[Collection("Shared theme state")]
public sealed class ThemePickerTests
{
    [AvaloniaFact]
    public void System_and_its_current_palette_keep_the_requested_preference_without_a_visual_change()
    {
        string before = ThemeManager.RequestedName;
        int changes = 0;
        void Changed() => changes++;
        try
        {
            ThemeManager.Apply("System");
            string resolved = ThemeManager.Current.Name;
            ThemeManager.ThemeChanged += Changed;
            ThemeManager.Apply(resolved);
            Assert.Equal(resolved, ThemeManager.RequestedName);
            ThemeManager.Apply("System");
            Assert.Equal("System", ThemeManager.RequestedName);
            Assert.Equal(0, changes);

            // A genuinely different palette must still repaint the application.
            string different = resolved == "ClassicDark" ? "Classic" : "ClassicDark";
            ThemeManager.Apply(different);
            Assert.Equal(different, ThemeManager.Current.Name);
            Assert.Equal(1, changes);
        }
        finally
        {
            ThemeManager.ThemeChanged -= Changed;
            ThemeManager.Apply(before);
        }
    }

    private static async Task Click(Window window, string text)
    {
        var ct = TestContext.Current.CancellationToken;
        for (int i = 0; i < 250 && !window.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == text && b.IsEffectivelyEnabled); i++)
            await Task.Delay(20, ct);
        window.GetVisualDescendants().OfType<Button>().Last(b => b.Content as string == text && b.IsEffectivelyVisible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task<ListBox> Picker(Window window)
    {
        for (int i = 0; i < 250; i++)
        {
            if (window.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(l => Avalonia.Automation.AutomationProperties.GetName(l) == "Themes") is { } list) return list;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException("The theme picker did not open.");
    }

    [Fact]
    public void Next_and_previous_theme_go_round_the_list_both_ways()
    {
        var names = ThemeManager.Names;
        Assert.Equal(["System", "Classic", "ClassicDark", "HighContrast", "Cyberpunk", "Psychedelic", "Steampunk", "DosCommander", "Terminal"], names);
        Assert.Equal("System", new AppSettings().Theme);
        Assert.Same(ThemePalette.Terminal, ThemePalette.All[^1]);
        Assert.True(ThemePalette.Terminal.IsDark);
        Assert.Equal(ThemeEffect.None, ThemePalette.Terminal.Effect);
        Assert.Null(ThemePalette.Terminal.IconTint);
        Assert.Equal("Terminal", ThemeManager.CycleThemeName("DosCommander", 1));
        Assert.Equal("DosCommander", ThemeManager.CycleThemeName("Terminal", -1));
        Assert.Equal(names[1], ThemeManager.CycleThemeName(names[0], 1));
        Assert.Equal(names[0], ThemeManager.CycleThemeName(names[1], -1));
        // Round the ends, and back to where it started.
        Assert.Equal(names[0], ThemeManager.CycleThemeName(names[^1], 1));
        Assert.Equal(names[^1], ThemeManager.CycleThemeName(names[0], -1));
        Assert.Equal("Cyberpunk", ThemeManager.CycleThemeName(ThemeManager.CycleThemeName("Cyberpunk", -1), 1));
        // A name it does not know (an old setting): the first theme forward, the last back.
        Assert.Equal(names[0], ThemeManager.CycleThemeName("Gone", 1));
        Assert.Equal(names[^1], ThemeManager.CycleThemeName("Gone", -1));
    }

    [Fact]
    public void Schema_one_settings_keep_previous_theme_ids_and_Terminal_and_default_to_System()
    {
        var options = StateJsonContext.Default.AppSettings;
        var defaults = Assert.IsType<AppSettings>(JsonSerializer.Deserialize("""{"SchemaVersion":1}""", options));
        Assert.Equal("System", defaults.Theme);
        foreach (string name in ThemeManager.Names)
        {
            var loaded = Assert.IsType<AppSettings>(JsonSerializer.Deserialize($$"""{"SchemaVersion":1,"Theme":"{{name}}"}""", options));
            Assert.Equal(1, loaded.SchemaVersion);
            Assert.Equal(name, loaded.Theme);
        }
    }

    [AvaloniaFact]
    public void Cycling_through_Terminal_shows_the_display_name_and_saves_the_choice()
    {
        string original = ThemeManager.RequestedName;
        var platform = ThemeManager.Platform;
        ThemeManager.Platform = () => null;
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            services.Settings.Theme = "DosCommander";
            ThemeManager.Apply("DosCommander");
            foreach (var (command, name) in new[]
            {
                (CommandIds.ThemeCycle, "Terminal"), (CommandIds.ThemeCycle, "System"),
                (CommandIds.ThemePrevious, "Terminal"), (CommandIds.ThemePrevious, "DosCommander"),
            })
            {
                vm.Execute(command);
                Assert.Equal(name, ThemeManager.RequestedName);
                Assert.StartsWith($"Theme: {ThemeManager.DisplayName(name)}.", vm.Notification);
                Assert.Equal(name, JsonFileStore.Load(services.Paths.SettingsFile, StateJsonContext.Default.AppSettings,
                    AppSettings.CurrentSchema, () => new(), out _).Theme);
            }
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
            ThemeManager.Platform = platform;
            ThemeManager.Apply(original);
        }
    }

    [Theory]
    [InlineData("#FFFF00", "#FF000000")] // High Contrast's yellow: black text
    [InlineData("#23B04A", "#FF000000")] // a bright green
    [InlineData("#0078D4", "#FFFFFFFF")] // Classic's blue: white, as Windows does
    [InlineData("#1F1235", "#FFFFFFFF")]
    public void Text_on_an_accent_is_whichever_of_black_and_white_reads_better(string accent, string text) =>
        Assert.Equal(text, ThemeManager.OnColor(accent));

    /// <summary>
    /// Every theme's primary buttons (Keep, OK, Find) and TARGET badge: their text reads on their fill (WCAG's 4.5:1 for
    /// text), and the fill keeps still where the theme's edges drift (a drifting fill passed through a yellow its white
    /// text could not be read on).
    /// </summary>
    [AvaloniaFact]
    public void Text_on_accent_fills_reads_in_every_theme_and_the_fills_never_drift()
    {
        static double Luminance(Avalonia.Media.Color c)
        {
            static double Channel(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }
        static double Contrast(Avalonia.Media.Color a, Avalonia.Media.Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }
        Avalonia.Media.IBrush Brush(string key) => Avalonia.Application.Current!.TryGetResource(key, null, out var v) && v is Avalonia.Media.IBrush b ? b : throw new KeyNotFoundException(key);
        string before = ThemeManager.Current.Name;
        try
        {
            foreach (var name in ThemeManager.Names.Where(n => n != "System"))
            {
                ThemeManager.Apply(name);
                foreach (var (fill, text, edge) in new[] { ("FcAccentFill", "FcOnAccent", "FcActiveAccent"), ("FcTargetFill", "FcOnTarget", "FcTargetAccent") })
                {
                    var fillColor = ((Avalonia.Media.ISolidColorBrush)Brush(fill)).Color;
                    var textColor = ((Avalonia.Media.ISolidColorBrush)Brush(text)).Color;
                    Assert.True(Contrast(fillColor, textColor) >= 4.5, $"{name}: {text} on {fill} is {Contrast(fillColor, textColor):0.0}:1");
                    Assert.NotSame(Brush(edge), Brush(fill));
                }
            }
        }
        finally
        {
            ThemeManager.Apply(before);
        }
    }

    [AvaloniaFact]
    public void Actionable_text_and_custom_viewer_states_meet_text_contrast_in_every_palette()
    {
        static Avalonia.Media.Color ColorOf(string key) =>
            Avalonia.Application.Current!.TryGetResource(key, null, out var value) && value is Avalonia.Media.ISolidColorBrush brush
                ? brush.Color : throw new KeyNotFoundException(key);
        string before = ThemeManager.RequestedName;
        try
        {
            // System resolves to one of these same palettes according to light, dark and
            // high-contrast settings; include the currently resolved System state as well.
            foreach (var name in ThemeManager.Names)
            {
                ThemeManager.Apply(name);
                var panel = ThemeManager.Opaque(ColorOf("FcPanel"), ColorOf("FcWindow"));
                foreach (var (foreground, background, under) in new[]
                {
                    ("FcText", "FcPanel", "FcWindow"),
                    ("FcTextMuted", "FcPanel", "FcWindow"),
                    ("FcActionableDimText", "FcPanel", "FcWindow"),
                    ("FcTextCompressed", "FcPanel", "FcWindow"),
                    ("FcTextEncrypted", "FcPanel", "FcWindow"),
                    ("FcFocusText", "FcFocusBackground", "FcPanel"),
                    ("FcOnSearchHit", "FcSearchHit", "FcPanel"),
                    ("FcOnChangedByte", "FcChangedByte", "FcPanel"),
                    ("FcOnAccent", "FcAccentFill", "FcPanel"),
                    ("FcOnDanger", "FcDangerFill", "FcPanel"),
                    ("FcOnDiffChanged", "FcDiffChangedFill", "FcPanel"),
                    ("FcOnDiffChangedCurrent", "FcDiffChangedCurrentFill", "FcPanel"),
                    ("FcOnDiffLeft", "FcDiffLeftFill", "FcPanel"),
                    ("FcOnDiffLeftCurrent", "FcDiffLeftCurrentFill", "FcPanel"),
                    ("FcOnDiffRight", "FcDiffRightFill", "FcPanel"),
                    ("FcOnDiffRightCurrent", "FcDiffRightCurrentFill", "FcPanel"),
                    ("FcOnDiffUnaligned", "FcDiffUnalignedFill", "FcPanel"),
                    ("FcOnDiffUnalignedCurrent", "FcDiffUnalignedCurrentFill", "FcPanel"),
                })
                {
                    var baseColor = under == "FcWindow" ? ColorOf(under) : panel;
                    var fill = ThemeManager.Opaque(ColorOf(background), baseColor);
                    var ink = ThemeManager.Opaque(ColorOf(foreground), fill);
                    double ratio = ThemeManager.Contrast(ink, fill);
                    Assert.True(ratio >= 4.5, $"{name}: {foreground} on {background} is {ratio:0.00}:1");
                }
                var focus = ThemeManager.Opaque(ColorOf("FcFocusBorder"), panel);
                Assert.True(ThemeManager.Contrast(focus, panel) >= 3,
                    $"{name}: focus boundary lacks 3:1 non-text contrast");
                Assert.NotSame(
                    Avalonia.Application.Current!.FindResource("FcError"),
                    Avalonia.Application.Current!.FindResource("FcDangerFill"));
            }
        }
        finally { ThemeManager.Apply(before); }
    }

    [AvaloniaFact]
    public void Danger_button_uses_the_semantic_text_and_fill_pair()
    {
        var button = new Button
        {
            Content = "Delete", Classes = { "danger" }, Width = 140, Height = 44,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var window = new Window { Content = button, Width = 240, Height = 100 };
        string before = ThemeManager.RequestedName;
        try
        {
            window.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://FileCat.App.Tests/"))
            {
                Source = new Uri("avares://FileCat/Themes/Styles.axaml"),
            });
            window.Show();
            foreach (var name in ThemeManager.Names.Where(n => n != "System"))
            {
                ThemeManager.Apply(name);
                window.CaptureRenderedFrame()?.Dispose();
                void AssertColors()
                {
                    Assert.Equal(Avalonia.Application.Current!.FindResource("FcDangerFill"), button.Background);
                    Assert.Equal(Avalonia.Application.Current!.FindResource("FcOnDanger"), button.Foreground);
                    var presenter = button.GetVisualDescendants()
                        .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                        .Single(child => child.Name == "PART_ContentPresenter");
                    Assert.Equal(button.Background, presenter.Background);
                    Assert.Equal(button.Foreground, presenter.Foreground);
                }
                AssertColors();
                var center = new Avalonia.Point(120, 50);
                window.MouseMove(center);
                Assert.True(button.IsPointerOver);
                AssertColors();
                window.MouseDown(center, Avalonia.Input.MouseButton.Left);
                AssertColors();
                window.MouseUp(center, Avalonia.Input.MouseButton.Left);
                button.Focus();
                AssertColors();
                window.MouseMove(new Avalonia.Point(4, 4));
            }
        }
        finally { window.Close(); ThemeManager.Apply(before); }
    }

    [AvaloniaFact]
    public async Task Themes_are_previewed_live_then_kept_or_undone()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            services.Settings.Theme = "Classic";
            ThemeManager.Apply("Classic");

            // Esc (Cancel) after trying two themes: the one in use comes back and nothing is saved.
            var picking = vm.ChooseThemeAsync();
            var list = await Picker(window);
            Assert.Equal(ThemeManager.Names.Count, list.ItemCount);
            list.SelectedIndex = ThemeManager.Names.ToList().IndexOf("Cyberpunk");
            Assert.Equal("Cyberpunk", ThemeManager.Current.Name);
            list.SelectedIndex = ThemeManager.Names.ToList().IndexOf("Steampunk");
            Assert.Equal("Steampunk", ThemeManager.Current.Name);
            await Click(window, "Cancel");
            await picking;
            Assert.Equal("Classic", ThemeManager.Current.Name);
            Assert.Equal("Classic", services.Settings.Theme);

            // Keep: the tried theme stays and is saved.
            picking = vm.ChooseThemeAsync();
            list = await Picker(window);
            list.SelectedIndex = ThemeManager.Names.ToList().IndexOf("Psychedelic");
            await Click(window, "Keep");
            await picking;
            Assert.Equal("Psychedelic", ThemeManager.Current.Name);
            Assert.Equal("Psychedelic", services.Settings.Theme);

            // By keyboard alone, as the picker says: arrows try, Enter keeps.
            var ct = TestContext.Current.CancellationToken;
            picking = vm.ChooseThemeAsync();
            list = await Picker(window);
            for (int i = 0; i < 100 && window.FocusManager?.GetFocusedElement() is not ListBoxItem; i++) await Task.Delay(20, ct);
            int start = list.SelectedIndex;
            window.KeyPress(Avalonia.Input.Key.Up, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.ArrowUp, null);
            for (int i = 0; i < 100 && list.SelectedIndex == start; i++) await Task.Delay(20, ct);
            string tried = ThemeManager.Names[list.SelectedIndex];
            Assert.NotEqual("Psychedelic", tried);
            Assert.Equal(tried, ThemeManager.Current.Name);
            window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
            for (int i = 0; i < 100 && !picking.IsCompleted; i++) await Task.Delay(20, ct);
            Assert.True(picking.IsCompleted, "Enter did not keep the theme.");
            Assert.Equal(tried, services.Settings.Theme);
        }
        finally
        {
            ThemeManager.Apply("Classic");
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Terminal_previews_live_without_saving_and_can_be_kept_by_keyboard_or_pointer(bool doubleClick)
    {
        string original = ThemeManager.RequestedName;
        var platform = ThemeManager.Platform;
        ThemeManager.Platform = () => null;
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        var dialogs = (OverlayDialogService)vm.Dialogs;
        try
        {
            window.Styles.Add(ThemeAudit.ProductStyles());
            services.Settings.Theme = "ClassicDark";
            services.SaveSettings();
            services.Settings.Theme = "DosCommander";
            services.Settings.ThemeAnimations = false;
            services.SaveSettings();
            ThemeManager.Apply("DosCommander");
            ThemeAnimation.SetAllowed(false);
            string path = services.Paths.SettingsFile;
            byte[] settings = File.ReadAllBytes(path), backup = File.ReadAllBytes(path + ".bak");

            var picking = vm.ChooseThemeAsync();
            var list = await Picker(window);
            var terminal = Assert.IsType<ListBoxItem>(list.Items[^1]);
            var peer = ControlAutomationPeer.CreatePeerForElement(terminal);
            Assert.Equal("Terminal", peer.GetName());
            Assert.Equal("Monospaced text, a reverse-video file cursor, and a shell-style key bar.", peer.GetHelpText());
            var ct = TestContext.Current.CancellationToken;
            for (int i = 0; i < 100 && window.FocusManager?.GetFocusedElement() is not ListBoxItem; i++) await Task.Delay(20, ct);
            Assert.IsType<ListBoxItem>(window.FocusManager?.GetFocusedElement());
            AssertChrome(flat: false);
            Press(PhysicalKey.ArrowDown);
            Assert.Same(terminal, list.SelectedItem);
            Assert.Same(ThemePalette.Terminal, ThemeManager.Current);
            AssertChrome(flat: true);
            Assert.Equal(settings, File.ReadAllBytes(path));
            Assert.Equal(backup, File.ReadAllBytes(path + ".bak"));
            Press(PhysicalKey.ArrowUp);
            Assert.Equal("DosCommander", ThemeManager.RequestedName);
            AssertChrome(flat: false);
            Press(PhysicalKey.ArrowDown);
            var animations = window.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Animate theme effects"));
            animations.IsChecked = true;
            Press(PhysicalKey.Escape);
            await picking.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal("DosCommander", ThemeManager.RequestedName);
            Assert.False(services.Settings.ThemeAnimations);
            Assert.Equal(settings, File.ReadAllBytes(path));
            Assert.Equal(backup, File.ReadAllBytes(path + ".bak"));

            picking = vm.ChooseThemeAsync();
            list = await Picker(window);
            for (int i = 0; i < 100 && window.FocusManager?.GetFocusedElement() is not ListBoxItem; i++) await Task.Delay(20, ct);
            Press(PhysicalKey.ArrowDown);
            Assert.Equal("Terminal", ThemeManager.RequestedName);
            if (doubleClick)
            {
                terminal = Assert.IsType<ListBoxItem>(list.SelectedItem);
                window.UpdateLayout();
                var point = terminal.TranslatePoint(new Point(terminal.Bounds.Width / 2, terminal.Bounds.Height / 2), window)!.Value;
                for (int i = 0; i < 2; i++)
                {
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }
            }
            else Press(PhysicalKey.Enter);
            await picking.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal("Terminal", services.Settings.Theme);
            Assert.Equal("Terminal", JsonFileStore.Load(path, StateJsonContext.Default.AppSettings,
                AppSettings.CurrentSchema, () => new(), out _).Theme);
            Assert.Equal(settings, File.ReadAllBytes(path + ".bak"));
        }
        finally
        {
            dialogs.CancelAll();
            AccessibilityTests.Close(services, window, root);
            ThemeManager.Platform = platform;
            ThemeManager.Apply(original);
            ThemeAnimation.SetAllowed(true);
        }

        void Press(PhysicalKey key)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        void AssertChrome(bool flat)
        {
            window.UpdateLayout();
            var controls = window.GetVisualDescendants().ToList();
            Assert.Equal(flat ? new CornerRadius(0) : new CornerRadius(4, 4, 0, 0),
                controls.OfType<Button>().First(button => button.Classes.Contains("tab")).CornerRadius);
            Assert.Equal(new CornerRadius(flat ? 0 : 4), controls.OfType<Border>().First(border => border.Classes.Contains("panel")).CornerRadius);
            Assert.Equal(new CornerRadius(flat ? 0 : 2), controls.OfType<Button>().First(button => button.Classes.Contains("fkey")).CornerRadius);
            Assert.Equal(new CornerRadius(flat ? 0 : 8), controls.OfType<Border>().Single(border => border.Classes.Contains("card")).CornerRadius);
            var palette = flat ? ThemePalette.Terminal : ThemePalette.DosCommander;
            Assert.Equal(new FontFamily(palette.FontFamily!), window.FontFamily);

            var legend = controls.OfType<TextBlock>().First(text => text.Classes.Contains("fkeynum"));
            Assert.Equal(flat ? "F1" : "1", string.Concat(legend.Inlines!.OfType<Run>().Select(run => run.Text)));
            Assert.Equal(flat ? Color.Parse(palette.KeyBarKey) : Colors.Transparent, ((ISolidColorBrush)legend.Background!).Color);
            var prompt = window.FindControl<TextBlock>("CommandPrompt")!;
            Assert.Equal(Color.Parse(flat ? palette.TextDirectory : palette.TextMuted), ((ISolidColorBrush)prompt.Foreground!).Color);
        }
    }
}
