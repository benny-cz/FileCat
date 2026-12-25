using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;

namespace FileCat.Terminal.Tests;

/// <summary>Compare with subfolders and the synchronization reviewed from it.</summary>
public sealed class TerminalSyncTests
{
    [Fact]
    public void Update_copies_new_items_and_keeps_differing_files_and_Mirror_removes_a_target_only_item_to_the_Trash()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync");
        var stamp = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        void Write(string path, string text, DateTime when)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, when);
        }
        Write(Path.Join(fixture.Source, "new.txt"), "new", stamp);
        Write(Path.Join(fixture.Source, "sub", "inner.txt"), "inner", stamp);
        Write(Path.Join(fixture.Source, "same.txt"), "same", stamp);
        Write(Path.Join(fixture.Destination, "same.txt"), "same", stamp);
        Write(Path.Join(fixture.Source, "diff.txt"), "source is newer", stamp.AddHours(1));
        Write(Path.Join(fixture.Destination, "diff.txt"), "target", stamp);
        Write(Path.Join(fixture.Destination, "old-only.txt"), "old", stamp);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal) &&
            frame.Contains("old-only.txt", StringComparison.Ordinal)));

        void OpenSyncReview()
        {
            fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
            Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)));
            if (!fixture.Frame().Contains("[x] Include subfolders", StringComparison.Ordinal))
            {
                for (int i = 0; i < 3; i++) fixture.Key("Down");
                fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
            }
            Assert.Contains("[x] Include subfolders", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        }

        // Update, left to right: new.txt and sub/ are copied; diff.txt is newer in the source, but Linux keeps it.
        OpenSyncReview();
        string review = fixture.Frame(120, 30);
        // Linux does not replace files here, so the review says it above the list, in full (the third review's N2).
        Assert.Contains("SYNCHRONIZE  UPDATE (no replacements)  left → right", review, StringComparison.Ordinal);
        Assert.Contains("1 changed file is NOT updated: FileCat replaces files only on a local Windows drive.", review,
            StringComparison.Ordinal);
        Assert.Contains("[x] copy    new.txt", review, StringComparison.Ordinal);
        Assert.Contains("[x] copy    sub/", review, StringComparison.Ordinal);
        Assert.Contains("keep    diff.txt", review, StringComparison.Ordinal);
        Assert.Contains("keep    old-only.txt", review, StringComparison.Ordinal);
        // The focused row's reason is whole above the verdict at 60 columns, where the row itself cuts it.
        static string Reason(string frame)
        {
            string[] rows = frame.Split('\n');
            int at = Array.FindIndex(rows, row => row.StartsWith("Reason  ", StringComparison.Ordinal));
            return at < 0 ? "" : string.Join(" ", rows[at..^2].Select(row => row.TrimEnd()).Where(row => row.Length > 0));
        }
        for (int i = 0; i < 6 && !Reason(fixture.Frame(60, 18)).StartsWith("Reason  diff.txt: ", StringComparison.Ordinal); i++)
            fixture.Key("Down");
        string reason = Reason(fixture.Frame(60, 18));
        Assert.StartsWith("Reason  diff.txt: ", reason, StringComparison.Ordinal);
        Assert.EndsWith(": kept: not replaced because Synchronize only replaces files on a local Windows drive", reason,
            StringComparison.Ordinal);
        // The compare began with Enter, so the review's Enter asks first and Y answers it (C-01).
        fixture.Key("Enter");
        Assert.Contains("Start the synchronization? Y starts it", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "sub", "inner.txt"))), fixture.Frame());
        Assert.Equal("new", File.ReadAllText(Path.Join(fixture.Destination, "new.txt")));
        Assert.Equal("inner", File.ReadAllText(Path.Join(fixture.Destination, "sub", "inner.txt")));
        Assert.Equal("target", File.ReadAllText(Path.Join(fixture.Destination, "diff.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Join(fixture.Destination, "old-only.txt")));

        // Mirror: the item only in the target is removed to the Trash; everything else already matches or stays.
        OpenSyncReview();
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE  MIRROR (no replacements)", StringComparison.Ordinal) &&
            frame.Contains("[x] REMOVE  old-only.txt", StringComparison.Ordinal) && frame.Contains("to the Trash", StringComparison.Ordinal)),
            fixture.Frame(120, 30));
        fixture.Key("Enter");
        fixture.Key("Y");
        if (!fixture.WaitIdle(() => !File.Exists(Path.Join(fixture.Destination, "old-only.txt"))))
        {
            fixture.Key("F12");
            fixture.Key("End");
            fixture.Key("D");
            fixture.Key("I");
            Assert.Fail(fixture.Frame(140, 40));
        }
        Assert.True(File.Exists(Path.Join(fixture.Trash.Files, "old-only.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Join(fixture.Source, "new.txt")));
        Assert.Equal("target", File.ReadAllText(Path.Join(fixture.Destination, "diff.txt")));
    }

    [Fact]
    public void M_and_P_while_a_submit_waits_for_its_check_change_nothing_and_the_approved_update_runs()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-pending-mirror");
        File.WriteAllText(Path.Join(fixture.Source, "keep.txt"), "keep");
        File.WriteAllText(Path.Join(fixture.Destination, "keep.txt"), "keep");
        File.WriteAllText(Path.Join(fixture.Source, "new.txt"), "new");
        File.WriteAllText(Path.Join(fixture.Destination, "extra.txt"), "extra");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("keep.txt", StringComparison.Ordinal)));
        OpenSync(fixture);
        using var release = new ManualResetEventSlim();
        try
        {
            SubmitHeld(fixture, release);
            // MIRROR PERMANENT would delete extra.txt for good, a plan that asks for "delete" typed: while the approved
            // UPDATE waits for TARGET's check, M and P change nothing (review round 4, #1).
            fixture.Key("M");
            fixture.Key("P");
            string frame = fixture.Frame(120, 30);
            Assert.Contains("SYNCHRONIZE  UPDATE", frame, StringComparison.Ordinal);
            Assert.DoesNotContain("PERMANENT", frame, StringComparison.Ordinal);
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "new.txt"))), fixture.Frame());
        Assert.Equal("extra", File.ReadAllText(Path.Join(fixture.Destination, "extra.txt")));
        Assert.False(File.Exists(Path.Join(fixture.Trash.Files, "extra.txt")));
    }

    [Fact]
    public void D_while_a_submit_waits_for_its_check_keeps_the_approved_direction()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-pending-direction");
        File.WriteAllText(Path.Join(fixture.Source, "new.txt"), "new");
        File.WriteAllText(Path.Join(fixture.Destination, "only-in-dst.txt"), "dst");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal)));
        OpenSync(fixture);
        using var release = new ManualResetEventSlim();
        try
        {
            SubmitHeld(fixture, release);
            // D would turn the approved left-to-right plan around, so the other folder changed (review round 4, #1).
            fixture.Key("D");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "new.txt"))), fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Source, "only-in-dst.txt")));
    }

    [Fact]
    public void Esc_cancels_a_submit_that_waits_for_its_check_and_nothing_runs()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-pending-escape");
        File.WriteAllText(Path.Join(fixture.Source, "new.txt"), "new");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal)));
        OpenSync(fixture);
        using var release = new ManualResetEventSlim();
        try
        {
            SubmitHeld(fixture, release);
            fixture.Key("Escape");
            Assert.Contains("Nothing was submitted; the plan is as it was.", fixture.Frame(120, 30), StringComparison.Ordinal);
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Assert.False(SpinWait.SpinUntil(() => { fixture.Frame(); return File.Exists(Path.Join(fixture.Destination, "new.txt")); },
            TimeSpan.FromSeconds(1)));
        Assert.Contains("SYNCHRONIZE  UPDATE", fixture.Frame(120, 30), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void No_question_opens_over_a_submit_that_waits_for_its_check_and_its_Esc_cancels_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-pending-question");
        File.WriteAllText(Path.Join(fixture.Source, "new.txt"), "new");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal)));
        OpenSync(fixture);
        using var release = new ManualResetEventSlim();
        try
        {
            SubmitHeld(fixture, release);
            // The key row names the one key that acts (review round 5, #4).
            string keys = fixture.Frame(120, 30).Split('\n')[29];
            Assert.Contains("Esc Cancel the submit", keys, StringComparison.Ordinal);
            Assert.DoesNotContain("Space", keys, StringComparison.Ordinal);
            // Help over the review, then closed onto it: Enter asked "Start the synchronization?", whose Esc closed only the
            // question while the submit still ran (review round 5, #1). Now the page takes Enter, and Esc cancels.
            fixture.Key("F1");
            fixture.Key("Escape");
            fixture.Frame();
            fixture.Frame();
            fixture.Key("Enter");
            Assert.Null(fixture.Session!.OpenQuestionForTests);
            fixture.Key("Escape");
            Assert.Contains("Nothing was submitted; the plan is as it was.", fixture.Frame(120, 30), StringComparison.Ordinal);
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Assert.False(SpinWait.SpinUntil(() => { fixture.Frame(); return File.Exists(Path.Join(fixture.Destination, "new.txt")); },
            TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void A_submits_answer_that_lands_under_Help_says_Help_covered_the_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-pending-help");
        File.WriteAllText(Path.Join(fixture.Source, "new.txt"), "new");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal)));
        OpenSync(fixture);
        using var release = new ManualResetEventSlim();
        try
        {
            SubmitHeld(fixture, release);
            fixture.Key("F1");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        for (int i = 0; i < 5; i++) { Thread.Sleep(100); fixture.Frame(); }
        fixture.Key("Escape");
        // Nothing the key acted on changed: Help covered the review as the answer landed, and the page says so (review
        // round 5, #5).
        Assert.Contains("Help covered the page when its folder answered", fixture.Frame(200, 30), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Join(fixture.Destination, "new.txt")));
    }

    /// <summary>The Sync review of src and dst, subfolders on: "=", then Enter on the compare form.</summary>
    private static void OpenSync(TerminalSessionFixture fixture)
    {
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)), fixture.Frame());
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE  UPDATE", StringComparison.Ordinal)), fixture.Frame());
    }

    /// <summary>
    /// Enter (and Y, where the review asks first) with every refusal read held until <paramref name="release"/>: the submit
    /// waits for TARGET's check, and the page says so (review round 4, #1 and #9).
    /// </summary>
    private static void SubmitHeld(TerminalSessionFixture fixture, ManualResetEventSlim release)
    {
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path.StartsWith(fixture.Root, StringComparison.Ordinal)) release.Wait(TimeSpan.FromSeconds(10));
        };
        fixture.Key("Enter");
        if (fixture.Session!.OpenQuestionForTests is not null) fixture.Key("Y");
        Assert.Contains("Checking TARGET's folder", fixture.Frame(120, 30), StringComparison.Ordinal);
    }

    /// <summary>
    /// Permanent removal in Mirror is unmistakable and waits for "delete" typed: a muted "P Delete" had switched it, and
    /// Enter ran it (the eighteenth review). P does nothing in Update; Esc and a wrong word change nothing.
    /// </summary>
    [Fact]
    public void Permanent_mirror_removal_says_so_and_waits_for_delete_typed()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-permanent");
        File.WriteAllText(Path.Join(fixture.Source, "keep.txt"), "keep");
        File.WriteAllText(Path.Join(fixture.Destination, "keep.txt"), "keep");
        File.WriteAllText(Path.Join(fixture.Destination, "extra.txt"), "extra");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("keep.txt", StringComparison.Ordinal)));
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)));
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE  UPDATE", StringComparison.Ordinal)), fixture.Frame());
        // In Update, P is not named and changes nothing.
        Assert.DoesNotContain("P Permanent", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("P");
        Assert.DoesNotContain("PERMANENT", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE  MIRROR", StringComparison.Ordinal) &&
            frame.Contains("[x] REMOVE  extra.txt", StringComparison.Ordinal) &&
            frame.Contains("P Permanent", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        string permanent = fixture.Frame(60, 18);
        Assert.Contains("SYNCHRONIZE  MIRROR PERMANENT", permanent, StringComparison.Ordinal);
        Assert.Contains("[x] DELETE  extra.txt", permanent, StringComparison.Ordinal);
        Assert.Contains("the removal is PERMANENT", permanent, StringComparison.Ordinal);
        // Enter waits for "delete" typed: a wrong word and Esc change nothing.
        fixture.Key("Enter");
        Assert.Contains("Type delete >", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Contains("Deletes 1 item in the target PERMANENTLY", fixture.Frame(80, 24), StringComparison.Ordinal);
        fixture.Type("nope");
        fixture.Key("Enter");
        Assert.Contains("Type delete, then press Enter, to approve", fixture.Frame(60, 18).Replace("\n", " ", StringComparison.Ordinal), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("Type delete >", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(fixture.Destination, "extra.txt")));
        Assert.Empty(fixture.Journals());
        // Typed, it deletes permanently: nothing goes to the Trash.
        fixture.Key("Enter");
        fixture.Type("delete");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => !File.Exists(Path.Join(fixture.Destination, "extra.txt"))), fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Trash.Files, "extra.txt")));
        Assert.Equal("keep", File.ReadAllText(Path.Join(fixture.Destination, "keep.txt")));
    }

    /// <summary>
    /// PgUp/PgDn step by the rows the list draws, and a longer list says which rows it shows: a fixed step skipped rows that
    /// nothing revealed (the twentieth review).
    /// </summary>
    [Fact]
    public void Paging_the_synchronize_list_shows_every_row_and_says_which()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-paging");
        for (int i = 0; i < 30; i++) File.WriteAllText(Path.Join(fixture.Source, $"a{i:D2}.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a00.txt", StringComparison.Ordinal)));
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)));
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        var rows = new System.Text.RegularExpressions.Regex(@"Rows (\d+)-(\d+)/30");
        var shown = rows.Match(fixture.Frame(60, 18));
        Assert.True(shown.Success, fixture.Frame(60, 18));
        Assert.Equal("1", shown.Groups[1].Value);
        int last = int.Parse(shown.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        for (int page = 0; page < 10 && last < 30; page++)
        {
            fixture.Key("PageDown");
            var next = rows.Match(fixture.Frame(60, 18));
            Assert.True(next.Success, fixture.Frame(60, 18));
            Assert.True(int.Parse(next.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= last + 1,
                fixture.Frame(60, 18));
            last = int.Parse(next.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        Assert.Equal(30, last);
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// Paging shows every row both ways when the focused row's reason takes one line or three: the list's height had followed
    /// the focus, so a page stepped by the last frame's rows skipped one (the twenty-first review).
    /// </summary>
    [Fact]
    public void Paging_shows_every_row_both_ways_when_reasons_differ_in_height()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-paging-mixed");
        for (int i = 0; i < 60; i++)
        {
            File.WriteAllText(Path.Join(fixture.Source, $"file{i:D2}.c"), "a");
            // Every third is newer in the target, and Linux keeps it: its reason takes three lines at 60 columns; a new
            // file's takes one (the twenty-second review: "Different" took two, which the old layout already held).
            if (i % 3 == 0)
            {
                string kept = Path.Join(fixture.Destination, $"file{i:D2}.c");
                File.WriteAllText(kept, "different");
                File.SetLastWriteTimeUtc(kept, DateTime.UtcNow.AddMinutes(10));
            }
        }
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("file00.c", StringComparison.Ordinal)));
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)));
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        var rows = new System.Text.RegularExpressions.Regex(@"Rows (\d+)-(\d+)/60");
        (int First, int Last) Shown()
        {
            string frame = fixture.Frame(60, 18);
            var match = rows.Match(frame);
            Assert.True(match.Success, frame);
            return (int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
        fixture.Key("Home");
        string[] top = fixture.Frame(60, 18).Split('\n');
        Assert.Contains(top, row => row.StartsWith("Reason  file00.c: Newer in the target: kept", StringComparison.Ordinal));
        Assert.Contains(top, row => row.TrimEnd() == "drive");
        var page = Shown();
        Assert.Equal(1, page.First);
        for (int step = 0; step < 30 && page.Last < 60; step++)
        {
            fixture.Key("PageDown");
            var next = Shown();
            Assert.True(next.First <= page.Last + 1, $"rows {page.First}-{page.Last}, then {next.First}-{next.Last}");
            page = next;
        }
        Assert.Equal(60, page.Last);
        for (int step = 0; step < 30 && page.First > 1; step++)
        {
            fixture.Key("PageUp");
            var next = Shown();
            Assert.True(next.Last >= page.First - 1, $"rows {page.First}-{page.Last}, then {next.First}-{next.Last}");
            page = next;
        }
        Assert.Equal(1, page.First);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Overlapping_folders_are_compared_but_not_offered_for_synchronizing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-overlap");
        Directory.CreateDirectory(Path.Join(fixture.Source, "inside"));
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside/", StringComparison.Ordinal)));
        // Point the right panel at a folder inside the left one.
        fixture.Key("Tab");
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(Path.Join(fixture.Source, "inside"));
        fixture.Key("Enter");
        fixture.Key("Tab");
        fixture.Session.OnKey(new KeyChord("=", KeyMods.None), "=");
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal) &&
            frame.Contains("one is inside the other", StringComparison.Ordinal)), fixture.Frame());
        // The whole cause above the focused row's reason at both sizes (the twenty-second review: the one-row verdict cut
        // the cause; the twenty-third: the cause then hid every reason for good).
        foreach (var (width, height) in new[] { (80, 24), (60, 18) })
        {
            string[] rows = fixture.Frame(width, height).Split('\n');
            int first = Array.FindIndex(rows, row => row.StartsWith("The two folders overlap: ", StringComparison.Ordinal));
            int reason = Array.FindIndex(rows, row => row.StartsWith("Reason  a.txt: Only in the source", StringComparison.Ordinal));
            Assert.True(first > 0 && reason > first, string.Join('\n', rows));
            Assert.Equal("The two folders overlap: one is inside the other. Synchronizing them could copy a folder into itself, " +
                "or remove the source as an item only in the target.",
                string.Join(" ", rows[first..reason].Select(row => row.TrimEnd())));
            Assert.Equal("Synchronize is not offered; the note above says why.", rows[height - 2].TrimEnd());
            Assert.Equal("Up/Down PgUp/PgDn Rows  Esc Back", rows[height - 1].TrimEnd());
            // Nothing can be included, so no row offers a box.
            Assert.Contains(rows, row => row.StartsWith(">  -  copy    a.txt", StringComparison.Ordinal));
            Assert.DoesNotContain(rows, row => row.Contains("[x]", StringComparison.Ordinal));
        }
        // Only the rows and Esc work, as the footer says: Enter, the mode, the direction and inclusion change nothing.
        string before = fixture.Frame(60, 18);
        foreach (string key in new[] { "Enter", "M", "D", "P", "Space" }) fixture.Key(key);
        Assert.Equal(before, fixture.Frame(60, 18));
        // The focus moves, and the next row's reason shows whole under the cause, which stays.
        fixture.Key("Down");
        string moved = fixture.Frame(60, 18);
        Assert.Contains("Reason  inside/: Only in the source", moved, StringComparison.Ordinal);
        Assert.Contains("The two folders overlap: ", moved, StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.False(File.Exists(Path.Join(fixture.Source, "inside", "a.txt")));
    }

    /// <summary>As if the target folder were a bind mount of the source: the same folder under another path.</summary>
    private sealed class SameFolderAs(string path, string folder) : UnixFileOperations
    {
        public override string? GetFileIdentity(string candidate) =>
            base.GetFileIdentity(string.Equals(Path.GetFullPath(candidate), path, StringComparison.Ordinal) ? folder : candidate);
    }

    [Fact]
    public void A_folder_under_another_path_is_not_offered_for_synchronizing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-bind");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        // Neither the paths nor their final paths overlap; only the identities say the target is the source.
        fixture.Start((files, providers) => new JobManager(
            new SameFolderAs(Path.GetFullPath(fixture.Destination), fixture.Source) { TrashFor = _ => fixture.Trash },
            providers, fixture.Paths!.Journals));
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)));
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal) &&
            frame.Contains("under another path", StringComparison.Ordinal)), fixture.Frame());
        string[] rows = fixture.Frame(60, 18).Split('\n');
        int first = Array.FindIndex(rows, row => row.StartsWith("The two folders overlap: ", StringComparison.Ordinal));
        int reason = Array.FindIndex(rows, row => row.StartsWith("Reason  a.txt: Only in the source", StringComparison.Ordinal));
        Assert.True(first > 0 && reason > first, string.Join('\n', rows));
        Assert.Equal("The two folders overlap: one lies inside the other under another path, such as a bind mount. " +
            "Synchronizing them could copy a folder into itself, or remove the source as an item only in the target.",
            string.Join(" ", rows[first..reason].Select(row => row.TrimEnd())));
        Assert.Equal("Synchronize is not offered; the note above says why.", rows[16].TrimEnd());
        Assert.Equal("Up/Down PgUp/PgDn Rows  Esc Back", rows[17].TrimEnd());
        fixture.Key("Enter");
        Assert.Empty(fixture.Journals());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.txt")));
    }

    [Fact]
    public void Any_key_but_Enter_ends_its_refusal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-refusal-key");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)));
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal) &&
            frame.Contains("copy 1", StringComparison.Ordinal)), fixture.Frame());
        // The only row left out, Enter is refused above the plan: nothing would act, so it asks nothing first.
        fixture.Key("Space");
        fixture.Key("Enter");
        Assert.Null(fixture.Session.OpenQuestionForTests);
        string[] refused = fixture.Frame(60, 18).Split('\n');
        Assert.Contains(refused, row => row.StartsWith("Nothing is included, so nothing would change.", StringComparison.Ordinal));
        Assert.Equal("nothing to do", refused[16].TrimEnd());
        // Space includes it again and ends the refusal: the note and the plan agree (the twenty-third review).
        fixture.Key("Space");
        string[] included = fixture.Frame(60, 18).Split('\n');
        Assert.DoesNotContain(included, row => row.Contains("Nothing is included", StringComparison.Ordinal));
        Assert.Contains(included, row => row.StartsWith("Reason  a.txt: Only in the source", StringComparison.Ordinal));
        Assert.Equal("copy 1", included[16].TrimEnd());
        Assert.Empty(fixture.Journals());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.txt")));
    }

    [Fact]
    public void Folders_that_match_offer_only_Esc()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-match");
        var when = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        foreach (string folder in new[] { fixture.Source, fixture.Destination })
        {
            string file = Path.Join(folder, "a.txt");
            File.WriteAllText(file, "same");
            File.SetLastWriteTimeUtc(file, when);
        }
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Split("a.txt", StringSplitOptions.None).Length >= 3));
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("The folders match: nothing to synchronize.", StringComparison.Ordinal)),
            fixture.Frame());
        // Nothing to review: the footer offers Esc alone, and no other key changes the page.
        string before = fixture.Frame(60, 18);
        string[] rows = before.Split('\n');
        Assert.Equal("nothing to do", rows[16].TrimEnd());
        Assert.Equal("Esc Back", rows[17].TrimEnd());
        foreach (string key in new[] { "Enter", "M", "D", "Space", "Down" }) fixture.Key(key);
        Assert.Equal(before, fixture.Frame(60, 18));
        fixture.Key("Escape");
        Assert.DoesNotContain("SYNCHRONIZE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void A_long_refusal_is_drawn_whole_and_the_next_page_skips_no_row()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("sync-long-refusal");
        for (int i = 0; i < 30; i++) File.WriteAllText(Path.Join(fixture.Source, $"file{i:D2}.c"), "c");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("file00.c", StringComparison.Ordinal)));
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal) &&
            frame.Contains("Rows ", StringComparison.Ordinal)), fixture.Frame());
        // A refusal as long as one naming a deep path takes five lines at 60 columns: every word stands above the verdict,
        // and the list gives up the rows, keeping its own.
        string refusal = string.Join(" ", Enumerable.Range(1, 40).Select(i => $"word{i:D2}"));
        fixture.Session.RefuseSyncForTests(TerminalEvidence.OutsideText(refusal));
        string[] rows = fixture.Frame(60, 18).Split('\n');
        int first = Array.FindIndex(rows, row => row.StartsWith("word01 ", StringComparison.Ordinal));
        Assert.True(first > 0, string.Join('\n', rows));
        Assert.Equal(refusal, string.Join(" ", rows[first..16].Select(row => row.TrimEnd())));
        Assert.Equal(5, 16 - first);
        var shown = System.Text.RegularExpressions.Regex.Match(string.Join('\n', rows), @"Rows (\d+)-(\d+)/30");
        Assert.True(shown.Success, string.Join('\n', rows));
        int last = int.Parse(shown.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(rows[..first], row => row.Contains($"file{last - 1:D2}.c", StringComparison.Ordinal));
        // The first move ends it; the page it steps, the shorter list's, starts no later than the row after the last shown.
        fixture.Key("PageDown");
        string after = fixture.Frame(60, 18);
        Assert.DoesNotContain("word01", after, StringComparison.Ordinal);
        var next = System.Text.RegularExpressions.Regex.Match(after, @"Rows (\d+)-(\d+)/30");
        Assert.True(next.Success, after);
        Assert.True(int.Parse(next.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= last + 1, after);
        Assert.Empty(fixture.Journals());
    }
}
