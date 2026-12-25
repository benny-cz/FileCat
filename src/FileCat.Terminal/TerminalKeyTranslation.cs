using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace FileCat.Terminal;

/// <summary>Terminal.Gui keys as FileCat key chords plus the text a key types.</summary>
internal static class TerminalKeyTranslation
{
    private const KeyCode Modifiers = KeyCode.ShiftMask | KeyCode.CtrlMask | KeyCode.AltMask;

    /// <summary>
    /// <see cref="KeyCode"/> is a flags enum, so a character's code can also read as a combination of named keys: '-' (45)
    /// is Enter|Space, ';' (59) Esc|Space, '(' Backspace|Space, ')' Tab|Space and ',' Clear|Space. A chord's name therefore
    /// comes only from an exact special-key value or from the typed character, never from the enum's text.
    /// </summary>
    internal static (KeyChord Chord, string? Text) Translate(Key key)
    {
        var mods = (key.IsCtrl ? KeyMods.Ctrl : KeyMods.None) |
                   (key.IsAlt ? KeyMods.Alt : KeyMods.None) |
                   (key.IsShift ? KeyMods.Shift : KeyMods.None);
        string? text = key.AsGrapheme;
        // Several characters at once, from an input method or a key that types two, are one text too.
        if (text.Length == 0) text = key.AssociatedText;
        if (text is { Length: > 0 } && (char.IsControl(text[0]) || text[0] == '\0')) text = null;
        uint code = (uint)(key.KeyCode & ~Modifiers);
        return (new(NameOf(code, text), mods), text);
    }

    /// <summary>A key's name in a chord: from an exact special-key value, or from the character it typed.</summary>
    [return: Technical]
    private static string NameOf(uint code, string? text)
    {
        if (text == " ") return "Space";
        if (text is { Length: 1 } && char.IsAsciiLetter(text[0])) return char.ToUpperInvariant(text[0]).ToString();
        return code switch
        {
            // Text that no key made (an input method, a dead key, Option on a Mac) is named by the text, below.
            (uint)KeyCode.Null when text is not { Length: > 0 } => "None",
            (uint)KeyCode.Backspace => "Back",
            (uint)KeyCode.Tab => "Tab",
            (uint)KeyCode.Clear => "Clear",
            (uint)KeyCode.Enter => "Enter",
            (uint)KeyCode.Esc => "Escape",
            (uint)KeyCode.Space => "Space",
            (uint)KeyCode.CursorUp => "Up",
            (uint)KeyCode.CursorDown => "Down",
            (uint)KeyCode.CursorLeft => "Left",
            (uint)KeyCode.CursorRight => "Right",
            (uint)KeyCode.PageUp => "PageUp",
            (uint)KeyCode.PageDown => "PageDown",
            (uint)KeyCode.Home => "Home",
            (uint)KeyCode.End => "End",
            (uint)KeyCode.Insert => "Insert",
            (uint)KeyCode.Delete => "Delete",
            (uint)KeyCode.PrintScreen => "PrintScreen",
            >= (uint)KeyCode.F1 and <= (uint)KeyCode.F24 => "F" + (code - (uint)KeyCode.F1 + 1).ToString(CultureInfo.InvariantCulture),
            >= 'A' and <= 'Z' => ((char)code).ToString(),
            >= 'a' and <= 'z' => ((char)(code - 32)).ToString(),
            >= '0' and <= '9' => "D" + (char)code,
            _ when text is { Length: > 0 } => text,
            // Keys that type nothing and that the kitty protocol numbers in the private use area (LegacyKeyPattern): Menu
            // has its desktop name, which opens the Actions menu; Key capture shows the others by name or number.
            57363 => "Apps",
            57362 => "Pause",
            >= 0xE000 and <= 0xF8FF => "Key" + code.ToString("X", CultureInfo.InvariantCulture),
            < 0x110000 and not (>= 0xD800 and <= 0xDFFF) when code >= 0x20 => char.ConvertFromUtf32((int)code),
            _ => "Key" + code.ToString("X", CultureInfo.InvariantCulture),
        };
    }
}
