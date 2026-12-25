using System.Globalization;
using System.Text.RegularExpressions;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace FileCat.Terminal;

/// <summary>
/// The keys that the kitty keyboard protocol numbers in Unicode's private use area, U+E000 to U+F8FF. Terminal.Gui 2.6.0
/// knows some of the numbers and passes any other on as the character of that number, which FileCat took for typed text:
/// numpad Enter, 57414, typed U+E046. A numpad key is read as the main key it doubles, so its key, text and modifiers are the
/// main key's. Any other key the toolkit does not know (Menu, Pause, the media keys, Meta) types nothing unless it brings text.
/// <para>
/// It is a <see cref="KittyKeyboardPattern"/> because the toolkit asks for that type: where a terminal sends a key's character
/// once more after the key, the toolkit drops it, and otherwise numpad 1 would type 1 twice there.
/// </para>
/// <see cref="LegacyKeyPattern.Install(IAnsiResponseParser, X10MouseReportFilter?)"/> puts it ahead of the toolkit's own.
/// </summary>
internal sealed partial class KittyPrivateUsePattern : KittyKeyboardPattern
{
    /// <summary>Numpad 5 without NumLock, which Windows names Clear: the protocol's one private-use key that may end in ~.</summary>
    internal const int Clear = 57427;

    /// <summary>
    /// The text of a private-use key that types none. A NUL is never typed, so it tells the key from the character of the
    /// same number (a Nerd Font symbol), which arrives with no associated text.
    /// </summary>
    private const string TypesNothing = "\0";

    private const KeyCode Modifiers = KeyCode.ShiftMask | KeyCode.CtrlMask | KeyCode.AltMask;

    // What follows the number is the toolkit's to read.
    [GeneratedRegex(@"^\u001b\[(5734[4-9]|573[5-9]\d|57[4-9]\d\d|5[89]\d{3}|6[0-2]\d{3}|63[0-6]\d\d|637[0-3]\d|6374[0-3])([:;][^u]*)?u$",
        RegexOptions.CultureInvariant)]
    private static partial Regex Sequence();

    public override bool IsMatch(string? input) => input is not null && Sequence().IsMatch(input);

    protected override Key? GetKeyImpl(string? input)
    {
        if (input is null || Sequence().Match(input) is not { Success: true } match) return Key.Empty;
        int number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int main = number switch
        {
            >= 57399 and <= 57408 => '0' + (number - 57399),
            57409 => '.', 57410 => '/', 57411 => '*', 57412 => '-', 57413 => '+', 57414 => '\r', 57415 => '=', 57416 => ',',
            Clear => (int)KeyCode.Clear,
            _ => number,
        };
        // l10n: technical (a control sequence of the terminal)
        if (base.GetKeyImpl((char)0x1B + "[" + main.ToString(CultureInfo.InvariantCulture) + match.Groups[2].Value + "u") is not { } key)
            return Key.Empty;
        bool unknown = (uint)(key.KeyCode & ~Modifiers) == (uint)number;
        return unknown && key.AssociatedText.Length == 0 ? new Key(key) { AssociatedText = TypesNothing } : key;
    }
}
