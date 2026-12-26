using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Terminal.Tests;

public sealed class TerminalImageRecoveryTests
{
    private static string Image(TerminalSessionFixture fixture)
    {
        string path = Path.Join(fixture.Source, "deleted.img");
        using var input = new GZipStream(File.OpenRead(Path.Join(AppContext.BaseDirectory, "TestData", "Recovery", "fat12.img.gz")),
            CompressionMode.Decompress);
        using var output = File.Create(path);
        input.CopyTo(output);
        return path;
    }

    private static void OpenTiny(TerminalSessionFixture fixture)
    {
        fixture.Start();
        Assert.True(fixture.WaitListed("deleted.img"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("R");
        // A one-volume image opens straight into its volume, as on the desktop.
        Assert.True(fixture.WaitFor(frame => frame.Contains("tiny.txt", StringComparison.Ordinal) && frame.Contains("5 items", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("S");
        fixture.Type("tiny.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(">  tiny.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Up");
        fixture.Key("Down");
    }

    private static byte[] TinyBytes()
    {
        var bytes = new List<byte>();
        for (int line = 0; bytes.Count < 60; line++) bytes.AddRange(Encoding.UTF8.GetBytes($"tiny.txt:{line:D8}\n"));
        return bytes.Take(60).ToArray();
    }

    private static byte[] Expected(string name, int length)
    {
        var bytes = new List<byte>(length + 32);
        for (int line = 0; bytes.Count < length; line++) bytes.AddRange(Encoding.UTF8.GetBytes($"{name}:{line:D8}\n"));
        return bytes.Take(length).ToArray();
    }

    [Fact]
    public void Image_scan_views_and_recovers_reviewed_deleted_bytes_without_changing_the_image()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-recovery");
        string image = Image(fixture);
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(image));
        OpenTiny(fixture);
        // The focus line names the state as the list's tags do.
        Assert.Contains("[recoverable]", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("DELETED-ITEM EVIDENCE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("tiny.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("tiny.txt:0000", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RECOVER / IMAGE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F3");
        Assert.Contains("Recoverable", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F3");
        fixture.Key("Enter");
        string recovered = Path.Join(fixture.Destination, "tiny.txt");
        Assert.True(fixture.WaitIdle(() => File.Exists(recovered)), fixture.Frame());
        Assert.Equal(TinyBytes(), File.ReadAllBytes(recovered));
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(image)));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);

        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F2");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 2), fixture.Frame());
        Assert.Equal(TinyBytes(), File.ReadAllBytes(recovered));
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(image)));
        Assert.Contains(fixture.Journals(), path =>
            File.ReadAllText(path).Contains("\"state\":\"CompletedWithIssues\"", StringComparison.Ordinal));
    }

    /// <summary>The frame's text with each row trimmed and joined, so a wrapped sentence reads as one.</summary>
    private static string Joined(string frame) => string.Join(" ", frame.Split('\n').Select(line => line.Trim()));

    private static string Narrow(TerminalSessionFixture fixture) => fixture.Frame(60, 18);

    private static bool UntilNarrow(TerminalSessionFixture fixture, string text) =>
        SpinWait.SpinUntil(() => Narrow(fixture).Contains(text, StringComparison.Ordinal), TimeSpan.FromSeconds(10));

    /// <summary>
    /// Paging down from the top and up from the end shows every evidence line in turn, none skipped: a page that starts
    /// inside a section shows one line fewer under its repeated heading, and Page Up skipped those (the ninth review).
    /// </summary>
    private static void AssertPagingCoversEveryLine(TerminalSessionFixture fixture)
    {
        static (int First, int Last, int Total) Range(string frame)
        {
            var match = Regex.Match(frame, @"Evidence lines (\d+)-(\d+)/(\d+)");
            Assert.True(match.Success, frame);
            return (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value));
        }
        foreach (bool down in new[] { true, false })
        {
            fixture.Key(down ? "Home" : "End");
            var seen = new HashSet<int>();
            var (first, last, total) = Range(Narrow(fixture));
            for (int step = 0; step < 20; step++)
            {
                for (int line = first; line <= last; line++) seen.Add(line);
                if (down ? last >= total : first <= 1) break;
                fixture.Key(down ? "PageDown" : "PageUp");
                (first, last, total) = Range(Narrow(fixture));
            }
            Assert.Equal(Enumerable.Range(1, total), seen.Order());
        }
    }

    /// <summary>Focus a row by name and clear the search status, so the focus line describes the row.</summary>
    private static void FocusByName(TerminalSessionFixture fixture, string name)
    {
        fixture.Key("S");
        fixture.Type(name);
        fixture.Key("Enter");
        Assert.True(UntilNarrow(fixture, ">  " + name), Narrow(fixture));
        fixture.Key("Up");
        fixture.Key("Down");
    }

    [Fact]
    public void Narrow_recovery_screens_keep_guidance_warnings_states_and_counts_whole()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-recovery-narrow");
        string image = Image(fixture);
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(image));
        fixture.Start();
        Assert.True(UntilNarrow(fixture, "deleted.img"), Narrow(fixture));
        fixture.Key("End");
        Narrow(fixture);
        fixture.Key("R");
        // A one-volume image opens straight into its volume; its tab is named by the image; what to do next is whole.
        Assert.True(UntilNarrow(fixture, "5 items"), Narrow(fixture));
        string panel = Narrow(fixture);
        Assert.Contains("[2:deleted.img]", panel, StringComparison.Ordinal);
        Assert.Contains("Read-only. On a file: Enter evidence, F3 view, F5 recover.", panel, StringComparison.Ordinal);
        // A file whose rest was not found where FAT's one-run guess looked says so in the list: incomplete, not lost.
        Assert.Contains("frag-a.bin [incomplete]", panel, StringComparison.Ordinal);
        FocusByName(fixture, "frag-a.bin");
        Assert.Contains("\"frag-a.bin\"  [incomplete]  24.0 KiB of 40.0 KiB not found", Narrow(fixture), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(UntilNarrow(fixture, "Ready."), Narrow(fixture));
        string partial = Narrow(fixture);
        Assert.Contains("> 1. \"frag-a.bin\"  40.0 KiB [24.0 KiB not found]", partial, StringComparison.Ordinal);
        Assert.Contains("1 file incomplete: bytes not found are zero-filled.", partial, StringComparison.Ordinal);
        // From quotes the image alone; FileCat's "deleted items" follows unquoted.
        Assert.Contains("deleted.img\" › deleted items", partial, StringComparison.Ordinal);
        // Its details name the volume, its path inside the volume, and where the zeros will be, in this screen's sizes.
        fixture.Key("F3");
        string partialDetails = Joined(fixture.Frame(60, 30));
        Assert.Contains("SOURCE · file in volume 1 (FAT12) of the read-only image", partialDetails, StringComparison.Ordinal);
        Assert.Contains("\"/frag-a.bin\"", partialDetails, StringComparison.Ordinal);
        Assert.Contains("24.0 KiB of 40.0 KiB were not found: the one run FileCat reads continues into space other data uses now; those bytes are zero-filled.", partialDetails,
            StringComparison.Ordinal);
        // Its state comes first, so a 60x18 screen shows it: what is not found and where the zero-filled range is.
        Assert.StartsWith("Incomplete: 24.0 KiB not found, zero-filled at file offsets 0x4000-0x9FFF", Joined(Narrow(fixture)).Split("RECOVER / IMAGE")[1]
            .Split("Roots: 1 file (40.0 KiB)")[1].TrimStart(), StringComparison.Ordinal);
        // Esc goes back one level (M-56): from the details to the review, then out of it.
        fixture.Key("Escape");
        Assert.Contains("RECOVER / IMAGE", Narrow(fixture), StringComparison.Ordinal);
        Assert.Contains("F3 Details", Narrow(fixture), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("Recovery review closed; nothing was written.", Narrow(fixture), StringComparison.Ordinal);
        // Its evidence page lists where the zeros are, and the viewer says so on its state line.
        fixture.Key("Enter");
        string lost = fixture.Frame(60, 40);
        Assert.Contains("Size      40.0 KiB (40,960 bytes); 24.0 KiB zero-filled", Joined(lost), StringComparison.Ordinal);
        Assert.Contains("ZERO-FILLED RANGES (offsets in the file)", lost, StringComparison.Ordinal);
        Assert.Contains("0x4000-0x9FFF  24.0 KiB", lost, StringComparison.Ordinal);
        // The runs behind that state: where each lies in the image and what holds that place now.
        Assert.Contains("DATA RUNS (offsets in the image)", lost, StringComparison.Ordinal);
        Assert.Contains("16.0 KiB  unallocated now", lost, StringComparison.Ordinal);
        Assert.Contains("24.0 KiB  in use by other data now", lost, StringComparison.Ordinal);
        // Past the first cluster the run is FileCat's guess, and the page says so.
        Assert.Contains("Only the first cluster (0xD200) is recorded; the rest of this one run is FileCat's guess; each part's line says what holds it now.",
            Joined(lost), StringComparison.Ordinal);
        Assert.Contains("24.0 KiB of 40.0 KiB were not found: the one run FileCat reads continues into space other data uses now; those bytes are zero-filled.", Joined(lost),
            StringComparison.Ordinal);
        Narrow(fixture);
        AssertPagingCoversEveryLine(fixture);
        // The viewer keeps where the zeros are on screen while it moves, not as a message the next key replaces.
        fixture.Key("F3");
        Assert.True(UntilNarrow(fixture, "INCOMPLETE: bytes 0x4000-0x9FFF not found, zero-filled"), Narrow(fixture));
        // The narrow text footer names Home/End as the hex one does; : moves to the second row (the eleventh review).
        string text = Narrow(fixture);
        Assert.Contains("Up/Down PgUp/PgDn Home/End  Left/Right Pan  / Find  n/N Hits", text, StringComparison.Ordinal);
        Assert.Contains("Tab Hex  Shift+H Help", text, StringComparison.Ordinal);
        fixture.Key("Tab");
        fixture.Key("PageDown");
        string hex = Narrow(fixture);
        Assert.Contains("INCOMPLETE: bytes 0x4000-0x9FFF not found, zero-filled", hex, StringComparison.Ordinal);
        Assert.Contains("Up/Down PgUp/PgDn Home/End  / Find  n/N Hits  : Go to", hex, StringComparison.Ordinal);
        // Both views name I alike at 60 columns, where the text view's second row needs the room for :.
        Assert.Contains("Shift+H Help", hex, StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");

        FocusByName(fixture, "tiny.txt");
        fixture.Key("Enter");
        Assert.Contains("Up/Down PgUp/PgDn Home/End  F3 View  F5 Recover  Esc Back", Narrow(fixture), StringComparison.Ordinal);
        // A taller frame shows every line: the image, volume and item apart; the entry's size and times with their basis;
        // an explicit line when no notes were recorded; and every line whole, none cut with "...".
        string evidence = fixture.Frame(60, 40);
        Assert.Contains("DELETED-ITEM EVIDENCE", evidence, StringComparison.Ordinal);
        Assert.Contains("Volume    1, FAT12", evidence, StringComparison.Ordinal);
        Assert.Contains("Item      \"/tiny.txt\"", evidence, StringComparison.Ordinal);
        Assert.Contains("Size      60 B", evidence, StringComparison.Ordinal);
        Assert.Contains("FAT records local time with no time zone, and modified times only to 2 seconds.", Joined(evidence),
            StringComparison.Ordinal);
        Assert.Contains("60 B  unallocated now", evidence, StringComparison.Ordinal);
        Assert.Contains("NOTES", evidence, StringComparison.Ordinal);
        // A whole file's notes say why its bytes should be its own, not a bare placeholder under "Recoverable".
        Assert.Contains("Its space is unallocated now: these should be its own bytes, unless something wrote and freed that space since.",
            Joined(evidence), StringComparison.Ordinal);
        Assert.Contains("F3 views its bytes; F5 reviews a copy to the TARGET folder.", Joined(evidence), StringComparison.Ordinal);
        Assert.DoesNotContain("...", evidence, StringComparison.Ordinal);
        Narrow(fixture);
        // F3 and F5 act on this very item from its evidence page; the viewer returns to the page.
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("tiny.txt:0000", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("DELETED-ITEM EVIDENCE", Narrow(fixture), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(UntilNarrow(fixture, "Ready."), Narrow(fixture));
        string review = Narrow(fixture);
        Assert.Contains("RECOVER / IMAGE  1 item from deleted.img", review, StringComparison.Ordinal);
        Assert.Contains("> 1. \"tiny.txt\"  60 B", review, StringComparison.Ordinal);
        Assert.Contains("Roots: 1 file (60 B)", review, StringComparison.Ordinal);
        Assert.Contains("Existing names: ASK, each decided in Operations.", review, StringComparison.Ordinal);
        Assert.Contains("Roots 1-1/1   Up/Down Select   PgUp/PgDn Page", review, StringComparison.Ordinal);
        Assert.Contains("Ready. Each file appears in TARGET only once it is fully written; F3 Details shows each root's source and state.",
            Joined(review), StringComparison.Ordinal);
        Assert.Contains("Enter Recover  F2 Ask/Skip existing  F3 Details  Esc Cancel", review, StringComparison.Ordinal);
        // Only the From and To lines may shorten a long path at its start; every other row is whole.
        Assert.DoesNotContain(review.Split('\n'), line => !line.StartsWith("From ", StringComparison.Ordinal) &&
            !line.StartsWith("To ", StringComparison.Ordinal) && line.Contains("...", StringComparison.Ordinal));
        fixture.Key("F3");
        string narrowDetails = Narrow(fixture);
        Assert.Contains("Up/Down PgUp/PgDn  Left/Right Root", narrowDetails, StringComparison.Ordinal);
        // Home and End jump in the details as on the evidence pages (the eleventh review found the review ignoring them).
        Assert.Matches(@"Lines 1-\d+/\d+", narrowDetails);
        fixture.Key("End");
        var end = Regex.Match(Narrow(fixture), @"Lines (\d+)-(\d+)/(\d+)");
        Assert.True(end.Success && end.Groups[2].Value == end.Groups[3].Value && end.Groups[1].Value != "1", end.Value);
        fixture.Key("Home");
        Assert.Matches(@"Lines 1-\d+/\d+", Narrow(fixture));
        Assert.Contains("Enter Recover  F2 Ask/Skip existing  F3/Esc List", narrowDetails, StringComparison.Ordinal);
        // With the details open, the verdict does not name F3 Details, and the destination fits at 60x18.
        Assert.DoesNotContain("F3 Details shows", Joined(narrowDetails), StringComparison.Ordinal);
        Assert.Contains("DESTINATION · proposed name in TARGET", narrowDetails, StringComparison.Ordinal);
        // A taller frame shows every detail line at once; an item without notes shows its state alone, not "State:".
        string details = fixture.Frame(60, 30);
        Assert.Contains("Recoverable", details, StringComparison.Ordinal);
        Assert.DoesNotContain("Recoverable:", details, StringComparison.Ordinal);

        // Esc from a review opened on the evidence page returns to that page, as Esc from its viewer does, and says there
        // that nothing was written; with the details open, the first Esc returns to the review (M-56).
        fixture.Key("Escape");
        Assert.Contains("F3 Details", Narrow(fixture), StringComparison.Ordinal);
        fixture.Key("Escape");
        string back = Narrow(fixture);
        Assert.Contains("DELETED-ITEM EVIDENCE", back, StringComparison.Ordinal);
        Assert.Contains("Recovery review closed; nothing was written.", back, StringComparison.Ordinal);
        // The message keeps the line range beside it at both sizes, so a line below it is never hidden without a sign:
        // at 80x24 the read-only sentence was (the eleventh review).
        foreach (string page in new[] { back, fixture.Frame(80, 24) })
        {
            var range = Regex.Match(page, @"Recovery review closed; nothing was written\.  Lines 1-(\d+)/(\d+)");
            Assert.True(range.Success, page);
            if (range.Groups[1].Value == range.Groups[2].Value)
                Assert.Contains("The source image is never changed by viewing or recovery.", Joined(page), StringComparison.Ordinal);
        }
        fixture.Key("Escape");
        Assert.Contains("\"tiny.txt\"  [recoverable]  60 B", Narrow(fixture), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Join(fixture.Destination, "tiny.txt")));
        Assert.Empty(fixture.Journals());
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(image)));
    }

    [Fact]
    public void Replaced_image_after_review_refuses_recovery_before_any_output_is_written()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-replaced");
        string image = Image(fixture);
        OpenTiny(fixture);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        string old = image + ".original";
        File.Move(image, old);
        File.Copy(old, image);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length > 0), fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "tiny.txt")));
        Assert.Equal(SHA256.HashData(File.ReadAllBytes(old)), SHA256.HashData(File.ReadAllBytes(image)));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        fixture.Key("F12");
        string failedFrame = fixture.Frame(100, 40);
        Assert.Contains("Not copied: a selected source changed", failedFrame, StringComparison.Ordinal);
        Assert.Contains("Failed · D details; check committed roots above", failedFrame, StringComparison.Ordinal);
        Assert.DoesNotContain("Accounted  99%", failedFrame, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Failed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaving_image_recovery_review_does_not_create_output_or_a_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-cancel-review");
        Image(fixture);
        OpenTiny(fixture);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RECOVER / IMAGE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.False(File.Exists(Path.Join(fixture.Destination, "tiny.txt")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void An_overwritten_file_says_so_in_its_row_on_F5_and_on_its_evidence_page()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-overwritten");
        string image = Image(fixture);
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(image));
        fixture.Start();
        Assert.True(UntilNarrow(fixture, "deleted.img"), Narrow(fixture));
        fixture.Key("End");
        fixture.Key("R");
        Assert.True(UntilNarrow(fixture, "5 items"), Narrow(fixture));
        FocusByName(fixture, "old");
        fixture.Key("Enter");
        Assert.True(UntilNarrow(fixture, "overwritten.txt"), Narrow(fixture));
        // The row names which way it is unavailable, not a plain [gone].
        string panel = Narrow(fixture);
        Assert.Contains("[overwritten]", panel, StringComparison.Ordinal);
        Assert.DoesNotContain("[gone]", panel, StringComparison.Ordinal);
        FocusByName(fixture, "overwritten.txt");
        // F5 on it alone says why there is nothing to recover, instead of asking to clear a mark that was never set.
        fixture.Key("F5");
        Assert.True(UntilNarrow(fixture, "Its start is overwritten; nothing to recover."), Narrow(fixture));
        Assert.DoesNotContain("RECOVER / IMAGE", Narrow(fixture), StringComparison.Ordinal);
        // Its evidence page shows that other data holds its place now, and that nothing can be viewed or recovered.
        fixture.Key("Enter");
        string evidence = fixture.Frame(60, 40);
        Assert.Contains("in use by other data now", evidence, StringComparison.Ordinal);
        Assert.Contains("No file content is available for F3 or F5.", evidence, StringComparison.Ordinal);
        // At the end of the page, the section it starts in keeps its heading, and the last line still shows.
        Narrow(fixture);
        fixture.Key("End");
        string end = Narrow(fixture);
        Assert.Contains("DATA RUNS (offsets in the image), continued", end, StringComparison.Ordinal);
        Assert.Contains("The source image is never changed by viewing or recovery.", end, StringComparison.Ordinal);
        AssertPagingCoversEveryLine(fixture);
        string keys = Narrow(fixture).TrimEnd('\n').Split('\n')[^1];
        Assert.Contains("Esc Back", keys, StringComparison.Ordinal);
        Assert.DoesNotContain("F3", keys, StringComparison.Ordinal);
        Assert.DoesNotContain("F5", keys, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("overwritten.txt", Narrow(fixture), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(image)));
    }

    [Fact]
    public void A_deleted_folder_says_what_it_holds_and_that_F5_recovers_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-deleted-folder");
        Image(fixture);
        fixture.Start();
        Assert.True(UntilNarrow(fixture, "deleted.img"), Narrow(fixture));
        fixture.Key("End");
        fixture.Key("R");
        Assert.True(UntilNarrow(fixture, "5 items"), Narrow(fixture));
        FocusByName(fixture, "photos");
        Assert.Contains("\"photos\"  [deleted folder]  holds 2 deleted items", Narrow(fixture), StringComparison.Ordinal);
        // Its page says F5 recovers what it holds, never that no content is available (a folder's own state is "name only").
        fixture.Key("F3");
        string page = Joined(fixture.Frame(60, 40));
        Assert.Contains("Holds 2 deleted items.", page, StringComparison.Ordinal);
        Assert.Contains("A folder holds no file data of its own. F5 reviews recovery of its 2 deleted items to the TARGET folder.",
            page, StringComparison.Ordinal);
        // Where its list of contents starts, and what holds that place now.
        Assert.Contains("LIST OF CONTENTS (where it starts, in the image)", page, StringComparison.Ordinal);
        Assert.DoesNotContain("No file content is available", page, StringComparison.Ordinal);
        Assert.Contains("F5 Recover", Narrow(fixture), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Leaving_an_image_top_closes_its_tab_back_in_its_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-leave");
        Image(fixture);
        fixture.Start();
        Assert.True(UntilNarrow(fixture, "deleted.img"), Narrow(fixture));
        fixture.Key("End");
        fixture.Key("R");
        Assert.True(UntilNarrow(fixture, "5 items"), Narrow(fixture));
        fixture.Key("Home");
        string top = Narrow(fixture);
        Assert.Contains("Enter Up closes this tab, back to the image's folder", top, StringComparison.Ordinal);
        Assert.Contains("F1 Help Enter Up R Rescan", top, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(UntilNarrow(fixture, "Closed the image's tab; back in its folder."), Narrow(fixture));
        string folder = Narrow(fixture);
        Assert.DoesNotContain("deleted.img]", folder.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains("[1:", folder.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains(">  deleted.img", folder, StringComparison.Ordinal);
        // The image's focus line (once a move ends that message) leads with its facts; what R does on it comes last (L-34).
        fixture.Key("Up");
        fixture.Key("Down");
        Assert.True(UntilNarrow(fixture, "\"deleted.img\"  "), Narrow(fixture));
        Assert.DoesNotContain("R Scan \"deleted.img\"", Narrow(fixture), StringComparison.Ordinal);
        Assert.Contains("R scans it for deleted items", fixture.Frame(140, 24), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void G_searches_a_FAT_volume_s_free_space_once_and_writes_nothing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-free-space");
        string image = Image(fixture);
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(image));
        fixture.Start();
        Assert.True(UntilNarrow(fixture, "deleted.img"), Narrow(fixture));
        fixture.Key("End");
        fixture.Key("R");
        Assert.True(UntilNarrow(fixture, "5 items"), Narrow(fixture));
        fixture.Key("G");
        string page = fixture.Frame(60, 30);
        Assert.Contains("SEARCH FREE SPACE / READ-ONLY IMAGE", page, StringComparison.Ordinal);
        Assert.Contains("of free space on this FAT12 volume, once and in order", Joined(page), StringComparison.Ordinal);
        Assert.Contains("Nothing is written to the image.", Joined(page), StringComparison.Ordinal);
        Assert.Contains("Enter Search  Esc Cancel", page, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("Search not started; nothing more was read.", Narrow(fixture), StringComparison.Ordinal);
        fixture.Key("G");
        fixture.Key("Enter");
        // It says what it read and found, and the volume keeps a quiet notice that it ran.
        Assert.True(UntilNarrow(fixture, "read, nothing new."), Narrow(fixture));
        Assert.Contains("Free-space search: ", Narrow(fixture), StringComparison.Ordinal);
        Assert.Contains("- Free space (", Narrow(fixture), StringComparison.Ordinal);
        Assert.DoesNotContain("! Free space", Narrow(fixture), StringComparison.Ordinal);
        fixture.Key("G");
        Assert.Contains("This volume's free space was searched already.", Narrow(fixture), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(image)));
    }

    [Fact]
    public void A_disk_s_volume_list_offers_G_for_its_space_in_no_partition_and_its_volume_page_gives_the_position()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-disk-search");
        string disk = Path.Join(fixture.Source, "disk.img");
        using (var input = new GZipStream(File.OpenRead(Path.Join(AppContext.BaseDirectory, "TestData", "Recovery", "disk-mbr.img.gz")),
            CompressionMode.Decompress))
        using (var output = File.Create(disk))
            input.CopyTo(output);
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(disk));
        fixture.Start();
        Assert.True(UntilNarrow(fixture, "disk.img"), Narrow(fixture));
        fixture.Key("End");
        fixture.Key("R");
        Assert.True(UntilNarrow(fixture, "2 items"), Narrow(fixture));
        string volumes = Narrow(fixture);
        // The terminal's own words, whole at 60 columns, with what the search reads: the 1 MiB before the first
        // partition counts too (48 MiB less two 20 MiB partitions).
        Assert.Contains("+ 8.0 MiB in no partition: G searches", volumes, StringComparison.Ordinal);
        // Everything here is deleted unless tagged; each volume names its file system.
        Assert.Contains("Volume 1/ [FAT16]", volumes, StringComparison.Ordinal);
        Assert.DoesNotContain("Tools menu", volumes, StringComparison.Ordinal);
        Assert.Contains("Read-only. Volume: Enter open, F3 evidence, F5 recover all.", volumes, StringComparison.Ordinal);
        Assert.Contains("deleted items", volumes.Split('\n')[1], StringComparison.Ordinal);
        // A volume's line is not quoted like a name read from the image; its page gives where it lies and its exact size.
        fixture.Key("Home");
        fixture.Key("Down");
        Assert.Contains("Volume 1  [FAT16]", Narrow(fixture), StringComparison.Ordinal);
        fixture.Key("F3");
        string volumePage = Joined(fixture.Frame(60, 40));
        Assert.Contains("VOLUME EVIDENCE", volumePage, StringComparison.Ordinal);
        Assert.Contains("Position  0x100000-0x14FFFFF (starts at 1.0 MiB)", volumePage, StringComparison.Ordinal);
        Assert.Contains("Size      20.0 MiB (20,971,520 bytes)", volumePage, StringComparison.Ordinal);
        Assert.Contains("Found     in the partition table", volumePage, StringComparison.Ordinal);
        Assert.Contains("F5 reviews recovery of its one item to the TARGET folder.", volumePage, StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("G");
        string page = Joined(fixture.Frame(60, 30));
        Assert.Contains("SEARCH FOR LOST PARTITIONS / READ-ONLY IMAGE", page, StringComparison.Ordinal);
        Assert.Contains("checks every megabyte boundary and every old cylinder boundary in the 8.0 MiB that no partition holds",
            page, StringComparison.Ordinal);
        Assert.Contains("At this size it takes a moment.", page, StringComparison.Ordinal);
        // It names what it can find: a lost ext4 or APFS partition is no "none found".
        Assert.Contains("for FAT, exFAT and NTFS partitions", page, StringComparison.Ordinal);
        Assert.Contains("Other file systems (ext4, XFS, Btrfs, APFS, HFS+) are not recognized.", page, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(UntilNarrow(fixture, "Partition search: no FAT/exFAT/NTFS start found in 8.0 MiB."), Narrow(fixture));
        Assert.Contains("- 8.0 MiB in no partition: searched", Narrow(fixture), StringComparison.Ordinal);
        // A rescan would drop what the search found: R asks once more first.
        fixture.Key("R");
        Assert.Contains("R again within 5 s rescans, dropping G's search.", Narrow(fixture), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(disk)));
    }

    [Fact]
    public void Deleted_folder_recovery_keeps_its_selected_path_and_recovers_descendants()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("image-folder-recovery");
        string image = Image(fixture);
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(image));
        fixture.Start();
        Assert.True(fixture.WaitListed("deleted.img"), fixture.Frame());
        fixture.Key("End"); fixture.Key("R");
        Assert.True(fixture.WaitFor(frame => frame.Contains("photos", StringComparison.Ordinal) && frame.Contains("5 items", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("S"); fixture.Type("photos"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(">  photos/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RECOVER / IMAGE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string first = Path.Join(fixture.Destination, "photos", "a.jpg");
        string second = Path.Join(fixture.Destination, "photos", "b.jpg");
        Assert.True(fixture.WaitIdle(() => File.Exists(first) && File.Exists(second)), fixture.Frame());
        Assert.Equal(Expected("a.jpg", 70000), File.ReadAllBytes(first));
        Assert.Equal(Expected("b.jpg", 12345), File.ReadAllBytes(second));
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(image)));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }
}
