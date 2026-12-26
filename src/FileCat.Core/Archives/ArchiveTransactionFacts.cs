using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

// These are durable parent facts, not worker instructions or permission to mutate a named path.
public enum ArchiveTransactionPhase
{
    Reserved = 0, Rebuilding = 1, Verifying = 2, ReadyToPublish = 3, Publishing = 4,
    Reconciling = 5, Cleaning = 6, Committed = 7, CommittedWithRetainedArtifacts = 8,
    NotCommitted = 9, RolledBack = 10, NeedsReview = 11, Finalizing = 12,
}

public static class ArchiveTransactionPhaseText
{
    public static LocalizedText DisplayName(this ArchiveTransactionPhase phase) => NamesMsg.ArchiveTransactionPhaseNameText(phase);
}

public sealed record ArchiveObjectVersion
{
    public string Identity { get; }
    public long Length { get; }
    public string Sha256 { get; }

    public ArchiveObjectVersion(string identity, long length, string sha256)
    {
        ArchiveTransactionFacts.ValidateText(identity, 4096);
        if (length < 0 || length > ArchiveWritePolicy.MaxPhysicalBytes)
            throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveObjectLengthOutsideSupportedRangeText);
        ArchiveWritePolicy.ValidateDigest(sha256);
        Identity = identity; Length = length; Sha256 = sha256;
    }
}

/// <summary>
/// A complete immutable snapshot repeated at every durable transition. Paths are evidence only: recovery must acquire
/// fresh native object leases and compare identities, bytes and security metadata before any action.
/// </summary>
public sealed class ArchiveTransactionFacts
{
    public const int SchemaVersion = 5;
    public const int MaxArtifacts = 16;
    public const int MaxTransitions = 64;
    public Guid Nonce { get; }
    public int RecordVersion { get; }
    public int Sequence { get; }
    public ArchiveWriteProfile Profile { get; }
    public ArchiveTransactionPhase Phase { get; }
    public string ArchivePath { get; }
    public string ParentIdentity { get; }
    public ArchiveObjectVersion? Original { get; }
    public string StagePath { get; }
    public string? StageIdentity { get; }
    public long StageMaximumLength { get; }
    public ReadOnlyCollection<ArchiveSidecarFacts> Sidecars { get; }
    public ArchiveObjectVersion? VerifiedStage { get; }
    public ArchiveObjectVersion? FinalizedStage { get; }
    public string? RetainedPath { get; }
    public string? ManifestPath { get; }
    public ArchiveObjectVersion? Manifest { get; }
    public string? OriginEvidencePath { get; }
    public string? OriginEvidenceIdentity { get; }
    public int? OriginEvidenceSources { get; }
    public ArchiveObjectVersion? OriginEvidence { get; }
    public string? SecuritySnapshotSha256 { get; }
    public ArchiveObjectVersion? Published { get; }
    public ArchiveObjectVersion? Retired { get; }
    public ReadOnlyCollection<string> UnresolvedArtifacts { get; }
    public bool IsResolved => Phase is ArchiveTransactionPhase.Committed or ArchiveTransactionPhase.NotCommitted or ArchiveTransactionPhase.RolledBack;

    public ArchiveTransactionFacts(Guid nonce, int sequence, ArchiveWriteProfile profile, ArchiveTransactionPhase phase,
        string archivePath, string parentIdentity, ArchiveObjectVersion? original, string stagePath, string? stageIdentity,
        ArchiveObjectVersion? verifiedStage = null, string? retainedPath = null, string? manifestPath = null,
        ArchiveObjectVersion? manifest = null, string? securitySnapshotSha256 = null,
        ArchiveObjectVersion? published = null, ArchiveObjectVersion? retired = null,
        IReadOnlyList<string>? unresolvedArtifacts = null, string? originEvidencePath = null,
        string? originEvidenceIdentity = null, int? originEvidenceSources = null, ArchiveObjectVersion? originEvidence = null,
        long stageMaximumLength = ArchiveWritePolicy.MaxPhysicalBytes, IReadOnlyList<ArchiveSidecarFacts>? sidecars = null,
        ArchiveObjectVersion? finalizedStage = null)
        : this(SchemaVersion, nonce, sequence, profile, phase, archivePath, parentIdentity, original, stagePath, stageIdentity,
            verifiedStage, retainedPath, manifestPath, manifest, securitySnapshotSha256, published, retired, unresolvedArtifacts,
            originEvidencePath, originEvidenceIdentity, originEvidenceSources, originEvidence, stageMaximumLength, sidecars, finalizedStage ?? verifiedStage)
    { }

