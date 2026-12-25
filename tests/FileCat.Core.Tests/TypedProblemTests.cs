using System.Security.Cryptography;
using System.Text;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Archives.Rar;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Content;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.Verification;
using FileCat.Recovery;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Lease = FileCat.Core.Tests.ArchiveTargetReviewTests.Lease;
using Scripted = FileCat.Core.Tests.ArchiveAssessmentClientTests.Scripted;

namespace FileCat.Core.Tests;

/// <summary>
/// Problems that code tells apart by a value and not by the words of their message (<c>CONVERSION_RULES.md</c> §5). The
/// rows whose code is in FileCat.Archives are here too: this project sees what is internal there.
/// </summary>
[Collection(ArchiveWorkerIntegrationCollection.Name)]
public sealed class TypedProblemTests : IDisposable
{
    private readonly TempDir _dir = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _dir.Dispose();

    // ---- T-16: what a verified file's text says beside its outcome ----------------------------------------------------

    /// <summary>A file that goes away while it is checked is in <see cref="VerificationTests"/>.</summary>
    [Fact]
    public async Task T16_Producer_sets_the_value()
    {
        string sum = Convert.ToHexStringLower(SHA256.HashData("a"u8));
        _dir.Dir("folder");
        string list = _dir.File("SHA256SUMS", $"{sum}  folder\n{sum}  gone.txt\nno checksum\n");
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(new PortableFileOperations(), providers, Path.Combine(_dir.Path, "journal"));

        var job = jobs.Submit(new JobRequest { Kind = JobKind.VerifyChecksums, Sources = [ItemRef.ForFileSystemPath(list, EntryKind.File)] });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        while (!job.State.IsFinished()) await Task.Delay(10, timeout.Token);

        Assert.Equal([("folder", VerificationFindingKind.FolderNotFile, "a folder, not a file"), ("gone.txt", VerificationFindingKind.OutcomeOnly, "missing")],
            job.VerificationReport!.Files.Where(f => f.Outcome == VerifiedOutcome.Missing).Select(f => (f.Name, f.FindingKind, f.Text.ToString())).Order());
        Assert.Equal((VerificationFindingKind.OutcomeOnly, "not checked"),
            Assert.Single(job.VerificationReport.Files, f => f.IsLine) is var line ? (line.FindingKind, line.Text) : default);
    }

    /// <summary>The mark of a signature's result follows from its state; the words stand without it, for a sentence.</summary>
    [Fact]
    public void Signature_words_stand_without_their_mark()
    {
        var beside = new SignatureResult(VerificationState.SignatureUnknownKey, LocalizedText.Rendered("a sentence"), Short: LocalizedText.Rendered("signed by a key found beside it"));
        Assert.Equal(("signed by a key found beside it", "? signed by a key found beside it"), (Verifier.Words(beside), Verifier.Short(beside)));
        Assert.Equal(["✗ bad signature", "? signed by an unknown key", "signature not checked"],
            new[] { VerificationState.SignatureBad, VerificationState.SignatureUnknownKey, VerificationState.SignatureUnchecked }
                .Select(state => Verifier.Short(new SignatureResult(state, LocalizedText.Rendered("a sentence"))).ToString()));
    }

    // ---- T-18: an archive whose existing password is needed ------------------------------------------------------------

    [Fact]
    public async Task T18_Producer_sets_the_value()
    {
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => Protected().ReviewAsync(
            Path.Combine(_dir.Path, "target"), ArchiveNativeJobCases.Profile(ArchiveWriteFormat.SevenZip, 0), null, Ct, preserveEncryption: true));

