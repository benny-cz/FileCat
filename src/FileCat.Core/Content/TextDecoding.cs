using System.Globalization;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Content;

/// <summary>What an <see cref="EncodingGuess"/> rests on.</summary>
public enum EncodingGuessKind
{
    /// <summary>The bytes were not examined.</summary>
    Unknown,
    Utf8Mark,
    Utf16LittleEndianMark,
    Utf16BigEndianMark,
    ZerosAtOddPositions,
    ZerosAtEvenPositions,
    ZeroOrControlBytes,
    PlainAscii,
    ValidUtf8,

    /// <summary>The bytes are no UTF-8: they are read in the system's code page, or as a single-byte Western text where there is none.</summary>
    SystemCodePage,
}

/// <summary>
/// Result of looking at a bounded prefix: an encoding choice with the evidence behind it (plan §13.1), in words and as
/// <see cref="Kind"/>.
/// </summary>
public sealed record EncodingGuess(Encoding Encoding, int PreambleLength, LocalizedText Evidence, bool LooksBinary)
{
    public EncodingGuessKind Kind { get; init; }
}

public static class TextDecoding
{
    private static bool _registered;

    /// <summary>Makes legacy code pages (Windows-125x, CP437/852...) available.</summary>
    public static void EnsureCodePages()
    {
        if (_registered) return;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _registered = true;
    }

    public static Encoding SystemAnsi
    {
        get
        {
            EnsureCodePages();
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage); }
            catch (ArgumentException) { return Encoding.Latin1; }
        }
    }

    public static Encoding Oem
    {
        get
        {
            EnsureCodePages();
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch (ArgumentException) { return Encoding.GetEncoding(437); }
        }
    }

    /// <summary>Encodings offered in the viewer's cycle (F8), in order.</summary>
    [FormatIdentifiers]
    public static IReadOnlyList<(string Name, Func<Encoding> Get)> Choices { get; } =
    [
        ("UTF-8", () => new UTF8Encoding(false)),
        ("ANSI", () => SystemAnsi),
        ("OEM", () => Oem),
        ("UTF-16 LE", () => new UnicodeEncoding(false, false)),
        ("UTF-16 BE", () => new UnicodeEncoding(true, false)),
        ("Latin-1", () => Encoding.Latin1),
    ];

    public static EncodingGuess Detect(ReadOnlySpan<byte> prefix)
    {
        if (prefix.Length >= 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF)
            return new EncodingGuess(new UTF8Encoding(false), 3, ContentMsg.Utf8ByteOrderMarkText, false) { Kind = EncodingGuessKind.Utf8Mark };
        if (prefix.Length >= 2 && prefix[0] == 0xFF && prefix[1] == 0xFE)
            return new EncodingGuess(new UnicodeEncoding(false, false), 2, ContentMsg.Utf16LeByteOrderMarkText, false) { Kind = EncodingGuessKind.Utf16LittleEndianMark };
        if (prefix.Length >= 2 && prefix[0] == 0xFE && prefix[1] == 0xFF)
            return new EncodingGuess(new UnicodeEncoding(true, false), 2, ContentMsg.Utf16ByteOrderMarkText, false) { Kind = EncodingGuessKind.Utf16BigEndianMark };

        int zerosEven = 0, zerosOdd = 0, control = 0, nonAscii = 0;
        for (int i = 0; i < prefix.Length; i++)
        {
            byte b = prefix[i];
            if (b == 0)
            {
                if ((i & 1) == 0) zerosEven++;
                else zerosOdd++;
            }
            else if (b < 0x20 && b is not (9 or 10 or 13 or 12 or 27)) control++;
            else if (b >= 0x80) nonAscii++;
        }
        int n = Math.Max(1, prefix.Length);
        if (zerosOdd > n / 4 && zerosEven < n / 50)
            return new EncodingGuess(new UnicodeEncoding(false, false), 0, ContentMsg.ZeroBytesAtOddPositionsSuggestText, false) { Kind = EncodingGuessKind.ZerosAtOddPositions };
        if (zerosEven > n / 4 && zerosOdd < n / 50)
            return new EncodingGuess(new UnicodeEncoding(true, false), 0, ContentMsg.ZeroBytesAtEvenPositionsSuggestText, false) { Kind = EncodingGuessKind.ZerosAtEvenPositions };
        bool binary = zerosEven + zerosOdd > 0 || control > n / 20;
        if (binary) return new EncodingGuess(Encoding.Latin1, 0, ContentMsg.ZeroControlBytesProbablyBinaryText, true) { Kind = EncodingGuessKind.ZeroOrControlBytes };
        if (nonAscii == 0) return new EncodingGuess(new UTF8Encoding(false), 0, ContentMsg.PlainAsciiText, false) { Kind = EncodingGuessKind.PlainAscii };
        if (IsValidUtf8(prefix)) return new EncodingGuess(new UTF8Encoding(false), 0, ContentMsg.ValidUtf8SequencesText, false) { Kind = EncodingGuessKind.ValidUtf8 };
        // Linux and macOS have no system code page: there the fallback is named for what it is (the third review).
        return new EncodingGuess(SystemAnsi, 0, ContentMsg.NotValidUtf8AssumingSystemText(Loc.Host, SystemAnsi.WebName), false) { Kind = EncodingGuessKind.SystemCodePage };
    }

    /// <summary>Strict UTF-8 validation that tolerates a sequence cut at the end of the prefix.</summary>
    public static bool IsValidUtf8(ReadOnlySpan<byte> s)
    {
        int i = 0;
        while (i < s.Length)
        {
            byte b = s[i];
            int extra = b < 0x80 ? 0 : (b & 0xE0) == 0xC0 ? 1 : (b & 0xF0) == 0xE0 ? 2 : (b & 0xF8) == 0xF0 ? 3 : -1;
            if (extra < 0 || b is 0xC0 or 0xC1 || b > 0xF4) return false;
            if (i + extra >= s.Length) return true;
            for (int k = 1; k <= extra; k++)
            {
                if ((s[i + k] & 0xC0) != 0x80) return false;
            }
            i += extra + 1;
        }
        return true;
    }

    /// <summary>Byte width of one code unit (for aligning offsets in UTF-16).</summary>
    public static int UnitSize(Encoding e) => e is UnicodeEncoding ? 2 : e is UTF32Encoding ? 4 : 1;
}