    // Earlier schemas are read-only. Only schema 1 necessarily lacks complete provenance evidence.
    private ArchiveTransactionFacts(int recordVersion, Guid nonce, int sequence, ArchiveWriteProfile profile, ArchiveTransactionPhase phase,
        string archivePath, string parentIdentity, ArchiveObjectVersion? original, string stagePath, string? stageIdentity,
        ArchiveObjectVersion? verifiedStage, string? retainedPath, string? manifestPath, ArchiveObjectVersion? manifest,
        string? securitySnapshotSha256, ArchiveObjectVersion? published, ArchiveObjectVersion? retired,
        IReadOnlyList<string>? unresolvedArtifacts, string? originEvidencePath, string? originEvidenceIdentity,
        int? originEvidenceSources, ArchiveObjectVersion? originEvidence, long stageMaximumLength, IReadOnlyList<ArchiveSidecarFacts>? sidecars,
        ArchiveObjectVersion? finalizedStage)
    {
        if (recordVersion is not (1 or 2 or 3 or 4 or SchemaVersion)) throw Fault.New<ArgumentException>(ArchivesMsg.UnsupportedArchiveTransactionSchemaText);
        if (recordVersion < 4 && phase == ArchiveTransactionPhase.Finalizing) throw Fault.New<ArgumentException>(ArchivesMsg.ThisArchivePhaseNotPartRecordedText);
        if (nonce == Guid.Empty || sequence is < 1 or > MaxTransitions || !Enum.IsDefined(phase))
            throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveTransactionPhaseSequenceInvalidText);
        ArgumentNullException.ThrowIfNull(profile);
        ValidatePath(archivePath); ValidateText(parentIdentity, 4096); ValidatePath(stagePath);
        if (stageIdentity is not null) ValidateText(stageIdentity, 4096);
        if (stageMaximumLength < 0 || stageMaximumLength > ArchiveWritePolicy.MaxPhysicalBytes ||
            verifiedStage?.Length > stageMaximumLength)
            throw Fault.New<ArgumentException>(ArchivesMsg.StageExceedsItsReservedPhysicalBoundText);
        if (stageIdentity is null && (recordVersion < 3 || phase is not (ArchiveTransactionPhase.Reserved or ArchiveTransactionPhase.NeedsReview)))
            throw Fault.New<ArgumentException>(ArchivesMsg.StageWithoutRecordedIdentityMustRemainText);
        if (string.Equals(archivePath, stagePath, StringComparison.Ordinal)) throw Fault.New<ArgumentException>(ArchivesMsg.StageCannotArchiveText);
        if (original is not null && original.Identity == stageIdentity) throw Fault.New<ArgumentException>(ArchivesMsg.StageCannotAliasOriginalObjectText);
        if (verifiedStage is not null && verifiedStage.Identity != stageIdentity)
            throw Fault.New<ArgumentException>(ArchivesMsg.VerifiedStageDifferentObjectText);
        if (finalizedStage is not null && (finalizedStage.Identity != stageIdentity || finalizedStage.Length > stageMaximumLength ||
            verifiedStage is not null && finalizedStage != verifiedStage))
            throw Fault.New<ArgumentException>(ArchivesMsg.FinalizedStageDiffersFromItsReservedText);
        if (retainedPath is not null)
        {
            ValidatePath(retainedPath);
            if (retainedPath == archivePath || retainedPath == stagePath) throw Fault.New<ArgumentException>(ArchivesMsg.RetainedNameNotDistinctText);
        }
        if ((manifestPath is null) != (manifest is null)) throw Fault.New<ArgumentException>(ArchivesMsg.ManifestEvidenceIncompleteText);
        if (manifestPath is not null)
        {
            ValidatePath(manifestPath);
            if (manifestPath == archivePath || manifestPath == stagePath || manifestPath == retainedPath ||
                manifest!.Length > ArchiveWritePolicy.MaxMetadataBytes)
                throw Fault.New<ArgumentException>(ArchivesMsg.ManifestEvidenceInvalidText);
            if (manifest.Identity == stageIdentity || manifest.Identity == original?.Identity)
                throw Fault.New<ArgumentException>(ArchivesMsg.ManifestCannotAliasArchiveObjectText);
        }
        if ((originEvidencePath is null) != (originEvidenceIdentity is null) ||
            (originEvidencePath is null) != (originEvidenceSources is null) || originEvidence is not null && originEvidencePath is null)
            throw Fault.New<ArgumentException>(ArchivesMsg.OriginEvidenceReservationIncompleteText);
        if (originEvidencePath is not null)
        {
            ValidatePath(originEvidencePath); ValidateText(originEvidenceIdentity!, 4096);
            if (originEvidencePath == archivePath || originEvidencePath == stagePath || originEvidencePath == retainedPath || originEvidencePath == manifestPath ||
                originEvidenceIdentity == stageIdentity || originEvidenceIdentity == original?.Identity || originEvidenceIdentity == manifest?.Identity ||
                originEvidenceSources < (original is null ? 0 : 1) || originEvidenceSources > ArchiveWritePolicy.MaxMembers + (original is null ? 0 : 1))
                throw Fault.New<ArgumentException>(ArchivesMsg.OriginEvidenceReservationAliasesArchiveArtifactText);
            if (originEvidence is not null && (originEvidence.Identity != originEvidenceIdentity ||
                                               originEvidence.Length < 52 + ArchiveWriteProfileEncoding.Length(profile) - ArchiveWriteProfileEncoding.LegacyBytes +
                                                   ArchiveOriginEvidenceWriter.MinFramedRecordBytes * (long)originEvidenceSources!.Value ||
                                               originEvidence.Length > ArchiveWritePolicy.MaxMetadataBytes))
                throw Fault.New<ArgumentException>(ArchivesMsg.FinalizedOriginEvidenceDifferentUnsupportedText);
        }
        if (securitySnapshotSha256 is not null) ArchiveWritePolicy.ValidateDigest(securitySnapshotSha256);
        bool publicationPhase = phase is ArchiveTransactionPhase.ReadyToPublish or ArchiveTransactionPhase.Publishing or
            ArchiveTransactionPhase.Reconciling or ArchiveTransactionPhase.Cleaning or ArchiveTransactionPhase.Committed or
            ArchiveTransactionPhase.CommittedWithRetainedArtifacts or ArchiveTransactionPhase.RolledBack;
        if (publicationPhase && (verifiedStage is null || manifest is null || securitySnapshotSha256 is null ||
                                recordVersion >= 2 && originEvidence is null ||
                                original is not null && retainedPath is null))
            throw Fault.New<ArgumentException>(ArchivesMsg.PublicationRequiresCompleteVerifiedStageManifestText);
        if (phase is ArchiveTransactionPhase.Cleaning or ArchiveTransactionPhase.Committed or ArchiveTransactionPhase.CommittedWithRetainedArtifacts &&
            (published is null || original is not null && retired is null))
            throw Fault.New<ArgumentException>(ArchivesMsg.CommittedArchiveRequiresActualPublicationRetiredText);
        if (published is not null && verifiedStage is not null && published != verifiedStage)
            throw Fault.New<ArgumentException>(ArchivesMsg.PublicationNotVerifiedStageObjectBytesText);
        if (retired is not null && original is null) throw Fault.New<ArgumentException>(ArchivesMsg.CreationCannotRetireOriginalText);
        if (phase is ArchiveTransactionPhase.Reserved or ArchiveTransactionPhase.Rebuilding or ArchiveTransactionPhase.Finalizing or ArchiveTransactionPhase.Verifying or
            ArchiveTransactionPhase.ReadyToPublish or ArchiveTransactionPhase.NotCommitted && (published is not null || retired is not null))
            throw Fault.New<ArgumentException>(ArchivesMsg.PublicationObservationsCannotPrecedePublicationText);
        if (phase is ArchiveTransactionPhase.Committed or ArchiveTransactionPhase.CommittedWithRetainedArtifacts && original != retired)
            throw Fault.New<ArgumentException>(ArchivesMsg.CommittedUpdateMustReconcileExactOriginalText);
        if (phase == ArchiveTransactionPhase.RolledBack && (original is null || retired is null))
            throw Fault.New<ArgumentException>(ArchivesMsg.RollbackRequiresActualRetiredOriginalEvidenceText);
        unresolvedArtifacts ??= [];
        if (unresolvedArtifacts.Count > MaxArtifacts) throw Fault.New<ArgumentException>(ArchivesMsg.TooManyUnresolvedArchiveArtifactsText);
        var frozenArtifacts = new string[unresolvedArtifacts.Count];
        var artifacts = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < frozenArtifacts.Length; i++)
        {
            string path = unresolvedArtifacts[i];
            ValidatePath(path);
            if (!artifacts.Add(path)) throw Fault.New<ArgumentException>(ArchivesMsg.DuplicateUnresolvedArchiveArtifactText);
            frozenArtifacts[i] = path;
        }
        if (phase is ArchiveTransactionPhase.Committed or ArchiveTransactionPhase.NotCommitted or ArchiveTransactionPhase.RolledBack && artifacts.Count != 0)
            throw Fault.New<ArgumentException>(ArchivesMsg.ResolvedTransactionCannotHaveUnresolvedArtifactsText);
        if (phase == ArchiveTransactionPhase.CommittedWithRetainedArtifacts && artifacts.Count == 0)
            throw Fault.New<ArgumentException>(ArchivesMsg.CleanupWarningMustNameItsRetainedText);
        sidecars ??= [];
        if (sidecars.Count >= MaxArtifacts || recordVersion < 4 && sidecars.Count != 0) throw Fault.New<ArgumentException>(ArchivesMsg.TooManyUnsupportedArchiveSidecarsText);
        var frozenSidecars = sidecars.ToArray();
        var roles = new HashSet<ArchiveSidecarRole>();
        var sidecarPaths = new HashSet<string>(StringComparer.Ordinal) { archivePath, stagePath };
        var sidecarIdentities = new HashSet<string>(StringComparer.Ordinal);
        if (retainedPath is not null) sidecarPaths.Add(retainedPath);
        if (stageIdentity is not null) sidecarIdentities.Add(stageIdentity);
        if (original is not null) sidecarIdentities.Add(original.Identity);
        foreach (var sidecar in frozenSidecars)
        {
            if (sidecar is null) throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveSidecarReservationMissingText);
            if (recordVersion < 5 && sidecar.Role == ArchiveSidecarRole.CreationMetadata)
                throw Fault.New<ArgumentException>(ArchivesMsg.ThisSidecarRoleNotPartRecordedText);
            if (sidecar.Role == ArchiveSidecarRole.CreationMetadata && phase != ArchiveTransactionPhase.NeedsReview && sidecar.Identity is not null && verifiedStage is null)
                throw Fault.New<ArgumentException>(ArchivesMsg.CreationMetadataCannotCreatedBeforeFreshText);
            if (!roles.Add(sidecar.Role) || !sidecarPaths.Add(sidecar.Path) ||
                sidecar.Identity is not null && !sidecarIdentities.Add(sidecar.Identity))
                throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveSidecarsHaveDuplicateRolesAliasText);
            if (sidecar.Role == ArchiveSidecarRole.OriginEvidence && (sidecar.OriginSources < (original is null ? 0 : 1) ||
                sidecar.OriginSources > ArchiveWritePolicy.MaxMembers + (original is null ? 0 : 1)))
                throw Fault.New<ArgumentException>(ArchivesMsg.SidecarLacksOriginalArchivesProvenanceScopeText);
            if (phase != ArchiveTransactionPhase.Reserved && phase != ArchiveTransactionPhase.NeedsReview &&
                (sidecar.Role is not (ArchiveSidecarRole.VerifiedOutput or ArchiveSidecarRole.CreationMetadata) || publicationPhase) && sidecar.Version is null)
                throw Fault.New<ArgumentException>(ArchivesMsg.TransactionCannotAdvanceBeforeItsRequiredText);
            if (phase is ArchiveTransactionPhase.Committed or ArchiveTransactionPhase.NotCommitted or ArchiveTransactionPhase.RolledBack && sidecar.Identity is null)
                throw Fault.New<ArgumentException>(ArchivesMsg.UnknownSidecarMustRemainAvailableReviewText);
        }
        if (frozenSidecars.Length != 0)
        {
            var creationMetadata = frozenSidecars.SingleOrDefault(s => s.Role == ArchiveSidecarRole.CreationMetadata);
            if (creationMetadata is not null && original is not null)
                throw Fault.New<ArgumentException>(ArchivesMsg.CreationMetadataCannotAuthorizeUpdateText);
            if (recordVersion >= 5 && original is null && publicationPhase &&
                (creationMetadata?.Version is null || securitySnapshotSha256 != creationMetadata.Version.Sha256))
                throw Fault.New<ArgumentException>(ArchivesMsg.NewFilePublicationRequiresSealedReservedText);
            if ((phase == ArchiveTransactionPhase.Verifying || publicationPhase) && finalizedStage is null)
                throw Fault.New<ArgumentException>(ArchivesMsg.FreshVerificationRequiresRecordedFinalizedNativeText);
            if (verifiedStage is not null && frozenSidecars.Any(s => s.Role == ArchiveSidecarRole.VerifiedOutput && s.Version is null))
                throw Fault.New<ArgumentException>(ArchivesMsg.VerifiedStageEvidenceRequiresItsReservedText);
            var expected = frozenSidecars.SingleOrDefault(s => s.Role == ArchiveSidecarRole.ExpectedOutput);
            if (manifest != expected?.Version || manifestPath != (expected?.Version is null ? null : expected.Path))
                throw Fault.New<ArgumentException>(ArchivesMsg.FinalManifestEvidenceDiffersFromItsText);
            var origin = frozenSidecars.SingleOrDefault(s => s.Role == ArchiveSidecarRole.OriginEvidence);
            if (originEvidence != origin?.Version || originEvidencePath != (origin?.Identity is null ? null : origin.Path) ||
                originEvidenceIdentity != origin?.Identity || originEvidenceSources != (origin?.Identity is null ? null : origin.OriginSources))
                throw Fault.New<ArgumentException>(ArchivesMsg.ProvenanceEvidenceDiffersFromItsReservedText);
        }
        RecordVersion = recordVersion; Nonce = nonce; Sequence = sequence; Profile = profile; Phase = phase; ArchivePath = archivePath;
        ParentIdentity = parentIdentity; Original = original; StagePath = stagePath; StageIdentity = stageIdentity; StageMaximumLength = stageMaximumLength;
        VerifiedStage = verifiedStage; FinalizedStage = finalizedStage; RetainedPath = retainedPath; ManifestPath = manifestPath; Manifest = manifest;
        OriginEvidencePath = originEvidencePath; OriginEvidenceIdentity = originEvidenceIdentity;
        OriginEvidenceSources = originEvidenceSources; OriginEvidence = originEvidence;
        SecuritySnapshotSha256 = securitySnapshotSha256; Published = published; Retired = retired;
        UnresolvedArtifacts = Array.AsReadOnly(frozenArtifacts);
        Sidecars = Array.AsReadOnly(frozenSidecars);
        // Individual path/identity ceilings do not imply that their simultaneous escaped forms fit a CRC line.
        // Refuse the combined snapshot before any journal append or corresponding namespace mutation.
        if (System.Text.Encoding.UTF8.GetByteCount(ToJson().ToJsonString()) > Jobs.JobJournal.MaxJournalLineBytes - 10)
            throw ArchiveWriteBudget.Limit();
    }

    internal static void ValidateText(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length > maxChars || text.IndexOf('\0') >= 0)
            throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveTransactionFieldEmptyTooLongText);
        try { _ = ArchiveWritePolicy.Utf8.GetByteCount(text); }
        catch (System.Text.EncoderFallbackException) { throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveTransactionFieldNotExactUtfText); }
    }

    internal static void ValidatePath(string path)
    {
        ValidateText(path, ArchiveWritePolicy.MaxNameChars);
        if (!Path.IsPathFullyQualified(path)) throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveTransactionPathMustAbsoluteText);
    }

    internal void ValidateAfter(ArchiveTransactionFacts? previous)
    {
        if (previous is null)
        {
            if (Sequence != 1 || Phase != ArchiveTransactionPhase.Reserved) throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveTransactionMustStartWithReservationText);
            return;
        }
        if (Sidecars.Count != previous.Sidecars.Count) throw Fault.New<ArgumentException>(ArchivesMsg.InitialSidecarReservationSetImmutableText);
        int advances = previous.StageIdentity is null && StageIdentity is not null ? 1 : 0;
        for (int i = 0; i < Sidecars.Count; i++) advances += Sidecars[i].AdvancesFrom(previous.Sidecars[i]);
        if (RecordVersion >= 4 && advances != 0 && Phase != previous.Phase)
            throw Fault.New<ArgumentException>(ArchivesMsg.ArtifactIdentityVersionEvidenceMustRecordedText);
        if (Sidecars.Count != 0 && (previous.FinalizedStage is null && FinalizedStage is not null &&
            (previous.Phase, Phase) != (ArchiveTransactionPhase.Finalizing, ArchiveTransactionPhase.Verifying) ||
            previous.VerifiedStage is null && VerifiedStage is not null &&
            (previous.Phase, Phase) != (ArchiveTransactionPhase.Verifying, ArchiveTransactionPhase.Verifying)))
            throw Fault.New<ArgumentException>(ArchivesMsg.FinalizedVerifiedStageEvidenceRecordedWrongText);
        bool verifiedSidecarAdvance = advances == 1 && previous.StageIdentity == StageIdentity && Sidecars.Where((s, i) => s != previous.Sidecars[i]).All(s =>
            s.Role == ArchiveSidecarRole.VerifiedOutput && previous.VerifiedStage is null || s.Role == ArchiveSidecarRole.CreationMetadata && previous.VerifiedStage is not null);
        if (RecordVersion != previous.RecordVersion || Nonce != previous.Nonce || Sequence != previous.Sequence + 1 || Profile != previous.Profile ||
            ArchivePath != previous.ArchivePath || ParentIdentity != previous.ParentIdentity || Original != previous.Original ||
            StagePath != previous.StagePath || StageMaximumLength != previous.StageMaximumLength ||
            previous.StageIdentity is not null && StageIdentity != previous.StageIdentity ||
            previous.RetainedPath is not null && RetainedPath != previous.RetainedPath ||
            previous.VerifiedStage is not null && VerifiedStage != previous.VerifiedStage ||
            previous.FinalizedStage is not null && FinalizedStage != previous.FinalizedStage ||
            previous.Manifest is not null && (Manifest != previous.Manifest || ManifestPath != previous.ManifestPath) ||
            previous.OriginEvidencePath is not null && (OriginEvidencePath != previous.OriginEvidencePath ||
                OriginEvidenceIdentity != previous.OriginEvidenceIdentity || OriginEvidenceSources != previous.OriginEvidenceSources) ||
            previous.OriginEvidence is not null && OriginEvidence != previous.OriginEvidence ||
            previous.SecuritySnapshotSha256 is not null && SecuritySnapshotSha256 != previous.SecuritySnapshotSha256 ||
            previous.Published is not null && Published != previous.Published || previous.Retired is not null && Retired != previous.Retired)
            throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveTransactionEvidenceChangedTransitionText);
        bool allowed = (previous.Phase, Phase) switch
        {
            (ArchiveTransactionPhase.Reserved, ArchiveTransactionPhase.Reserved) => RecordVersion >= 3 && advances == 1,
            (ArchiveTransactionPhase.Reserved, ArchiveTransactionPhase.Rebuilding) => true,
            (ArchiveTransactionPhase.Rebuilding, ArchiveTransactionPhase.Verifying) => Sidecars.Count == 0,
            (ArchiveTransactionPhase.Rebuilding, ArchiveTransactionPhase.Finalizing) => RecordVersion >= 4,
            (ArchiveTransactionPhase.Finalizing, ArchiveTransactionPhase.Verifying) => RecordVersion >= 4,
            (ArchiveTransactionPhase.Verifying, ArchiveTransactionPhase.Verifying) => RecordVersion >= 4 &&
                (verifiedSidecarAdvance && VerifiedStage == previous.VerifiedStage || advances == 0 && previous.VerifiedStage is null && VerifiedStage is not null),
            (ArchiveTransactionPhase.Verifying, ArchiveTransactionPhase.ReadyToPublish) => true,
            (ArchiveTransactionPhase.ReadyToPublish, ArchiveTransactionPhase.Publishing) => true,
            (ArchiveTransactionPhase.Publishing, ArchiveTransactionPhase.Reconciling) => true,
            (ArchiveTransactionPhase.Reconciling, ArchiveTransactionPhase.Cleaning or ArchiveTransactionPhase.RolledBack) => true,
            (ArchiveTransactionPhase.Cleaning, ArchiveTransactionPhase.Committed or ArchiveTransactionPhase.CommittedWithRetainedArtifacts) => true,
            (ArchiveTransactionPhase.Reserved or ArchiveTransactionPhase.Rebuilding or ArchiveTransactionPhase.Finalizing or ArchiveTransactionPhase.Verifying or
                ArchiveTransactionPhase.ReadyToPublish or ArchiveTransactionPhase.Publishing, ArchiveTransactionPhase.NotCommitted) => true,
            (_, ArchiveTransactionPhase.NeedsReview) => !previous.IsResolved && previous.Phase is not
                (ArchiveTransactionPhase.NeedsReview or ArchiveTransactionPhase.CommittedWithRetainedArtifacts),
            _ => false,
        };
        if (!allowed) throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveTransactionTransitionInvalidText);
    }

    internal JsonObject ToJson()
    {
        var node = new JsonObject
        {
        ["t"] = "archive-transaction", ["v"] = RecordVersion, ["nonce"] = Nonce.ToString("N"), ["sequence"] = Sequence,
        ["profile"] = ArchiveWriteProfileEncoding.ToJson(Profile),
        ["phase"] = Phase.ToString(), ["archive"] = ArchivePath, ["parent"] = ParentIdentity,
        ["original"] = VersionJson(Original), ["stage"] = StagePath, ["stageIdentity"] = StageIdentity,
        ["verified"] = VersionJson(VerifiedStage), ["retained"] = RetainedPath, ["manifestPath"] = ManifestPath,
        ["manifest"] = VersionJson(Manifest), ["security"] = SecuritySnapshotSha256,
        ["published"] = VersionJson(Published), ["retired"] = VersionJson(Retired),
        ["unresolved"] = new JsonArray(UnresolvedArtifacts.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
        };
        if (RecordVersion >= 2)
        {
            node["originPath"] = OriginEvidencePath; node["originIdentity"] = OriginEvidenceIdentity;
            node["originSources"] = OriginEvidenceSources; node["originEvidence"] = VersionJson(OriginEvidence);
        }
        if (RecordVersion >= 3) node["stageMaximum"] = StageMaximumLength;
        if (RecordVersion >= 4) node["sidecars"] = new JsonArray(Sidecars.Select(s => (JsonNode)new JsonObject
        {
            ["role"] = (int)s.Role, ["path"] = s.Path, ["maximum"] = s.MaximumLength, ["identity"] = s.Identity,
            ["version"] = VersionJson(s.Version), ["sources"] = s.OriginSources,
        }).ToArray());
        if (RecordVersion >= 4) node["finalized"] = VersionJson(FinalizedStage);
        return node;
    }

    internal ArchiveTransactionFacts BindCreatedStage(string identity)
    {
        if (RecordVersion != SchemaVersion || Phase != ArchiveTransactionPhase.Reserved || StageIdentity is not null)
            throw Fault.New<InvalidOperationException>(ArchivesMsg.OnlyFreshStageReservationCanRecordText);
        return new(Nonce, Sequence + 1, Profile, Phase, ArchivePath, ParentIdentity, Original, StagePath, identity,
            VerifiedStage, RetainedPath, ManifestPath, Manifest, SecuritySnapshotSha256, Published, Retired, UnresolvedArtifacts,
            OriginEvidencePath, OriginEvidenceIdentity, OriginEvidenceSources, OriginEvidence, StageMaximumLength, Sidecars, FinalizedStage);
    }

    internal ArchiveTransactionFacts BindSidecar(ArchiveSidecarFacts sidecar)
    {
        if (RecordVersion != SchemaVersion || Phase != ArchiveTransactionPhase.Reserved && !(Phase == ArchiveTransactionPhase.Verifying &&
            (sidecar.Role == ArchiveSidecarRole.VerifiedOutput && VerifiedStage is null || sidecar.Role == ArchiveSidecarRole.CreationMetadata && VerifiedStage is not null)))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.TransactionNotReservingSidecarsText);
        var next = Sidecars.ToArray(); int index = Array.FindIndex(next, s => s.Role == sidecar.Role);
        if (index < 0 || sidecar.AdvancesFrom(next[index]) != 1) throw Fault.New<ArgumentException>(ArchivesMsg.SingleReservedSidecarAdvanceRequiredText);
        next[index] = sidecar;
        var expected = next.SingleOrDefault(s => s.Role == ArchiveSidecarRole.ExpectedOutput);
        var origin = next.SingleOrDefault(s => s.Role == ArchiveSidecarRole.OriginEvidence);
        return new(Nonce, Sequence + 1, Profile, Phase, ArchivePath, ParentIdentity, Original, StagePath, StageIdentity,
            VerifiedStage, RetainedPath, expected?.Version is null ? null : expected.Path, expected?.Version, SecuritySnapshotSha256, Published, Retired,
            UnresolvedArtifacts, origin?.Identity is null ? null : origin.Path, origin?.Identity, origin?.Identity is null ? null : origin.OriginSources,
            origin?.Version, StageMaximumLength, next, FinalizedStage);
    }

    internal ArchiveTransactionFacts AdvancePreparation(ArchiveTransactionPhase phase, ArchiveObjectVersion? verifiedStage = null, ArchiveObjectVersion? finalizedStage = null)
    {
        if (RecordVersion != SchemaVersion || (Phase, phase) is not
            ((ArchiveTransactionPhase.Reserved, ArchiveTransactionPhase.Rebuilding) or
             (ArchiveTransactionPhase.Rebuilding, ArchiveTransactionPhase.Finalizing) or
             (ArchiveTransactionPhase.Finalizing, ArchiveTransactionPhase.Verifying) or
             (ArchiveTransactionPhase.Verifying, ArchiveTransactionPhase.Verifying)))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.TransactionNotAdvancingArchivePreparationText);
        return new(Nonce, Sequence + 1, Profile, phase, ArchivePath, ParentIdentity, Original, StagePath, StageIdentity,
            verifiedStage ?? VerifiedStage, RetainedPath, ManifestPath, Manifest, SecuritySnapshotSha256, Published, Retired, UnresolvedArtifacts,
            OriginEvidencePath, OriginEvidenceIdentity, OriginEvidenceSources, OriginEvidence, StageMaximumLength, Sidecars, finalizedStage ?? FinalizedStage);
    }

    internal ArchiveTransactionFacts AdvanceCreationPublication(ArchiveTransactionPhase phase, string? security = null,
        ArchiveObjectVersion? published = null, IReadOnlyList<string>? unresolved = null)
    {
        if (RecordVersion != SchemaVersion || Original is not null || VerifiedStage is null ||
            phase != ArchiveTransactionPhase.NeedsReview && (Phase, phase) is not
            ((ArchiveTransactionPhase.Verifying, ArchiveTransactionPhase.ReadyToPublish) or
             (ArchiveTransactionPhase.ReadyToPublish, ArchiveTransactionPhase.Publishing) or
             (ArchiveTransactionPhase.Publishing, ArchiveTransactionPhase.Reconciling) or
             (ArchiveTransactionPhase.Reconciling, ArchiveTransactionPhase.Cleaning) or
             (ArchiveTransactionPhase.Cleaning, ArchiveTransactionPhase.CommittedWithRetainedArtifacts) or
             (ArchiveTransactionPhase.Cleaning, ArchiveTransactionPhase.Committed)))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.TransactionNotAdvancingNewFilePublicationText);
        return new(Nonce, Sequence + 1, Profile, phase, ArchivePath, ParentIdentity, null, StagePath, StageIdentity,
            VerifiedStage, RetainedPath, ManifestPath, Manifest, security ?? SecuritySnapshotSha256, published ?? Published, null,
            unresolved ?? UnresolvedArtifacts, OriginEvidencePath, OriginEvidenceIdentity, OriginEvidenceSources, OriginEvidence,
            StageMaximumLength, Sidecars, FinalizedStage);
    }

    private static JsonObject? VersionJson(ArchiveObjectVersion? v) => v is null ? null :
        new() { ["identity"] = v.Identity, ["length"] = v.Length, ["sha256"] = v.Sha256 };

    internal static ArchiveTransactionFacts Parse(JsonObject node)
    {
        int recordVersion = Int(node, "v");
        // l10n: stored-form (the record's field names)
        string[] keys = ["t", "v", "nonce", "sequence", "profile", "phase", "archive", "parent", "original", "stage", "stageIdentity",
            "verified", "retained", "manifestPath", "manifest", "security", "published", "retired", "unresolved"];
        // l10n: stored-form (the record's field names since version 2)
        if (recordVersion >= 2) keys = [.. keys, "originPath", "originIdentity", "originSources", "originEvidence"];
        // l10n: stored-form (the record's field name since version 3)
        if (recordVersion >= 3) keys = [.. keys, "stageMaximum"];
        // l10n: stored-form (the record's field names since version 4)
        if (recordVersion >= 4) keys = [.. keys, "sidecars", "finalized"];
        ExactKeys(node, keys);
        if (recordVersion is not (1 or 2 or 3 or 4 or SchemaVersion) || Text(node, "t") != "archive-transaction" ||
            !Guid.TryParseExact(Text(node, "nonce"), "N", out var nonce) ||
            !Enum.TryParse(Text(node, "phase"), out ArchiveTransactionPhase phase) || phase.ToString() != Text(node, "phase") ||
            node["profile"] is not JsonObject profile || node["unresolved"] is not JsonArray artifacts || artifacts.Count > MaxArtifacts)
            throw Fault.New<ArgumentException>(ArchivesMsg.UnsupportedIncompleteArchiveTransactionFactsText);
        return new(recordVersion, nonce, Int(node, "sequence"), ArchiveWriteProfileEncoding.FromJson(profile), phase, Text(node, "archive"), Text(node, "parent"),
            ParseVersion(node["original"]), Text(node, "stage"), recordVersion >= 3 ? OptionalText(node, "stageIdentity") : Text(node, "stageIdentity"), ParseVersion(node["verified"]),
            OptionalText(node, "retained"), OptionalText(node, "manifestPath"), ParseVersion(node["manifest"]), OptionalText(node, "security"),
            ParseVersion(node["published"]), ParseVersion(node["retired"]), artifacts.Select(n =>
                n is JsonValue v && v.TryGetValue<string>(out var p) ? p : throw Fault.New<ArgumentException>(ArchivesMsg.InvalidArtifactPathText)).ToArray(),
            recordVersion >= 2 ? OptionalText(node, "originPath") : null, recordVersion >= 2 ? OptionalText(node, "originIdentity") : null,
            recordVersion >= 2 && node["originSources"] is not null ? Int(node, "originSources") : null,
            recordVersion >= 2 ? ParseVersion(node["originEvidence"]) : null,
            recordVersion >= 3 && node["stageMaximum"] is JsonValue maximum && maximum.TryGetValue<long>(out long bound)
                ? bound : recordVersion < 3 ? ArchiveWritePolicy.MaxPhysicalBytes : throw Fault.New<ArgumentException>(ArchivesMsg.InvalidStageBoundText),
            recordVersion >= 4 ? ParseSidecars(node["sidecars"]) : null, recordVersion >= 4 ? ParseVersion(node["finalized"]) : null);
    }

    private static ArchiveSidecarFacts[] ParseSidecars(JsonNode? node)
    {
        if (node is not JsonArray sidecars || sidecars.Count >= MaxArtifacts) throw Fault.New<ArgumentException>(ArchivesMsg.InvalidSidecarReservationSetText);
        return sidecars.Select(n =>
        {
            if (n is not JsonObject sidecar) throw Fault.New<ArgumentException>(ArchivesMsg.InvalidSidecarReservationText);
            ExactKeys(sidecar, "role", "path", "maximum", "identity", "version", "sources");
            if (sidecar["maximum"] is not JsonValue value || !value.TryGetValue<long>(out long maximum)) throw Fault.New<ArgumentException>(ArchivesMsg.InvalidSidecarBoundText);
            return new ArchiveSidecarFacts((ArchiveSidecarRole)Int(sidecar, "role"), Text(sidecar, "path"), maximum,
                OptionalText(sidecar, "identity"), ParseVersion(sidecar["version"]), sidecar["sources"] is null ? null : Int(sidecar, "sources"));
        }).ToArray();
    }

    private static ArchiveObjectVersion? ParseVersion(JsonNode? node)
    {
        if (node is null) return null;
        if (node is not JsonObject version) throw Fault.New<ArgumentException>(ArchivesMsg.InvalidObjectVersionText);
        ExactKeys(version, "identity", "length", "sha256");
        if (version["length"] is not JsonValue value || !value.TryGetValue<long>(out long length))
            throw Fault.New<ArgumentException>(ArchivesMsg.InvalidObjectLengthText);
        return new(Text(version, "identity"), length, Text(version, "sha256"));
    }

    private static string Text(JsonObject node, string key) => OptionalText(node, key) ?? throw Fault.New<ArgumentException>(ArchivesMsg.MissingTransactionFieldText);
    private static string? OptionalText(JsonObject node, string key) => node[key] is null ? null :
        node[key] is JsonValue value && value.TryGetValue<string>(out string? text) ? text : throw Fault.New<ArgumentException>(ArchivesMsg.InvalidTransactionTextText);
    private static int Int(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<int>(out int number)
        ? number : throw Fault.New<ArgumentException>(ArchivesMsg.InvalidTransactionNumberText);
    private static void ExactKeys(JsonObject node, [Technical] params string[] keys)
    {
        if (node.Count != keys.Length || keys.Any(k => !node.ContainsKey(k))) throw Fault.New<ArgumentException>(ArchivesMsg.UnsupportedTransactionFieldsText);
    }
}