        Assert.Equal((ArchiveWriteReason.UnsupportedFeature, ArchivePasswordProblem.ExistingPasswordNeeded), (error.Reason, error.PasswordProblem));
        Assert.Equal(ArchivePasswordProblem.ExistingPasswordNeeded, ArchiveWriteException.PasswordRequired().PasswordProblem);
        Assert.Equal(ArchivePasswordProblem.None, ArchiveWriteException.ProtectionMismatch(ArchiveEncryptionMode.Data).PasswordProblem);
    }

    /// <summary>Who edits a member or reviews a change to one is asked for the password, and for nothing else.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public async Task T18_Consumer_decides_by_the_value(string language)
    {
        using var scope = Loc.UseForTest(language);
        string path = _dir.File("target.7z", "The review never reads this file.");
        string digest = new('A', 64);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string spool = Path.Combine(_dir.Path, "spool");
        var zip = new ZipProvider(spool);
        var archives = new ArchiveProvider(spool, providers);
        var jobs = new JobManager(new PortableFileOperations(), providers, Path.Combine(_dir.Path, "journal"), new([new Reviewing(Protected())]));
        ArchiveMutationHost.BindProviders(jobs, zip, archives);

        var members = new ArchiveMemberHost(jobs, zip, archives);
        var change = await Assert.ThrowsAsync<ArchiveWriteException>(() => members.ReviewAsync(ArchiveProvider.ForFile(path), null, Ct));
        Assert.Equal(ArchiveWriteReason.PasswordRequired, change.Reason);

        var edits = new ArchiveEditHost(jobs, new EditSessionStore(Path.Combine(_dir.Path, "edits"), new PortableFileOperations()), zip, archives);
        var record = new EditSessionRecord
        {
            Id = "edit", ArchivePath = path, ArchiveFormat = ArchiveWriteFormat.SevenZip, ArchiveProfile = ArchiveWriteProfile.ForSevenZip(),
            ArchiveIdentity = "archive", ArchiveParentIdentity = "parent", ArchiveMetadataDigest = digest, MemberCatalogRevision = digest,
            MemberMetadataSha256 = digest, BaseSha256 = digest, WorkingIdentity = "copy", WorkingDirectoryIdentity = "folder", MemberPath = "notes.txt",
            WorkingPath = Path.Combine(_dir.Path, "edits", "edit", "notes.txt"),
        };
        Assert.True(record.IsSupported);
        var edit = await Assert.ThrowsAsync<ArchiveWriteException>(() => edits.ReviewRetainedAsync(record, null, Ct));
        Assert.Equal(ArchiveWriteReason.PasswordRequired, edit.Reason);
    }

    /// <summary>A reviewer whose worker finds that the archive is protected.</summary>
    private static ArchiveTargetReviewer Protected()
    {
        Scripted? child = null;
        var profile = ArchiveNativeJobCases.Profile(ArchiveWriteFormat.SevenZip, 0);
        return new((path, _) => new Lease(Path.GetFileName(path), () => child is null || child.Disposed), new((nonce, _) => child = new(ArchiveTargetReviewTests.Script(
            nonce, ArchiveTargetReviewTests.Manifest(profile), ArchiveWriteException.ProtectionMismatch(ArchiveEncryptionMode.Data).Reason)), protocolVersion: 2));
    }

    private sealed class Reviewing(ArchiveTargetReviewer reviewer) : IArchiveJobBackend
    {
        public ArchiveWriteFormat Format => ArchiveWriteFormat.SevenZip;
        public ArchiveTargetReviewer? TargetReviewer => reviewer;
        public ArchiveJobAvailability Availability(ArchivePlan plan) => ArchiveJobAvailability.Ready;
        public void Execute(ArchiveJobExecution execution) => throw new NotSupportedException();
    }

    // ---- T-19: a place where FileCat writes no archives ---------------------------------------------------------------

    /// <summary>What archive writing needs is told; that the place could not be judged is told in general words.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void T19_Producer_sets_the_value_and_Consumer_decides_by_it(string language)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The Unix archive writer.");
        if (Environment.IsPrivilegedProcess) Assert.Skip("The writer refuses root; run as an ordinary user.");
        using var scope = Loc.UseForTest(language);
        string real = UnixFiles.RealPath(_dir.Dir("shared"))!;
        File.SetUnixFileMode(real, (UnixFileMode)0x1FF); // 0777

        using (var folder = UnixArchiveDirectory.Open(real))
        {
            var error = Assert.Throws<ArchiveWriteException>(folder.CheckCreationNamespace);
            Assert.True(error.IsRequirementRefusal);
            Assert.Equal(error.Message, UnixArchiveJobBackend.TargetProblem(Path.Combine(real, "a.zip")));
        }
        Assert.Equal(UnixArchiveJobBackend.Unavailable, UnixArchiveJobBackend.TargetProblem("a.zip"));
    }

    // ---- T-24: a state that is not known ------------------------------------------------------------------------------

    [Fact]
    public void T24_Producer_sets_the_value()
    {
        var volumes = Partitions(out _);
        Assert.Equal([null, "FAT16"], volumes.Select(v => v.FileSystem));
        Assert.Equal(["Unknown", "FAT16"], volumes.Select(v => v.FileSystemText.ToString()));
        Assert.StartsWith("Unknown (", volumes[0].Title, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public async Task T24_Consumer_decides_by_the_value(string language)
    {
        using var scope = Loc.UseForTest(language);

        // A partition that FileCat cannot read is listed, and it cannot be opened.
        Partitions(out string image);
        var recovery = new RecoveryProvider();
        var rows = new Rows();
        try { await recovery.EnumerateAsync(RecoveryProvider.ForImage(image), rows, Ct); }
        finally { recovery.CloseAll(); }
        Assert.Equal([true, false], rows.Items.Select(row => row.Has(EntryFlags.Unavailable)));
        Assert.Equal([true, false], rows.Items.Select(row => ((RecoveryVolumeTag)row.Tag!).Facts is null));

        // No record of a file's extents says that nothing is shared only when the system gave all of them.
        const string Source = "FIEMAP on the held regular file with sync disabled";
        var all = UnixFileRecords.LinuxExtentSection(new(FactState.Known, [], FactScope.ExtentSample, LocalizedText.Rendered(Source)));
        var none = UnixFileRecords.LinuxExtentSection(new(FactState.Unsupported, [], FactScope.ExtentSample, LocalizedText.Rendered(Source), LocalizedText.Rendered("Not offered here.")));
        Assert.NotEqual(all.Fields[0].Value, none.Fields[0].Value);
        Assert.NotEqual(all.Fields[2].Value, none.Fields[2].Value);
        Assert.Equal(none.Fields[0].Value, none.Fields[2].Value);
        if (language == "en")
            Assert.Equal(("0", "No returned record reports sharing", "Unavailable"), (all.Fields[0].Value, all.Fields[2].Value, none.Fields[2].Value));
    }

    /// <summary>A disk with two partitions: one that holds nothing FileCat knows, and one with FAT16.</summary>
    private IReadOnlyList<RecoveryVolume> Partitions(out string image)
    {
        byte[] fat = File.ReadAllBytes(RecoveryFixtures.Image("fat16"));
        const int Unknown = 2048, Known = 8192;
        byte[] disk = PartitionSearchTests.Disk(4 + (fat.Length + 1024 * 1024 - 1) / (1024 * 1024),
            [(0x83, Unknown, 2048), (0x06, Known, fat.Length / 512)], (Known * 512, fat));
        Encoding.ASCII.GetBytes("Nothing that FileCat reads").CopyTo(disk, Unknown * 512);
        image = Path.Combine(_dir.Path, "disk.img");
        File.WriteAllBytes(image, disk);
        using var source = new ImageFileSource(image);
        return RecoveryScanner.Scan(source, Ct);
    }

    private sealed class Rows : IEnumerationSink
    {
        internal readonly List<EntryData> Items = [];
        public void AddBatch(ReadOnlySpan<EntryData> batch) => Items.AddRange(batch);
        public void ReportIssue(LocalizedText message) { }
    }

    // ---- T-25: how far gpg trusts a key -------------------------------------------------------------------------------

    /// <summary>Only a key that is trusted makes a signature good, whatever its trust is called.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void T25_Producer_sets_the_value_and_Consumer_decides_by_it(string language)
    {
        using var scope = Loc.UseForTest(language);
        (string Status, KeyTrust Trust, string Name, bool Trusted)[] lines =
        [
            ("TRUST_ULTIMATE 0 pgp", KeyTrust.UltimatelyTrusted, "ultimately trusted", true),
            ("TRUST_FULLY 0 pgp", KeyTrust.FullyTrusted, "fully trusted", true),
            ("TRUST_MARGINAL 0 pgp", KeyTrust.MarginallyTrusted, "marginally trusted", false),
            ("TRUST_UNDEFINED 0 pgp", KeyTrust.NotCertifiedAsTrusted, "not certified as trusted", false),
            ("TRUST_NEVER 0 pgp", KeyTrust.MarkedNeverToBeTrusted, "marked never to be trusted", false),
            ("NEWSIG", KeyTrust.Unknown, "", false),
        ];
        Assert.Equal(Enum.GetValues<KeyTrust>().Order(), lines.Select(line => line.Trust).Order());

        foreach (var (status, trust, name, trusted) in lines)
        {
            var result = OpenPgp.Interpret("[GNUPG:] GOODSIG 0123 Someone\n[GNUPG:] " + status + "\n");
            Assert.Equal(trusted ? VerificationState.SignatureGood : VerificationState.SignatureUnknownKey, result.State);
            Assert.Equal(trusted, result.Signer is not null);
            if (language != "en") continue;
            Assert.Contains(trust == KeyTrust.Unknown ? "gpg did not say whether the key is valid" : "the key is " + name, result.Text, StringComparison.Ordinal);
        }
    }

    // ---- T-49: an archive whose names are encrypted -------------------------------------------------------------------

    [Fact]
    public void T49_Producer_sets_the_value()
    {
        var inner = new IOException("The archive library's message.");
        var error = RarArchive.EncryptedList(inner);
        Assert.Equal(ArchivePasswordProblem.ExistingPasswordNeeded, Fault.Reason<ArchivePasswordProblem>(error));
        Assert.Equal((RarArchive.EncryptedListMessage, inner), (error.Message, error.InnerException));
        Assert.Equal(ArchivePasswordProblem.None, Fault.Reason<ArchivePasswordProblem>(new InvalidDataException(RarArchive.EncryptedListMessage)));
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("en", false)]
    [InlineData("qps-ploc", true)]
    [InlineData("qps-ploc", false)]
    public void T49_Consumer_decides_by_the_value(string language, bool rar)
    {
        using var scope = Loc.UseForTest(language);
        string path = Path.Combine(_dir.Path, rar ? "names.rar" : "names.7z"), damaged = _dir.File(rar ? "damaged.rar" : "damaged.7z", "This is no archive.");
        ArchivePasswordReadFixture.Create(path, rar, hidden: true);
        var provider = new ArchiveProvider(Path.Combine(_dir.Path, "spool"), new ProviderRegistry());
        try
        {
            Assert.Throws<ArchiveReadPasswordRequiredException>(() => provider.OpenReadView(ArchiveProvider.ForFile(path), null, Ct));
            Assert.IsNotType<ArchiveReadPasswordRequiredException>(Record.Exception(() => provider.OpenReadView(ArchiveProvider.ForFile(damaged), null, Ct)));

            // RAR 4 with encrypted names stays closed, also with a password: FileCat says that it cannot read it.
            if (!rar) return;
            using var password = new ArchiveJobPassword("test");
            Assert.Throws<NotSupportedException>(() => PasswordMemberReader.Open(
                Path.Combine(AppContext.BaseDirectory, "TestData", "Archives", "Rar.encrypted_filesAndHeader.rar"), ArchiveKind.Rar, password, (_, _) => { }, Ct));
        }
        finally { provider.Release(path); }
    }

    // ---- T-50: an item that a volume's own entries do not hold --------------------------------------------------------

    [Theory]
    [InlineData("fat16")]
    [InlineData("exfat")]
    public void T50_Producer_sets_the_value(string volume)
    {
        byte[] bytes = File.ReadAllBytes(RecoveryFixtures.Image(volume));
        byte[] Read(long offset, int count) => offset >= bytes.Length ? [] : bytes.AsSpan((int)offset, (int)Math.Min(count, bytes.Length - offset)).ToArray();

        Assert.NotNull(FatEntries.Describe(Read, "keep.txt", out LocalizedText? problem, out bool notFound));
        Assert.Equal((null, false), (problem, notFound));
        Assert.Null(FatEntries.Describe(Read, "no such file.txt", out problem, out notFound));
        Assert.True(notFound);
        Assert.Contains("“no such file.txt” was not found", problem, StringComparison.Ordinal);

        // A volume that cannot be read, or an item below a file, is another problem.
        Assert.Null(FatEntries.Describe((_, _) => throw new IOException("It does not answer."), "keep.txt", out problem, out notFound));
        Assert.False(notFound);
        Assert.Null(FatEntries.Describe(Read, "keep.txt/below", out problem, out notFound));
        Assert.False(notFound);
        Assert.NotNull(problem);
    }

    [Fact]
    public void T50_Consumer_decides_by_the_value()
    {
        Assert.StartsWith("It is not there. The disk is read as it is now", UnixFileRecords.MacEntryProblem(LocalizedText.Rendered("It is not there."), notFound: true), StringComparison.Ordinal);
        Assert.StartsWith("It was not found. The disk is read as it is now", UnixFileRecords.MacEntryProblem(null, notFound: false), StringComparison.Ordinal);
        Assert.Equal("The item was not found, says the driver.", UnixFileRecords.MacEntryProblem(LocalizedText.Rendered("The item was not found, says the driver."), notFound: false));
    }

    // ---- T-65: a reason that two values share -------------------------------------------------------------------------

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void T65_A_reason_that_both_Btrfs_properties_share_is_written_once(string language)
    {
        using var scope = Loc.UseForTest(language);
        var report = FileDetailsReport.Metadata(new FileDetailsSnapshot("/synthetic", DateTimeOffset.UtcNow, Guid.NewGuid()) { Kind = FileObjectKind.File },
            new InspectionSection(LocalizedText.Rendered("fixture"), []));
        var reason = LocalizedText.Rendered("The descriptor could not be reopened.");
        var section = UnixFileRecords.AddLinuxBtrfs(report, null, FactState.Failed, reason, Ct).Technical.Sections[^1];
        Assert.Equal(2, section.Lines.Count);
        Assert.Equal(reason, section.Lines[1]);
        Assert.Equal(section.Fields[0].Value, section.Fields[2].Value);
    }

    // ---- Problems without a row of their own --------------------------------------------------------------------------

    /// <summary>The test of a cabinet counts files whose cabinet is missing as not checked, not as damaged.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Missing_volume_of_a_set_is_no_damage(string language)
    {
        using var scope = Loc.UseForTest(language);
        byte[][] parts = CabSetTests.SplitSet();
        var files = new CabSetTests.MemorySet(("part1.cab", parts[0]), ("part3.cab", parts[2]));
        string first = Path.Combine("fake", "part1.cab");

        using (var reader = CabReader.Open(first, files, Ct))
            Assert.Equal(CabReadProblem.SetPartMissing, Fault.Reason<CabReadProblem>(Assert.Throws<InvalidDataException>(() => reader.Open(1, Ct))));
        var report = CabTester.Run(first, files, null, Ct);
        Assert.Equal((1, 0, 1), (report.Checked, report.Damaged, report.NotChecked));
    }

    /// <summary>A cabinet that expands too far is refused as too large, and a damaged one as invalid.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Expansion_without_end_is_no_damage(string language)
    {
        using var scope = Loc.UseForTest(language);
        Assert.Equal(MemberLimitProblem.ExpansionRatio, Fault.Reason<MemberLimitProblem>(
            Assert.Throws<InvalidDataException>(() => MemberLimits.Of(-1, 1, long.MaxValue, 1000).Check(MemberLimits.RatioAfter + 1))));

        const int Frames = 2100, Frame = 32768;
        byte[] cabinet = new CabTestBuilder().AddFolder(0x0f03, Block.Lzx(CabFixtures.HighExpansionLzx(Frames))).AddFile("zeros", 0, 0, Frames * Frame).Build();
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, Refused(cabinet).Reason);
        cabinet[CabTestParser.Parse(cabinet).Folders[0].Blocks[0].Start + 8] ^= 1;
        Assert.Equal(ArchiveWriteReason.InvalidArchive, Refused(cabinet).Reason);

        static ArchiveWriteException Refused(byte[] cabinet) => Assert.Throws<ArchiveWriteException>(() =>
            StrictCabCatalog.Read(new MemoryStream(cabinet, writable: false), Convert.ToHexString(SHA256.HashData(cabinet)), Ct));
    }
}
