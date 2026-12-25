using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Inspect;

// An independent shape and status oracle for the portable half of the Windows signature package.
internal static class CabSignatureTargets
{
    internal const string Name = "cab-trust-answer";
    private const int NoSignature = unchecked((int)0x800B0100);
    private const int BadDigest = unchecked((int)0x80096010);
    // The helper's own codes when it declined to ask Windows (UI_TEXT.md, the reasons of CAB-S-31 and CAB-S-37): a root
    // would be added, or every chain that needs a root is distrusted.
    private const int RootNotAdded = unchecked((int)0xA0CA0001);
    private const int DistrustedNotChecked = unchecked((int)0xA0CA0002);
    private const string NotLocalText =
        "Signature area present. Windows verification requires the original cabinet as a file on a local NTFS or ReFS volume.";

    internal static IEnumerable<(string Name, byte[] Bytes)> Seeds()
    {
        int[] codes = [0, NoSignature, BadDigest, unchecked((int)0x800B0109), unchecked((int)0x800B010A),
            unchecked((int)0x800B0101), unchecked((int)0x800B0111), unchecked((int)0x800B0004),
            unchecked((int)0x800B010C), unchecked((int)0x80092010), RootNotAdded, DistrustedNotChecked];
        foreach (int code in codes)
        {
            var answer = new SignatureTrustAnswer(false, code, null, 0x0123456789ABCDEF,
                UInt128.Parse("00112233445566778899AABBCCDDEEFF", System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture));
            yield return ($"signed-{(uint)code:X8}.bin", Seed(SignatureTrustAnswer.Format(answer), 3, 0, 1, 0));
            yield return ($"catalog-{(uint)code:X8}.bin", Seed(SignatureTrustAnswer.Format(answer with { Catalog = 0 }), 3, 0, 1, 0));
        }
        // CAB-S-37: a cabinet without a signature whose catalog check the helper declined (a root would be added, or a
        // certificate is distrusted). Finding 5 of the verification of 3 December 2026: these branches had no seed.
        foreach (int declined in new[] { RootNotAdded, DistrustedNotChecked })
        {
            var answer = new SignatureTrustAnswer(false, NoSignature, declined, 0x0123456789ABCDEF,
                UInt128.Parse("00112233445566778899AABBCCDDEEFF", System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture));
            yield return ($"unsigned-catalog-{(uint)declined:X8}.bin", Seed(SignatureTrustAnswer.Format(answer), 3, 0, 0, 0));
        }
        var notCab = new SignatureTrustAnswer(true, 0, null, 1, 1);
        yield return ("notcab.bin", Seed(SignatureTrustAnswer.Format(notCab), 3, 1, 1, 0));
        yield return ("unsigned.bin", Seed("v1;800B0100;none;0123456789ABCDEF:00112233445566778899AABBCCDDEEFF", 3, 0, 0, 0));
        yield return ("v2.bin", Seed("v2;800B0100;none;0123456789ABCDEF:00112233445566778899AABBCCDDEEFF", 3, 0, 1, 0));
        yield return ("lowercase.bin", Seed("v1;800b0100;none;0123456789ABCDEF:00112233445566778899AABBCCDDEEFF", 0, 0, 1, 0));
        yield return ("bad-notcab.bin", Seed("v1;notcab;00000000;0123456789ABCDEF:00112233445566778899AABBCCDDEEFF", 3, 0, 1, 0));
        // Retained from the Windows structured run: one missing file-id digit made the
        // old regex oracle time out under load, although the product parser rejected it.
        yield return ("short-file-id.bin", Seed("v1;80096010;00000000;0123456789ABCDEF:0011223344556678899AABBCCDDEEFF", 3, 0, 1, 0));
        yield return ("empty.bin", [0, 4, 0, 1]);
    }

    private static byte[] Seed(string line, byte situation, byte outcome, byte carriesSignature, byte broken) =>
        [situation, outcome, carriesSignature, broken, .. Encoding.Latin1.GetBytes(line)];

