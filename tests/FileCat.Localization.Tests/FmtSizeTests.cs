using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Sizes in the units of each language (<c>docs/design/localization/FORMATTING.md</c> §4).</summary>
public sealed class FmtSizeTests
{
    [Theory]
    [MemberData(nameof(TestRows.Of), "sizes", "compact", MemberType = typeof(TestRows))]
    public void Compact_sizes_per_language(string language, string regional, string bytes, string expected) => Check(language, regional, SizeStyle.Compact, bytes, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "sizes", "unit", MemberType = typeof(TestRows))]
    public void Sizes_in_a_sentence_have_a_unit(string language, string regional, string bytes, string expected) => Check(language, regional, SizeStyle.Unit, bytes, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "sizes", "exact", MemberType = typeof(TestRows))]
    public void Exact_sizes_use_the_plural_of_byte(string language, string regional, string bytes, string expected) => Check(language, regional, SizeStyle.Exact, bytes, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "sizes", "binary", MemberType = typeof(TestRows))]
    public void Binary_style_keeps_IEC_units(string language, string regional, string bytes, string expected) => Check(language, regional, SizeStyle.Binary, bytes, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "sizes", "binaryWhole", MemberType = typeof(TestRows))]
    public void Whole_binary_sizes_have_no_decimals(string language, string regional, string bytes, string expected) => Check(language, regional, SizeStyle.BinaryWhole, bytes, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "sizes", "unknown", MemberType = typeof(TestRows))]
    public void Unknown_and_negative_sizes(string language, string regional, string style, string bytes, string expected) =>
        Check(language, regional, Enum.Parse<SizeStyle>(style, ignoreCase: true), bytes, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "sizes", "boundary", MemberType = typeof(TestRows))]
    public void Boundaries(string language, string regional, string style, string bytes, string expected) =>
        Check(language, regional, Enum.Parse<SizeStyle>(style, ignoreCase: true), bytes, expected);

    private static void Check(string language, string regional, SizeStyle style, string bytes, string expected)
    {
        using var scope = SeedLanguages.Use(language, regional);
        long size = long.Parse(bytes, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        Assert.Equal(expected, TestRows.Cell(Fmt.Size(size, style)));
        Assert.Equal(expected, TestRows.Cell(LocalizedText.Of(MessageArg.Size(size, style))!));
    }
}
