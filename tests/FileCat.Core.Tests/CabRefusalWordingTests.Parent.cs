using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Archives.Cab;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Tests;
using static FileCat.Tests.ProcessAuthorityScopes;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;
using Lane = FileCat.Core.Tests.CabJobLane;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.4, parent half (WP-W7): how a refused cabinet assessment is worded, where the wording is attached and what
/// is logged. Every expected text is taken from UI_TEXT.md through <see cref="CabUiText"/>; the fixtures are the
/// <c>R:</c> fixtures of §3.2 (<see cref="CabRefusalFixtures"/>).
/// </summary>
public sealed partial class CabRefusalWordingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ArchiveWriteProfile Preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);

    /// <summary>The text of <paramref name="id"/> followed by CAB-RO-NEXT, as a refused cabinet is worded (UI_TEXT.md §2.1).</summary>
    private static string Worded(string id) => CabUiText.Text(id) + " " + CabUiText.Text("CAB-RO-NEXT");

    /// <summary>The existing <c>ArchiveWriteMessages.ForUser</c> text of an <c>UnsupportedFeature</c> refusal of a cabinet.</summary>
    private static string UnsupportedCabinet =>
        $"This {CabUiText.Text("CAB-D-23")} contains metadata FileCat cannot preserve when saving. It is read-only here. " +
        "You can still extract supported files with F5.";

    [Fact]
    public void ExplainRefusal_words_each_fixture_with_its_text()
    {
        foreach (var row in CabRefusalFixtures.All())
        {
            CabFinding? finding = Classified(row);
            var explanation = CabRules.ExplainRefusal(() => new MemoryStream(row.Bytes, false), row.Wire, Ct);
            // The place is the classifier's finding for a row of level H or B; a file the parser refuses and a row of level
            // D have none.
            Assert.Equal((row.Rule, finding?.Folder ?? -1, finding?.File ?? -1, Worded(row.Id)), Shown(explanation));
        }
        foreach (string name in CabRefusalFixtures.SetMszip)
        {
            // A cabinet of a set: its bytes alone decide, so the presence of its neighbours cannot matter here.
            byte[] bytes = File.ReadAllBytes(CabFixtures.Committed(name));
            Assert.Equal(new CabFinding(CabRefusal.SetMember, -1, -1),
                CabRules.ClassifyHeader(CabTestSource.Header(bytes, Ct), bytes.Length));
            Assert.Equal((CabRefusal.SetMember, -1, -1, Worded("CAB-RO-01")),
                Shown(CabRules.ExplainRefusal(() => new MemoryStream(bytes, false), ArchiveWriteReason.UnsupportedFeature, Ct)));
        }
    }

    [Fact]
    public void ExplainRefusal_follows_its_four_steps()
    {
        // Step 1: only the two reasons of the strict catalog are explained; for any other the read view is never opened.
        foreach (var reason in new[] { ArchiveWriteReason.BudgetExceeded, ArchiveWriteReason.SourceChanged, ArchiveWriteReason.ProtocolViolation })
            Assert.Null(CabRules.ExplainRefusal(() => throw new InvalidOperationException("The read view was opened."), reason, Ct));

        // Step 2: a file whose header the parser refuses is InvalidHeader (CAB-RO-05) for either reason.
        var refused = CabRefusalFixtures.All().Where(row => row.ParserRefuses).ToArray();
        Assert.Equal(["R:ro05a", "R:ro05n"], refused.Select(row => row.Name));
        foreach (var row in refused)
        foreach (var reason in new[] { ArchiveWriteReason.InvalidArchive, ArchiveWriteReason.UnsupportedFeature })
            Assert.Equal((CabRefusal.InvalidHeader, -1, -1, Worded("CAB-RO-05")), Explain(row.Bytes, reason));

        // Step 3, the classifiers' finding, is asserted fixture by fixture by ExplainRefusal_words_each_fixture_with_its_text.
        // Step 4: a cabinet without a finding is named by the wire reason, without a place.
        byte[] b1 = CabFixtures.B1().Build();
        var header = CabTestSource.Header(b1, Ct);
        Assert.Null(CabRules.ClassifyHeader(header, b1.Length));
        Assert.Null(CabRules.ClassifyBlocks(new CabTestSource(b1), header, Ct, out _));
        Assert.Equal((CabRefusal.InvalidArchive, -1, -1, Worded("CAB-RO-05")),
            Explain(b1, ArchiveWriteReason.InvalidArchive));
        Assert.Equal((CabRefusal.UnusedBlockBytes, -1, -1, Worded("CAB-RO-17")),
            Explain(b1, ArchiveWriteReason.UnsupportedFeature));

        // A token cancelled while the block headers are walked ends the walk. The cabinet has 10,000 records, more than
        // the walk reads between two looks at the token (C-CAB-CANCEL-RECORDS).
        byte[] records = new CabTestBuilder().AddFolder(0, Enumerable.Repeat(Block.Stored([0]), 10000).ToArray())
            .AddFile("one", 0, 0, 10000).Build();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var view = new CancelingView(records, CabTestParser.Parse(records).Folders[0].Start, cancel);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            CabRules.ExplainRefusal(() => view, ArchiveWriteReason.UnsupportedFeature, cancel.Token));
        Assert.True(view.Canceled, "The token was cancelled before the walk of the block headers began.");
        Assert.True(view.HighestOffsetRead < records.Length - 9, "The walk read every block header.");
    }

    [Fact]
    public void ExplainCabRefusal_attaches_the_text_only_to_a_refused_cabinet_assessment()
    {
        string log = StartLog();
        byte[] bytes = CabRefusalFixtures.Ro04();
        var error = Refusal(ArchiveWriteReason.UnsupportedFeature);
        ArchiveWriteMessages.ExplainCabRefusal(error, Preserve, () => new MemoryStream(bytes, false), Ct);
        Assert.Equal(Worded("CAB-RO-04"), ArchiveWriteMessages.Attached(error));
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature, error.Reason);
        Assert.EndsWith(" Warning CAB refusal: TrailingData at header", Assert.Single(ReadLog(log)), StringComparison.Ordinal);

        // Nothing is done, and the read view is never opened, for a ZIP profile, for BudgetExceeded and for an error that
        // already carries a text, which is left as it is.
        Func<Stream> unopened = () => throw new InvalidOperationException("The read view was opened.");
        var zip = Refusal(ArchiveWriteReason.UnsupportedFeature);
        ArchiveWriteMessages.ExplainCabRefusal(zip, new ArchiveWriteProfile(ArchiveWriteFormat.Zip), unopened, Ct);
        Assert.Null(ArchiveWriteMessages.Attached(zip));
        var budget = Refusal(ArchiveWriteReason.BudgetExceeded);
        ArchiveWriteMessages.ExplainCabRefusal(budget, Preserve, unopened, Ct);
        Assert.Null(ArchiveWriteMessages.Attached(budget));
        var worded = Refusal(ArchiveWriteReason.UnsupportedFeature);
        ArchiveWriteMessages.Word(worded, LocalizedText.Rendered("Worded before."));
        ArchiveWriteMessages.ExplainCabRefusal(worded, Preserve, unopened, Ct);
        Assert.Equal("Worded before.", ArchiveWriteMessages.Attached(worded));

        // A read view that cannot be opened leaves the error without a text and without a log line, so that the existing
        // ForUser text is shown.
        foreach (Func<Stream> failing in new Func<Stream>[]
                 { () => throw new IOException("Read failed."), () => throw new UnauthorizedAccessException("Read denied.") })
        {
            var failed = Refusal(ArchiveWriteReason.UnsupportedFeature);
            ArchiveWriteMessages.ExplainCabRefusal(failed, Preserve, failing, Ct);
            Assert.Null(ArchiveWriteMessages.Attached(failed));
            Assert.Equal(UnsupportedCabinet, ArchiveWriteMessages.ForUser(failed, ArchiveWriteFormat.Cab, null));
        }

        // A cancelled token leaves the call as OperationCanceledException.
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        canceled.Cancel();
        var stopped = Refusal(ArchiveWriteReason.UnsupportedFeature);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ArchiveWriteMessages.ExplainCabRefusal(stopped, Preserve, () => new MemoryStream(bytes, false), canceled.Token));
        Assert.Null(ArchiveWriteMessages.Attached(stopped));
        Assert.Single(ReadLog(log));
    }

    [Fact]
    public async Task The_target_review_words_a_refused_assessment()
    {
        string log = StartLog();
        foreach (var (name, bytes, id, reason) in new (string, byte[], string, ArchiveWriteReason)[]
        {
            ("ro04.cab", CabRefusalFixtures.Ro04(), "CAB-RO-04", ArchiveWriteReason.UnsupportedFeature),
            ("ro16b.cab", CabRefusalFixtures.Ro16b(), "CAB-RO-16", ArchiveWriteReason.UnsupportedFeature),
            ("ro17a.cab", CabRefusalFixtures.Ro17a(), "CAB-RO-17", ArchiveWriteReason.UnsupportedFeature),
            ("ro05j.cab", CabRefusalFixtures.Ro05j(), "CAB-RO-05", ArchiveWriteReason.InvalidArchive),
        })
        {
            var (error, child, lease) = await Review(name, bytes, Preserve);
            Assert.Equal(reason, error.Reason);
            Assert.Equal(Worded(id), ArchiveWriteMessages.Attached(error));
            Assert.True(child.Reaped);
            Assert.True(child.Disposed);
            // The worker read the source once, and the wording read it once more through the same retained lease.
            Assert.Equal(2, lease.Opens);
        }
        Assert.Equal(4, ReadLog(log).Count(line => line.Contains("CAB refusal: ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("budget")]
    [InlineData("zip")]
    [InlineData("transform")]
    [InlineData("verification")]
    public async Task Only_a_refused_source_assessment_gets_the_text(string limb)
    {
        string log = StartLog();
        switch (limb)
        {
            case "budget":
            {
                // The 33-CAB-folder cabinet of TESTS.md §5.2: its logical size passes the budget before anything is decoded.
                var (error, child, _) = await Review("budget.cab", BudgetCabinet(), Preserve);
                Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
                Assert.Null(ArchiveWriteMessages.Attached(error));
                Assert.Equal("This archive needs more memory or expanded data than FileCat currently allows for writing. It remains read-only.",
                    ArchiveWriteMessages.ForUser(error, ArchiveWriteFormat.Cab, null));
                Assert.True(child.Reaped);
                break;
            }
            case "zip":
            {
                // A reason that a cabinet's refusal would be worded for, from a ZIP assessment.
                var (error, child, _) = await Review("damaged.zip", DamagedZip(), new ArchiveWriteProfile(ArchiveWriteFormat.Zip));
                Assert.Equal(ArchiveWriteReason.InvalidArchive, error.Reason);
                Assert.Null(ArchiveWriteMessages.Attached(error));
                Assert.Equal("The archive is damaged or inconsistent. FileCat did not save an update.",
                    ArchiveWriteMessages.ForUser(error, ArchiveWriteFormat.Zip, null));
                Assert.True(child.Reaped);
                break;
            }
            case "transform":
            {
                // A cabinet job whose transform worker (a scripted one) refuses: the job shows the existing ForUser text.
                Lane.Native();
                using var lane = new Lane { Answer = _ => DecisionAction.Proceed };
                var (path, reviewed) = await lane.Review("b1.cab", CabFixtures.B1().Build());
                byte[] before = File.ReadAllBytes(path);
                lane.ScriptedTransform = nonce => new ArchiveAssessmentClientTests.Scripted(RefusingTransform(nonce));
                var job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Delete, "s/one.txt")]));
                Assert.Equal(JobState.Failed, job.State);
                string message = Assert.Single(job.Issues).Message;
                Assert.Equal(UnsupportedCabinet, message);
                Assert.DoesNotContain(Enumerable.Range(1, 20).Select(id => CabUiText.Text($"CAB-RO-{id:D2}")),
                    text => message.Contains(text, StringComparison.Ordinal));
                Assert.DoesNotContain(CabUiText.Text("CAB-RO-NEXT").Trim(), message, StringComparison.Ordinal);
                Assert.Equal([Lane.AssessRole, Lane.TransformRole], lane.Workers);
                Assert.Equal(before, File.ReadAllBytes(path));
                break;
            }
            case "verification":
            {
                // A fresh verification that fails keeps its own text (CAB-V-01, TESTS.md §5.7).
                byte[] original = CabFixtures.B0().Reserve(40, 2, 5).Build();
                var assessed = await new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce))
                    .AssessAsync(new(Preserve, original.Length, Hash(original)), () => new MemoryStream(original, false), Ct);
                var held = new HeldSource(original);
                byte[] changed = (byte[])original.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(CabTestParser.Parse(changed).Folders[0].Blocks[0].Start), 0);
                var error = await Assert.ThrowsAsync<ArchiveWriteException>(() =>
                    new ArchiveVerificationClient((nonce, _) => Child.Start(nonce, "archive-verify")).VerifyAsync(
                        new("stage", changed.Length, Hash(changed)), assessed.Manifest, () => new MemoryStream(changed, false), Ct,
                        requiredWitnesses: [(0, assessed.FolderWitnesses![0].Sha256)], encodedFolders: [],
                        cabProof: ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(0, 0)])));
                Assert.Equal(ArchiveWriteReason.VerificationFailed, error.Reason);
                Assert.Equal(CabUiText.Text("CAB-V-01"), ArchiveWriteMessages.Attached(error));
                // Even handed to the wording of a refused source, it keeps that text and gets no CAB-RO text.
                ArchiveWriteMessages.ExplainCabRefusal(error, Preserve, () => new MemoryStream(changed, false), Ct);
                Assert.Equal(CabUiText.Text("CAB-V-01"), ArchiveWriteMessages.Attached(error));
                break;
            }
            default: throw new ArgumentOutOfRangeException(nameof(limb));
        }
        Assert.DoesNotContain(ReadLog(log), line => line.Contains("CAB refusal: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Attached_returns_the_attached_text_and_null_without_one()
    {
        var error = Refusal(ArchiveWriteReason.UnsupportedFeature);
        Assert.Null(ArchiveWriteMessages.Attached(error));
        ArchiveWriteMessages.Word(error, LocalizedText.Rendered(Worded("CAB-RO-04")));
        Assert.Equal(Worded("CAB-RO-04"), ArchiveWriteMessages.Attached(error));
        Assert.Null(ArchiveWriteMessages.Attached(new IOException("A failure without a text.")));
        // The existing refusal of a hard-linked archive carries its own text.
        var linked = ArchiveWriteMessages.HardLinked(Path.Combine("folder", "linked.cab"));
        Assert.Equal($"{(char)0x201C}linked.cab{(char)0x201D} has another hard link (a second name for the same file), which FileCat does not " +
            "archive or update. Nothing was changed.", ArchiveWriteMessages.Attached(linked));
    }

    [Fact]
    public void A_header_level_reason_is_known_to_the_reader_without_a_worker()
    {
        using var temp = new TempDir();
        var unopened = new List<string>();
        foreach (var row in CabRefusalFixtures.All())
        {
            string path = Place(temp.Path, ("fixture.cab", row.Bytes));
            CabReader reader;
            try { reader = CabReader.Open(path, verifyOpened: null, Ct, allowCabSiblings: true); }
            catch (Exception error) when (error is InvalidDataException or IOException)
            {
                unopened.Add(row.Name);
                continue;
            }
            // The reader knows the rule of a level-H fixture; B and D are found only by a worker's assessment.
            using (reader) Assert.Equal(row.Level == 'H' ? CabUiText.Text(row.Id) : null, reader.WriteRefusal);
        }
        // Only the two files whose header the parser refuses do not open.
        Assert.Equal(["R:ro05a", "R:ro05n"], unopened);

        using (var b1 = CabReader.Open(Place(temp.Path, ("b1.cab", CabFixtures.B1().Build())), verifyOpened: null, Ct, allowCabSiblings: true))
            Assert.Null(b1.WriteRefusal);

        var set = CabRefusalFixtures.SetMszip.Select(name => (Name: name, Bytes: File.ReadAllBytes(CabFixtures.Committed(name)))).ToArray();
        string together = Place(temp.Path, set);
        foreach (var part in set)
        {
            using (var alone = CabReader.Open(Place(temp.Path, part), verifyOpened: null, Ct, allowCabSiblings: true))
                Assert.Equal(CabUiText.Text("CAB-RO-01"), alone.WriteRefusal);
            using var beside = CabReader.Open(Path.Combine(Path.GetDirectoryName(together)!, part.Name), verifyOpened: null, Ct,
                allowCabSiblings: true);
            Assert.Equal(CabUiText.Text("CAB-RO-01"), beside.WriteRefusal);
        }
    }

    [Fact]
    public async Task The_log_line_names_rule_and_place_and_never_a_file_name()
    {
        string log = StartLog();
        var rows = CabRefusalFixtures.All().ToDictionary(row => row.Name, StringComparer.Ordinal);
        (string Row, string Logged)[] cases =
        [
            ("R:ro10", "UnknownAttributes at file 1"),
            ("R:ro09 0x0004", "UnknownCompressionMethod at folder 0"),
            ("R:ro04", "TrailingData at header"),
            ("R:ro17a", "UnusedBlockBytes at data"),
            ("R:ro05j", "InvalidArchive at data"),
            // A file whose header the parser refuses is named at its header too.
            ("R:ro05a", "InvalidHeader at header"),
        ];
        var cabinets = new List<string>();
        foreach (var (name, _) in cases)
        {
            var row = rows[name];
            string cabinet = $"private-cabinet-{cabinets.Count}.cab";
            cabinets.Add(cabinet);
            var (error, child, _) = await Review(cabinet, row.Bytes, Preserve);
            Assert.Equal(row.Wire, error.Reason);
            Assert.Equal(Worded(row.Id), ArchiveWriteMessages.Attached(error));
            Assert.True(child.Reaped);
        }
        string[] lines = ReadLog(log);
        string[] refusals = lines.Where(line => line.Contains("CAB refusal: ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(cases.Length, refusals.Length);
        for (int i = 0; i < cases.Length; i++)
            Assert.EndsWith(" Warning CAB refusal: " + cases[i].Logged, refusals[i], StringComparison.Ordinal);
        // No line holds the cabinet's file name or the name of one of its members.
        foreach (string name in cabinets.Append("private-cabinet").Concat(["a.txt", "b.txt", "abc.txt"]))
            Assert.DoesNotContain(lines, line => line.Contains(name, StringComparison.Ordinal));
    }

    /// <summary>
    /// The finding of the row's level, checked against the place TESTS.md §3.2 gives: <c>ClassifyHeader</c> for level H;
    /// <c>ClassifyBlocks</c>, after a header without a finding, for level B; neither for level D; none for a file whose
    /// header the parser refuses.
    /// </summary>
    private static CabFinding? Classified(CabRefusalRow row)
    {
        if (row.ParserRefuses)
        {
            Assert.Throws<InvalidDataException>(() => CabTestSource.Header(row.Bytes, Ct));
            return null;
        }
        var header = CabTestSource.Header(row.Bytes, Ct);
        var levelH = CabRules.ClassifyHeader(header, row.Bytes.Length);
        if (row.Level == 'H')
        {
            Assert.Equal(new CabFinding(row.Rule, row.Folder, row.File), levelH);
            return levelH;
        }
        Assert.Null(levelH);
        var levelB = CabRules.ClassifyBlocks(new CabTestSource(row.Bytes), header, Ct, out _);
        Assert.Equal(row.Level == 'B' ? new CabFinding(row.Rule, row.Folder, row.File) : (CabFinding?)null, levelB);
        return levelB;
    }

    private static (CabRefusal Rule, int Folder, int File, string Text)? Explain(byte[] bytes, ArchiveWriteReason reason) =>
        Shown(CabRules.ExplainRefusal(() => new MemoryStream(bytes, false), reason, Ct));

    /// <summary>An explanation with its text as a person reads it.</summary>
    private static (CabRefusal Rule, int Folder, int File, string Text)? Shown(CabRefusalExplanation? explanation) =>
        explanation is { } found ? (found.Rule, found.Folder, found.File, found.Text.ToString()) : null;

    private static ArchiveWriteException Refusal(ArchiveWriteReason reason) => new(reason, "Worker refused.");

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>Starts the process-wide log in a new, empty folder of this class and returns its file.</summary>
    private string StartLog()
    {
        string folder = Path.Combine(logs.Path, Guid.NewGuid().ToString("N"));
        using (Ordinary()) AppLog.Initialize(folder);
        Assert.StartsWith(folder, AppLog.CurrentLogFile, StringComparison.Ordinal);
        return AppLog.CurrentLogFile;
    }

    private static string[] ReadLog(string log) => File.Exists(log) ? File.ReadAllLines(log) : [];

    /// <summary>Writes the files into a new folder below <paramref name="root"/> and returns the path of the first.</summary>
    private static string Place(string root, params (string Name, byte[] Bytes)[] files)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(folder, name), bytes);
        return Path.Combine(folder, files[0].Name);
    }

    /// <summary>
    /// Reviews <paramref name="bytes"/> as a command reviews its target: a real assessment child over a retained lease of
    /// the named file, which this test holds in memory on every system.
    /// </summary>
    private static async Task<(ArchiveWriteException Error, Child Child, TargetLease Lease)> Review(string name, byte[] bytes,
        ArchiveWriteProfile profile)
    {
        using var temp = new TempDir();
        var lease = new TargetLease(name, bytes);
        Child? child = null;
        var reviewer = new ArchiveTargetReviewer((_, _) => lease, new ArchiveAssessmentClient((nonce, _) => child = Child.Start(nonce)));
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() =>
            reviewer.ReviewAsync(Path.Combine(temp.Path, name), profile, null, Ct));
        Assert.True(lease.Disposed);
        return (error, child!, lease);
    }

    /// <summary>
    /// TESTS.md §5.2 <c>Logical_size_is_charged_before_anything_is_decoded</c>: 33 MSZIP CAB folders, each with 65,535
    /// records of one payload byte and <c>cbUncomp</c> 32,768 and with one file of 0x7FFF8000 bytes.
    /// </summary>
    private static byte[] BudgetCabinet()
    {
        var builder = new CabTestBuilder();
        Block frame = Block.Raw([0], CabFormat.FrameBytes);
        for (ushort folder = 0; folder < 33; folder++)
            builder.AddFolder(1, Enumerable.Repeat(frame, ushort.MaxValue).ToArray())
                .AddFile($"f{folder:D2}.bin", folder, 0, CabFormat.MaxFolderBytes);
        return builder.Build();
    }

    /// <summary>A ZIP with one stored member whose first payload byte is inverted, so that its CRC-32 does not match.</summary>
    private static byte[] DamagedZip()
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("x.txt", CompressionLevel.NoCompression).Open())
            entry.Write("a stored member"u8);
        byte[] bytes = output.ToArray();
        int payload = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        bytes[payload] ^= 1;
        return bytes;
    }

    /// <summary>A transform worker that answers its request with a refusal for <c>UnsupportedFeature</c> (protocol 2).</summary>
    private static byte[] RefusingTransform(Guid nonce)
    {
        using var output = new MemoryStream();
        var wire = new ArchiveWorkerProtocol(nonce, 1 << 20, ArchiveWorkerProtocol.SecretVersion);
        wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveTransformWire.HelloFor(ArchiveWorkerProtocol.SecretVersion));
        byte[] reason = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(reason, (int)ArchiveWriteReason.UnsupportedFeature);
        wire.Write(output, ArchiveWorkerMessage.Refused, reason);
        return output.ToArray();
    }

    /// <summary>A retained target held in memory: the lease a command's review opens for the named file.</summary>
    private sealed class TargetLease(string leaf, byte[] bytes) : IArchiveTargetReadLease, IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("reviewed-target", bytes.Length, Hash(bytes)), "parent", leaf,
            new string('C', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), new(1700000000, 0), 0x1a4);
        internal bool Disposed { get; private set; }
        internal int Opens { get; private set; }
        public IArchiveRetainedFile File => this;
        public string ObjectIdentity => "reviewed-target";
        public ArchiveFileObservation Observe(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); Opens++; return new MemoryStream(bytes, writable: false); }
        public void Dispose() => Disposed = true;
    }

    private sealed class HeldSource(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("held", bytes.Length, Hash(bytes)), "parent", "cabinet.cab",
            new string('A', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        public string ObjectIdentity => "held";
        public ArchiveFileObservation Observe(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new MemoryStream(bytes, writable: false); }
    }

    /// <summary>A read view that cancels the token on the first read that starts at or after <paramref name="blocks"/>.</summary>
    private sealed class CancelingView(byte[] bytes, long blocks, CancellationTokenSource cancel) : MemoryStream(bytes, writable: false)
    {
        internal bool Canceled { get; private set; }
        internal long HighestOffsetRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Before();
            int read = base.Read(buffer, offset, count);
            HighestOffsetRead = Math.Max(HighestOffsetRead, Position - 1);
            return read;
        }

        // A derived MemoryStream reads spans through the array overload; this keeps one path and no recursion.
        public override int Read(Span<byte> buffer)
        {
            byte[] bytes = new byte[buffer.Length];
            int read = Read(bytes, 0, bytes.Length);
            bytes.AsSpan(0, read).CopyTo(buffer);
            return read;
        }

        private void Before()
        {
            if (Canceled || Position < blocks) return;
            Canceled = true;
            cancel.Cancel();
        }
    }
}
