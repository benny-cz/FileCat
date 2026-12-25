using FileCat.Core.Localization;
using FileCat.Terminal.Messages;
using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>How a look draws: the terminal's own colors (<c>ANSI</c>), a painted theme's 24-bit colors, or no color at all.</summary>
internal enum LookKind { Ansi, Painted, Monochrome }

/// <summary>The operating system's appearance, for <c>System</c>: high contrast, dark or light (null while unknown).</summary>
internal sealed record SystemAppearance(bool HighContrast, bool? Dark);

/// <summary>The brightness of the terminal's background.</summary>
internal enum TerminalBackground { Light, Dark }

/// <summary>Where the terminal's background brightness came from (spec §3.6): the OSC 11 reply first, then COLORFGBG, else dark.</summary>
internal enum BackgroundSource { Default, ColorFgBg, ConsoleTable, Osc11 }

/// <summary>Everything a look is built from; each answer that arrives later (OSC 11, the OS's appearance) builds a new look.</summary>
internal sealed record LookInputs
{
    internal ThemeChoice Theme { get; init; } = ThemeChoice.Ansi;
    internal ColorDepthDetection Depth { get; init; } = new(TerminalColorDepth.Colors16, 11, TerminalMsg.NoSignalText);
    internal bool Light { get; init; }
    internal BackgroundSource Background { get; init; }
    internal TerminalPalette? Measured { get; init; }
    /// <summary>Windows Terminal without a measured palette: its folder rule (spec §3.6).</summary>
    internal bool WindowsTerminal { get; init; }
    internal LsColors? LsColors { get; init; }
    internal GlyphTier Tier { get; init; } = GlyphTier.Full;
    internal LocalizedText TierReason { get; init; } = TerminalMsg.ReasonDefaultText;
    /// <summary>Whether the person chose the tier (<c>FILECAT_GLYPHS</c>) rather than FileCat for this terminal.</summary>
    internal bool TierChosen { get; init; }
    /// <summary>How right-to-left names show, and why (M-66).</summary>
    internal RightToLeftNames RightToLeft { get; init; } = RightToLeftNames.Reorder;
    internal LocalizedText RightToLeftReason { get; init; } = TerminalMsg.ReasonDefaultText;
    /// <summary>Whether the width probe found that the terminal draws East Asian Ambiguous characters wide (M-66).</summary>
    internal bool AmbiguousWide { get; init; }
    /// <summary>The OS's appearance in a local session (null over SSH or while it is still being read).</summary>
    internal SystemAppearance? System { get; init; }
    internal bool LocalSession { get; init; } = true;
}

/// <summary>
/// The resolved look the screen draws with: the theme, the depth it is drawn at, the terminal's background table, the glyph
/// tier and <c>LS_COLORS</c>, and each role's style. At 16 colors, and at 256 until FileCat writes 256 colors itself, every
/// theme uses the ANSI table of the terminal's background (spec §3.5); a painted theme paints only at truecolor.
/// </summary>
internal sealed class TerminalLook
{
    private readonly Dictionary<TerminalRole, RoleStyle>? _styles;

    private TerminalLook(LookInputs inputs, string themeId, LocalizedText themeName, LookKind kind, PaintedTheme? painted,
        Dictionary<TerminalRole, RoleStyle>? styles, List<LocalizedText> notes)
    {
        Inputs = inputs;
        ThemeId = themeId;
        ThemeName = themeName;
        Kind = kind;
        Painted = painted;
        _styles = styles;
        Notes = notes;
        ErrorAsChip = painted?.ErrorAsChip ?? styles is not null && styles[TerminalRole.Error].Reverse;
        ErrorAsChipOnStatus = painted?.ErrorAsChipOnStatus ?? ErrorAsChip;
    }

    internal LookInputs Inputs { get; }

