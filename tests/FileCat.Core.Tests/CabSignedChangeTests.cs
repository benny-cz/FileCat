using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Tests;
using Microsoft.Win32.SafeHandles;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;
using Lane = FileCat.Core.Tests.CabJobLane;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.6 <c>CabSignedChangeTests</c>: <c>S:structural</c> written to disk and changed through the production Unix
/// job backend with a recording decision handler (<see cref="CabJobLane"/>); the preparation guard and the planner's
/// signature bit also on their own. The expected texts are those of UI_TEXT.md, read through <c>CabUiText</c>.
/// </summary>
public sealed class CabSignedChangeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string SignatureClass = "archive-cab-signature-";
    private const string ChangedText =
        "The archive changed while this update was being prepared. Your changes were not saved. Refresh and review the update again.";

    [Theory]
    [InlineData("pinned")]
    [InlineData("F5")]
    [InlineData("F6")]
    [InlineData("F4")]
    [InlineData("F2")]
    [InlineData("F8")]
    [InlineData("Pack")]
    public async Task Preparation_of_a_signed_cabinet_without_the_consent_is_refused_before_anything_is_created(string path)
    {
        Lane.Native();
        using var lane = new Lane();
        byte[] signed = CabFixtures.Signed();
        if (path == "pinned")
        {
            await PinnedPreparation(lane, signed);
            return;
        }
        var (target, reviewed) = await lane.Review("signed.cab", signed);

        // A scripted assessment that clears the signed feature of the pinned cabinet is refused before any question.
        lane.ScriptedAssessment = nonce => new ArchiveAssessmentClientTests.Scripted(ClearedSignature(nonce, signed));
        var (plan, owned, incoming) = Submission(lane, path, reviewed, "scripted");
        Job job;
        using (owned) job = await lane.Run(plan);
        Assert.Equal(JobState.Failed, job.State);
        var issue = Assert.Single(job.Issues);
        Assert.Equal("FileCat stopped processing this archive safely. No replacement was published.", issue.Message);
        Assert.Equal("The CAB worker's manifest or witness disagrees with the retained physical cabinet.", issue.Details);
        Assert.Empty(lane.Decisions);
        NothingCreated(lane, job, target, signed, incoming);

        // Through the actual assessment the job asks CAB-RV-01; without the consent it ends before anything is created.
        lane.ScriptedAssessment = null;
        lane.ClearWorkers();
        (plan, owned, incoming) = Submission(lane, path, reviewed, "declined");
        using (owned) job = await lane.Run(plan);
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Equal(SignatureClass + Lane.Hash(signed), Assert.Single(lane.Decisions).ConfirmClass);
        NothingCreated(lane, job, target, signed, incoming);
    }

    [Fact]
    public async Task Planning_a_signed_cabinet_needs_no_consent()
    {
        Lane.Native();
        using var lane = new Lane();
        byte[] signed = CabFixtures.Signed();
        // The two dry runs of ArchiveTargetReview: the review itself, and the member-only review of F2 and F8.
        var (path, reviewed) = await lane.Review("signed.cab", signed);
        Assert.True(ArchiveCabFeatures.CarriesSignature(reviewed.Assessment.Manifest.Features));
        Assert.Single(reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Delete, "b.txt")], Ct).Changes);
        Assert.Single(reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Rename, "b.txt", NewMemberPath: "c.txt")], Ct).Changes);

        // CreatePlan, CreateSelectedPlan and CabFacts, without any CAB consent.
        string added = lane.Write("in/new.txt", "new"u8.ToArray());
        var request = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added),
            new ArchiveChange(ArchiveChangeKind.Delete, "b.txt")]);
        using (Lane.Prepare(request, reviewed.Assessment, out var review))
        {
            var plan = Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(false, true, Ct));
            Assert.True(plan.RemovesSignature);
            Assert.True(plan.Facts.RemovesSignature);
            Assert.True(Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(false, true, Ct)).RemovesSignature);
        }
        using (Lane.Prepare(request with { AddConflictPolicy = ArchiveAddConflictPolicy.Skip }, reviewed.Assessment, out var review))
        {
            using (var selected = review.CreateSelectedPlan(false, true, Ct))
            {
                var plan = Assert.IsType<ArchiveCabTransformPlan>(selected.Plan);
                Assert.True(plan.RemovesSignature);
                Assert.True(plan.Facts.RemovesSignature);
            }
            Assert.True(Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(true, false, Ct)).RemovesSignature);
        }
        Assert.Empty(lane.Decisions);
        Assert.Empty(lane.Workers);
        Assert.Equal(signed, File.ReadAllBytes(path));
    }

    [Fact]
    public void RemovesSignature_follows_the_signature_bit_of_the_source()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var input = new ArchiveTransformInput(1, 3, Lane.Hash("new"u8), new ArchiveTimestamp(1700000000, 0));
        ArchiveTransformAddition[] addition = [new("added.txt", ArchiveMemberType.File, 1)];
        foreach (var (bytes, signed) in new[] { (CabFixtures.Signed(), true), (CabFixtures.B1().Build(), false) })
        {
            var source = Source(bytes, profile, Ct);
            Assert.Equal(signed, ArchiveCabFeatures.CarriesSignature(source.Manifest.Features));
            foreach (var plan in new[] { ArchiveCabTransformPlan.Create(profile, source, [], [], [], Ct),
                ArchiveCabTransformPlan.Create(profile, source, [input], [], addition, Ct) })
            {
                Assert.Equal(signed, plan.RemovesSignature);
                Assert.Equal(signed, plan.Facts.RemovesSignature);
            }
        }
        var created = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null, [input], [], addition, Ct);
        Assert.False(created.RemovesSignature);
        Assert.False(created.Facts.RemovesSignature);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("replace")]
    [InlineData("rename")]
    [InlineData("delete")]
    [InlineData("edit commit")]
    [InlineData("Pack onto")]
    public async Task With_the_consent_each_operation_gives_an_unsigned_cabinet(string operation)
    {
        Lane.Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        byte[] signed = CabFixtures.Signed();
        var (path, reviewed) = await lane.Review("signed.cab", signed);
        string incoming = lane.Write("in/incoming.txt", "incoming after consent"u8.ToArray());
        IDisposable? owned = null;
        ArchivePlan plan;
        switch (operation)
        {
            case "add":
                plan = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", incoming)]) with
                    { AddConflictPolicy = ArchiveAddConflictPolicy.Ask };
                break;
            case "replace":
                plan = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "a.txt", incoming)]) with
                    { AddConflictPolicy = ArchiveAddConflictPolicy.Replace };
                break;
            case "rename":
                plan = reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Rename, "b.txt", NewMemberPath: "renamed.txt")], Ct);
                break;
            case "delete":
                plan = reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Delete, "b.txt")], Ct);
                break;
            case "edit commit":
                (plan, var copy) = Commit(lane, StartEdit(lane, reviewed, "edit"), reviewed, acceptRebase: false);
                owned = copy;
                break;
            case "Pack onto":
                plan = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "packed.txt", incoming)]) with
                    { AddConflictPolicy = ArchiveAddConflictPolicy.Ask };
                break;
            default: throw new ArgumentOutOfRangeException(nameof(operation));
        }
        Job job;
        using (owned) job = await lane.Run(plan);
        Assert.True(job.State == JobState.Completed, job.State + ": " + string.Join(" | ", job.Issues.Select(issue => issue.Message)));
        Assert.Equal(SignatureClass + Lane.Hash(signed),
            Assert.Single(lane.Decisions, decision => decision.ConfirmClass.StartsWith(SignatureClass, StringComparison.Ordinal)).ConfirmClass);

        // flags 0, so no reserve fields and no set fields; the folder table follows the fixed header; nothing after cbCabinet.
        byte[] output = File.ReadAllBytes(path);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(30)));
        Assert.Equal(output.Length, BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(8)));
        int folders = BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(26));
        Assert.Equal(36 + 8 * folders, BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(16)));
        var fresh = await lane.Assessor.AssessAsync(new(Lane.Preserve, output.Length, Lane.Hash(output)),
            () => new MemoryStream(output, false), Ct);
        Assert.False(ArchiveCabFeatures.CarriesSignature(fresh.Manifest.Features));
        string[] expected = operation switch
        {
            "add" => ["a.txt", "b.txt", "new.txt"],
            "rename" => ["a.txt", "renamed.txt"],
            "delete" => ["a.txt"],
            "Pack onto" => ["a.txt", "b.txt", "packed.txt"],
            _ => ["a.txt", "b.txt"],
        };
        Assert.Equal(expected, fresh.Manifest.Members.Select(member => member.Name).Order(StringComparer.Ordinal));
        if (operation == "replace")
            Assert.Equal(Lane.Hash("incoming after consent"u8), Assert.Single(fresh.Manifest.Members, member => member.Name == "a.txt").Sha256);
        if (operation == "edit commit")
            Assert.Equal(Lane.Hash("edited member"u8), Assert.Single(fresh.Manifest.Members, member => member.Name == "b.txt").Sha256);
    }

    [Fact]
    public async Task The_question_is_CAB_RV_01_a_decision_of_its_own_asked_before_the_combined_review()
    {
        Lane.Native();
        using var lane = new Lane();
        byte[] signed = CabFixtures.Signed();
        string revision = Lane.Hash(signed);
        // A name that the question escapes and shortens; declined, the job ends at the question.
        string leaf = "Setup ‮exe.cab " + new string('n', 90) + ".cab";
        var (path, reviewed) = await lane.Review(leaf, signed);
        Assert.Equal(revision, reviewed.Assessment.CatalogRevision);
        var job = await lane.Run(reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Delete, "b.txt")], Ct));
        Assert.Equal(JobState.Canceled, job.State);
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal(CabUiText.Title("CAB-RV-01"), asked.Title);
        Assert.NotEqual(leaf, CabTexts.ShortName(leaf));
        Assert.Equal(CabUiText.Fill("CAB-RV-01", [new("archive", CabTexts.ShortName(leaf))]), asked.Message);
        Assert.DoesNotContain('‮', asked.Message);
        Assert.Equal(path, asked.Path);
        Assert.Equal(SignatureClass + revision, asked.ConfirmClass);
        Assert.Equal([DecisionAction.CancelJob, DecisionAction.Proceed], asked.Actions);
        Assert.Equal(DecisionAction.CancelJob, asked.InitialAction);
        Assert.Equal(CabUiText.Action("CAB-RV-01"), asked.ProceedLabel);
        Assert.False(asked.OffersApplyToAll);
        Assert.Equal(signed, File.ReadAllBytes(path));

        // It arrives after the conflict review and before the combined decision.
        lane.Decisions.Clear();
        (path, reviewed) = await lane.Review("ordered.cab", signed);
        string replacement = lane.Write("in1/a.txt", "replacement"u8.ToArray());
        string old = lane.Write("in1/old.txt", "old"u8.ToArray(), new DateTime(1975, 6, 1, 12, 0, 0, DateTimeKind.Local).ToUniversalTime());
        string empty = lane.Folder("in1/empty");
        lane.Answer = request => request.ConfirmClass.StartsWith("archive-review-", StringComparison.Ordinal)
            ? DecisionAction.CancelJob : DecisionAction.Proceed;
        job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "a.txt", replacement),
            new ArchiveChange(ArchiveChangeKind.AddFile, "old.txt", old), new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty)]) with
            { AddConflictPolicy = ArchiveAddConflictPolicy.Ask });
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Equal(["archive-add-conflicts-" + revision, SignatureClass + revision, "archive-review-" + revision],
            lane.Decisions.Select(decision => decision.ConfirmClass));
        Assert.Equal(Question("ordered.cab"), lane.Decisions[1].Message);
        Assert.Equal(string.Join("\n", "• " + CabUiText.Text("CAB-RV-02", 1), "• " + CabUiText.Text("CAB-RV-05", 1),
            ArchiveJobReviewText.Samples(["empty"])), lane.Decisions[2].Message);
        Assert.Equal(signed, File.ReadAllBytes(path));

        // With directories without files in the same job it stays a decision of its own and is asked first.
        lane.Decisions.Clear();
        (path, reviewed) = await lane.Review("omitting.cab", signed);
        string added = lane.Write("in2/new.txt", "new"u8.ToArray());
        string none = lane.Folder("in2/none");
        lane.Answer = request => request.ConfirmClass.StartsWith(SignatureClass, StringComparison.Ordinal)
            ? DecisionAction.Proceed : DecisionAction.CancelJob;
        job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "none", none)]));
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Equal([SignatureClass + revision, "archive-cab-directories-" + revision], lane.Decisions.Select(decision => decision.ConfirmClass));
        Assert.Equal(Question("omitting.cab"), lane.Decisions[0].Message);
        Assert.Equal(CabUiText.Text("CAB-RV-02", 1) + "\n" + ArchiveJobReviewText.Samples(["none"]), lane.Decisions[1].Message);
        Assert.Equal(signed, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Declining_cancels_the_job_and_changes_nothing()
    {
        Lane.Native();
        using var lane = new Lane();
        byte[] signed = CabFixtures.Signed();
        var (path, reviewed) = await lane.Review("signed.cab", signed);
        // The job would also ask the combined decision: one of its directories holds no file.
        string added = lane.Write("in/new.txt", "new"u8.ToArray());
        string none = lane.Folder("in/none");
        var job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "none", none)], moveSources: true));
        Assert.Equal(JobState.Canceled, job.State);
        Assert.StartsWith(SignatureClass, Assert.Single(lane.Decisions).ConfirmClass, StringComparison.Ordinal);
        Assert.Equal(signed, File.ReadAllBytes(path));
        // No stage, journal record or sidecar remains, and no source of the move was touched.
        Assert.Equal([Lane.AssessRole], lane.Workers);
        Assert.Empty(Lane.PrivateDirectories(lane.Root));
        Assert.Equal(0, lane.TransactionsOf(job));
        Assert.Empty(JournalRecovery.Scan(lane.Journals, keepFinished: 0, maxAge: TimeSpan.Zero));
        Assert.True(File.Exists(added));
        Assert.True(Directory.Exists(none));
    }

    [Fact]
    public async Task The_question_is_asked_for_the_bytes_just_assessed()
    {
        Lane.Native();
        using var lane = new Lane();
        byte[] signed = CabFixtures.Signed(), other = OtherSigned();
        var delete = new ArchiveChange(ArchiveChangeKind.Delete, "b.txt");
        // A job ahead holds its question (a directory without files), so that the next archive job waits for it.
        string one = lane.Write("ahead/one.txt", "one"u8.ToArray());
        string empty = lane.Folder("ahead/empty");
        var (_, ahead) = await lane.Review("ahead.cab", CabFixtures.B1().Build());
        lane.Answer = request => request.ConfirmClass.StartsWith("archive-cab-directories-", StringComparison.Ordinal)
            ? null : DecisionAction.CancelJob;
        async Task<(Job Job, PendingDecision Question)> Hold()
        {
            var job = lane.Submit(ahead.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "one.txt", one),
                new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty)]));
            return (job, await lane.NextHeld());
        }

        // A job queued behind another asks when it runs.
        var (path, reviewed) = await lane.Review("queued.cab", signed);
        var first = await Hold();
        var queued = lane.Submit(reviewed.ReviewMemberChanges([delete], Ct));
        Assert.Equal(JobState.Queued, queued.State);
        Assert.EndsWith("archive changes are made one at a time", queued.WaitReason, StringComparison.Ordinal);
        Assert.DoesNotContain(lane.Decisions, decision => decision.ConfirmClass.StartsWith(SignatureClass, StringComparison.Ordinal));
        first.Question.Resolve(new Decision(DecisionAction.CancelJob));
        await Lane.Wait(first.Job);
        await Lane.Wait(queued);
        Assert.Equal(JobState.Canceled, queued.State);
        Assert.Equal(SignatureClass + Lane.Hash(signed),
            Assert.Single(lane.Decisions, decision => decision.ConfirmClass.StartsWith(SignatureClass, StringComparison.Ordinal)).ConfirmClass);

        // A job whose cabinet changed after it was queued stops with the existing refusal and asks nothing.
        lane.Decisions.Clear();
        lane.ClearWorkers();
        var second = await Hold();
        var stale = lane.Submit(reviewed.ReviewMemberChanges([delete], Ct));
        File.WriteAllBytes(path, other);
        second.Question.Resolve(new Decision(DecisionAction.CancelJob));
        await Lane.Wait(second.Job);
        await Lane.Wait(stale);
        Assert.Equal(JobState.Failed, stale.State);
        var refusal = Assert.Single(stale.Issues);
        Assert.Equal(ChangedText, refusal.Message);
        Assert.Equal("The archive's native identity, content, timestamp or security metadata changed after the queued review.", refusal.Details);
        Assert.Equal("archive-cab-directories-" + Lane.Hash(CabFixtures.B1().Build()), Assert.Single(lane.Decisions).ConfirmClass);
        Assert.Equal([Lane.AssessRole], lane.Workers); // the one of the job ahead
        Assert.Equal(other, File.ReadAllBytes(path));

        // Replaced by another signed cabinet after the answer, the cabinet is not published; a new job asks again.
        lane.Decisions.Clear();
        lane.ClearWorkers();
        (path, reviewed) = await lane.Review("answered.cab", signed);
        lane.Answer = _ => DecisionAction.Proceed;
        lane.Answered = request =>
        {
            if (request.ConfirmClass.StartsWith(SignatureClass, StringComparison.Ordinal)) File.WriteAllBytes(path, other);
        };
        var answered = await lane.Run(reviewed.ReviewMemberChanges([delete], Ct));
        lane.Answered = null;
        Assert.Equal(JobState.Failed, answered.State);
        Assert.Equal(ChangedText, Assert.Single(answered.Issues).Message);
        Assert.Equal(SignatureClass + Lane.Hash(signed), Assert.Single(lane.Decisions).ConfirmClass);
        Assert.Equal(other, File.ReadAllBytes(path));
        Assert.Equal([Lane.AssessRole], lane.Workers);
        Assert.Empty(Lane.PrivateDirectories(lane.Root));
        Assert.Equal(0, lane.TransactionsOf(answered));
        lane.Decisions.Clear();
        lane.Answer = _ => DecisionAction.CancelJob;
        var again = await lane.Run((await lane.Review(path)).ReviewMemberChanges([delete], Ct));
        Assert.Equal(JobState.Canceled, again.State);
        Assert.Equal(SignatureClass + Lane.Hash(other), Assert.Single(lane.Decisions).ConfirmClass);

        // The same when another signed cabinet takes the name after the answer: nothing is published, both are kept.
        lane.Decisions.Clear();
        lane.ClearWorkers();
        (path, reviewed) = await lane.Review("renamed.cab", signed);
        string aside = Path.Combine(lane.Root, "renamed-original.cab");
        lane.Answer = _ => DecisionAction.Proceed;
        lane.Answered = request =>
        {
            if (!request.ConfirmClass.StartsWith(SignatureClass, StringComparison.Ordinal)) return;
            File.Move(path, aside);
            File.WriteAllBytes(path, other);
        };
        var renamed = await lane.Run(reviewed.ReviewMemberChanges([delete], Ct));
        lane.Answered = null;
        Assert.Equal(JobState.Failed, renamed.State);
        // NeedsReview, the rule of every format: the name identifies a different object, and both are kept.
        var different = Assert.Single(renamed.Issues);
        Assert.Equal(IssueSeverity.Error, different.Severity);
        Assert.Equal("FileCat could not confirm which version is now at the archive path. Both available versions were kept. " +
            "Review these files before continuing.", different.Message);
        Assert.Equal("The archive name identifies a different object; retain both objects.", different.Details);
        Assert.Equal(other, File.ReadAllBytes(path));
        Assert.Equal(signed, File.ReadAllBytes(aside));
        Assert.Equal([Lane.AssessRole], lane.Workers);
        Assert.Empty(Lane.PrivateDirectories(lane.Root));
        Assert.Equal(0, lane.TransactionsOf(renamed));
        lane.Answer = _ => DecisionAction.CancelJob;

        // An F4 commit asks at commit: nothing when the edit starts, then for the cabinet as it is when the edit is committed.
        lane.Decisions.Clear();
        (path, reviewed) = await lane.Review("edited.cab", signed);
        var session = StartEdit(lane, reviewed, "edit");
        Assert.Empty(lane.Decisions);
        File.WriteAllBytes(path, other); // b.txt stays the same member, so the commit is rebased onto the new bytes
        var (commit, copy) = Commit(lane, session, await lane.Review(path), acceptRebase: true);
        Job committed;
        using (copy) committed = await lane.Run(commit);
        Assert.Equal(JobState.Canceled, committed.State);
        Assert.Equal(SignatureClass + Lane.Hash(other), Assert.Single(lane.Decisions).ConfirmClass);
        Assert.Equal(other, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task The_answer_is_never_stored()
    {
        Lane.Native();
        using var lane = new Lane();
        // The settings file as the application keeps it: the jobs below leave it as it is.
        string settings = Path.Combine(lane.Folder("settings"), "settings.json");
        JsonFileStore.Save(settings, new AppSettings(), StateJsonContext.Default.AppSettings);
        byte[] settingsBefore = File.ReadAllBytes(settings);
        byte[] signed = CabFixtures.Signed();
        string question = SignatureClass + Lane.Hash(signed);

        // A job that was given the consent and is interrupted before it saves.
        var (path, reviewed) = await lane.Review("signed.cab", signed);
        var plan = reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Delete, "b.txt")], Ct);
        lane.Answer = _ => DecisionAction.Proceed;
        var interrupted = await lane.RunCanceledAt(plan, Lane.TransformRole);
        Assert.Equal(JobState.Canceled, interrupted.State);
        Assert.Contains(Lane.TransformRole, lane.Workers);
        Assert.Equal(question, Assert.Single(lane.Decisions).ConfirmClass);
        Assert.Equal(signed, File.ReadAllBytes(path));

        // An edit commit that was given the consent and published.
        var (_, edited) = await lane.Review("edited.cab", signed);
        var session = StartEdit(lane, edited, "kept");
        var (commit, copy) = Commit(lane, session, edited, acceptRebase: false);
        Job committed;
        using (copy) committed = await lane.Run(commit);
        Assert.True(committed.State == JobState.Completed, committed.State + ": " + string.Join(" | ", committed.Issues.Select(issue => issue.Message)));

        // Neither the journal folder nor the edit session's record nor the settings file holds the question or a consent.
        string[] stored = [.. Directory.GetFiles(lane.Journals, "*", SearchOption.AllDirectories),
            .. Directory.GetFiles(session.Store.Root, "*", SearchOption.AllDirectories), settings];
        Assert.Contains(stored, file => Path.GetFileName(file) == "session.json");
        foreach (string file in stored)
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain(SignatureClass, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CabUiText.Action("CAB-RV-01"), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("signature", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("consent", text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(settingsBefore, File.ReadAllBytes(settings));

        // After a simulated restart the interrupted job, run again, asks again.
        lane.Restart();
        lane.Decisions.Clear();
        lane.Answer = _ => DecisionAction.CancelJob;
        var resumed = await lane.Run(plan);
        Assert.Equal(JobState.Canceled, resumed.State);
        Assert.Equal(question, Assert.Single(lane.Decisions).ConfirmClass);
        Assert.Equal(signed, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("add")]
    [InlineData("delete")]
    public async Task An_unsigned_cabinet_is_not_asked(string operation)
    {
        Lane.Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        byte[] b1 = CabFixtures.B1().Build();
        var (path, reviewed) = await lane.Review("b1.cab", b1);
        Assert.False(ArchiveCabFeatures.CarriesSignature(reviewed.Assessment.Manifest.Features));
        string added = lane.Write("in/new.txt", "new"u8.ToArray());
        var plan = operation == "add"
            ? reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added)]) with { AddConflictPolicy = ArchiveAddConflictPolicy.Ask }
            : reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Delete, "m/two.txt")], Ct);
        var job = await lane.Run(plan);
        Assert.Equal(JobState.Completed, job.State);
        Assert.DoesNotContain(lane.Decisions, decision => decision.ConfirmClass.StartsWith(SignatureClass, StringComparison.Ordinal) ||
            decision.Title == CabUiText.Title("CAB-RV-01"));
        Assert.NotEqual(b1, File.ReadAllBytes(path));
    }

    /// <summary>
    /// <c>ArchiveJournaledContainerPreparation.PrepareAsync</c> on a pinned <c>S:structural</c> in native Unix storage: a
    /// missing grant, a grant for another native identity with identical bytes and a grant for the old revision are
    /// refused with CAB-RV-G1 before any stage, journal record or sidecar; the grant for the exact baseline prepares.
    /// </summary>
    private static async Task PinnedPreparation(Lane lane, byte[] signed)
    {
        string folder = lane.Folder("pinned");
        string path = Path.Combine(folder, "signed.cab");
        byte[] older = OtherSigned();
        Payload(path, older);
        ArchiveFileObservation previous;
        using (var before = UnixArchiveDirectory.Open(folder))
        using (var file = before.OpenSource("signed.cab")) previous = ((IArchiveRetainedFile)file).Observe(Ct);
        Payload(path, signed); // the same native file, now with the bytes the job assessed
        Payload(Path.Combine(folder, "copy.cab"), signed);
        using var directory = UnixArchiveDirectory.Open(folder);
        using var pinned = directory.OpenSource("signed.cab");
        using var copy = directory.OpenSource("copy.cab");
        var observation = ((IArchiveRetainedFile)pinned).Observe(Ct);
        var other = ((IArchiveRetainedFile)copy).Observe(Ct);
        Assert.Equal(previous.Version.Identity, observation.Version.Identity);
        Assert.Equal((observation.Version.Length, observation.Version.Sha256), (other.Version.Length, other.Version.Sha256));
        Assert.NotEqual(observation.Version.Identity, other.Version.Identity);
        var source = await lane.Assessor.AssessAsync(new(Lane.Preserve, signed.Length, Lane.Hash(signed)),
            () => new MemoryStream(signed, false), Ct);
        var plan = ArchiveCabTransformPlan.Create(Lane.Preserve, source, [], [], [], Ct);
        Assert.True(plan.RemovesSignature);
        using var journal = Journal(lane.Root, path, Lane.Preserve);
        int reserved = 0, created = 0;
        var roles = new List<string>();
        IArchiveWorkerProcess Start(Guid nonce, string role) { lock (roles) roles.Add(role); return Child.Start(nonce, role); }
        Task<ArchivePreparedContainer<UnixArchiveFile>> Prepare(ArchiveCabSignatureGrant? grant) =>
            ArchiveJournaledContainerPreparation.PrepareAsync(journal, path, plan, new(pinned, observation),
                new Dictionary<int, ArchiveRetainedBinding>(),
                (nonce, kind, maximum) => { reserved++; return directory.ReserveArtifact(nonce, (UnixArchiveArtifactKind)kind, maximum); },
                reservation => { created++; return directory.CreateArtifact(reservation); },
                new((nonce, _) => Start(nonce, Lane.TransformRole), protocolVersion: 2),
                new((nonce, _) => Start(nonce, Lane.VerifyRole), protocolVersion: 2), Ct, signatureGrant: grant);

        foreach (var grant in new ArchiveCabSignatureGrant?[]
                 { null, new(other, source.CatalogRevision), new(previous, previous.Version.Sha256) })
        {
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => Prepare(grant));
            Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
            Assert.Equal(CabUiText.Text("CAB-RV-G1"), error.Message);
            Assert.Equal("CAB-RV-G1", error.Data[CabTexts.RefusalIdKey]);
            Assert.Equal(0, reserved);
            Assert.Equal(0, created);
            Assert.Empty(roles);
            Assert.Empty(JournalRecovery.ReadArchiveTransactions(journal.Path).Transactions);
            Assert.Equal(["copy.cab", "signed.cab"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }

        using (var prepared = await Prepare(new(observation, source.CatalogRevision)))
        {
            byte[] stage = File.ReadAllBytes(prepared.Facts.StagePath);
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(stage.AsSpan(30)));
            Assert.NotEqual(0, reserved);
            Assert.Equal([Lane.TransformRole, Lane.VerifyRole], roles);
        }
        Assert.Equal(signed, File.ReadAllBytes(path));
    }

    /// <summary>
    /// The plan that <paramref name="surface"/> submits for <paramref name="reviewed"/>, built as the application builds it:
    /// F5 and F6 into the cabinet and Pack onto it with the conflict policy Ask, F2 and F8 through the member-only review,
    /// and F4 through an edit session's commit. Returns the commit copy to dispose and the incoming file, if any.
    /// </summary>
    private static (ArchivePlan Plan, IDisposable? Owned, string? Incoming) Submission(Lane lane, string surface,
        ArchiveTargetReview reviewed, string tag)
    {
        string incoming = lane.Write(tag + "/incoming.txt", "incoming"u8.ToArray());
        var add = new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", incoming);
        switch (surface)
        {
            case "F5":
            case "Pack":
                return (reviewed.CreatePlan([add]) with { AddConflictPolicy = ArchiveAddConflictPolicy.Ask }, null, incoming);
            case "F6":
                return (reviewed.CreatePlan([add], moveSources: true) with { AddConflictPolicy = ArchiveAddConflictPolicy.Ask }, null, incoming);
            case "F2":
                return (reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Rename, "b.txt", NewMemberPath: "renamed.txt")], Ct),
                    null, null);
            case "F8":
                return (reviewed.ReviewMemberChanges([new ArchiveChange(ArchiveChangeKind.Delete, "b.txt")], Ct), null, null);
            case "F4":
                var (plan, copy) = Commit(lane, StartEdit(lane, reviewed, tag), reviewed, acceptRebase: false);
                return (plan, copy, null);
            default: throw new ArgumentOutOfRangeException(nameof(surface));
        }
    }

    private static void NothingCreated(Lane lane, Job job, string path, byte[] bytes, string? incoming)
    {
        Assert.Equal([Lane.AssessRole], lane.Workers);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(Lane.PrivateDirectories(Path.GetDirectoryName(path)!));
        Assert.Equal(0, lane.TransactionsOf(job));
        if (incoming is not null) Assert.True(File.Exists(incoming));
    }

    private static string Question(string leaf) => CabUiText.Fill("CAB-RV-01", [new("archive", leaf)]);

    private sealed record EditSession(EditSessionStore Store, EditSessionRecord Record);

    /// <summary>F4 on <c>b.txt</c>: an edit session in native private storage, as the application starts it, then edited.</summary>
    private static EditSession StartEdit(Lane lane, ArchiveTargetReview reviewed, string tag)
    {
        var store = new EditSessionStore(Path.Combine(lane.Root, "sessions-" + tag), new UnixFileOperations(), UnixEditDirectoryLease.OpenRoot);
        var record = store.CreateArchive(new EditSource(reviewed, "b.txt", "bravo"u8.ToArray(), store.Root), "b.txt", Ct);
        File.WriteAllBytes(record.WorkingPath, "edited member"u8.ToArray());
        return new(store, record);
    }

    /// <summary>The commit the application submits: its plan on the cabinet as reviewed at commit, with the commit copy.</summary>
    private static (ArchivePlan Plan, EditCommitCopy Copy) Commit(Lane lane, EditSession session, ArchiveTargetReview reviewed,
        bool acceptRebase)
    {
        var copy = session.Store.PrepareCommit(session.Record, lane.Root, Ct);
        try { return (EditSessionStore.CommitArchivePlan(session.Record, reviewed, copy, acceptRebase), copy); }
        catch { copy.Dispose(); throw; }
    }

    private sealed class EditSource(ArchiveTargetReview target, string member, byte[] bytes, string root) : IArchiveEditSource
    {
        public ArchiveTargetReview Target => target;
        public ArchiveManifestMember Member => target.Assessment.Manifest.Members.Single(item => item.Name == member);
        public IContentSource OpenContent(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return new MemoryContentSource(member, bytes);
        }
        public void ReviewSource(CancellationToken ct) => ct.ThrowIfCancellationRequested();
        public string WorkingIdentity(SafeFileHandle handle)
        {
            using var owner = UnixEditDirectoryLease.OpenRoot(root, false, default);
            return owner.Identify(handle);
        }
        public void PreserveOrigin(FileStream workingFile, EditDirectoryLease? files, string workingPath, CancellationToken ct) =>
            ct.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// The output of an assessment worker that reports the pinned cabinet's members, catalog and folder witnesses truly,
    /// but with the signed feature cleared: the worker cannot suppress the consent by clearing its flag (plan §5.8.1).
    /// </summary>
    private static byte[] ClearedSignature(Guid nonce, byte[] cabinet)
    {
        string revision = Lane.Hash(cabinet);
        var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, writable: false), revision, Ct);
        var manifest = StrictCabCatalog.Manifest(Lane.Preserve, catalog, Ct);
        byte[] features = manifest.Features.ToArray();
        Assert.Equal(1, features[1]);
        features[1] = 0;
        var cleared = new ArchiveWriteManifest(Lane.Preserve, manifest.Members, features);
        using var output = new MemoryStream();
        var wire = new ArchiveWorkerProtocol(nonce, 1 << 20, ArchiveWorkerProtocol.SecretVersion);
        wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.HelloFor(false, ArchiveWorkerProtocol.SecretVersion));
        var records = new ArchiveWorkerRecords(wire, output, writing: true);
        records.Write(ArchiveControlRecord.Catalog, ArchiveAssessmentWire.Catalog(new(cleared, revision, cabinet.Length, revision)));
        foreach (var member in cleared.Members) records.Write(ArchiveControlRecord.Member, ArchiveAssessmentWire.Member(member));
        records.Write(ArchiveControlRecord.FolderWitnesses, ArchiveAssessmentWire.FolderWitnesses(catalog.Witnesses));
        wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(cleared.Digest));
        return output.ToArray();
    }

    /// <summary>A second signed cabinet of <c>S:structural</c>'s layout whose <c>a.txt</c> differs and whose <c>b.txt</c> is the same member.</summary>
    private static byte[] OtherSigned()
    {
        byte[] bytes = [.. CabFixtureInputs.Lines(40000, 0x46434299), .. "bravo"u8];
        return new CabTestBuilder().AddFolder(0, Block.Stored(bytes[..32768]), Block.Stored(bytes[32768..]))
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5).Sign(CabSignedFixture.Build).Build();
    }

    private static void Payload(string path, byte[] bytes)
    {
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, Lane.Ordinary);
        File.SetUnixFileMode(path, (UnixFileMode)0x1a4);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("foreign-observation")]
    [InlineData("stale-revision")]
    [InlineData("valid")]
    public async Task A_signed_preparation_requires_consent_for_its_exact_retained_source(string grantKind)
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "signed.cab");
        var ct = TestContext.Current.CancellationToken;
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var source = Source(CabFixtures.Signed(), profile, ct);
        var plan = ArchiveCabTransformPlan.Create(profile, source, [], [], [], ct);
        Assert.True(plan.RemovesSignature);
        var observation = Observation(path, source.CatalogRevision, source.SourceLength);
        var foreign = new ArchiveFileObservation(observation.Version, observation.ParentIdentity,
            observation.LeafName, new string('F', 64), observation.Origin,
            observation.MemberModified, observation.MemberMode);
        var grant = grantKind switch
        {
            "missing" => null,
            "foreign-observation" => new ArchiveCabSignatureGrant(foreign, source.CatalogRevision),
            "stale-revision" => new ArchiveCabSignatureGrant(observation, new string('E', 64)),
            _ => new ArchiveCabSignatureGrant(observation, source.CatalogRevision),
        };
        var retained = new RefusingFile();
        using var journal = Journal(temp.Path, path, profile);
        int reservations = 0;
        Task Prepare() => ArchiveJournaledContainerPreparation.PrepareAsync<UnixArchiveFile>(journal,
            path, plan, new(retained, observation), new Dictionary<int, ArchiveRetainedBinding>(),
            (_, _, _) => { reservations++; throw new InvalidOperationException("No stage may be reserved."); },
            _ => throw new InvalidOperationException("No stage may be created."),
            new((_, _) => throw new InvalidOperationException("No worker may start.")),
            new((_, _) => throw new InvalidOperationException("No verifier may start.")),
            ct, signatureGrant: grant);

        if (grantKind == "valid")
        {
            await Assert.ThrowsAsync<IOException>(Prepare);
            Assert.Equal(1, retained.Reviews);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(Prepare);
            Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
            Assert.Equal("This cabinet is digitally signed. Confirm the loss of its signature before it is changed.", error.Message); // CAB-RV-G1
            Assert.Equal("CAB-RV-G1", error.Data[CabTexts.RefusalIdKey]);
            Assert.Equal(0, retained.Reviews);
        }
        Assert.Equal(0, reservations);
        Assert.Empty(JournalRecovery.ReadArchiveTransactions(journal.Path).Transactions);
    }

    [Fact]
    public async Task An_unsigned_preparation_cannot_consume_a_signature_grant()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "unsigned.cab");
        var ct = TestContext.Current.CancellationToken;
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var source = Source(CabFixtures.B0().Build(), profile, ct);
        var plan = ArchiveCabTransformPlan.Create(profile, source, [], [], [], ct);
        Assert.False(plan.RemovesSignature);
        var observation = Observation(path, source.CatalogRevision, source.SourceLength);
        var retained = new RefusingFile();
        using var journal = Journal(temp.Path, path, profile);
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() =>
            ArchiveJournaledContainerPreparation.PrepareAsync<UnixArchiveFile>(journal, path, plan,
                new(retained, observation), new Dictionary<int, ArchiveRetainedBinding>(),
                (_, _, _) => throw new InvalidOperationException("No stage may be reserved."),
                _ => throw new InvalidOperationException("No stage may be created."),
                new((_, _) => throw new InvalidOperationException("No worker may start.")),
                new((_, _) => throw new InvalidOperationException("No verifier may start.")),
                ct, signatureGrant: new(observation, source.CatalogRevision)));
        Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        Assert.Equal(0, retained.Reviews);
        Assert.Empty(JournalRecovery.ReadArchiveTransactions(journal.Path).Transactions);
    }

    private static ArchiveAssessment Source(byte[] bytes, ArchiveWriteProfile profile, CancellationToken ct)
    {
        string revision = Convert.ToHexString(SHA256.HashData(bytes));
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, ct);
        return new(StrictCabCatalog.Manifest(profile, catalog, ct), revision, bytes.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
    }

    private static ArchiveFileObservation Observation(string path, string revision, long length) =>
        new(new ArchiveObjectVersion("retained", length, revision), "parent", Path.GetFileName(path),
            new string('A', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier),
            new ArchiveTimestamp(1700000000, 0), 0x1a4);

    private static JobJournal Journal(string root, string path, ArchiveWriteProfile profile) =>
        JobJournal.Create(Path.Combine(root, "journals"), new Job(new JobRequest
        {
            Kind = JobKind.ArchiveUpdate,
            Archive = new ArchivePlan(path, null, [], Profile: profile),
        }, LocalizedText.Rendered("signed CAB consent"), "signed", [], []));

    private sealed class RefusingFile : IArchiveRetainedFile
    {
        public string ObjectIdentity => "retained";
        internal int Reviews { get; private set; }
        public ArchiveFileObservation Observe(CancellationToken ct) => throw new InvalidOperationException();
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        {
            Reviews++;
            throw new IOException("The exact grant reached the retained-file review.");
        }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct) =>
            throw new InvalidOperationException();
    }
}
