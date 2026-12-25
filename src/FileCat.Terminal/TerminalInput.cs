using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// How a key arrives as typed text or as Backspace, whatever the keyboard layout and the terminal's key encoding (H-06,
/// H-14, H-15).
/// </summary>
internal static class TerminalInput
{
    /// <summary>
    /// Whether the terminal reports keys through the kitty keyboard protocol. Without it Ctrl+Backspace arrives as the
    /// byte a Backspace key set to send ^H sends (H-14), so it counts as Backspace.
    /// </summary>
    internal static bool KittyKeyboard { get; set; }

    /// <summary>
    /// Whether <paramref name="key"/> delivers <paramref name="text"/> as typed text: with no modifier or with Shift; on
    /// Windows also with Ctrl+Alt (AltGr), as the desktop treats it (a Czech "@", "\" or "["), and with Alt when the
    /// character is neither an ASCII letter nor a digit. Terminal.Gui gives a key with Ctrl or Alt text only from the kitty
    /// keyboard protocol's associated text, so those two cases arise only there (CSI 118;7;64 u is AltGr+V typing "@").
    /// Without it an AltGr character arrives unmodified, and an AltGr character sent with an Esc prefix never arrives: the
    /// toolkit swallows ESC followed by punctuation (H-15's open case). No Alt+letter or Alt+digit command is taken for text.
    /// </summary>
    internal static bool IsTypedText(KeyChord key, string? text) => IsTypedText(key, text, OperatingSystem.IsWindows());

    internal static bool IsTypedText(KeyChord key, string? text, bool windows)
    {
        if (string.IsNullOrEmpty(text) || text.Any(char.IsControl)) return false;
        var mods = key.Mods & ~KeyMods.Shift;
        if (mods == KeyMods.None) return true;
        if (!windows) return false;
        if (mods == (KeyMods.Ctrl | KeyMods.Alt)) return true;
        return mods == KeyMods.Alt && !text.All(char.IsAsciiLetterOrDigit);
    }

    /// <summary>Whether a key typed exactly <paramref name="character"/>: a plain-key command, by the character produced (H-15).</summary>
    internal static bool Produces(KeyChord key, string? text, string character) =>
        string.Equals(text, character, StringComparison.Ordinal) && IsTypedText(key, text);

    /// <summary>
    /// Whether a key typed this letter in this case (M-35, M-47): the character produced decides, so Caps Lock counts; a
    /// chord that carries no text (a remapped key, a test's) counts Shift as the capital.
    /// </summary>
    internal static bool TypesLetter(KeyChord key, string? text, char letter)
    {
        if (!string.IsNullOrEmpty(text)) return text.Length == 1 && text[0] == letter && IsTypedText(key, text);
        return key == new KeyChord(char.ToUpperInvariant(letter).ToString(), char.IsUpper(letter) ? KeyMods.Shift : KeyMods.None);
    }

    /// <summary>
    /// The Latin letter on the key that typed a letter of another script (its layout twin), or null. The keyboard layout of
    /// FileCat's own language decides first, then those of the other languages in the order of the language list: a Russian
    /// keyboard works in an English FileCat. Digits and punctuation have no twin, since they are commands of their own.
    /// </summary>
    internal static char? LayoutTwin(char typed)
    {
        if (char.IsAscii(typed)) return null;
        if (Loc.Language.LatinLetterOf(typed) is { } own) return own;
        foreach (var language in LanguageRegistry.Shipped)
            if (language.LatinLetterOf(typed) is { } other) return other;
        return null;
    }

    /// <summary>Backspace, and Ctrl+Backspace while the kitty keyboard protocol is off (H-14).</summary>
    internal static bool IsBackspace(KeyChord key) =>
        key == new KeyChord("Back", KeyMods.None) || !KittyKeyboard && key == new KeyChord("Back", KeyMods.Ctrl);
}

/// <summary>
/// A masked one-line secret (H-06), one helper for every password prompt: Backspace erases one character, Ctrl+U clears,
/// and text typed with no modifier, Shift or AltGr (H-15) or pasted as one line is appended. Its characters live in one
/// fixed buffer that is zeroed whenever it is cleared.
/// </summary>
internal sealed class TerminalSecretField
{
    internal const int Capacity = 1024;
    private readonly char[] _chars = new char[Capacity];

    internal enum Outcome { Unhandled, Changed, Refused }

    internal int Length { get; private set; }

    internal ReadOnlySpan<char> Span => _chars.AsSpan(0, Length);

    internal Outcome Key(KeyChord key, string? text)
    {
        if (TerminalInput.IsBackspace(key))
        {
            if (Length > 0) _chars[--Length] = '\0';
            return Outcome.Changed;
        }
        if (key == new KeyChord("U", KeyMods.Ctrl)) { Clear(); return Outcome.Changed; }
        if (TerminalInput.IsTypedText(key, text)) return Append(text!) ? Outcome.Changed : Outcome.Refused;
        return Outcome.Unhandled;
    }

    /// <summary>Appends one line; false, with nothing appended, when it holds a control character or would pass the capacity.</summary>
    internal bool Append(string value)
    {
        if (value.Any(char.IsControl) || value.Length > Capacity - Length) return false;
        value.AsSpan().CopyTo(_chars.AsSpan(Length));
        Length += value.Length;
        return true;
    }

    internal void Clear()
    {
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(_chars.AsSpan()));
        Length = 0;
    }
}
