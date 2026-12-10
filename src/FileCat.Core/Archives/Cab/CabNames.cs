using System.Text;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Archives.Cab;

internal static class CabNames
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    // Windows-1252's only departures from its one-byte scalar mapping.
    private const string WesternEuropean =
        "\u20ac\u0081\u201a\u0192\u201e\u2026\u2020\u2021\u02c6\u2030\u0160\u2039\u0152\u008d\u017d\u008f" +
        "\u0090\u2018\u2019\u201c\u201d\u2022\u2013\u2014\u02dc\u2122\u0161\u203a\u0153\u009d\u017e\u0178";

    internal static string Decode(ReadOnlySpan<byte> name, ushort attribs, out bool invalidUtf8, out bool legacyBytes)
    {
        invalidUtf8 = legacyBytes = false;
        if ((attribs & CabFormat.Utf8Name) != 0)
        {
            try { return StrictUtf8.GetString(name).Replace('\\', '/'); }
            catch (DecoderFallbackException) { invalidUtf8 = true; }
        }
        else legacyBytes = HasNonAscii(name);

        // Every legacy byte becomes one UTF-16 unit, also for the five undefined Windows-1252 values.
        Span<char> chars = name.Length <= CabFormat.MaxNameBytes ? stackalloc char[name.Length] : new char[name.Length];
        for (int i = 0; i < name.Length; i++)
        {
            byte value = name[i];
            chars[i] = value == (byte)'\\' ? '/' : LegacyCharacter(value);
        }
        return new string(chars);
    }

    internal static char LegacyCharacter(byte value) => value is >= 0x80 and <= 0x9f ? WesternEuropean[value - 0x80] : (char)value;

    internal static bool TryEncode(string rawPath, out byte[] name, out bool utf8Flag)
    {
        string path = rawPath.Replace('/', '\\');
        utf8Flag = !Ascii(path);
        name = StrictUtf8.GetBytes(path);
        return name.Length <= CabFormat.MaxNameBytes;
    }

    internal static bool TryRename(ReadOnlySpan<byte> oldName, bool oldFlag, string newRawPath,
        out byte[] name, out bool utf8Flag, out bool reencoded)
    {
        string[] segments = newRawPath.Split('/');
        int separators = oldName.Count((byte)'\\') + oldName.Count((byte)'/');
        if (separators != segments.Length - 1)
        {
            reencoded = !oldFlag && HasNonAscii(oldName);
            return TryEncode(newRawPath, out name, out utf8Flag);
        }

        using var output = new MemoryStream(CabFormat.MaxNameBytes);
        bool keptNonAscii = false, needsUtf8 = false;
        int at = 0;
        for (int i = 0; i < segments.Length; i++)
        {
            ReadOnlySpan<byte> remaining = oldName[at..];
            int separator = remaining.IndexOfAny((byte)'\\', (byte)'/');
            ReadOnlySpan<byte> old = separator < 0 ? remaining : remaining[..separator];
            if (string.Equals(Decode(old, oldFlag ? CabFormat.Utf8Name : (ushort)0, out _, out _), segments[i], StringComparison.Ordinal))
            {
                output.Write(old);
                keptNonAscii |= HasNonAscii(old);
            }
            else
            {
                output.Write(StrictUtf8.GetBytes(segments[i]));
                needsUtf8 |= !Ascii(segments[i]);
            }
            if (separator >= 0)
            {
                output.WriteByte(remaining[separator]);
                at += separator + 1;
            }
        }
        reencoded = needsUtf8 && !oldFlag && keptNonAscii;
        if (reencoded) return TryEncode(newRawPath, out name, out utf8Flag);
        utf8Flag = needsUtf8 || (keptNonAscii && oldFlag);
        name = output.ToArray();
        return name.Length <= CabFormat.MaxNameBytes;
    }

    internal static bool IsNeighbourName(ReadOnlySpan<byte> name) => name.Length is > 0 and <= CabFormat.MaxNameBytes &&
        IsNeighbourName(Decode(name, 0, out _, out _));

    internal static bool IsNeighbourName(string name)
    {
        if (name.Length is 0 or > CabFormat.MaxNameBytes || name is "." or ".." ||
            name[^1] is ' ' or '.' || name.AsSpan().IndexOfAny("/\\:\ufffd") >= 0 ||
            PathUtil.IsReservedWindowsName(name)) return false;
        foreach (char value in name)
            if (char.IsControl(value)) return false;
        return true;
    }

    private static bool Ascii(string value) => value.AsSpan().IndexOfAnyExceptInRange('\0', '\x7f') < 0;
    private static bool HasNonAscii(ReadOnlySpan<byte> value) => value.IndexOfAnyInRange((byte)0x80, byte.MaxValue) >= 0;
}
