using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>
/// The gates of spec §3.3. Contrast gates use the WCAG thresholds exactly; distance gates and the row gate carry a 5% margin,
/// so a value that sits on a threshold falls back.
/// </summary>
internal static class Gates
{
    internal const double Text = 4.5, NonText = 3.0, Cursor = 3.0, Row = 1.365, State = 0.105, FileType = 0.084, ApartRatio = 1.5;

    /// <summary>The secondary and path gates: ΔE 0.105 from body text, or 1.5:1 between the two colors.</summary>
    internal static bool Apart(Rgb a, Rgb b) => ThemeColor.DeltaE(a, b) >= State || ThemeColor.Contrast(a, b) >= ApartRatio;
}

/// <summary>
/// A painted theme's roles (spec §3.3), resolved once from its tokens at truecolor: each role's candidates in order, the first
/// that passes its gates on both panel pages wins, a colored candidate is nudged in chroma before the next is tried, and the
/// pairwise gates and combined states hold. <see cref="Resolution"/> names what each role resolved to, as §3.4 tabulates it.
/// </summary>
internal sealed class PaintedTheme
{
    private readonly Dictionary<TerminalRole, RoleStyle> _page = new();
    private readonly Dictionary<TerminalRole, RoleStyle> _status = new();
    private readonly Dictionary<TerminalRole, RoleStyle> _keyRow = new();

    internal ThemeTokens Tokens { get; }

    /// <summary>The page (Panel over Window), the target panel's page, the status and prompt rows, and the key row.</summary>
    internal Rgb Page { get; }
    internal Rgb TargetPage { get; }
    internal Rgb StatusPage { get; }
    internal Rgb KeyRowPage { get; }
    internal Rgb Body { get; }

    /// <summary>What each role resolved to, by the names §3.4 uses ("FocusBorder", "Warning nudged #DABB74", "chip").</summary>
    internal IReadOnlyDictionary<TerminalRole, RoleResult> Resolution => _resolution;
    private readonly Dictionary<TerminalRole, RoleResult> _resolution = [];

    /// <summary>Whether errors take their chip (on the panel pages, and on the status and prompt rows).</summary>
    internal bool ErrorAsChip { get; }
    internal bool ErrorAsChipOnStatus { get; }

    /// <summary>The resolved colors a bar is drawn in: the fill, and the track behind it.</summary>
    internal Rgb? BarFill { get; }
    internal Rgb BarTrack { get; }

    /// <summary>The cursor bar's background and text, for the composition of bars and marks on it.</summary>
    internal Rgb CursorBackground { get; }
    internal Rgb CursorText { get; }

    /// <summary>File-type colors that passed their gates, by role; a role missing here shows by its marker only.</summary>
    internal IReadOnlyDictionary<TerminalRole, Rgb> FileTypes => _fileTypes;
    private readonly Dictionary<TerminalRole, Rgb> _fileTypes = new();

    /// <summary>The resolved warning and error text colors (null where they fell back), for gating LS_COLORS entries.</summary>
    internal Rgb? WarningColor { get; }
    internal Rgb? ErrorColor { get; }

