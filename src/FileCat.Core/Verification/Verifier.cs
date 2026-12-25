using System.Security.Cryptography;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Operations;

namespace FileCat.Core.Verification;

/// <summary>
/// A file's verification state, worst first: a mismatch or a bad signature outranks everything else, and among good
/// results a trusted signature (authentic: its publisher made it) outranks a plain match (intact: it arrived whole).
/// </summary>
public enum VerificationState
{
    Differs,
    SignatureBad,
    Unreadable,
    SignatureUnknownKey,
    SignatureUnchecked,
    NotChecked,
    SignatureGood,
    Matches,
    /// <summary>A checksum file's or signature's own row, which nothing else covers: what it covers.</summary>
    Sidecar,
}

/// <summary>
/// What checking a file against its checksums and signatures found (D-57): a state, a short text for its row, and the
/// details for its tooltip (each claim, its source, and what an MD5, SHA-1, or CRC-32 match does and does not show).
/// </summary>
public sealed record VerificationResult(VerificationState State, LocalizedText Text, IReadOnlyList<LocalizedText> Details)
{
    /// <summary>When the file was read for this result (kept results are shown without reading it again).</summary>
    public DateTime? CheckedUtc { get; init; }

    /// <summary>The file changed a moment ago and was not read: ask again once it has been still (it may be being written).</summary>
    public bool Settling { get; init; }

    /// <summary>Each checksum compared with the file's own value, the strongest first: from a check just made (a kept result has none).</summary>
    public IReadOnlyList<ChecksumComparison> Checksums { get; init; } = [];

    /// <summary>Each signature checked, over the file or over a checksum file that lists it (as <see cref="Checksums"/>).</summary>
    public IReadOnlyList<SignatureCheck> Signatures { get; init; } = [];

    /// <summary>What a match does not show (MD5 is forgeable; an unsigned checksum proves no origin), also among <see cref="Details"/>.</summary>
    public IReadOnlyList<LocalizedText> Notes { get; init; } = [];

    public bool IsGood => State is VerificationState.Matches or VerificationState.SignatureGood;
    public bool IsBad => State is VerificationState.Differs or VerificationState.SignatureBad;
}

/// <summary>Hashes files for every algorithm their sidecars name in one pass, and puts the answers together.</summary>
public static class Verifier
{
    public const int BlockSize = 1 << 20;

