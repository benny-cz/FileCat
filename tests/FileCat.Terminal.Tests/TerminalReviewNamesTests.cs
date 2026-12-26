using System.Collections.Concurrent;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Names on review pages and in paths (H-12, H-17, M-66): names keep their ends, invisible code points and a name's own
/// ellipsis are escaped, look-alike names are flagged, normalization twins differ on screen, and a rendered path decodes
/// back into its exact names, with single separators on Windows.
/// </summary>
public sealed class TerminalReviewNamesTests
{
    private static readonly string Ellipsis = ((char)0x2026).ToString();

    /// <summary>Cyrillic er, a, u, er, a, then a Latin l: it reads as "paypal.txt".</summary>
    private static readonly string CyrillicPaypal =
        new string([(char)0x0440, (char)0x0430, (char)0x0443, (char)0x0440, (char)0x0430]) + "l.txt";

    private static readonly string CafeNfc = "caf" + (char)0x00E9 + ".txt";
    private static readonly string CafeNfd = "cafe" + (char)0x0301 + ".txt";
    private const string LongStem = "quarterly-financial-statements-consolidated-export-of-all-regional-subsidiaries";
    private static readonly (int Width, int Height)[] Sizes = [(60, 18), (80, 24)];

    private static readonly int[] SeparatorLookAlikes =
        [0x2044, 0x2215, 0x2216, 0x2571, 0x2572, 0x27CB, 0x27CD, 0x29F5, 0x29F8, 0x29F9, 0x2F03, 0xFE68, 0xFF0F, 0xFF3C];

    [Fact]
    public void A_review_cell_keeps_the_end_of_a_name_and_cuts_its_middle()
    {
        string name = LongStem + "-part-01.tar.zst";
        string cell = TerminalText.ReviewName(name, 30);
        Assert.Equal(30, TerminalText.Width(cell));
        Assert.StartsWith("\"" + Ellipsis, cell, StringComparison.Ordinal);
        Assert.EndsWith("-part-01.tar.zst\"", cell, StringComparison.Ordinal);
        Assert.Equal("\"" + name + "\"", TerminalText.ReviewName(name, 200));
        string path = "/srv/" + LongStem + "/" + LongStem + "-part-02.tar.zst";
        string shown = TerminalText.ReviewCell(TerminalText.PathEvidence(path, TerminalText.PathStyle.Unix), 40);
        Assert.Equal(40, TerminalText.Width(shown));
        Assert.EndsWith("-part-02.tar.zst\"", shown, StringComparison.Ordinal);
        // Unquoted evidence (a Source line) is cut the same way, with no quote to keep.
        Assert.Equal(Ellipsis + "ries/x", TerminalText.ReviewCell("/srv/" + LongStem + "/x", 7));
    }