    internal PaintedTheme(ThemeTokens tokens)
    {
        Tokens = tokens;
        var window = ThemeColor.ParseArgb(tokens.Window).Color;
        Page = ThemeColor.Opaque(tokens.Panel, window);
        TargetPage = ThemeColor.Opaque(tokens.PanelInactive, window);
        StatusPage = ThemeColor.Opaque(tokens.StatusBackground, window);
        KeyRowPage = ThemeColor.Opaque(tokens.KeyBarBackground, window);
        Rgb Get(string hex) => ThemeColor.Opaque(hex, Page);
        Rgb[] pages = [Page, TargetPage];
        bool ReadsOn(Rgb color, double gate) => pages.All(page => ThemeColor.Contrast(color, page) >= gate);
        Body = Get(tokens.Text);
        var body = Body;

        // Cursor bar: the desktop's file cursor where its fill reaches 3:1 against the page, else the focus outline's color.
        bool flat = tokens.UseFlatChrome;
        var (firstBg, firstFg, firstName) = flat
            ? (Get(tokens.ActiveAccent), Get(tokens.Window), nameof(tokens.ActiveAccent))
            : (Get(tokens.FocusBackground), ThemeColor.Opaque(tokens.FocusText, Get(tokens.FocusBackground)), nameof(tokens.FocusBackground));
        var focusBorder = Get(tokens.FocusBorder);
        bool cursorReverse = false;
        if (ReadsOn(firstBg, Gates.Cursor) && ThemeColor.Contrast(firstFg, firstBg) >= Gates.Text)
        {
            CursorBackground = firstBg;
            CursorText = firstFg;
            _resolution[TerminalRole.CursorBar] = RoleResult.Of(firstName);
        }
        else if (ReadsOn(focusBorder, Gates.Cursor) && ThemeColor.Contrast(ThemeColor.OnColor(focusBorder), focusBorder) >= Gates.Text)
        {
            CursorBackground = focusBorder;
            CursorText = ThemeColor.OnColor(focusBorder);
            _resolution[TerminalRole.CursorBar] = RoleResult.Of(nameof(tokens.FocusBorder));
        }
        else
        {
            CursorBackground = body;
            CursorText = Page;
            cursorReverse = true;
            _resolution[TerminalRole.CursorBar] = RoleResult.Reverse;
        }

        // Secondary text, and path and location: they must read as text and stand apart from body text.
        Rgb? secondary = null;
        foreach (var (token, name) in new[] { (tokens.TextMuted, nameof(tokens.TextMuted)), (tokens.TextDim, nameof(tokens.TextDim)) })
        {
            var color = Get(token);
            if (!ReadsOn(color, Gates.Text) || !Gates.Apart(color, body)) continue;
            secondary = color;
            _resolution[TerminalRole.Secondary] = RoleResult.Of(name);
            break;
        }
        if (secondary is null) _resolution[TerminalRole.Secondary] = RoleResult.Text;
        var secondaryColor = secondary ?? body;
        var header = Get(tokens.HeaderText);
        bool pathColored = ReadsOn(header, Gates.Text) && Gates.Apart(header, body);
        _resolution[TerminalRole.Path] = pathColored ? RoleResult.Of(nameof(tokens.HeaderText)) : RoleResult.Text;

        // Marks: a marked row's background, else TextMarked, Warning, then Progress as text, each nudged before the next.
        Rgb? markText = null, markBackground = null;
        var markedBg = Get(tokens.MarkedBackground);
        var markedOnBg = ThemeColor.Opaque(tokens.TextMarked, markedBg);
        if (pages.All(page => ThemeColor.Contrast(markedBg, page) >= Gates.Row) &&
            ThemeColor.DeltaE(markedBg, CursorBackground) >= Gates.State && ThemeColor.Contrast(markedOnBg, markedBg) >= Gates.Text)
        {
            markText = markedOnBg;
            markBackground = markedBg;
            _resolution[TerminalRole.Marked] = RoleResult.On(nameof(tokens.TextMarked), nameof(tokens.MarkedBackground));
        }
        else
        {
            foreach (var (token, name) in new[] { (tokens.TextMarked, nameof(tokens.TextMarked)),
                         (tokens.Warning, nameof(tokens.Warning)), (tokens.Progress, nameof(tokens.Progress)) })
            {
                if (StateColor(Get(token), name) is not { } resolved) continue;
                markText = resolved.Color;
                _resolution[TerminalRole.Marked] = resolved.Result;
                break;
            }
            if (markText is null) _resolution[TerminalRole.Marked] = RoleResult.Bold;
        }
        var markColor = markText ?? body;

        // Warnings, errors and success: the state gate, nudged as needed.
        var warning = StateColor(Get(tokens.Warning), nameof(tokens.Warning));
        _resolution[TerminalRole.Warning] = warning?.Result ?? RoleResult.Bold;
        WarningColor = warning?.Color;
        var error = StateColor(Get(tokens.Error), nameof(tokens.Error));
        bool errorText = error is { } e && ThemeColor.DeltaE(e.Color, markColor) >= Gates.State &&
            (warning is null || ThemeColor.DeltaE(e.Color, warning.Value.Color) >= Gates.State);
        ErrorAsChip = !errorText;
        ErrorColor = errorText ? error!.Value.Color : null;
        _resolution[TerminalRole.Error] = errorText ? error!.Value.Result : RoleResult.Chip;
        var success = StateColor(Get(tokens.Success), nameof(tokens.Success));
        _resolution[TerminalRole.Success] = success?.Result ?? RoleResult.Text;

        (Rgb Color, RoleResult Result)? StateColor(Rgb color, string name)
        {
            if (!ReadsOn(color, Gates.Text)) return null;
            if (ThemeColor.Nudge(color, body, Page, Gates.State) is not { } nudged || !ReadsOn(nudged, Gates.Text)) return null;
            return (nudged, nudged == color ? RoleResult.Of(name) : RoleResult.Nudged(name, nudged));
        }

        // File types: each nudged to the file-type gate; a color too close to a state's yields (state before decoration).
        var stateColors = new List<Rgb>();
        if (warning is { } w) stateColors.Add(w.Color);
        if (errorText) stateColors.Add(error!.Value.Color);
        foreach (var (role, candidates) in new (TerminalRole, (string, string)[])[]
                 {
                     (TerminalRole.Folder, [(tokens.TextDirectory, nameof(tokens.TextDirectory)), (tokens.FolderIcon, nameof(tokens.FolderIcon))]),
                     (TerminalRole.Link, [(tokens.TextLink, nameof(tokens.TextLink))]),
                     (TerminalRole.Archive, [(tokens.TextArchive, nameof(tokens.TextArchive))]),
                     (TerminalRole.Program, [(tokens.TextExecutable, nameof(tokens.TextExecutable))]),
                     (TerminalRole.Compressed, [(tokens.TextCompressed, nameof(tokens.TextCompressed))]),
                     (TerminalRole.Encrypted, [(tokens.TextEncrypted, nameof(tokens.TextEncrypted))]),
                 })
        {
            var result = RoleResult.Marker;
            foreach (var (token, name) in candidates)
            {
                var color = Get(token);
                if (!ReadsOn(color, Gates.Text)) continue;
                if (ThemeColor.Nudge(color, body, Page, Gates.FileType) is not { } nudged || !ReadsOn(nudged, Gates.Text)) continue;
                if (stateColors.Any(state => ThemeColor.DeltaE(nudged, state) < Gates.State))
                {
                    result = RoleResult.Yields(name);
                    continue;
                }
                _fileTypes[role] = nudged;
                result = nudged == color ? RoleResult.Of(name) : RoleResult.Nudged(name, nudged);
                break;
            }
            _resolution[role] = result;
        }

        // Titles: the active label in bold ActiveAccent with its rule; the target title on its own page; destructive titles in the
        // error color, or a chip where errors take their chip.
        var accent = Get(tokens.ActiveAccent);
        bool accentText = ReadsOn(accent, Gates.Text), accentRule = ReadsOn(accent, Gates.NonText);
        var target = ThemeColor.Opaque(tokens.TargetAccent, TargetPage);
        bool targetLabel = ThemeColor.Contrast(target, TargetPage) >= Gates.Text, targetRule = ThemeColor.Contrast(target, TargetPage) >= Gates.NonText;
        _resolution[TerminalRole.TitleTarget] = targetLabel ? RoleResult.Of(nameof(tokens.TargetAccent)) : RoleResult.Text;
        var inactiveMarker = ThemeColor.Opaque(tokens.FocusInactiveBorder, TargetPage);
        bool inactiveBorder = ThemeColor.Contrast(inactiveMarker, TargetPage) >= Gates.NonText;
        _resolution[TerminalRole.InactiveCursor] = RoleResult.Of(inactiveBorder ? nameof(tokens.FocusInactiveBorder) : nameof(tokens.TextMuted));

        // Bars: Progress on a track of the page mixed toward Text until it passes the row gate.
        var progress = Get(tokens.Progress);
        BarFill = ReadsOn(progress, Gates.NonText) ? progress : null;
        BarTrack = Page;
        for (int step = 1; step <= 40; step++)
        {
            var mixed = ThemeColor.Mix(Page, body, step / 40.0);
            if (pages.All(page => ThemeColor.Contrast(mixed, page) >= Gates.Row)) { BarTrack = mixed; break; }
        }

        // Search hits and changed bytes: their own backgrounds where they pass the row gate and differ from the cursor bar
        // (and from each other: the changed byte gives way).
        var hit = Get(tokens.SearchHit);
        bool hitBackground = pages.All(page => ThemeColor.Contrast(hit, page) >= Gates.Row) && ThemeColor.DeltaE(hit, CursorBackground) >= Gates.State;
        var changed = Get(tokens.ChangedByte);
        bool changedBackground = pages.All(page => ThemeColor.Contrast(changed, page) >= Gates.Row) &&
            ThemeColor.DeltaE(changed, CursorBackground) >= Gates.State && (!hitBackground || ThemeColor.DeltaE(changed, hit) >= Gates.State);
        _resolution[TerminalRole.SearchHit] = hitBackground ? RoleResult.Of(nameof(tokens.SearchHit)) : RoleResult.Reverse;
        _resolution[TerminalRole.ChangedByte] = changedBackground ? RoleResult.Of(nameof(tokens.ChangedByte)) : RoleResult.Bold;

        // Separators: GridLine where it passes the non-text gate, else the secondary color.
        var grid = Get(tokens.GridLine);
        bool gridLine = ReadsOn(grid, Gates.NonText);
        _resolution[TerminalRole.Separator] = gridLine ? RoleResult.Of(nameof(tokens.GridLine)) : _resolution[TerminalRole.Secondary];

        // Warning and error rows under the cursor: a bar in their color where it reaches 3:1 and differs from the cursor bar.
        (Rgb Background, Rgb Text)? StateBar(Rgb? resolved, string token)
        {
            var bar = resolved ?? Get(token);
            var text = ThemeColor.OnColor(bar);
            return ReadsOn(bar, Gates.Cursor) && ThemeColor.DeltaE(bar, CursorBackground) >= Gates.State &&
                ThemeColor.Contrast(text, bar) >= Gates.Text ? (bar, text) : null;
        }
        var warningBar = StateBar(warning?.Color, tokens.Warning);
        var errorBar = StateBar(error?.Color, tokens.Error);
        _resolution[TerminalRole.WarningCursor] = warningBar is null ? RoleResult.CursorBar : RoleResult.Bar(nameof(tokens.Warning));
        _resolution[TerminalRole.ErrorCursor] = errorBar is null ? RoleResult.CursorBar : RoleResult.Bar(nameof(tokens.Error));

        // Key chips: KeyBarKey and KeyBarLabel on KeyBarBackground; flat chrome fills the key (Window on KeyBarKey).
        var key = ThemeColor.Opaque(tokens.KeyBarKey, KeyRowPage);
        var label = ThemeColor.Opaque(tokens.KeyBarLabel, KeyRowPage);
        var keyBarText = ThemeColor.Opaque(tokens.Text, KeyRowPage);

        // The styles, on the page.
        RoleStyle On(Rgb foreground, bool bold = false, bool underline = false) => new(TermColor.From(foreground), TermColor.From(Page), bold, underline);
        var plain = On(body);
        foreach (var role in Enum.GetValues<TerminalRole>()) _page[role] = plain;
        _page[TerminalRole.Secondary] = On(secondaryColor);
        _page[TerminalRole.Path] = On(pathColored ? header : body);
        _page[TerminalRole.Accent] = accentText ? On(accent) : On(body, bold: true);
        _page[TerminalRole.TitleActive] = On(accentText ? accent : body, bold: true);
        _page[TerminalRole.RuleActive] = On(accentRule ? accent : body);
        _page[TerminalRole.TitleTarget] = new RoleStyle(TermColor.From(targetLabel ? target : ThemeColor.Opaque(tokens.Text, TargetPage)), TermColor.From(TargetPage));
        _page[TerminalRole.RuleTarget] = new RoleStyle(TermColor.From(targetRule ? target : ThemeColor.Opaque(tokens.Text, TargetPage)), TermColor.From(TargetPage));
        var headerColumn = ReadsOn(header, Gates.Text) ? header : body;
        _page[TerminalRole.ColumnHeader] = On(headerColumn, underline: true);
        _page[TerminalRole.CursorBar] = cursorReverse ? On(body) with { Reverse = true, Bold = true }
            : new RoleStyle(TermColor.From(CursorText), TermColor.From(CursorBackground));
        _page[TerminalRole.CursorMarked] = _page[TerminalRole.CursorBar] with { Bold = true };
        _page[TerminalRole.InactiveCursor] = new RoleStyle(TermColor.From(inactiveBorder ? inactiveMarker : ThemeColor.Opaque(tokens.TextMuted, TargetPage)),
            TermColor.From(TargetPage));
        _page[TerminalRole.Marked] = markBackground is { } mb ? new RoleStyle(TermColor.From(markText!.Value), TermColor.From(mb))
            : markText is { } mt ? On(mt) : On(body, bold: true);
        foreach (var role in new[] { TerminalRole.Folder, TerminalRole.Link, TerminalRole.Archive, TerminalRole.Program,
                     TerminalRole.Compressed, TerminalRole.Encrypted })
            _page[role] = _fileTypes.TryGetValue(role, out var typed) ? On(typed) : On(body, bold: role == TerminalRole.Folder);
        _page[TerminalRole.Warning] = warning is { } wc ? On(wc.Color) : On(body, bold: true);
        var chip = ThemeColor.OnColor(Get(tokens.Error));
        var errorFill = Get(tokens.Error);
        RoleStyle errorChip = ThemeColor.Contrast(chip, errorFill) >= Gates.Text
            ? new RoleStyle(TermColor.From(chip), TermColor.From(errorFill)) : On(body) with { Reverse = true };
        _page[TerminalRole.ErrorChip] = errorChip;
        _page[TerminalRole.Error] = errorText ? On(error!.Value.Color) : errorChip;
        _page[TerminalRole.ErrorContinued] = errorText ? On(error!.Value.Color) : plain;
        _page[TerminalRole.TitleDestructive] = errorText ? On(error!.Value.Color, bold: true) : errorChip with { Bold = true };
        _page[TerminalRole.RuleDestructive] = errorText ? On(error!.Value.Color) : On(body);
        _page[TerminalRole.Success] = success is { } sc ? On(sc.Color) : plain;
        _page[TerminalRole.Removed] = errorText ? On(error!.Value.Color) : plain;
        _page[TerminalRole.Added] = success is { } added ? On(added.Color) : plain;
        _page[TerminalRole.WarningCursor] = warningBar is { } wb ? new RoleStyle(TermColor.From(wb.Text), TermColor.From(wb.Background))
            : _page[TerminalRole.CursorBar] with { Bold = true };
        _page[TerminalRole.ErrorCursor] = errorBar is { } eb ? new RoleStyle(TermColor.From(eb.Text), TermColor.From(eb.Background))
            : _page[TerminalRole.CursorBar] with { Bold = true };
        _page[TerminalRole.BarFill] = On(BarFill ?? body) with { Background = TermColor.From(BarTrack) };
        _page[TerminalRole.BarTrack] = On(body) with { Background = TermColor.From(BarTrack) };
        _page[TerminalRole.SearchHit] = hitBackground ? new RoleStyle(TermColor.From(ThemeColor.OnColor(hit)), TermColor.From(hit)) : plain with { Reverse = true };
        _page[TerminalRole.ChangedByte] = changedBackground ? new RoleStyle(TermColor.From(ThemeColor.OnColor(changed)), TermColor.From(changed))
            : plain with { Bold = true };
        _page[TerminalRole.Escape] = On(secondaryColor, underline: true);
        // Syntax is semantic and uses only colors that read on both panel pages. Custom themes inherit the same
        // fallbacks when one of their edited tokens cannot meet the text gate.
        void Syntax(TerminalRole role, string color, bool bold = false)
        {
            Rgb ink = Get(color);
            _page[role] = ReadsOn(ink, Gates.Text) ? On(ink) : On(body, bold: bold);
        }
        Syntax(TerminalRole.SyntaxComment, tokens.TextMuted);
        Syntax(TerminalRole.SyntaxKeyword, tokens.TargetAccent, bold: true);
        Syntax(TerminalRole.SyntaxString, tokens.Success);
        Syntax(TerminalRole.SyntaxNumber, tokens.Warning);
        Syntax(TerminalRole.SyntaxType, tokens.TextLink);
        Syntax(TerminalRole.SyntaxPunctuation, tokens.TextDim);
        Syntax(TerminalRole.SyntaxError, tokens.Error, bold: true);
        _page[TerminalRole.Separator] = On(gridLine ? grid : secondaryColor);
        _page[TerminalRole.FormLabelFocused] = accentText ? On(accent, bold: true) : On(body, bold: true);
        _page[TerminalRole.FormLabel] = On(secondaryColor);
        _page[TerminalRole.PromptLabel] = _page[TerminalRole.FormLabelFocused];
        _page[TerminalRole.PromptSelection] = plain with { Reverse = true };
        _page[TerminalRole.PromptInsertion] = new RoleStyle(TermColor.From(ThemeColor.OnColor(accent)), TermColor.From(accent));

        // The status and prompt rows: StatusBackground behind; a role that fails the text gate there takes its fallback there.
        var statusBody = ThemeColor.Opaque(tokens.Text, StatusPage);
        bool OnStatus(Rgb color) => ThemeColor.Contrast(color, StatusPage) >= Gates.Text;
        foreach (var (role, style) in _page)
            _status[role] = style.Background == TermColor.From(Page) ? style with { Background = TermColor.From(StatusPage) } : style;
        RoleStyle Status(Rgb color, bool bold = false) => new(TermColor.From(color), TermColor.From(StatusPage), bold);
        _status[TerminalRole.Page] = _status[TerminalRole.Body] = _status[TerminalRole.Status] = _status[TerminalRole.PromptText] = Status(statusBody);
        if (warning is { } sw && !OnStatus(sw.Color)) _status[TerminalRole.Warning] = Status(statusBody, bold: true);
        if (markText is { } smt && markBackground is null && !OnStatus(smt)) _status[TerminalRole.Marked] = Status(statusBody, bold: true);
        if (success is { } ss && !OnStatus(ss.Color)) _status[TerminalRole.Success] = Status(statusBody);
        ErrorAsChipOnStatus = ErrorAsChip || errorText && !OnStatus(error!.Value.Color);
        if (ErrorAsChipOnStatus)
        {
            _status[TerminalRole.Error] = errorChip;
            _status[TerminalRole.ErrorContinued] = Status(statusBody);
        }
        bool accentOnStatus = accentText && OnStatus(accent);
        _status[TerminalRole.PromptLabel] = _status[TerminalRole.FormLabelFocused] = Status(accentOnStatus ? accent : statusBody, bold: true);
        _status[TerminalRole.Accent] = accentOnStatus ? Status(accent) : Status(statusBody, bold: true);
        _status[TerminalRole.PromptSelection] = Status(statusBody) with { Reverse = true };

        // The key row: chips on KeyBarBackground.
        foreach (var (role, style) in _status)
            _keyRow[role] = style.Background == TermColor.From(StatusPage) ? style with { Background = TermColor.From(KeyRowPage) } : style;
        RoleStyle KeyRow(Rgb color, bool bold = false) => new(TermColor.From(color), TermColor.From(KeyRowPage), bold);
        _keyRow[TerminalRole.Page] = _keyRow[TerminalRole.KeyRow] = _keyRow[TerminalRole.Body] = KeyRow(keyBarText);
        _keyRow[TerminalRole.ChipLabel] = ThemeColor.Contrast(label, KeyRowPage) >= Gates.Text ? KeyRow(label) : KeyRow(keyBarText);
        var legend = Get(tokens.Window);
        _keyRow[TerminalRole.ChipKey] = flat && ThemeColor.Contrast(legend, key) >= Gates.Text
            ? new RoleStyle(TermColor.From(legend), TermColor.From(key))
            : !flat && ThemeColor.Contrast(key, KeyRowPage) >= Gates.Text ? KeyRow(key) : KeyRow(keyBarText) with { Reverse = true };
        if (errorText && ThemeColor.Contrast(error!.Value.Color, KeyRowPage) < Gates.Text) _keyRow[TerminalRole.Error] = errorChip;
        // Any other role that does not read on those rows' own background takes its fallback there: the row's text color,
        // bold where the role's fallback is bold (spec §3.3, "on those rows only").
        GateRegion(_status, StatusPage, statusBody);
        GateRegion(_keyRow, KeyRowPage, keyBarText);
    }

