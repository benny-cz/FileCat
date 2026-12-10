using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Archives.Writing;

/// <summary>
/// The terminal's narrow Unix adapter to Core's retained native archive edit contract. A review is complete and
/// command-scoped; no native file lease or password is stored in an edit record. The desktop uses the same Core contract.
/// </summary>
internal sealed class ArchiveEditHost(JobManager jobs, EditSessionStore sessions, ZipProvider zip, ArchiveProvider archives)
{
    private readonly ZipProvider _zip = zip;
    private readonly ArchiveProvider _archives = archives;

    internal sealed class Review(ArchiveTargetReview target, string memberPath, ArchiveJobPassword? password) : IDisposable
    {
        internal ArchiveTargetReview Target { get; } = target;
        internal string SourceSha256 => Target.Native.Version.Sha256;
        internal string MemberPath { get; } = memberPath;
        internal ArchiveJobPassword? Password { get; private set; } = password;
        internal ArchiveJobPassword? TakePassword()
        {
            var value = Password;
            Password = null;
            return value;
        }
        internal ArchiveJobPassword? CopyPassword()
        {
            if (Password is null) return null;
            using var grant = Password.CreateGrant();
            return grant.UseOnce(value => new ArchiveJobPassword(value));
        }
        public void Dispose() { Password?.Dispose(); Password = null; }
    }

    private sealed class Source(ArchiveEditHost host, Review review, IArchiveRetainedFile held) : IArchiveEditSource
    {
        public ArchiveTargetReview Target => review.Target;
        public ArchiveManifestMember Member { get; } = ArchiveEditEvidence.UniqueMember(review.Target, review.MemberPath);
        public IContentSource OpenContent(CancellationToken ct) => Target.Profile.Format == ArchiveWriteFormat.Zip
            ? host._zip.OpenReviewedMember(Target, Member.Name, ct)
            : host._archives.OpenReviewedMember(Target, Member.Name, review.Password, ct);
        public void ReviewSource(CancellationToken ct) => held.Review(Target.Native, ct);
        public string WorkingIdentity(SafeFileHandle handle) => host._archives.GetOpenedSourceIdentity(handle) ??
            throw new IOException("The private edit file has no stable native identity.");
        public void PreserveOrigin(FileStream working, EditDirectoryLease? files, string workingPath, CancellationToken ct)
        {
            if (files is not null) files.CopyOrigin(working, Path.GetFileName(workingPath), Target.Native.Origin, ct);
            else ArchiveUnixOrigin.CopyToNewWorkingFile(working.SafeFileHandle, Target.Native.Origin, ct);
        }
    }

    internal async Task<Review> ReviewSelectionAsync(ItemRef item, ArchiveJobPassword? password, CancellationToken ct)
    {
        if (item.ArchiveRevision is not { } revision)
            throw new IOException(item.ArchiveMutationProblem ?? "Refresh the archive before editing its member.");
        var (path, profile) = TargetOf(item.Parent);
        profile = WithPasswordMode(profile, password);
        string expected = ResolveRevision(item.Parent, revision, ct);
        var target = await ReviewTargetAsync(path, profile, password, ct, expected).ConfigureAwait(false);
        string raw = item.Parent.Scheme == Schemes.Zip
            ? _zip.ReviewedMemberPath(target, item, ct)
            : _archives.ReviewedMemberPath(target, item, password, ct);
        _ = ArchiveEditEvidence.UniqueMember(target, raw);
        if (target.Profile.Encryption.Mode == ArchiveEncryptionMode.None) { password?.Dispose(); password = null; }
        return new(target, raw, password);
    }

    internal async Task<Review> ReviewRetainedAsync(EditSessionRecord record, ArchiveJobPassword? password, CancellationToken ct)
    {
        if (!record.IsSupported || !record.IsNativeArchive || record.ArchiveProfile is null)
            throw new NotSupportedException("This retained edit has no supported native archive profile.");
        var profile = record.ArchiveProfile;
        profile = new(profile.Format, profile.Version, profile.CompressionLevel, profile.DictionaryBytes,
            profile.SevenZip, profile.Rar5);
        profile = WithPasswordMode(profile, password);
        var probe = new ArchivePlan(record.ArchivePath, null, [], Profile: profile);
        if (!jobs.CanReviewArchive(probe))
            throw new IOException(jobs.ArchiveAvailability(probe).Reason ?? "This archive writer is unavailable here.");
        if (record.ArchiveProfile.Encryption.Mode != ArchiveEncryptionMode.None && password is null)
            throw new ArchiveWriteException(ArchiveWriteReason.PasswordRequired,
                "Enter the archive's existing password to review this edit.");
        var target = await ReviewTargetAsync(record.ArchivePath, profile, password, ct).ConfigureAwait(false);
        if (target.Profile.Encryption.Mode == ArchiveEncryptionMode.None) { password?.Dispose(); password = null; }
        return new(target, record.MemberPath, password);
    }

