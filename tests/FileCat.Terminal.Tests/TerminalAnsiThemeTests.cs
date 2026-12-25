using FileCat.Core.Localization;
using FileCat.Themes;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The ANSI theme of M-45 (spec §3.6): its dark and light tables pass the 16-color criterion on every reference palette of
/// their class, no colored role adds bold, marks stay apart from warnings and errors, a measured palette decides per index,
/// and LS_COLORS follows the safety rules of §3.8.
/// </summary>
public sealed class TerminalAnsiThemeTests
{
    private static TerminalLook Ansi(bool light, TerminalPalette? measured = null, bool windowsTerminal = false, LsColors? ls = null) =>
        TerminalLook.Build(new LookInputs
        {
            Light = light, Measured = measured, WindowsTerminal = windowsTerminal, LsColors = ls,
            Background = light ? BackgroundSource.Osc11 : BackgroundSource.Default,
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_colored_role_passes_the_criterion_on_each_reference_palette_and_adds_no_bold(bool light)
    {
        var look = Ansi(light);
        var palettes = light ? TerminalPalette.LightReferences : TerminalPalette.DarkReferences;
        foreach (var role in Enum.GetValues<TerminalRole>())
        {
            var style = look.Style(role);
            Assert.Equal(TermColorKind.Default, style.Background.Kind);
            if (style.Foreground.Kind != TermColorKind.Indexed) continue;
            // No colored role adds bold (bright indices for bold would bring back the body-text grays of Solarized).
            Assert.False(style.Bold, $"{role} is colored and bold");
            if (style.Reverse) continue;
            foreach (var palette in palettes)
            {
                var color = palette[style.Foreground.Value]!.Value;
                Assert.True(AnsiTheme.Passes(color, palette),
                    $"{role} index {style.Foreground.Value} on {palette.Name}: {ThemeColor.Contrast(color, palette.Background):0.00}:1, ΔE {ThemeColor.DeltaE(color, palette.Foreground):0.000}");
            }
        }
    }

    [Fact]
    public void The_dark_and_light_tables_name_the_colors_of_section_3_6()
    {
        var dark = Ansi(light: false);
        Assert.Equal(TermColor.Index(3), dark.Style(TerminalRole.Marked).Foreground);
        Assert.Equal(TermColor.Index(3), dark.Style(TerminalRole.Warning).Foreground);
        Assert.Equal(TermColor.Index(9), dark.Style(TerminalRole.Error).Foreground);
        Assert.Equal(TermColor.Index(2), dark.Style(TerminalRole.Success).Foreground);
        Assert.Equal(TermColor.Index(9), dark.Style(TerminalRole.TitleDestructive).Foreground);
        Assert.Equal(RoleStyle.Plain with { Bold = true }, dark.Style(TerminalRole.Folder));
        Assert.Equal(new RoleStyle(TermColor.Index(3), TermColor.Default, Reverse: true), dark.Style(TerminalRole.WarningCursor));
        Assert.Equal(RoleStyle.Plain with { Bold = true, Reverse = true }, dark.Style(TerminalRole.ErrorCursor));
        var light = Ansi(light: true);
        Assert.Equal(TermColor.Index(5), light.Style(TerminalRole.Marked).Foreground);
        Assert.Equal(RoleStyle.Plain with { Bold = true }, light.Style(TerminalRole.Warning));
        Assert.Equal(TermColor.Index(1), light.Style(TerminalRole.Error).Foreground);
        Assert.Equal(RoleStyle.Plain, light.Style(TerminalRole.Success));
        Assert.Equal(TermColor.Index(4), light.Style(TerminalRole.Folder).Foreground);
        Assert.False(light.Style(TerminalRole.Folder).Bold);
        Assert.Equal(TermColor.Index(1), light.Style(TerminalRole.TitleDestructive).Foreground);
        Assert.Equal(RoleStyle.Plain with { Bold = true, Reverse = true }, light.Style(TerminalRole.WarningCursor));
        Assert.Equal(new RoleStyle(TermColor.Index(1), TermColor.Default, Reverse: true), light.Style(TerminalRole.ErrorCursor));
        foreach (var look in new[] { dark, light })
        {
            Assert.Equal(RoleStyle.Plain with { Bold = true, Reverse = true }, look.Style(TerminalRole.CursorBar));
            Assert.Equal(RoleStyle.Plain with { Reverse = true }, look.Style(TerminalRole.ChipKey));
            Assert.Equal(RoleStyle.Plain, look.Style(TerminalRole.ChipLabel));
            Assert.Equal(RoleStyle.Plain with { Underline = true }, look.Style(TerminalRole.ColumnHeader));
            Assert.Equal(RoleStyle.Plain, look.Style(TerminalRole.Secondary));
            Assert.Equal(RoleStyle.Plain, look.Style(TerminalRole.Path));
            Assert.Equal(RoleStyle.Plain with { Bold = true }, look.Style(TerminalRole.TitleActive));
            Assert.Equal(RoleStyle.Plain, look.Style(TerminalRole.TitleTarget));
            Assert.True(look.Force16Colors);
        }
    }

    [Fact]
    public void Marks_stay_distinct_from_errors_on_every_reference_palette()
    {
        foreach (var (light, palettes) in new[] { (false, TerminalPalette.DarkReferences), (true, TerminalPalette.LightReferences) })
        {
            var look = Ansi(light);
            int mark = look.Style(TerminalRole.Marked).Foreground.Value, error = look.Style(TerminalRole.Error).Foreground.Value;
            foreach (var palette in palettes)
                Assert.True(ThemeColor.DeltaE(palette[mark]!.Value, palette[error]!.Value) >= Gates.State, $"{palette.Name}: marks against errors");
        }
        // Dark marks and warnings share yellow: the * and the ! or state tag keep them apart (the pairwise cue).
        Assert.Equal(Ansi(false).Style(TerminalRole.Marked), Ansi(false).Style(TerminalRole.Warning));
    }

    [Fact]
    public void Windows_Terminal_without_a_measured_palette_keeps_bright_blue_folders_without_bold()
    {
        var look = Ansi(light: false, windowsTerminal: true);
        Assert.Equal(new RoleStyle(TermColor.Index(12), TermColor.Default), look.Style(TerminalRole.Folder));
        // Elsewhere in the dark table folders are bold in the default foreground.
        Assert.Equal(RoleStyle.Plain with { Bold = true }, Ansi(light: false).Style(TerminalRole.Folder));
    }

    [Fact]
    public void A_measured_palette_decides_each_index_and_bright_black_where_it_passes()
    {
        // Campbell as the Windows console reports it: bright black #767676 passes 3:1 for separators but not 4.5:1 for text.
        var campbell = TerminalPalette.DarkReferences.Single(p => p.Name == "Campbell");
        var look = Ansi(light: false, measured: campbell);
        Assert.Equal(TermColor.Index(8), look.Style(TerminalRole.Separator).Foreground);
        Assert.Equal(RoleStyle.Plain, look.Style(TerminalRole.Secondary));
        // Blue fails on Campbell (2.38:1); bright blue passes (4.95:1), so folders are bright blue, without bold.
        Assert.Equal(new RoleStyle(TermColor.Index(12), TermColor.Default), look.Style(TerminalRole.Folder));
        // Red fails on legacy conhost (1.92:1): its errors take bright red.
        var conhost = TerminalPalette.DarkReferences.Single(p => p.Name == "legacy conhost");
        Assert.Equal(TermColor.Index(9), Ansi(light: false, measured: conhost).Style(TerminalRole.Error).Foreground);
        // Solarized Dark: index 8 is the background, so separators keep the default foreground.
        var solarized = TerminalPalette.DarkReferences.Single(p => p.Name == "Solarized Dark");
        Assert.Equal(RoleStyle.Plain, Ansi(light: false, measured: solarized).Style(TerminalRole.Separator));
        // A palette where no candidate passes leaves the role its non-color fallback.
        var flat = new TerminalPalette("flat", new Rgb(0, 0, 0), new Rgb(200, 200, 200), Enumerable.Repeat<Rgb?>(new Rgb(200, 200, 200), 16).ToArray());
        var none = Ansi(light: false, measured: flat);
        Assert.Equal(RoleStyle.Plain with { Bold = true }, none.Style(TerminalRole.Marked));
        Assert.Equal(RoleStyle.Plain with { Bold = true }, none.Style(TerminalRole.Warning));
        Assert.True(none.Style(TerminalRole.Error).Reverse);
        Assert.True(none.ErrorAsChip);
    }

    [Fact]
    public void Monochrome_uses_attributes_only()
    {
        var look = TerminalLook.Build(new LookInputs { Depth = new ColorDepthDetection(TerminalColorDepth.Monochrome, 2, LocalizedText.Rendered("NO_COLOR")) });
        Assert.Equal(LookKind.Monochrome, look.Kind);
        foreach (var role in Enum.GetValues<TerminalRole>())
        {
            var style = look.Style(role);
            Assert.Equal(TermColorKind.Default, style.Foreground.Kind);
            Assert.Equal(TermColorKind.Default, style.Background.Kind);
        }
        Assert.True(look.Style(TerminalRole.CursorBar).Reverse);
        Assert.True(look.Style(TerminalRole.Marked).Bold);
        Assert.True(look.Style(TerminalRole.ColumnHeader).Underline);
    }

    [Fact]
    public void Painted_themes_paint_only_at_truecolor_and_use_the_terminal_background_table_below()
    {
        var classic = new ThemeChoice("Classic", LocalizedText.Rendered("Classic"), ThemeTokens.Classic, LocalizedText.Rendered("test"));
        var truecolor = TerminalLook.Build(new LookInputs { Theme = classic, Depth = new ColorDepthDetection(TerminalColorDepth.TrueColor, 4, LocalizedText.Rendered("COLORTERM")) });
        Assert.Equal(LookKind.Painted, truecolor.Kind);
        Assert.False(truecolor.Force16Colors);
        foreach (var depth in new[] { TerminalColorDepth.Colors16, TerminalColorDepth.Colors256 })
        {
            // A light theme on a dark terminal uses the dark table, and a dark theme on a light one the light table.
            var onDark = TerminalLook.Build(new LookInputs { Theme = classic, Depth = new ColorDepthDetection(depth, 9, LocalizedText.Rendered("TERM")), Light = false });
            Assert.Equal(LookKind.Ansi, onDark.Kind);
            Assert.True(onDark.Force16Colors);
            Assert.Equal(TermColor.Index(3), onDark.Style(TerminalRole.Marked).Foreground);
            var dark = new ThemeChoice("ClassicDark", LocalizedText.Rendered("Classic Dark"), ThemeTokens.ClassicDark, LocalizedText.Rendered("test"));
            var onLight = TerminalLook.Build(new LookInputs { Theme = dark, Depth = new ColorDepthDetection(depth, 9, LocalizedText.Rendered("TERM")), Light = true });
            Assert.Equal(TermColor.Index(5), onLight.Style(TerminalRole.Marked).Foreground);
        }
    }

    [Fact]
    public void System_follows_the_terminal_background_then_the_OS_and_high_contrast_in_a_local_session()
    {
        var system = new ThemeChoice(TerminalThemes.SystemId, LocalizedText.Rendered("System"), null, LocalizedText.Rendered("test"));
        LookInputs Inputs(BackgroundSource source, bool light, SystemAppearance? os, bool local = true) =>
            new() { Theme = system, Background = source, Light = light, System = os, LocalSession = local };
        Assert.Equal("HighContrast", TerminalLook.ResolveSystem(Inputs(BackgroundSource.Osc11, true, new SystemAppearance(true, false))).Tokens.Name);
        Assert.Equal("Classic", TerminalLook.ResolveSystem(Inputs(BackgroundSource.Osc11, true, new SystemAppearance(false, true))).Tokens.Name);
        Assert.Equal("ClassicDark", TerminalLook.ResolveSystem(Inputs(BackgroundSource.ColorFgBg, false, null)).Tokens.Name);
        Assert.Equal("Classic", TerminalLook.ResolveSystem(Inputs(BackgroundSource.Default, false, new SystemAppearance(false, false))).Tokens.Name);
        Assert.Equal("ClassicDark", TerminalLook.ResolveSystem(Inputs(BackgroundSource.Default, false, null)).Tokens.Name);
        // Over SSH the OS says nothing about the terminal: neither its high contrast nor its light or dark choice.
        Assert.Equal("ClassicDark", TerminalLook.ResolveSystem(Inputs(BackgroundSource.Default, false, new SystemAppearance(true, false), local: false)).Tokens.Name);
    }

    [Fact]
    public void GNU_dircolors_defaults_follow_the_safety_rules_on_a_dark_terminal()
    {
        var ls = LsColors.Parse(LsColors.GnuDefaults);
        var dark = Ansi(light: false, ls: ls);
        RoleStyle Style(LsTypeKey type, string name, TerminalRole role) => dark.LsStyle(ls.Entries.IndexOf(ls.Match(type, name)!), role);
        // di=01;34: the person's choice, bold blue, though blue fails the criterion: no background was dropped.
        Assert.Equal(new RoleStyle(TermColor.Index(4), TermColor.Default, Bold: true), Style(LsTypeKey.Directory, "src", TerminalRole.Folder));
        // ow=34;42 lost its background and blue fails on Campbell: the folder takes its role (bold).
        Assert.Equal(dark.Style(TerminalRole.Folder), Style(LsTypeKey.OtherWritable, "w", TerminalRole.Folder));
        // tw=30;42 is black on a dark terminal: the default foreground, and with its background dropped, the folder role.
        Assert.Equal(dark.Style(TerminalRole.Folder), Style(LsTypeKey.StickyOtherWritable, "tmp", TerminalRole.Folder));
        // st=37;44: white is the default foreground's twin (ΔE below 0.105), so the folder role again.
        Assert.Equal(dark.Style(TerminalRole.Folder), Style(LsTypeKey.Sticky, "s", TerminalRole.Folder));
        // or=40;31;01 keeps red only where red passes on every dark palette; it fails on legacy conhost.
        Assert.Equal(dark.Style(TerminalRole.Link), Style(LsTypeKey.Orphan, "gone", TerminalRole.Link));
        // pi=40;33: yellow passes on every dark palette, so the FIFO keeps yellow without its background.
        Assert.Equal(new RoleStyle(TermColor.Index(3), TermColor.Default), Style(LsTypeKey.Fifo, "fifo", TerminalRole.Body));
        // *.tar=01;31 and ex=01;32 as the person's ls shows them; *~=00;90 is bright black, the default foreground on dark.
        Assert.Equal(new RoleStyle(TermColor.Index(1), TermColor.Default, Bold: true), Style(LsTypeKey.File, "a.tar", TerminalRole.Archive));
        Assert.Equal(new RoleStyle(TermColor.Index(2), TermColor.Default, Bold: true), Style(LsTypeKey.Executable, "run", TerminalRole.Program));
        Assert.Equal(RoleStyle.Plain, Style(LsTypeKey.File, "notes~", TerminalRole.Body));
        // A plain file with no matching suffix and no fi entry has no LS_COLORS entry.
        Assert.Null(ls.Match(LsTypeKey.File, "README"));
    }

    [Fact]
    public void GNU_dircolors_defaults_follow_the_safety_rules_on_a_light_terminal()
    {
        var ls = LsColors.Parse(LsColors.GnuDefaults);
        var light = Ansi(light: true, ls: ls);
        RoleStyle Style(LsTypeKey type, string name, TerminalRole role) => light.LsStyle(ls.Entries.IndexOf(ls.Match(type, name)!), role);
        // su=37;41 and st=37;44 would draw white on a light terminal: the default foreground, then the type's role.
        Assert.Equal(light.Style(TerminalRole.Program), Style(LsTypeKey.SetUid, "su", TerminalRole.Program));
        Assert.Equal(light.Style(TerminalRole.Folder), Style(LsTypeKey.Sticky, "st", TerminalRole.Folder));
        // ow=34;42: blue passes on both light palettes, so other-writable folders keep blue.
        Assert.Equal(new RoleStyle(TermColor.Index(4), TermColor.Default), Style(LsTypeKey.OtherWritable, "w", TerminalRole.Folder));
        // tw=30;42: black is the light terminal's own foreground (ΔE 0), so the folder role.
        Assert.Equal(light.Style(TerminalRole.Folder), Style(LsTypeKey.StickyOtherWritable, "tmp", TerminalRole.Folder));
    }

    [Fact]
    public void Vivid_style_256_and_24_bit_entries_keep_their_bold_and_take_the_type_role_in_ANSI()
    {
        var ls = LsColors.Parse("di=1;38;5;31:ln=38;2;255;106;193:*.md=38;5;242:ex=1;38;5;208");
        var dark = Ansi(light: false, ls: ls);
        Assert.Equal(dark.Style(TerminalRole.Folder) with { Bold = true }, dark.LsStyle(ls.Entries.IndexOf(ls.Match(LsTypeKey.Directory, "d")!), TerminalRole.Folder));
        Assert.Equal(dark.Style(TerminalRole.Link), dark.LsStyle(ls.Entries.IndexOf(ls.Match(LsTypeKey.Link, "l")!), TerminalRole.Link));
        // A dark 256-color gray never becomes index 0 or 8: the type's role (body text) instead.
        Assert.Equal(dark.Style(TerminalRole.Body), dark.LsStyle(ls.Entries.IndexOf(ls.Match(LsTypeKey.File, "a.md")!), TerminalRole.Body));
        // A painted theme shows a known color that passes its gates.
        var terminal = TerminalLook.Build(new LookInputs
        {
            Theme = new ThemeChoice("DosCommander", LocalizedText.Rendered("DOS Commander"), ThemeTokens.DosCommander, LocalizedText.Rendered("test")),
            Depth = new ColorDepthDetection(TerminalColorDepth.TrueColor, 4, LocalizedText.Rendered("COLORTERM")), LsColors = ls,
        });
        var link = terminal.LsStyle(ls.Entries.IndexOf(ls.Match(LsTypeKey.Link, "l")!), TerminalRole.Link);
        Assert.Equal(TermColor.From(new Rgb(255, 106, 193)), link.Foreground);
        // 38;5;31 is a dark blue: 1.55:1-like failures on DOS Commander's blue page give way to the folder role.
        var folder = terminal.LsStyle(ls.Entries.IndexOf(ls.Match(LsTypeKey.Directory, "d")!), TerminalRole.Folder);
        Assert.Equal(terminal.Style(TerminalRole.Folder), folder);
    }

    [Theory]
    [InlineData("01;34", 4, true, false, false)]
    [InlineData("00;90", 8, false, false, false)]
    [InlineData("40;33;01", 3, true, false, true)]
    [InlineData("38;5;208", 208, false, false, false)]
    [InlineData("3;38;5;10;48;5;1", 10, false, true, true)]
    [InlineData("1;4;5;7;31", 1, true, false, false)]
    public void LS_COLORS_reads_its_SGR_subset(string sgr, int index, bool bold, bool italic, bool background)
    {
        var entry = LsColors.ParseSgr(sgr)!;
        Assert.Equal(index, entry.Index);
        Assert.Equal(bold, entry.Bold);
        Assert.Equal(italic, entry.Italic);
        Assert.Equal(background, entry.HadBackground);
    }

    [Fact]
    public void LS_COLORS_matches_types_before_suffixes_except_fi_and_follows_case_rules()
    {
        var ls = LsColors.Parse("fi=00;37:ex=01;32:*.tar=01;31:*.JPG=01;35:*README=01;33");
        Assert.Equal(1, ls.Match(LsTypeKey.File, "x.tar")!.Index);
        Assert.Equal(1, ls.Match(LsTypeKey.File, "X.TAR")!.Index);
        Assert.Equal(5, ls.Match(LsTypeKey.File, "photo.jpg")!.Index);
        Assert.Equal(3, ls.Match(LsTypeKey.File, "README")!.Index);
        Assert.Equal(7, ls.Match(LsTypeKey.File, "plain")!.Index);
        Assert.Equal(2, ls.Match(LsTypeKey.Executable, "x.tar")!.Index);
        // Two suffixes that differ only in case make matching exact.
        var exact = LsColors.Parse("*.jpg=01;35:*.JPG=01;36");
        Assert.Equal(5, exact.Match(LsTypeKey.File, "a.jpg")!.Index);
        Assert.Equal(6, exact.Match(LsTypeKey.File, "a.JPG")!.Index);
        Assert.Null(exact.Match(LsTypeKey.File, "a.Jpg"));
        // ln=target colors links as their targets.
        Assert.True(LsColors.Parse("ln=target:di=01;34").LinkAsTarget);
    }

    [Fact]
    public void BSD_LSCOLORS_is_read_when_CLICOLOR_is_set_and_NO_COLOR_turns_both_off()
    {
        var ls = LsColors.FromEnvironment(name => name switch { "CLICOLOR" => "1", "LSCOLORS" => "Exfxcxdxbxegedabagacad", _ => null }, macOS: true)!;
        var di = ls.Match(LsTypeKey.Directory, "d")!;
        Assert.Equal(4, di.Index);
        Assert.True(di.Bold);
        Assert.Equal(5, ls.Match(LsTypeKey.Link, "l")!.Index);
        Assert.True(ls.Match(LsTypeKey.SetUid, "s")!.HadBackground);
        Assert.Null(LsColors.FromEnvironment(name => name switch { "NO_COLOR" => "1", "LS_COLORS" => "di=01;34", _ => null }, macOS: false));
        Assert.Null(LsColors.FromEnvironment(name => name == "LSCOLORS" ? "exfx" : null, macOS: true));
        Assert.NotNull(LsColors.FromEnvironment(name => name == "CLICOLOR" ? "1" : null, macOS: true));
        Assert.Null(LsColors.FromEnvironment(name => name == "CLICOLOR" ? "1" : null, macOS: false));
    }

    [Fact]
    public void Glyph_tiers_follow_the_host_the_locale_and_the_override()
    {
        Func<string, string?> Env(params (string Key, string Value)[] pairs) => name => pairs.FirstOrDefault(p => p.Key == name).Value;
        Assert.Equal(GlyphTier.Full, TerminalGlyphs.Detect(Env(("WT_SESSION", "1")), true, true, false).Tier);
        Assert.Equal(GlyphTier.Full, TerminalGlyphs.Detect(Env(("VTE_VERSION", "7600")), true, false, false).Tier);
        Assert.Equal(GlyphTier.Full, TerminalGlyphs.Detect(Env(("TERM", "xterm-kitty")), true, false, false).Tier);
        Assert.Equal(GlyphTier.Full, TerminalGlyphs.Detect(Env(("TERM_PROGRAM", "vscode")), true, false, false).Tier);
        Assert.Equal(GlyphTier.Safe, TerminalGlyphs.Detect(Env(("TERM", "linux")), true, false, false).Tier);
        Assert.Equal(GlyphTier.Safe, TerminalGlyphs.Detect(Env(), true, true, false).Tier);
        Assert.Equal(GlyphTier.Full, TerminalGlyphs.Detect(Env(), true, true, true).Tier);
        Assert.Equal(GlyphTier.Ascii, TerminalGlyphs.Detect(Env(("WT_SESSION", "1")), false, true, false).Tier);
        Assert.Equal(GlyphTier.Narrow, TerminalGlyphs.Detect(Env(("FILECAT_GLYPHS", "narrow"), ("WT_SESSION", "1")), true, true, false).Tier);
        Assert.Equal(GlyphTier.Safe, TerminalGlyphs.Detect(Env(("FILECAT_GLYPHS", "SAFE")), false, true, false).Tier);
    }

    [Fact]
    public void COLORFGBG_names_a_light_or_dark_background_or_nothing()
    {
        Assert.True(TerminalLookHost.LightBackground("0;15"));
        Assert.True(TerminalLookHost.LightBackground("0;default;7"));
        Assert.False(TerminalLookHost.LightBackground("15;0"));
        Assert.False(TerminalLookHost.LightBackground("7;8"));
        Assert.Null(TerminalLookHost.LightBackground("15;default"));
        Assert.Null(TerminalLookHost.LightBackground(null));
        Assert.Null(TerminalLookHost.LightBackground("15"));
    }

    [Fact]
    public void OSC_color_replies_are_read_as_light_or_dark()
    {
        Assert.True(TerminalEntry.LightColorReply((char)0x1B + "]11;rgb:ffff/ffff/ffff" + (char)0x1B + "\\"));
        Assert.False(TerminalEntry.LightColorReply("rgb:0000/2b2b/3636"));
        Assert.True(TerminalEntry.LightColorReply("rgba:fd/f6/e3/ff"));
        Assert.Null(TerminalEntry.LightColorReply("nothing"));
        Assert.Null(TerminalEntry.LightColorReply(null));
    }
}
