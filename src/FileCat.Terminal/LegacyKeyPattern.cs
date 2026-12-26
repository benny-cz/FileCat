using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using FileCat.Core.Localization;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace FileCat.Terminal;

/// <summary>
/// Terminal.Gui 2.6.0 throws NullReferenceException for a <c>CSI n ~</c> key it does not map, and the exception ended the
/// session. urxvt sends 7~/8~ for Home/End; rxvt, PuTTY and the Linux console send 25~ to 34~ for Shift+F3 to Shift+F10
/// (the VT220 F13 to F20 codes); rxvt marks Shift, Ctrl or both with a <c>$</c>, <c>^</c> or <c>@</c> suffix. This pattern
/// is placed ahead of the toolkit's own and decodes those; any other unmapped code becomes an ignored empty key.
/// It also reads the numpad of a terminal in keypad mode (<see cref="KeypadKey"/>).
/// <see cref="Install(IAnsiResponseParser, X10MouseReportFilter?)"/> also adds <see cref="KittyPrivateUsePattern"/>, and puts
/// <see cref="MouseReportWatch"/> in front of the parser's held characters, which marks X10 mouse reports for
/// <see cref="X10MouseReportFilter"/>.
/// The pinned toolkit keeps its pattern list and that store in private fields, so Install reports whether it could put
/// all of them in place; a test fails if a toolkit update moves them.
/// </summary>
internal sealed partial class LegacyKeyPattern : AnsiKeyboardParserPattern
{
    /// <summary>The prefix of an X10 mouse report; its three report bytes follow as plain characters.</summary>
    [Technical]
    internal static readonly string X10MousePrefix = (char)0x1B + "[M";

    /// <summary>
    /// Alt+. where Alt arrives as an Esc prefix (I-07): the toolkit's Alt pattern takes letters, digits, _ and controls
    /// only, and swallowed it. No reply FileCat asks for at startup is these two bytes.
    /// </summary>
    internal static readonly string AltPeriod = (char)0x1B + ".";

    // Codes the toolkit's own CSI pattern decodes (with or without modifiers): Home, Insert, Delete, End, PgUp, PgDn, F1-F12.
    private static readonly HashSet<int> ToolkitCodes = [1, 2, 3, 4, 5, 6, 11, 12, 13, 14, 15, 17, 18, 19, 20, 21, 23, 24];

    [GeneratedRegex(@"^\u001b\[(\d{1,5})(?:;(\d{1,3}(?::\d)?))?([~$^@])$", RegexOptions.CultureInvariant)]
    private static partial Regex Sequence();

