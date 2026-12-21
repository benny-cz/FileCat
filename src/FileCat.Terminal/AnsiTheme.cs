using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>
/// A terminal's 16-color palette: its default background and foreground and indices 0-15. The reference palettes of spec
/// §3.5 check the ANSI tables; a measured one (the Windows console's own table) replaces them where it is known.
/// </summary>
internal sealed record TerminalPalette(string Name, Rgb Background, Rgb Foreground, Rgb?[] Colors)
{
    internal bool IsLight => ThemeColor.Luminance(Background) > 0.5;

    internal Rgb? this[int index] => index is >= 0 and < 16 ? Colors[index] : null;

    private static TerminalPalette Make(string name, string background, string foreground, params (int Index, string Color)[] colors)
    {
        var table = new Rgb?[16];
        foreach (var (index, color) in colors) table[index] = ThemeColor.ParseArgb(color).Color;
        return new TerminalPalette(name, ThemeColor.ParseArgb(background).Color, ThemeColor.ParseArgb(foreground).Color, table);
    }

    private static readonly (int, string)[] Xterm =
        [(0, "#000000"), (1, "#CD0000"), (2, "#00CD00"), (3, "#CDCD00"), (4, "#0000EE"), (5, "#CD00CD"), (6, "#00CDCD"), (7, "#E5E5E5"),
         (8, "#7F7F7F"), (9, "#FF0000"), (10, "#00FF00"), (11, "#FFFF00"), (12, "#5C5CFF"), (13, "#FF00FF"), (14, "#00FFFF"), (15, "#FFFFFF")];

    private static readonly (int, string)[] Solarized =
        [(0, "#073642"), (1, "#DC322F"), (2, "#859900"), (3, "#B58900"), (4, "#268BD2"), (5, "#D33682"), (6, "#2AA198"), (7, "#EEE8D5"),
         (8, "#002B36"), (9, "#CB4B16"), (10, "#586E75"), (11, "#657B83"), (12, "#839496"), (13, "#6C71C4"), (14, "#93A1A1"), (15, "#FDF6E3")];

    /// <summary>The dark reference class: Campbell, legacy conhost, Solarized Dark, Nord, and xterm in reverse video.</summary>
    internal static readonly IReadOnlyList<TerminalPalette> DarkReferences =
    [
        Make("Campbell", "#0C0C0C", "#CCCCCC", (0, "#0C0C0C"), (1, "#C50F1F"), (2, "#13A10E"), (3, "#C19C00"), (4, "#0037DA"), (5, "#881798"),
            (6, "#3A96DD"), (7, "#CCCCCC"), (8, "#767676"), (9, "#E74856"), (10, "#16C60C"), (11, "#F9F1A5"), (12, "#3B78FF"),
            (13, "#B4009E"), (14, "#61D6D6"), (15, "#F2F2F2")),
        Make("legacy conhost", "#000000", "#C0C0C0", (0, "#000000"), (1, "#800000"), (2, "#008000"), (3, "#808000"), (4, "#000080"),
            (5, "#800080"), (6, "#008080"), (7, "#C0C0C0"), (8, "#808080"), (9, "#FF0000"), (10, "#00FF00"), (11, "#FFFF00"),
            (12, "#0000FF"), (13, "#FF00FF"), (14, "#00FFFF"), (15, "#FFFFFF")),
        Make("Solarized Dark", "#002B36", "#839496", Solarized),
        Make("Nord", "#2E3440", "#D8DEE9", (0, "#3B4252"), (1, "#BF616A"), (2, "#A3BE8C"), (3, "#EBCB8B"), (4, "#81A1C1"), (5, "#B48EAD"),
            (6, "#88C0D0"), (7, "#E5E9F0"), (8, "#4C566A"), (9, "#BF616A"), (10, "#A3BE8C"), (11, "#EBCB8B"), (12, "#81A1C1"),
            (13, "#B48EAD"), (14, "#8FBCBB"), (15, "#ECEFF4")),
        Make("xterm reverse video", "#000000", "#FFFFFF", Xterm),
    ];

    /// <summary>The light reference class: xterm's default (black on white) and Solarized Light.</summary>
    internal static readonly IReadOnlyList<TerminalPalette> LightReferences =
    [
        Make("xterm default", "#FFFFFF", "#000000", Xterm),
        Make("Solarized Light", "#FDF6E3", "#657B83", Solarized),
    ];
}

