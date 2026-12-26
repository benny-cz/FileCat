using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;
using T = FileCat.Core.Tests.CabTestReportText;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §4.4: every case as the report of <c>CabTester.Run</c> (through <see cref="ArchiveProvider.Test"/>) and as a
/// Test job of the same source through <see cref="JobManager"/>, which must state that report (<see cref="CabTestJobs.States"/>).
/// </summary>
public sealed partial class CabTestCommandTests
{
    [Fact]
    public async Task A_sound_cabinet_reports_every_file_passed_and_the_job_completes()
    {
        const string Lzx18 = "FileCat.Cab.Lzx18.cab", Names1252 = "FileCat.Cab.Names1252.cab";
        (byte[] Bytes, string Name, int Files, string? Refusal)[] cases =
        [
            (Committed(Lzx18), Lzx18, 10, null),
            (CabFixtures.B1().Build(), "x.cab", 7, null),
            (new CabTestBuilder().AddFolder(0, Block.Stored("one"u8.ToArray())).AddFile("one.txt", 0, 0, 3).Build(), "x.cab", 1, null),
            (Committed(Names1252), Names1252, 2, null),
            // The reading edge cases pass too; a writable build adds its note for changes (CAB-T-11).
            (CabFixtures.BadUtf8(), "x.cab", 2, "CAB-RO-11"),
            (CabFixtures.OverlapGap("overlap"), "x.cab", 2, "CAB-RO-13"),
            (CabFixtures.OverlapGap("gap"), "x.cab", 2, "CAB-RO-16"),
            (CabFixtures.OverlapGap("unknown-bits"), "x.cab", 2, "CAB-RO-03"),
        ];
        foreach (var (bytes, name, files, refusal) in cases)
        {
            var (report, job) = await Both(bytes, name);
            Assert.Equal((files, files, 0, 0, 0), Counts(report));
            var expected = new List<ShownTestLine> { Info(T.Passed(name, files, files)) };
            if (refusal is not null) expected.Add(Info(T.Note(CabUiText.Text(refusal))));
            Assert.Equal(expected, report.Shown());
            Assert.Equal(files, job.ItemsDone);
            Assert.Equal(new[] { 0 }, job.CompletedRootIndices);
            Assert.Equal(T.Summary(files, 0, 0, 0), job.Summary);
            Assert.Equal(JobState.Completed, job.State);
        }
        // The cabinet of one file uses the singular forms.
        Assert.Equal("“x.cab” had 1 of 1 file pass. Its data decoded successfully and every required block had a matching checksum. " +
            "Cabinet checksums detect accidental damage.", T.Passed("x.cab", 1, 1));
        Assert.Equal("1 file passed", T.Summary(1, 0, 0, 0));
    }