    /// <summary>The theme the look shows: "ANSI", a theme's stable ID, or a user theme's name; System names what it chose.</summary>
    internal string ThemeId { get; }
    internal LocalizedText ThemeName { get; }
    internal LookKind Kind { get; }
    internal PaintedTheme? Painted { get; }
    internal TerminalColorDepth Depth => Inputs.Depth.Depth;
    internal bool Light => Inputs.Light;
    internal GlyphTier Tier => Inputs.Tier;
    internal LsColors? LsColors => Inputs.LsColors;
    internal bool ErrorAsChip { get; }
    internal bool ErrorAsChipOnStatus { get; }

    /// <summary>What Key capture lists about the look: the theme, the table or depth it uses, fallbacks and warnings.</summary>
    internal IReadOnlyList<LocalizedText> Notes { get; }

    /// <summary>
    /// Terminal.Gui's 16-color switch (spec §3.13): true whenever the frame uses the terminal's palette (ANSI and monochrome
    /// at every depth, every theme below truecolor), false only for a painted theme at truecolor.
    /// </summary>
    internal bool Force16Colors => Kind != LookKind.Painted;

    /// <summary>The look the screen draws with; tests keep the default, ANSI on a dark terminal at 16 colors.</summary>
    internal static TerminalLook Current { get; set; } = Build(new LookInputs());

    /// <summary>A role's style in a region.</summary>
    internal RoleStyle Style(TerminalRole role, TerminalRegion region = TerminalRegion.Page) =>
        Painted?.Style(role, region) ?? _styles![role];

    /// <summary>
    /// The style of a name an <c>LS_COLORS</c> entry colors (spec §3.8), or its type's role where the safety rules give
    /// the entry up. <paramref name="typeRole"/> is the theme's own role for the file's type.
    /// </summary>
    internal RoleStyle LsStyle(int entryIndex, TerminalRole typeRole, TerminalRegion region = TerminalRegion.Page)
    {
        var typeStyle = Style(typeRole, region);
        if (LsColors is not { } ls || entryIndex < 0 || entryIndex >= ls.Entries.Count || Kind == LookKind.Monochrome) return typeStyle;
        var entry = ls.Entries[entryIndex];
        if (Kind == LookKind.Painted && Painted is { } painted)
        {
            // Only an entry with a known color can be gated; one in indices 0-15 takes the theme's role for its type.
            Rgb? exact = entry.TrueColor ?? (entry.Index is >= 16 and <= 255 ? LsColors.Xterm256(entry.Index.Value) : null);
            return exact is { } color && painted.FileTypeColorPasses(color)
                ? typeStyle with { Foreground = TermColor.From(color), Bold = entry.Bold, Italic = entry.Italic }
                : typeStyle;
        }
        // ANSI writes only 16-color codes: a 256-color or 24-bit entry keeps its bold and takes its type's role for the color.
        if (entry.TrueColor is not null || entry.Index is >= 16)
            return typeStyle with { Bold = typeStyle.Bold || entry.Bold, Italic = entry.Italic };
        int? index = entry.Index;
        // Black on a dark terminal and white on a light one become the default foreground.
        if (index is { } i && (!Light && i is 0 or 8 || Light && i is 7 or 15)) index = null;
        // An entry whose background was dropped no longer shows what the person chose: its foreground must pass the criterion.
        if (entry.HadBackground && (index is not { } shown || !PassesAnsi(shown))) return typeStyle;
        return new RoleStyle(index is { } fg ? TermColor.Index(fg) : TermColor.Default, TermColor.Default, entry.Bold, Italic: entry.Italic);
    }

    private bool PassesAnsi(int index) => Inputs.Measured is { } measured
        ? measured[index] is { } color && AnsiTheme.Passes(color, measured)
        : AnsiTheme.PassesClass(index, Light);