    /// <summary>Each algorithm's value for the file, read once in 1 MiB blocks; <paramref name="progress"/> gets the bytes of each block.</summary>
    public static Dictionary<ChecksumKind, string> Hash(string path, IReadOnlyCollection<ChecksumKind> kinds, CancellationToken ct, Action<long>? progress = null)
    {
        using var stream = VerificationFileReader.OpenSequential(path);
        var hashes = kinds.Where(k => k != ChecksumKind.Crc32).Distinct().ToDictionary(k => k, k => IncrementalHash.CreateHash(k switch
        {
            ChecksumKind.Md5 => HashAlgorithmName.MD5,
            ChecksumKind.Sha1 => HashAlgorithmName.SHA1,
            ChecksumKind.Sha384 => HashAlgorithmName.SHA384,
            ChecksumKind.Sha512 => HashAlgorithmName.SHA512,
            _ => HashAlgorithmName.SHA256,
        }));
        bool crc = kinds.Contains(ChecksumKind.Crc32);
        uint crcValue = 0;
        try
        {
            var buffer = new byte[BlockSize];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var hash in hashes.Values) hash.AppendData(buffer, 0, n);
                if (crc) crcValue = Crc32.Append(crcValue, buffer.AsSpan(0, n));
                progress?.Invoke(n);
            }
            var result = hashes.ToDictionary(p => p.Key, p => Convert.ToHexStringLower(p.Value.GetHashAndReset()));
            if (crc) result[ChecksumKind.Crc32] = crcValue.ToString("x8");
            return result;
        }
        finally
        {
            foreach (var hash in hashes.Values) hash.Dispose();
        }
    }

    /// <summary>
    /// A file checked against its claims: its checksums compared (<paramref name="hash"/> gives the file's value for each
    /// algorithm, read or remembered), its signatures and those of the manifests that list it checked
    /// (<paramref name="checkSignature"/> checks one; <paramref name="manifestSignatures"/> finds a manifest's own).
    /// </summary>
    public static VerificationResult Check(IReadOnlyList<ChecksumClaim> checksums, IReadOnlyList<SignatureClaim> signatures,
        Func<IReadOnlyCollection<ChecksumKind>, IReadOnlyDictionary<ChecksumKind, string>> hash,
        Func<SignatureClaim, CancellationToken, SignatureResult> checkSignature, Func<string, IReadOnlyList<SignatureClaim>> manifestSignatures,
        CancellationToken ct)
    {
        // A bounded manifest can still repeat one file's claim thousands of times. Evaluate every claim,
        // but do not retain an unbounded tooltip/status in the result cache. Prefer adverse details when
        // the display limit is reached so a late mismatch remains identifiable by source and line.
        const int maxDetails = 64, maxTextParts = 16;
        var details = new List<LocalizedText>();
        var importantDetails = new List<bool>();
        var texts = new List<LocalizedText>();
        var importantTexts = new List<bool>();
        // The same claims, kept whole for the results of a check asked for (the comparisons, the signatures).
        var comparisons = new List<ChecksumComparison>();
        var importantComparisons = new List<bool>();
        var signatureChecks = new List<SignatureCheck>();
        var importantSignatures = new List<bool>();
        var notes = new List<LocalizedText>();
        long hiddenDetails = 0, hiddenTexts = 0, hiddenClaims = 0;
        VerificationState? state = null;
        bool hasManifestSignature = false, signedByTrustedKey = false;
        int differing = 0;
        static void Keep<T>(List<T> items, List<bool> priorities, ref long hidden, T item, bool important, int maximum)
        {
            if (items.Count < maximum - 1)
            {
                items.Add(item);
                priorities.Add(important);
                return;
            }
            if (important)
            {
                int replace = priorities.FindLastIndex(priority => !priority);
                if (replace >= 0)
                {
                    items.RemoveAt(replace);
                    priorities.RemoveAt(replace);
                    items.Add(item);
                    priorities.Add(true);
                }
            }
            hidden++;
        }
        // Each message shortens the names and the foreign text that it holds, so none is long.
        void Detail(LocalizedText message, bool important = false) => Keep(details, importantDetails, ref hiddenDetails, message, important, maxDetails);
        void Text(LocalizedText message, bool important = false) => Keep(texts, importantTexts, ref hiddenTexts, message, important, maxTextParts);
        void Note(LocalizedText message)
        {
            Detail(message, important: true);
            if (!notes.Contains(message)) notes.Add(message);
        }
        void Include(VerificationState next) => state = state is { } current && current < next ? current : next;
        if (checksums.Count > 0)
        {
            IReadOnlyDictionary<ChecksumKind, string> actual;
            try { actual = hash(checksums.Select(c => c.Kind).ToHashSet()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new VerificationResult(VerificationState.Unreadable, VerificationMsg.CannotBeReadText, [VerificationMsg.ItCouldNotReadErrorText(ErrorText.ForPeople(ex))]);
            }
            var matched = new List<string>();
            var differed = new List<string>();
            // Strongest first: SHA-512, SHA-384, SHA-256, SHA-1, MD5, CRC-32.
            foreach (var claim in checksums.OrderBy(c => Strength(c.Kind)))
            {
                string name = Checksums.Name(claim.Kind);
                string source = Path.GetFileName(claim.Source);
                var comparison = new ChecksumComparison(claim, actual[claim.Kind]);
                Keep(comparisons, importantComparisons, ref hiddenClaims, comparison, !comparison.Matches, maxDetails);
                if (comparison.Matches)
                {
                    if (!matched.Contains(name)) matched.Add(name);
                    Detail(VerificationMsg.AlgorithmMatchesNameLineLineText(name, source, claim.Line));
                }
                else
                {
                    if (!differed.Contains(name)) differed.Add(name);
                    Detail(VerificationMsg.AlgorithmDiffersNameLineLineSaysText(name, source, claim.Line, claim.Expected, actual[claim.Kind]), important: true);
                }
            }
            differing = differed.Count;
            if (differed.Count > 0)
            {
                Include(VerificationState.Differs);
                Text(VerificationMsg.AlgorithmsDifferText(Count.OneOrMany(differed.Count), Algorithms(differed, ListKind.Plain)), important: true);
                Note(VerificationMsg.ItNotFileChecksumDescribesItText);
            }
            else
            {
                Include(VerificationState.Matches);
                var kinds = checksums.Select(c => c.Kind).Distinct().ToList();
                var algorithms = Algorithms(matched, ListKind.Plain);
                Text(kinds.All(Checksums.IsCompatibilityOnly) ? VerificationMsg.AlgorithmsMatchIntegrityOnlyText(algorithms) : VerificationMsg.AlgorithmsMatchText(algorithms));
            }
            if (checksums.Any(c => Checksums.IsCompatibilityOnly(c.Kind)))
                Note(VerificationMsg.Md5Sha1Crc32ShowText);
            // A signature over a manifest vouches for the files it lists, as far as the hash that ties each file to it can:
            // MD5, SHA-1, and CRC-32 can be forged, so through them a file is intact, never proven authentic.
            foreach (string manifest in checksums.Select(c => c.Source).Distinct())
                foreach (var signature in manifestSignatures(Path.GetFileName(manifest)))
                {
                    var r = checkSignature(signature, ct);
                    string signatureName = Path.GetFileName(signature.Signature), manifestName = Path.GetFileName(manifest);
                    hasManifestSignature = true;
                    Keep(signatureChecks, importantSignatures, ref hiddenClaims, new SignatureCheck(signature, r, manifestName), r.State != VerificationState.SignatureGood, maxDetails);
                    Detail(VerificationMsg.SignatureOverManifestResultText(signatureName, manifestName, r.Text), important: r.State != VerificationState.SignatureGood);
                    var tied = checksums.Where(c => c.Source == manifest).Select(c => c.Kind).Distinct().ToList();
                    if (r.State == VerificationState.SignatureGood && tied.All(Checksums.IsCompatibilityOnly))
                    {
                        var weak = Algorithms(tied.Select(Checksums.Name), ListKind.And);
                        Include(VerificationState.Matches);
                        // Said of a file that matches: one that differs is neither intact nor authentic.
                        if (differed.Count == 0)
                        {
                            Text(VerificationMsg.ManifestSignedBySignerButAlgorithmsText(r.Signer ?? "", weak), important: true);
                            Note(VerificationMsg.SignatureGoodSignatureBySignerOverText(signatureName, r.Signer ?? "", manifestName, weak));
                        }
                        continue;
                    }
                    Include(r.State);
                    if (r.State == VerificationState.SignatureGood && differed.Count == 0) Text(VerificationMsg.ManifestSignedBySignerText(r.Signer ?? ""));
                    else if (r.State != VerificationState.SignatureGood) Text(VerificationMsg.ManifestResultText(Short(r)), important: true);
                }
        }
        foreach (var signature in signatures)
        {
            var r = checkSignature(signature, ct);
            signedByTrustedKey |= r.State == VerificationState.SignatureGood;
            Keep(signatureChecks, importantSignatures, ref hiddenClaims, new SignatureCheck(signature, r), r.State != VerificationState.SignatureGood, maxDetails);
            Detail(VerificationMsg.SignatureResultText(Path.GetFileName(signature.Signature), r.Text), important: r.State != VerificationState.SignatureGood);
            Include(r.State);
            Text(r.State == VerificationState.SignatureGood ? VerificationMsg.SignedBySignerText(r.Signer ?? "") : Short(r), important: r.State != VerificationState.SignatureGood);
        }
        // An unsigned checksum that matches proves no origin; a file a trusted key signed itself needs no such warning.
        if (checksums.Count > 0 && !hasManifestSignature && differing == 0 && !signedByTrustedKey)
            Note(VerificationMsg.ChecksumBesideItsFileShowsThatText);
        if (state is null) return new VerificationResult(VerificationState.NotChecked, LocalizedText.Empty, []);
        if (hiddenDetails > 0) details.Add(VerificationMsg.CountMoreClaimsSignaturesDetailsNotText(hiddenDetails));
        if (hiddenTexts > 0) texts.Add(VerificationMsg.CountMoreResultsText(hiddenTexts));
        if (hiddenClaims > 0) notes.Add(VerificationMsg.CountMoreClaimsSignaturesNotListedText(hiddenClaims, maxDetails - 1));
        return new VerificationResult(state.Value, Fmt.Parts([.. texts]), details)
        {
            Checksums = comparisons,
            Signatures = signatureChecks,
            Notes = notes,
        };
    }

    /// <summary>The names of checksums as one list ("SHA-256, MD5", "MD5 and SHA-1").</summary>
    internal static LocalizedText Algorithms(IEnumerable<string> names, ListKind kind) =>
        Fmt.List([.. names.Select(name => LocalizedText.Of(MessageArg.Code(name)))], kind);

    private static int Strength(ChecksumKind kind) => kind switch
    {
        ChecksumKind.Sha512 => 0,
        ChecksumKind.Sha384 => 1,
        ChecksumKind.Sha256 => 2,
        ChecksumKind.Sha1 => 3,
        ChecksumKind.Md5 => 4,
        _ => 5,
    };

    /// <summary>A signature's result in a few words for a row, after its state's mark ("✗ bad signature", "? signed by an unknown key").</summary>
    internal static LocalizedText Short(SignatureResult r) => r.State switch
    {
        VerificationState.SignatureBad => VerificationMsg.MarkBadText(Words(r)),
        VerificationState.SignatureUnknownKey => VerificationMsg.MarkUnsureText(Words(r)),
        _ => Words(r),
    };

    /// <summary>A signature's result in a few words without a mark ("bad signature", "signed by an unknown key").</summary>
    internal static LocalizedText Words(SignatureResult r) => r.Short ?? r.State switch
    {
        VerificationState.SignatureBad => VerificationMsg.BadSignatureText,
        VerificationState.SignatureUnknownKey => VerificationMsg.SignedByUnknownKeyText,
        _ => VerificationMsg.SignatureNotCheckedText,
    };
}

/// <summary>
/// What checking one signature found; <see cref="Signer"/> names who signed when the key is trusted, and
/// <see cref="Short"/>, when given, is the row's words for it without their mark (otherwise they follow from the state).
/// </summary>
public sealed record SignatureResult(VerificationState State, LocalizedText Text, string? Signer = null, LocalizedText? Short = null);