/// <summary>Bounded recovery facts. Even a valid digest here never authorizes pathname deletion or publication replay.</summary>
public sealed record ArchiveTransactionRecovery(IReadOnlyList<ArchiveTransactionFacts> Transactions, bool HasRecords, LocalizedText? Problem)
{
    public IReadOnlyList<ArchiveContentUpdateFacts> ContentUpdates { get; init; } = [];
    public IReadOnlyList<ArchiveContentCleanupFacts> ContentCleanups { get; init; } = [];
    public IReadOnlyList<ArchiveContentRecoveryFacts> ContentRecoveries { get; init; } = [];
    public IReadOnlyList<ArchiveContentRestorationFacts> ContentRestorations { get; init; } = [];
    public IReadOnlyList<ArchiveCreationCleanupFacts> CreationCleanups { get; init; } = [];
    public IReadOnlyList<ArchiveExchangeUpdateFacts> ExchangeUpdates { get; init; } = [];
    public IReadOnlyList<ArchiveDiscardFacts> Discards { get; init; } = [];
    public bool IsDiscardResolved(Guid nonce) => Discards.Any(discard => discard.Nonce == nonce && discard.IsResolved);
    public bool IsCreationResolved(Guid nonce) => CreationCleanups.Any(cleanup => cleanup.Nonce == nonce && cleanup.IsResolved);
    public bool IsExchangeResolved(Guid nonce) => ExchangeUpdates.Any(exchange => exchange.Nonce == nonce && exchange.IsResolved);
    public bool IsContentResolved(Guid nonce) => ContentRecoveries.Any(recovery => recovery.Nonce == nonce && recovery.IsResolved) ||
        ContentUpdates.Any(content => content.Nonce == nonce && content.Phase == ArchiveContentUpdatePhase.CommittedWithRetainedArtifacts) &&
        ContentCleanups.Any(cleanup => cleanup.Nonce == nonce && cleanup.IsResolved);
    public bool RequiresReview => HasRecords && (Problem is not null || ContentUpdates.Any(t => !IsContentResolved(t.Nonce)) ||
        CreationCleanups.Any(cleanup => !cleanup.IsResolved) || ExchangeUpdates.Any(exchange => !exchange.IsResolved) ||
        Discards.Any(discard => !discard.IsResolved) ||
        Transactions.Any(t => !t.IsResolved && !IsContentResolved(t.Nonce) && !IsCreationResolved(t.Nonce) && !IsExchangeResolved(t.Nonce) &&
            !IsDiscardResolved(t.Nonce)));
}