    internal static bool Exercise(ReadOnlySpan<byte> input)
    {
        if (input.Length < 4) return false;
        var situation = (CabTrustSituation)(input[0] % 4);
        var outcome = (SignatureTrustOutcome)(input[1] % 6);
        bool signed = (input[2] & 1) != 0, broken = (input[3] & 1) != 0;
        string line = Encoding.Latin1.GetString(input[4..]);
        bool shape = IsAnswerShape(line);
        bool parsed = SignatureTrustAnswer.TryParse(line, out var answer);
        if (parsed != shape) throw Oracle("The helper line parser disagreed with the independent grammar.");
        if (parsed)
        {
            if (SignatureTrustAnswer.Format(answer) != line ||
                (answer.NotACabinet && (answer.Embedded != 0 || answer.Catalog is not null)))
                throw Oracle("A parsed trust answer did not round-trip.");
            string[] parts = line.Split(';');
            if (answer.VolumeSerial != Convert.ToUInt64(parts[3][..16], 16) ||
                answer.FileId != UInt128.Parse(parts[3][17..], System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture) ||
                !answer.NotACabinet && answer.Embedded != unchecked((int)Convert.ToUInt32(parts[1], 16)) ||
                parts[2] != "none" && answer.Catalog != unchecked((int)Convert.ToUInt32(parts[2], 16)))
                throw Oracle("The trust answer fields differ from the line.");
        }

        // Construct a canonical answer from arbitrary input bytes and check the formatter independently.
        Span<byte> bits = stackalloc byte[24];
        bits.Clear();
        input[..Math.Min(input.Length, bits.Length)].CopyTo(bits);
        bool isNotCabinet = (input[0] & 1) != 0;
        var generated = new SignatureTrustAnswer(isNotCabinet,
            isNotCabinet ? 0 : BitConverter.ToInt32(bits[..4]),
            isNotCabinet || (input[1] & 1) == 0 ? null : BitConverter.ToInt32(bits[4..8]),
            BitConverter.ToUInt64(bits[8..16]), BinaryPrimitives.ReadUInt128LittleEndian(bits[8..24]));
        string formatted = SignatureTrustAnswer.Format(generated);
        if (formatted.Length > 80 || !SignatureTrustAnswer.TryParse(formatted, out var roundTrip) || roundTrip != generated)
            throw Oracle("The formatter did not make a bounded, reversible answer.");

        var result = new SignatureTrustResult(outcome, parsed ? answer.Embedded : generated.Embedded,
            parsed ? answer.Catalog : generated.Catalog);
        string expected = ExpectedStatus(situation, result, signed, broken);
        string actual = CabInspector.TrustStatus(situation, result, signed, broken);
        if (actual != expected) throw Oracle("The Windows status differs from the independent table.");
        return parsed;
    }

    // Independent, bounded grammar oracle. Fixed lengths make every check constant-time
    // and avoid a wall-clock regex timeout on a valid-length input under host load.
    private static bool IsAnswerShape(ReadOnlySpan<char> line)
    {
        if (line.Length is not (64 or 66 or 70) || !line.StartsWith("v1;", StringComparison.Ordinal)) return false;
        bool notCabinet = line.Length == 64;
        int at = 3;
        if (notCabinet)
        {
            if (!line.Slice(at, 6).SequenceEqual("notcab")) return false;
            at += 6;
        }
        else
        {
            if (!UpperHex(line.Slice(at, 8))) return false;
            at += 8;
        }
        if (line[at++] != ';') return false;
        int catalogLength = line.Length == 70 ? 8 : 4;
        if (catalogLength == 8 ? !UpperHex(line.Slice(at, 8)) : !line.Slice(at, 4).SequenceEqual("none")) return false;
        at += catalogLength;
        if (line[at++] != ';' || !UpperHex(line.Slice(at, 16)) || line[at + 16] != ':' ||
            !UpperHex(line.Slice(at + 17, 32))) return false;
        return true;
    }

    private static bool UpperHex(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
            if (c is not (>= '0' and <= '9') and not (>= 'A' and <= 'F')) return false;
        return true;
    }