    [Fact]
    public async Task Files_in_blocks_without_a_checksum_are_decoded_only_and_the_job_warns()
    {
        var (report, job) = await Both(CabFixtures.ZeroChecksums());
        Assert.Equal((2, 0, 2, 0, 0), Counts(report));
        // No CAB-T-01: no file passed.
        Assert.Equal(new[] { Warning(T.WithoutChecksum("x.cab", 2)) }, report.Shown());
        Assert.Equal(2, job.ItemsSkipped);
        Assert.Equal(new[] { 0 }, job.CompletedRootIndices);
        Assert.Equal(T.Summary(0, 2, 0, 0), job.Summary);
        Assert.Equal("0 files passed, 2 decoded but without a checksum", job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task Each_file_takes_the_level_of_the_blocks_that_hold_it()
    {
        // B:stored-4-zero-2: only block 2 has no checksum.
        var (report, job) = await Both(CabFixtures.StoredFourBad2(withoutChecksum: true));
        Assert.Equal((4, 2, 2, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 4)), Warning(T.WithoutChecksum("x.cab", 2)) }, report.Shown());
        Assert.Equal(T.Summary(2, 2, 0, 0), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        // Which files: each alone in the same CAB folder. one.txt lies in block 1 and four.txt in block 3; two.txt and
        // three.txt have bytes in block 2.
        byte[] data = CabFixtureInputs.Lines(90000);
        foreach (var (name, offset, size, level) in new[] { ("one.txt", 0u, 20000u, "checked"), ("two.txt", 20000u, 30000u, "decoded"),
                     ("three.txt", 50000u, 20000u, "decoded"), ("four.txt", 70000u, 20000u, "checked") })
        {
            byte[] alone = new CabTestBuilder().AddFolder(0, Block.Stored(data[..32768]), Block.Stored(data[32768..65536]).Checksum(0),
                Block.Stored(data[65536..])).AddFile(name, 0, offset, size).Build();
            using var cabinet = new CabProviderFixture(alone);
            Assert.Equal(level == "checked" ? (1, 1, 0, 0, 0) : (1, 0, 1, 0, 0), Counts(cabinet.Archives.Test(cabinet.Path, null, Ct)));
        }

        // A zero-length file with a valid folder reference and an in-range offset is checked, also when its CAB folder
        // cannot be read (B:method-4 with a zero-length third entry) ...
        (report, job) = await Both(CabFixtures.B0().AddFile("e.txt", 0, 40005, 0).Field("typeCompress[0]", 4).Build());
        Assert.Equal((3, 1, 0, 0, 2), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 1, 3)), Unsupported("a.txt", "unknown method 4"),
            Unsupported("b.txt", "unknown method 4"), Info(T.Note(CabUiText.Text("CAB-RO-09"))) }, report.Shown());
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        // ... and in a CAB folder without data (M:EmptyFolder).
        const string EmptyFolder = "FileCat.Cab.EmptyFolder.cab";
        (report, job) = await Both(Committed(EmptyFolder), EmptyFolder);
        Assert.Equal((4, 4, 0, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed(EmptyFolder, 4, 4)) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);

        // B:csum-computes-zero: a stored zero is no checksum, also where the computed value is zero too.
        (report, job) = await Both(CabFixtures.ChecksumComputesZero());
        Assert.Equal((1, 0, 1, 0, 0), Counts(report));
        Assert.Equal(new[] { Warning(T.WithoutChecksum("x.cab", 1)) }, report.Shown());
        Assert.Equal(T.Summary(0, 1, 0, 0), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // Two MSZIP frames: the second copies 258 bytes at distance 32,768 into a new member, and only the first frame
        // has no checksum. The new member depends on the unchecked history: both are decoded only.
        byte[] history = CabFixtureInputs.Lines(32768);
        var stored = new DeflateTestBits();
        stored.Stored(history, final: true);
        var match = new DeflateTestBits();
        match.StartFixed(final: true);
        match.Match(258, 32768);
        match.EndFixed();
        byte[] copy = new CabTestBuilder().AddFolder(1, Block.Raw([0x43, 0x4b, .. stored.ToArray()], 32768).Checksum(0),
                Block.Raw([0x43, 0x4b, .. match.ToArray()], 258))
            .AddFile("history.txt", 0, 0, 32768).AddFile("copy.txt", 0, 32768, 258).Build();
        Assert.NotEqual(0u, CabTestParser.Parse(copy).Folders[0].Blocks[1].Checksum);
        using (var cabinet = new CabProviderFixture(copy)) Assert.Equal(history[..258], cabinet.Read(cabinet.Root, "copy.txt"));
        (report, job) = await Both(copy);
        Assert.Equal((2, 0, 2, 0, 0), Counts(report));
        Assert.Equal(new[] { Warning(T.WithoutChecksum("x.cab", 2)) }, report.Shown());
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // LZX: the file that ends before the block without a checksum is checked, every later file is decoded only.
        byte[] lzx = new CabTestBuilder().AddFolder(0x0f03, Block.LzxRaw(CabFixtureInputs.Lines(32768)),
                Block.LzxRaw(CabFixtureInputs.Lines(32768, 2), firstFrame: false).Checksum(0), Block.LzxRaw([42, 20, 18], firstFrame: false))
            .AddFile("before", 0, 0, 32768).AddFile("during", 0, 32768, 32768).AddFile("after", 0, 65536, 3)
            .AddFile("empty", 0, 65539, 0).Build();
        (report, job) = await Both(lzx);
        Assert.Equal((4, 2, 2, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 4)), Warning(T.WithoutChecksum("x.cab", 2)) }, report.Shown());
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // A zero-length member at the exact known end is checked and admitted by the strict catalog ...
        byte[] atEnd = CabFixtures.B0().AddFile("z.txt", 0, 40005, 0).Build();
        (report, job) = await Both(atEnd);
        Assert.Equal((3, 3, 0, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 3, 3)) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(3, StrictCabCatalog.Read(new MemoryStream(atEnd, writable: false), Sha256(atEnd), Ct).Files.Count);
        // ... and browsing returns its empty stream without data I/O.
        var files = new CabMemoryFiles(atEnd);
        using (var reader = CabReader.Open("x.cab", files, Ct))
        {
            var empty = reader.List(_ => { }, Ct).Single(member => member.Path == "z.txt");
            files.Reads.Clear();
            using var content = reader.Open(empty.Index, Ct);
            Assert.Equal(-1, content.ReadByte());
            Assert.Empty(files.Reads);
        }
        // One byte farther it is out of range in Test, and the strict catalog refuses the cabinet; the note for changes
        // names the first rule the strict rules find.
        byte[] beyond = CabFixtures.B0().AddFile("z.txt", 0, 40006, 0).Build();
        (report, job) = await Both(beyond);
        Assert.Equal((3, 2, 0, 1, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 3)), Damaged("z.txt", T.Range) }, report.Shown().Take(2));
        Assert.StartsWith(T.Note(""), Assert.Single(report.Lines.Skip(2), line => line.Severity == IssueSeverity.Info).Text,
            StringComparison.Ordinal);
        Assert.Equal(3, report.Lines.Count);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Throws<ArchiveWriteException>(() => StrictCabCatalog.Read(new MemoryStream(beyond, writable: false), Sha256(beyond), Ct));
    }

    [Fact]
    public async Task Damaged_files_are_named_and_their_root_fails()
    {
        string block2 = T.DataError(2, 1);
        // B:bad-csum-2: both files have bytes in the damaged block.
        var (report, job) = await Both(CabFixtures.BadChecksum2());
        Assert.Equal((2, 0, 0, 2, 0), Counts(report));
        // Damage found by decoding is a refusal of the strict rules too: the note for changes is the fixed sentence.
        Assert.Equal(new[] { Damaged("a.txt", block2), Damaged("b.txt", block2), Info(T.Note(T.DamageNote)) }, report.Shown());
        // Each issue names the cabinet by its path and the file as its member.
        string path = job.Request.Sources[0].FileSystemPath!;
        Assert.Equal(new[] { (path, (string?)"a.txt"), (path, "b.txt"), (path, null) }, job.Issues.Select(issue => (issue.Path, issue.ArchiveMemberPath)));
        Assert.Equal(T.Summary(0, 0, 2, 0), job.Summary);
        Assert.Equal(JobState.Failed, job.State);

        // Stored with four files, MSZIP and LZX: the file that ends before block 2 is checked, every later file fails,
        // four.txt included, which lies in block 3 alone.
        (report, job) = await Both(CabFixtures.StoredFourBad2());
        Assert.Equal((4, 1, 0, 3, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 1, 4)), Damaged("two.txt", block2), Damaged("three.txt", block2),
            Damaged("four.txt", block2), Info(T.Note(T.DamageNote)) }, report.Shown());
        Assert.Equal(T.Summary(1, 0, 3, 0), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        foreach (ushort method in new ushort[] { 1, 0x0f03 })
        {
            (report, job) = await Both(CabFixtures.DamagedBlocks(method));
            Assert.Equal((3, 1, 0, 2, 0), Counts(report));
            Assert.Equal(new[] { Info(T.Passed("x.cab", 1, 3)), Damaged("f1", block2), Damaged("f2", block2), Info(T.Note(T.DamageNote)) },
                report.Shown());
            Assert.Equal(JobState.CompletedWithIssues, job.State);
        }

        // Bad range, index and marker: CAB-E-RANGE for b.txt.
        foreach (var (folder, note) in new (ushort, string)[] { (0, T.DamageNote), (1, T.DamageNote), (0xfffe, CabUiText.Text("CAB-RO-01")) })
        {
            (report, job) = await Both(CabFixtures.BadRange(folder));
            Assert.Equal((2, 1, 0, 1, 0), Counts(report));
            Assert.Equal(new[] { Info(T.Passed("x.cab", 1, 2)), Damaged("b.txt", T.Range), Info(T.Note(note)) }, report.Shown());
            Assert.Equal(T.Summary(1, 0, 1, 0), job.Summary);
            Assert.Equal(JobState.CompletedWithIssues, job.State);
        }

        // An impossible block size: CAB-E-BLOCK.
        (report, job) = await Both(CabFixtures.Block40000());
        Assert.Equal((1, 0, 0, 1, 0), Counts(report));
        Assert.Equal(new[] { Damaged("data", T.BlockError(1, 1)), Info(T.Note(T.DamageNote)) }, report.Shown());
        Assert.Equal(JobState.Failed, job.State);
    }

    [Fact]
    public async Task A_CAB_folder_whose_run_cannot_fit_is_reported_file_by_file()
    {
        var (report, job) = await Both(CabFixtures.RunShared());
        Assert.Equal((4097, 1, 0, 4096, 0), Counts(report));
        ShownTestLine[] expected = [Info(T.Passed("x.cab", 1, 4097)), .. Enumerable.Range(0, 200).Select(i => Damaged($"bad{i:D4}.bin", T.Run)),
            Info(T.Note(CabUiText.Text("CAB-RO-07"))), Info(T.Omitted(3896))];
        Assert.Equal(expected, report.Shown());
        Assert.Equal(T.Summary(1, 0, 4096, 0), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task Undecodable_data_in_a_cabinet_with_reserves_adds_the_hint_to_its_line()
    {
        // B:reserve-garbage, and its variant with a wrong checksum.
        foreach (var (wrongChecksum, error) in new[] { (false, T.MszipData), (true, T.DataError(1, 1)) })
        {
            var (report, job) = await Both(CabFixtures.ReserveGarbage(wrongChecksum));
            string detail = error + " " + T.Reserve;
            Assert.Equal((2, 0, 0, 2, 0), Counts(report));
            Assert.Equal(new[] { Damaged("a.txt", detail), Damaged("b.txt", detail), Info(T.Note(T.DamageNote)) }, report.Shown());
            Assert.All(report.Lines.SkipLast(1), line => Assert.EndsWith(" " + T.Reserve, line.Text, StringComparison.Ordinal));
            Assert.Equal(JobState.Failed, job.State);
        }
    }

    [Fact]
    public async Task A_damaged_file_list_is_reported_and_the_listed_files_are_tested()
    {
        var (report, job) = await Both(CabFixtures.TableCut());
        Assert.Equal((2, 2, 0, 0, 0), Counts(report));
        Assert.True(report.ArchiveError);
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Error(T.TableDamage("x.cab", T.Prose("an entry lies outside the file"))),
            Info(T.Note(T.DamageNote)) }, report.Shown());
        Assert.Equal(T.Summary(2, 0, 0, 0, archives: 1), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task A_file_that_does_not_open_as_a_cabinet_gives_its_reading_error()
    {
        const string Mszip = "FileCat.Cab.Mszip.cab";
        (byte[] Bytes, string Error)[] cases =
        [
            (new byte[64], T.NotCabinet("it does not start with the cabinet signature")),
            (CabFixtures.InstallShield(), T.InstallShield),
            (CabFixtures.B0().Field("versionMinor", 2).Build(), T.Version(1, 2)),
        ];
        foreach (var (bytes, error) in cases)
        {
            using var cabinet = new CabProviderFixture(bytes);
            string sound = cabinet.FileAt(Mszip);
            File.WriteAllBytes(sound, Committed(Mszip));
            Assert.Equal(error, Assert.Throws<InvalidDataException>(() => cabinet.Archives.Test(cabinet.Path, null, Ct)).Message);

            var job = await CabTestJobs.Run(cabinet, cabinet.Path, sound);
            // One archive error and no member for x.cab; its issue names it, and its root fails.
            var failure = job.Issues[0];
            Assert.Equal(Error(T.Failed("x.cab", error)), CabTestJobs.Line(failure));
            Assert.Equal(cabinet.Path, failure.Path);
            Assert.Equal(1, job.IssueTotals.Error);
            Assert.Equal(new[] { 0 }, job.FailedRootIndices);
            // M:Mszip is still tested: its files pass and its root completes.
            Assert.Equal(new[] { Info(T.Passed(Mszip, 9, 9)) }, job.Issues.Skip(1).Select(CabTestJobs.Line));
            Assert.Equal(new[] { 1 }, job.CompletedRootIndices);
            Assert.Equal((9L, 9L, 0L, 0L), (job.ItemsTotal, job.ItemsDone, job.ItemsFailed, job.ItemsSkipped));
            Assert.Equal(T.Summary(9, 0, 0, 0, archives: 1), job.Summary);
            Assert.Equal(JobState.CompletedWithIssues, job.State);

            var alone = await CabTestJobs.Run(cabinet, cabinet.Path);
            Assert.Equal(Error(T.Failed("x.cab", error)), CabTestJobs.Line(Assert.Single(alone.Issues)));
            Assert.Equal(0, alone.ItemsTotal);
            Assert.Equal(T.Summary(0, 0, 0, 0, archives: 1), alone.Summary);
            Assert.Equal(JobState.Failed, alone.State);
        }
        // The open error of the source itself passes CabTester.Run unchanged; the executor reports it in the same way
        // (ProviderArchiveTestExecutorTests).
        foreach (Exception error in new Exception[] { new IOException("Owned open failure."), new UnauthorizedAccessException("Owned denial.") })
            Assert.Same(error, Assert.Throws(error.GetType(), () => CabTester.Run("x.cab", new FailingFiles(error), null, Ct, canWrite: true)));
    }

    [Fact]
    public async Task Unsupported_compression_is_reported_as_not_checked()
    {
        // B:method-4 and B:lzx-w22: the {method} form of CAB-D-09 (UI_TEXT.md §4).
        foreach (var (type, method, refusal) in new (uint, string, string)[] { (4, "unknown method 4", "CAB-RO-09"),
                     (0x1603, "LZX, window exponent 22", "CAB-RO-08") })
        {
            var (report, job) = await Both(CabFixtures.B0().Field("typeCompress[0]", type).Build());
            Assert.Equal((2, 0, 0, 0, 2), Counts(report));
            Assert.Equal(new[] { Unsupported("a.txt", method), Unsupported("b.txt", method), Info(T.Note(CabUiText.Text(refusal))) },
                report.Shown());
            Assert.Equal(2, job.ItemsSkipped);
            Assert.Equal(T.Summary(0, 0, 0, 2), job.Summary);
            Assert.Equal(JobState.CompletedWithIssues, job.State);
        }
        // B:quantum-q while FileCat has no Quantum decoder: q.bin is not checked, s.txt is.
        var (quantum, quantumJob) = await Both(CabFixtures.QuantumUnavailable());
        Assert.Equal((2, 1, 0, 0, 1), Counts(quantum));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 1, 2)), Unsupported("q.bin", "Quantum, level 7, memory 1 KiB"),
            Info(T.Note(CabUiText.Text("CAB-RO-18"))) }, quantum.Shown());
        Assert.Equal(T.Summary(1, 0, 0, 1), quantumJob.Summary);
        Assert.Equal(JobState.CompletedWithIssues, quantumJob.State);
    }

    [Fact]
    public async Task An_unsupported_CAB_folder_is_walked_for_damage_and_file_ranges()
    {
        // Three stored blocks under unknown method 4, whose second block no longer matches its checksum. The walk checks
        // the records without decoding them (D-R13): one.txt lies in block 1 and is not checked (CAB-T-05); the empty
        // zero.txt lies inside the walked part and is checked; two.txt has bytes in block 2 and three.txt lies after it
        // in the same CAB folder, so both are damaged.
        byte[] data = CabFixtureInputs.Lines(90000);
        byte[] damaged = new CabTestBuilder().AddFolder(4, Block.Stored(data[..32768]), Block.Stored(data[32768..65536]),
                Block.Stored(data[65536..]))
            .AddFile("one.txt", 0, 0, 20000).AddFile("zero.txt", 0, 10, 0).AddFile("two.txt", 0, 40000, 10000)
            .AddFile("three.txt", 0, 70000, 20000).Build();
        var second = CabTestParser.Parse(damaged).Folders[0].Blocks[1];
        Assert.NotEqual(0u, second.Checksum);
        damaged[second.Start + 8 + second.Reserve.Length] ^= 1;
        var (report, job) = await Both(damaged);
        Assert.Equal((4, 1, 0, 2, 1), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 1, 4)), Damaged("two.txt", T.DataError(2, 1)), Damaged("three.txt", T.DataError(2, 1)),
            Unsupported("one.txt", "unknown method 4"), Info(T.Note(CabUiText.Text("CAB-RO-09"))) }, report.Shown());
        Assert.Equal(T.Summary(1, 0, 2, 1), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // The extent of B0 under method 4 is the sum of its blocks' sizes, 40,005: an empty file one byte beyond it and a
        // file that runs past it are out of range (CAB-E-RANGE); a.txt and b.txt stay not checked.
        (report, job) = await Both(CabFixtures.B0().AddFile("past.txt", 0, 40006, 0).AddFile("over.txt", 0, 40000, 10)
            .Field("typeCompress[0]", 4).Build());
        Assert.Equal((4, 0, 0, 2, 2), Counts(report));
        Assert.Equal(new[] { Damaged("past.txt", T.Range), Damaged("over.txt", T.Range), Unsupported("a.txt", "unknown method 4"),
            Unsupported("b.txt", "unknown method 4"), Info(T.Note(CabUiText.Text("CAB-RO-09"))) }, report.Shown());
        Assert.Equal(T.Summary(0, 0, 2, 2), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // A record of an impossible size is damage in an unsupported CAB folder too (CAB-E-BLOCK), and walking decodes
        // nothing, so Test reports no progress for it.
        byte[] impossible = new CabTestBuilder().AddFolder(4, Block.Raw(CabFixtureInputs.Lines(100), 40000)).AddFile("data", 0, 0, 100).Build();
        (report, job) = await Both(impossible);
        Assert.Equal((1, 0, 0, 1, 0), Counts(report));
        Assert.Equal(new[] { Damaged("data", T.BlockError(1, 1)), Info(T.Note(CabUiText.Text("CAB-RO-09"))) }, report.Shown());
        Assert.Equal(JobState.Failed, job.State);
        var progress = new RecordingProgress();
        using (var cabinet = new CabProviderFixture(CabFixtures.B0().Field("typeCompress[0]", 4).Build()))
            Assert.Equal((2, 0, 0, 0, 2), Counts(cabinet.Archives.Test(cabinet.Path, progress, Ct)));
        Assert.Empty(progress.Values);
    }

    [Fact]
    public async Task Oversized_blocks_are_noted()
    {
        byte[] lzx = CabFixtures.Oversized(0x0f03), mszip = CabFixtures.Oversized(1);
        foreach (byte[] bytes in new[] { lzx, mszip })
        {
            var (report, job) = await Both(bytes);
            Assert.Equal((1, 1, 0, 0, 0), Counts(report));
            Assert.Equal(new[] { Info(T.Passed("x.cab", 1, 1)), Info(T.Oversize("x.cab", 1)), Info(T.Note(CabUiText.Text("CAB-RO-15"))) },
                report.Shown());
            Assert.Equal(JobState.Completed, job.State);
        }
        // The CAB folders of both fixtures in one cabinet: two such blocks.
        var lzxBlock = CabTestParser.Parse(lzx).Folders[0].Blocks[0];
        var mszipBlock = CabTestParser.Parse(mszip).Folders[0].Blocks[0];
        byte[] both = new CabTestBuilder().AddFolder(0x0f03, Block.Raw(lzxBlock.Payload, lzxBlock.Plain))
            .AddFolder(1, Block.Raw(mszipBlock.Payload, mszipBlock.Plain))
            .AddFile("lzx.bin", 0, 0, lzxBlock.Plain).AddFile("mszip.bin", 1, 0, mszipBlock.Plain).Build();
        var (two, twoJob) = await Both(both);
        Assert.Equal((2, 2, 0, 0, 0), Counts(two));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Info(T.Oversize("x.cab", 2)), Info(T.Note(CabUiText.Text("CAB-RO-15"))) },
            two.Shown());
        Assert.Equal(JobState.Completed, twoJob.State);
    }

    [Fact]
    public async Task Unsafe_and_duplicate_names_are_tested_for_content()
    {
        // B:unsafe-names: the eight unsafe names and the safe one, every entry counted and checked.
        var (report, job) = await Both(CabFixtures.UnsafeNames());
        Assert.Equal((9, 9, 0, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 9, 9)), Info(T.Note(CabUiText.Text("CAB-RO-12"))) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);
        // M:Names: both entries named dup.txt.
        const string Names = "FileCat.Cab.Names.cab";
        Assert.Equal(2, CabTestParser.Parse(Committed(Names)).Entries.Count(entry => entry.TextName == "dup.txt"));
        (report, job) = await Both(Committed(Names), Names);
        Assert.Equal((14, 14, 0, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed(Names, 14, 14)) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public async Task A_signed_cabinet_is_tested_and_adds_CAB_T_13()
    {
        var (report, job) = await Both(CabFixtures.Signed());
        Assert.Equal((2, 2, 0, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Info(T.Signed("x.cab")) }, report.Shown());
        Assert.Equal(T.Summary(2, 0, 0, 0), job.Summary);
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public async Task A_set_is_tested_through_its_first_reachable_cabinet()
    {
        using var set = SetFixture("Lzx");
        var (report, job) = await Both(set, set.Path);
        Assert.Equal((10, 10, 0, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("FileCat.CabSet.Lzx.1.cab", 10, 10)) }, report.Shown());
        Assert.Equal(T.Summary(10, 0, 0, 0), job.Summary);
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public async Task A_later_cabinet_tested_with_its_first_cabinet_is_covered()
    {
        using var set = SetFixture("Lzx");
        string first = set.Path, third = set.FileAt("FileCat.CabSet.Lzx.3.cab");
        for (int index = 2; index <= 4; index++)
        {
            var report = set.Archives.Test(set.FileAt($"FileCat.CabSet.Lzx.{index}.cab"), null, Ct);
            Assert.Equal((0, 0, 0, 0, 0), Counts(report));
            Assert.Empty(report.Lines);
            Assert.Equal(first, report.CoveredBy);
        }
        foreach (bool laterFirst in new[] { false, true })
        {
            var job = await CabTestJobs.Run(set, laterFirst ? new[] { third, first } : new[] { first, third });
            Assert.Equal(new[] { Info(T.Passed("FileCat.CabSet.Lzx.1.cab", 10, 10)),
                Info(T.CoveredHere("FileCat.CabSet.Lzx.3.cab", "FileCat.CabSet.Lzx.1.cab")) }, job.Issues.Select(CabTestJobs.Line));
            Assert.Equal(new[] { first, third }, job.Issues.Select(issue => issue.Path));
            Assert.Equal(new[] { 0, 1 }, job.CompletedRootIndices);
            Assert.Empty(job.FailedRootIndices);
            // The later cabinet adds no item.
            Assert.Equal((10L, 10L, 0L, 0L), (job.ItemsTotal, job.ItemsDone, job.ItemsFailed, job.ItemsSkipped));
            Assert.Equal(T.Summary(10, 0, 0, 0), job.Summary);
            Assert.Equal(JobState.Completed, job.State);
        }
    }

    [Fact]
    public async Task A_later_cabinet_tested_alone_warns_that_nothing_was_tested()
    {
        using var set = SetFixture("Lzx");
        string third = set.FileAt("FileCat.CabSet.Lzx.3.cab");
        var job = await CabTestJobs.Run(set, third);
        Assert.Equal(new[] { Warning(T.CoveredElsewhere("FileCat.CabSet.Lzx.3.cab", "FileCat.CabSet.Lzx.1.cab")) },
            job.Issues.Select(CabTestJobs.Line));
        Assert.Equal(third, Assert.Single(job.Issues).Path);
        Assert.Equal((0L, 0L, 1L), (job.ItemsDone, job.ItemsFailed, job.ItemsSkipped));
        Assert.Equal(new[] { 0 }, job.FailedRootIndices);
        Assert.Empty(job.CompletedRootIndices);
        Assert.Equal(CabUiText.Text("CAB-T-21"), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task An_incomplete_set_gives_one_line_with_the_set_s_reason()
    {
        // M:SetMszip without its third cabinet: f00 to f06 are complete in the cabinets found; f07 continues into the
        // missing cabinet; f08 and f09 lie in the fourth cabinet, which the walk does not reach.
        const string First = "FileCat.CabSet.Mszip.1.cab";
        using var set = SetFixture("Mszip", without: 3);
        var (report, job) = await Both(set, set.Path);
        Assert.Equal((8, 7, 0, 0, 1), Counts(report));
        Assert.True(report.ArchiveError);
        Assert.Equal(new[] { Info(T.Passed(First, 7, 8)), Error(T.Incomplete(First, T.NotFound("FileCat.CabSet.Mszip.3.cab"), 1)) },
            report.Shown());
        Assert.Equal(1, job.ItemsSkipped);
        Assert.Equal(T.Summary(7, 0, 0, 1, archives: 1), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task A_CAB_folder_broken_at_a_boundary_of_a_complete_set_fails_its_files()
    {
        // B:set-other-entry (the row for cbFile) and B:set-other-method.
        foreach (string variant in new[] { "other-entry-size", "other-method" })
        {
            byte[][] parts = CabFixtures.SetTwoVariant("broken", variant);
            using var set = new CabProviderFixture(parts[0], "broken.1.cab");
            File.WriteAllBytes(set.FileAt("broken.2.cab"), parts[1]);
            var (report, job) = await Both(set, set.Path);
            Assert.Equal((3, 0, 0, 3, 0), Counts(report));
            Assert.Equal(new[] { Damaged("x.txt", T.SetError), Damaged("y.txt", T.SetError), Damaged("z.txt", T.SetError) }, report.Shown());
            Assert.Equal(T.Summary(0, 0, 3, 0), job.Summary);
            Assert.Equal(JobState.Failed, job.State);
        }
    }

    [Fact]
    public async Task Damage_in_blocks_that_hold_no_file_gets_one_line_for_its_CAB_folder()
    {
        // B:cache-short, changed: one payload byte of block 3 inverted, its checksum kept.
        var (report, job) = await Both(CabFixtures.CacheShort(badLastBlock: true));
        Assert.Equal((2, 2, 0, 0, 0), Counts(report));
        Assert.True(report.ArchiveError);
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Error(T.FolderDamage("x.cab", 1, T.DataError(3, 1))),
            Info(T.Note(CabUiText.Text("CAB-RO-16"))) }, report.Shown());
        Assert.Equal(T.Summary(2, 0, 0, 0, archives: 1), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        // The sound fixture gives no such line.
        (report, job) = await Both(CabFixtures.CacheShort(badLastBlock: false));
        Assert.Equal((2, 2, 0, 0, 0), Counts(report));
        Assert.False(report.ArchiveError);
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Info(T.Note(CabUiText.Text("CAB-RO-16"))) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public async Task A_cabinet_without_files_says_so()
    {
        byte[] empty = new CabTestBuilder().Build();
        Assert.Equal(36, empty.Length);
        var (report, job) = await Both(empty);
        Assert.Equal((0, 0, 0, 0, 0), Counts(report));
        Assert.Equal(new[] { Info(T.Empty("x.cab")) }, report.Shown());
        Assert.Equal(CabUiText.Text("CAB-T-21"), job.Summary);
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public async Task More_than_200_lines_end_in_a_count()
    {
        foreach (bool signed in new[] { false, true })
        {
            var (report, job) = await Both(signed ? Damaged250Signed() : CabFixtures.Damaged250());
            Assert.Equal((250, 0, 0, 250, 0), Counts(report));
            var expected = Enumerable.Range(0, 200).Select(i => Damaged($"f{i:D3}.bin", T.DataError(1, i + 1))).ToList();
            // On the signed variant CAB-T-13 is still there, before CAB-T-09.
            if (signed) expected.Add(Info(T.Signed("x.cab")));
            expected.Add(Info(T.Note(T.DamageNote)));
            expected.Add(Info(T.Omitted(50)));
            Assert.Equal(expected, report.Shown());
            Assert.Equal(T.Summary(0, 0, 250, 0), job.Summary);
            Assert.Equal(JobState.Failed, job.State);
        }
    }

    [Fact]
    public async Task Unowned_folder_damage_is_bounded_and_still_fails_its_archive()
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < 250; i++) builder.AddFolder(0, Block.Stored([0x51, (byte)i, 0xab]));
        byte[] bytes = InvertFirstPayloadBytes(builder.Build());
        var (report, job) = await Both(bytes);
        Assert.Equal((0, 0, 0, 0, 0), Counts(report));
        Assert.True(report.ArchiveError);
        ShownTestLine[] expected = [.. Enumerable.Range(1, 200).Select(n => Error(T.FolderDamage("x.cab", n, T.DataError(1, n)))),
            Info(T.Note(CabUiText.Text("CAB-RO-16"))), Info(T.Omitted(50))];
        Assert.Equal(expected, report.Shown());
        Assert.DoesNotContain(report.Lines, line => line.Text == T.Empty("x.cab"));
        Assert.Equal(T.Summary(0, 0, 0, 0, archives: 1), job.Summary);
        Assert.Equal(JobState.Failed, job.State);
    }

    [Fact]
    public async Task Member_and_unowned_folder_details_use_one_budget()
    {
        // 197 nonempty members in a stored block with a wrong checksum, two in a CAB folder of an unsupported method,
        // then four damaged stored CAB folders that hold no file.
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored(CabFixtureInputs.Lines(197)).Checksum(1))
            .AddFolder(4, Block.Stored([1, 2]));
        for (int i = 0; i < 4; i++) builder.AddFolder(0, Block.Stored([0x51, (byte)i, 0xab]));
        for (uint i = 0; i < 197; i++) builder.AddFile($"m{i:D3}.bin", 0, i, 1);
        builder.AddFile("u0.bin", 1, 0, 1).AddFile("u1.bin", 1, 1, 1);
        byte[] bytes = builder.Build();
        var parsed = CabTestParser.Parse(bytes);
        for (int folder = 2; folder < 6; folder++)
        {
            Assert.NotEqual(0u, parsed.Folders[folder].Blocks[0].Checksum);
            bytes[parsed.Folders[folder].Blocks[0].Start + 8] ^= 1;
        }
        var (report, job) = await Both(bytes);
        Assert.Equal((199, 0, 0, 197, 2), Counts(report));
        Assert.True(report.ArchiveError);
        // The 197 member details, the CAB-T-15 of the first unowned CAB folder only, the two CAB-T-05, and one CAB-T-09.
        ShownTestLine[] expected = [.. Enumerable.Range(0, 197).Select(i => Damaged($"m{i:D3}.bin", T.DataError(1, 1))),
            Error(T.FolderDamage("x.cab", 3, T.DataError(1, 3))), Unsupported("u0.bin", "unknown method 4"),
            Unsupported("u1.bin", "unknown method 4"), Info(T.Note(CabUiText.Text("CAB-RO-09"))), Info(T.Omitted(3))];
        Assert.Equal(expected, report.Shown());
        Assert.Equal(T.Summary(0, 0, 197, 2, archives: 1), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task The_lines_come_in_the_order_of_UI_TEXT()
    {
        // A cabinet that earns CAB-T-01, CAB-T-02, CAB-T-03, CAB-T-05, CAB-T-06 and CAB-T-13.
        var oversized = CabTestParser.Parse(CabFixtures.Oversized(0x0f03)).Folders[0].Blocks[0];
        byte[] bytes = new CabTestBuilder()
            .AddFolder(0, Block.Stored([1]))
            .AddFolder(0, Block.Stored([2]).Checksum(0))
            .AddFolder(0, Block.Stored([3]).Checksum(1))
            .AddFolder(4, Block.Stored([4]))
            .AddFolder(0x0f03, Block.Raw(oversized.Payload, oversized.Plain))
            .AddFile("passed.txt", 0, 0, 1).AddFile("decoded.txt", 1, 0, 1).AddFile("damaged.txt", 2, 0, 1)
            .AddFile("unsupported.txt", 3, 0, 1).AddFile("oversized.txt", 4, 0, oversized.Plain)
            .Sign(CabSignedFixture.Build).Build();
        var (report, job) = await Both(bytes);
        Assert.Equal((5, 2, 1, 1, 1), Counts(report));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 5)), Warning(T.WithoutChecksum("x.cab", 1)), Damaged("damaged.txt", T.DataError(1, 3)),
            Unsupported("unsupported.txt", "unknown method 4"), Info(T.Oversize("x.cab", 1)), Info(T.Signed("x.cab")),
            Info(T.Note(CabUiText.Text("CAB-RO-09"))) }, report.Shown());
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task A_cabinet_FileCat_would_not_change_gets_the_note_for_changes()
    {
        // The CAB-RO text without its suffix: R:ro04 and R:ro17m.
        var (report, job) = await Both(CabFixtures.B0().Trailing(CabFixtureInputs.Random(16)).Build());
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Info(T.Note(CabUiText.Text("CAB-RO-04"))) }, report.Shown());
        Assert.DoesNotContain(CabUiText.Text("CAB-RO-NEXT"), report.Lines[^1].Text, StringComparison.Ordinal);
        Assert.Equal(JobState.Completed, job.State);
        (report, job) = await Both(CabFixtures.MszipTrailing());
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Info(T.Note(CabUiText.Text("CAB-RO-17"))) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);
        // Bytes that a block's compression leaves unused are found by decoding, the strict rules' last level: the note
        // names them exactly where the strict catalog refuses the cabinet (the cases of StrictCabCatalogTests). The
        // padding byte of an odd LZX block that ends its CAB folder is used.
        byte[] vectorOne = CabLzxDecoderTests.VectorOne(), vectorTwo = CabLzxDecoderTests.VectorTwo();
        static byte[] Lzx(byte[] payload, int plain) => new CabTestBuilder().AddFolder(0x0f03, Block.Raw(payload, plain))
            .AddFile("abc.txt", 0, 0, (uint)plain).Build();
        var frame = Block.LzxRaw(new byte[32768]);
        byte[] betweenFrames = new CabTestBuilder().AddFolder(0x0f03, frame with { Payload = [.. frame.Payload, 0] },
            Block.LzxRaw([1], firstFrame: false)).AddFile("a.bin", 0, 0, 32768).AddFile("b.bin", 0, 32768, 1).Build();
        (byte[] Bytes, bool Refused)[] decoded =
        [
            (Lzx([.. vectorTwo, 0, 0], 3), true), (Lzx(vectorTwo, 3), false), // R:ro17a and its admitted counterpart
            (Lzx([.. vectorOne, 0], 45), true), (Lzx(vectorOne, 45), false), (Lzx(vectorOne[..65], 45), false),
            (betweenFrames, true), (CabFixtures.LzxOddFrame("early"), true), (CabFixtures.LzxOddFrame("sound"), false),
        ];
        foreach (var (bytes, refused) in decoded)
        {
            bool strictRefuses = false;
            try { _ = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Sha256(bytes), Ct); }
            catch (ArchiveWriteException error) when (error.Reason == ArchiveWriteReason.UnsupportedFeature) { strictRefuses = true; }
            Assert.Equal(refused, strictRefuses);
            using var cabinet = new CabProviderFixture(bytes);
            var notes = cabinet.Archives.Test(cabinet.Path, null, Ct).Shown().Where(line => line.Text.StartsWith(T.Note(""), StringComparison.Ordinal));
            Assert.Equal(refused ? new[] { Info(T.Note(CabUiText.Text("CAB-RO-17"))) } : [], notes);
        }
        // InvalidHeader (R:ro05b) and InvalidArchive (R:ro05m, b.txt in a CAB folder that does not exist): the fixed sentence.
        (report, job) = await Both(CabFixtures.CabinetLength(1));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Info(T.Note(T.DamageNote)) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);
        (report, job) = await Both(CabFixtures.BadRange(1));
        Assert.Equal(Info(T.Note(T.DamageNote)), report.Shown()[^1]);
        // None for a set member, and none for a cabinet without a finding.
        using (var set = SetFixture("Mszip"))
        {
            (report, job) = await Both(set, set.Path);
            Assert.Equal(new[] { Info(T.Passed("FileCat.CabSet.Mszip.1.cab", 10, 10)) }, report.Shown());
        }
        const string Mszip = "FileCat.Cab.Mszip.cab";
        (report, job) = await Both(Committed(Mszip), Mszip);
        Assert.Equal(new[] { Info(T.Passed(Mszip, 9, 9)) }, report.Shown());
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public void Without_a_write_profile_for_Cab_no_note_for_changes_is_given()
    {
        // The reading release: the provider has no WriteProfiles entry for Cab, so CabTester.Run is not allowed to write.
        byte[] ro04 = CabFixtures.B0().Trailing(CabFixtureInputs.Random(16)).Build();
        var reading = CabTester.Run("x.cab", new CabMemoryFiles(ro04), null, Ct, canWrite: false);
        Assert.Equal((2, 2, 0, 0, 0), Counts(reading));
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)) }, reading.Shown());
        // The same cabinet where a write profile exists.
        var writing = CabTester.Run("x.cab", new CabMemoryFiles(ro04), null, Ct, canWrite: true);
        Assert.Equal(new[] { Info(T.Passed("x.cab", 2, 2)), Info(T.Note(CabUiText.Text("CAB-RO-04"))) }, writing.Shown());
    }

    [Fact]
    public async Task Cabinets_get_the_provider_executor_and_ZIPs_keep_theirs()
    {
        // Named Schemes.Archive: a cabinet opened under the name "x.bin" reaches the provider, whose name test refuses it.
        using var cabinet = new CabProviderFixture(CabFixtures.B0().Build(), "x.bin");
        Assert.False(cabinet.Archives.CanTest(cabinet.Path));
        var job = await CabTestJobs.Run(cabinet, cabinet.Path);
        Assert.Equal(new[] { Info(T.Passed("x.bin", 2, 2)) }, job.Issues.Select(CabTestJobs.Line));
        Assert.Equal(JobState.Completed, job.State);
        // No dispatcher probe: a named tester is asked only to Test, never CanTest, and the dispatcher opens no file.
        var probe = new ProbeTester(cabinet.Archives);
        var providers = new ProviderRegistry();
        providers.Register(probe);
        job = await CabTestJobs.Run(cabinet.Files, providers, cabinet.FileAt("journal"), Schemes.Archive, [cabinet.Path]);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(new[] { cabinet.Path }, probe.Tested);
        // Replaced by a ZIP and then removed: still the provider's own diagnosis, never the ZIP executor's.
        string zip = cabinet.FileAt("sample.zip");
        WriteZip(zip);
        File.Copy(zip, cabinet.Path, overwrite: true);
        job = await CabTestJobs.Run(cabinet, cabinet.Path);
        Assert.Equal(Error(T.Failed("x.bin", T.NotCabinet("it does not start with the cabinet signature"))),
            CabTestJobs.Line(Assert.Single(job.Issues)));
        Assert.Equal(JobState.Failed, job.State);
        File.Delete(cabinet.Path);
        job = await CabTestJobs.Run(cabinet, cabinet.Path);
        var removed = Assert.Single(job.Issues);
        Assert.Equal(IssueSeverity.Error, removed.Severity);
        Assert.StartsWith(T.Failed("x.bin", ""), removed.Message, StringComparison.Ordinal);
        Assert.Equal(T.Summary(0, 0, 0, 0, archives: 1), job.Summary);
        Assert.Equal(JobState.Failed, job.State);

        // Without a name: a legacy ZIP request keeps the ZIP executor, and a direct mixed request is refused.
        string sound = cabinet.FileAt("sound.cab");
        File.WriteAllBytes(sound, CabFixtures.B0().Build());
        job = await CabTestJobs.Run(cabinet.Files, cabinet.Providers, cabinet.FileAt("journal"), null, [zip]);
        Assert.Equal("1 member intact", job.Summary);
        Assert.Equal(JobState.Completed, job.State);
        job = await CabTestJobs.Run(cabinet.Files, cabinet.Providers, cabinet.FileAt("journal"), null, [sound, zip]);
        Assert.Equal("These sources cannot be tested as archives in this location.", Assert.Single(job.Issues).Message);
        Assert.Equal(new[] { 0, 1 }, job.FailedRootIndices);
        Assert.Equal(JobState.Failed, job.State);

        // The two homogeneous jobs of a mixed UI selection: their own executors and independent outcomes, also when the
        // first source of the cabinet job fails.
        var jobs = new JobManager(cabinet.Files, cabinet.Providers, cabinet.FileAt("journal"));
        var cabinets = jobs.Submit(CabTestJobs.Request(Schemes.Archive, [cabinet.FileAt("gone.cab"), sound]));
        var zips = jobs.Submit(CabTestJobs.Request(null, [zip]));
        await CabTestJobs.Finish(cabinets);
        await CabTestJobs.Finish(zips);
        Assert.Equal(new[] { 0 }, cabinets.FailedRootIndices);
        Assert.Equal(new[] { 1 }, cabinets.CompletedRootIndices);
        Assert.Equal(T.Summary(2, 0, 0, 0, archives: 1), cabinets.Summary);
        Assert.Equal(JobState.CompletedWithIssues, cabinets.State);
        Assert.Equal("1 member intact", zips.Summary);
        Assert.Equal(JobState.Completed, zips.State);
    }

    [Fact]
    public async Task Progress_reports_the_bytes_decoded_and_cancellation_ends_the_job_as_canceled()
    {
        const string Lzx21 = "FileCat.Cab.Lzx21.cab";
        byte[] bytes = Committed(Lzx21);
        long size = CabTestParser.Parse(bytes).Folders.Sum(folder => folder.Blocks.Sum(block => (long)block.Plain));
        using var cabinet = new CabProviderFixture(bytes, Lzx21);
        var progress = new RecordingProgress();
        var report = cabinet.Archives.Test(cabinet.Path, progress, Ct);
        Assert.Equal((10, 10, 0, 0, 0), Counts(report));
        Assert.Equal(size, progress.Values[^1]);
        Assert.Equal(progress.Values.Order(), progress.Values);
        var job = await CabTestJobs.Run(cabinet, cabinet.Path);
        Assert.Equal(size, job.BytesDone);
        Assert.Equal(JobState.Completed, job.State);

        // A cancellation between blocks: the job stops with no report line and ends as canceled.
        var canceling = new CancelingTester(cabinet.Archives);
        var providers = new ProviderRegistry();
        providers.Register(canceling);
        job = await CabTestJobs.Run(cabinet.Files, providers, cabinet.FileAt("journal"), canceling.Scheme, [cabinet.Path],
            started => canceling.Job = started);
        Assert.Equal(new[] { 32768L }, canceling.Reported);
        Assert.Empty(job.Issues);
        Assert.Equal(0, job.IssueTotals.Total);
        Assert.Equal(JobState.Canceled, job.State);
    }

    private static async Task<(ArchiveTestReport Report, Job Job)> Both(byte[] bytes, string name = "x.cab")
    {
        using var cabinet = new CabProviderFixture(bytes, name);
        return await Both(cabinet, cabinet.Path);
    }

    /// <summary>The report of a source, then the job of that one source, which must state the report.</summary>
    private static async Task<(ArchiveTestReport Report, Job Job)> Both(CabProviderFixture cabinet, string path)
    {
        var report = cabinet.Archives.Test(path, null, Ct);
        var job = await CabTestJobs.Run(cabinet, path);
        CabTestJobs.States(job, report, path);
        return (report, job);
    }

    /// <summary>A committed set (§3.1) in one folder under its own names, the first cabinet being the fixture's path.</summary>
    private static CabProviderFixture SetFixture(string method, int without = 0)
    {
        string Name(int index) => $"FileCat.CabSet.{method}.{index}.cab";
        var fixture = new CabProviderFixture(Committed(Name(1)), Name(1));
        for (int index = 2; File.Exists(CabFixtures.Committed(Name(index))); index++)
            if (index != without) File.WriteAllBytes(fixture.FileAt(Name(index)), Committed(Name(index)));
        return fixture;
    }

    private static byte[] Damaged250Signed()
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < 250; i++)
            builder.AddFolder(0, Block.Stored([(byte)i])).AddFile($"f{i:D3}.bin", (ushort)i, 0, 1);
        return InvertFirstPayloadBytes(builder.Sign(CabSignedFixture.Build).Build());
    }

    /// <summary>Inverts the first payload byte of every CAB folder's first block, whose nonzero checksum stays.</summary>
    private static byte[] InvertFirstPayloadBytes(byte[] bytes)
    {
        foreach (var folder in CabTestParser.Parse(bytes).Folders)
        {
            Assert.NotEqual(0u, folder.Blocks[0].Checksum);
            bytes[folder.Blocks[0].Start + 8 + folder.Blocks[0].Reserve.Length] ^= 1;
        }
        return bytes;
    }

    private static byte[] Committed(string name) => File.ReadAllBytes(CabFixtures.Committed(name));
    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static void WriteZip(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var stream = zip.CreateEntry("text.txt").Open();
        stream.Write("sample text"u8);
    }

    private static ShownTestLine Info(string text) => new(IssueSeverity.Info, null, text);
    private static ShownTestLine Warning(string text) => new(IssueSeverity.Warning, null, text);
    private static ShownTestLine Error(string text) => new(IssueSeverity.Error, null, text);
    private static ShownTestLine Damaged(string member, string detail) => new(IssueSeverity.Error, member, T.Failed(member, detail));
    private static ShownTestLine Unsupported(string member, string method) => new(IssueSeverity.Warning, member, T.Unsupported(member, method));

    /// <summary>An in-memory file access whose open of the source fails.</summary>
    private sealed class FailingFiles(Exception error) : ICabFileAccess
    {
        public Stream OpenRead(string path, bool followFinalLink) => throw error;
        public IReadOnlyList<string> ListNames(string directory) => throw new NotSupportedException();
        public CabLeafState ObserveLeaf(string leaf) => throw new NotSupportedException();
    }

    /// <summary>The archive provider's tester under its own scheme; asking it whether it can test a name fails the job.</summary>
    private sealed class ProbeTester(ArchiveProvider inner) : ResourceProvider, IArchiveTester
    {
        internal List<string> Tested { get; } = [];
        public override string Scheme => Schemes.Archive;
        public override string GetDisplayPath(Location location) => location.Path;
        public override Location? GetParent(Location location) => null;
        public override Location? GetChildLocation(Location parent, in EntryData entry) => null;
        public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.None;
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) => Task.CompletedTask;
        public bool CanTest(string path) => throw new InvalidOperationException("A named tester is not probed.");
        public ArchiveTestReport Test(string path, IProgress<long>? progress, CancellationToken ct)
        {
            Tested.Add(path);
            return inner.Test(path, progress, ct);
        }
    }

    /// <summary>The archive provider's tester, which cancels its job once the first block was decoded.</summary>
    private sealed class CancelingTester(ArchiveProvider inner) : ResourceProvider, IArchiveTester
    {
        internal Job? Job { get; set; }
        internal List<long> Reported { get; } = [];
        public override string Scheme => "cancel-between-blocks";
        public override string GetDisplayPath(Location location) => location.Path;
        public override Location? GetParent(Location location) => null;
        public override Location? GetChildLocation(Location parent, in EntryData entry) => null;
        public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.None;
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) => Task.CompletedTask;
        public bool CanTest(string path) => throw new InvalidOperationException("A named tester is not probed.");
        public ArchiveTestReport Test(string path, IProgress<long>? progress, CancellationToken ct) =>
            inner.Test(path, new Forward(this, progress!), ct);

        private sealed class Forward(CancelingTester owner, IProgress<long> job) : IProgress<long>
        {
            public void Report(long value)
            {
                owner.Reported.Add(value);
                owner.Job!.Cancel();
                job.Report(value);
            }
        }
    }
}
