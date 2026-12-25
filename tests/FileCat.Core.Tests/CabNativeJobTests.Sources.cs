using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Tests;
using Microsoft.Win32.SafeHandles;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Lane = FileCat.Core.Tests.CabJobLane;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.6, the paragraph under <c>CabProviderWritingTests</c> about the preceding native job cases: which
/// sources a move into a cabinet commits, omits or keeps, the journal intents of their removal, and the attributes a
/// replaced member takes from its source (plan §5.8.1 D-W09 and §5.9.1).
/// </summary>
public sealed partial class CabNativeJobTests
{
    private const string NotConfirmedMoved = "Archive saved; The source folder contains an excluded item or a child not confirmed moved.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Committed_inputs_and_omitted_directories_are_disjoint_on_both_plan_paths(bool conflictPolicy)
    {
        Native();
        var ct = TestContext.Current.CancellationToken;
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        var (target, reviewed) = await lane.Review("b1.cab", CabFixtures.B1().Build());
        string added = lane.Write("in/new.txt", "new"u8.ToArray());
        string full = lane.Folder("in/full");
        string alpha = lane.Write("in/full/a.txt", "alpha"u8.ToArray());
        string empty = lane.Folder("in/empty");
        string outer = lane.Folder("in/outer");
        string inner = lane.Folder("in/outer/inner");
        // A represented directory: nothing below it on disk, but the cabinet holds s/one.txt and s/two.txt.
        string represented = lane.Folder("in/s");
        // A file whose name the cabinet already holds: replaced on the direct path, skipped by the policy Skip.
        string duplicate = lane.Write("in/dup.txt", "replacement"u8.ToArray());
        var plan = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "full", full), new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "outer", outer), new ArchiveChange(ArchiveChangeKind.AddFolder, "s", represented),
            new ArchiveChange(ArchiveChangeKind.AddFile, "m/one.txt", duplicate)], moveSources: true);
        if (conflictPolicy) plan = plan with { AddConflictPolicy = ArchiveAddConflictPolicy.Skip };

        // The sets the job hands to the source removal, built as ExecuteCore builds them on this path.
        using (var owned = Lane.Prepare(plan, reviewed.Assessment, out var review))
        {
            var selection = Assert.IsType<ArchiveCapturedSelection>(owned);
            string[] Names(IEnumerable<int> ids) =>
                ids.Select(id => Assert.Single(selection.Members, member => member.Id == id).Name).Order(StringComparer.Ordinal).ToArray();
            int skippedId = Assert.Single(selection.Members, member => member.Name == "dup.txt").Id;
            var consents = new ArchiveCabConsents(true, true);
            ArchiveWorkflowSelection? view = null;
            try
            {
                IReadOnlySet<int> committed, omitted;
                if (conflictPolicy)
                {
                    view = review.CreateSelectedPlan(false, true, ct, true, consents);
                    committed = view.CommittedInputs;
                    omitted = Assert.IsType<ArchiveCabTransformPlan>(view.Plan).OmittedDirectoryIds;
                }
                else
                {
                    var cab = Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(true, true, ct, true, consents));
                    omitted = cab.OmittedDirectoryIds;
                    committed = cab.Inputs.Keys.Concat(cab.Directories.Keys).Except(omitted).ToHashSet();
                }
                Assert.Equal(["empty", "outer", "outer/inner"], Names(omitted));
                Assert.Equal(conflictPolicy ? new[] { "full", "full/a.txt", "new.txt", "s" } : ["dup.txt", "full", "full/a.txt", "new.txt", "s"],
                    Names(committed));
                Assert.Empty(committed.Intersect(omitted));
                // A conflict-skipped source belongs to neither set; every other captured source belongs to exactly one.
                if (conflictPolicy) Assert.DoesNotContain(skippedId, committed.Concat(omitted));
                Assert.Equal(selection.Members.Select(member => member.Id).Where(id => !conflictPolicy || id != skippedId).Order(),
                    committed.Concat(omitted).Order());
            }
            finally { view?.Dispose(); }
        }

        var job = await lane.Run(plan);
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        // The committed sources are gone, the represented directory with them and without CAB-RV-12.
        Assert.False(File.Exists(added));
        Assert.False(File.Exists(alpha));
        Assert.False(Directory.Exists(full));
        Assert.False(Directory.Exists(represented));
        Assert.Equal(conflictPolicy, File.Exists(duplicate));
        // The omitted directories stay, each with CAB-RV-12; nothing is a warning.
        string[] omittedPaths = [empty, inner, outer];
        Assert.All(omittedPaths, path => Assert.True(Directory.Exists(path), path));
        var notes = job.Issues.Where(issue => issue.Severity == IssueSeverity.Info).ToArray();
        Assert.Equal(omittedPaths.Order(StringComparer.Ordinal), notes.Select(issue => issue.Path).Order(StringComparer.Ordinal));
        Assert.All(notes, issue => Assert.Equal(CabUiText.Text("CAB-RV-12"), issue.Message));
        Assert.DoesNotContain(job.Issues, issue => issue.Severity is IssueSeverity.Warning or IssueSeverity.Error);
        // Root results: the skipped file's root is the only one not completed.
        Assert.Equal(conflictPolicy ? new[] { 0, 1, 2, 3, 4 } : [0, 1, 2, 3, 4, 5], job.CompletedRootIndices);
        Assert.Equal(conflictPolicy ? new[] { 5 } : [], job.FailedRootIndices);
        Assert.StartsWith(conflictPolicy
            ? "Archive saved; removed: 2 original files and 2 folders; 1 source item was not confirmed removed. Cabinet: "
            : CabUiText.Fill("CAB-RV-15", [new("files", "3 original files"), new("folders", "2 folders"), new("count", 3)]) + " Cabinet: ",
            job.Summary, StringComparison.Ordinal);
        // Only removed sources were journaled for deletion; no retained source got a delete intent.
        Assert.Equal((conflictPolicy ? new[] { added, alpha, full, represented } : [added, alpha, duplicate, full, represented])
            .Order(StringComparer.Ordinal), MoveDeleteIntents(lane, job).Order(StringComparer.Ordinal));
        // Every captured source is counted once in the removal: one done or skipped item each, besides the cabinet's own.
        Assert.Equal(0, job.ItemsFailed);
        Assert.Equal(job.ItemsTotal, job.ItemsDone + job.ItemsSkipped);
        Assert.Equal(conflictPolicy ? 5 : 6, job.ItemsDone);
        Assert.Equal(conflictPolicy ? 5 : 3, job.ItemsSkipped);

        byte[] output = File.ReadAllBytes(target);
        var fresh = await lane.Assessor.AssessAsync(new(Lane.Preserve, output.Length, Hash(output)), () => new MemoryStream(output, false), ct);
        Assert.Equal(["full/a.txt", "l/one.bin", "l/two.bin", "m/one.txt", "m/three.txt", "m/two.txt", "new.txt", "s/one.txt", "s/two.txt"],
            fresh.Manifest.Members.Select(member => member.Name).Order(StringComparer.Ordinal));
        Assert.Equal(!conflictPolicy, Assert.Single(fresh.Manifest.Members, member => member.Name == "m/one.txt").Sha256 == Hash("replacement"u8));
    }

    [Theory]
    [InlineData("excluded")]
    [InlineData("failed")]
    public async Task An_omission_beside_an_excluded_or_failed_child_keeps_the_existing_outcome_of_their_parent(string other)
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        string parent = lane.Folder("in/p");
        string empty = lane.Folder("in/p/empty");
        string file = lane.Write("in/p/keep.txt", "keep"u8.ToArray());
        string outside = lane.Write("outside.txt", "outside"u8.ToArray());
        string link = Path.Combine(parent, "link");
        // The independent reason: a link the capture excludes, or a file the move cannot remove.
        if (other == "excluded") File.CreateSymbolicLink(link, outside);
        var plan = lane.Pack("p.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFolder, "p", parent)) with { MoveSources = true };
        if (other == "failed") File.SetUnixFileMode(parent, (UnixFileMode)0x16d); // 0555
        Job job;
        try { job = await lane.Run(plan); }
        finally { File.SetUnixFileMode(parent, (UnixFileMode)0x1c0); }
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // The omitted directory keeps its own outcome: it stays, with CAB-RV-12.
        var note = Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Info);
        Assert.Equal(empty, note.Path);
        Assert.Equal(CabUiText.Text("CAB-RV-12"), note.Message);
        Assert.True(Directory.Exists(empty));
        // Their parent keeps the existing outcome of its other child: the warning, a root not completed, a kept item.
        Assert.True(Directory.Exists(parent));
        Assert.Equal(NotConfirmedMoved, Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Warning && issue.Path == parent).Message);
        Assert.Empty(job.CompletedRootIndices);
        Assert.Equal([0], job.FailedRootIndices);
        string cost = NewFolderSummary("4 bytes", "stored");
        if (other == "excluded")
        {
            Assert.False(File.Exists(file));
            Assert.True(File.Exists(link));
            Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Warning);
            Assert.Equal("Archive saved; removed: 1 original file and 0 folders; 2 source items were not confirmed removed. " + cost, job.Summary);
        }
        else
        {
            Assert.True(File.Exists(file));
            var failure = Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Warning && issue.Path == file);
            Assert.StartsWith("Archive saved; ", failure.Message, StringComparison.Ordinal);
            Assert.Equal(2, job.Issues.Count(issue => issue.Severity == IssueSeverity.Warning));
            Assert.Equal("Archive saved; removed: 0 original files and 0 folders; 2 source items were not confirmed removed. " + cost, job.Summary);
        }
        // Only the file was journaled for deletion (and, where it failed, its removal was attempted); no retained node was.
        Assert.Equal([file], MoveDeleteIntents(lane, job));
        Assert.Equal(job.ItemsTotal, job.ItemsDone + job.ItemsSkipped);
    }

    [Theory]
    [InlineData("links", false)]
    [InlineData("links", true)]
    [InlineData("folder of links", false)]
    [InlineData("folder of links", true)]
    public async Task An_all_excluded_move_changes_nothing_with_and_without_a_conflict_policy(string selection, bool conflictPolicy)
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        byte[] original = CabFixtures.B1().Build();
        var (target, reviewed) = await lane.Review("b1.cab", original);
        string outside = lane.Write("outside/file.txt", "outside"u8.ToArray());
        string outsideFolder = Path.GetDirectoryName(outside)!;
        ArchiveChange[] changes;
        string[] links;
        if (selection == "links")
        {
            // Every selected source is a link: the capture excludes each of them.
            string fileLink = Path.Combine(lane.Folder("in"), "file-link"), folderLink = Path.Combine(lane.Root, "in", "folder-link");
            File.CreateSymbolicLink(fileLink, outside);
            Directory.CreateSymbolicLink(folderLink, outsideFolder);
            changes = [new ArchiveChange(ArchiveChangeKind.AddFile, "file-link", fileLink), new ArchiveChange(ArchiveChangeKind.AddFolder, "folder-link", folderLink)];
            links = [fileLink, folderLink];
        }
        else
        {
            // A folder whose only content is excluded: the incoming items hold no file at all (D-W09, CAB-OP-09).
            string folder = lane.Folder("in/d");
            string fileLink = Path.Combine(folder, "file-link");
            File.CreateSymbolicLink(fileLink, outside);
            changes = [new ArchiveChange(ArchiveChangeKind.AddFolder, "d", folder)];
            links = [fileLink];
        }
        var plan = reviewed.CreatePlan(changes, moveSources: true);
        if (conflictPolicy) plan = plan with { AddConflictPolicy = ArchiveAddConflictPolicy.Ask };
        var job = await lane.Run(plan);

        // The job ends before any question, stage, publication or source removal, and leaves every original. Links only:
        // nothing can be added, and the job ends as any job that adds nothing (plan §5.8.1), with the excluded count and
        // the cabinet kept, never with a reason that blames the cabinet. A folder of links: CAB-OP-09.
        if (selection == "links")
        {
            Assert.Equal(JobState.CompletedWithIssues, job.State);
            Assert.Empty(job.Issues);
            Assert.Equal("Nothing was added; 2 unsupported source items excluded. The cabinet and originals were kept.", job.Summary);
            Assert.Equal(2, job.ItemsSkipped);
        }
        else
        {
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(CabUiText.Text("CAB-OP-09"), Assert.Single(job.Issues).Message);
        }
        Assert.Empty(lane.Decisions);
        Assert.Equal([Lane.AssessRole], lane.Workers);
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.Empty(Lane.PrivateDirectories(lane.Root));
        Assert.Equal(0, lane.TransactionsOf(job));
        Assert.Empty(MoveDeleteIntents(lane, job));
        Assert.Empty(job.CompletedRootIndices);
        Assert.All(links, path => Assert.NotNull(new FileInfo(path).LinkTarget));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task A_failed_publication_records_no_source_delete_intent()
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        var move = OmittingMove(lane);
        string target = move.Plan.ArchivePath;
        // Another file takes the cabinet's name while the job checks its stage: the publication cannot claim the name.
        lane.Starting = role =>
        {
            if (role == Lane.VerifyRole) File.WriteAllBytes(target, "occupant"u8.ToArray());
        };
        var job = await lane.Run(move.Plan);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains(Lane.VerifyRole, lane.Workers);
        Assert.Equal("Another file named “moved.cab” appeared while the archive was being prepared. That file was kept and the new " +
            "archive was not saved. Choose another name, then try again.", Assert.Single(job.Issues).Message);
        Assert.Equal("occupant"u8.ToArray(), File.ReadAllBytes(target));
        // Nothing was published: no source was journaled for deletion, every source is where it was, and no root completed.
        Assert.Empty(MoveDeleteIntents(lane, job));
        Assert.All(move.Files, path => Assert.True(File.Exists(path), path));
        Assert.True(Directory.Exists(move.Full));
        Assert.All(move.Omitted, path => Assert.True(Directory.Exists(path), path));
        Assert.DoesNotContain(job.Issues, issue => issue.Severity == IssueSeverity.Info);
        Assert.Empty(job.CompletedRootIndices);
        // The refused claim leaves the transaction's own objects for their reviewed discard (ArchiveWriteMessages.NameTaken):
        // the job stays recorded for recovery, and nothing in that record would remove a source either.
        var interrupted = Assert.Single(JournalRecovery.Scan(lane.Journals, keepFinished: 0, maxAge: TimeSpan.Zero));
        Assert.DoesNotContain(interrupted.OpenIntents, intent => intent.Operation == MoveDeleteIntent);
    }

    [Theory]
    [InlineData("ordinary")]
    [InlineData("version 2")]
    [InlineData("version 3")]
    public async Task Replacing_a_member_projects_the_attributes_of_its_source(string source)
    {
        Native();
        var ct = TestContext.Current.CancellationToken;
        using var lane = new Lane();
        // m.txt is read-only, hidden, system and "run after extraction" (0x47), without the archive bit.
        byte[] cabinet = new CabTestBuilder().AddFolder(0, Block.Stored("hellonext."u8.ToArray()))
            .AddFile("m.txt", 0, 0, 5, 0x47).AddFile("n.txt", 0, 5, 5, 0x21).Build();
        var (path, reviewed) = await lane.Review("attributes.cab", cabinet);
        var member = Assert.Single(reviewed.Assessment.Manifest.Members, item => item.Name == "m.txt");
        byte[] payload;
        ArchiveCabTransformPlan plan;
        ArchivePlan? commit = null;
        EditCommitCopy? copy = null;
        IDisposable? owned = null;
        try
        {
            if (source == "ordinary")
            {
                // An ordinary source whose observed attributes are zero (a Windows file without attributes): the input keeps 0.
                payload = "zero!"u8.ToArray();
                var observed = new ArchiveFileObservation(new ArchiveObjectVersion("ordinary", payload.Length, Hash(payload)), "parent",
                    "zero.txt", new string('A', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.LinuxOriginUrl),
                    new ArchiveTimestamp(1700000000, 0), 0x1a4) { DosAttributes = 0 };
                var key = new ArchiveMemberKey(reviewed.Assessment.CatalogRevision, member.Name, member.Type, member.Occurrence);
                plan = ArchiveCabTransformPlan.Create(Lane.Preserve, reviewed.Assessment, [observed.Input(1)],
                    [new ArchiveTransformEdit(ArchiveChangeKind.Replace, key, inputId: 1)], [], ct);
                Assert.Equal(0, Assert.Single(plan.Inputs.Values).DosAttributes);
            }
            else
            {
                // An F4 copy: path-backed in a version-2 session, a sealed native snapshot in a version-3 session.
                bool native = source == "version 3";
                payload = "edited member"u8.ToArray();
                var files = new UnixFileOperations();
                string sessions = Path.Combine(lane.Root, "sessions");
                var store = native ? new EditSessionStore(sessions, files, UnixEditDirectoryLease.OpenRoot) : new EditSessionStore(sessions, files);
                var record = store.CreateArchive(new EditSource(reviewed, member, "hello"u8.ToArray(),
                    native ? store.Root : null, files), member.Name, ct);
                Assert.Equal(native ? EditSessionRecord.NativeStorageVersion : EditSessionRecord.CurrentVersion, record.Version);
                File.WriteAllBytes(record.WorkingPath, payload);
                copy = store.PrepareCommit(record, lane.Root, ct);
                Assert.Equal(native, copy.Native is not null);
                commit = EditSessionStore.CommitArchivePlan(record, reviewed, copy, acceptRebase: false);
                // The capture projects the copy's attributes to null; the planner then keeps the member's old three bits.
                owned = Lane.Prepare(commit, reviewed.Assessment, out var review);
                Assert.Null(Assert.Single(Assert.IsType<ArchiveCapturedSelection>(owned).Inputs.Inputs).DosAttributes);
                plan = Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(true, true, ct, true, new(true, true)));
                Assert.Null(Assert.Single(plan.Inputs.Values).DosAttributes);
            }

            // The planner's member, the aliased request on the wire, and the worker's CFFILE all carry the projection.
            ushort expected = source == "ordinary" ? (ushort)0x40 : (ushort)0x67;
            int? projected = source == "ordinary" ? 0 : null;
            Assert.Equal(expected, ArchiveCabMetadata.Decode(Assert.Single(plan.Expected.Members, item => item.Name == "m.txt").Metadata, "m.txt").Attribs);
            var invocation = ArchiveTransformWire.Prepare(plan, ct);
            Assert.Equal(projected, Assert.Single(invocation.Request.Inputs.Values).DosAttributes);
            using var wire = new MemoryStream();
            var nonce = Guid.NewGuid();
            ArchiveTransformWire.WriteRequest(new(new ArchiveWorkerProtocol(nonce, ArchiveWritePolicy.MaxWorkerWireBytes), wire, writing: true),
                invocation.Request, ct);
            wire.Position = 0;
            var received = ArchiveTransformWire.ReadRequest(new(new ArchiveWorkerProtocol(nonce, ArchiveWritePolicy.MaxWorkerWireBytes), wire,
                writing: false), ct);
            Assert.Equal(projected, Assert.Single(received.Inputs.Values).DosAttributes);
            using var stage = new MemoryStream();
            CabRewriteEngine.Rebuild(new MemoryStream(cabinet, writable: false), reviewed.Assessment.CatalogRevision, received.Profile, stage,
                received.Edits, received.Additions, received.Inputs.Values.ToArray(), _ => new MemoryStream(payload, writable: false), ct);
            var written = CabNativeJobCases.CabFileAttributes(stage.ToArray());
            Assert.Equal(expected, written["m.txt"]);
            Assert.Equal((ushort)0x21, written["n.txt"]);
        }
        finally { owned?.Dispose(); }

        if (commit is null) return;
        // The commit job itself publishes the same CFFILE: the two edit copies keep the member's three old bits.
        Job job;
        using (copy) job = await lane.Run(commit);
        Assert.True(job.State == JobState.Completed, job.State + ": " + string.Join(" | ", job.Issues.Select(issue => issue.Message)));
        Assert.Empty(lane.Decisions);
        var published = CabNativeJobCases.CabFileAttributes(File.ReadAllBytes(path));
        Assert.Equal((ushort)0x67, published["m.txt"]);
        Assert.Equal((ushort)0x21, published["n.txt"]);
    }

    /// <summary>The paths that <paramref name="job"/> journaled for deletion before removing a source of its move.</summary>
    private static string[] MoveDeleteIntents(Lane lane, Job job) => JobJournal.ReadAll(lane.JournalOf(job))
        .Where(record => record.Type == "intent" && record.Get("op") == MoveDeleteIntent).Select(record => record.Get("path")!).ToArray();

    /// <summary>The source of an F4 edit of <c>m.txt</c>: a native-storage root for version 3, path identities for version 2.</summary>
    private sealed class EditSource(ArchiveTargetReview target, ArchiveManifestMember member, byte[] bytes, string? nativeRoot,
        UnixFileOperations files) : IArchiveEditSource
    {
        public ArchiveTargetReview Target => target;
        public ArchiveManifestMember Member => member;
        public IContentSource OpenContent(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return new MemoryContentSource(member.Name, bytes);
        }
        public void ReviewSource(CancellationToken ct) => ct.ThrowIfCancellationRequested();
        public string WorkingIdentity(SafeFileHandle handle)
        {
            if (nativeRoot is null) return files.GetOpenedFileIdentity(handle)!;
            using var owner = UnixEditDirectoryLease.OpenRoot(nativeRoot, false, default);
            return owner.Identify(handle);
        }
        public void PreserveOrigin(FileStream workingFile, EditDirectoryLease? folder, string workingPath, CancellationToken ct) =>
            ct.ThrowIfCancellationRequested();
    }
}