    public override bool IsMatch(string? input)
    {
        if (input == X10MousePrefix || input == AltPeriod) return true;
        if (input is null) return false;
        if (KeypadKey(input) is not null) return true;
        if (Sequence().Match(input) is not { Success: true } match) return false;
        return match.Groups[3].Value != "~" || !ToolkitCodes.Contains(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    protected override Key? GetKeyImpl(string? input)
    {
        // Where the parser asks the key patterns for an X10 prefix (mouse input off), an empty key, which the host drops:
        // MouseReportWatch marked the report when the parser came to hold the prefix, so it is not marked twice.
        if (input == X10MousePrefix) return Key.Empty;
        if (input == AltPeriod) return new Key('.').WithAlt;
        if (input is null) return Key.Empty;
        if (KeypadKey(input) is { } keypad) return keypad;
        if (Sequence().Match(input) is not { Success: true } match) return Key.Empty;
        int code = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        Key? key = Decode(code);
        if (key is null) return Key.Empty;
        key = match.Groups[3].Value switch
        {
            "$" => key.WithShift,
            "^" => key.WithCtrl,
            "@" => key.WithCtrl.WithShift,
            _ => key,
        };
        if (match.Groups[2].Success) key = ApplyModifiersAndEventType(match.Groups[2].Value, key) ?? Key.Empty;
        return key;
    }

    /// <summary>
    /// The key for a code, after rxvt and the VT220: null when the code names no key FileCat knows. The mouse's Back and
    /// Forward buttons read as two private codes (<see cref="MouseReportWatch"/>) and move as Alt+Left and Alt+Right do;
    /// numpad Enter and numpad - of a terminal in keypad mode read as two more.
    /// </summary>
    internal static Key? Decode(int code) => code switch
    {
        MouseReportWatch.BackCode => Key.CursorLeft.WithAlt,
        MouseReportWatch.ForwardCode => Key.CursorRight.WithAlt,
        MouseReportWatch.NumpadEnterCode => Key.Enter,
        MouseReportWatch.NumpadMinusCode => new Key('-'),
        1 or 7 => Key.Home,
        2 => Key.InsertChar,
        3 => Key.Delete,
        4 or 8 => Key.End,
        5 => Key.PageUp,
        6 => Key.PageDown,
        11 => Key.F1, 12 => Key.F2, 13 => Key.F3, 14 => Key.F4, 15 => Key.F5,
        17 => Key.F6, 18 => Key.F7, 19 => Key.F8, 20 => Key.F9, 21 => Key.F10, 23 => Key.F11, 24 => Key.F12,
        25 => Key.F3.WithShift, 26 => Key.F4.WithShift, 28 => Key.F5.WithShift, 29 => Key.F6.WithShift,
        31 => Key.F7.WithShift, 32 => Key.F8.WithShift, 33 => Key.F9.WithShift, 34 => Key.F10.WithShift,
        KittyPrivateUsePattern.Clear => Key.Clear,
        _ => null,
    };

    /// <summary>
    /// The main key that a numpad key doubles in a terminal in keypad mode (DECKPAM), which sends SS3 and a letter: X is =
    /// and j to y are * + , - . / and 0 to 9. The toolkit dropped most of them and read t, numpad 4, as F5. M, Enter, and m,
    /// the minus, come through <see cref="MouseReportWatch"/>. <see cref="TerminalModes.NumericKeypad"/> turns the mode off,
    /// so all of these are for a terminal that is left in it. The toolkit matches O too, which is no key (Alt+Shift+O and an O
    /// right after it), and threw there: ignored.
    /// </summary>
    private static Key? KeypadKey(string input) => input switch
    {
        [(char)0x1B, 'O', 'X'] => new Key('='),
        [(char)0x1B, 'O', 'O'] => Key.Empty,
        [(char)0x1B, 'O', >= 'j' and <= 'y' and var letter] => new Key((char)(letter - 'j' + '*')),
        _ => null,
    };

    /// <summary>
    /// Put the pattern first in a running application's input parser, and the X10 report watch in front of its held
    /// characters, marking reports in <paramref name="mouseReports"/>.
    /// </summary>
    internal static bool Install(IApplication application, X10MouseReportFilter? mouseReports = null)
    {
        try { return application.Driver?.GetInputProcessor()?.GetParser() is { } parser && Install(parser, mouseReports); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or MemberAccessException) { return false; }
    }

    internal static bool Install(IAnsiResponseParser parser, X10MouseReportFilter? mouseReports = null)
    {
        // The toolkit's internal parser classes each declare a keyboard parser field; patch every one in the hierarchy.
        bool installed = false;
        foreach (var keyboard in KeyboardParsers(parser))
            installed = Install(keyboard) || installed;
        return installed && KeyboardParsers(parser).All(keyboard => keyboard.IsKeyboard("\u001b[25~", false) is LegacyKeyPattern &&
            keyboard.IsKeyboard("\u001b[57414u", false) is KittyPrivateUsePattern) && MouseReportWatch.Install(parser, mouseReports);
    }

    internal static IEnumerable<AnsiKeyboardParser> KeyboardParsers(IAnsiResponseParser parser)
    {
        for (var type = parser.GetType(); type is not null; type = type.BaseType)
            if (type.GetField("_keyboardParser", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    ?.GetValue(parser) is AnsiKeyboardParser keyboard)
                yield return keyboard;
    }

    internal static bool Install(AnsiKeyboardParser keyboard)
    {
        var field = typeof(AnsiKeyboardParser).GetField("_patterns", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(keyboard) is not List<AnsiKeyboardParserPattern> patterns) return false;
        patterns.RemoveAll(pattern => pattern is LegacyKeyPattern or KittyPrivateUsePattern);
        patterns.InsertRange(0, [new LegacyKeyPattern(), new KittyPrivateUsePattern()]);
        return true;
    }
}
