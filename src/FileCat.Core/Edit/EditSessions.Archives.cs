using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

public sealed partial class EditSessionStore
{
    internal EditSessionRecord? FindArchive(string archivePath, ArchiveWriteFormat format, string identity, string rawPath) =>
        LoadAll().FirstOrDefault(record => record.IsSupported && record.IsNativeArchive && record.ArchiveFormat == format &&
            record.MemberPath == rawPath && (record.ArchivePath == Path.GetFullPath(archivePath) || record.ArchiveIdentity == identity));

    internal EditSessionRecord CreateArchive(IArchiveEditSource source, string displayName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source); ct.ThrowIfCancellationRequested();
        var target = source.Target; var member = ArchiveEditEvidence.UniqueMember(target, source.Member.Name);
        if (!ReferenceEquals(member, source.Member)) throw Fault.New<IOException>(EditMsg.EditMemberDoesNotBelongToText);
        source.ReviewSource(ct); string workingIdentity = "";
        return CreateSession(displayName, (working,open,files) =>
        {
            var content = ProgressiveContent.Sequential(source.OpenContent(ct)) ?? throw Fault.New<IOException>(EditMsg.ArchiveMemberCannotOpenedEditingText);
            return ReadOwned(content, () =>
            {
                var copy = WriteWorkingCopy(content, working, ct, finalize: output =>
                {
                    workingIdentity = source.WorkingIdentity(output.SafeFileHandle);
                    if (string.IsNullOrEmpty(workingIdentity)) throw Fault.New<IOException>(EditMsg.PrivateEditFileCannotIdentifiedSafelyText);
                    source.PreserveOrigin(output, files?.Invoke(), working, ct);
                },outputFactory:open);
                if (copy.Length != member.Length || copy.Sha256 != member.Sha256)
                    throw Fault.New<IOException>(EditMsg.ExtractedMemberDoesNotMatchItsText);
                source.ReviewSource(ct); return copy;
            });
        }, (working, copy) =>
        {
            string? directoryIdentity = fs.GetFileIdentity(Path.GetDirectoryName(working)!);
            if (string.IsNullOrEmpty(directoryIdentity) || fs.GetFileIdentity(working) != workingIdentity)
                throw Fault.New<IOException>(EditMsg.PrivateEditCopyItsDirectoryChangedText);
            source.ReviewSource(ct);
            return NativeRecord(new EditSessionRecord { WorkingPath = working, WorkingIdentity = workingIdentity,
                WorkingDirectoryIdentity = directoryIdentity }, target, member, copy.Sha256);
        }, ct);
    }

    internal static CommitCheck ReviewArchive(EditSessionRecord record, ArchiveTargetReview target)
    {
        if (!record.IsSupported || !record.IsNativeArchive || record.ArchiveFormat != target.Profile.Format)
            throw Fault.New<NotSupportedException>(EditMsg.ThisSessionDoesNotDescribeThisText);
        ArchiveManifestMember member;
        try { member = ArchiveEditEvidence.UniqueMember(target, record.MemberPath); }
        catch (IOException) { return CommitCheck.MemberChanged; }
        if (member.Length != record.MemberLength || member.Sha256 != record.BaseSha256 ||
            ArchiveEditEvidence.Metadata(member) != record.MemberMetadataSha256) return CommitCheck.MemberChanged;
        return record.Baseline == target.Baseline && record.ArchiveIdentity == target.Native.Version.Identity &&
            record.ArchiveParentIdentity == target.Native.ParentIdentity && record.ArchiveMetadataDigest == target.Native.MetadataDigest
                ? CommitCheck.Ready : CommitCheck.ArchiveChanged;
    }

    internal static ArchivePlan CommitArchivePlan(EditSessionRecord record, ArchiveTargetReview target, EditCommitCopy copy, bool acceptRebase)
    {
        copy.Native?.RequireSession(record);
        var check = ReviewArchive(record, target);
        if (check == CommitCheck.MemberChanged || check == CommitCheck.ArchiveChanged && !acceptRebase)
            throw Fault.New<IOException>(EditMsg.ArchiveEditNeedsFreshExplicitConflictText);
        var member = ArchiveEditEvidence.UniqueMember(target, record.MemberPath);
        var plan=target.CreatePlan([new(ArchiveChangeKind.Replace, member.Name, copy.Path, Ordinal: member.Occurrence)]) with
        {
            EditInput = copy.Native,
            CabEdit = target.Profile.Format == ArchiveWriteFormat.Cab
                ? new(new(target.Assessment.CatalogRevision, member.Name, member.Type, member.Occurrence), copy.Length, copy.Sha256)
                : null,
        };
        copy.Native?.RequireRequest(plan);return plan;
    }

    internal EditSessionRecord CommittedArchive(EditSessionRecord record, IArchiveEditSource actual, EditCommitCopy copy,
        ArchiveEditPublication publication, CancellationToken ct)
    {
        if (!record.IsSupported || !record.IsNativeArchive || Path.GetFullPath(record.ArchivePath) != publication.Path ||
            actual.Target.Profile != publication.Profile || actual.Target.Assessment.Manifest.Digest != publication.ManifestDigest ||
            !actual.Target.Native.Matches(publication.Native))
            throw Fault.New<IOException>(EditMsg.PublishedArchiveNoLongerMatchesThisText);
        var member = ArchiveEditEvidence.UniqueMember(actual.Target, record.MemberPath);
        if (member.Length != copy.Length || member.Sha256 != copy.Sha256)
            throw Fault.New<IOException>(EditMsg.ActualPublishedMemberDoesNotMatchText);
        var content = ProgressiveContent.Sequential(actual.OpenContent(ct)) ?? throw Fault.New<IOException>(EditMsg.PublishedMemberCannotReadBackText);
        ReadOwned(content, () =>
        {
            CheckComplete(content);
            if (content.Length != copy.Length) throw Fault.New<IOException>(EditMsg.PublishedMemberLengthChangedBeforeText);
            var revision = content.GetRevision();
            if (revision is { } before && before.Length != copy.Length) throw Fault.New<IOException>(EditMsg.PublishedMemberRevisionHasDifferentLengthText);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); byte[] buffer = new byte[1024 * 1024]; long offset = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested(); CheckComplete(content); int want = (int)Math.Min(buffer.Length, copy.Length - offset + 1);
                int read = content.Read(offset, buffer.AsSpan(0, want));
                ct.ThrowIfCancellationRequested(); CheckComplete(content);
                if (read < 0 || read > want || read > copy.Length - offset) throw Fault.New<IOException>(EditMsg.PublishedMemberChangedDuringReadbackText);
                if (read == 0) { if (offset != copy.Length) throw Fault.New<IOException>(EditMsg.PublishedMemberEndedBeforeCompleteReadbackText); break; }
                hash.AppendData(buffer, 0, read); offset += read;
            }
            if (content.Length != copy.Length || content.GetRevision() != revision)
                throw Fault.New<IOException>(EditMsg.PublishedMemberChangedDuringCompleteReadbackText);
            CheckComplete(content);
            if (Convert.ToHexString(hash.GetHashAndReset()) != copy.Sha256) throw Fault.New<IOException>(EditMsg.PublishedMemberReadbackDoesNotMatchText);
            actual.ReviewSource(ct); return new WorkingCopy(copy.Sha256, copy.Crc32, copy.Length);
        });
        // Content close can fail or expose a source change too; no durable acknowledgement precedes it.
        actual.ReviewSource(ct);
        ct.ThrowIfCancellationRequested();
        var updated = NativeRecord(record, actual.Target, member, copy.Sha256) with { LastCommitUtc = DateTime.UtcNow };
        return Save(updated);
    }

    private static EditSessionRecord NativeRecord(EditSessionRecord record, ArchiveTargetReview target, ArchiveManifestMember member, string sha256) =>
        record with
        {
            Version = record.StorageRootIdentity.Length==0?EditSessionRecord.CurrentVersion:EditSessionRecord.NativeStorageVersion,
            ArchivePath = target.Path, ArchiveFormat = target.Profile.Format, ArchiveProfile = target.Profile,
            ArchiveIdentity = target.Native.Version.Identity, ArchiveParentIdentity = target.Native.ParentIdentity, ArchiveMetadataDigest = target.Native.MetadataDigest,
            Baseline = target.Baseline, MemberPath = member.Name, MemberOccurrence = member.Occurrence, MemberCatalogRevision = target.Assessment.CatalogRevision,
            MemberLength = member.Length, MemberMetadataSha256 = ArchiveEditEvidence.Metadata(member), BaseSha256 = sha256, MemberCrc32 = 0,
        };
}
