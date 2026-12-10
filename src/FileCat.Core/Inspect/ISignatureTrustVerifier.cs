using FileCat.Core.Resources;

namespace FileCat.Core.Inspect;

public interface ISignatureTrustVerifier
{
    ICabTrustLease? TryAcquire(FileContentSource source, CancellationToken ct, out SignatureTrustOutcome failure);
}

public interface ICabTrustLease : IDisposable
{
    SignatureTrustResult Verify(ReadOnlyMemory<byte> signatureAreaSha256, CancellationToken ct);
}

public enum SignatureTrustOutcome { Checked, NotACabinet, TimedOut, FileChanged, Unavailable, NotLocal }

public readonly record struct SignatureTrustResult(SignatureTrustOutcome Outcome, int Embedded, int? Catalog);

/// <summary>The bounded answer of the one-shot Windows cabinet trust helper.</summary>
public readonly record struct SignatureTrustAnswer(bool NotACabinet, int Embedded, int? Catalog, ulong VolumeSerial, UInt128 FileId)
{
    /// <summary>
    /// The embedded or catalog result when the helper declined to ask Windows (EMBEDDED_AND_SIGNATURES §3.3): a chain
    /// Windows' check would build needs a root certificate this computer lacks, which Windows might add, and Windows'
    /// answer without it is not known (the chain decides nothing that is known, or its build was not observed). A
    /// FileCat-defined code (customer bit set), shown as CAB-S-31, or as CAB-S-37 for a catalog of a file without a
    /// signature area.
    /// </summary>
    public const int RootNotAdded = unchecked((int)0xA0CA0001);

    /// <summary>
    /// The embedded or catalog result when the helper declined to ask Windows and every chain that needs a root is
    /// distrusted (a certificate in a Disallowed store; R-05 of the focused verification of the guard): Windows' answer
    /// is not known, and what the helper saw is the distrust. A FileCat-defined code, shown as CAB-S-31 or CAB-S-37 with
    /// the distrust as the reason.
    /// </summary>
    public const int DistrustedNotChecked = unchecked((int)0xA0CA0002);

    public static string Format(in SignatureTrustAnswer answer) => FormattableString.Invariant(
        $"v1;{(answer.NotACabinet ? "notcab" : answer.Embedded.ToString("X8", System.Globalization.CultureInfo.InvariantCulture))};{(answer.Catalog is int catalog && !answer.NotACabinet ? catalog.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) : "none")};{answer.VolumeSerial:X16}:{answer.FileId:X32}");

    public static bool TryParse(ReadOnlySpan<char> line, out SignatureTrustAnswer answer)
    {
        answer = default;
        // v1; + eight digits or notcab + ; + eight digits or none + ; + 16:32 digits.
        // The upper bound also prevents a fuzzed line from reaching the numeric parser unbounded.
        if (line.Length is < 64 or > 80 || !line.StartsWith("v1;", StringComparison.Ordinal)) return false;
        line = line[3..];
        int semi = line.IndexOf(';');
        if (semi < 0) return false;
        ReadOnlySpan<char> embeddedPart = line[..semi];
        bool notCabinet = embeddedPart.SequenceEqual("notcab");
        ulong embedded = 0;
        if (!notCabinet && !ParseHex(embeddedPart, 8, out embedded)) return false;
        line = line[(semi + 1)..];
        semi = line.IndexOf(';');
        if (semi < 0) return false;
        ReadOnlySpan<char> catalogPart = line[..semi];
        int? catalog = null;
        if (!catalogPart.SequenceEqual("none"))
        {
            if (notCabinet || !ParseHex(catalogPart, 8, out ulong parsedCatalog)) return false;
            catalog = unchecked((int)parsedCatalog);
        }
        line = line[(semi + 1)..];
        if (line.Length != 49 || line[16] != ':' || !ParseHex(line[..16], 16, out ulong volume) ||
            !ParseHex128(line[17..], out UInt128 fileId)) return false;
        answer = new SignatureTrustAnswer(notCabinet, unchecked((int)embedded), catalog, volume, fileId);
        return true;
    }

    private static bool ParseHex(ReadOnlySpan<char> value, int digits, out ulong number)
    {
        number = 0;
        if (value.Length != digits) return false;
        foreach (char c in value)
        {
            int digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
            if (digit < 0) return false;
            number = (number << 4) | (uint)digit;
        }
        return true;
    }

    private static bool ParseHex128(ReadOnlySpan<char> value, out UInt128 number)
    {
        number = 0;
        if (!ParseHex(value[..16], 16, out ulong high) || !ParseHex(value[16..], 16, out ulong low)) return false;
        number = ((UInt128)high << 64) | low;
        return true;
    }
}

internal enum CabTrustSituation { NotWindows, NotALocalFile, NoVerifier, Asked }
