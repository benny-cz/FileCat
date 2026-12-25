using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>Disk usage (D) over the shared analysis engine: sizes and shares by folder, measures, drill-down and Go to.</summary>
public sealed class TerminalDiskUsageTests
{
    [Fact]
    public void D_lists_a_folder_by_size_opens_subfolders_switches_measures_and_goes_to_an_item()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage");
        string photos = Path.Join(fixture.Source, "photos");
        Directory.CreateDirectory(photos);
        File.WriteAllBytes(Path.Join(photos, "one.raw"), new byte[3000]);
        File.WriteAllBytes(Path.Join(photos, "two.raw"), new byte[1000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "big.iso"), new byte[5000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "tiny.txt"), new byte[10]);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("tiny.txt", StringComparison.Ordinal)));

        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE", StringComparison.Ordinal) &&
            f.Contains("Done:", StringComparison.Ordinal) && f.Contains("measure: on disk", StringComparison.Ordinal)), fixture.Frame());

        // File size: 5,000 + 4,000 + 10 bytes, largest first, each with its share of the folder.
        fixture.Key("M");
        Assert.True(fixture.WaitFor(f => f.Contains("measure: file size", StringComparison.Ordinal) &&
            f.Contains("55.5%", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame();
        int big = frame.IndexOf("big.iso", StringComparison.Ordinal), folder = frame.IndexOf("photos/", StringComparison.Ordinal),
            tiny = frame.IndexOf("tiny.txt", StringComparison.Ordinal);
        Assert.True(big >= 0 && big < folder && folder < tiny, frame);
        Assert.Contains("8.8 KiB", frame, StringComparison.Ordinal);
        Assert.Contains("44.4%", frame, StringComparison.Ordinal);
        Assert.StartsWith("> ", frame.Split('\n').First(line => line.Contains("big.iso", StringComparison.Ordinal)), StringComparison.Ordinal);

        // Enter opens photos/; its two files split 3:1.
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("one.raw", StringComparison.Ordinal) && f.Contains("75.0%", StringComparison.Ordinal) &&
            f.Contains("25.0%", StringComparison.Ordinal) && !f.Contains("big.iso", StringComparison.Ordinal)), fixture.Frame());

        // Unique size, then file counts: one file each.
        fixture.Key("M");
        fixture.Key("M");
        Assert.True(fixture.WaitFor(f => f.Contains("measure: files", StringComparison.Ordinal) &&
            f.Contains("50.0%", StringComparison.Ordinal)), fixture.Frame());

        // Backspace returns to the folder with photos/ still focused; G opens it in the panel.
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(f => f.Contains("big.iso", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("G");
        Assert.True(fixture.WaitFor(f => f.Contains("ACTIVE", StringComparison.Ordinal) &&
            f.Contains("Focused \"photos\"; D returns to the analysis", StringComparison.Ordinal) &&
            f.Contains(">  photos/", StringComparison.Ordinal)), fixture.Frame());
        // The analysis stayed open: D comes back to it without reading again (the third review), and R reads it again.
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE", StringComparison.Ordinal) &&
            f.Contains("The analysis as it was read; R reads it again.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(f => f.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        // Back on the panels the disk-usage hint is gone, so the focused item's line shows (M-31): R there would start
        // another command.
        Assert.Equal("", fixture.Session!.StatusForTests);
        Assert.DoesNotContain("R reads it again", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Equal(3000, new FileInfo(Path.Join(photos, "one.raw")).Length);
    }

    [Fact]
    public void An_unreadable_folder_is_counted_and_Escape_closes_without_a_write()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        if (Environment.UserName == "root") { Assert.Skip("Root reads any folder."); return; }
        using var fixture = new TerminalSessionFixture("usage-locked");
        string locked = Path.Join(fixture.Source, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllBytes(Path.Join(locked, "secret.bin"), new byte[2048]);
        File.WriteAllBytes(Path.Join(fixture.Source, "open.bin"), new byte[100]);
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            fixture.Start();
            Assert.True(fixture.WaitFor(frame => frame.Contains("open.bin", StringComparison.Ordinal)));
            fixture.Key("D");
            Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal) &&
                f.Contains("1 not read", StringComparison.Ordinal) && f.Contains("(I lists them)", StringComparison.Ordinal)), fixture.Frame());
            // The issue says why and what to do (L-24): the cause I-01 recorded, its advice, and the recorded code.
            fixture.Key("I");
            fixture.Key("Enter");
            string detail = fixture.Frame(120, 30);
            Assert.Contains("Issue 1 of 1", detail, StringComparison.Ordinal);
            Assert.DoesNotContain("complete evidence", detail, StringComparison.Ordinal);
            Assert.Contains("Reason  could not be listed: access denied", detail, StringComparison.Ordinal);
            Assert.Contains("What to do  Your account cannot read it.", detail, StringComparison.Ordinal);
            Assert.Contains("Recorded as  enumeration-access-denied", detail, StringComparison.Ordinal);
            fixture.Key("Escape");
            fixture.Key("I");
            fixture.Key("Escape");
            Assert.True(fixture.WaitFor(f => f.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
            Assert.Empty(fixture.Journals());
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void A_boundary_issue_opens_its_complete_path_at_60_columns_without_a_write()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-issue-path");
        string name = "a-boundary-link-with-a-fully-visible-tail.txt";
        string link = Path.Join(fixture.Source, name);
        Directory.CreateSymbolicLink(link, fixture.Destination);
        File.WriteAllText(Path.Join(fixture.Source, "kept.txt"), "unchanged");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("kept.txt", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("not entered", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("I");
        string list = fixture.Frame(60, 18);
        Assert.Contains("1 item not read or not entered", list, StringComparison.Ordinal);
        Assert.Contains("Enter Full path", list, StringComparison.Ordinal);
        fixture.Key("Enter");
        string detail = fixture.Frame(60, 18);
        Assert.Contains("Issue 1 of 1", detail, StringComparison.Ordinal);
        Assert.Contains("Reason  a link: not followed", detail, StringComparison.Ordinal);
        // A boundary is not a failure; the detail says what it means instead of advising a rescan (L-24).
        Assert.Contains("What to do  Nothing failed: links are not", detail, StringComparison.Ordinal);
        Assert.Contains(name, detail, StringComparison.Ordinal);

        fixture.Key("Escape");
        Assert.Contains("Enter Full path", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("I");
        Assert.Contains("DISK USAGE", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("ACTIVE", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Equal("unchanged", File.ReadAllText(Path.Join(fixture.Source, "kept.txt")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Help_describes_disk_usage()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-help");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)));
        fixture.Key("F1");
        string help = fixture.Frame(200, 400);
        Assert.Contains("DISK USAGE", help, StringComparison.Ordinal);
        Assert.Contains("G opens the focused item's folder", help, StringComparison.Ordinal);
        Assert.Contains("E reviews an export", help, StringComparison.Ordinal);
    }

    [Fact]
    public void E_exports_the_reviewed_captured_view_to_a_new_report_and_keeps_an_existing_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-export");
        File.WriteAllText(Path.Join(fixture.Source, "alpha.txt"), "first captured bytes");
        string report = Path.Join(fixture.Destination, "usage.csv");
        fixture.Start();
        Assert.True(fixture.WaitFor(f => f.Contains("alpha.txt", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(report);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
        string review = fixture.Frame();
        Assert.Contains("Format       CSV", review, StringComparison.Ordinal);
        Assert.Contains("Destination", review, StringComparison.Ordinal);
        Assert.Contains("Enter Export", review, StringComparison.Ordinal);
        Assert.False(File.Exists(report));
        // L-27: Enter writes the report. The Enter that opened the review was its own key, so it asks first and Y answers (C-01).
        fixture.Key("Enter");
        fixture.Key("Y");
        Assert.True(fixture.WaitFor(f => f.Contains("Wrote ", StringComparison.Ordinal) && File.Exists(report)), fixture.Frame());
        string first = File.ReadAllText(report);
        Assert.Contains("alpha.txt", first, StringComparison.Ordinal);
        Assert.Equal("first captured bytes", File.ReadAllText(Path.Join(fixture.Source, "alpha.txt")));
        Assert.Empty(fixture.Journals());

        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session.OnPaste(report);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Enter Export", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        fixture.Key("Y");
        Assert.True(fixture.WaitFor(f => f.Contains("Report was not confirmed:", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(first, File.ReadAllText(report));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void E_refuses_private_state_and_escape_from_review_creates_nothing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-export-refusal");
        File.WriteAllText(Path.Join(fixture.Source, "only.txt"), "kept");
        fixture.Start();
        Assert.True(fixture.WaitFor(f => f.Contains("only.txt", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(Path.Join(fixture.Paths!.Scratch, "usage.md"));
        // FileCat's private state is refused at once; the path's own refusal is read off the loop after it (review round 2, #3).
        fixture.Key("Enter");
        Assert.Contains("Choose an ordinary output folder outside FileCat's private state.", fixture.Frame(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Join(fixture.Paths.Scratch, "usage.md")));
        fixture.Key("U", KeyMods.Ctrl);
        string external = Path.Join(fixture.Destination, "safe.md");
        fixture.Session.OnPaste(external);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Enter Export", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Contains("DISK USAGE", fixture.Frame(), StringComparison.Ordinal);
        Assert.False(File.Exists(external));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void E_reads_its_path_checks_off_the_loop_refuses_a_link_and_writes_nothing_where_a_folder_is_silent()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-export-checks");
        File.WriteAllText(Path.Join(fixture.Source, "only.txt"), "kept");
        string link = Path.Join(fixture.Source, "lnk");
        Directory.CreateSymbolicLink(link, fixture.Destination);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(f => f.Contains("only.txt", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        // A path through a link: the refusal arrives through the check read off the loop (review round 3, L13).
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(Path.Join(link, "usage.md"));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => fixture.Frame(200, 24).Contains("Links are unavailable in the private copy fixture.",
            StringComparison.Ordinal)), fixture.Frame(200, 24));
        Assert.False(File.Exists(Path.Join(fixture.Destination, "usage.md")));
        // A folder that does not answer in time: nothing is written, and the page says so.
        string late = Path.Join(fixture.Destination, "late.md");
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(late);
        session.PathCheckDeadline = TimeSpan.FromMilliseconds(300);
        using (HeldLane.Check(session.IoForTests, late))
        {
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(_ => fixture.Frame(200, 24).Contains("The output folder did not answer; nothing was written.",
                StringComparison.Ordinal)), fixture.Frame(200, 24));
        }
        session.PathCheckDeadline = TimeSpan.FromSeconds(10);
        Assert.DoesNotContain("Enter Export", fixture.Frame(200, 24), StringComparison.Ordinal);
        Assert.False(File.Exists(late));
    }

    [Fact]
    public void E_redacts_source_names_when_the_review_requests_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-export-redact");
        File.WriteAllText(Path.Join(fixture.Source, "personal-label.txt"), "contents");
        string report = Path.Join(fixture.Destination, "redacted.md");
        fixture.Start();
        Assert.True(fixture.WaitFor(f => f.Contains("personal-label.txt", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(report);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("R");
        Assert.Contains("redacted from output", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        fixture.Key("Y");
        Assert.True(fixture.WaitFor(f => f.Contains("Wrote ", StringComparison.Ordinal) && File.Exists(report)), fixture.Frame());
        string contents = File.ReadAllText(report);
        Assert.DoesNotContain("personal-label", contents, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Source, contents, StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void E_exports_the_opened_folder_scope_without_a_sibling()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-export-scope");
        string child = Path.Join(fixture.Source, "chosen");
        Directory.CreateDirectory(child);
        File.WriteAllBytes(Path.Join(child, "inside.bin"), new byte[4096]);
        File.WriteAllBytes(Path.Join(fixture.Source, "outside.bin"), new byte[16]);
        string report = Path.Join(fixture.Destination, "chosen.csv");
        fixture.Start();
        Assert.True(fixture.WaitFor(f => f.Contains("chosen/", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal) && f.Contains("chosen/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("inside.bin", StringComparison.Ordinal) && !f.Contains("outside.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(report);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("chosen", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        fixture.Key("Y");
        Assert.True(fixture.WaitFor(f => f.Contains("Wrote ", StringComparison.Ordinal) && File.Exists(report)), fixture.Frame());
        string text = File.ReadAllText(report);
        Assert.Contains("inside.bin", text, StringComparison.Ordinal);
        Assert.DoesNotContain("outside.bin", text, StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }
}
