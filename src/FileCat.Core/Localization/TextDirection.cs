namespace FileCat.Core.Localization;

/// <summary>The direction of a text's first letter, which is the direction that the text reads in on its own.</summary>
public enum FirstStrong { None, LeftToRight, RightToLeft }

/// <summary>
/// Which way a text reads, by Unicode's bidirectional classes, and the isolates that keep the characters around a value from
/// changing its order (UAX #9). A name from outside FileCat never holds an isolate: <c>DisplayNameEscaping</c> writes it out.
/// </summary>
public static partial class TextDirection
{
    private const char LeftToRightIsolate = (char)0x2066;
    private const char FirstStrongIsolate = (char)0x2068;
    private const char EndOfIsolate = (char)0x2069;

    // Hebrew begins here; no letter before it is written from right to left.
    private const char FirstRightToLeft = (char)0x0590;

    /// <summary>The text has a letter that is written from right to left.</summary>
    public static bool HasRightToLeft(ReadOnlySpan<char> text)
    {
        int first = text.IndexOfAnyExceptInRange((char)0, (char)(FirstRightToLeft - 1));
        if (first < 0) return false;
        foreach (var rune in text[first..].EnumerateRunes())
            if (Of(rune.Value) == FirstStrong.RightToLeft) return true;
        return false;
    }

    /// <summary>The direction of the first letter that stands in no isolate (the rules P2 and P3).</summary>
    public static FirstStrong OfFirstStrong(ReadOnlySpan<char> text)
    {
        int isolates = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is >= LeftToRightIsolate and <= FirstStrongIsolate) isolates++;
            else if (rune.Value == EndOfIsolate) isolates = Math.Max(isolates - 1, 0);
            else if (isolates == 0 && Of(rune.Value) is not FirstStrong.None and var direction) return direction;
        }
        return FirstStrong.None;
    }

    /// <summary>The text between marks that make it read from left to right.</summary>
    public static string IsolateLeftToRight(string text) => string.Concat([LeftToRightIsolate], text, [EndOfIsolate]);

    /// <summary>The text between marks that make it read in the direction of its first letter.</summary>
    public static string IsolateFirstStrong(string text) => string.Concat([FirstStrongIsolate], text, [EndOfIsolate]);

    /// <summary>
    /// The text without isolates, for what leaves the screen: the clipboard, a saved report, a log, a control's accessible
    /// name.
    /// </summary>
    public static string StripIsolates(string text) =>
        text.AsSpan().ContainsAnyInRange(LeftToRightIsolate, EndOfIsolate) ? Without(text, c => c is >= LeftToRightIsolate and <= EndOfIsolate) : text;

    /// <summary>
    /// The text without any of the characters that only set a direction. Some regional formats put them into numbers and
    /// dates.
    /// </summary>
    internal static string StripControls(string text) => Without(text, IsControl);

    // The property Bidi_Control.
    internal static bool IsControl(char c) =>
        c is (char)0x061C or (char)0x200E or (char)0x200F or >= (char)0x202A and <= (char)0x202E or >= LeftToRightIsolate and <= EndOfIsolate;

    private static string Without(string text, Func<char, bool> isRemoved) => text.Any(isRemoved) ? string.Concat(text.Where(c => !isRemoved(c))) : text;

    /// <summary>A code point that the table does not have is a letter that is written from left to right.</summary>
    private static FirstStrong Of(int code)
    {
        int at = Starts.BinarySearch(code);
        if (at < 0) at = ~at - 1;
        if (at < 0 || code > Ends[at]) return FirstStrong.LeftToRight;
        return RightToLeft[at] != 0 ? FirstStrong.RightToLeft : FirstStrong.None;
    }
}