/// <summary>
/// The <c>ANSI</c> theme (spec §3.6): only the terminal's own colors and attributes, so the person's scheme applies. Its dark
/// or light table follows the terminal's background; colored roles never add bold; a measured palette (the Windows console's
/// table) checks each colored role against the colors the person sees instead of the reference palettes.
/// </summary>
internal static class AnsiTheme
{
    /// <summary>The 16-color criterion of spec §3.5: 3:1 against the background and ΔE 0.105 from the default foreground.</summary>
    internal static bool Passes(Rgb color, TerminalPalette palette) =>
        ThemeColor.Contrast(color, palette.Background) >= 3.0 && ThemeColor.DeltaE(color, palette.Foreground) >= Gates.State;

    /// <summary>Whether an index passes the criterion on every reference palette of a class.</summary>
    internal static bool PassesClass(int index, bool light) =>
        (light ? TerminalPalette.LightReferences : TerminalPalette.DarkReferences)
        .All(palette => palette[index] is { } color && Passes(color, palette));

    /// <summary>The indices each colored role tries on a measured palette, the normal index before its bright twin.</summary>
    private static int[] Candidates(TerminalRole role, bool light) => role switch
    {
        TerminalRole.Folder => [4, 12],
        TerminalRole.Marked => light ? [5, 13] : [3, 11],
        TerminalRole.Warning => [3, 11],
        TerminalRole.Error => [1, 9],
        TerminalRole.Success => [2, 10],
        _ => [],
    };

    /// <summary>The ANSI look's styles: the table for the background, refined by a measured palette where there is one.</summary>
    internal static Dictionary<TerminalRole, RoleStyle> Styles(bool light, TerminalPalette? measured, bool windowsTerminal, List<string> notes)
    {
        // The colored roles first: the table's index, or what a measured palette passes, or null for the non-color fallback.
        int? marks = light ? 5 : 3, warnings = light ? null : 3, errors = light ? 1 : 9, success = light ? null : 2;
        int? folders = light ? 4 : windowsTerminal ? 12 : null;
        bool secondaryGray = false, separatorGray = false;
        if (measured is not null)
        {
            notes.Add("Palette measured: " + measured.Name + ".");
            int? Pick(TerminalRole role, params int?[] apart)
            {
                foreach (int index in Candidates(role, light))
                {
                    if (measured[index] is not { } color || !Passes(color, measured)) continue;
                    // Pairwise gate: a candidate too close to a color already taken by a state gives way.
                    if (apart.Any(other => other is { } o && measured[o] is { } taken && ThemeColor.DeltaE(color, taken) < Gates.State)) continue;
                    return index;
                }
                return null;
            }
            marks = Pick(TerminalRole.Marked);
            warnings = Pick(TerminalRole.Warning);
            errors = Pick(TerminalRole.Error, marks, warnings);
            success = Pick(TerminalRole.Success);
            folders = Pick(TerminalRole.Folder, warnings, errors);
            if (measured[8] is { } gray)
            {
                separatorGray = ThemeColor.Contrast(gray, measured.Background) >= Gates.NonText;
                secondaryGray = ThemeColor.Contrast(gray, measured.Background) >= Gates.Text && Gates.Apart(gray, measured.Foreground);
            }
        }
        var styles = new Dictionary<TerminalRole, RoleStyle>();
        RoleStyle Fg(int index, bool bold = false) => new(TermColor.Index(index), TermColor.Default, Bold: bold);
        RoleStyle Plain(bool bold = false, bool underline = false, bool reverse = false) =>
            new(TermColor.Default, TermColor.Default, bold, underline, reverse);
        foreach (var role in Enum.GetValues<TerminalRole>()) styles[role] = Plain();
        styles[TerminalRole.Accent] = Plain(bold: true);
        styles[TerminalRole.ColumnHeader] = Plain(underline: true);
        styles[TerminalRole.TitleActive] = Plain(bold: true);
        // The destructive title: bright red (dark) or red (light), the color the error role resolves to, with its "!".
        int? destructive = errors ?? (measured is null ? (light ? 1 : 9) : null);
        styles[TerminalRole.TitleDestructive] = destructive is { } d ? Fg(d) : Plain(bold: true);
        styles[TerminalRole.RuleDestructive] = destructive is { } r ? Fg(r) : Plain();
        styles[TerminalRole.CursorBar] = Plain(bold: true, reverse: true);
        styles[TerminalRole.CursorMarked] = Plain(bold: true, reverse: true);
        styles[TerminalRole.Marked] = marks is { } m ? Fg(m) : Plain(bold: true);
        styles[TerminalRole.Folder] = folders is { } f ? Fg(f) : Plain(bold: true);
        styles[TerminalRole.Warning] = warnings is { } w ? Fg(w) : Plain(bold: true);
        styles[TerminalRole.Error] = errors is { } e ? Fg(e) : Plain(reverse: true);
        styles[TerminalRole.ErrorContinued] = errors is { } ec2 ? Fg(ec2) : Plain();
        styles[TerminalRole.ErrorChip] = Plain(reverse: true);
        styles[TerminalRole.Success] = success is { } green ? Fg(green) : Plain();
        styles[TerminalRole.Removed] = errors is { } removed ? Fg(removed) : Plain();
        styles[TerminalRole.Added] = success is { } added ? Fg(added) : Plain();
        // Rows under the cursor: reverse in yellow for a dark-table warning and in red for a light-table error; otherwise
        // the cursor bar, bold, whose state tag shows the state (spec §3.6).
        styles[TerminalRole.WarningCursor] = !light && warnings is { } wc ? new RoleStyle(TermColor.Index(wc), TermColor.Default, Reverse: true)
            : Plain(bold: true, reverse: true);
        styles[TerminalRole.ErrorCursor] = light && errors is { } ec ? new RoleStyle(TermColor.Index(ec), TermColor.Default, Reverse: true)
            : Plain(bold: true, reverse: true);
        styles[TerminalRole.ChipKey] = Plain(reverse: true);
        styles[TerminalRole.PromptLabel] = Plain(bold: true);
        styles[TerminalRole.PromptSelection] = Plain(reverse: true);
        styles[TerminalRole.FormLabelFocused] = Plain(bold: true);
        styles[TerminalRole.SearchHit] = Plain(reverse: true);
        styles[TerminalRole.ChangedByte] = Plain(bold: true);
        styles[TerminalRole.Escape] = Plain(underline: true);
        styles[TerminalRole.Secondary] = secondaryGray ? Fg(8) : Plain();
        styles[TerminalRole.SyntaxComment] = styles[TerminalRole.Secondary];
        styles[TerminalRole.SyntaxKeyword] = styles[TerminalRole.Accent];
        styles[TerminalRole.SyntaxString] = styles[TerminalRole.Success];
        styles[TerminalRole.SyntaxNumber] = styles[TerminalRole.Warning];
        styles[TerminalRole.SyntaxType] = styles[TerminalRole.Folder];
        styles[TerminalRole.SyntaxPunctuation] = Plain();
        styles[TerminalRole.SyntaxError] = styles[TerminalRole.Error];
        styles[TerminalRole.Separator] = separatorGray ? Fg(8) : Plain();
        notes.Add($"ANSI {(light ? "light" : "dark")} table" + (windowsTerminal && !light && measured is null
            ? "; folders in bright blue (Windows Terminal without a measured palette)." : "."));
        return styles;
    }

