using FileCat.Core.Localization;

namespace FileCat.Core.Inspect;

/// <summary>What a report shows that no catalog holds: names that a format defines, texts from the file, and numbers.</summary>
internal static class ReportValues
{
    /// <summary>A name, a number or a checksum as the format or another program writes it.</summary>
    public static LocalizedText Code([Technical] string value) => LocalizedText.Of(MessageArg.Code(value));

    /// <summary>"0x1F".</summary>
    public static LocalizedText Hex(ulong value) => Code($"0x{value:X}");

    /// <summary>A text from the file. It stands alone in its place, so it stays whole.</summary>
    public static LocalizedText Outside(string? text) => LocalizedText.Of(MessageArg.Text(text, int.MaxValue));

    /// <summary>A path on this computer. It stands alone in its place, so it stays whole.</summary>
    public static LocalizedText LocalPath(string path) => LocalizedText.Of(MessageArg.Path(PathValue.Local(path), int.MaxValue));

    /// <summary>
    /// Names from the file, one after the other. A hostile file may hold very many, and a list nests one level for each of
    /// its items: this one nests only as deep as halving takes.
    /// </summary>
    public static LocalizedText Names(ReadOnlySpan<string> names) => names.Length switch
    {
        0 => LocalizedText.Empty,
        1 => Outside(names[0]),
        _ => Fmt.List([Names(names[..(names.Length / 2)]), Names(names[(names.Length / 2)..])], ListKind.Plain),
    };

    /// <summary>"1,234".</summary>
    public static LocalizedText Count(long value) => LocalizedText.Of(MessageArg.Count(value));

    public static LocalizedText Count(ulong value) => Count(Within(value));

    /// <summary>The digits alone: a position, a version, a number of the format.</summary>
    public static LocalizedText Plain(long value) => LocalizedText.Of(MessageArg.Number(value, NumberStyle.Plain));

    /// <summary>"1,234 bytes".</summary>
    public static LocalizedText Bytes(ulong count) => LocalizedText.Of(MessageArg.Size(Within(count), SizeStyle.Exact));

    /// <summary>A number of 64 bits from a file, which may be larger than any that a text holds.</summary>
    public static long Within(ulong value) => (long)Math.Min(value, long.MaxValue);
}