internal sealed class ArchiveTransactionCollector
{
    private const int MaxTransactions = 16;
    private readonly Dictionary<Guid, ArchiveTransactionFacts> latest = [];
    private readonly Dictionary<Guid, ArchiveContentUpdateFacts> content = [];
    private readonly Dictionary<Guid, ArchiveContentCleanupFacts> cleanup = [];
    private readonly Dictionary<Guid, ArchiveContentRecoveryFacts> recovery = [];
    private readonly Dictionary<Guid, ArchiveContentRestorationFacts> restoration = [];
    private readonly Dictionary<Guid, ArchiveCreationCleanupFacts> creationCleanup = [];
    private readonly Dictionary<Guid, ArchiveExchangeUpdateFacts> exchange = [];
    private readonly Dictionary<Guid, ArchiveDiscardFacts> discard = [];
    private bool hasRecords;
    private bool damaged;
    private bool legacy;
    private bool began, ended;
    private int? headerVersion;
    private LocalizedText? problem;
    public bool RequiresReview => Snapshot.RequiresReview;
    public ArchiveTransactionRecovery Snapshot => new(Array.AsReadOnly(latest.Values.ToArray()), hasRecords,
        problem ?? (legacy ? ArchivesMsg.ThisLegacyArchiveJournalLacksCompleteText :
            hasRecords && damaged ? ArchivesMsg.ArchiveTransactionJournalContainsDamagedText : null))
        { ContentUpdates = Array.AsReadOnly(content.Values.ToArray()), ContentCleanups = Array.AsReadOnly(cleanup.Values.ToArray()),
            ContentRecoveries = Array.AsReadOnly(recovery.Values.ToArray()), ContentRestorations = Array.AsReadOnly(restoration.Values.ToArray()),
            CreationCleanups = Array.AsReadOnly(creationCleanup.Values.ToArray()), ExchangeUpdates = Array.AsReadOnly(exchange.Values.ToArray()),
            Discards = Array.AsReadOnly(discard.Values.ToArray()) };
    public void DamagedRecord() => damaged = true;
    public void ValidateNext(ArchiveTransactionFacts facts)
    {
        if (problem is not null || damaged) throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveTransactionJournalNotWritableText);
        if (content.ContainsKey(facts.Nonce)) throw Fault.New<InvalidOperationException>(ArchivesMsg.ContentUpdateRecipeHasFrozenThisText);
        if (exchange.ContainsKey(facts.Nonce)) throw Fault.New<InvalidOperationException>(ArchivesMsg.ExchangeUpdateRecipeHasFrozenThisText);
        if (discard.ContainsKey(facts.Nonce)) throw Fault.New<InvalidOperationException>(ArchivesMsg.DiscardHasFrozenThisUnpublishedPreparationText);
        if (creationCleanup.TryGetValue(facts.Nonce, out var cleanup))
        {
            if (facts.Phase is not (ArchiveTransactionPhase.Committed or ArchiveTransactionPhase.CommittedWithRetainedArtifacts) ||
                facts.Phase == ArchiveTransactionPhase.Committed && !cleanup.IsResolved ||
                facts.Phase == ArchiveTransactionPhase.CommittedWithRetainedArtifacts &&
                    !facts.UnresolvedArtifacts.SequenceEqual(cleanup.Artifacts.Skip(cleanup.ReviewedCount).Select(artifact => artifact.Path)))
                throw Fault.New<InvalidOperationException>(ArchivesMsg.CreationCleanupHasFrozenThisPublicationText);
            cleanup.ValidatePreparation(facts);
        }
        if (!latest.ContainsKey(facts.Nonce) && latest.Count >= MaxTransactions) throw Fault.New<ArgumentException>(ArchivesMsg.TooManyArchiveTransactionsText);
        facts.ValidateAfter(latest.GetValueOrDefault(facts.Nonce));
    }
    public void Accept(ArchiveTransactionFacts facts) { ValidateNext(facts); latest[facts.Nonce] = facts; hasRecords = true; }
    internal void ValidateNextContent(ArchiveContentUpdateFacts facts)
    {
        if (problem is not null || damaged) throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveTransactionJournalNotWritableText);
        if (recovery.ContainsKey(facts.Nonce) || restoration.ContainsKey(facts.Nonce)) throw Fault.New<InvalidOperationException>(ArchivesMsg.RecoveryHasFrozenOriginalContentUpdateText);
        if (discard.ContainsKey(facts.Nonce)) throw Fault.New<InvalidOperationException>(ArchivesMsg.DiscardHasFrozenThisUnpublishedPreparationText);
        facts.ValidateAfter(Current(facts.Nonce), content.GetValueOrDefault(facts.Nonce));
    }
    internal void AcceptContent(ArchiveContentUpdateFacts facts)
    { ValidateNextContent(facts); content[facts.Nonce] = facts; hasRecords = true; }
    internal void ValidateNextExchange(ArchiveExchangeUpdateFacts facts)
    {
        if (problem is not null || damaged) throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveTransactionJournalNotWritableText);
        if (content.ContainsKey(facts.Nonce) || creationCleanup.ContainsKey(facts.Nonce) || discard.ContainsKey(facts.Nonce))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.AnotherPublicationRecipeAlreadyOwnsThisText);
        facts.ValidateAfter(Current(facts.Nonce), exchange.GetValueOrDefault(facts.Nonce));
    }
    internal void AcceptExchange(ArchiveExchangeUpdateFacts facts)
    { ValidateNextExchange(facts); exchange[facts.Nonce] = facts; hasRecords = true; }
    internal void RequireCurrentExchange(ArchiveExchangeUpdateFacts facts)
    {
        if (problem is not null || damaged || !ReferenceEquals(exchange.GetValueOrDefault(facts.Nonce), facts))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.SuppliedExchangeUpdateFactsNotCurrentText);
    }
    internal void RequireCurrentContent(ArchiveContentUpdateFacts facts)
    {
        if (problem is not null || damaged || !ReferenceEquals(content.GetValueOrDefault(facts.Nonce), facts))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.SuppliedContentUpdateFactsNotCurrentText);
    }
    internal void ValidateNextCleanup(ArchiveContentCleanupFacts facts)
    {
        if (problem is not null || damaged) throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveTransactionJournalNotWritableText);
        if (recovery.ContainsKey(facts.Nonce) || restoration.ContainsKey(facts.Nonce)) throw Fault.New<InvalidOperationException>(ArchivesMsg.RecoveryHasFrozenOriginalCleanupHistoryText);
        if (!content.TryGetValue(facts.Nonce, out var current)) throw Fault.New<ArgumentException>(ArchivesMsg.CleanupRequiresExistingContentTransactionText);
        facts.ValidateAfter(Current(facts.Nonce), current, cleanup.GetValueOrDefault(facts.Nonce));
    }
    internal void AcceptCleanup(ArchiveContentCleanupFacts facts)
    { ValidateNextCleanup(facts); cleanup[facts.Nonce] = facts; hasRecords = true; }
    internal void ValidateNextCreationCleanup(ArchiveCreationCleanupFacts facts)
    {
        if (problem is not null || damaged || content.ContainsKey(facts.Nonce) || discard.ContainsKey(facts.Nonce))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.CreationCleanupJournalNotWritableText);
        facts.ValidateAfter(Current(facts.Nonce), creationCleanup.GetValueOrDefault(facts.Nonce));
    }
    internal void AcceptCreationCleanup(ArchiveCreationCleanupFacts facts)
    { ValidateNextCreationCleanup(facts); creationCleanup[facts.Nonce] = facts; hasRecords = true; }
    internal void ValidateNextDiscard(ArchiveDiscardFacts facts)
    {
        if (problem is not null || damaged || content.ContainsKey(facts.Nonce) || exchange.ContainsKey(facts.Nonce) || creationCleanup.ContainsKey(facts.Nonce))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.OnlyUnpublishedPreparationWithoutAnotherRecipeText);
        facts.ValidateAfter(Current(facts.Nonce), discard.GetValueOrDefault(facts.Nonce));
    }
    internal void AcceptDiscard(ArchiveDiscardFacts facts)
    { ValidateNextDiscard(facts); discard[facts.Nonce] = facts; hasRecords = true; }
    internal ArchiveDiscardFacts? CurrentDiscard(Guid nonce)
    {
        if (problem is not null || damaged) throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveTransactionJournalNotWritableText);
        return discard.GetValueOrDefault(nonce);
    }
    internal void RequireCurrentDiscard(ArchiveDiscardFacts facts)
    {
        if (problem is not null || damaged || !ReferenceEquals(discard.GetValueOrDefault(facts.Nonce), facts))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.SuppliedDiscardFactsNotCurrentDurableText);
    }
    internal void RequireCurrentCreationCleanup(ArchiveCreationCleanupFacts facts)
    {
        if (problem is not null || damaged || !ReferenceEquals(creationCleanup.GetValueOrDefault(facts.Nonce), facts))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.SuppliedCreationCleanupFactsNotCurrentText);
    }
    internal void RequireCurrentCleanup(ArchiveContentCleanupFacts facts)
    {
        if (problem is not null || damaged || !ReferenceEquals(cleanup.GetValueOrDefault(facts.Nonce), facts))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.SuppliedCleanupFactsNotCurrentDurableText);
    }
    internal void ValidateNextRecovery(ArchiveContentRecoveryFacts facts)
    {
        if (problem is not null || damaged) throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveTransactionJournalNotWritableText);
        if (!content.TryGetValue(facts.Nonce, out var source) || !cleanup.TryGetValue(facts.Nonce, out var artifacts))
            throw Fault.New<ArgumentException>(ArchivesMsg.RecoveryRequiresRecordedContentSealedArtifactText);
        facts.ValidateAfter(Current(facts.Nonce), source, artifacts, recovery.GetValueOrDefault(facts.Nonce), restoration.GetValueOrDefault(facts.Nonce));
    }
    internal void AcceptRecovery(ArchiveContentRecoveryFacts facts)
    { ValidateNextRecovery(facts); recovery[facts.Nonce] = facts; hasRecords = true; }
    internal void RequireCurrentRecovery(ArchiveContentRecoveryFacts facts)
    {
        if (problem is not null || damaged || !ReferenceEquals(recovery.GetValueOrDefault(facts.Nonce), facts))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.SuppliedRecoveryFactsNotCurrentDurableText);
    }
    internal void ValidateNextRestoration(ArchiveContentRestorationFacts facts)
    {
        if (problem is not null || damaged || recovery.ContainsKey(facts.Nonce)) throw Fault.New<InvalidOperationException>(ArchivesMsg.CleanupReconciliationHasFrozenArchiveRestorationText);
        if (!content.TryGetValue(facts.Nonce, out var source) || !cleanup.TryGetValue(facts.Nonce, out var artifacts))
            throw Fault.New<ArgumentException>(ArchivesMsg.RestorationRequiresRecordedContentSealedArtifactText);
        facts.ValidateAfter(Current(facts.Nonce), source, artifacts, restoration.GetValueOrDefault(facts.Nonce));
    }
    internal void AcceptRestoration(ArchiveContentRestorationFacts facts)
    { ValidateNextRestoration(facts); restoration[facts.Nonce] = facts; hasRecords = true; }
    internal void RequireCurrent(ArchiveTransactionFacts facts)
    {
        if (problem is not null || damaged || content.ContainsKey(facts.Nonce) || exchange.ContainsKey(facts.Nonce) ||
            !ReferenceEquals(latest.GetValueOrDefault(facts.Nonce), facts))
            throw Fault.New<InvalidOperationException>(ArchivesMsg.SuppliedArchiveFactsNotCurrentDurableText);
    }
    internal ArchiveTransactionFacts Current(Guid nonce) => latest.GetValueOrDefault(nonce) ??
        throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveTransactionHasNoDurableParentText);
    internal ArchiveExchangeUpdateFacts CurrentExchange(Guid nonce) => exchange.GetValueOrDefault(nonce) ??
        throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveExchangeUpdateHasNoDurableText);
    internal ArchiveContentUpdateFacts CurrentContent(Guid nonce) => content.GetValueOrDefault(nonce) ??
        throw Fault.New<InvalidOperationException>(ArchivesMsg.ArchiveContentUpdateHasNoDurableText);
    public void Read(string type, JsonObject node)
    {
        // A later header/end cannot turn out-of-order archive history into a completed transaction.
        // These flags affect archive recovery only; the generic journal reader keeps its existing behavior.
        if (type == "begin")
        {
            if (began || hasRecords || ended) damaged = true;
            began = true;
        }
        else if (!began) damaged = true;
        if (type == "end") { if (ended) damaged = true; ended = true; }
        // A version marker in the original durable header also protects a transaction whose first fact is torn.
        // A clean header with no transitions can still mean refusal/cancellation before any archive mutation.
        if (type == "begin" && node.ContainsKey("archiveJournalVersion"))
        {
            hasRecords = true;
            if (node["archiveJournalVersion"] is not JsonValue value || !value.TryGetValue<int>(out int version) ||
                version is not (1 or 2 or 3 or 4 or ArchiveTransactionFacts.SchemaVersion))
                problem = ArchivesMsg.ThisArchiveJournalVersionUnsupportedRetainText;
            else { headerVersion = version; legacy |= version == 1; }
            return;
        }
        if (!type.StartsWith("archive-", StringComparison.Ordinal))
        {
            if (type is not ("begin" or "end" or "intent" or "done" or "replacement-recovery" or "stagedir" or "fill" or "note"))
                damaged = true;
            return;
        }
        hasRecords = true;
        if (problem is not null) return;
        if (ended) damaged = true;
        try
        {
            if (type == ArchiveDiscardFacts.RecordType)
            {
                if (headerVersion != ArchiveTransactionFacts.SchemaVersion) throw Fault.New<ArgumentException>(ArchivesMsg.DiscardHeaderUnsupportedText);
                AcceptDiscard(ArchiveDiscardFacts.Parse(node)); return;
            }
            if (type == ArchiveCreationCleanupFacts.RecordType)
            {
                if (headerVersion != ArchiveTransactionFacts.SchemaVersion) throw Fault.New<ArgumentException>(ArchivesMsg.CreationCleanupHeaderUnsupportedText);
                AcceptCreationCleanup(ArchiveCreationCleanupFacts.Parse(node)); return;
            }
            if (type == ArchiveContentRestorationFacts.RecordType)
            {
                if (headerVersion != ArchiveTransactionFacts.SchemaVersion) throw Fault.New<ArgumentException>(ArchivesMsg.RestorationHeaderUnsupportedText);
                AcceptRestoration(ArchiveContentRestorationFacts.Parse(node)); return;
            }
            if (type == ArchiveContentRecoveryFacts.RecordType)
            {
                if (headerVersion != ArchiveTransactionFacts.SchemaVersion) throw Fault.New<ArgumentException>(ArchivesMsg.RecoveryHeaderUnsupportedText);
                AcceptRecovery(ArchiveContentRecoveryFacts.Parse(node)); return;
            }
            if (type == ArchiveContentCleanupFacts.RecordType)
            {
                if (headerVersion != ArchiveTransactionFacts.SchemaVersion) throw Fault.New<ArgumentException>(ArchivesMsg.CleanupHeaderUnsupportedText);
                AcceptCleanup(ArchiveContentCleanupFacts.Parse(node)); return;
            }
            if (type == ArchiveExchangeUpdateFacts.RecordType)
            {
                if (headerVersion != ArchiveTransactionFacts.SchemaVersion) throw Fault.New<ArgumentException>(ArchivesMsg.ExchangeUpdateHeaderUnsupportedText);
                AcceptExchange(ArchiveExchangeUpdateFacts.Parse(node)); return;
            }
            if (type == ArchiveContentUpdateFacts.RecordType)
            {
                if (headerVersion != ArchiveTransactionFacts.SchemaVersion) throw Fault.New<ArgumentException>(ArchivesMsg.ContentUpdateHeaderUnsupportedText);
                AcceptContent(ArchiveContentUpdateFacts.Parse(node)); return;
            }
            var facts = ArchiveTransactionFacts.Parse(node);
            if (headerVersion is { } declared && declared != facts.RecordVersion)
                throw Fault.New<ArgumentException>(ArchivesMsg.ArchiveFactSchemaDiffersFromItsText);
            legacy |= facts.RecordVersion == 1; Accept(facts);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ArchiveWriteException)
        { problem = ArchivesMsg.ArchiveTransactionFactsUnsupportedIncompleteText; }
    }
}