    private static void GateRegion(Dictionary<TerminalRole, RoleStyle> styles, Rgb background, Rgb text)
    {
        foreach (var role in styles.Keys.ToList())
        {
            var style = styles[role];
            if (style.Reverse || style.Background != TermColor.From(background) || role is TerminalRole.BarTrack or TerminalRole.Page or TerminalRole.KeyRow)
                continue;
            double gate = role is TerminalRole.BarFill or TerminalRole.RuleActive or TerminalRole.RuleTarget or TerminalRole.RuleDestructive or
                TerminalRole.Separator or TerminalRole.InactiveCursor ? Gates.NonText : Gates.Text;
            if (ThemeColor.Contrast(style.Foreground.Rgb, background) >= gate) continue;
            bool bold = style.Bold || role is TerminalRole.Accent or TerminalRole.TitleActive or TerminalRole.Marked or TerminalRole.Warning or
                TerminalRole.Folder or TerminalRole.PromptLabel or TerminalRole.FormLabelFocused;
            styles[role] = style with { Foreground = TermColor.From(text), Bold = bold };
        }
    }

    /// <summary>A role's style in a region; the target panel's page keeps each role's colors on PanelInactive.</summary>
    internal RoleStyle Style(TerminalRole role, TerminalRegion region = TerminalRegion.Page) => region switch
    {
        TerminalRegion.Status => _status[role],
        TerminalRegion.KeyRow => _keyRow[role],
        TerminalRegion.TargetPage => _page[role].Background == TermColor.From(Page) ? _page[role] with { Background = TermColor.From(TargetPage) } : _page[role],
        _ => _page[role],
    };

    /// <summary>Whether an exact color passes as a file-type color here (an LS_COLORS entry with a known color, spec §3.8).</summary>
    internal bool FileTypeColorPasses(Rgb color) =>
        ThemeColor.Contrast(color, Page) >= Gates.Text && ThemeColor.Contrast(color, TargetPage) >= Gates.Text &&
        ThemeColor.DeltaE(color, Body) >= Gates.FileType &&
        (WarningColor is not { } w || ThemeColor.DeltaE(color, w) >= Gates.State) &&
        (ErrorColor is not { } e || ThemeColor.DeltaE(color, e) >= Gates.State);
}
