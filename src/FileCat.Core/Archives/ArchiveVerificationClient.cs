using FileCat.Core.Archives.Cab;
using FileCat.Core.Diagnostics;

namespace FileCat.Core.Archives;

/// <summary>Parent-bound verification evidence, never pathname/publication authority or a substitute for native rereview.</summary>
public sealed class ArchiveVerificationResult
{
    public ArchiveObjectVersion Stage { get; }
    public string ManifestDigest { get; }
    public string ContentDigest { get; }
    public string MetadataDigest { get; }
    internal ArchiveWriteManifest ObservedManifest { get; }
    internal ArchiveVerificationResult(ArchiveObjectVersion stage, ArchiveWriteManifest manifest)
    { Stage = stage; ManifestDigest = manifest.Digest; ContentDigest = manifest.ContentDigest; MetadataDigest = manifest.MetadataDigest; ObservedManifest = manifest; }
}

/// <summary>
/// Launches a fresh role-bound read-only worker over the sealed parent's stage grant. The worker never receives the
/// expected manifest or chooses the stage identity. Acceptance requires a complete independent catalog, exact match,
/// terminal EOF, successful exit, final resource/diagnostic checks and actual reaping. No in-process codec fallback.
/// The caller retains native identity/content/metadata leases and must rereview them before publication.
/// </summary>
public sealed class ArchiveVerificationClient
{
    private readonly ArchiveAssessmentClient worker;
    private readonly ushort protocolVersion;
    internal bool UsesSecretProtocol => protocolVersion == ArchiveWorkerProtocol.SecretVersion;
    public ArchiveVerificationClient(Func<Guid, TimeSpan, IArchiveWorkerProcess> launchFreshVerifier, ArchiveWorkerQueue? queue = null,
        ushort protocolVersion = ArchiveWorkerProtocol.Version)
    {
        ArgumentNullException.ThrowIfNull(launchFreshVerifier);
        worker = new(launchFreshVerifier, queue ?? ArchiveWorkerQueue.Shared, TimeSpan.FromSeconds(30), TimeSpan.FromHours(12), verification: true, protocolVersion: protocolVersion);
        this.protocolVersion = protocolVersion;
    }

