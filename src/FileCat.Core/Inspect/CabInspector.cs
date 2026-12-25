using System.Formats.Asn1;
using System.Security.Cryptography;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using static FileCat.Core.Inspect.ReportValues;

namespace FileCat.Core.Inspect;

internal static class CabInspector
{
    internal const int MaxDetailsFolders = 64; // C-CAB-DETAILS-FOLDERS
    private static LocalizedText Format => InspectMsg.MicrosoftCabinetReportText("1.3");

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
            catch (InvalidDataException error) { return new(Format, [], [ErrorText.ForPeople(error)]); }
            catch (EndOfStreamException) { return new(Format, [], [CabTexts.NotCabinet(CabMsg.HeaderPointsOutsideFileText)]); }

            var warnings = new List<LocalizedText>();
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
        var fields = new List<InspectionField>
        {
            (InspectMsg.SizeText, InspectMsg.SizeStatedInHeaderFileHasText(header.CbCabinet, length)),
            (InspectMsg.ContentsText, InspectMsg.FilesInCabFoldersText(InspectMsg.FilesInCabinetText(header.DeclaredFileCount), header.Folders.Count)),
        };
        if ((header.Flags & (CabFormat.HasPrevious | CabFormat.HasNext)) != 0)
        {
            fields.Add((InspectMsg.CabinetSetText, Fmt.Clauses(
                InspectMsg.CabinetNumberOfSetText(header.ICabinet + 1, header.SetId),
                header.CabinetPrev is null ? null : InspectMsg.PreviousCabinetText(Name(header.CabinetPrev), Name(header.DiskPrev)),
                header.CabinetNext is null ? null : InspectMsg.NextCabinetText(Name(header.CabinetNext), Name(header.DiskNext)))));
        }
        int unknownFlags = header.Flags & ~7;
        fields.Add((InspectMsg.HeaderFlagsText, Fmt.Clauses(Code(Bits(header.Flags)), unknownFlags == 0 ? null : InspectMsg.UnknownFlagsText(Bits(unknownFlags)))));
        if ((header.Reserved1 | header.Reserved2 | header.Reserved3) != 0)
            fields.Add((InspectMsg.ReservedHeaderFieldsInUseText, Code($"0x{header.Reserved1:X8}, 0x{header.Reserved2:X8}, 0x{header.Reserved3:X8}")));
        if ((header.Flags & CabFormat.HasReserve) != 0)
            fields.Add((InspectMsg.ReservedSpaceText, Fmt.List([InspectMsg.HeaderReserveBytesText(header.CbCFHeader), InspectMsg.EachCabFolderReserveBytesText(header.CbCFFolder),
                InspectMsg.EachDataBlockReserveBytesText(header.CbCFData)], ListKind.Plain)));
        if (header.CbCFHeader != 0 && area is null && !brokenReference)
            fields.Add((InspectMsg.HeaderReserveFirst64BytesText, Code(Dump(header.HeaderReserve.Span[..Math.Min(64, (int)header.CbCFHeader)]))));
        int utf8 = 0, legacy = 0;
        ushort used = 0;
        foreach (var file in header.Files)
        {
            used |= file.Attribs;
            if ((file.Attribs & CabFormat.Utf8Name) != 0) utf8++;
            else if (file.NameBytes.Span.ContainsAnyInRange((byte)128, byte.MaxValue)) legacy++;
        }
        if (utf8 != 0 || legacy != 0)
            fields.Add((InspectMsg.NamesText, Fmt.List([InspectMsg.NamesMarkedAsUtf8Text(utf8), InspectMsg.NamesOutsideAsciiWithoutMarkText(legacy)], ListKind.Plain)));
        int reserved = used & ~CabFormat.KnownAttributes;
        fields.Add((InspectMsg.AttributesUsedText, Fmt.Clauses(
            (used & CabFormat.KnownAttributes & ~CabFormat.Utf8Name) == 0 ? InspectMsg.NoneText : CabTexts.Attributes(used),
            reserved == 0 ? null : InspectMsg.ReservedAttributeBitsText(Bits(reserved)))));
        if (length > header.CbCabinet && area is null)
            fields.Add((InspectMsg.DataAfterCabinetText, LocalizedText.Of(MessageArg.Size(length - header.CbCabinet, SizeStyle.Unit))));
        if (header.FileTableDamage is { } damage)
            fields.Add((InspectMsg.FileListText, InspectMsg.DamagedAfterFilesText(header.Files.Count, damage)));
        return new(InspectMsg.CabinetText, fields);
    }

    private static InspectionSection Folders(CabHeader header)
    {
        var lines = new List<LocalizedText>(Math.Min(header.Folders.Count, MaxDetailsFolders) + 1);
        for (int i = 0; i < Math.Min(header.Folders.Count, MaxDetailsFolders); i++)
        {
            var folder = header.Folders[i];
            lines.Add(Fmt.Clauses(
                InspectMsg.CabFolderLineText(i + 1, CabTexts.Method(folder.TypeCompress), folder.CCFData, folder.CoffCabStart),
                header.CbCFFolder == 0 ? null : InspectMsg.FolderReserveText(Dump(folder.Reserve.Span[..Math.Min(64, folder.Reserve.Length)]))));
        }
        if (header.Folders.Count > MaxDetailsFolders) lines.Add(InspectMsg.MoreCabFoldersText(header.Folders.Count - MaxDetailsFolders));
        return new(InspectMsg.CabFoldersText, []) { Lines = lines };
    }

    private static InspectionSection Signature(InfoSource source, CabHeader header, CabSignatureArea? area,
        bool brokenReference, CabTrustSituation situation, SignatureTrustResult result, ICabTrustLease? lease,
        List<LocalizedText> warnings, CancellationToken ct)
    {
        var facts = new AuthenticodeSignatureFacts();
        var fields = new List<InspectionField>();
        var lines = new List<LocalizedText>(2);
        ReadOnlyMemory<byte> areaHash = default;
        bool areaRead = area is null;
        // Whether the recorded digest equals the one FileCat computed; null when the two were not compared.
        bool? sameHash = null;
        if (area is { } signature)
        {
            fields.Add((InspectMsg.KindText, Code("Authenticode (PKCS #7)")));
            fields.Add((InspectMsg.SizeText, Bytes((ulong)signature.Length)));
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
                warnings.Add(InspectMsg.SignatureCouldNotBeReadText(ErrorText.ForPeople(error)));
            }
            if (facts.Signatures > 1) facts.Fields.Add((InspectMsg.SignaturesText, InspectMsg.OthersNestedInFirstText(facts.Signatures)));
            fields.AddRange(facts.Fields);
            if (facts.Fields.Count != 0) lines.Add(InspectMsg.SignerFieldsAreFileCatsReadingText);
            if (facts.SignedHash is { } expected)
            {
                LocalizedText? comparison = null;
                if (CabAuthenticodeDigest.NotComparedReason(header, facts.Algorithm) is { } reason)
                    comparison = InspectMsg.NotComparedText(reason);
                else if (header.HeaderEnd <= header.CbCabinet)
                {
                    byte[] digest = CabAuthenticodeDigest.Compute(source, header, facts.Algorithm!.Value, ct);
                    sameHash = digest.AsSpan().SequenceEqual(expected);
                    comparison = sameHash.Value ? InspectMsg.RecordedDigestMatchesText : InspectMsg.RecordedDigestDiffersText;
                }
                if (comparison is { } answer)
                {
                    fields.Add((InspectMsg.SignedHashMatchesFileText, answer));
                    lines.Add(InspectMsg.ComparesOnlyRecordedContentDigestText);
                }
            }
        }
        if (lease is not null)
            result = !brokenReference && areaRead
                ? lease.Verify(areaHash, ct)
                : new(SignatureTrustOutcome.Unavailable, 0, null);
        if (result.Outcome == SignatureTrustOutcome.Checked &&
            (result.Embedded == 0 && sameHash == false ||
             result.Embedded == unchecked((int)0x80096010) && sameHash == true))
            lines.Add(InspectMsg.ComparisonDisagreesWithWindowsText);
        fields.Insert(0, (InspectMsg.StatusText, TrustStatus(situation, result, area is not null, brokenReference)));
        return new(InspectMsg.SignatureText, fields)
        {
            Children = facts.Certificates.Count != 0 ? [SignedData.Section(facts.Certificates)] : [],
            Lines = lines,
        };
    }

    internal static LocalizedText TrustStatus(CabTrustSituation situation, SignatureTrustResult result, bool carriesSignature, bool brokenReference)
    {
        if (brokenReference) return InspectMsg.HeaderRefersToMisplacedSignatureText;
        if (situation == CabTrustSituation.NotWindows)
            return carriesSignature ? InspectMsg.WindowsVerificationUnavailableText : InspectMsg.NoSignatureInFileText;
        if (situation == CabTrustSituation.NotALocalFile || situation == CabTrustSituation.Asked && result.Outcome == SignatureTrustOutcome.NotLocal)
            return carriesSignature ? InspectMsg.VerificationNeedsLocalFileText : InspectMsg.NoSignatureInFileText;
        if (situation == CabTrustSituation.NoVerifier)
            return carriesSignature ? InspectMsg.SignaturePresentNotVerifiedText : InspectMsg.NoSignatureCatalogMayListItText;
        if (result.Outcome == SignatureTrustOutcome.Checked)
        {
            const int noSignature = unchecked((int)0x800B0100);
            const int badDigest = unchecked((int)0x80096010);
            if (!carriesSignature)
            {
                // An embedded success (or any code other than NOSIGNATURE) contradicts the structural probe.
                if (result.Embedded != noSignature) result = new(SignatureTrustOutcome.Unavailable, 0, null);
                // The helper declined to ask Windows about a catalog: whether one accepts the file was not checked.
                else if (result.Catalog == SignatureTrustAnswer.RootNotAdded) return InspectMsg.CatalogNotCheckedRootMissingText;
                else if (result.Catalog == SignatureTrustAnswer.DistrustedNotChecked) return InspectMsg.CatalogNotCheckedDistrustedText;
                else return result.Catalog == 0 ? InspectMsg.NoSignatureCatalogAcceptedText : InspectMsg.NoSignatureNoCatalogAcceptedText;
            }
            else
            {
                // The helper declined to ask Windows: its check would add a root certificate (EMBEDDED_AND_SIGNATURES §3.3).
                if (result.Embedded == SignatureTrustAnswer.RootNotAdded) return InspectMsg.SignatureNotCheckedRootMissingText;
                // The helper declined, and every chain that needs a root is distrusted: the distrust is the reason.
                if (result.Embedded == SignatureTrustAnswer.DistrustedNotChecked) return InspectMsg.SignatureNotCheckedDistrustedText;
                if (result.Embedded == 0) return result.Catalog == 0 ? InspectMsg.SignatureAndCatalogAcceptedText : InspectMsg.SignatureAcceptedText;
                if (result.Embedded == badDigest) return InspectMsg.SignatureDigestMismatchText;
                if (result.Catalog == 0) return InspectMsg.SignatureNotAcceptedCatalogAcceptedText($"0x{result.Embedded:X8}");
                return result.Embedded switch
                {
                    unchecked((int)0x800B0109) => InspectMsg.CertificateChainEndsInUntrustedRootText,
                    unchecked((int)0x800B010A) => InspectMsg.CertificateChainNotBuiltOfflineText,
                    unchecked((int)0x800B0101) => InspectMsg.CertificateOutsideValidityPeriodText,
                    unchecked((int)0x800B0111) => InspectMsg.SigningCertificateDistrustedText,
                    unchecked((int)0x800B0004) => InspectMsg.SignerNotTrustedForPurposeText,
                    _ => InspectMsg.SignatureNotAcceptedText($"0x{result.Embedded:X8}"),
                };
            }
        }
        var outcome = result.Outcome is SignatureTrustOutcome.TimedOut or SignatureTrustOutcome.FileChanged or SignatureTrustOutcome.NotACabinet
            ? result.Outcome : SignatureTrustOutcome.Unavailable;
        return carriesSignature ? InspectMsg.SignatureNotCheckedText(outcome) : InspectMsg.CatalogNotCheckedText(outcome);
    }

    [return: Technical]
    private static string Bits(int value) => $"0x{value:X4}";
    private static string Name(ReadOnlyMemory<byte>? value) => CabNames.Decode(value.GetValueOrDefault().Span, 0, out _, out _);
    [return: Technical]
    private static string Dump(ReadOnlySpan<byte> value) => BitConverter.ToString(value.ToArray()).Replace('-', ' ');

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
