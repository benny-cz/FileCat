using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Core.Inspect;

internal static class CabInspector
{
    internal const int MaxDetailsFolders = 64; // C-CAB-DETAILS-FOLDERS
    private const string Format = "Microsoft cabinet (CAB), version 1.3"; // CAB-D-01
    private const string SignatureWarning = "The signature could not be read: ";

    internal static InspectionReport? Inspect(IContentSource source, CancellationToken ct, FileContentSource? original = null,
        ISignatureTrustVerifier? verifierOverride = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!LooksLikeCabinet(source)) return null;
        var outcome = SignatureTrustOutcome.Unavailable;
        ICabTrustLease? lease = null;
        var local = original ?? source as FileContentSource;
        var verifier = verifierOverride ?? Inspectors.TrustVerifier;
        var situation = Situation(local?.LocalPath, verifier);
        if (situation == CabTrustSituation.Asked)
        {
            lease = verifier!.TryAcquire(local!, ct, out outcome);
            // Only a lease can carry Windows' answer: "checked" without one is no check (never a false accept).
            if (lease is null && outcome == SignatureTrustOutcome.Checked) outcome = SignatureTrustOutcome.Unavailable;
        }

        using (lease)
        {
            if (lease is not null && !LooksLikeCabinet(source)) return null;
            var cabinet = new InfoSource(source, ct);
            CabHeader header;
            try { header = CabHeader.Read(cabinet, 0, cabinet.Length, ct); }
            catch (InvalidDataException error) { return new(Format, [], [error.Message]); }
            catch (EndOfStreamException) { return new(Format, [], [CabTexts.NotCabinet("its header points outside the file")]); }

            var warnings = new List<string>();
            var area = CabSignatureLocator.Find(header, cabinet.Length, out bool brokenReference);
            var sections = new List<InspectionSection>(3) { Cabinet(header, cabinet.Length, area, brokenReference) };
            if (header.Folders.Count != 0) sections.Add(Folders(header));
            sections.Add(Signature(cabinet, header, area, brokenReference, situation, new(outcome, 0, null), lease, warnings, ct));
            return new(Format, sections, warnings);
        }
    }

    /// <summary>
    /// Whether Windows is asked about a cabinet: only on Windows, only for a local file (not content inside an archive or
    /// another file, and not a network path), and only when a verifier is composed.
    /// </summary>
    internal static CabTrustSituation Situation(string? localPath, ISignatureTrustVerifier? verifier) =>
        !OperatingSystem.IsWindows() ? CabTrustSituation.NotWindows
        : localPath is null || PathUtil.IsOnNetwork(localPath) ? CabTrustSituation.NotALocalFile
        : verifier is null ? CabTrustSituation.NoVerifier
        : CabTrustSituation.Asked;

    private static bool LooksLikeCabinet(IContentSource source) => CabHeader.LooksLikeCabinet(new ContentReader(source).Read(0, 26));

    private static InspectionSection Cabinet(CabHeader header, long length, CabSignatureArea? area, bool brokenReference)
    {
        var fields = new List<(string, string)>
        {
            ("Size", $"{CabTexts.Size(header.CbCabinet)} stated in the header; the file has {CabTexts.Size(length)}"),
            ("Contents", $"{Count(header.DeclaredFileCount, "file")} in {Count(header.Folders.Count, "CAB folder")} (a CAB folder is a group of files compressed together)"),
        };
        if ((header.Flags & (CabFormat.HasPrevious | CabFormat.HasNext)) != 0)
        {
            string set = FormattableString.Invariant($"cabinet number {header.ICabinet + 1:N0} of a set (set ID {header.SetId:N0})");
            if (header.CabinetPrev is not null) set += $"; previous: “{Name(header.CabinetPrev)}” on the disk “{Name(header.DiskPrev)}”";
            if (header.CabinetNext is not null) set += $"; next: “{Name(header.CabinetNext)}” on the disk “{Name(header.DiskNext)}”";
            fields.Add(("Set", set));
        }
        string flags = Hex(header.Flags);
        int unknownFlags = header.Flags & ~7;
        if (unknownFlags != 0) flags += "; unknown flags: " + Hex((ushort)unknownFlags);
        fields.Add(("Header flags", flags));
        if ((header.Reserved1 | header.Reserved2 | header.Reserved3) != 0)
            fields.Add(("Reserved header fields in use", FormattableString.Invariant($"0x{header.Reserved1:X8}, 0x{header.Reserved2:X8}, 0x{header.Reserved3:X8}")));
        if ((header.Flags & CabFormat.HasReserve) != 0)
            fields.Add(("Reserved space", $"header {Count(header.CbCFHeader, "byte")}, each CAB folder {Count(header.CbCFFolder, "byte")}, each data block {Count(header.CbCFData, "byte")}"));
        if (header.CbCFHeader != 0 && area is null && !brokenReference)
            fields.Add(("Header reserve (first 64 bytes)", Bytes(header.HeaderReserve.Span[..Math.Min(64, (int)header.CbCFHeader)])));
        int utf8 = 0, legacy = 0;
        ushort used = 0;
        foreach (var file in header.Files)
        {
            used |= file.Attribs;
            if ((file.Attribs & CabFormat.Utf8Name) != 0) utf8++;
            else if (file.NameBytes.Span.ContainsAnyInRange((byte)128, byte.MaxValue)) legacy++;
        }
        if (utf8 != 0 || legacy != 0)
            fields.Add(("Names", FormattableString.Invariant($"{utf8:N0} marked as UTF-8, {legacy:N0} with bytes outside ASCII and no mark (shown as Western European text)")));
        string attributes = CabTexts.Attributes(used);
        if (attributes.Length == 0) attributes = "none";
        int reserved = used & ~CabFormat.KnownAttributes;
        if (reserved != 0) attributes += "; reserved attribute bits: " + Hex((ushort)reserved);
        fields.Add(("Attributes used", attributes));
        if (length > header.CbCabinet && area is null)
            fields.Add(("Data after the cabinet", CabTexts.Size(length - header.CbCabinet)));
        if (header.FileTableDamage is { } damage)
            fields.Add(("File list", $"damaged after {Count(header.Files.Count, "file")} ({damage})"));
        return new("Cabinet", fields);
    }

    private static InspectionSection Folders(CabHeader header)
    {
        var lines = new List<string>(Math.Min(header.Folders.Count, MaxDetailsFolders) + 1);
        for (int i = 0; i < Math.Min(header.Folders.Count, MaxDetailsFolders); i++)
        {
            var folder = header.Folders[i];
            string line = FormattableString.Invariant($"CAB folder {i + 1:N0}: {CabTexts.Method(folder.TypeCompress)}, {Count(folder.CCFData, "data block")}, data at offset {folder.CoffCabStart:N0}");
            if (header.CbCFFolder != 0) line += "; reserve: " + Bytes(folder.Reserve.Span[..Math.Min(64, folder.Reserve.Length)]);
            lines.Add(line);
        }
        if (header.Folders.Count > MaxDetailsFolders)
            lines.Add("… and " + Count(header.Folders.Count - MaxDetailsFolders, "more CAB folder"));
        return new("CAB folders", []) { Lines = lines };
    }

    private static InspectionSection Signature(InfoSource source, CabHeader header, CabSignatureArea? area,
        bool brokenReference, CabTrustSituation situation, SignatureTrustResult result, ICabTrustLease? lease,
        List<string> warnings, CancellationToken ct)
    {
        var facts = new AuthenticodeSignatureFacts();
        var fields = new List<(string, string)>();
        var lines = new List<string>(2);
        ReadOnlyMemory<byte> areaHash = default;
        bool areaRead = area is null;
        if (area is { } signature)
        {
            fields.Add(("Kind", "Authenticode (PKCS #7)"));
            fields.Add(("Size", Count(signature.Length, "byte")));
            try
            {
                byte[] blob = new byte[signature.Length];
                source.ReadExactly(signature.Offset, blob);
                areaRead = true;
                if (lease is not null) areaHash = SHA256.HashData(blob);
                AuthenticodeSignature.ReadCab(blob, facts);
            }
            catch (Exception error) when (error is AsnContentException or CryptographicException or EndOfStreamException)
            {
                warnings.Add(SignatureWarning + error.Message);
            }
            if (facts.Signatures > 1) facts.Fields.Add(("Signatures", $"{facts.Signatures} (the others nested in the first)"));
            fields.AddRange(facts.Fields);
            if (facts.Fields.Count != 0)
                lines.Add("The signer, time stamp and certificate fields are FileCat's own reading of the file. The Windows helper reports its verification result separately. The certificate and nested signature details come from the file."); // CAB-S-10
            if (facts.SignedHash is { } expected)
            {
                if (CabAuthenticodeDigest.NotComparedReason(header, facts.Algorithm) is { } reason)
                    fields.Add(("Signed hash matches the file", "not compared: " + reason)); // CAB-S-22
                else if (header.HeaderEnd <= header.CbCabinet)
                {
                    byte[] digest = CabAuthenticodeDigest.Compute(source, header, facts.Algorithm!.Value, ct);
                    fields.Add(("Signed hash matches the file", digest.AsSpan().SequenceEqual(expected)
                        ? "yes, the recorded digest matches the bytes FileCat covers" // CAB-S-20
                        : "no, the recorded digest differs from the bytes FileCat covers")); // CAB-S-21
                }
                if (fields[^1].Item1 == "Signed hash matches the file")
                    lines.Add("This compares only the recorded content digest. FileCat does not verify its signature, the signer, or the separate cabinet-size hash."); // CAB-S-23
            }
        }
        if (lease is not null)
            result = !brokenReference && areaRead
                ? lease.Verify(areaHash, ct)
                : new(SignatureTrustOutcome.Unavailable, 0, null);
        if (result.Outcome == SignatureTrustOutcome.Checked &&
            (result.Embedded == 0 && fields.Any(field => field == ("Signed hash matches the file", "no, the recorded digest differs from the bytes FileCat covers")) ||
             result.Embedded == unchecked((int)0x80096010) && fields.Any(field => field == ("Signed hash matches the file", "yes, the recorded digest matches the bytes FileCat covers"))))
            lines.Add("FileCat's own comparison disagrees with Windows' result; rely on Windows' result."); // CAB-S-24
        fields.Insert(0, ("Status", TrustStatus(situation, result, area is not null, brokenReference)));
        return new("Signature", fields)
        {
            Children = facts.Certificates.Count != 0
                ? [new InspectionSection($"Certificates ({facts.Certificates.Count})", [])
                    { Table = new(["Subject", "Issuer", "Valid from", "Valid to", "Thumbprint (SHA-1)"], facts.Certificates) }]
                : [],
            Lines = lines,
        };
    }

    internal static string TrustStatus(CabTrustSituation situation, SignatureTrustResult result, bool carriesSignature, bool brokenReference)
    {
        if (brokenReference)
            return "The header refers to a signature that is not where it says. FileCat reads no signature from this file."; // CAB-S-32
        if (situation == CabTrustSituation.NotWindows)
            return carriesSignature
                ? "Signature area present. Windows verification is unavailable on this platform." // CAB-S-30
                : "No signature in the file."; // CAB-S-34
        if (situation == CabTrustSituation.NotALocalFile || situation == CabTrustSituation.Asked && result.Outcome == SignatureTrustOutcome.NotLocal)
            return carriesSignature
                ? "Signature area present. Windows verification requires the original cabinet as a file on a local NTFS or ReFS volume." // CAB-S-33
                : "No signature in the file.";
        if (situation == CabTrustSituation.NoVerifier)
            return carriesSignature
                ? "Present, not verified: FileCat does not check signatures or trust here" // CAB-S-35
                : "No signature in the file (a catalog on this computer may still list it)."; // CAB-S-36
        if (result.Outcome == SignatureTrustOutcome.Checked)
        {
            const int noSignature = unchecked((int)0x800B0100);
            const int badDigest = unchecked((int)0x80096010);
            if (!carriesSignature)
            {
                // An embedded success (or any code other than NOSIGNATURE) contradicts the structural probe.
                if (result.Embedded != noSignature) result = new(SignatureTrustOutcome.Unavailable, 0, null);
                // The helper declined to ask Windows about a catalog: whether one accepts the file was not checked.
                else if (result.Catalog == SignatureTrustAnswer.RootNotAdded)
                    return "No signature in the file. Whether a catalog on this computer lists it was not checked: Windows might add a root certificate to this computer to check it."; // CAB-S-37
                else if (result.Catalog == SignatureTrustAnswer.DistrustedNotChecked)
                    return "No signature in the file. Whether a catalog on this computer lists it was not checked: a certificate of its signature is distrusted on this computer."; // CAB-S-37
                else return result.Catalog == 0
                    ? "There is no signature area in the file. FileCat's Windows verification helper reports an accepted catalog covering this file. Revocation was not checked. The catalog signer is not shown." // CAB-S-03
                    : "There is no signature area in the file. FileCat's Windows verification helper found no catalog that Windows accepted in this check."; // CAB-S-04
            }
            else
            {
                string hex = FormattableString.Invariant($"0x{result.Embedded:X8}");
                // The helper declined to ask Windows: its check would add a root certificate (EMBEDDED_AND_SIGNATURES §3.3).
                if (result.Embedded == SignatureTrustAnswer.RootNotAdded)
                    return "Present, not checked: Windows might add a root certificate to this computer to check it."; // CAB-S-31
                // The helper declined, and every chain that needs a root is distrusted: the distrust is the reason.
                if (result.Embedded == SignatureTrustAnswer.DistrustedNotChecked)
                    return "Present, not checked: a certificate of the signature is distrusted on this computer."; // CAB-S-31
                if (result.Embedded == 0)
                    return result.Catalog == 0
                        ? "FileCat's Windows verification helper reports that Windows accepted the embedded signature and a catalog covering this file. Revocation was not checked." // CAB-S-02
                        : "FileCat's Windows verification helper reports that Windows accepted the embedded signature. Revocation was not checked."; // CAB-S-01
                if (result.Embedded == badDigest)
                    return "FileCat's Windows verification helper reports a digest mismatch."; // CAB-S-05
                if (result.Catalog == 0)
                    return $"FileCat's Windows verification helper did not accept the embedded signature (code {hex}) and reports an accepted catalog covering this file. Revocation was not checked."; // CAB-S-12
                return result.Embedded switch
                {
                    noSignature => $"FileCat's Windows verification helper did not accept the embedded signature (code {hex}).", // CAB-S-09
                    unchecked((int)0x800B0109) => "FileCat's Windows verification helper reports that the certificate chain ends in an untrusted root.", // CAB-S-06
                    unchecked((int)0x800B010A) => "FileCat's Windows verification helper could not build the certificate chain with the information available offline.", // CAB-S-07
                    unchecked((int)0x800B0101) => "FileCat's Windows verification helper reports a certificate was outside its validity period at the time Windows used.", // CAB-S-08a
                    unchecked((int)0x800B0111) => "FileCat's Windows verification helper reports the signing certificate is explicitly distrusted on this computer.", // CAB-S-08c
                    unchecked((int)0x800B0004) => "FileCat's Windows verification helper reports Windows does not trust the signer for this purpose.", // CAB-S-08d
                    _ => $"FileCat's Windows verification helper did not accept the embedded signature (code {hex}).", // CAB-S-09
                };
            }
        }
        string reason = result.Outcome switch
        {
            SignatureTrustOutcome.TimedOut => "Windows did not answer in time.",
            SignatureTrustOutcome.FileChanged => "the file changed during the check, or another program was writing it.",
            SignatureTrustOutcome.NotACabinet => "Windows does not treat this file as a cabinet.",
            _ => "FileCat's helper for this check is not available.",
        };
        return carriesSignature ? "Present, not checked: " + reason // CAB-S-31
            : "No signature in the file. Whether a catalog on this computer lists it was not checked: " + reason; // CAB-S-37
    }

    private static string Count(int count, string singular) => count.ToString("N0", CultureInfo.InvariantCulture)
        + " " + singular + (count == 1 ? "" : "s");
    private static string Hex(ushort value) => FormattableString.Invariant($"0x{value:X4}");
    private static string Name(ReadOnlyMemory<byte>? value) => CabTexts.ShortName(CabNames.Decode(value.GetValueOrDefault().Span, 0, out _, out _));
    private static string Bytes(ReadOnlySpan<byte> value) => BitConverter.ToString(value.ToArray()).Replace('-', ' ');

    private sealed class InfoSource(IContentSource source, CancellationToken ct) : ICabSource
    {
        public long Length { get; } = source.Length;

        public void ReadExactly(long offset, Span<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                ct.ThrowIfCancellationRequested();
                int count = source.Read(offset, buffer[..Math.Min(buffer.Length, 64 * 1024)]);
                if (count == 0) throw new EndOfStreamException();
                buffer = buffer[count..];
                offset += count;
            }
        }
    }
}