    [Theory]
    [InlineData(0x3164)]
    [InlineData(0x115F)]
    [InlineData(0x1160)]
    [InlineData(0xFFA0)]
    [InlineData(0xFE00)]
    [InlineData(0xE0100)]
    [InlineData(0x180B)]
    [InlineData(0x17B4)]
    [InlineData(0x2800)]
    public void Invisible_and_blank_code_points_in_names_are_escaped(int code)
    {
        string name = "report" + char.ConvertFromUtf32(code) + ".txt";
        string shown = TerminalText.Evidence(name);
        Assert.Contains($@"\u{{{code:X}}}", shown, StringComparison.Ordinal);
        Assert.DoesNotContain(char.ConvertFromUtf32(code), shown, StringComparison.Ordinal);
        Assert.Contains($@"\u{{{code:X}}}", TerminalText.NameEvidence(name), StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_s_own_ellipsis_is_escaped_so_a_cut_mark_is_the_only_one()
    {
        Assert.Equal(@"""cut\u{2026}name.txt""", TerminalText.NameEvidence("cut" + Ellipsis + "name.txt"));
        Assert.Equal(@"""/tmp/a\u{2026}b""", TerminalText.PathEvidence("/tmp/a" + Ellipsis + "b", TerminalText.PathStyle.Unix));
    }

    [Fact]
    public void Windows_paths_show_single_separators_and_a_quote_as_an_escape()
    {
        Assert.Equal(@"""C:\Users\x""", TerminalText.PathEvidence(@"C:\Users\x", TerminalText.PathStyle.Windows));
        Assert.Equal(@"""C:\""", TerminalText.PathEvidence(@"C:\", TerminalText.PathStyle.Windows));
        Assert.Equal(@"""\\server\share\""", TerminalText.PathEvidence(@"\\server\share\", TerminalText.PathStyle.Windows));
        Assert.Equal(@"""/tmp/a\u{22}b""", TerminalText.PathEvidence("/tmp/a\"b", TerminalText.PathStyle.Unix));
    }

    [Fact]
    public void Unix_and_registry_value_names_keep_their_backslash_escaped()
    {
        Assert.Equal(@"""/home/u/a\\b""", TerminalText.PathEvidence(@"/home/u/a\b", TerminalText.PathStyle.Unix));
        Assert.Equal(@"""HKCU\Software\a\\b""", TerminalText.PathEvidence(@"HKCU\Software", '\\', @"a\b"));
        Assert.Equal(@"""a\\b""", TerminalText.NameEvidence(@"a\b"));
        // Members joined by '/' escape a backslash as Unix names do; joined by '\', as a code point, so a member that
        // begins or ends with '\' never reads as an empty name between two separators.
        Assert.Equal(@"a\\b/c", TerminalText.MemberPathEvidence(@"a\b/c", '/'));
        Assert.Equal(@"a\u{5C}b\c", TerminalText.MemberPathEvidence(@"a\b/c", '\\'));
        Assert.NotEqual(TerminalText.MemberPathEvidence(@"a\/b", '\\'), TerminalText.MemberPathEvidence(@"a/\b", '\\'));
    }

    [Fact]
    public void The_injectivity_example_renders_two_different_paths()
    {
        // A folder x holding a file literally named "u{202E}fdp.exe", and one name holding a right-to-left override.
        string literal = TerminalText.PathEvidence(@"C:\x\u{202E}fdp.exe", TerminalText.PathStyle.Windows);
        string overrideName = TerminalText.PathEvidence(@"C:\x" + (char)0x202E + "fdp.exe", TerminalText.PathStyle.Windows);
        Assert.NotEqual(literal, overrideName);
        Assert.Equal(@"""C:\x\\u{75}{202E}fdp.exe""", literal);
        Assert.Equal(["C:", "x", "u{202E}fdp.exe"], Decode(literal, TerminalText.PathStyle.Windows));
        Assert.Equal(["C:", "x" + (char)0x202E + "fdp.exe"], Decode(overrideName, TerminalText.PathStyle.Windows));
    }

    [Fact]
    public void Separator_look_alikes_in_names_are_escaped()
    {
        foreach (int code in SeparatorLookAlikes)
        {
            string name = "Users" + (char)code + "Public";
            string windows = TerminalText.PathEvidence(@"C:\" + name + @"\x.exe", TerminalText.PathStyle.Windows);
            Assert.Contains($@"\u{{{code:X}}}", windows, StringComparison.Ordinal);
            Assert.DoesNotContain(((char)code).ToString(), windows, StringComparison.Ordinal);
            Assert.Equal(["C:", name, "x.exe"], Decode(windows, TerminalText.PathStyle.Windows));
            string unix = TerminalText.PathEvidence("/home/" + name, TerminalText.PathStyle.Unix);
            Assert.Equal(["", "home", name], Decode(unix, TerminalText.PathStyle.Unix));
        }
    }

    [Fact]
    public void Every_rendered_path_decodes_back_into_its_exact_names_and_no_two_render_alike()
    {
        string[] windows =
        [
            @"C:\", @"\\server\share\", @"C:\Users\x", @"C:\x\u{202E}fdp.exe", @"C:\x" + (char)0x202E + "fdp.exe",
            @"C:\dir\a""b.txt", @"C:\dir\cut" + Ellipsis + "name", @"C:\dir\u{", @"C:\dir\u", @"C:\dir\u{41}",
            @"C:\dir\" + (char)0x3164 + "x", @"C:\dir\" + CafeNfc, @"C:\dir\" + CafeNfd, @"C:\dir\" + (char)0x1B + "[31m",
            @"C:\dir\a" + (char)0xD800 + "b", @"\\?\C:\very\long", @"C:\a/b",
        ];
        string[] unix =
        [
            "/", @"/tmp/a\b", "/tmp/a\"b", @"/tmp/\u{41}", @"/tmp/\\", "/tmp/a" + Ellipsis + "b", "/tmp/" + CafeNfc,
            "/tmp/" + CafeNfd, "/tmp/" + (char)0x1B + "[31m" + (char)0x07, "/tmp/x" + (char)0x9B + "y", "/tmp/r" + (char)0x202E + "l",
            "/tmp/a" + (char)0xD800 + "b", "/tmp/" + CyrillicPaypal, "/tmp/paypal.txt", "/tmp/u{41}",
        ];
        var rendered = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in windows)
        {
            string shown = TerminalText.PathEvidence(path, TerminalText.PathStyle.Windows);
            Assert.Equal(path.Split('\\', '/'), Decode(shown, TerminalText.PathStyle.Windows));
            Assert.True(rendered.Add(shown), shown);
            Assert.DoesNotContain(@"\\\\", shown, StringComparison.Ordinal);
        }
        foreach (string path in unix)
        {
            string shown = TerminalText.PathEvidence(path, TerminalText.PathStyle.Unix);
            Assert.Equal(path.Split('/'), Decode(shown, TerminalText.PathStyle.Unix));
            Assert.True(rendered.Add(shown), shown);
        }
        // Everything shown is printable: no control, bidi or invisible character reaches the frame.
        Assert.All(rendered, shown => Assert.DoesNotContain(shown, c => TerminalFrame.IsUnsafe(c)));
    }

    [Fact]
    public void A_cyrillic_paypal_has_the_skeleton_of_the_latin_one()
    {
        Assert.Equal(TerminalConfusables.Skeleton("paypal.txt"), TerminalConfusables.Skeleton(CyrillicPaypal));
        Assert.Equal(TerminalConfusables.Skeleton("paypal.txt"), TerminalConfusables.Skeleton("pay" + (char)0x200B + "pal.txt"));
        Assert.NotEqual(TerminalConfusables.Skeleton("paypal.txt"), TerminalConfusables.Skeleton("paypal.doc"));
        // A name .NET will not normalize (an unpaired surrogate) still has a skeleton.
        Assert.NotEmpty(TerminalConfusables.Skeleton("a" + (char)0xD800));
    }

    [Fact]
    public void Normalization_twins_show_their_code_points_and_name_their_form()
    {
        Assert.Equal(@"caf\u{E9}.txt", TerminalText.TwinEvidence(CafeNfc));
        Assert.Equal(@"cafe\u{301}.txt", TerminalText.TwinEvidence(CafeNfd));
        var twins = TerminalText.NormalizationTwins([CafeNfc, CafeNfd, "other.txt"]);
        Assert.Equal(2, twins.Count);
        Assert.Contains(CafeNfc, twins);
        Assert.Contains(CafeNfd, twins);
        Assert.Equal("NFC", TerminalText.NormalizationFormName(CafeNfc));
        Assert.Equal("NFD", TerminalText.NormalizationFormName(CafeNfd));
        // The Kelvin sign composes to a Latin K.
        Assert.Equal(2, TerminalText.NormalizationTwins(["K.txt", (char)0x212A + ".txt"]).Count);
        Assert.Equal(@"""caf\u{E9}.txt""", TerminalText.NameEvidence(CafeNfc, twin: true));
        Assert.Equal(@"""/tmp/cafe\u{301}.txt""", TerminalText.PathEvidence("/tmp/" + CafeNfd, TerminalText.PathStyle.Unix, twin: true));
    }

    [Fact]
    public void Delete_review_keeps_the_ends_of_long_names_and_of_its_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-names");
        string first = LongStem + "-part-01.tar.zst", second = LongStem + "-part-02.tar.zst";
        File.WriteAllText(Path.Join(fixture.Source, first), "1");
        File.WriteAllText(Path.Join(fixture.Source, second), "2");
        fixture.Start();
        Assert.True(fixture.WaitListed("quarterly"), fixture.Frame());
        MarkFiles(fixture, 2);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO TRASH", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string frame = fixture.Frame(width, height);
            string[] rows = frame.Split('\n');
            string one = Assert.Single(rows, row => row.Contains("-part-01.tar.zst\"", StringComparison.Ordinal));
            string two = Assert.Single(rows, row => row.Contains("-part-02.tar.zst\"", StringComparison.Ordinal));
            Assert.NotEqual(one, two);
            Assert.Contains("file    \"" + Ellipsis, one, StringComparison.Ordinal);
            string from = Assert.Single(rows, row => row.StartsWith("From ", StringComparison.Ordinal));
            Assert.EndsWith("/src\"", from.TrimEnd(), StringComparison.Ordinal);
            Assert.Contains(rows, row => row.Contains("F3 shows", StringComparison.Ordinal));
        }
        fixture.Key("F3");
        string full = fixture.Frame(220, 24);
        Assert.Contains("FULL NAMES", full, StringComparison.Ordinal);
        Assert.Contains("\"" + Path.Join(fixture.Source, first) + "\"", full, StringComparison.Ordinal);
        Assert.Contains("\"" + Path.Join(fixture.Source, second) + "\"", full, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("MOVE TO TRASH", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Nothing was deleted.", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(File.Exists(Path.Join(fixture.Source, first)) && File.Exists(Path.Join(fixture.Source, second)));
    }

    /// <summary>The part numbers of the "-part-NN" names a frame shows, top to bottom.</summary>
    private static List<int> PartsShown(string frame) =>
        [.. System.Text.RegularExpressions.Regex.Matches(frame, @"-part-(\d\d)\.tar").Select(match => int.Parse(match.Groups[1].Value,
            System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>
    /// Scroll a cut review list at 60 x 18, whose note takes the list's last row: PgDn from the top shows every item (it
    /// moves by the rows drawn), and so does Down, to the last item.
    /// </summary>
    private static void ScrollsToItsLastItem(TerminalSessionFixture fixture, int count)
    {
        string Frame() => fixture.Frame(60, 18);
        Assert.Contains("F3 shows", Frame(), StringComparison.Ordinal);
        var paged = new HashSet<int>(PartsShown(Frame()));
        for (int i = 0; i < count; i++)
        {
            fixture.Key("PageDown");
            paged.UnionWith(PartsShown(Frame()));
        }
        Assert.Equal(count, paged.Count);
        for (int i = 0; i < count; i++) fixture.Key("PageUp");
        var stepped = new HashSet<int>(PartsShown(Frame()));
        for (int i = 0; i < 2 * count; i++)
        {
            fixture.Key("Down");
            stepped.UnionWith(PartsShown(Frame()));
        }
        Assert.Equal(count, stepped.Count);
    }

    [Fact]
    public void Delete_and_undo_lists_with_their_note_scroll_to_their_last_item()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-list-end");
        for (int i = 0; i < 20; i++) File.WriteAllText(Path.Join(fixture.Source, $"{LongStem}-part-{i:00}.tar.zst"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("quarterly"), fixture.Frame());
        MarkFiles(fixture, 20);
        // The names are cut in the middle, so the note takes the list's last row (H-12).
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO TRASH", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        ScrollsToItsLastItem(fixture, 20);
        fixture.Key("Escape");
        // The undo of a bulk rename of all twenty lists twenty steps, each reachable.
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("BULK RENAME", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("[N]-x");
        Assert.True(fixture.WaitFor(frame => frame.Contains("20 items will be renamed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Source, LongStem + "-part-19.tar-x.zst"))), fixture.Frame());
        fixture.Key("Z", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("rename back", StringComparison.Ordinal)), fixture.Frame());
        ScrollsToItsLastItem(fixture, 20);
        fixture.Key("Escape");
    }

    [Fact]
    public void Bulk_rename_preview_with_alike_rows_says_which_rows_it_shows_and_reaches_its_end()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-rename-end");
        // The names differ only in their middle, which the preview cuts: every row reads alike, and the note shows.
        for (int i = 0; i < 20; i++) File.WriteAllText(Path.Join(fixture.Source, $"{LongStem}-{i:00}-{LongStem}.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("quarterly"), fixture.Frame());
        MarkFiles(fixture, 20);
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("BULK RENAME", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("[N]-x");
        Assert.True(fixture.WaitFor(frame => frame.Contains("20 items will be renamed", StringComparison.Ordinal)), fixture.Frame());
        // The range names exactly the rows drawn, at the top and once PgDn reached the end.
        void RangeMatchesRows(bool atEnd)
        {
            string frame = fixture.Frame(60, 18);
            Assert.Contains("differ beyond", frame, StringComparison.Ordinal);
            var range = System.Text.RegularExpressions.Regex.Match(frame, @" (\d+)-(\d+)/20");
            Assert.True(range.Success, frame);
            int from = int.Parse(range.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            int to = int.Parse(range.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            int drawn = frame.Split('\n').Count(row => row.Contains("-x.txt", StringComparison.Ordinal));
            Assert.Equal(to - from + 1, drawn);
            if (atEnd) Assert.Equal(20, to);
        }
        RangeMatchesRows(atEnd: false);
        for (int i = 0; i < 20; i++) fixture.Key("PageDown");
        RangeMatchesRows(atEnd: true);
        fixture.Key("Escape");
    }

    [Fact]
    public void Invisible_code_points_and_a_name_s_own_ellipsis_show_escaped_on_the_delete_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-escapes");
        string[] names = ["a" + (char)0x3164 + "b.txt", "report" + (char)0xFE00 + ".txt", "x" + (char)0x180B + "y.txt",
            "cut" + Ellipsis + "name.txt"];
        foreach (string name in names) File.WriteAllText(Path.Join(fixture.Source, name), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("report"), fixture.Frame());
        MarkFiles(fixture, names.Length);
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE PERMANENTLY", StringComparison.Ordinal) &&
            frame.Contains("Waiting for the typed confirmation.", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string frame = fixture.Frame(width, height);
            Assert.Contains(@"""a\u{3164}b.txt""", frame, StringComparison.Ordinal);
            Assert.Contains(@"""report\u{FE00}.txt""", frame, StringComparison.Ordinal);
            Assert.Contains(@"""x\u{180B}y.txt""", frame, StringComparison.Ordinal);
            Assert.Contains(@"""cut\u{2026}name.txt""", frame, StringComparison.Ordinal);
            foreach (int code in new[] { 0x3164, 0xFE00, 0x180B })
                Assert.DoesNotContain(((char)code).ToString(), frame, StringComparison.Ordinal);
        }
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Nothing was deleted.", StringComparison.Ordinal)), fixture.Frame());
        Assert.All(names, name => Assert.True(File.Exists(Path.Join(fixture.Source, name)), name));
    }

    [Fact]
    public void A_single_item_delete_of_a_cyrillic_look_alike_is_flagged()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-lookalike");
        File.WriteAllText(Path.Join(fixture.Source, "paypal.txt"), "real");
        File.WriteAllText(Path.Join(fixture.Source, CyrillicPaypal), "fake!");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(CyrillicPaypal, StringComparison.Ordinal)), fixture.Frame());
        // Focus the Cyrillic name: its detail line quotes it with its size, 5 B.
        fixture.Key("End");
        for (int i = 0; i < 3 && !fixture.Frame().Contains("\"" + CyrillicPaypal + "\"  5 B", StringComparison.Ordinal); i++)
            fixture.Key("Up");
        Assert.Contains("\"" + CyrillicPaypal + "\"  5 B", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("LOOKS LIKE \"paypal.txt\"", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string row = Assert.Single(fixture.Frame(width, height).Split('\n'),
                line => line.Contains("LOOKS LIKE", StringComparison.Ordinal));
            Assert.Contains("\"" + CyrillicPaypal + "\"  LOOKS LIKE \"paypal.txt\"", row, StringComparison.Ordinal);
        }
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Nothing was deleted.", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Normalization_twins_differ_on_screen_in_the_panel_its_detail_line_and_the_delete_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-twins");
        File.WriteAllText(Path.Join(fixture.Source, CafeNfc), "nfc");
        File.WriteAllText(Path.Join(fixture.Source, CafeNfd), "nfd!");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(@"caf\u{E9}.txt", StringComparison.Ordinal) &&
            frame.Contains(@"cafe\u{301}.txt", StringComparison.Ordinal)), fixture.Frame());
        // Terminal.Gui writes every cell in NFC: the two panel rows still differ after that.
        string[] rows = fixture.Frame().Split('\n');
        string nfcRow = Assert.Single(rows, row => row.Contains(@"caf\u{E9}.txt", StringComparison.Ordinal) && !row.Contains('"'));
        string nfdRow = Assert.Single(rows, row => row.Contains(@"cafe\u{301}.txt", StringComparison.Ordinal) && !row.Contains('"'));
        Assert.NotEqual(nfcRow.Normalize(NormalizationForm.FormC), nfdRow.Normalize(NormalizationForm.FormC));
        // The detail line names each twin's form.
        fixture.Key("Home");
        fixture.Key("Down");
        string firstDetail = fixture.Frame();
        fixture.Key("Down");
        string secondDetail = fixture.Frame();
        string both = firstDetail + secondDetail;
        Assert.Contains(@"""caf\u{E9}.txt"" NFC", both, StringComparison.Ordinal);
        Assert.Contains(@"""cafe\u{301}.txt"" NFD", both, StringComparison.Ordinal);

        MarkFiles(fixture, 2);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string[] review = fixture.Frame(width, height).Split('\n');
            string nfc = Assert.Single(review, row => row.Contains(@"""caf\u{E9}.txt""", StringComparison.Ordinal));
            string nfd = Assert.Single(review, row => row.Contains(@"""cafe\u{301}.txt""", StringComparison.Ordinal));
            Assert.NotEqual(nfc.Normalize(NormalizationForm.FormC), nfd.Normalize(NormalizationForm.FormC));
        }
        fixture.Key("F3");
        string full = fixture.Frame(120, 24);
        Assert.Contains(@"cafe\u{301}.txt"" NFD", full, StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Nothing was deleted.", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Normalization_twins_in_a_sync_plan_show_as_two_names()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-sync-twins");
        File.WriteAllText(Path.Join(fixture.Source, CafeNfc), "nfc");
        File.WriteAllText(Path.Join(fixture.Destination, CafeNfd), "nfd!");
        fixture.Start();
        Assert.True(fixture.WaitListed(".txt"), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("[x] Include subfolders", StringComparison.Ordinal))
        {
            for (int i = 0; i < 3; i++) fixture.Key("Down");
            fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        }
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        // ext4 keeps both spellings apart: one is copied, the other kept, and the two rows read differently even after the
        // NFC Terminal.Gui writes them in.
        string[] rows = fixture.Frame(120, 30).Split('\n');
        string nfc = Assert.Single(rows, row => row.Contains(@"caf\u{E9}.txt", StringComparison.Ordinal) &&
            row.Contains("copy", StringComparison.Ordinal));
        string nfd = Assert.Single(rows, row => row.Contains(@"cafe\u{301}.txt", StringComparison.Ordinal) &&
            row.Contains("keep", StringComparison.Ordinal));
        Assert.NotEqual(nfc.Normalize(NormalizationForm.FormC), nfd.Normalize(NormalizationForm.FormC));
        fixture.Key("Escape");
    }

    [Fact]
    public void Bulk_rename_preview_and_its_undo_keep_both_names_ends()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-rename");
        string first = LongStem + "-part-01.tar.zst", second = LongStem + "-part-02.tar.zst";
        File.WriteAllText(Path.Join(fixture.Source, first), "1");
        File.WriteAllText(Path.Join(fixture.Source, second), "2");
        fixture.Start();
        Assert.True(fixture.WaitListed("quarterly"), fixture.Frame());
        MarkFiles(fixture, 2);
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("BULK RENAME", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("[N]-x");
        Assert.True(fixture.WaitFor(frame => frame.Contains("2 items will be renamed", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string[] rows = fixture.Frame(width, height).Split('\n');
            string one = Assert.Single(rows, row => row.Contains("-part-01.tar.zst\"", StringComparison.Ordinal));
            string two = Assert.Single(rows, row => row.Contains("-part-02.tar.zst\"", StringComparison.Ordinal));
            Assert.Contains("part-01.tar-x.zst\"", one, StringComparison.Ordinal);
            Assert.Contains("part-02.tar-x.zst\"", two, StringComparison.Ordinal);
            Assert.Contains(rows, row => row.Contains("F3 Full names", StringComparison.Ordinal));
        }
        fixture.Key("F3");
        Assert.Contains("\"" + LongStem + "-part-02.tar-x.zst\"", fixture.Frame(220, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("BULK RENAME", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        // Back by Esc from the names it opened itself, the page acts on its own Enter, without a question (M-56, C-01).
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Source, LongStem + "-part-02.tar-x.zst"))), fixture.Frame());

        fixture.Key("Z", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("rename back", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string[] rows = fixture.Frame(width, height).Split('\n');
            string one = Assert.Single(rows, row => row.Contains("part-01.tar-x.zst\"", StringComparison.Ordinal));
            string two = Assert.Single(rows, row => row.Contains("part-02.tar-x.zst\"", StringComparison.Ordinal));
            Assert.Contains("-part-01.tar.zst\"", one, StringComparison.Ordinal);
            Assert.Contains("-part-02.tar.zst\"", two, StringComparison.Ordinal);
            Assert.Contains("rename back  \"" + Ellipsis, one, StringComparison.Ordinal);
        }
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Undo canceled", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Copy_review_keeps_the_end_of_its_source_and_destination()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-copy");
        string deep = Path.Join(fixture.Source, LongStem);
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Join(deep, "data.bin"), "x");
        string target = Path.Join(fixture.Destination, LongStem + "-target");
        Directory.CreateDirectory(target);
        fixture.Start();
        Assert.True(fixture.WaitListed("quarterly"), fixture.Frame());
        Open(fixture, deep, "data.bin");
        fixture.Key("Tab");
        Open(fixture, target, "-target");
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string[] rows = fixture.Frame(width, height).Split('\n');
            string source = Assert.Single(rows, row => row.StartsWith("Source ", StringComparison.Ordinal));
            Assert.StartsWith("Source " + Ellipsis, source, StringComparison.Ordinal);
            Assert.EndsWith("regional-subsidiaries", source.TrimEnd(), StringComparison.Ordinal);
            string plan = Assert.Single(rows, row => row.StartsWith("Into folder ", StringComparison.Ordinal));
            Assert.EndsWith("subsidiaries-target", plan.TrimEnd(), StringComparison.Ordinal);
        }
        fixture.Key("Escape");
    }

    [Fact]
    public void Remote_permanent_delete_list_keeps_the_ends_of_long_names()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string first = LongStem + "-part-01.tar.zst", second = LongStem + "-part-02.tar.zst";
        var server = new FakeSftpServer();
        server.File("/home/user/" + first, "1");
        server.File("/home/user/" + second, "2");
        using var fixture = new TerminalSessionFixture("review-remote");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        OpenRemote(fixture, "quarterly");
        MarkFiles(fixture, 2, parentRow: false);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE FROM SERVER PERMANENTLY", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in Sizes)
        {
            string[] rows = fixture.Frame(width, height).Split('\n');
            string one = Assert.Single(rows, row => row.Contains("-part-01.tar.zst\"", StringComparison.Ordinal));
            string two = Assert.Single(rows, row => row.Contains("-part-02.tar.zst\"", StringComparison.Ordinal));
            Assert.NotEqual(one, two);
        }
        fixture.Key("F3");
        Assert.Contains("\"" + second + "\"", fixture.Frame(220, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.NotNull(server.Lookup("/home/user/" + first, true));
        Assert.NotNull(server.Lookup("/home/user/" + second, true));
    }

    [Fact]
    public void A_Registry_undo_step_names_its_key_and_value_as_evidence_and_the_default_value_in_words()
    {
        // Review round 2, #9: the Undo review drew a Registry step raw (a value a\b read as a subkey; U+3164 as a blank).
        var key = new FileCat.Core.Resources.Location(FileCat.Core.Resources.Schemes.Registry, @"HKEY_CURRENT_USER\Software\FileCat");
        string named = LocalTerminalSession.RegistryStepText(new RegistryChange(RegistryAction.DeleteValue, key, @"a\b")).ToString();
        Assert.Equal(@"Delete value ""a\\b"" in ""HKEY_CURRENT_USER\Software\FileCat""", named);
        string blank = LocalTerminalSession.RegistryStepText(new RegistryChange(RegistryAction.DeleteValue, key, "x" + (char)0x3164)).ToString();
        Assert.DoesNotContain((char)0x3164, blank);
        Assert.Contains("3164", blank, StringComparison.Ordinal);
        Assert.Equal(@"Delete the default value in ""HKEY_CURRENT_USER\Software\FileCat""",
            LocalTerminalSession.RegistryStepText(new RegistryChange(RegistryAction.DeleteValue, key, "")).ToString());
        Assert.Equal(@"Delete key ""old\\one"" in ""HKEY_CURRENT_USER\Software\FileCat"" and its subtree",
            LocalTerminalSession.RegistryStepText(new RegistryChange(RegistryAction.DeleteKey, key, @"old\one")).ToString());
    }

    [Fact]
    public void Remote_permanent_delete_list_says_both_that_rows_read_alike_and_how_many_are_not_listed()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        // Two names that differ only in their start read alike once cut (a cut keeps a name's end); eight more fill the list
        // past its rows.
        string tail = new string('m', 45) + new string('z', 45);
        var server = new FakeSftpServer();
        server.File("/home/user/a1-" + tail, "1");
        server.File("/home/user/a2-" + tail, "2");
        for (int i = 0; i < 8; i++) server.File($"/home/user/plain-{i}.txt", "x");
        using var fixture = new TerminalSessionFixture("review-remote-more");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        OpenRemote(fixture, "plain-0.txt");
        MarkFiles(fixture, 10, parentRow: false);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE FROM SERVER PERMANENTLY", StringComparison.Ordinal)), fixture.Frame());
        // At 60×18 six rows show: the note says both that rows read alike and that four are not listed (review round 2, #11).
        string frame = fixture.Frame(60, 18);
        Assert.True(frame.Contains("names differ; 4 more not listed; F3 lists all.", StringComparison.Ordinal), frame);
        fixture.Key("Escape");
        Assert.NotNull(server.Lookup("/home/user/plain-0.txt", true));
    }

    [Fact]
    public void Windows_panel_copy_and_delete_reviews_show_single_separators()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows paths need Windows."); return; }
        using var paths = new WindowsPermissionTerminalTests.WindowsTestPaths();
        File.WriteAllText(Path.Join(paths.Left, "a.txt"), "a");
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        string Frame(int width = 80, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
        try
        {
            string tail = Path.GetFileName(Path.GetDirectoryName(paths.Left)!) + @"\src";
            Assert.True(Wait(frame => frame.Contains("a.txt", StringComparison.Ordinal) && frame.Contains(tail, StringComparison.Ordinal)), Frame());
            Assert.DoesNotContain(@"\\", Frame(), StringComparison.Ordinal);
            Key("End");
            Key("F5");
            // This fixture refuses a copy into its dst itself: the review still shows its Source and Destination.
            Assert.True(Wait(frame => frame.Contains("Destination (literal path", StringComparison.Ordinal)), Frame());
            string copy = Frame(200, 24);
            Assert.Contains(tail, Assert.Single(copy.Split('\n'), row => row.StartsWith("Source ", StringComparison.Ordinal)), StringComparison.Ordinal);
            Assert.Contains("> " + paths.Right, copy, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\\", copy, StringComparison.Ordinal);
            Key("Escape");
            Key("F8");
            Assert.True(Wait(frame => frame.Contains("MOVE TO RECYCLE BIN", StringComparison.Ordinal) && frame.Contains("1 item", StringComparison.Ordinal)), Frame());
            string delete = Frame(120, 24);
            Assert.EndsWith(tail + "\"", Assert.Single(delete.Split('\n'), row => row.StartsWith("From ", StringComparison.Ordinal)).TrimEnd(),
                StringComparison.Ordinal);
            Assert.DoesNotContain(@"\\", delete, StringComparison.Ordinal);
            Key("Escape");
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Find_rows_and_their_panel_keep_a_unix_name_s_backslash_escaped()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-backslash");
        Directory.CreateDirectory(Path.Join(fixture.Source, "one"));
        File.WriteAllText(Path.Join(fixture.Source, "one", @"back\slash.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("*slash.txt"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        // '/' separates the names; the name's own '\' shows as \\ (H-17).
        Assert.Contains(@"one/back\\slash.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains(@"one/back\\slash.txt", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Copy_review_quotes_the_existing_ancestor_of_the_folder_it_creates()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("review-ancestor");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(Path.Join(fixture.Destination, "new", "deeper"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("Create folder", StringComparison.Ordinal)), fixture.Frame());
        // A path, quoted as the From and To rows above it are (H-17).
        Assert.Equal("Existing ancestor \"" + fixture.Destination + "\"",
            Assert.Single(fixture.Frame(200, 30).Split('\n'), row => row.StartsWith("Existing ancestor ", StringComparison.Ordinal)).TrimEnd());
        fixture.Key("Escape");
    }

    [Fact]
    public void Windows_find_rows_their_panel_a_new_folder_s_ancestor_and_a_new_tab_show_single_separators_drawn_too()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows paths need Windows."); return; }
        using var paths = new WindowsPermissionTerminalTests.WindowsTestPaths();
        Directory.CreateDirectory(Path.Join(paths.Left, "docs", "2024", "q1"));
        File.WriteAllText(Path.Join(paths.Left, "docs", "2024", "q1", "report.txt"), "r");
        File.WriteAllText(Path.Join(Directory.CreateDirectory(Path.Join(paths.Left, "work")).FullName, "a.txt"), "a");
        // This fixture refuses its src and dst themselves: a new tab, a copied item's folder and the new folder's ancestor
        // are below them.
        string ancestor = Directory.CreateDirectory(Path.Join(paths.Right, "base")).FullName;
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        string Frame(int width = 120, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
        try
        {
            Assert.True(Wait(frame => frame.Contains("work", StringComparison.Ordinal) && frame.Contains("docs", StringComparison.Ordinal)), Frame());
            // A new tab's status holds its folder as the panel's location row shows it: docs, opened in a tab of its own.
            Key("Home");
            Key("Down");
            Key("Up", KeyMods.Ctrl);
            Assert.True(Wait(_ => session.StatusForTests.StartsWith("Opened tab", StringComparison.Ordinal)), Frame());
            Assert.EndsWith(Path.Join(paths.Left, "docs"), session.StatusForTests, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\\", session.StatusForTests, StringComparison.Ordinal);
            // As drawn, too: the status line shows the message as it was made, never escaped twice (H-17).
            string status = Assert.Single(Frame(240, 24).Split('\n'), row => row.Contains("Opened tab", StringComparison.Ordinal));
            Assert.Contains(": " + Path.Join(paths.Left, "docs"), status, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\\", status, StringComparison.Ordinal);
            Assert.True(Wait(frame => frame.Contains("2024", StringComparison.Ordinal)), Frame());
            // Find's rows and the panel of its results show the relative folder with single separators.
            Key("F7", KeyMods.Alt);
            Key("U", KeyMods.Ctrl);
            session.OnPaste("report.txt");
            Key("Enter");
            Assert.True(Wait(frame => frame.Contains("Done", StringComparison.Ordinal) && frame.Contains("1 found", StringComparison.Ordinal)), Frame());
            string found = Frame();
            Assert.Contains(@"2024\q1\report.txt", found, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\\", found, StringComparison.Ordinal);
            Key("P");
            Assert.True(Wait(frame => frame.Contains(@"2024\q1\report.txt", StringComparison.Ordinal)), Frame());
            Assert.DoesNotContain(@"\\", Frame(), StringComparison.Ordinal);
            // The copy review of a folder it creates names the existing ancestor as a quoted path (H-17).
            Key("L", KeyMods.Ctrl);
            Key("U", KeyMods.Ctrl);
            session.OnPaste(Path.Join(paths.Left, "work"));
            Key("Enter");
            Assert.True(Wait(frame => frame.Contains("a.txt", StringComparison.Ordinal)), Frame());
            Key("End");
            Key("F5");
            Assert.True(Wait(frame => frame.Contains("Destination (literal path", StringComparison.Ordinal)), Frame());
            Key("U", KeyMods.Ctrl);
            session.OnPaste(Path.Join(ancestor, "new", "deeper"));
            Assert.True(Wait(frame => frame.Contains("Create folder", StringComparison.Ordinal)), Frame());
            string copy = Frame(200, 30);
            Assert.Equal("Existing ancestor \"" + ancestor + "\"",
                Assert.Single(copy.Split('\n'), row => row.StartsWith("Existing ancestor ", StringComparison.Ordinal)).TrimEnd());
            Assert.DoesNotContain(@"\\", copy, StringComparison.Ordinal);
            Key("Escape");
        }
        finally { owner.Stop(); }
    }

    /// <summary>Marks the first <paramref name="count"/> files, below ".." where there is one: Space marks and moves on.</summary>
    private static void MarkFiles(TerminalSessionFixture fixture, int count, bool parentRow = true)
    {
        fixture.Key("Home");
        if (parentRow) fixture.Key("Down");
        for (int i = 0; i < count; i++) fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        Assert.True(fixture.WaitFor(frame => frame.Contains($"Left {count} marked", StringComparison.Ordinal)), fixture.Frame());
    }

    private static void Open(TerminalSessionFixture fixture, string folder, string expected)
    {
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(folder);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal)),
            fixture.Frame());
    }

    private static void OpenRemote(TerminalSessionFixture fixture, string expected)
    {
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("trust");
        fixture.Key("O");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session.OnPaste("secret");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal)),
            fixture.Frame());
    }

    /// <summary>
    /// Decodes a rendered path back into its names: <c>\u{X}</c> is a code point; in Unix style <c>\\</c> is a backslash in a
    /// name and only '/' separates; in Windows style any other '\' separates, as '/' does.
    /// </summary>
    private static List<string> Decode(string shown, TerminalText.PathStyle style)
    {
        Assert.StartsWith("\"", shown, StringComparison.Ordinal);
        Assert.EndsWith("\"", shown, StringComparison.Ordinal);
        string body = shown[1..^1];
        Assert.DoesNotContain('"', body);
        var names = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < body.Length;)
        {
            char c = body[i];
            if (c == '\\' && body.AsSpan(i).StartsWith(@"\u{", StringComparison.Ordinal))
            {
                int end = body.IndexOf('}', i);
                int code = Convert.ToInt32(body[(i + 3)..end], 16);
                current.Append(code is >= 0xD800 and <= 0xDFFF ? ((char)code).ToString() : char.ConvertFromUtf32(code));
                i = end + 1;
            }
            else if (c == '\\' && style == TerminalText.PathStyle.Unix)
            {
                Assert.Equal('\\', body[i + 1]);
                current.Append('\\');
                i += 2;
            }
            else if (c == '/' || c == '\\')
            {
                names.Add(current.ToString());
                current.Clear();
                i++;
            }
            else
            {
                current.Append(c);
                i++;
            }
        }
        names.Add(current.ToString());
        return names;
    }
}
