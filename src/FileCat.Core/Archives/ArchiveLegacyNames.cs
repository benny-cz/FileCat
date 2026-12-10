using System.Globalization;
using System.IO.Compression;
using System.Text;
using FileCat.Core.Content;

namespace FileCat.Core.Archives;

/// <summary>
/// Names an archive stores as bytes without saying how they are encoded: a ZIP member's name or comment without the UTF-8
/// flag (general-purpose bit 11), and a RAR 1.5–4.x name without RAR's Unicode form. Archivers write the creating system's
/// OEM code page there (Windows' compressed folders, WinRAR, 7-Zip, DotNetZip; the ZIP note's "IBM code page 437" is that
/// page on US systems), and tools on Linux and macOS write UTF-8 without setting the flag.
/// <para>
/// A name that is valid UTF-8 is read as UTF-8. That keeps every name that read correctly before, and an OEM name seldom
/// passes: its letters above 0x7F rarely line up as UTF-8 sequences. Any other name is read in the OEM code page of the
/// user's culture (CP852 for Czech, CP437 for English), as Windows Explorer and 7-Zip read it in the system's. Read as
/// UTF-8 throughout, as .NET's ZIP reader and FileCat's RAR reader did, each such letter became U+FFFD: a ZIP that stores
/// "Pojistné podmínky.pdf" as 50 6F 6A 69 73 74 6E 82 20 ... listed it as "Pojistn" U+FFFD " podm" U+FFFD "nky.pdf",
/// and copying the member out put that name on disk.
/// </para>
/// </summary>
internal static class ArchiveLegacyNames
{
    // A byte sequence a multi-byte code page cannot map reads as U+FFFD, as a broken UTF-8 sequence does.
    private static readonly DecoderFallback Unmapped = new DecoderReplacementFallback(((char)0xFFFD).ToString());
    private static volatile LegacyNameEncoding? _last;

    /// <summary>
    /// The rule above as an encoding: the one every ZIP reader is given for names without the UTF-8 flag. It follows the
    /// current culture as <see cref="TextDecoding.Oem"/> does (FileCat never changes it, so every reader agrees); the
    /// last one is kept, as a culture's code page is looked up once.
    /// </summary>
    internal static Encoding Encoding
    {
        get
        {
            int page = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            var last = _last;
            if (last is not null && last.CulturePage == page) return last;
            return _last = new LegacyNameEncoding(CultureOem(page)) { CulturePage = page };
        }
    }

    /// <summary>A stored name by the rule above.</summary>
    internal static string Decode(ReadOnlySpan<byte> bytes) => ((LegacyNameEncoding)Encoding).Decode(bytes);

    /// <summary>
    /// Opens an existing ZIP for reading as FileCat lists it, so listing, extraction, edits, updates and tests all name its
    /// members alike. <paramref name="names"/> is a code page chosen for this archive; it then reads every unflagged name.
    /// </summary>
    internal static ZipArchive OpenZip(Stream stream, bool leaveOpen, Encoding? names = null) =>
        new(stream, ZipArchiveMode.Read, leaveOpen, names ?? Encoding);

    /// <summary>A culture's OEM code page, or IBM 437 where the culture has none (a Unicode-only culture reports 1).</summary>
    internal static Encoding CultureOem(int page)
    {
        TextDecoding.EnsureCodePages();
        if (page is not (0 or 1 or 1200 or 1201 or 12000 or 12001 or 65000 or 65001))
        {
            try { return System.Text.Encoding.GetEncoding(page, EncoderFallback.ReplacementFallback, Unmapped); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
        }
        return System.Text.Encoding.GetEncoding(437, EncoderFallback.ReplacementFallback, Unmapped);
    }
}

/// <summary>Bytes that are valid UTF-8 as UTF-8, any others in a legacy code page (see <see cref="ArchiveLegacyNames"/>).</summary>
internal sealed class LegacyNameEncoding : Encoding
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Encoding _legacy;

    // Not the legacy code page for the base class: its Equals compares code pages, so a plain CP852 encoding would take
    // itself for this one.
    internal LegacyNameEncoding(Encoding legacy) : base(0) => _legacy = legacy;

    public override int CodePage => _legacy.CodePage;

    /// <summary>The code page of names that are not valid UTF-8.</summary>
    internal Encoding Legacy => _legacy;

    /// <summary>The culture's OEM code page this was made for (<see cref="ArchiveLegacyNames.Encoding"/>), or 0.</summary>
    internal int CulturePage { get; init; }

    // The whole name decides: a name read half as UTF-8 and half in a code page would be wrong in both halves.
    private Encoding For(ReadOnlySpan<byte> bytes) => System.Text.Unicode.Utf8.IsValid(bytes) ? Utf8 : _legacy;

    internal string Decode(ReadOnlySpan<byte> bytes) => For(bytes).GetString(bytes);

    public override string GetString(byte[] bytes, int index, int count) => For(bytes.AsSpan(index, count)).GetString(bytes, index, count);
    public override int GetCharCount(byte[] bytes, int index, int count) => For(bytes.AsSpan(index, count)).GetCharCount(bytes, index, count);
    public override int GetCharCount(ReadOnlySpan<byte> bytes) => For(bytes).GetCharCount(bytes);
    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex) =>
        For(bytes.AsSpan(byteIndex, byteCount)).GetChars(bytes, byteIndex, byteCount, chars, charIndex);
    public override int GetChars(ReadOnlySpan<byte> bytes, Span<char> chars) => For(bytes).GetChars(bytes, chars);
    public override int GetMaxCharCount(int byteCount) => Math.Max(Utf8.GetMaxCharCount(byteCount), _legacy.GetMaxCharCount(byteCount));

    // FileCat writes ZIP names by .NET's own rule (ASCII, or UTF-8 with the flag), never through this encoding. Should
    // something encode with it, it writes the code page it reads.
    public override int GetByteCount(char[] chars, int index, int count) => _legacy.GetByteCount(chars, index, count);
    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) =>
        _legacy.GetBytes(chars, charIndex, charCount, bytes, byteIndex);
    public override int GetMaxByteCount(int charCount) => _legacy.GetMaxByteCount(charCount);

    // The base class looks these up by code page in .NET's own table, which has none of the legacy code pages.
    public override string EncodingName => "UTF-8 or " + _legacy.EncodingName;
    public override string WebName => _legacy.WebName;
    public override string HeaderName => _legacy.HeaderName;
    public override string BodyName => _legacy.BodyName;

    public override bool Equals(object? value) => value is LegacyNameEncoding other && other._legacy.Equals(_legacy);
    public override int GetHashCode() => HashCode.Combine(typeof(LegacyNameEncoding), _legacy);
}
