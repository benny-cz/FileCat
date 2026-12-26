using FileCat.Themes;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The role model of spec §3.3 against the computed check of §3.4: every painted theme's roles resolve to the candidates the
/// spec tabulates, nudges land on its published colors, and the gates hold for every role in every region.
/// </summary>
public sealed class TerminalThemeResolutionTests
{
    private static readonly string[] Order = ["Classic", "ClassicDark", "HighContrast", "Cyberpunk", "Psychedelic", "Steampunk", "DosCommander", "Terminal"];

    // §3.4 "How the §3.3 candidates resolve", plus its 17 December next-release contrast addendum;
    // one column per theme in Order; a value ending in "*" is a prefix.
    public static TheoryData<string, string[]> Table => new()
    {
        { "cursor bar", ["FocusBorder", "FocusBorder", "FocusBorder", "FocusBorder", "FocusBorder", "FocusBorder", "FocusBackground", "ActiveAccent"] },
        { "target title label", ["Text", "TargetAccent", "TargetAccent", "TargetAccent", "TargetAccent", "TargetAccent", "TargetAccent", "TargetAccent"] },
        { "secondary", ["TextMuted", "TextMuted", "TextDim", "TextMuted", "TextMuted", "TextMuted", "TextMuted", "TextDim"] },
        { "path and location", ["HeaderText", "Text", "Text", "Text", "Text", "Text", "HeaderText", "Text"] },
        { "marked", ["TextMarked", "TextMarked", "TextMarked", "TextMarked on MarkedBackground", "TextMarked", "TextMarked", "TextMarked", "Warning nudged #DABB74"] },
        { "warning", ["Warning", "Warning", "Warning", "Warning", "Warning", "Warning", "Warning", "Warning nudged #DABB74"] },
        { "error", ["chip", "chip", "Error", "Error", "chip", "chip", "chip", "Error nudged #E8A2A6"] },
        { "success", ["Success", "Success", "Success", "Success", "Success", "Success", "Success", "Success nudged #8FD09A"] },
        { "folder", ["marker*", "marker*", "marker*", "TextDirectory", "TextDirectory", "marker*", "TextDirectory", "TextDirectory nudged #95BCD4"] },
        { "link", ["TextLink", "TextLink", "TextLink", "TextLink", "TextLink", "TextLink", "TextLink", "TextLink nudged #95BCD4"] },
        { "archive", ["marker*", "marker*", "marker*", "marker*", "marker*", "marker*", "TextArchive", "marker*"] },
        { "program", ["TextExecutable", "TextExecutable", "marker*", "TextExecutable", "TextExecutable", "TextExecutable", "TextExecutable", "marker*"] },
        { "encrypted", ["*", "*", "*", "*", "*", "*", "*", "marker*"] },
        { "warning row under the cursor", ["Warning bar", "Warning bar", "cursor bar", "Warning bar", "Warning bar", "cursor bar", "Warning bar", "Warning bar"] },
        { "error row under the cursor", ["Error bar", "Error bar", "Error bar", "Error bar", "Error bar", "Error bar", "Error bar", "cursor bar"] },
        { "inactive marker", ["FocusInactiveBorder", "FocusInactiveBorder", "FocusInactiveBorder", "FocusInactiveBorder", "FocusInactiveBorder", "FocusInactiveBorder", "FocusInactiveBorder", "FocusInactiveBorder"] },
        { "separator", ["TextMuted", "TextMuted", "GridLine", "TextMuted", "TextMuted", "TextMuted", "GridLine", "TextDim"] },
        { "search hit", ["reverse", "SearchHit", "SearchHit", "SearchHit", "SearchHit", "SearchHit", "SearchHit", "reverse"] },
        { "changed byte", ["bold", "bold", "ChangedByte", "bold", "ChangedByte", "bold", "ChangedByte", "bold"] },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Every_painted_theme_resolves_each_role_as_section_3_4_computes(string role, string[] expected)
    {
        for (int i = 0; i < Order.Length; i++)
        {
            var theme = new PaintedTheme(ThemeTokens.Find(Order[i])!);
            string actual = Assert.Single(theme.Resolution, pair => pair.Key.DisplayName() == role).Value.Name;
            if (expected[i].EndsWith('*')) Assert.True(actual.StartsWith(expected[i][..^1], StringComparison.Ordinal), $"{Order[i]} {role}: {actual}");
            else Assert.True(expected[i] == actual, $"{Order[i]} {role}: expected {expected[i]}, got {actual}");
        }
    }

    [Fact]
    public void The_nudge_keeps_the_theme_hue_and_lands_on_the_published_colors()
    {
        var terminal = ThemeTokens.Terminal;
        var page = terminal.Flat(terminal.Panel);
        var body = ThemeColor.Opaque(terminal.Text, page);
        // Terminal's warning #D3BC8A becomes #DABB74, 0.026 ΔE away (§3.3).
        var warning = ThemeColor.Nudge(ThemeColor.ParseArgb(terminal.Warning).Color, body, page, Gates.State)!.Value;
        Assert.Equal("#DABB74", warning.Hex);
        Assert.InRange(ThemeColor.DeltaE(warning, ThemeColor.ParseArgb(terminal.Warning).Color), 0.025, 0.027);
        Assert.Equal("#E8A2A6", ThemeColor.Nudge(ThemeColor.ParseArgb(terminal.Error).Color, body, page, Gates.State)!.Value.Hex);
        Assert.Equal("#8FD09A", ThemeColor.Nudge(ThemeColor.ParseArgb(terminal.Success).Color, body, page, Gates.State)!.Value.Hex);
        Assert.Equal("#95BCD4", ThemeColor.Nudge(ThemeColor.ParseArgb(terminal.TextDirectory).Color, body, page, Gates.FileType)!.Value.Hex);
        // A color without a hue cannot be nudged: Terminal's TextMarked (chroma 0.002).
        Assert.Null(ThemeColor.Nudge(ThemeColor.ParseArgb(terminal.TextMarked).Color, body, page, Gates.State));
        // A color already apart comes back unchanged.
        var classic = ThemeTokens.Classic;
        var white = classic.Flat(classic.Panel);
        Assert.Equal(ThemeColor.ParseArgb(classic.Error).Color, ThemeColor.Nudge(ThemeColor.ParseArgb(classic.Error).Color,
            ThemeColor.ParseArgb(classic.Text).Color, white, Gates.State));
    }

    [Fact]
    public void Contrast_and_distance_reproduce_the_published_measurements()
    {
        // §3.4: body Text on Panel, and FocusBackground against the page.
        Assert.Equal(17.2, Math.Round(ThemeColor.Contrast(ThemeColor.ParseArgb("#1B1B1B").Color, Rgb.White), 1));
        var cyber = ThemeTokens.Cyberpunk;
        var cyberPage = cyber.Flat(cyber.Panel);
        Assert.Equal(15.9, Math.Round(ThemeColor.Contrast(ThemeColor.Opaque(cyber.Text, cyberPage), cyberPage), 1));
        Assert.Equal(1.45, Math.Round(ThemeColor.Contrast(ThemeColor.Opaque(cyber.FocusBackground, cyberPage), cyberPage), 2));
        // Flattening translucent tokens over Window (§3.2): Cyberpunk's Panel #F20A1812.
        Assert.Equal(ThemeColor.Opaque(new Rgb(0x0A, 0x18, 0x12), 0xF2, ThemeColor.ParseArgb(cyber.Window).Color), cyberPage);
        // Steampunk's narrowest secondary pass: TextMuted 0.107 ΔE from Text.
        var steam = ThemeTokens.Steampunk;
        var steamPage = steam.Flat(steam.Panel);
        Assert.Equal(0.107, Math.Round(ThemeColor.DeltaE(ThemeColor.Opaque(steam.TextMuted, steamPage), ThemeColor.Opaque(steam.Text, steamPage)), 3));
    }

    [Fact]
    public void Status_rows_take_the_fallback_where_a_role_fails_on_StatusBackground()
    {
        // Classic's warning #9D5D00 is 4.49:1 on its #EDEDED status rows: bold there, its color on the page.
        var classic = new PaintedTheme(ThemeTokens.Classic);
        Assert.Equal(TermColor.From(ThemeColor.ParseArgb("#9D5D00").Color), classic.Style(TerminalRole.Warning).Foreground);
        Assert.True(classic.Style(TerminalRole.Warning, TerminalRegion.Status).Bold);
        Assert.NotEqual(TermColor.From(ThemeColor.ParseArgb("#9D5D00").Color), classic.Style(TerminalRole.Warning, TerminalRegion.Status).Foreground);
        // Steampunk's error text #E0573A is 4.49:1 on #251B14: errors chip there.
        var steam = new PaintedTheme(ThemeTokens.Steampunk);
        Assert.True(steam.ErrorAsChipOnStatus);
    }

    [Fact]
    public void Every_painted_role_has_explicit_colors_and_passes_its_gate_on_both_panel_pages()
    {
        foreach (var tokens in ThemeTokens.All)
        {
            var theme = new PaintedTheme(tokens);
            foreach (var role in Enum.GetValues<TerminalRole>())
                foreach (var region in Enum.GetValues<TerminalRegion>())
                {
                    var style = theme.Style(role, region);
                    // No painted cell uses the terminal's default colors (§3.12 item 1).
                    Assert.True(style.Foreground.Kind == TermColorKind.Rgb && style.Background.Kind == TermColorKind.Rgb,
                        $"{tokens.Name} {role}@{region}: {style}");
                    if (style.Reverse) continue;
                    // Text roles reach 4.5:1 on their own background, apart from bars and rules (non-text, 3:1).
                    double contrast = ThemeColor.Contrast(style.Foreground.Rgb, style.Background.Rgb);
                    double gate = role is TerminalRole.BarFill or TerminalRole.BarTrack or TerminalRole.RuleActive or TerminalRole.RuleTarget or
                        TerminalRole.RuleDestructive or TerminalRole.Separator or TerminalRole.InactiveCursor ? Gates.NonText : Gates.Text;
                    if (role is TerminalRole.BarTrack or TerminalRole.Page or TerminalRole.KeyRow) continue;
                    Assert.True(contrast >= gate, $"{tokens.Name} {role}@{region}: {contrast:0.00}:1 ({style})");
                }
        }
    }

    [Fact]
    public void Painted_cursor_bar_is_the_only_strong_fill_other_rows_stay_below_three_to_one()
    {
        foreach (var tokens in ThemeTokens.All)
        {
            var theme = new PaintedTheme(tokens);
            var cursor = theme.Style(TerminalRole.CursorBar);
            if (!cursor.Reverse) Assert.True(ThemeColor.Contrast(cursor.Background.Rgb, theme.Page) >= Gates.Cursor, tokens.Name);
            // Marked rows and bar tracks: a row background, never near the cursor bar's strength.
            foreach (var role in new[] { TerminalRole.Marked, TerminalRole.BarTrack, TerminalRole.Status, TerminalRole.Body })
                Assert.True(ThemeColor.Contrast(theme.Style(role).Background.Rgb, theme.Page) < Gates.Cursor, $"{tokens.Name} {role}");
        }
    }

    [Fact]
    public void Pairwise_gates_keep_marks_warnings_and_errors_apart()
    {
        foreach (var tokens in ThemeTokens.All)
        {
            var theme = new PaintedTheme(tokens);
            var mark = theme.Style(TerminalRole.Marked);
            var error = theme.Style(TerminalRole.Error);
            var warning = theme.Style(TerminalRole.Warning);
            // An error shown as text keeps ΔE 0.105 from marks and warnings; otherwise it is a chip.
            if (!theme.ErrorAsChip)
            {
                Assert.True(ThemeColor.DeltaE(error.Foreground.Rgb, mark.Foreground.Rgb) >= Gates.State, tokens.Name);
                Assert.True(ThemeColor.DeltaE(error.Foreground.Rgb, warning.Foreground.Rgb) >= Gates.State || warning.Bold, tokens.Name);
            }
            // A file-type color never sits within ΔE 0.105 of the warning or error color (state before decoration).
            foreach (var (role, color) in theme.FileTypes)
            {
                if (theme.WarningColor is { } w) Assert.True(ThemeColor.DeltaE(color, w) >= Gates.State, $"{tokens.Name} {role}");
                if (theme.ErrorColor is { } e) Assert.True(ThemeColor.DeltaE(color, e) >= Gates.State, $"{tokens.Name} {role}");
            }
        }
    }
}