    private static string ExpectedStatus(CabTrustSituation situation, SignatureTrustResult result, bool signed, bool broken)
    {
        if (broken) return "The header refers to a signature that is not where it says. FileCat reads no signature from this file.";
        if (situation == CabTrustSituation.NotWindows)
            return signed ? "Signature area present. Windows verification is unavailable on this platform." : "No signature in the file.";
        if (situation == CabTrustSituation.NotALocalFile)
            return signed ? NotLocalText : "No signature in the file.";
        if (situation == CabTrustSituation.NoVerifier)
            return signed ? "Present, not verified: FileCat does not check signatures or trust here" :
                "No signature in the file (a catalog on this computer may still list it).";
        if (result.Outcome == SignatureTrustOutcome.Checked)
        {
            int code = result.Embedded;
            string hex = $"0x{code:X8}";
            if (!signed)
            {
                if (code == NoSignature)
                    return result.Catalog switch
                    {
                        RootNotAdded => "No signature in the file. Whether a catalog on this computer lists it was not checked: Windows might add a root certificate to this computer to check it.",
                        DistrustedNotChecked => "No signature in the file. Whether a catalog on this computer lists it was not checked: a certificate of its signature is distrusted on this computer.",
                        0 => "There is no signature area in the file. FileCat's Windows verification helper reports an accepted catalog covering this file. Revocation was not checked. The catalog signer is not shown.",
                        _ => "There is no signature area in the file. FileCat's Windows verification helper found no catalog that Windows accepted in this check.",
                    };
                result = new(SignatureTrustOutcome.Unavailable, 0, null);
            }
            else
            {
                if (code == RootNotAdded) return "Present, not checked: Windows might add a root certificate to this computer to check it.";
                if (code == DistrustedNotChecked) return "Present, not checked: a certificate of the signature is distrusted on this computer.";
                if (code == 0)
                    return result.Catalog == 0
                        ? "FileCat's Windows verification helper reports that Windows accepted the embedded signature and a catalog covering this file. Revocation was not checked."
                        : "FileCat's Windows verification helper reports that Windows accepted the embedded signature. Revocation was not checked.";
                if (code == BadDigest) return "FileCat's Windows verification helper reports a digest mismatch.";
                if (result.Catalog == 0)
                    return $"FileCat's Windows verification helper did not accept the embedded signature (code {hex}) and reports an accepted catalog covering this file. Revocation was not checked.";
                return code switch
                {
                    unchecked((int)0x800B0109) => "FileCat's Windows verification helper reports that the certificate chain ends in an untrusted root.",
                    unchecked((int)0x800B010A) => "FileCat's Windows verification helper could not build the certificate chain with the information available offline.",
                    unchecked((int)0x800B0101) => "FileCat's Windows verification helper reports a certificate was outside its validity period at the time Windows used.",
                    unchecked((int)0x800B0111) => "FileCat's Windows verification helper reports the signing certificate is explicitly distrusted on this computer.",
                    unchecked((int)0x800B0004) => "FileCat's Windows verification helper reports Windows does not trust the signer for this purpose.",
                    _ => $"FileCat's Windows verification helper did not accept the embedded signature (code {hex}).",
                };
            }
        }
        if (result.Outcome == SignatureTrustOutcome.NotLocal)
            return signed ? NotLocalText : "No signature in the file.";
        string reason = result.Outcome switch
        {
            SignatureTrustOutcome.TimedOut => "Windows did not answer in time.",
            SignatureTrustOutcome.FileChanged => "the file changed during the check, or another program was writing it.",
            SignatureTrustOutcome.NotACabinet => "Windows does not treat this file as a cabinet.",
            _ => "FileCat's helper for this check is not available.",
        };
        return signed ? "Present, not checked: " + reason :
            "No signature in the file. Whether a catalog on this computer lists it was not checked: " + reason;
    }

    private static Exception Oracle(string message) => new InvalidOperationException("CAB signature fuzz oracle: " + message);
}