    /// <summary>Builds the look for <paramref name="inputs"/>: System resolves to a theme, then the depth decides how it draws.</summary>
    internal static TerminalLook Build(LookInputs inputs)
    {
        var notes = new List<LocalizedText>();
        var choice = inputs.Theme;
        if (choice.Warning is { } warning) notes.Add(warning);
        ThemeTokens? tokens = choice.Tokens;
        string id = choice.Id;
        var name = choice.DisplayName;
        if (choice.IsSystem)
        {
            (tokens, var why) = ResolveSystem(inputs);
            id = tokens.Name;
            name = tokens.DisplayName;
            notes.Add(TerminalMsg.SystemChoseThemeText(name, why));
        }
        notes.Add(TerminalMsg.LookBackgroundText(inputs.Light ? TerminalBackground.Light : TerminalBackground.Dark,
            TerminalMsg.SourceOfBackgroundText(inputs.Background)));
        notes.Add(TerminalMsg.GlyphsText(TerminalGlyphs.Name(inputs.Tier), inputs.TierReason));
        notes.Add(inputs.AmbiguousWide ? TerminalMsg.NamesTwoCellsWideText(inputs.RightToLeft, inputs.RightToLeftReason)
            : TerminalMsg.NamesOneCellWideText(inputs.RightToLeft, inputs.RightToLeftReason));
        if (inputs.Depth.Depth == TerminalColorDepth.Monochrome)
        {
            notes.Add(TerminalMsg.MonochromeAttributesOnlyText);
            return new TerminalLook(inputs, id, name, LookKind.Monochrome, null, AnsiTheme.Monochrome(), notes);
        }
        if (tokens is not null && inputs.Depth.Depth == TerminalColorDepth.TrueColor)
        {
            var painted = new PaintedTheme(tokens);
            notes.Add(TerminalMsg.ThemePaintedAtTruecolorText(name));
            // A user theme's pairs that failed their gates are listed (spec §3.10); they fell back to its Text and an attribute.
            if (!ThemeTokens.All.Contains(tokens) && FallBacks(painted) is { Count: > 0 } fallbacks)
                notes.Add(TerminalMsg.ThemeFallbacksText(Fmt.List(fallbacks, ListKind.Plain)));
            return new TerminalLook(inputs, id, name, LookKind.Painted, painted, null, notes);
        }
        if (tokens is not null)
            notes.Add(TerminalMsg.ThemeDrawnWithAnsiTableText(name, ColorDepthDetection.Name(inputs.Depth.Depth)));
        var styles = AnsiTheme.Styles(inputs.Light, inputs.Measured, inputs.WindowsTerminal && inputs.Measured is null, notes);
        if (inputs.LsColors is not null) notes.Add(TerminalMsg.LsColorsAppliesText);
        return new TerminalLook(inputs, id, name, LookKind.Ansi, null, styles, notes);
    }

    /// <summary>The roles of a painted theme that took a fallback, as "secondary (Text)", "error (chip)".</summary>
    internal static List<LocalizedText> FallBacks(PaintedTheme painted)
    {
        var found = new List<LocalizedText>();
        foreach (var (role, result) in painted.Resolution)
            if (result.Fallback is { } fallback)
                found.Add(result.Token is { } token ? TerminalMsg.RoleFallbackYieldsText(role.DisplayName(), token)
                    : TerminalMsg.FallbackOfRoleText(fallback, role.DisplayName()));
        return found;
    }

    /// <summary>
    /// System (spec §3.7): High Contrast when the OS's high-contrast mode is on in a local session; otherwise Classic or Classic
    /// Dark from OSC 11, then COLORFGBG, then, in a local session, the OS's light or dark choice; else Classic Dark.
    /// </summary>
    internal static (ThemeTokens Tokens, LocalizedText Why) ResolveSystem(LookInputs inputs)
    {
        if (inputs.LocalSession && inputs.System is { HighContrast: true }) return (ThemeTokens.HighContrast, TerminalMsg.SystemHighContrastOnText);
        if (inputs.Background is BackgroundSource.Osc11 or BackgroundSource.ColorFgBg or BackgroundSource.ConsoleTable)
            return (inputs.Light ? ThemeTokens.Classic : ThemeTokens.ClassicDark, TerminalMsg.SourceOfBackgroundText(inputs.Background));
        if (inputs.LocalSession && inputs.System is { Dark: { } dark })
            return (dark ? ThemeTokens.ClassicDark : ThemeTokens.Classic,
                TerminalMsg.SystemSettingText(dark ? TerminalBackground.Dark : TerminalBackground.Light));
        return (ThemeTokens.ClassicDark, TerminalMsg.NothingSaidOtherwiseText);
    }
}
