using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>
/// What a cell is (spec §3.3). Pages draw text with a <see cref="FrameTone"/>; the frame maps tones, titles, the key row and
/// bars to these roles, and the active look resolves each role into colors and attributes for its theme and depth.
/// </summary>
internal enum TerminalRole
{
    /// <summary>A blank cell of the page.</summary>
    Page,
    Body,
    Secondary,
    /// <summary>Path and location lines: the panel's location row, a review's From, To and Incoming lines.</summary>
    Path,
    /// <summary>Help section headings and labels.</summary>
    Accent,
    TitleActive,
    TitleTarget,
    TitleDestructive,
    RuleActive,
    RuleTarget,
    RuleDestructive,
    /// <summary>Column labels, the only underlined interface text.</summary>
    ColumnHeader,
    CursorBar,
    /// <summary>A marked row under the cursor: the bar's colors, bold, with its <c>*</c>.</summary>
    CursorMarked,
    /// <summary>The <c>&gt;</c> marker of the inactive panel's cursor.</summary>
    InactiveCursor,
    Marked,
    Folder,
    Link,
    Archive,
    Program,
    Compressed,
    Encrypted,
    /// <summary>A name styled by an <c>LS_COLORS</c> entry (the run carries which).</summary>
    LsColor,
    ChipKey,
    ChipLabel,
    /// <summary>The key row's own background between chips.</summary>
    KeyRow,
    Status,
    PromptLabel,
    PromptText,
    PromptSelection,
    /// <summary>The insertion point of a prompt in painted themes: a cell in the accent, so a block cursor cannot hide it.</summary>
    PromptInsertion,
    FormLabel,
    FormLabelFocused,
    Warning,
    Error,
    /// <summary>An error message's wrapped lines after its first: the error color where errors are text, body text where they chip.</summary>
    ErrorContinued,
    ErrorChip,
    Success,
    WarningCursor,
    ErrorCursor,
    BarFill,
    BarTrack,
    SearchHit,
    SyntaxComment,
    SyntaxKeyword,
    SyntaxString,
    SyntaxNumber,
    SyntaxType,
    SyntaxPunctuation,
    SyntaxError,
    ChangedByte,
    Escape,
    Removed,
    Added,
    Separator,
}

/// <summary>Where a cell sits, which decides its background: the page, the target panel's page, a prompt row, the key row.</summary>
internal enum TerminalRegion { Page, TargetPage, Status, KeyRow }

/// <summary>A color a cell is drawn in: the terminal's default, one of its 16 indexed colors, or a 24-bit color.</summary>
internal readonly record struct TermColor(TermColorKind Kind, int Value)
{
    internal static readonly TermColor Default = new(TermColorKind.Default, 0);

    internal static TermColor Index(int index) => new(TermColorKind.Indexed, index);

    internal static TermColor From(Rgb color) => new(TermColorKind.Rgb, color.Packed);

    internal Rgb Rgb => Rgb.FromPacked(Value);

    public override string ToString() => Kind switch
    {
        TermColorKind.Default => "default",
        TermColorKind.Indexed => "index " + Value,
        _ => Rgb.Hex,
    };
}

internal enum TermColorKind { Default, Indexed, Rgb }

/// <summary>
/// How a role is drawn: its colors and attributes. Faint and blink are never used (spec §3.6); italic only where the person's
/// <c>LS_COLORS</c> asks for it (§3.8).
/// </summary>
internal readonly record struct RoleStyle(TermColor Foreground, TermColor Background, bool Bold = false, bool Underline = false,
    bool Reverse = false, bool Italic = false)
{
    internal static readonly RoleStyle Plain = new(TermColor.Default, TermColor.Default);

    /// <summary>A compact description for attribute snapshots: "fg/bg +bold +underline +reverse +italic".</summary>
    public override string ToString() =>
        $"{Foreground}/{Background}" + (Bold ? " +bold" : "") + (Underline ? " +underline" : "") + (Reverse ? " +reverse" : "") +
        (Italic ? " +italic" : "");

    /// <summary>The SGR parameters this style writes after a reset, as Terminal.Gui writes them (16 colors or 24-bit).</summary>
    internal string Sgr()
    {
        var parts = new List<string>();
        if (Bold) parts.Add("1");
        if (Italic) parts.Add("3");
        if (Underline) parts.Add("4");
        if (Reverse) parts.Add("7");
        static string Color(TermColor color, bool foreground) => color.Kind switch
        {
            TermColorKind.Default => foreground ? "39" : "49",
            TermColorKind.Indexed => ((color.Value < 8 ? (foreground ? 30 : 40) : (foreground ? 90 : 100)) + (color.Value & 7)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => (foreground ? "38;2;" : "48;2;") + color.Rgb.R + ";" + color.Rgb.G + ";" + color.Rgb.B,
        };
        parts.Add(Color(Foreground, true));
        parts.Add(Color(Background, false));
        return string.Join(';', parts);
    }
}