    /// <summary>Monochrome (NO_COLOR): no color at all; every role takes its attribute fallback (spec §3.3).</summary>
    internal static Dictionary<TerminalRole, RoleStyle> Monochrome()
    {
        var styles = new Dictionary<TerminalRole, RoleStyle>();
        foreach (var role in Enum.GetValues<TerminalRole>()) styles[role] = RoleStyle.Plain;
        var bold = RoleStyle.Plain with { Bold = true };
        var reverse = RoleStyle.Plain with { Reverse = true };
        var bar = RoleStyle.Plain with { Bold = true, Reverse = true };
        foreach (var role in new[] { TerminalRole.Accent, TerminalRole.TitleActive, TerminalRole.TitleDestructive, TerminalRole.Marked,
                     TerminalRole.Folder, TerminalRole.Warning, TerminalRole.PromptLabel, TerminalRole.FormLabelFocused, TerminalRole.ChangedByte })
            styles[role] = bold;
        foreach (var role in new[] { TerminalRole.CursorBar, TerminalRole.CursorMarked, TerminalRole.WarningCursor, TerminalRole.ErrorCursor })
            styles[role] = bar;
        foreach (var role in new[] { TerminalRole.ChipKey, TerminalRole.ErrorChip, TerminalRole.Error, TerminalRole.PromptSelection, TerminalRole.SearchHit })
            styles[role] = reverse;
        styles[TerminalRole.ColumnHeader] = RoleStyle.Plain with { Underline = true };
        styles[TerminalRole.Escape] = RoleStyle.Plain with { Underline = true };
        return styles;
    }
}
