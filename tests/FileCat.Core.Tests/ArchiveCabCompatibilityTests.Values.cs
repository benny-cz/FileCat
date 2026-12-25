using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.7, <c>ArchiveCabCompatibilityTests</c> (WP-W7): what a build does with a persisted value it does not know,
/// tested with a value unknown to this build, and the numbers of plan §5.10.
/// </summary>
public sealed partial class ArchiveCabCompatibilityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ArchiveWriteProfile Preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);

    [Fact]
    public void An_unknown_profile_format_number_is_refused_everywhere_it_is_decoded()
    {
        // Slot 0 of the profile record is the format number: 10 is Cab, 11 is no format of this build.
        byte[] encoded = new byte[ArchiveWriteProfileEncoding.MaximumBytes];
        Assert.Equal(ArchiveWriteProfileEncoding.MaximumBytes, ArchiveWriteProfileEncoding.Write(Preserve, encoded));
        Assert.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(encoded));
        Assert.Equal(Preserve, ArchiveWriteProfileEncoding.Decode(encoded));
        BinaryPrimitives.WriteInt32LittleEndian(encoded, 11);
        Assert.Equal(ArchiveWriteReason.InvalidRequest,
            Assert.Throws<ArchiveWriteException>(() => ArchiveWriteProfileEncoding.Decode(encoded)).Reason);

        using var root = new TempDir();
        // A journal whose archive transaction has "format":11 reads as unsupported, and asks for every artifact to be kept.
        string archive = Path.Combine(root.Path, "x.cab");
        string journalPath;
        using (var journal = JobJournal.Create(root.Dir("journals"), new Job(new JobRequest
        {
            Kind = JobKind.ArchiveUpdate,
            Archive = new(archive, null, [], Profile: Preserve),
        }, LocalizedText.Rendered("a CAB job of a newer build"), "cab", [], [])))
        {
            journalPath = journal.Path;
            journal.ArchiveTransaction(new ArchiveTransactionFacts(Guid.NewGuid(), 1, Preserve, ArchiveTransactionPhase.Reserved,
                archive, "parent", null, Path.Combine(root.Path, ".x.cab.stage"), null));
        }
        Assert.Null(JournalRecovery.ReadArchiveTransactions(journalPath).Problem);
        Assert.Equal(1, RewriteArchiveRecords(journalPath, profile => profile["format"] = 11));
        byte[] before = File.ReadAllBytes(journalPath);
        var recovery = JournalRecovery.ReadArchiveTransactions(journalPath);
        Assert.Equal("Archive transaction facts are unsupported, incomplete or inconsistent; retain all related artifacts for review.",
            recovery.Problem);
        Assert.True(recovery.RequiresReview);
        Assert.Empty(recovery.Transactions);
        Assert.Equal(before, File.ReadAllBytes(journalPath));

        // A manifest sidecar with it: its reader refuses it before interpreting anything, and the file is left as it was.
        byte[] cabinet = CabFixtures.B0().Build();
        string revision = Convert.ToHexString(SHA256.HashData(cabinet));
        var manifest = StrictCabCatalog.Manifest(Preserve, StrictCabCatalog.Read(new MemoryStream(cabinet, false), revision, Ct), Ct);
        var nonce = Guid.NewGuid();
        string sidecarPath = Path.Combine(root.Path, ".x.cab.manifest");
        ArchiveManifestSidecarInfo info;
        using (var output = new FileStream(sidecarPath, FileMode.CreateNew, FileAccess.ReadWrite))
            info = ArchiveManifestSidecar.Write(output, nonce, ArchiveManifestPurpose.AssessedSource, manifest, Ct);
        using (var input = File.OpenRead(sidecarPath))
        using (var reader = ArchiveManifestSidecar.OpenRead(input, info, nonce, ArchiveManifestPurpose.AssessedSource, Preserve, Ct))
            Assert.Equal(manifest.Digest, Complete(reader));
        byte[] sidecar = File.ReadAllBytes(sidecarPath);
        // The profile's slot 0 is at offset 28: magic (8), flags (4) and the transaction's nonce (16) come first.
        Assert.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(sidecar.AsSpan(28)));
        BinaryPrimitives.WriteInt32LittleEndian(sidecar.AsSpan(28), 11);
        File.WriteAllBytes(sidecarPath, sidecar);
        using (var input = File.OpenRead(sidecarPath))
        {
            var refused = Assert.Throws<ArchiveWriteException>(() =>
                ArchiveManifestSidecar.OpenRead(input, info, nonce, ArchiveManifestPurpose.AssessedSource, Preserve, Ct));
            Assert.Equal(ArchiveWriteReason.NeedsReview, refused.Reason);
        }
        Assert.Equal(sidecar, File.ReadAllBytes(sidecarPath));
    }

    [Fact]
    public void A_session_record_with_an_unknown_format_name_is_kept_as_unsupported()
    {
        // The records are the ordinary account's: an elevated process takes none of them, so the test takes the ordinary case.
        using var ordinary = ProcessAuthorityScopes.Ordinary();
        using var root = new TempDir();
        string id = Guid.NewGuid().ToString("N");
        string directory = Directory.CreateDirectory(Path.Combine(root.Path, id)).FullName;
        string working = Path.Combine(directory, "member.txt");
        File.WriteAllText(working, "the working copy of a cabinet member");
        // A path-backed (version 2) edit of a cabinet member, with the native evidence such a record carries.
        string sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(working)));
        var record = new EditSessionRecord
        {
            Id = id, WorkingPath = working, MemberPath = "member.txt", ArchivePath = Path.Combine(root.Path, "x.cab"),
            ArchiveFormat = ArchiveWriteFormat.Cab, ArchiveProfile = Preserve,
            ArchiveIdentity = "cabinet", ArchiveParentIdentity = "parent", ArchiveMetadataDigest = new string('A', 64),
            WorkingIdentity = "working", WorkingDirectoryIdentity = "session", Baseline = new(1024, 0, new string('B', 64)),
            MemberCatalogRevision = new string('B', 64), MemberMetadataSha256 = new string('C', 64), BaseSha256 = sha256,
            MemberLength = new FileInfo(working).Length,
        };
        // The store writes enums by their names (EditSessionStore's options).
        var node = JsonSerializer.SerializeToNode(record, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } })!.AsObject();
        // The CAB build writes the format by its name, also in the profile.
        Assert.Equal("Cab", node["ArchiveFormat"]!.GetValue<string>());
        Assert.Equal("Cab", node["ArchiveProfile"]!["Format"]!.GetValue<string>());
        string path = Path.Combine(directory, "session.json");
        var store = new EditSessionStore(root.Path, new PortableFileOperations());
        File.WriteAllText(path, node.ToJsonString());
        Assert.True(Assert.Single(store.LoadAll()).IsSupported);

        // A name this build does not know: the session is kept as unsupported, and so are its working files.
        node["ArchiveFormat"] = "Future";
        byte[] bytes = Encoding.UTF8.GetBytes(node.ToJsonString());
        File.WriteAllBytes(path, bytes);
        var loaded = Assert.Single(store.LoadAll());
        Assert.False(loaded.IsSupported);
        Assert.Equal("This edit-session version or archive profile is not supported. Its working files are kept.", loaded.UnsupportedReason);
        Assert.Equal(id, loaded.Id);
        Assert.Equal(working, loaded.WorkingPath);
        Assert.Throws<NotSupportedException>(() => store.Save(loaded));
        Assert.Throws<NotSupportedException>(() => store.Discard(loaded));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal("the working copy of a cabinet member", File.ReadAllText(working));
    }

    [Fact]
    public void Numbers_that_must_not_move_have_not_moved()
    {
        Assert.Equal(1, ArchiveWriteManifest.Schema);
        Assert.Equal(5, ArchiveTransactionFacts.SchemaVersion);
        Assert.Equal(2, EditSessionRecord.CurrentVersion);
        Assert.Equal(3, EditSessionRecord.NativeStorageVersion);
        // Profile lengths: the 16 bytes of version 1 and the 52 of version 2, which a CAB profile has.
        Assert.Equal((16, 52), (ArchiveWriteProfileEncoding.LegacyBytes, ArchiveWriteProfileEncoding.MaximumBytes));
        Span<byte> encoded = stackalloc byte[64];
        Assert.Equal(16, ArchiveWriteProfileEncoding.Write(new ArchiveWriteProfile(ArchiveWriteFormat.Zip), encoded));
        Assert.Equal(52, ArchiveWriteProfileEncoding.Write(Preserve, encoded));
        Assert.Equal(52, ArchiveWriteProfileEncoding.Write(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), encoded));
        // The worker protocol's versions and its header.
        Assert.Equal((1, 2, 36), (ArchiveWorkerProtocol.Version, ArchiveWorkerProtocol.SecretVersion, ArchiveWorkerProtocol.HeaderBytes));
        // JobKind has no new member: the list and numbers of the baseline commit of plan §2.1.
        Assert.Equal(
        [
            "Copy", "Move", "Recycle", "Delete", "CreateDirectory", "CreateFile", "Rename", "Extract", "Restore", "Checksum",
            "Attributes", "Registry", "ArchiveUpdate", "ArchiveTest", "Elevated", "CreateLink", "VerifyChecksums", "ApplyCommand",
            "VerifyBeside", "Undo", "StorageTransform", "ReviewedAnalysisCopy", "Permissions",
        ], Enum.GetNames<JobKind>());
        Assert.Equal(Enumerable.Range(0, 23), Enum.GetValues<JobKind>().Select(kind => (int)kind));
    }

    [Fact]
    public void The_new_values_are_the_planned_ones()
    {
        Assert.Equal(10, (int)ArchiveWriteFormat.Cab);
        Assert.Equal(9, (int)ArchiveControlRecord.FolderWitnesses);
        Assert.Equal([(0, "Stored"), (1, "Mszip"), (3, "Lzx"), (255, "Preserve")],
            Enum.GetValues<ArchiveCabMethod>().Select(method => ((int)method, method.ToString())));
        // The schema byte of the member metadata and of the features is 1.
        Assert.Equal(1, ArchiveCabMetadata.Encode(0x20, 0x5C2F, 0x6C5D, "a.txt"u8)[0]);
        Assert.Equal(1, ArchiveCabFeatures.Encode(false, 0, 0, 0, 0, 0, 0, [], [(0, 1, 5, 1)])[0]);
        byte[] cabinet = CabFixtures.B0().Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, false), Convert.ToHexString(SHA256.HashData(cabinet)), Ct);
        Assert.Equal(1, catalog.Features[0]);
        Assert.All(catalog.Files, file => Assert.Equal(1, file.Metadata[0]));
    }

    /// <summary>Reads a sidecar to its end and returns the manifest digest it verified.</summary>
    private static string? Complete(ArchiveManifestSidecarReader reader)
    {
        while (reader.ReadNext() is not null) { }
        return reader.VerifiedManifestDigest;
    }

    /// <summary>
    /// Changes the profile of every archive transaction record of a job journal and writes each changed line with its
    /// checksum, as a newer build would have written it; returns the number of records changed.
    /// </summary>
    private static int RewriteArchiveRecords(string path, Action<JsonObject> change)
    {
        int changed = 0;
        var lines = File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var node = JsonNode.Parse(line[9..])!.AsObject();
            if (node["t"]?.GetValue<string>() is not { } type || !type.StartsWith("archive-", StringComparison.Ordinal) ||
                node["profile"] is not JsonObject profile) return line;
            change(profile);
            changed++;
            string json = node.ToJsonString();
            return $"{Crc32.HashToUInt32(Encoding.UTF8.GetBytes(json)):x8} {json}";
        }).ToArray();
        File.WriteAllText(path, string.Join("", lines.Select(line => line + "\n")), new UTF8Encoding(false));
        return changed;
    }
}
