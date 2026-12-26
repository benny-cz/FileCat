using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using Lane = FileCat.Core.Tests.CabJobLane;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.6 <c>CabReviewTests</c>: the CAB parts of a job's combined review, through
/// <see cref="ArchiveWorkflowReview"/> and the decisions of the production Unix job backend with a recording decision
/// handler. The numbers a question states are the planner's facts, taken after conflicts are resolved (plan §5.8.1).
/// The expected texts are written here from UI_TEXT.md, independently of the backend's builders.
/// </summary>
public sealed class CabReviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ArchiveWriteProfile Preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
    private static readonly ArchiveWriteProfile Stored = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
    private static readonly DateTime Ordinary = DateTime.UnixEpoch.AddSeconds(1700000000);
    private const string Explanation = " A CAB folder is a group of files compressed together.";
    private const string LeaveOut = "Leave out folders without files?", WithoutThem = "Continue without them";
    private const string AdjustTitle = "Store adjusted times?", AdjustLabel = "Store adjusted times";
    private const string ChangeTitle = "Review this cabinet change", ChangeLabel = "Continue";

    [Fact]
    public async Task A_selection_of_directories_without_files_is_refused_before_any_question()
    {
        Native();
        using var lane = new Lane();
        string empty = lane.Folder("empty");
        lane.Folder("empty/inner");
        string target = Path.Combine(lane.Root, "folders.cab");
        var job = await lane.Run(new(target, null, [new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty)], Profile: Stored));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains(CabUiText.Text("CAB-OP-09"), StringComparison.Ordinal));
        Assert.Empty(lane.Decisions);
        Assert.False(File.Exists(target));

        // The same refusal at the review: incoming holds no file and there is no edit.
        var request = new ArchivePlan(target, null, [new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty)], Profile: Stored);
        var error = Assert.Throws<ArchiveWriteException>(() => { using var owned = Prepare(request, null, out _); });
        Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        Assert.Equal(CabUiText.Text("CAB-OP-09"), ArchiveWriteMessages.Attached(error));
        Assert.Equal("CAB-OP-09", error.Data[CabTexts.RefusalIdKey]);

        // With one file among the additions the review returns and the job reaches its question about the folder.
        string file = lane.Write("one.txt", "1"u8.ToArray());
        request = new(target, null, [new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty), new ArchiveChange(ArchiveChangeKind.AddFile, "one.txt", file)],
            Profile: Stored);
        using (Prepare(request, null, out var accepted)) Assert.NotNull(accepted);
        job = await lane.Run(request);
        Assert.Equal(JobState.Canceled, job.State);
        Assert.StartsWith("archive-cab-directories-", Assert.Single(lane.Decisions).ConfirmClass, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Planner_refusals_surface_before_any_CAB_question()
    {
        Native();
        using var lane = new Lane();
        byte[] signed = CabFixtures.Signed();
        var (path, reviewed) = await lane.Review("signed.cab", signed);
        string longName = new string('n', 252) + ".txt";
        Assert.Equal(256, Encoding.UTF8.GetByteCount(longName));
        string source = lane.Write("source.txt", "x"u8.ToArray());
        string empty = lane.Folder("empty");
        var job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, longName, source),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty)]));
        Assert.Equal(JobState.Failed, job.State);
        string refusal = CabUiText.Fill("CAB-OP-02", [new("name", CabTexts.ShortName(longName)), new("count", 256)]);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains(refusal, StringComparison.Ordinal));
        Assert.Empty(lane.Decisions);
        Assert.Equal(signed, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task CabFacts_gives_the_facts_of_the_plan_and_keeps_nothing()
    {
        Native();
        using var lane = new Lane();
        var (_, reviewed) = await lane.Review("b1.cab", CabFixtures.B1().Build());
        string replacement = lane.Write("in/one.txt", "replacement"u8.ToArray(), Ordinary);
        string added = lane.Write("in/new.txt", "new file"u8.ToArray(), Ordinary);
        string fresh = lane.Folder("in/fresh");
        ArchiveChange[] changes =
        [
            new ArchiveChange(ArchiveChangeKind.AddFile, "s/one.txt", replacement), new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "fresh", fresh),
            new ArchiveChange(ArchiveChangeKind.Delete, "l/one.bin"), new ArchiveChange(ArchiveChangeKind.Delete, "l/two.bin"),
        ];
        var consents = new ArchiveCabConsents(true, true);

        // Not selected: the facts of CreatePlan, with the vanished directories the review fills in.
        using (Prepare(reviewed.CreatePlan(changes), reviewed.Assessment, out var review))
        {
            var facts = Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(false, true, Ct));
            var plan = Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(true, true, Ct, cab: consents));
            SameFacts(plan.Facts, facts, vanished: 1, ["l"]);
            Assert.Equal(1, facts.OmittedDirectories);
            // The captured grants stay usable for the job's own plan.
            SameFacts(Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(true, true, Ct, cab: consents)).Facts, facts, 1, ["l"]);
        }

        // Selected: the facts of CreateSelectedPlan; the temporary view is released, so the job can borrow again.
        var skip = reviewed.CreatePlan(changes) with { AddConflictPolicy = ArchiveAddConflictPolicy.Skip };
        using (Prepare(skip, reviewed.Assessment, out var review))
        {
            var facts = Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(true, false, Ct));
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var view = review.CreateSelectedPlan(false, true, Ct, cab: consents);
                Assert.True(view.HasChanges);
                SameFacts(Assert.IsType<ArchiveCabTransformPlan>(view.Plan).Facts, facts, 1, ["l"]);
            }
            // The policy skipped s/one.txt: nothing is compressed again, and new.txt forms the new CAB folder.
            Assert.Equal(0, facts.ReencodedFolders);
            Assert.Equal(8, facts.NewFolderBytes);
        }

        // A selection without a change: every incoming name exists and the policy skips it.
        var nothing = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "s/one.txt", replacement)])
            with { AddConflictPolicy = ArchiveAddConflictPolicy.Skip };
        using (Prepare(nothing, reviewed.Assessment, out var review))
        {
            Assert.Null(review.CabFacts(true, false, Ct));
            using var view = review.CreateSelectedPlan(false, true, Ct, cab: consents);
            Assert.False(view.HasChanges);
        }
    }

    [Fact]
    public async Task Directories_without_files_are_counted_listed_and_need_their_consent()
    {
        Native();
        using var lane = new Lane();
        string file = lane.Write("keep.txt", "keep"u8.ToArray(), Ordinary);
        string outer = lane.Folder("outer");
        lane.Folder("outer/inner");
        string full = lane.Folder("full");
        lane.Write("full/a.txt", "a"u8.ToArray(), Ordinary);

        // An empty directory inside an otherwise empty directory: {count} 2, asked alone.
        var job = await lane.Run(lane.Pack("two.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "keep.txt", file),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "outer", outer)));
        Assert.Equal(JobState.Canceled, job.State);
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal(LeaveOut, asked.Title);
        Assert.Equal(WithoutThem, asked.ProceedLabel);
        Assert.Equal(DecisionAction.CancelJob, asked.InitialAction);
        Assert.Equal("archive-cab-directories-" + job.Id.ToString("N"), asked.ConfirmClass);
        Assert.Equal(CabUiText.Fill("CAB-RV-02", [new("count", 2)]) + "\n" + ArchiveJobReviewText.Samples(["outer", "outer/inner"]),
            asked.Message);

        // A directory that holds a file gives no part.
        lane.Decisions.Clear();
        job = await lane.Run(lane.Pack("full.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFolder, "full", full)));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(lane.Decisions);

        // A move: CAB-RV-02m, in its form for one directory.
        lane.Decisions.Clear();
        string single = lane.Folder("single");
        job = await lane.Run(lane.Pack("move.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "keep.txt", file),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "single", single)) with { MoveSources = true });
        Assert.Equal(JobState.Canceled, job.State);
        asked = Assert.Single(lane.Decisions);
        Assert.Equal(CabUiText.Text("CAB-RV-02m", 1) + "\n" + ArchiveJobReviewText.Samples(["single"]), asked.Message);
        Assert.True(File.Exists(file));

        // 130 such directories: {count} 130 and 128 names.
        lane.Decisions.Clear();
        string many = lane.Folder("many");
        for (int i = 0; i < 129; i++) lane.Folder($"many/d{i:D3}");
        job = await lane.Run(lane.Pack("many.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "keep.txt", file),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "many", many)));
        asked = Assert.Single(lane.Decisions);
        string[] lines = asked.Message.Split('\n');
        Assert.Equal(CabUiText.Fill("CAB-RV-02", [new("count", 130)]), lines[0]);
        Assert.Equal(128, lines.Length - 1);

        // The guard is in CreatePlan and CreateSelectedPlan, after the planner returns.
        var request = lane.Pack("guard.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "keep.txt", file),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "single", single));
        using (Prepare(request, null, out var review))
        {
            foreach (var consent in new ArchiveCabConsents?[] { null, new(false, true) })
            {
                Guard("CAB-RV-G2", () => review.CreatePlan(false, true, Ct, cab: consent));
                Guard("CAB-RV-G2", () => review.CreateSelectedPlan(false, true, Ct, cab: consent));
            }
            Assert.Equal(1, Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(false, true, Ct, cab: new(true, false)))
                .Facts.OmittedDirectories);
            using var view = review.CreateSelectedPlan(false, true, Ct, cab: new(true, false));
            Assert.Equal(1, Assert.IsType<ArchiveCabTransformPlan>(view.Plan).Facts.OmittedDirectories);
        }
        using (Prepare(lane.Pack("plain.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "keep.txt", file)), null, out var review))
            Assert.Equal(0, Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(false, true, Ct)).Facts.OmittedDirectories);
    }

    [Fact]
    public async Task A_directory_under_whose_name_the_result_holds_a_file_is_not_omitted()
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;

        // F6 into B1 of an empty directory s together with new.txt: the result holds s/one.txt and s/two.txt.
        var (_, reviewed) = await lane.Review("move.cab", CabFixtures.B1().Build());
        string s = lane.Folder("in/s");
        string added = lane.Write("in/new.txt", "new"u8.ToArray(), Ordinary);
        var job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFolder, "s", s),
            new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added)], moveSources: true));
        Assert.True(job.State is JobState.Completed, job.State + ": " + string.Join(" | ", job.Issues.Select(i => i.Message)));
        Assert.Empty(lane.Decisions);
        Assert.False(Directory.Exists(s));
        Assert.False(File.Exists(added));
        Assert.DoesNotContain(job.Issues, issue => issue.Message.ToString().Contains("cabinet does not store it", StringComparison.Ordinal));

        // F5 with the policy Skip of m whose only file exists in the cabinet, with new.txt: the file is skipped.
        (_, reviewed) = await lane.Review("skip.cab", CabFixtures.B1().Build());
        string m = lane.Folder("other/m");
        lane.Write("other/m/one.txt", "existing name"u8.ToArray(), Ordinary);
        string second = lane.Write("other/new.txt", "new"u8.ToArray(), Ordinary);
        var request = reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFolder, "m", m), new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", second)])
            with { AddConflictPolicy = ArchiveAddConflictPolicy.Skip };
        using (Prepare(request, reviewed.Assessment, out var review))
            Assert.Equal(0, Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(true, false, Ct)).OmittedDirectories);
        job = await lane.Run(request);
        // A skipped name makes the job complete with issues (JobManager's final state); nothing is a warning.
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.DoesNotContain(job.Issues, issue => issue.Severity is IssueSeverity.Warning or IssueSeverity.Error);
        Assert.Empty(lane.Decisions);
        Assert.Contains("1 incoming entry skipped; existing members kept.", job.Summary, StringComparison.Ordinal);

        // The control: an empty directory fresh copied with new.txt is {count} 1.
        lane.Answer = _ => DecisionAction.CancelJob;
        (_, reviewed) = await lane.Review("control.cab", CabFixtures.B1().Build());
        string fresh = lane.Folder("third/fresh");
        string third = lane.Write("third/new.txt", "new"u8.ToArray(), Ordinary);
        job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFolder, "fresh", fresh),
            new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", third)]));
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Equal(CabUiText.Text("CAB-RV-02", 1) + "\n" + ArchiveJobReviewText.Samples(["fresh"]),
            Assert.Single(lane.Decisions).Message);
    }

    [Fact]
    public async Task Times_outside_1980_to_2107_are_counted_and_need_their_consent()
    {
        Native();
        using var lane = new Lane();
        // Local times, so that the cabinet's DOS time is the stated one on any machine.
        DateTime Local(int year, int month, int day, int hour, int minute, int second) =>
            new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local).ToUniversalTime();
        string early = lane.Write("t/early.txt", "1"u8.ToArray(), Local(1979, 12, 31, 23, 59, 59));
        string late = lane.Write("t/late.txt", "2"u8.ToArray(), Local(2108, 1, 1, 0, 0, 0));
        string first = lane.Write("t/first.txt", "3"u8.ToArray(), Local(1980, 1, 1, 0, 0, 0));
        string last = lane.Write("t/last.txt", "4"u8.ToArray(), Local(2107, 12, 31, 23, 59, 59));

        var job = await lane.Run(lane.Pack("times.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "early.txt", early),
            new ArchiveChange(ArchiveChangeKind.AddFile, "late.txt", late), new ArchiveChange(ArchiveChangeKind.AddFile, "first.txt", first),
            new ArchiveChange(ArchiveChangeKind.AddFile, "last.txt", last)));
        Assert.Equal(JobState.Canceled, job.State);
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal(AdjustTitle, asked.Title);
        Assert.Equal(AdjustLabel, asked.ProceedLabel);
        Assert.Equal("archive-cab-times-" + job.Id.ToString("N"), asked.ConfirmClass);
        Assert.Equal(CabUiText.Fill("CAB-RV-05", [new("count", 2)]), asked.Message);

        // One counted file: the form for 1; a replacement is counted like an addition. The conflict question is
        // answered first, so that the part is asked alone.
        lane.Decisions.Clear();
        lane.Answer = request => request.ConfirmClass.StartsWith("archive-add-conflicts-", StringComparison.Ordinal)
            ? DecisionAction.Proceed : DecisionAction.CancelJob;
        var (_, reviewed) = await lane.Review("replace.cab", CabFixtures.B1().Build());
        job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "s/one.txt", early)])
            with { AddConflictPolicy = ArchiveAddConflictPolicy.Ask });
        asked = Assert.Single(lane.Decisions, decision => decision.ConfirmClass.StartsWith("archive-cab-times-", StringComparison.Ordinal));
        Assert.Equal("archive-cab-times-" + reviewed.Assessment.CatalogRevision, asked.ConfirmClass);
        Assert.Equal(CabUiText.Text("CAB-RV-05", 1), asked.Message);

        // A file dated 1979 that the conflict policy skips is counted nowhere.
        lane.Decisions.Clear();
        lane.Answer = _ => DecisionAction.Proceed;
        (_, reviewed) = await lane.Review("skipped.cab", CabFixtures.B1().Build());
        string ordinary = lane.Write("t/ordinary.txt", "5"u8.ToArray(), Ordinary);
        job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.AddFile, "s/one.txt", early),
            new ArchiveChange(ArchiveChangeKind.AddFile, "ordinary.txt", ordinary)]) with { AddConflictPolicy = ArchiveAddConflictPolicy.Skip });
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.DoesNotContain(job.Issues, issue => issue.Severity is IssueSeverity.Warning or IssueSeverity.Error);
        Assert.Empty(lane.Decisions);

        // The planner's count, with offsets: an instant of 1979 in UTC that is 1980 with its offset is not counted.
        var source = Assess(CabFixtures.B0().Build());
        var offsets = new (DateTimeOffset Modified, int Counted)[]
        {
            (new(1979, 12, 31, 23, 59, 59, TimeSpan.Zero), 1), (new(2108, 1, 1, 0, 0, 0, TimeSpan.Zero), 1),
            (new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero), 0), (new(2107, 12, 31, 23, 59, 59, TimeSpan.Zero), 0),
            (new(1980, 1, 1, 0, 30, 0, TimeSpan.FromHours(1)), 0),
        };
        foreach (var (modified, counted) in offsets)
        {
            // The offset is the one the parent observed for the instant; here it is given, not the machine's own.
            var input = new ArchiveTransformInput(1, 1, Convert.ToHexString(SHA256.HashData([7])), (ArchiveTimestamp)modified,
                localOffsetMinutes: (int)modified.Offset.TotalMinutes);
            Assert.Equal(counted, ArchiveCabTransformPlan.Create(Preserve, source, [input], [],
                [new("added.txt", ArchiveMemberType.File, 1)], Ct).Facts.AdjustedTimes);
        }

        // The guard: CreatePlan and CreateSelectedPlan need the consent for adjusted times.
        var request = lane.Pack("guard.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "early.txt", early));
        using (Prepare(request, null, out var review))
            foreach (var consent in new ArchiveCabConsents?[] { null, new(true, false) })
            {
                Guard("CAB-RV-G3", () => review.CreatePlan(false, true, Ct, cab: consent));
                Guard("CAB-RV-G3", () => review.CreateSelectedPlan(false, true, Ct, cab: consent));
            }
    }

    [Fact]
    public async Task The_change_part_is_asked_only_when_one_of_its_four_lines_applies()
    {
        Native();
        using var lane = new Lane();
        var (_, reviewed) = await lane.Review("one.cab", CabFixtures.B1().Build());
        var job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Delete, "m/two.txt")]));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(lane.Decisions);

        (_, reviewed) = await lane.Review("both.cab", CabFixtures.B1().Build());
        job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Delete, "s/one.txt"), new ArchiveChange(ArchiveChangeKind.Delete, "s/two.txt")]));
        Assert.Equal(JobState.Canceled, job.State);
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal(ChangeTitle, asked.Title);
        Assert.Equal(ChangeLabel, asked.ProceedLabel);
        Assert.Equal("archive-cab-change-" + reviewed.Assessment.CatalogRevision, asked.ConfirmClass);
        Assert.Equal("Cabinet: 2 CAB folders are copied unchanged, 1 is removed." + Explanation + "\n" +
            CabUiText.Text("CAB-RV-07", 1) + "\n" + ArchiveJobReviewText.Samples(["s"]), asked.Message);
    }

    [Fact]
    public async Task The_cost_line_states_copied_recompressed_removed_and_new_CAB_folders()
    {
        Native();
        using var lane = new Lane();
        string added = lane.Write("new.txt", "12345"u8.ToArray(), Ordinary);
        // Every case also empties s/, so that the part is asked (CAB-RV-07) and the cost line shows.
        var cases = new (ArchiveChange[] Changes, string Expected)[]
        {
            ([], "Cabinet: 2 CAB folders are copied unchanged, 1 is removed."),
            ([new ArchiveChange(ArchiveChangeKind.Delete, "m/two.txt")],
                "Cabinet: 1 CAB folder is copied unchanged, 1 (68.4 KB) is compressed again, 1 is removed."),
            ([new ArchiveChange(ArchiveChangeKind.Delete, "m/two.txt"), new ArchiveChange(ArchiveChangeKind.Delete, "l/two.bin")],
                "Cabinet: 2 CAB folders (136.7 KB) are compressed again, 1 is removed."),
            ([new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added)], null!),
        };
        foreach (var (extra, literal) in cases)
        {
            lane.Decisions.Clear();
            byte[] b1 = CabFixtures.B1().Build();
            var (_, reviewed) = await lane.Review(Guid.NewGuid().ToString("N") + ".cab", b1);
            ArchiveChange[] changes = [new ArchiveChange(ArchiveChangeKind.Delete, "s/one.txt"), new ArchiveChange(ArchiveChangeKind.Delete, "s/two.txt"), .. extra];
            var job = await lane.Run(reviewed.CreatePlan(changes));
            Assert.Equal(JobState.Canceled, job.State);
            string first = Assert.Single(lane.Decisions).Message.Split('\n')[0];
            using (Prepare(reviewed.CreatePlan(changes), reviewed.Assessment, out var review))
            {
                var facts = Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(false, true, Ct));
                Assert.Equal(Cost(facts, review: true), first);
            }
            if (literal is not null) Assert.Equal(literal + Explanation, first);
            else Assert.Matches(@"^Cabinet: 2 CAB folders are copied unchanged, 1 is removed, a new one is added \(5 bytes, [^)]+\)\. A CAB",
                first);
        }

        // The complete form, with every portion, has the shape of the catalog.
        var all = Cost(new ArchiveCabReviewFacts(3, 2, 70000, 4, 5, 0x1503, 0, false, 0, 0, TimeSpan.Zero, 0, [], 0, 0, [], 0, false), true);
        Assert.Equal(CabUiText.Text("CAB-RV-03").Replace("{n}", "3", StringComparison.Ordinal)
            .Replace("{m} ({size})", "2 (68.4 KB)", StringComparison.Ordinal).Replace("{k}", "4", StringComparison.Ordinal)
            .Replace("({size}, {method})", "(5 bytes, LZX 2 MiB)", StringComparison.Ordinal), all);
    }

    [Fact]
    public async Task Blocks_without_a_checksum_in_a_recompressed_CAB_folder_add_their_line()
    {
        Native();
        using var lane = new Lane();
        var (_, reviewed) = await lane.Review("zero.cab", CabFixtures.ZeroChecksums(secondOnly: true));
        var job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Delete, "b.txt")]));
        Assert.Equal(JobState.Canceled, job.State);
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal(ChangeTitle, asked.Title);
        Assert.Equal("Cabinet: 1 CAB folder (39.1 KB) is compressed again." + Explanation + "\n" +
            CabUiText.Fill("CAB-RV-04", [new("total", 2)], count: 1), asked.Message);

        lane.Decisions.Clear();
        (_, reviewed) = await lane.Review("renamed.cab", CabFixtures.ZeroChecksums(secondOnly: true));
        job = await lane.Run(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Rename, "b.txt", NewMemberPath: "c.txt")]));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(lane.Decisions);
    }

    [Fact]
    public async Task A_job_that_encodes_LZX_for_a_minute_or_more_states_the_time()
    {
        Native();
        using var lane = new Lane();
        const long MiB = 1 << 20;
        var best = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3);
        var normal = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2);
        var mszip = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, 0, 3);
        var cases = new (ArchiveWriteProfile Profile, long Length, string? Size, string? Minutes)[]
        {
            (best, 15 * MiB, "15.0 MB", "1 minute"),
            (best, 15 * MiB + 1, "15.0 MB", "2 minutes"),
            (best, 15 * MiB - 32768, null, null),
            (normal, 15 * MiB, null, null),
            (normal, 60 * MiB, "60.0 MB", "1 minute"),
            (mszip, 60 * MiB, null, null),
        };
        foreach (var (profile, length, size, minutes) in cases)
        {
            lane.Decisions.Clear();
            string path = Path.Combine(lane.Root, "large.bin");
            using (var stream = File.Create(path)) stream.SetLength(length);
            File.SetLastWriteTimeUtc(path, Ordinary);
            // Without a question the job would encode: it is canceled when it enters Rebuilding.
            var job = await lane.Run(lane.Pack(Guid.NewGuid().ToString("N") + ".cab", profile,
                new ArchiveChange(ArchiveChangeKind.AddFile, "large.bin", path)), watch: job =>
                {
                    if (job.ArchivePhase == ArchiveJobPhase.Rebuilding) job.Cancel();
                });
            Assert.Equal(JobState.Canceled, job.State);
            if (size is null)
            {
                Assert.Empty(lane.Decisions);
                continue;
            }
            var asked = Assert.Single(lane.Decisions);
            Assert.Equal(ChangeTitle, asked.Title);
            Assert.Equal("archive-cab-change-" + job.Id.ToString("N"), asked.ConfirmClass);
            Assert.Equal($"Cabinet: a new CAB folder is added ({size}, LZX 2 MiB).{Explanation}\n" +
                $"Compressing {size} with LZX can take up to {minutes} of processing time.", asked.Message);
        }
    }

    [Fact]
    public async Task Directories_that_disappear_are_counted_and_named()
    {
        Native();
        using var lane = new Lane();
        byte[] mszip = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Mszip.cab"));
        const string keep = "deep/d1/d2/d3/keep.txt";
        string[] all = ["deep", "deep/d1", "deep/d1/d2", "deep/d1/d2/d3"];
        var cases = new (ArchiveChange Change, string[] Samples)[]
        {
            (new ArchiveChange(ArchiveChangeKind.Delete, keep), all),
            (new ArchiveChange(ArchiveChangeKind.Delete, "deep"), []),
            (new ArchiveChange(ArchiveChangeKind.Delete, "deep/d1"), ["deep"]),
            (new ArchiveChange(ArchiveChangeKind.Rename, "deep", NewMemberPath: "renamed"), []),
            (new ArchiveChange(ArchiveChangeKind.Rename, keep, NewMemberPath: "bin/keep.txt"), all),
        };
        foreach (var (change, samples) in cases)
        {
            lane.Decisions.Clear();
            var (_, reviewed) = await lane.Review(Guid.NewGuid().ToString("N") + ".cab", mszip);
            ArchiveCabReviewFacts facts;
            using (Prepare(reviewed.CreatePlan([change]), reviewed.Assessment, out var review))
                facts = Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(false, true, Ct));
            Assert.Equal(samples.Length, facts.VanishedDirectories);
            Assert.Equal(samples, facts.VanishedDirectorySamples);
            var job = await lane.Run(reviewed.CreatePlan([change]));
            if (samples.Length == 0)
            {
                Assert.Equal(JobState.Completed, job.State);
                Assert.Empty(lane.Decisions);
                continue;
            }
            Assert.Equal(JobState.Canceled, job.State);
            Assert.Equal(Cost(facts, review: true) + "\n" + CabUiText.Fill("CAB-RV-07", [new("count", samples.Length)], samples.Length) +
                "\n" + ArchiveJobReviewText.Samples(samples), Assert.Single(lane.Decisions).Message);
        }
    }

    [Fact]
    public async Task Names_stored_again_as_UTF_8_are_counted()
    {
        Native();
        using var lane = new Lane();
        // The second and the eighth row of the rename table (TESTS.md §5.3, P:names).
        byte[] cafe = Convert.FromHexString("636166E95C612E747874"), te = Convert.FromHexString("74E92E747874");
        byte[] cabinet = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]))
            .AddFile(new CabTestBuilder.Entry(cafe, 0, 0, 5, 0x21)).AddFile(new CabTestBuilder.Entry(te, 0, 5, 5, 0x21)).Build();
        var rows = new (ArchiveChange[] Changes, int Count)[]
        {
            ([new ArchiveChange(ArchiveChangeKind.Rename, "café/a.txt", NewMemberPath: "café/ž.txt")], 1),
            ([new ArchiveChange(ArchiveChangeKind.Rename, "café/a.txt", NewMemberPath: "café/ž.txt"),
              new ArchiveChange(ArchiveChangeKind.Rename, "té.txt", NewMemberPath: "x/té.txt")], 2),
        };
        foreach (var (changes, count) in rows)
        {
            lane.Decisions.Clear();
            var (_, reviewed) = await lane.Review(Guid.NewGuid().ToString("N") + ".cab", cabinet);
            var job = await lane.Run(reviewed.CreatePlan(changes));
            Assert.Equal(JobState.Canceled, job.State);
            var asked = Assert.Single(lane.Decisions);
            Assert.Equal(ChangeTitle, asked.Title);
            Assert.Equal("Cabinet: 1 CAB folder is copied unchanged." + Explanation + "\n" +
                CabUiText.Fill("CAB-RV-10", [new("count", count)], count), asked.Message);
        }
    }

    [Fact]
    public async Task The_CAB_parts_follow_the_existing_parts_in_one_decision()
    {
        Native();
        using var lane = new Lane();
        var (path, reviewed) = await lane.Review("all.cab", CabFixtures.B1().Build());
        string replacement = lane.Write("in/one.txt", "replacement"u8.ToArray(), Ordinary);
        string empty = lane.Folder("in/empty");
        string old = lane.Write("in/old.txt", "old"u8.ToArray(),
            new DateTime(1975, 6, 1, 12, 0, 0, DateTimeKind.Local).ToUniversalTime());
        ArchiveChange[] changes =
        [
            new ArchiveChange(ArchiveChangeKind.AddFile, "s/one.txt", replacement), new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty),
            new ArchiveChange(ArchiveChangeKind.AddFile, "old.txt", old), new ArchiveChange(ArchiveChangeKind.Delete, "m/one.txt"),
            new ArchiveChange(ArchiveChangeKind.Delete, "m/two.txt"), new ArchiveChange(ArchiveChangeKind.Delete, "m/three.txt"),
        ];
        string cost;
        using (Prepare(reviewed.CreatePlan(changes), reviewed.Assessment, out var review))
            cost = Cost(Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(false, true, Ct)), review: true)!;
        var job = await lane.Run(reviewed.CreatePlan(changes));
        Assert.Equal(JobState.Canceled, job.State);
        var asked = Assert.Single(lane.Decisions);
        Assert.Equal("Review this archive change", asked.Title);
        Assert.Equal("archive-review-" + reviewed.Assessment.CatalogRevision, asked.ConfirmClass);
        Assert.Equal("Replace 1 existing member and continue", asked.ProceedLabel);
        Assert.Equal(DecisionAction.CancelJob, asked.InitialAction);
        Assert.Equal(string.Join("\n",
            "• Replace 1 existing entry under 1 name.",
            "• " + CabUiText.Text("CAB-RV-02", 1),
            "• " + CabUiText.Text("CAB-RV-05", 1),
            "• " + cost + "\n" + CabUiText.Text("CAB-RV-07", 1),
            ArchiveJobReviewText.Samples(["s/one.txt", "empty", "m"])), asked.Message);
        // What a screen reader hears with the choice focused first: the same sentences, and one name instead of all of them.
        Assert.Equal(string.Join(" ",
            "Replace 1 existing entry under 1 name.",
            CabUiText.Text("CAB-RV-02", 1),
            CabUiText.Text("CAB-RV-05", 1),
            cost + "\n" + CabUiText.Text("CAB-RV-07", 1),
            "Example: \"s/one.txt\""), asked.Spoken);
        Assert.Equal(File.ReadAllBytes(path), CabFixtures.B1().Build());

        // Proceed: the plan is created with both consents and published.
        lane.Decisions.Clear();
        lane.Answer = _ => DecisionAction.Proceed;
        job = await lane.Run(reviewed.CreatePlan(changes));
        Assert.Equal(JobState.Completed, job.State);
        byte[] output = File.ReadAllBytes(path);
        var fresh = await lane.Assessor.AssessAsync(new(Preserve, output.Length, Convert.ToHexString(SHA256.HashData(output))),
            () => new MemoryStream(output, false), Ct);
        Assert.Equal(["l/one.bin", "l/two.bin", "old.txt", "s/one.txt", "s/two.txt"],
            fresh.Manifest.Members.Select(member => member.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_summary_gains_the_cost_line_and_the_count_of_directories_left_out()
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        string one = lane.Write("in/a.txt", "a"u8.ToArray(), Ordinary);
        string empty = lane.Folder("in/e");

        // A Pack whose CAB-RV-02 was accepted.
        var job = await lane.Run(lane.Pack("pack.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "a.txt", one),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "e", empty)));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("Archive created: 1 entry verified and saved. Cabinet: a new CAB folder added (1 byte, stored). " +
            CabUiText.Text("CAB-RV-14", 1), job.Summary);

        // An F5 into a cabinet with two such directories.
        var (_, reviewed) = await lane.Review("update.cab", CabFixtures.B1().Build());
        string added = lane.Write("in2/new.txt", "12345"u8.ToArray(), Ordinary);
        string e1 = lane.Folder("in2/e1"), e2 = lane.Folder("in2/e2");
        ArchiveChange[] changes = [new ArchiveChange(ArchiveChangeKind.AddFile, "new.txt", added), new ArchiveChange(ArchiveChangeKind.AddFolder, "e1", e1),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "e2", e2)];
        string summary;
        using (Prepare(reviewed.CreatePlan(changes), reviewed.Assessment, out var review))
            summary = Cost(Assert.IsType<ArchiveCabReviewFacts>(review.CabFacts(false, true, Ct)), review: false)!;
        Assert.StartsWith("Cabinet: 3 CAB folders copied unchanged, a new one added (5 bytes, ", summary, StringComparison.Ordinal);
        job = await lane.Run(reviewed.CreatePlan(changes));
        Assert.Equal(JobState.Completed, job.State);
        Assert.EndsWith(" " + summary + " " + CabUiText.Fill("CAB-RV-14", [new("count", 2)]), job.Summary, StringComparison.Ordinal);

        // A move with an omitted directory: CAB-RV-15, then CAB-RV-13, and no CAB-RV-14.
        string moved = lane.Write("in3/b.txt", "b"u8.ToArray(), Ordinary);
        string kept = lane.Folder("in3/kept");
        job = await lane.Run(lane.Pack("move.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "b.txt", moved),
            new ArchiveChange(ArchiveChangeKind.AddFolder, "kept", kept)) with { MoveSources = true });
        Assert.True(job.State is JobState.Completed or JobState.CompletedWithIssues, job.State.ToString());
        Assert.EndsWith("; 1 folder that holds no file was left where it is. Cabinet: a new CAB folder added (1 byte, stored).",
            job.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("was not stored", job.Summary, StringComparison.Ordinal);

        // No portion applies (one empty file, no CAB folder with data): nothing is appended.
        string zero = lane.Write("in4/zero.txt", [], Ordinary);
        job = await lane.Run(lane.Pack("zero.cab", Stored, new ArchiveChange(ArchiveChangeKind.AddFile, "zero.txt", zero)));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("Archive created: 1 entry verified and saved.", job.Summary);
    }

    [Fact]
    public async Task The_other_formats_ask_no_CAB_question_and_ignore_the_consents()
    {
        Native();
        using var lane = new Lane();
        lane.Answer = _ => DecisionAction.Proceed;
        string old = lane.Write("in/old.txt", "old"u8.ToArray(), new DateTime(1979, 6, 1, 12, 0, 0, DateTimeKind.Utc));
        string empty = lane.Folder("in/empty");
        foreach (var format in new[] { ArchiveWriteFormat.Zip, ArchiveWriteFormat.Tar, ArchiveWriteFormat.SevenZip,
            ArchiveWriteFormat.Rar5, ArchiveWriteFormat.Gzip })
        {
            lane.Decisions.Clear();
            var profile = ArchiveNativeJobCases.Profile(format, 0);
            ArchiveChange[] changes = format == ArchiveWriteFormat.Gzip
                ? [new ArchiveChange(ArchiveChangeKind.AddFile, ArchiveStandalone.MemberName, old)]
                : [new ArchiveChange(ArchiveChangeKind.AddFolder, "empty", empty), new ArchiveChange(ArchiveChangeKind.AddFile, "old.txt", old)];
            var request = lane.Pack("other-" + format, profile, changes);
            using (Prepare(request, null, out var review))
                Assert.Equal(review.CreatePlan(false, true, Ct, acceptTimestampPrecision: true).Expected.Digest,
                    review.CreatePlan(false, true, Ct, acceptTimestampPrecision: true, cab: new(true, true)).Expected.Digest);
            var job = await lane.Run(request);
            Assert.True(job.State is JobState.Completed or JobState.CompletedWithIssues,
                format + ": " + job.State + " " + string.Join(" | ", job.Issues.Select(issue => issue.Message)));
            Assert.DoesNotContain(lane.Decisions, decision => decision.ConfirmClass.StartsWith("archive-cab-", StringComparison.Ordinal));
            Assert.DoesNotContain("Cabinet:", job.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("hold", job.Summary, StringComparison.Ordinal);
        }
    }

    private static void SameFacts(ArchiveCabReviewFacts plan, ArchiveCabReviewFacts facts, int vanished, string[] samples)
    {
        Assert.Equal(vanished, facts.VanishedDirectories);
        Assert.Equal(samples, facts.VanishedDirectorySamples);
        Assert.Equal(plan.OmittedDirectorySamples, facts.OmittedDirectorySamples);
        IReadOnlyList<string> none = [];
        Assert.Equal(plan with { OmittedDirectorySamples = none, VanishedDirectories = vanished, VanishedDirectorySamples = none },
            facts with { OmittedDirectorySamples = none, VanishedDirectorySamples = none });
    }

    private static void Guard(string id, Func<object> create)
    {
        var error = Assert.Throws<ArchiveWriteException>(() => { if (create() is IDisposable owned) owned.Dispose(); });
        Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        Assert.Equal(id, error.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(CabUiText.Text(id), error.Message);
    }

    /// <summary>CAB-RV-03 (<paramref name="review"/>) or CAB-RV-13 from the facts, as UI_TEXT.md words them.</summary>
    private static string? Cost(ArchiveCabReviewFacts facts, bool review)
    {
        var parts = new List<string>();
        void Add(int count, string? size, string verb) => parts.Add(count.ToString("N0", CultureInfo.InvariantCulture) +
            (parts.Count != 0 ? "" : count == 1 ? " CAB folder" : " CAB folders") + (size is null ? "" : $" ({size})") +
            (!review ? "" : count == 1 ? " is" : " are") + " " + verb);
        if (facts.RawFolders > 0) Add(facts.RawFolders, null, "copied unchanged");
        if (facts.ReencodedFolders > 0) Add(facts.ReencodedFolders, Fmt.Size(facts.ReencodedBytes, SizeStyle.Unit), "compressed again");
        if (facts.RemovedFolders > 0) Add(facts.RemovedFolders, null, "removed");
        if (facts.NewFolderBytes >= 0)
            parts.Add((parts.Count == 0 ? "a new CAB folder" : "a new one") + (review ? " is added" : " added") +
                $" ({Fmt.Size(facts.NewFolderBytes, SizeStyle.Unit)}, {CabTexts.Method(facts.NewFolderType)})");
        return parts.Count == 0 ? null : "Cabinet: " + string.Join(", ", parts) + "." + (review ? Explanation : "");
    }

    /// <summary>The job's own review, as <c>ArchiveNativeJobBackend.ExecuteCore</c> prepares it; the result owns the inputs.</summary>
    private static IDisposable Prepare(ArchivePlan request, ArchiveAssessment? source, out ArchiveWorkflowReview review) =>
        CabJobLane.Prepare(request, source, out review);

    private static ArchiveAssessment Assess(byte[] bytes)
    {
        string revision = Convert.ToHexString(SHA256.HashData(bytes));
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, Ct);
        return new(StrictCabCatalog.Manifest(Preserve, catalog, Ct), revision, bytes.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
    }

    private static void Native()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Production Unix CAB job lane.");
    }
}
