using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// F4 on a member of an archive in a folder reached through a link (Unix): the review resolves the folder, the open listing
/// names the archive as the user reached it, and the edit reads the member through that listing instead of a second index
/// that lists and hashes the archive again (finding 4 of the verification of 3 December 2026).
/// </summary>
public sealed class ArchiveLinkedEditIndexTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _root = Directory.CreateTempSubdirectory("filecat-linked-edit-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task A_cabinet_listed_through_a_folder_link_serves_its_edit_from_the_open_listing()
    {
        if (!Linked(out string through, "x.cab")) return;
        byte[] cabinet = CabFixtures.B0().Build();
        File.WriteAllBytes(through, cabinet);
        var files = new IdentityAwareTestFiles();
        var provider = new ArchiveProvider(Path.Combine(_root, "spool"), new ProviderRegistry())
        { GetSourceIdentity = files.GetFileIdentity, GetOpenedSourceIdentity = files.GetHandleIdentity };
        string reviewed = ArchiveLocalPath.ResolveParent(through);
        var target = CabReviewed(reviewed, cabinet, files.GetFileIdentity(reviewed)!);
        var listing = ArchiveProvider.ForFile(through, ArchiveKind.Cab);
        try
        {
            var sink = new Sink(); await provider.EnumerateAsync(listing, sink, Ct);
            var item = provider.GetItemRef(listing, Assert.Single(sink.Entries, entry => entry.Name == "b.txt"));
            Assert.Equal("b.txt", provider.ReviewedMemberPath(target, item, null, Ct));
            Assert.Equal(1, provider.RetainedIndexes);
            using (var content = provider.OpenReviewedMember(target, "b.txt", null, Ct))
            {
                byte[] bytes = new byte[8];
                Assert.Equal(5, content.Read(0, bytes));
                Assert.Equal("bravo"u8.ToArray(), bytes[..5]);
            }
            Assert.Equal(1, provider.RetainedIndexes);
        }
        finally { provider.Release(through); provider.Release(reviewed); }
    }

    [Fact]
    public async Task A_ZIP_listed_through_a_folder_link_serves_its_edit_from_the_open_listing()
    {
        if (!Linked(out string through, "x.zip")) return;
        using (var archive = ZipFile.Open(through, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("a.txt").Open()))
            writer.Write("alpha");
        byte[] bytes = File.ReadAllBytes(through);
        var files = new IdentityAwareTestFiles();
        var provider = new ZipProvider(Path.Combine(_root, "spool"))
        { GetSourceIdentity = files.GetFileIdentity, GetOpenedSourceIdentity = files.GetHandleIdentity };
        string reviewed = ArchiveLocalPath.ResolveParent(through);
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        var profile = new ArchiveWriteProfile(ArchiveWriteFormat.Zip);
        // OpenReviewedMember checks the native identity and the complete archive's SHA-256, not the manifest.
        var native = new ArchiveFileObservation(new ArchiveObjectVersion(files.GetFileIdentity(reviewed)!, bytes.Length, digest),
            "parent", "x.zip", new string('A', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier),
            new ArchiveTimestamp(1700000000, 0), 0x1a4);
        var target = new ArchiveTargetReview(reviewed, profile, native,
            new ArchiveAssessment(new ArchiveWriteManifest(profile, [], []), digest, bytes.Length, digest));
        var listing = ZipProvider.ForFile(through);
        try
        {
            var sink = new Sink(); await provider.EnumerateAsync(listing, sink, Ct);
            var item = provider.GetItemRef(listing, Assert.Single(sink.Entries));
            Assert.Equal("a.txt", provider.ReviewedMemberPath(target, item, Ct));
            Assert.Equal(1, provider.RetainedIndexes);
            using (var content = provider.OpenReviewedMember(target, "a.txt", Ct))
            {
                byte[] read = new byte[8];
                Assert.Equal(5, content.Read(0, read));
                Assert.Equal("alpha"u8.ToArray(), read[..5]);
            }
            Assert.Equal(1, provider.RetainedIndexes);
        }
        finally { provider.Release(through); provider.Release(reviewed); }
    }

    // A folder reached through a link, and the archive's name in it as the user reaches it.
    private bool Linked(out string through, string name)
    {
        through = "";
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows resolves no folder link for an archive edit: the archive is compared as named.");
            return false;
        }
        string folder = Directory.CreateDirectory(Path.Combine(_root, "real")).FullName;
        string link = Path.Combine(_root, "link");
        Directory.CreateSymbolicLink(link, folder);
        through = Path.Combine(link, name);
        return true;
    }

    private static ArchiveTargetReview CabReviewed(string path, byte[] bytes, string identity)
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        string revision = Convert.ToHexString(SHA256.HashData(bytes));
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, Ct);
        var assessment = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, catalog, Ct), revision, bytes.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
        var native = new ArchiveFileObservation(new ArchiveObjectVersion(identity, bytes.Length, revision), "parent",
            Path.GetFileName(path), new string('A', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier),
            new ArchiveTimestamp(1700000000, 0), 0x1a4);
        return new(path, profile, native, assessment);
    }

    private sealed class Sink : IEnumerationSink
    {
        public List<EntryData> Entries { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries) { foreach (var entry in entries) Entries.Add(entry); }
        public void ReportIssue(LocalizedText message) { }
    }
}