    public async Task<ArchiveVerificationResult> VerifyAsync(ArchiveObjectVersion sealedStage, ArchiveWriteManifest expected,
        Func<Stream> openPinnedStage, CancellationToken ct, ArchiveWorkerSecretGrant? password = null,
        IReadOnlyList<(int Output, string Witness)>? requiredWitnesses = null,
        IReadOnlyList<int>? encodedFolders = null, ArchiveCabVerificationProof? cabProof = null)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(sealedStage); ArgumentNullException.ThrowIfNull(expected); ArgumentNullException.ThrowIfNull(openPinnedStage);
            // Each endpoint uses complete strict framing/content observations; tolerant browsing cannot verify output.
            if (expected.Profile.Format is not (ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.TarZstd or ArchiveWriteFormat.Rar5 or ArchiveWriteFormat.SevenZip or ArchiveWriteFormat.Gzip or ArchiveWriteFormat.Bzip2 or ArchiveWriteFormat.Zstd or ArchiveWriteFormat.Zip or ArchiveWriteFormat.Cab))
                throw new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "This archive verification profile has not been implemented.");
            if (expected.Profile.Format == ArchiveWriteFormat.Rar5) _ = ArchiveRar5Features.Decode(expected.Features);
            else if (expected.Profile.Format == ArchiveWriteFormat.SevenZip) ArchiveSevenZipEncoding.ValidateFeatures(expected.Members, ArchiveSevenZipFeatures.Decode(expected.Features));
            else if (expected.Profile.Format == ArchiveWriteFormat.Zip) ArchiveZipFeatures.Validate(expected.Features);
            else if (expected.Profile.Format == ArchiveWriteFormat.Cab)
                ArchiveCabFeatures.Validate(expected.Features, expected.Members.Count);
            else if (ArchiveStandalone.IsStandalone(expected.Profile.Format))
            {
                ArchiveStandalone.Validate(expected.Profile, expected.Features);
                if (expected.Members is not [{ Name: ArchiveStandalone.MemberName, Type: ArchiveMemberType.File, Occurrence: 0 }])
                    throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "A compressed file's expectation must describe exactly one payload.");
            }
            else if (expected.Profile.Format is ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.TarZstd)
                ArchiveTarFeatures.Validate(expected.Profile, expected.Features);
            else throw new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "This archive verification profile has not been implemented.");
            if (expected.Profile.Format == ArchiveWriteFormat.Cab)
                ValidateCabProof();
            else if (requiredWitnesses is not null || encodedFolders is not null || cabProof is not null)
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest,
                    "CAB physical proof fields are valid only for a CAB verification.");
            ct.ThrowIfCancellationRequested();
            ArchiveAssessment observed;
            try
            {
                observed = await worker.AssessAsync(new(expected.Profile, sealedStage.Length, sealedStage.Sha256),
                    openPinnedStage, ct, password, expected.Members.Count).ConfigureAwait(false);
            }
            catch (ArchiveWriteException error) when (expected.Profile.Format == ArchiveWriteFormat.Cab &&
                                                       error.Reason == ArchiveWriteReason.InvalidArchive)
            {
                using var stageView = openPinnedStage();
                int? bad = CabPhysicalVerification.FirstBadChecksum(stageView, expected.Features, ct);
                if (bad is { } folder)
                    throw encodedFolders!.Contains(folder)
                        ? CabPhysicalVerification.ChecksumMismatch() : CabPhysicalVerification.RawMismatch();
                throw;
            }
            ct.ThrowIfCancellationRequested();
            if (observed.SourceLength != sealedStage.Length || observed.SourceSha256 != sealedStage.Sha256 ||
                observed.Manifest.Digest != expected.Digest || observed.Manifest.ContentDigest != expected.ContentDigest ||
                observed.Manifest.MetadataDigest != expected.MetadataDigest)
                throw new ArchiveWriteException(ArchiveWriteReason.VerificationFailed,
                    "The fresh archive verifier did not match the complete expected member order, content and metadata. The archive remains unpublished.");
            if (expected.Profile.Format == ArchiveWriteFormat.Cab)
            {
                if (observed.FolderWitnesses is null) throw CabPhysicalVerification.RawMismatch();
                CabPhysicalObservation physical;
                try
                {
                    using var stageView = openPinnedStage();
                    physical = CabPhysicalVerification.Inspect(stageView, observed.Manifest, observed.FolderWitnesses, ct);
                }
                catch (ArchiveWriteException error) when (error.Reason is ArchiveWriteReason.ProtocolViolation or ArchiveWriteReason.SourceChanged)
                {
                    // The parent's own calculation decides the checksum fields of an encoded CAB folder whatever the worker
                    // reported: a field other than the value its record computes to, a stored zero included, is CAB-V-02.
                    using var checkView = openPinnedStage();
                    throw CabPhysicalVerification.FirstBadChecksum(checkView, expected.Features, ct, encodedFolders) is { } folder &&
                        encodedFolders!.Contains(folder) ? CabPhysicalVerification.ChecksumMismatch() : CabPhysicalVerification.RawMismatch();
                }
                foreach (var (index, digest) in requiredWitnesses!)
                    if (observed.FolderWitnesses[index].Sha256 != digest ||
                        observed.FolderWitnesses[index].RunBytes != physical.Runs[index].Length)
                        throw CabPhysicalVerification.RawMismatch();
                foreach (int index in encodedFolders!)
                    if (observed.FolderWitnesses[index].IncorrectZeroChecksums != 0)
                        throw CabPhysicalVerification.ChecksumMismatch();
                if (cabProof!.Snapshot &&
                    (cabProof.Original!.Reviewed.Version.Length != sealedStage.Length ||
                     cabProof.Original.Reviewed.Version.Sha256 != sealedStage.Sha256))
                    throw CabPhysicalVerification.RawMismatch();
                var rawMap = cabProof.Snapshot
                    ? Enumerable.Range(0, physical.Runs.Count).Select(i => (Output: i, Source: i)).ToArray()
                    : cabProof.RawMap;
                if (rawMap.Count != 0)
                {
                    using var sourceView = cabProof.Original!.File.OpenReadView(cabProof.Original.Reviewed, ct);
                    using var stageView = openPinnedStage();
                    CabPhysicalVerification.CompareRaw(sourceView, stageView, physical, rawMap, ct);
                }
            }
            return new(sealedStage, observed.Manifest);

            void ValidateCabProof()
            {
                if (requiredWitnesses is null || encodedFolders is null || cabProof is null)
                    throw InvalidProof();
                int folders = ArchiveCabFeatures.FolderCount(expected.Features);
                bool[] covered = new bool[folders];
                var rawOutputs = new HashSet<int>();
                foreach (var (index, digest) in requiredWitnesses)
                {
                    if (index < 0 || index >= folders || covered[index]) throw InvalidProof();
                    ArchiveWritePolicy.ValidateDigest(digest);
                    covered[index] = true;
                    rawOutputs.Add(index);
                }
                foreach (int index in encodedFolders)
                {
                    if (index < 0 || index >= folders || covered[index]) throw InvalidProof();
                    covered[index] = true;
                }
                if (covered.Any(value => !value)) throw InvalidProof();
                if (cabProof.Snapshot && (encodedFolders.Count != 0 || requiredWitnesses.Count != folders) ||
                    !cabProof.Snapshot && cabProof.RawMap.Count != requiredWitnesses.Count ||
                    requiredWitnesses.Count != 0 && cabProof.Original is null)
                    throw InvalidProof();
                if (cabProof.Original is null) return;
                using var sourceView = cabProof.Original.File.OpenReadView(cabProof.Original.Reviewed, ct);
                int sourceFolders = CabPhysicalVerification.SourceFolderCount(sourceView, ct);
                var seenSource = new HashSet<int>();
                foreach (var (output, source) in cabProof.Snapshot
                    ? Enumerable.Range(0, folders).Select(i => (Output: i, Source: i)) : cabProof.RawMap)
                    if (!rawOutputs.Contains(output) || source < 0 || source >= sourceFolders ||
                        !seenSource.Add(source)) throw InvalidProof();
            }
        }
        catch (ArchiveWriteException error) when (expected?.Profile.Format == ArchiveWriteFormat.Cab &&
                                                 error.Data[CabTexts.RefusalIdKey] is "CAB-V-01" or "CAB-V-02")
        {
            AppLog.Warn("CAB verification failed: " + error.Data[CabTexts.RefusalIdKey]);
            throw;
        }
        finally { password?.Dispose(); }
    }

    private static ArchiveWriteException InvalidProof() => new(ArchiveWriteReason.InvalidRequest,
        "The CAB folder verification map is incomplete or inconsistent.");
}
