using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using static FileCat.Tests.ProcessAuthorityScopes;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;
using Lane = FileCat.Core.Tests.CabJobLane;

namespace FileCat.Core.Tests;

/// <summary>
/// Production Unix scopes with separate assessment, transform and verification workers. The refusal rows count the
/// lines of the process-wide log, so the class runs in the isolated diagnostics collection.
/// </summary>
[Collection(nameof(RootDiagnosticsCollection))]
public sealed partial class CabNativeJobTests : IDisposable
{
    private readonly TempDir logs = new();

    public void Dispose()
    {
        // The log is the process's: leave it pointing nowhere rather than into a removed folder.
        using (ElevatedOrRoot(assumed: true)) AppLog.Initialize(logs.Path);
        logs.Dispose();
    }

    [Theory, MemberData(nameof(CabNativeJobCases.CreationProfiles), MemberType = typeof(CabNativeJobCases))]
    public async Task Native_jobs_create_a_cabinet_of_each_method_and_publish_it(ArchiveWriteProfile profile)
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string source = Path.Combine(root, "source.bin");
        byte[] payload = CabNativeJobCases.CreationPayload();
        File.WriteAllBytes(source, payload);
        File.SetUnixFileMode(source, (UnixFileMode)0x180);
        File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
        string target = Path.Combine(root, "created.cab"), journals = Path.Combine(root, "journals");
        var children = new List<Child>();
        Child Start(Guid nonce, string role)
        {
            var child = Child.Start(nonce, role);
            lock (children) children.Add(child);
            return child;
        }
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Start(nonce, "archive-assess-v2"),
            (nonce, _) => Start(nonce, "archive-transform-v2"),
            (nonce, _) => Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(), journals, new([backend]));
        manager.DecisionRequested += pending => Assert.Fail("Creation should need no review: " + pending.Request.Message);
        var job = manager.SubmitArchive(new(target, null,
            [new(ArchiveChangeKind.AddFile, "source.bin", source)], Profile: profile), null);
        await ArchiveNativeJobCases.Completed(job);
        Assert.Contains("CAB folder", job.Summary, StringComparison.Ordinal);
        Assert.Equal(new[] { "created.cab", "source.bin" },
            Directory.GetFiles(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.GetDirectories(root, ArchiveExchangeUpdateFacts.PrivateDirectoryPrefix + "*"));
        byte[] output = File.ReadAllBytes(target);
        var assessor = new ArchiveAssessmentClient((nonce, _) => Start(nonce, "archive-assess-v2"), protocolVersion: 2);
        var fresh = await assessor.AssessAsync(new(profile, output.Length, Hash(output)),
            () => new MemoryStream(output, false), ct);
        var member = Assert.Single(fresh.Manifest.Members);
        Assert.Equal("source.bin", member.Name);
        Assert.Equal(payload.Length, member.Length);
        Assert.Equal(Hash(payload), member.Sha256);
        Assert.All(children, child => { Assert.True(child.Reaped); Assert.True(child.Disposed); });
        Assert.Equal(3, children.Count);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("replace")]
    [InlineData("rename")]
    [InlineData("delete")]
    public async Task Native_jobs_add_replace_rename_and_delete_in_a_cabinet(string operation)
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string target = Path.Combine(root, "mixed.cab");
        File.WriteAllBytes(target, CabNativeJobCases.MixedCabinet());
        string source = Path.Combine(root, "update.bin");
        File.WriteAllBytes(source, CabNativeJobCases.UpdatePayload());
        File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var assessor = new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce, "archive-assess-v2"), protocolVersion: 2);
        var reviewed = await new ArchiveTargetReviewer(UnixArchiveTargetReadLease.Open, assessor)
            .ReviewAsync(target, profile, null, ct);
        var originalWitnesses = reviewed.Assessment.FolderWitnesses!;
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
            Path.Combine(root, "journals"), new([backend]));
        manager.DecisionRequested += pending => Assert.Fail("This update should need no review: " + pending.Request.Message);
        var plan = reviewed.CreatePlan([CabNativeJobCases.UpdateChange(operation, source)]);
        var job = manager.SubmitArchive(plan, null);
        await ArchiveNativeJobCases.Completed(job);
        Assert.Contains("CAB folder", job.Summary, StringComparison.Ordinal);
        byte[] output = File.ReadAllBytes(target);
        var fresh = await assessor.AssessAsync(new(profile, output.Length, Hash(output)),
            () => new MemoryStream(output, false), ct);
        var expected = CabNativeJobCases.ExpectedUpdate(operation);
        var files = fresh.Manifest.Members.Where(member => member.Type == ArchiveMemberType.File).ToArray();
        Assert.Equal(expected.Count, files.Length);
        foreach (var item in expected)
            Assert.Contains(files, file => file.Name == item.Key && file.Sha256 == Hash(item.Value));
        for (int folder = 0; folder < 3; folder++)
        {
            bool reencoded = operation == "replace" && folder == 0 || operation == "delete" && folder == 2;
            if (reencoded) Assert.NotEqual(originalWitnesses[folder].Sha256, fresh.FolderWitnesses![folder].Sha256);
            else Assert.Equal(originalWitnesses[folder].Sha256, fresh.FolderWitnesses![folder].Sha256);
        }
        Assert.Empty(Directory.GetDirectories(root, ArchiveExchangeUpdateFacts.PrivateDirectoryPrefix + "*"));
    }

    [Fact]
    public async Task A_move_leaves_only_folders_without_files_and_completes_the_sources()
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string first = Path.Combine(root, "first"), second = Path.Combine(root, "second");
        string tree = Path.Combine(root, "tree");
        string third = Path.Combine(tree, "with", "third");
        string empty = Path.Combine(tree, "empty"), nested = Path.Combine(empty, "nested");
        string alsoEmpty = Path.Combine(tree, "also-empty");
        Directory.CreateDirectory(Path.GetDirectoryName(third)!);
        Directory.CreateDirectory(nested);
        Directory.CreateDirectory(alsoEmpty);
        foreach (string path in new[] { first, second, third })
        {
            File.WriteAllText(path, Path.GetFileName(path));
            File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(1700000000));
        }
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
            Path.Combine(root, "journals"), new([backend]));
        var decisions = new List<ConfirmRequest>();
        manager.DecisionRequested += pending =>
        {
            decisions.Add(Assert.IsType<ConfirmRequest>(pending.Request));
            pending.Resolve(new Decision(DecisionAction.Proceed));
        };
        string target = Path.Combine(root, "moved.cab");
        var job = manager.SubmitArchive(new(target, null,
            [new(ArchiveChangeKind.AddFile, "first", first),
             new(ArchiveChangeKind.AddFile, "second", second),
             new(ArchiveChangeKind.AddFolder, "tree", tree)], Profile: profile)
        { MoveSources = true }, null);
        await Wait(job, ct);
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        Assert.Single(decisions);
        Assert.StartsWith("archive-cab-directories-", decisions[0].ConfirmClass, StringComparison.Ordinal);
        Assert.Contains("3 folders", decisions[0].Message, StringComparison.Ordinal);
        Assert.Equal([0, 1, 2], job.CompletedRootIndices);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.False(File.Exists(third));
        Assert.False(Directory.Exists(Path.GetDirectoryName(third)));
        Assert.True(Directory.Exists(tree));
        Assert.True(Directory.Exists(empty));
        Assert.True(Directory.Exists(nested));
        Assert.True(Directory.Exists(alsoEmpty));
        Assert.Contains("3 folders that hold no file were left where they are", job.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("not confirmed removed", job.Summary, StringComparison.Ordinal);
        Assert.Equal(3, job.Issues.Count(issue => issue.Severity == IssueSeverity.Info &&
            issue.Message.ToString().Contains("cabinet does not store it", StringComparison.Ordinal)));
        Assert.DoesNotContain(job.Issues, issue => issue.Severity == IssueSeverity.Warning);

        byte[] output = File.ReadAllBytes(target);
        var assessor = new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce, "archive-assess-v2"), protocolVersion: 2);
        var fresh = await assessor.AssessAsync(new(profile, output.Length, Hash(output)),
            () => new MemoryStream(output, false), ct);
        Assert.Equal(["first", "second", "tree/with/third"],
            fresh.Manifest.Members.Select(member => member.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_move_without_omitted_directories_keeps_the_existing_move_summary()
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string first = Path.Combine(root, "first.txt"), second = Path.Combine(root, "second.txt");
        string folder = Path.Combine(root, "folder"), third = Path.Combine(folder, "third.txt");
        Directory.CreateDirectory(folder);
        foreach (string path in new[] { first, second, third })
        {
            File.WriteAllText(path, Path.GetFileName(path));
            File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(1700000000));
        }
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
            Path.Combine(root, "journals"), new([backend]));
        manager.DecisionRequested += pending => Assert.Fail("A complete move should need no review: " + pending.Request.Message);
        string target = Path.Combine(root, "moved.cab");
        var job = manager.SubmitArchive(new(target, null,
            [new(ArchiveChangeKind.AddFile, "first.txt", first),
             new(ArchiveChangeKind.AddFile, "second.txt", second),
             new(ArchiveChangeKind.AddFolder, "folder", folder)],
            Profile: ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored)) { MoveSources = true }, null);
        await ArchiveNativeJobCases.Completed(job);
        Assert.Equal([0, 1, 2], job.CompletedRootIndices);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.False(File.Exists(third));
        Assert.False(Directory.Exists(folder));
        Assert.StartsWith("Archive saved; moved: 3 original files and 1 folder. Cabinet: ",
            job.Summary, StringComparison.Ordinal);
        Assert.Contains("CAB folder", job.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("left where", job.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(job.Issues, issue => issue.Severity == IssueSeverity.Info);
        Assert.Empty(job.Issues);
    }

    [Fact]
    public async Task Packed_files_carry_their_attributes()
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string writable = Path.Combine(root, "writable.txt"), readonlyFile = Path.Combine(root, "readonly.txt");
        File.WriteAllText(writable, "writable");
        File.WriteAllText(readonlyFile, "readonly");
        File.SetUnixFileMode(writable, (UnixFileMode)0x1a4); // 0644
        File.SetUnixFileMode(readonlyFile, (UnixFileMode)0x124); // 0444
        foreach (string path in new[] { writable, readonlyFile })
            File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(1700000000));
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
            Path.Combine(root, "journals"), new([backend]));
        manager.DecisionRequested += pending => Assert.Fail("Ordinary source attributes need no review: " + pending.Request.Message);
        string target = Path.Combine(root, "attributes.cab");
        var job = manager.SubmitArchive(new(target, null,
            [new(ArchiveChangeKind.AddFile, "writable.txt", writable),
             new(ArchiveChangeKind.AddFile, "readonly.txt", readonlyFile)],
            Profile: ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored)), null);
        await ArchiveNativeJobCases.Completed(job);
        var attributes = CabNativeJobCases.CabFileAttributes(File.ReadAllBytes(target));
        Assert.Equal(2, attributes.Count);
        Assert.Equal((ushort)0x20, attributes["writable.txt"]);
        Assert.Equal((ushort)0x21, attributes["readonly.txt"]);
    }

    [Fact]
    public async Task A_job_whose_incoming_files_were_all_skipped_adds_nothing()
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string target = Path.Combine(root, "original.cab");
        byte[] original = CabNativeJobCases.MixedCabinet();
        File.WriteAllBytes(target, original);
        string incoming = Path.Combine(root, "incoming.txt");
        File.WriteAllText(incoming, "skipped source");
        File.SetLastWriteTimeUtc(incoming, DateTime.UnixEpoch.AddSeconds(1700000000));
        string empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
            Path.Combine(root, "journals"), new([backend]));
        manager.DecisionRequested += pending => Assert.Fail("An all-skipped CAB job should ask no question: " + pending.Request.Message);
        var reviewed = await new ArchiveTargetReviewer(UnixArchiveTargetReadLease.Open,
            new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce, "archive-assess-v2"), protocolVersion: 2))
            .ReviewAsync(target, profile, null, TestContext.Current.CancellationToken);
        var plan = reviewed.CreatePlan([new(ArchiveChangeKind.AddFile, "m/one.bin", incoming),
            new(ArchiveChangeKind.AddFolder, "empty", empty)]) with
        { AddConflictPolicy = ArchiveAddConflictPolicy.Skip };
        var job = manager.SubmitArchive(plan, null);
        await Wait(job, TestContext.Current.CancellationToken);
        Assert.Equal("Nothing was added; 1 incoming entry skipped. The cabinet and originals were kept.", job.Summary);
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.True(File.Exists(incoming));
        Assert.True(Directory.Exists(empty));
        Assert.Empty(Directory.GetDirectories(root, ArchiveExchangeUpdateFacts.PrivateDirectoryPrefix + "*"));
    }

    [Theory]
    [InlineData("add")]
    [InlineData("replace")]
    [InlineData("rename")]
    [InlineData("delete")]
    public async Task A_signed_update_requires_its_own_decision_and_publishes_an_unsigned_cabinet(string operation)
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string target = Path.Combine(root, "signed.cab");
        byte[] original = CabFixtures.Signed();
        File.WriteAllBytes(target, original);
        string added = Path.Combine(root, "new.txt");
        File.WriteAllText(added, "added after consent");
        File.SetLastWriteTimeUtc(added, DateTime.UnixEpoch.AddSeconds(1700000000));
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
            Path.Combine(root, "journals"), new([backend]));
        var decisions = new List<ConfirmRequest>();
        bool proceed = false;
        manager.DecisionRequested += pending =>
        {
            lock (decisions) decisions.Add(Assert.IsType<ConfirmRequest>(pending.Request));
            pending.Resolve(new Decision(proceed ? DecisionAction.Proceed : DecisionAction.CancelJob));
        };
        var assessor = new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce, "archive-assess-v2"), protocolVersion: 2);
        var reviewed = await new ArchiveTargetReviewer(UnixArchiveTargetReadLease.Open, assessor)
            .ReviewAsync(target, profile, null, ct);
        ArchiveChange change = operation switch
        {
            "add" => new(ArchiveChangeKind.AddFile, "new.txt", added),
            "replace" => new(ArchiveChangeKind.Replace, "a.txt", added),
            "rename" => new(ArchiveChangeKind.Rename, "b.txt", NewMemberPath: "renamed.txt"),
            "delete" => new(ArchiveChangeKind.Delete, "b.txt"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        var plan = reviewed.CreatePlan([change]);
        var canceled = manager.SubmitArchive(plan, null);
        await Wait(canceled, ct);
        Assert.Equal(JobState.Canceled, canceled.State);
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.Single(decisions);
        Assert.StartsWith("archive-cab-signature-", decisions[0].ConfirmClass, StringComparison.Ordinal);
        Assert.Equal(DecisionAction.CancelJob, decisions[0].InitialAction);
        Assert.Equal("Remove signature", decisions[0].ProceedLabel);
        Assert.False(decisions[0].OffersApplyToAll);

        proceed = true;
        decisions.Clear();
        await ArchiveNativeJobCases.Completed(manager.SubmitArchive(plan, null));
        Assert.Single(decisions);
        byte[] output = File.ReadAllBytes(target);
        Assert.NotEqual(original, output);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(30)));
        Assert.Equal(output.Length, BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(8)));
        var fresh = await assessor.AssessAsync(new(profile, output.Length, Hash(output)),
            () => new MemoryStream(output, false), ct);
        string[] expectedNames = operation switch
        {
            "add" => ["a.txt", "b.txt", "new.txt"],
            "replace" => ["a.txt", "b.txt"],
            "rename" => ["a.txt", "renamed.txt"],
            "delete" => ["a.txt"],
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        Assert.Equal(expectedNames, fresh.Manifest.Members.Select(member => member.Name).Order(StringComparer.Ordinal));
        if (operation is "add" or "replace")
            Assert.Contains(fresh.Manifest.Members, member => member.Name == (operation == "add" ? "new.txt" : "a.txt") &&
                member.Sha256 == Hash("added after consent"u8));
    }

    [Fact]
    public async Task A_refused_set_source_is_worded_in_review_and_in_a_native_job()
    {
        Native();
        using var temp = new TempDir();
        string root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string target = Path.Combine(root, "part1.cab");
        byte[] original = CabFixtures.SetTwo(1, "parts")[0];
        File.WriteAllBytes(target, original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var assessor = new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce, "archive-assess-v2"), protocolVersion: 2);
        var reviewer = new ArchiveTargetReviewer(UnixArchiveTargetReadLease.Open, assessor);
        var refusal = await Assert.ThrowsAsync<ArchiveWriteException>(() => reviewer.ReviewAsync(target, profile, null, ct));
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature, refusal.Reason);
        Assert.Equal(CabUiText.Refusal("CAB-RO-01"), ArchiveWriteMessages.Attached(refusal));

        using var lease = UnixArchiveTargetReadLease.Open(target, ct);
        var native = lease.File.Observe(ct);
        var modified = native.MemberModified ?? throw new IOException("The target has no modification time.");
        var baseline = new ArchiveBaseline(native.Version.Length,
            DateTimeOffset.FromUnixTimeSeconds(modified.Seconds).AddTicks(modified.Nanoseconds / 100).UtcTicks,
            native.Version.Sha256);
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Cab,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(),
            Path.Combine(root, "journals"), new([backend]));
        var plan = new ArchivePlan(target, baseline, [], Profile: profile) { NativeBaseline = native };
        var job = manager.SubmitArchive(plan, null);
        await Wait(job, ct);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains(CabUiText.Refusal("CAB-RO-01"), StringComparison.Ordinal));
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.Empty(Directory.GetDirectories(root, ArchiveExchangeUpdateFacts.PrivateDirectoryPrefix + "*"));
    }

    [Fact]
    public async Task A_move_into_a_cabinet_removes_the_stored_sources_and_leaves_omitted_directories()
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        var move = OmittingMove(lane);
        var job = await lane.Run(move.Plan);
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // The part CAB-RV-02m was asked alone and accepted.
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal("archive-cab-directories-" + job.Id.ToString("N"), asked.ConfirmClass);
        Assert.Equal(CabUiText.Fill("CAB-RV-02m", [new("count", 3)]) + "\n" +
            ArchiveJobReviewText.Samples(["empty", "outer", "outer/inner"]), asked.Message);

        // The files and the directory that held files are gone; the three directories without files remain.
        Assert.All(move.Files, path => Assert.False(File.Exists(path), path));
        Assert.False(Directory.Exists(move.Full));
        Assert.All(move.Omitted, path => Assert.True(Directory.Exists(path), path));
        // Each of them is counted as skipped and has the Info issue CAB-RV-12; nothing is a warning.
        Assert.Equal(3, job.ItemsSkipped);
        var notes = job.Issues.Where(issue => issue.Severity == IssueSeverity.Info).ToArray();
        Assert.Equal(move.Omitted.Order(StringComparer.Ordinal), notes.Select(issue => issue.Path).Order(StringComparer.Ordinal));
        Assert.All(notes, issue => Assert.Equal(CabUiText.Text("CAB-RV-12"), issue.Message));
        Assert.DoesNotContain(job.Issues, issue => issue.Severity is IssueSeverity.Warning or IssueSeverity.Error);
        // Every selection root is completed; each removed source was journaled first.
        Assert.Equal([0, 1, 2, 3], job.CompletedRootIndices);
        Assert.Empty(job.FailedRootIndices);
        Assert.Contains(MoveDeleteIntent, File.ReadAllText(lane.JournalOf(job)), StringComparison.Ordinal);
        // CAB-RV-15 in place of the move's summary, one space, CAB-RV-13, and no CAB-RV-14.
        Assert.Equal(CabUiText.Fill("CAB-RV-15", [new("files", "3 original files"), new("folders", "1 folder"), new("count", 3)]) +
            " " + NewFolderSummary("14 bytes", "stored"), job.Summary);
        Assert.DoesNotContain(CabUiText.Fill("CAB-RV-14", [new("count", 3)]), job.Summary, StringComparison.Ordinal);

        byte[] output = File.ReadAllBytes(move.Plan.ArchivePath);
        var fresh = await lane.Assessor.AssessAsync(new(Stored, output.Length, Hash(output)), () => new MemoryStream(output, false),
            TestContext.Current.CancellationToken);
        Assert.Equal(["full/a.txt", "full/b.txt", "one.txt"], fresh.Manifest.Members.Select(member => member.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_source_kept_for_another_reason_keeps_the_existing_move_summary()
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        var move = OmittingMove(lane);
        // The folder that holds the selected file is not selected; without its write permission the file cannot be removed.
        string locked = Path.GetDirectoryName(move.Files[0])!;
        File.SetUnixFileMode(locked, (UnixFileMode)0x16d); // 0555
        Job job;
        try { job = await lane.Run(move.Plan); }
        finally { File.SetUnixFileMode(locked, (UnixFileMode)0x1c0); }
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // The existing summary of a move that kept a source, its warning, then one space and CAB-RV-13.
        Assert.Equal("Archive saved; removed: 2 original files and 1 folder; 1 source item was not confirmed removed. " +
            NewFolderSummary("14 bytes", "stored"), job.Summary);
        var warning = Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Warning);
        Assert.Equal(move.Files[0], warning.Path);
        Assert.StartsWith("Archive saved; ", warning.Message, StringComparison.Ordinal);
        Assert.Equal(StepOutcome.Committed, warning.Outcome);
        Assert.DoesNotContain(job.Issues, issue => issue.Severity == IssueSeverity.Error);
        Assert.True(File.Exists(move.Files[0]));
        Assert.False(File.Exists(move.Files[1]));
        Assert.False(File.Exists(move.Files[2]));
        Assert.False(Directory.Exists(move.Full));
        // The omitted directories still get CAB-RV-12.
        var notes = job.Issues.Where(issue => issue.Severity == IssueSeverity.Info).ToArray();
        Assert.Equal(move.Omitted.Order(StringComparer.Ordinal), notes.Select(issue => issue.Path).Order(StringComparer.Ordinal));
        Assert.All(notes, issue => Assert.Equal(CabUiText.Text("CAB-RV-12"), issue.Message));
        Assert.All(move.Omitted, path => Assert.True(Directory.Exists(path), path));
        Assert.Equal([1, 2, 3], job.CompletedRootIndices);
        Assert.Equal([0], job.FailedRootIndices);
    }

    public static TheoryData<string> RefusedSources => new() { "R:ro04", "R:ro16b", "R:ro17a", "R:ro05j", "M:SetMszip" };

    [Theory, MemberData(nameof(RefusedSources))]
    public async Task A_refused_source_ends_the_job_with_its_reason_and_starts_no_transform(string row)
    {
        Native();
        var refused = Refused(row);
        using (Ordinary()) AppLog.Initialize(logs.Path);
        using var lane = new Lane();
        string path = lane.Write(refused.Name, refused.Bytes);
        string added = lane.Write("in/added.txt", "added"u8.ToArray());
        var job = await lane.Run(Lane.Unreviewed(path, new ArchiveChange(ArchiveChangeKind.AddFile, "added.txt", added)));
        Assert.Equal(JobState.Failed, job.State);
        // The job's message is the row's text of §5.4 followed by CAB-RO-NEXT.
        var issue = Assert.Single(job.Issues);
        Assert.Equal(CabUiText.Refusal(refused.Id), issue.Message);
        // The assessment child was the only worker started; nothing was asked; the file is unchanged.
        Assert.Equal([Lane.AssessRole], lane.Workers);
        Assert.Empty(lane.Decisions);
        Assert.Equal(refused.Bytes, File.ReadAllBytes(path));
        Assert.Empty(Lane.PrivateDirectories(lane.Root));
        Assert.Equal(0, lane.TransactionsOf(job));
        // One log line of §5.4, without the cabinet's or a member's name.
        string[] lines = File.ReadAllLines(AppLog.CurrentLogFile);
        string line = Assert.Single(lines, text => text.Contains("CAB refusal: ", StringComparison.Ordinal));
        Assert.EndsWith(" CAB refusal: " + refused.Logged, line, StringComparison.Ordinal);
        Assert.Contains(" Warning ", line, StringComparison.Ordinal);
        foreach (string name in new[] { Path.GetFileNameWithoutExtension(refused.Name), "a.txt", "b.txt", "abc.txt", "f00.txt" })
            Assert.DoesNotContain(lines, text => text.Contains(name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("R:ro04")]
    [InlineData("R:ro16b")]
    [InlineData("R:ro17a")]
    [InlineData("B1")]
    public async Task A_refused_retained_snapshot_is_worded_and_reserves_nothing(string row)
    {
        Native();
        var ct = TestContext.Current.CancellationToken;
        using (Ordinary()) AppLog.Initialize(logs.Path);
        using var lane = new Lane();
        string folder = lane.Folder("restore");
        byte[] target = CabFixtures.B1().Build();
        byte[] snapshot = row == "B1" ? target : Refused(row).Bytes;
        string targetPath = Payload(Path.Combine(folder, "target.cab"), target);
        Payload(Path.Combine(folder, "snapshot"), snapshot);
        using var directory = UnixArchiveDirectory.Open(folder);
        using var targetFile = directory.OpenSource("target.cab");
        using var snapshotFile = directory.OpenSource("snapshot");
        var current = ((IArchiveRetainedFile)targetFile).Observe(ct);
        var retained = ((IArchiveRetainedFile)snapshotFile).Observe(ct);
        using var journal = JobJournal.Create(lane.Journals, new Job(new JobRequest
        {
            Kind = JobKind.ArchiveUpdate,
            Archive = new ArchivePlan(targetPath, null, [], Profile: Lane.Preserve),
        }, LocalizedText.Rendered("restore a retained snapshot"), "restore", [], []));
        int reserved = 0, created = 0;
        var roles = new List<string>();
        IArchiveWorkerProcess Start(Guid nonce, string role) { lock (roles) roles.Add(role); return Child.Start(nonce, role); }
        Task<ArchivePreparedContainer<UnixArchiveFile>> Prepare() => ArchiveJournaledSnapshotPreparation.PrepareAsync(journal,
            targetPath, Lane.Preserve, new(targetFile, current), new(snapshotFile, retained),
            (nonce, kind, maximum) => { reserved++; return directory.ReserveArtifact(nonce, (UnixArchiveArtifactKind)kind, maximum); },
            reservation => { created++; return directory.CreateArtifact(reservation); },
            new((nonce, _) => Start(nonce, Lane.AssessRole), protocolVersion: 2),
            new((nonce, _) => Start(nonce, Lane.VerifyRole), protocolVersion: 2), ct);

        if (row == "B1")
        {
            // A snapshot the assessment admits prepares.
            using var prepared = await Prepare();
            Assert.Equal(snapshot, File.ReadAllBytes(prepared.Facts.StagePath));
            Assert.Equal(target, File.ReadAllBytes(targetPath));
            Assert.Equal([Lane.AssessRole, Lane.VerifyRole], roles);
            return;
        }
        var refused = Refused(row);
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(Prepare);
        Assert.Equal(refused.Reason, error.Reason);
        Assert.Equal(CabUiText.Refusal(refused.Id), ArchiveWriteMessages.Attached(error));
        Assert.EndsWith(" CAB refusal: " + refused.Logged,
            Assert.Single(File.ReadAllLines(AppLog.CurrentLogFile), line => line.Contains("CAB refusal: ", StringComparison.Ordinal)),
            StringComparison.Ordinal);
        // Nothing was reserved: no stage, no sidecar, no journal record; the target is unchanged.
        Assert.Equal(0, reserved);
        Assert.Equal(0, created);
        Assert.Equal([Lane.AssessRole], roles);
        Assert.Empty(JournalRecovery.ReadArchiveTransactions(journal.Path).Transactions);
        Assert.Equal(["snapshot", "target.cab"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(target, File.ReadAllBytes(targetPath));
        Assert.Equal(snapshot, File.ReadAllBytes(Path.Combine(folder, "snapshot")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cabinet_replaced_between_review_and_execution_is_not_changed(bool renamedAside)
    {
        Native();
        using var lane = new Lane();
        byte[] original = CabFixtures.B1().Build(), replacement = CabFixtures.B0().Build();
        var (path, reviewed) = await lane.Review("replaced.cab", original);
        var plan = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Delete, "m/two.txt")]);
        // Another cabinet now has the name: either the reviewed file was moved aside, or its bytes were overwritten.
        string aside = Path.Combine(lane.Root, "reviewed.cab");
        if (renamedAside) File.Move(path, aside);
        File.WriteAllBytes(path, replacement);
        var job = await lane.Run(plan);
        Assert.Equal(JobState.Failed, job.State);
        // SourceChanged, with the existing text and its technical detail.
        var issue = Assert.Single(job.Issues);
        Assert.Equal("The archive changed while this update was being prepared. Your changes were not saved. Refresh and review the update again.",
            issue.Message);
        Assert.Equal("The archive's native identity, content, timestamp or security metadata changed after the queued review.", issue.Details);
        Assert.Empty(lane.Decisions);
        Assert.Empty(lane.Workers);
        // Both files as they were.
        Assert.Equal(replacement, File.ReadAllBytes(path));
        if (renamedAside) Assert.Equal(original, File.ReadAllBytes(aside));
        Assert.Empty(Lane.PrivateDirectories(lane.Root));
    }

    [Theory]
    [InlineData(16 << 20, "16.0 MB", 2)]
    [InlineData(15 << 20, "15.0 MB", 1)]
    [InlineData((15 << 20) - 32768, null, 0)]
    public async Task A_change_that_recompresses_LZX_for_a_minute_or_more_says_so_first(int length, string? size, int minutes)
    {
        Native();
        using var lane = new Lane();
        byte[] cabinet = LzxSource(length);
        var (path, reviewed) = await lane.Review("lzx.cab", cabinet);
        // Without a question the job would compress: it is canceled when it enters Rebuilding.
        var job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Delete, "small.txt")]),
            watch: job => { if (job.ArchivePhase == ArchiveJobPhase.Rebuilding) job.Cancel(); });
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Equal(cabinet, File.ReadAllBytes(path));
        if (size is null)
        {
            Assert.Empty(lane.Decisions);
            return;
        }
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal(CabUiText.Title("CAB-RV-11"), asked.Title);
        Assert.Equal(CabUiText.Action("CAB-RV-11"), asked.ProceedLabel);
        Assert.Equal("archive-cab-change-" + reviewed.Assessment.CatalogRevision, asked.ConfirmClass);
        // CAB-RV-03 and CAB-RV-06: {size} is the facts' LzxEncodedBytes, {count} the minutes of ExtraCpu rounded up.
        string time = minutes == 1
            ? CabUiText.Text("CAB-RV-06").Replace("{size}", size, StringComparison.Ordinal)
                .Replace("{count} minutes", "1 minute", StringComparison.Ordinal)
            : CabUiText.Fill("CAB-RV-06", [new("size", size), new("count", minutes)]);
        Assert.Equal(RecompressedCost(size) + "\n" + time, asked.Message);
        using (Lane.Prepare(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Delete, "small.txt")]), reviewed.Assessment, out var review))
        {
            var facts = Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(false, true, TestContext.Current.CancellationToken));
            Assert.Equal(length, facts.LzxEncodedBytes);
            Assert.Equal(length * 4d / (1 << 20), facts.ExtraCpu.TotalSeconds);
        }
        // The handler answered CancelJob: nothing was compressed.
        Assert.DoesNotContain(Lane.TransformRole, lane.Workers);
    }

    [Theory]
    [InlineData(true, false, Lane.TransformRole)]
    [InlineData(true, false, Lane.VerifyRole)]
    [InlineData(false, false, Lane.TransformRole)]
    [InlineData(true, true, Lane.TransformRole)]
    [InlineData(false, true, Lane.VerifyRole)]
    public async Task Cancellation_before_saving_keeps_the_original_and_leaves_no_stage(bool update, bool move, string cancelAt)
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        string folder = lane.Folder("archives");
        string added = lane.Write("in/added.txt", "added before saving"u8.ToArray());
        string target = Path.Combine(folder, update ? "kept.cab" : "new.cab");
        byte[] original = CabFixtures.B1().Build();
        var change = new ArchiveChange(ArchiveChangeKind.AddFile, "added.txt", added);
        ArchivePlan plan;
        if (update)
        {
            File.WriteAllBytes(target, original);
            plan = (await lane.Review(target)).CreatePlan([change], moveSources: move);
        }
        else plan = new ArchivePlan(target, null, [change], Profile: Stored) { MoveSources = move };
        // The rebuild or its check has begun (its phase is recorded) when the user cancels.
        var job = await lane.RunCanceledAt(plan, cancelAt);
        // The existing outcome: canceled, the original unchanged, nothing of FileCat's own left and no journal for review.
        Assert.True(job.State == JobState.Canceled, job.State + ": " + string.Join(" | ", job.Issues.Select(issue => issue.Message)));
        Assert.Contains(cancelAt, lane.Workers);
        Assert.DoesNotContain(job.Issues, issue => issue.Message.ToString().Contains("kept them for review", StringComparison.Ordinal));
        if (update) Assert.Equal(original, File.ReadAllBytes(target));
        Assert.Equal(update ? ["kept.cab"] : [], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).ToArray());
        // A canceled move published nothing, so its journal holds no intent to delete a source, and none was removed.
        // (Read before the scan below, which prunes finished journals.)
        Assert.Empty(MoveDeleteIntents(lane, job));
        Assert.True(File.Exists(added));
        Assert.Empty(JournalRecovery.Scan(lane.Journals, keepFinished: 0, maxAge: TimeSpan.Zero));
    }

    /// <summary>The journal intent recorded before each source of a move is removed (<c>ArchiveNativeMoveSources</c>).</summary>
    private const string MoveDeleteIntent = "archive-native-move-delete";

    private static readonly ArchiveWriteProfile Stored = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);

    /// <summary>
    /// F6 of a file, a directory with two files, an empty directory and a directory that holds only an empty directory
    /// into a new stored cabinet. The file lies in a folder of its own that is not selected.
    /// </summary>
    private static (ArchivePlan Plan, string[] Files, string Full, string[] Omitted) OmittingMove(Lane lane)
    {
        string one = lane.Write("in/locked/one.txt", "one"u8.ToArray());
        string full = lane.Folder("in/full");
        string a = lane.Write("in/full/a.txt", "alpha"u8.ToArray());
        string b = lane.Write("in/full/b.txt", "bravo!"u8.ToArray());
        string empty = lane.Folder("in/empty");
        string outer = lane.Folder("in/outer");
        string inner = lane.Folder("in/outer/inner");
        var plan = lane.Pack("moved.cab", Stored,
            new ArchiveChange(ArchiveChangeKind.AddFile, "one.txt", one), new ArchiveChange(ArchiveChangeKind.AddFolder, "full", full),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty), new ArchiveChange(ArchiveChangeKind.AddFolder, "outer", outer))
            with { MoveSources = true };
        return (plan, [one, a, b], full, [empty, outer, inner]);
    }

    /// <summary>CAB-RV-13 when its only portion is a new CAB folder ("a new CAB folder added" alone, UI_TEXT.md §2.3).</summary>
    private static string NewFolderSummary(string size, string method)
    {
        string template = CabUiText.Text("CAB-RV-13");
        Assert.StartsWith("Cabinet: ", template, StringComparison.Ordinal);
        string added = template[template.IndexOf("a new one", StringComparison.Ordinal)..];
        return "Cabinet: " + added.Replace("a new one", "a new CAB folder", StringComparison.Ordinal)
            .Replace("{size}", size, StringComparison.Ordinal).Replace("{method}", method, StringComparison.Ordinal);
    }

    /// <summary>CAB-RV-03 when its only portion is one CAB folder compressed again, with the template's explanation.</summary>
    private static string RecompressedCost(string size)
    {
        string template = CabUiText.Text("CAB-RV-03");
        string explanation = template[(template.LastIndexOf(").", StringComparison.Ordinal) + 2)..];
        Assert.Equal(" A CAB folder is a group of files compressed together.", explanation);
        return $"Cabinet: 1 CAB folder ({size}) is compressed again." + explanation;
    }

    /// <summary>One LZX CAB folder of uncompressed LZX blocks (window 2 MiB): big.bin of <paramref name="length"/> bytes and small.txt of 5.</summary>
    private static byte[] LzxSource(int length)
    {
        byte[] data = CabFixtureInputs.Lines(length + 5);
        var blocks = data.Chunk(32768).Select((frame, index) => Block.LzxRaw(frame, index == 0)).ToArray();
        return new CabTestBuilder().AddFolder(0x1503, blocks)
            .AddFile("big.bin", 0, 0, (uint)length).AddFile("small.txt", 0, (uint)length, 5).Build();
    }

    /// <summary>
    /// The refused sources of TESTS.md §5.6, built as §3.2 describes them: the file name to use, the bytes, the text ID of
    /// §5.4, the wire reason of the assessment, and the rule and place of the log line.
    /// </summary>
    private static (string Name, byte[] Bytes, string Id, ArchiveWriteReason Reason, string Logged) Refused(string row) => row switch
    {
        "R:ro04" => ("ro04.cab", CabRefusalFixtures.Ro04(), "CAB-RO-04", ArchiveWriteReason.UnsupportedFeature, "TrailingData at header"),
        "R:ro16b" => ("ro16b.cab", CabRefusalFixtures.Ro16b(), "CAB-RO-16", ArchiveWriteReason.UnsupportedFeature, "UnownedBytes at folder 0"),
        "R:ro17a" => ("ro17a.cab", CabRefusalFixtures.Ro17a(), "CAB-RO-17", ArchiveWriteReason.UnsupportedFeature, "UnusedBlockBytes at data"),
        "R:ro05j" => ("ro05j.cab", CabRefusalFixtures.Ro05j(), "CAB-RO-05", ArchiveWriteReason.InvalidArchive, "InvalidArchive at data"),
        "M:SetMszip" => (CabRefusalFixtures.SetMszipFirst, File.ReadAllBytes(CabFixtures.Committed(CabRefusalFixtures.SetMszipFirst)),
            "CAB-RO-01", ArchiveWriteReason.UnsupportedFeature, "SetMember at header"),
        _ => throw new ArgumentOutOfRangeException(nameof(row)),
    };

    private static string Payload(string path, byte[] bytes)
    {
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, Lane.Ordinary);
        File.SetUnixFileMode(path, (UnixFileMode)0x1a4);
        return path;
    }

    private static async Task Wait(Job job, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        while (!job.State.IsFinished()) await Task.Delay(10, deadline.Token);
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static void Native()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Production Unix CAB job lane.");
    }
}
