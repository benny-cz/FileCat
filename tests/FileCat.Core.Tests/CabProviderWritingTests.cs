using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.Resources;
using FileCat.Tests;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Tests;

public sealed class CabProviderWritingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    /// <summary>The existing suffix of a read-only reason (UI_TEXT.md §2.1, "What follows a CAB-RO text": not a CAB-specific reason).</summary>
    private const string CopySuffix = " Copy (extract) members with F5 to work with them in a folder.";
    private static readonly LocationCapabilities[] MemberChanges =
        [LocationCapabilities.TransferTarget, LocationCapabilities.Delete, LocationCapabilities.Rename, LocationCapabilities.ExternalEdit];

    [Fact]
    public void A_cabinet_on_a_composed_route_is_a_write_target_with_the_Preserve_profile()
    {
        using var fixture = new CabProviderFixture(CabFixtures.B1().Build());
        Assert.True(fixture.Archives.TryGetWriteTarget(fixture.Root, out string path, out var profile));
        Assert.Equal(fixture.Path, path);
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), profile);
    }

    [Fact]
    public void Create_directory_is_never_granted_and_explains_CAB_OP_08()
    {
        using var fixture = new CabProviderFixture(CabFixtures.B1().Build());
        fixture.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        fixture.List(fixture.Root);
        var capabilities = fixture.Archives.GetCapabilities(fixture.Root);
        Assert.True(capabilities.HasFlag(LocationCapabilities.TransferTarget));
        Assert.True(capabilities.HasFlag(LocationCapabilities.Delete));
        Assert.True(capabilities.HasFlag(LocationCapabilities.Rename));
        Assert.False(capabilities.HasFlag(LocationCapabilities.CreateDirectory));
        Assert.Equal(CabUiText.Text("CAB-OP-08"), fixture.Archives.ExplainUnavailable(
            fixture.Root, LocationCapabilities.CreateDirectory));

        fixture.Archives.MutationAvailability = _ => ArchiveJobAvailability.Unqualified;
        Assert.False(fixture.Archives.GetCapabilities(fixture.Root).HasFlag(LocationCapabilities.CreateDirectory));
        Assert.Equal(CabUiText.Text("CAB-OP-08"), fixture.Archives.ExplainUnavailable(
            fixture.Root, LocationCapabilities.CreateDirectory));

        // The first cabinet of M:SetMszip on a composed route.
        using (var set = new CabProviderFixture(File.ReadAllBytes(CabFixtures.Committed(CabRefusalFixtures.SetMszipFirst)),
                   CabRefusalFixtures.SetMszipFirst))
        {
            for (int part = 2; part <= 4; part++)
                File.Copy(CabFixtures.Committed($"FileCat.CabSet.Mszip.{part}.cab"), set.FileAt($"FileCat.CabSet.Mszip.{part}.cab"));
            set.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
            Assert.NotEmpty(set.List(set.Root).Entries);
            NoFolders(set.Archives, set.Root);
        }
        // B1 inside a ZIP.
        using (var holder = new CabProviderFixture(CabFixtures.B1().Build()))
        {
            holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
            string zipPath = holder.FileAt("outer.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            using (var entry = zip.CreateEntry("inner.cab").Open())
                entry.Write(CabFixtures.B1().Build());
            var outer = ZipProvider.ForFile(zipPath);
            NoFolders(holder.Archives, holder.Zip.GetChildLocation(outer, Assert.Single(holder.List(outer).Entries))!);
        }
        // B1 with no backend composed.
        using (var bare = new CabProviderFixture(CabFixtures.B1().Build()))
        {
            Assert.NotEmpty(bare.List(bare.Root).Entries);
            NoFolders(bare.Archives, bare.Root);
        }

        static void NoFolders(ArchiveProvider archives, Location location)
        {
            Assert.False(archives.GetCapabilities(location).HasFlag(LocationCapabilities.CreateDirectory));
            Assert.Equal(CabUiText.Text("CAB-OP-08"), archives.ExplainUnavailable(location, LocationCapabilities.CreateDirectory).ToString());
        }
    }

    [Fact]
    public void CarriesSignature_is_true_only_for_a_listed_cabinet_with_a_signature_area()
    {
        using var signed = new CabProviderFixture(CabFixtures.Signed());
        Assert.False(signed.Archives.CarriesSignature(signed.Root));
        signed.List(signed.Root);
        Assert.True(signed.Archives.CarriesSignature(signed.Root));

        using var unsigned = new CabProviderFixture(CabFixtures.B1().Build());
        unsigned.List(unsigned.Root);
        Assert.False(unsigned.Archives.CarriesSignature(unsigned.Root));
        Assert.False(unsigned.Archives.CarriesSignature(ZipProvider.ForFile(unsigned.Path)));
    }

    [Theory]
    [InlineData("R:ro01a")]
    [InlineData("R:ro04")]
    public void A_listed_cabinet_with_a_header_level_refusal_withholds_and_explains_each_capability(string row)
    {
        var (bytes, id) = row == "R:ro01a" ? (CabRefusalFixtures.Ro01a(), "CAB-RO-01") : (CabRefusalFixtures.Ro04(), "CAB-RO-04");
        using var fixture = new CabProviderFixture(bytes);
        fixture.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        var listed = fixture.List(fixture.Root);
        string reason = CabUiText.Refusal(id);
        // The listing's revision carries the refusal: reading it gives the reason instead of a revision.
        string token = Assert.Single(listed.Entries.Select(entry => fixture.Archives.GetItemRef(fixture.Root, entry).ArchiveRevision).Distinct())!;
        Assert.Equal(reason, Assert.Throws<IOException>(() => fixture.Archives.ResolveListingRevision(token, Ct)).Message);

        var capabilities = fixture.Archives.GetCapabilities(fixture.Root);
        foreach (var capability in MemberChanges.Append(LocationCapabilities.CreateDirectory))
            Assert.False(capabilities.HasFlag(capability), capability.ToString());
        foreach (var capability in MemberChanges)
            Assert.Equal(reason, fixture.Archives.ExplainUnavailable(fixture.Root, capability).ToString());
        Assert.Equal(CabUiText.Text("CAB-OP-08"), fixture.Archives.ExplainUnavailable(fixture.Root, LocationCapabilities.CreateDirectory).ToString());
    }

    [Fact]
    public void The_refusal_comes_before_the_volume_and_incomplete_listing_reasons()
    {
        using var fixture = new CabProviderFixture(File.ReadAllBytes(CabFixtures.Committed(CabRefusalFixtures.SetMszipFirst)),
            CabRefusalFixtures.SetMszipFirst);
        for (int part = 2; part <= 4; part++)
        {
            string leaf = $"FileCat.CabSet.Mszip.{part}.cab";
            File.Copy(CabFixtures.Committed(leaf), fixture.FileAt(leaf));
        }
        // Listed before a route was composed: no revision was read for that listing.
        Assert.NotEmpty(fixture.List(fixture.Root).Entries);
        fixture.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        Assert.False(fixture.Archives.GetCapabilities(fixture.Root).HasFlag(LocationCapabilities.Delete));
        Assert.Equal("Refresh this archive before changing its members.",
            fixture.Archives.ExplainUnavailable(fixture.Root, LocationCapabilities.Delete).ToString());

        // Listed through its first cabinet with the route: the set member's refusal, not the text for several volumes.
        Assert.NotEmpty(fixture.List(fixture.Root).Entries);
        string reason = CabUiText.Refusal("CAB-RO-01");
        var capabilities = fixture.Archives.GetCapabilities(fixture.Root);
        foreach (var capability in MemberChanges)
        {
            Assert.False(capabilities.HasFlag(capability), capability.ToString());
            Assert.Equal(reason, fixture.Archives.ExplainUnavailable(fixture.Root, capability).ToString());
        }
        Assert.False(capabilities.HasFlag(LocationCapabilities.CreateDirectory));
        Assert.Equal(CabUiText.Text("CAB-OP-08"), fixture.Archives.ExplainUnavailable(fixture.Root, LocationCapabilities.CreateDirectory).ToString());
        // A new file (Shift+F4) and Recycle, which a cabinet never grants, give the same reason (CABW W-04).
        foreach (var capability in new[] { LocationCapabilities.CreateFile, LocationCapabilities.Recycle })
        {
            Assert.False(capabilities.HasFlag(capability), capability.ToString());
            Assert.Equal(reason, fixture.Archives.ExplainUnavailable(fixture.Root, capability).ToString());
        }
    }

    [Fact]
    public void A_cabinet_that_was_never_listed_keeps_the_capabilities_of_its_route()
    {
        using var fixture = new CabProviderFixture(CabRefusalFixtures.Ro04());
        fixture.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        void Granted()
        {
            var capabilities = fixture.Archives.GetCapabilities(fixture.Root);
            foreach (var capability in MemberChanges) Assert.True(capabilities.HasFlag(capability), capability.ToString());
            Assert.False(capabilities.HasFlag(LocationCapabilities.CreateDirectory));
            Assert.Equal(0, fixture.Archives.RetainedIndexes);
        }
        Granted();
        // The same answers once the file is gone: no file was read for them.
        File.Delete(fixture.Path);
        Granted();
    }

    [Theory]
    [InlineData("R:ro16b")]
    [InlineData("R:ro17a")]
    public void A_level_B_or_D_refusal_is_not_known_until_a_job_s_assessment(string row)
    {
        using var fixture = new CabProviderFixture(row == "R:ro16b" ? CabRefusalFixtures.Ro16b() : CabRefusalFixtures.Ro17a());
        fixture.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        Assert.NotEmpty(fixture.List(fixture.Root).Entries);
        var capabilities = fixture.Archives.GetCapabilities(fixture.Root);
        foreach (var capability in MemberChanges) Assert.True(capabilities.HasFlag(capability), capability.ToString());
        Assert.False(capabilities.HasFlag(LocationCapabilities.CreateDirectory));
        // Because the reader's WriteRefusal is null: only reading the data, as a job's assessment does, finds the rule.
        using var reader = CabReader.Open(fixture.Path, verifyOpened: null, Ct);
        Assert.Null(reader.WriteRefusal);
    }

    [Fact]
    public void Without_a_route_a_cabinet_is_read_only_with_the_route_reason()
    {
        const string route = "Writing this archive format is not available here yet: its worker and safe-save support are not qualified on this system.";
        foreach (byte[] bytes in new[] { CabFixtures.B1().Build(), CabRefusalFixtures.Ro01a() })
        {
            using var fixture = new CabProviderFixture(bytes);
            Assert.NotEmpty(fixture.List(fixture.Root).Entries);
            var capabilities = fixture.Archives.GetCapabilities(fixture.Root);
            foreach (var capability in MemberChanges)
            {
                Assert.False(capabilities.HasFlag(capability), capability.ToString());
                Assert.Equal(route + CopySuffix, fixture.Archives.ExplainUnavailable(fixture.Root, capability).ToString());
            }
            Assert.Equal(CabUiText.Text("CAB-OP-08"), fixture.Archives.ExplainUnavailable(fixture.Root, LocationCapabilities.CreateDirectory).ToString());
        }

        // A cabinet inside another archive gives that reason.
        using var holder = new CabProviderFixture(CabFixtures.B1().Build());
        string zipPath = holder.FileAt("outer.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var entry = zip.CreateEntry("inner.cab").Open())
            entry.Write(CabFixtures.B1().Build());
        var outer = ZipProvider.ForFile(zipPath);
        var nested = holder.Zip.GetChildLocation(outer, Assert.Single(holder.List(outer).Entries))!;
        foreach (var capability in MemberChanges)
        {
            Assert.False(holder.Archives.GetCapabilities(nested).HasFlag(capability), capability.ToString());
            Assert.Equal("Archives inside other archives are read-only." + CopySuffix, holder.Archives.ExplainUnavailable(nested, capability).ToString());
        }
        Assert.Equal(CabUiText.Text("CAB-OP-08"), holder.Archives.ExplainUnavailable(nested, LocationCapabilities.CreateDirectory).ToString());

        // On Windows, so does a cabinet on a network share (nothing is read for it).
        if (!OperatingSystem.IsWindows()) return;
        var share = ArchiveProvider.ForFile(@"\\server.invalid\share\x.cab", ArchiveKind.Cab);
        foreach (var capability in MemberChanges)
            Assert.Equal("Archives on network shares are read-only: safe saving on shares is not qualified." + CopySuffix,
                holder.Archives.ExplainUnavailable(share, capability).ToString());
        Assert.Equal(CabUiText.Text("CAB-OP-08"), holder.Archives.ExplainUnavailable(share, LocationCapabilities.CreateDirectory).ToString());
    }

    [Fact]
    public void ReaderKind_and_the_session_shape_know_Cab()
    {
        // ReaderKind(Cab): with nothing listed, the reviewed member of a cabinet whose name says nothing of its kind is read
        // through the reader of the kind that the edit profile's format names.
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "opaque.bin");
        byte[] cabinet = CabFixtures.B0().Build();
        File.WriteAllBytes(path, cabinet);
        var files = new IdentityAwareTestFiles();
        var provider = new ArchiveProvider(Path.Combine(temp.Path, "spool"), new ProviderRegistry())
        { GetSourceIdentity = files.GetFileIdentity, GetOpenedSourceIdentity = files.GetHandleIdentity };
        var target = Reviewed(path, cabinet, files.GetFileIdentity(path)!);
        try
        {
            Assert.Equal(0, provider.RetainedIndexes);
            using (var content = provider.OpenReviewedMember(target, "b.txt", null, Ct))
            {
                byte[] bytes = new byte[8];
                Assert.Equal(5, content.Read(0, bytes));
                Assert.Equal("bravo"u8.ToArray(), bytes[..5]);
            }
            Assert.Equal(1, provider.RetainedIndexes);
        }
        finally { provider.Release(path); }

        // The session shape: an edit of a cabinet member stores the format name Cab, and the record is accepted as it is
        // written and as it is read back.
        var store = new EditSessionStore(Path.Combine(temp.Path, "sessions"), files);
        var member = Assert.Single(target.Assessment.Manifest.Members, item => item.Name == "b.txt");
        var record = store.CreateArchive(new EditSource(target, member, "bravo"u8.ToArray(), files), "b.txt", Ct);
        Assert.Equal(ArchiveWriteFormat.Cab, record.ArchiveFormat);
        Assert.True(record.IsSupported);
        using (var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(store.SessionDirectory(record), "session.json"))))
            Assert.Equal("Cab", json.RootElement.GetProperty("ArchiveFormat").GetString());
        var loaded = Assert.Single(store.LoadAll());
        Assert.True(loaded.IsSupported);
        Assert.Equal(record, loaded);
    }

    private static ArchiveTargetReview Reviewed(string path, byte[] bytes, string identity)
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

    private sealed class EditSource(ArchiveTargetReview target, ArchiveManifestMember member, byte[] bytes,
        IdentityAwareTestFiles files) : IArchiveEditSource
    {
        public ArchiveTargetReview Target => target;
        public ArchiveManifestMember Member => member;
        public IContentSource OpenContent(CancellationToken ct) => new MemoryContentSource(member.Name, bytes);
        public void ReviewSource(CancellationToken ct) => ct.ThrowIfCancellationRequested();
        public string WorkingIdentity(SafeFileHandle handle) => files.GetHandleIdentity(handle)!;
        public void PreserveOrigin(FileStream workingFile, EditDirectoryLease? folder, string workingPath, CancellationToken ct) =>
            ct.ThrowIfCancellationRequested();
    }
}
