using System.Text;
using FileCat.Core.Content;
using FileCat.Core.Localization;

namespace FileCat.Tests;

/// <summary>What a guess about a text's encoding rests on is a value, and its sentence is unchanged (T-42).</summary>
public sealed class EncodingGuessKindTests
{
    [Theory]
    [InlineData(EncodingGuessKind.Utf8Mark, "EF BB BF 61", "UTF-8 byte-order mark")]
    [InlineData(EncodingGuessKind.Utf16LittleEndianMark, "FF FE 61 00", "UTF-16 LE byte-order mark")]
    [InlineData(EncodingGuessKind.Utf16BigEndianMark, "FE FF 00 61", "UTF-16 BE byte-order mark")]
    [InlineData(EncodingGuessKind.ZerosAtOddPositions, "61 00 62 00", "zero bytes at odd positions suggest UTF-16 LE")]
    [InlineData(EncodingGuessKind.ZerosAtEvenPositions, "00 61 00 62", "zero bytes at even positions suggest UTF-16 BE")]
    [InlineData(EncodingGuessKind.ZeroOrControlBytes, "01 02 03 04 61 62", "zero or control bytes: probably binary")]
    [InlineData(EncodingGuessKind.PlainAscii, "61 62 63 0A", "plain ASCII")]
    [InlineData(EncodingGuessKind.PlainAscii, "", "plain ASCII")]
    [InlineData(EncodingGuessKind.ValidUtf8, "61 C5 99 62", "valid UTF-8 sequences")]
    public void Every_finding_names_its_kind(EncodingGuessKind kind, string bytes, string evidence)
    {
        // Zero bytes say something about the whole only where there are enough bytes to look at.
        bool zeros = kind is EncodingGuessKind.ZerosAtOddPositions or EncodingGuessKind.ZerosAtEvenPositions;
        string hex = bytes.Replace(" ", "", StringComparison.Ordinal);
        var guess = TextDecoding.Detect(Convert.FromHexString(string.Concat(Enumerable.Repeat(hex, zeros ? 16 : 1))));
        Assert.Equal((kind, evidence), (guess.Kind, guess.Evidence.ToString()));
        Assert.Equal(kind == EncodingGuessKind.ZeroOrControlBytes, guess.LooksBinary);
    }

    [Fact]
    public void Bytes_of_no_known_form_fall_back_to_the_system()
    {
        var guess = TextDecoding.Detect([0x61, 0xE9, 0x62, 0x63, 0x64, 0x65, 0x66]);
        Assert.Equal(EncodingGuessKind.SystemCodePage, guess.Kind);
        Assert.StartsWith("not valid UTF-8; ", guess.Evidence.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_guess_made_without_a_look_has_no_kind() =>
        Assert.Equal(EncodingGuessKind.Unknown, new EncodingGuess(Encoding.UTF8, 0, LocalizedText.Rendered("plain ASCII"), false).Kind);
}
