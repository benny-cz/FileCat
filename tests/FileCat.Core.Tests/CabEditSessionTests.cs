using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Tests;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Tests;

public sealed class CabEditSessionTests
{
    [Fact]
    public void An_edit_rebases_only_an_unchanged_member_and_binds_the_new_CAB_catalog_revision()
    {
        using var temp = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        string path = Path.Combine(temp.Path, "source.cab");
        byte[] cabinet = CabFixtures.B0().Build();
        byte[] memberBytes = "bravo"u8.ToArray();
        var original = Review(path, profile, cabinet, new string('A', 64), ct);
        var member = Assert.Single(original.Assessment.Manifest.Members, item => item.Name == "b.txt");
        var files = new IdentityAwareTestFiles();
        var store = new EditSessionStore(Path.Combine(temp.Path, "sessions"), files);
        var record = store.CreateArchive(new Source(original, member, memberBytes, files), "b.txt", ct);
        Assert.Equal(profile, record.ArchiveProfile);
        Assert.Equal("b.txt", record.MemberPath);
        Assert.Equal(record, Assert.Single(store.LoadAll()));
        Assert.Null(store.FindArchive(path, ArchiveWriteFormat.Tar, original.Native.Version.Identity, "b.txt"));

        File.WriteAllText(record.WorkingPath, "edited CAB member");
        using var copy = store.PrepareCommit(record, temp.Path, ct);
        var initial = EditSessionStore.CommitArchivePlan(record, original, copy, acceptRebase: false);
        Assert.Equal(profile, initial.Profile);
        Assert.Equal(ArchiveChangeKind.Replace, Assert.Single(initial.Changes).Kind);
        Assert.Equal(original.Assessment.CatalogRevision, initial.CabEdit!.Key.CatalogRevision);
        Assert.Equal((copy.Length, copy.Sha256), (initial.CabEdit.Length, initial.CabEdit.Sha256));

        var moved = ShiftOuter(original, new string('B', 64));
        Assert.Equal(CommitCheck.ArchiveChanged, EditSessionStore.ReviewArchive(record, moved));
        Assert.Throws<IOException>(() => EditSessionStore.CommitArchivePlan(record, moved, copy, acceptRebase: false));
        var rebased = EditSessionStore.CommitArchivePlan(record, moved, copy, acceptRebase: true);
        Assert.Equal(moved.Assessment.CatalogRevision, rebased.CabEdit!.Key.CatalogRevision);
        Assert.Equal(member.Name, rebased.CabEdit.Key.RawPath);
        Assert.Equal(record, Assert.Single(store.LoadAll()));
        Assert.Equal("edited CAB member", File.ReadAllText(record.WorkingPath));

        var changed = ChangedMember(moved, member.Name);
        Assert.Equal(CommitCheck.MemberChanged, EditSessionStore.ReviewArchive(record, changed));
        Assert.Throws<IOException>(() => EditSessionStore.CommitArchivePlan(record, changed, copy, acceptRebase: true));
        Assert.Equal(record, Assert.Single(store.LoadAll()));
        Assert.Equal("edited CAB member", File.ReadAllText(record.WorkingPath));
    }

    private static ArchiveTargetReview Review(string path, ArchiveWriteProfile profile, byte[] bytes,
        string metadata, CancellationToken ct)
    {
        string revision = Sha(bytes);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, ct);
        var assessment = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, catalog, ct),
            revision, bytes.Length, revision) { FolderWitnesses = catalog.Witnesses };
        return new(path, profile, Observation(path, assessment, metadata), assessment);
    }

    private static ArchiveFileObservation Observation(string path, ArchiveAssessment assessment, string metadata) =>
        new(new ArchiveObjectVersion("retained", assessment.SourceLength, assessment.SourceSha256),
            "parent", Path.GetFileName(path), metadata,
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier),
            new ArchiveTimestamp(1700000000, 0), 0x1a4);

    private static ArchiveTargetReview ShiftOuter(ArchiveTargetReview original, string revision)
    {
        var assessment = new ArchiveAssessment(original.Assessment.Manifest, revision,
            original.Assessment.SourceLength, revision)
        { FolderWitnesses = original.Assessment.FolderWitnesses };
        return new(original.Path, original.Profile, Observation(original.Path, assessment, original.Native.MetadataDigest), assessment);
    }

    private static ArchiveTargetReview ChangedMember(ArchiveTargetReview original, string name)
    {
        var members = original.Assessment.Manifest.Members.Select(member => member.Name == name
            ? new ArchiveManifestMember(member.Name, member.Type, member.Occurrence, member.Length,
                Sha("other"u8), member.Metadata) : member).ToArray();
        var manifest = new ArchiveWriteManifest(original.Profile, members, original.Assessment.Manifest.Features);
        string revision = new('C', 64);
        var assessment = new ArchiveAssessment(manifest, revision, original.Assessment.SourceLength, revision)
        { FolderWitnesses = original.Assessment.FolderWitnesses };
        return new(original.Path, original.Profile, Observation(original.Path, assessment, original.Native.MetadataDigest), assessment);
    }

    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private sealed class Source(ArchiveTargetReview target, ArchiveManifestMember member, byte[] bytes,
        IdentityAwareTestFiles files) : IArchiveEditSource
    {
        public ArchiveTargetReview Target => target;
        public ArchiveManifestMember Member => member;
        public IContentSource OpenContent(CancellationToken ct) => new MemoryContentSource(member.Name, bytes);
        public void ReviewSource(CancellationToken ct) => ct.ThrowIfCancellationRequested();
        public string WorkingIdentity(SafeFileHandle handle) => files.GetHandleIdentity(handle)!;
        public void PreserveOrigin(FileStream workingFile, EditDirectoryLease? folder, string workingPath,
            CancellationToken ct) => ct.ThrowIfCancellationRequested();
    }
}