    internal EditSessionRecord? Find(Review review) => sessions.FindArchive(review.Target.Path,
        review.Target.Profile.Format, review.Target.Native.Version.Identity, review.MemberPath);

    internal EditSessionRecord Create(Review review, string displayName, CancellationToken ct) =>
        jobs.ReadReviewedArchive(review.Target, held => sessions.CreateArchive(new Source(this, review, held), displayName, ct), ct);

    internal CommitCheck Check(EditSessionRecord record, Review review) => EditSessionStore.ReviewArchive(record, review.Target);

    internal ArchivePlan Plan(EditSessionRecord record, Review review, EditCommitCopy copy, bool acceptRebase) =>
        EditSessionStore.CommitArchivePlan(record, review.Target, copy, acceptRebase);

    internal Job Submit(ArchivePlan plan, Review review, Action<Job> register, string description) =>
        jobs.SubmitArchive(plan, review.TakePassword(), description: description, register: register);

    internal static bool HasPublication(Job job) => job.ArchiveEditPublication is not null;

    internal async Task<EditSessionRecord> AcknowledgeAsync(Job job, EditSessionRecord record, EditCommitCopy copy,
        ArchiveJobPassword? readbackPassword, CancellationToken ct)
    {
        var published = job.ArchiveEditPublication ?? throw new IOException("No native publication receipt is available.");
        var profile = published.Profile;
        if (profile.Encryption.Mode != ArchiveEncryptionMode.None && readbackPassword is null)
            throw new IOException("The saved archive password is no longer available for readback.");
        var target = await jobs.ReviewArchiveUpdateAsync(published.Path, profile, readbackPassword, ct,
            preserveEncryption: true).ConfigureAwait(false);
        using var review = new Review(target, record.MemberPath, readbackPassword is null ? null : Clone(readbackPassword));
        using var owner = jobs.BeginDirectMutation();
        return jobs.ReadReviewedArchive(target, held => sessions.CommittedArchive(record,
            new Source(this, review, held), copy, published, ct), ct);
    }

    private static ArchiveJobPassword Clone(ArchiveJobPassword value)
    {
        using var grant = value.CreateGrant();
        return grant.UseOnce(chars => new ArchiveJobPassword(chars));
    }

    private (string Path, ArchiveWriteProfile Profile) TargetOf(Location folder)
    {
        string path;
        ArchiveWriteProfile profile;
        if (folder.Scheme == Schemes.Zip)
        {
            if (!_zip.UsesWorkerRoute(folder) || folder.Container is not { IsFileSystem: true } file)
                throw new IOException("This ZIP has no qualified native writer here; extract the member with F5.");
            path = file.Path;
            profile = ZipProvider.WorkerProfile;
        }
        else if (!_archives.TryGetWriteTarget(folder, out path, out profile))
            throw new IOException(_archives.ReadOnlyReason(folder));
        var probe = new ArchivePlan(path, null, [], Profile: profile);
        if (!jobs.CanReviewArchive(probe))
            throw new IOException(jobs.ArchiveAvailability(probe).Reason ?? "This archive writer is unavailable here.");
        return (path, profile);
    }

    private string ResolveRevision(Location listing, string revision, CancellationToken ct) =>
        !ArchiveListingRevision.IsToken(revision) ? revision : listing.Scheme == Schemes.Zip
            ? _zip.ResolveListingRevision(revision, ct)
            : _archives.ResolveListingRevision(revision, ct);

    private static ArchiveWriteProfile WithPasswordMode(ArchiveWriteProfile profile, ArchiveJobPassword? password) =>
        password is null ? profile : new(profile.Format, profile.Version, profile.CompressionLevel,
            profile.DictionaryBytes, profile.SevenZip, profile.Rar5, new(ArchiveEncryptionMode.Data));

    private async Task<ArchiveTargetReview> ReviewTargetAsync(string path, ArchiveWriteProfile profile,
        ArchiveJobPassword? password, CancellationToken ct, string? expected = null)
    {
        try
        {
            return await jobs.ReviewArchiveUpdateAsync(path, profile, password, ct,
                preserveEncryption: true, expectedSourceSha256: expected).ConfigureAwait(false);
        }
        catch (ArchiveWriteException error) when (password is null && error.Reason == ArchiveWriteReason.UnsupportedFeature &&
            error.Message.Contains("existing password", StringComparison.Ordinal))
        {
            throw new ArchiveWriteException(ArchiveWriteReason.PasswordRequired,
                "Enter the archive's existing password to review this edit.", error);
        }
    }
}
