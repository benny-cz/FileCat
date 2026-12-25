using System.Collections.Concurrent;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using Terminal.Gui.Drivers;
using Terminal.Gui.Time;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Review round 1 of the terminal's infrastructure (M-66 and around it): composed characters measured as the toolkit
/// writes them, one cell of slack that pages leave free, ASCII scroll markers, a wide character's prompt cell, structure
/// glyphs only in FileCat's own rules, paired brackets in right-to-left names, a split reply that stays in progress,
/// stricter emoji clusters, the Linux console's ellipsis, LS_COLORS fallbacks, and the text policy in Key capture's notes.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalReviewInfraTests : IDisposable
{
    private static readonly string Esc = ((char)0x1B).ToString();

    public TerminalReviewInfraTests() => TerminalTextPolicy.Reset();

    public void Dispose() => TerminalTextPolicy.Reset();

    private static string Hebrew(params int[] codes) => new(codes.Select(code => (char)code).ToArray());

    private static string Visual(string logical) => string.Concat(TerminalUnicode.VisualOrder(
        TerminalText.Graphemes(logical).Select(element => new TerminalUnicode.Unit(element, false)).ToList()).Select(unit => unit.Text));

    [Fact]
    public void A_decomposed_character_is_measured_as_the_composed_one_the_toolkit_writes()
    {
        TerminalText.AmbiguousWide = true;
        string eAcute = "e" + (char)0x301, alphaTonos = ((char)0x3B1).ToString() + (char)0x301;
        Assert.True(TerminalText.IsAmbiguousWideElement(eAcute));
        Assert.Equal(2, TerminalText.ElementWidth(eAcute));
        // ά composes to U+03AC, which is not ambiguous.
        Assert.False(TerminalText.IsAmbiguousWideElement(alphaTonos));
        Assert.Equal(1, TerminalText.ElementWidth(alphaTonos));
        // In a name the decomposed é is escaped like the composed one, so a list column stays exact.
        Assert.Equal(@"cafe\u{301}.txt", TerminalText.Evidence("cafe" + (char)0x301 + ".txt"));
    }

    [Fact]
    public void Rows_keep_one_cell_of_slack_and_readable_rows_are_laid_out_before_it()
    {
        Assert.Equal(80, TerminalText.RowRoom(80));
        TerminalText.AmbiguousWide = true;
        Assert.Equal(79, TerminalText.RowRoom(80));
        // A full row with an ambiguous character keeps only its last cell blank, whatever the count of such characters.
        var frame = new TerminalFrame(20, 3);
        frame.Put(0, 0, "αβγδεζηθικ", limit: 20);
        var row = frame.Compose(TerminalLook.Current).Rows[0];
        Assert.Equal(" ", row[^1].Text);
        Assert.Equal("αβγδεζηθι", string.Concat(row.Select(cell => cell.Text)).TrimEnd());
    }

    [Fact]
    public void A_scrolled_field_marks_its_ends_in_one_cell_each_where_ambiguous_characters_draw_wide()
    {
        TerminalText.AmbiguousWide = true;
        var field = new TerminalTextField();
        field.Set(new string('a', 40), 200);
        var (runs, cursor) = field.Render(20);
        Assert.Equal("<", runs[0].Text);
        // Every marker is one cell, so the cursor stands where the field's text ends.
        Assert.DoesNotContain(runs, run => run.Text.Contains((char)0x2026));
        Assert.Equal(TerminalText.Width(string.Concat(runs.Select(run => run.Text))), cursor);
    }

    [Fact]
    public void Only_FileCats_own_rules_change_glyphs_with_the_tier()
    {
        var narrow = TerminalLook.Build(new LookInputs { Tier = GlyphTier.Narrow });
        var frame = new TerminalFrame(30, 4);
        frame.PutRule(0, 0, 10);
        frame.Put(1, 0, "━━━━");
        frame.Put(2, 0, "│ box │", tone: FrameTone.Muted);
        var rows = frame.Compose(narrow).Rows;
        Assert.Equal("----------", string.Concat(rows[0].Take(10).Select(cell => cell.Text)));
        Assert.All(rows[0].Take(10), cell => Assert.Equal(TerminalRole.Separator, cell.Role));
        // A name or file content made of the same glyphs keeps them.
        Assert.Equal("━━━━", string.Concat(rows[1].Take(4).Select(cell => cell.Text)));
        Assert.Equal("│ box │", string.Concat(rows[2].Take(7).Select(cell => cell.Text)));
    }

    [Fact]
    public void A_wide_character_under_the_painted_insertion_point_takes_the_role_in_both_cells()
    {
        var painted = TerminalLook.Build(new LookInputs
        {
            Theme = new ThemeChoice("DosCommander", LocalizedText.Rendered("DOS Commander"), FileCat.Themes.ThemeTokens.DosCommander, LocalizedText.Rendered("test")),
            Depth = new ColorDepthDetection(TerminalColorDepth.TrueColor, 4, LocalizedText.Rendered("COLORTERM")),
        });
        Assert.Equal(LookKind.Painted, painted.Kind);
        var frame = new TerminalFrame(20, 3) { Cursor = (4, 1) };
        frame.Put(1, 0, "Go: ", true);
        frame.Put(1, 4, "中b", true);
        var row = frame.Compose(painted).Rows[1];
        Assert.Equal("中", row[4].Text);
        Assert.Equal("", row[5].Text);
        Assert.Equal(TerminalRole.PromptInsertion, row[4].Role);
        Assert.Equal(TerminalRole.PromptInsertion, row[5].Role);
        Assert.NotEqual(TerminalRole.PromptInsertion, row[6].Role);
    }

    [Fact]
    public void Paired_brackets_keep_a_number_with_its_right_to_left_name()
    {
        string shalom = Hebrew(0x5E9, 0x5DC, 0x5D5, 0x5DD), visual = Hebrew(0x5DD, 0x5D5, 0x5DC, 0x5E9);
        // The common duplicate pattern "name (1).ext".
        Assert.Equal("(1) " + visual + ".txt", Visual(shalom + " (1).txt"));
        // Left-to-right text inside a pair keeps it left to right.
        Assert.Equal(visual + " (draft).txt", Visual(shalom + " (draft).txt"));
        // Nested pairs inside right-to-left text: the whole run reverses and every bracket shows mirrored, so it reads
        // right to left as typed.
        string alef = Hebrew(0x5D0), bet = Hebrew(0x5D1), gimel = Hebrew(0x5D2), dalet = Hebrew(0x5D3);
        Assert.Equal(dalet + "([" + gimel + "]" + bet + ")" + alef, Visual(alef + "(" + bet + "[" + gimel + "])" + dalet));
    }

    private sealed class GuardHarness
    {
        private readonly VirtualTimeProvider _time = new();
        private readonly DateTime _origin;
        private readonly ConcurrentQueue<char> _queue = new();
        private readonly AnsiInputProcessor _processor;
        internal TerminalReplyGuard Guard { get; }
        internal List<TerminalReplyGuard.Input> Delivered { get; } = [];

        internal GuardHarness()
        {
            _origin = _time.Now;
            _processor = new AnsiInputProcessor(_queue, _time);
            LegacyKeyPattern.Install(_processor.GetParser());
            Guard = new TerminalReplyGuard(() => (long)(_time.Now - _origin).TotalMilliseconds);
            _processor.KeyDown += (_, key) =>
            {
                var (chord, text) = TerminalKeyTranslation.Translate(key);
                Delivered.AddRange(Guard.Feed(new TerminalReplyGuard.KeyInput(chord, text)));
            };
            _processor.AnsiSequenceSwallowed += (_, swallowed) => Delivered.AddRange(Guard.Feed(new TerminalReplyGuard.SwallowedInput(swallowed)));
            Guard.Open();
        }

        internal void Type(string text)
        {
            foreach (char c in text) _queue.Enqueue(c);
            _processor.ProcessQueue();
        }

        internal void Wait(int milliseconds)
        {
            _time.Advance(TimeSpan.FromMilliseconds(milliseconds));
            _processor.ProcessQueue();
            Delivered.AddRange(Guard.Tick());
        }

        internal string[] Keys => Delivered.OfType<TerminalReplyGuard.KeyInput>().Select(key => key.Chord.Key).ToArray();
    }

    [Fact]
    public void A_key_pressed_inside_a_split_reply_acts_and_the_replys_tail_is_still_dropped()
    {
        var harness = new GuardHarness();
        harness.Type(Esc + "[?");
        harness.Wait(300);
        harness.Type(Esc + "[B");
        harness.Wait(300);
        harness.Type("7;1$y");
        harness.Wait(200);
        harness.Wait(3000);
        Assert.Equal(["Down"], harness.Keys);
    }

    [Fact]
    public void Only_the_finals_of_replies_asked_for_end_a_reply()
    {
        Assert.True(TerminalReplyGuard.IsReply(Esc + "[12;40R"));
        Assert.True(TerminalReplyGuard.IsReply(Esc + "[?62;22c"));
        Assert.True(TerminalReplyGuard.IsReply(Esc + "[?1u"));
        Assert.False(TerminalReplyGuard.IsReply(Esc + "[2A"));
        Assert.False(TerminalReplyGuard.IsReplyPrefix(Esc + "[2A"));
    }

    [Theory]
    [InlineData(new[] { 0x1F600, 0xFE0F }, false)]
    [InlineData(new[] { 0x1F600, 0xE0067, 0xE0062 }, false)]
    [InlineData(new[] { 0x1F3F4, 0xE0067, 0xE0062, 0xE0065, 0xE006E, 0xE0067, 0xE007F }, true)]
    [InlineData(new[] { 0x1F44D, 0x1F3FD }, true)]
    [InlineData(new[] { 0x1F469, 0x200D, 0x1F4BB }, true)]
    [InlineData(new[] { 0x1F469, 0x1F3FD, 0x200D, 0x1F4BB }, true)]
    [InlineData(new[] { 0x1F1E8, 0x1F1FF }, true)]
    [InlineData(new[] { 0x1F469, 0x200D }, false)]
    [InlineData(new[] { 0x2764, 0xFE0F }, false)]
    public void Only_sequences_that_draw_as_one_glyph_are_emoji_clusters(int[] codes, bool cluster) =>
        Assert.Equal(cluster, TerminalText.IsEmojiCluster(string.Concat(codes.Select(char.ConvertFromUtf32))));

    [Fact]
    public void No_message_escaped_as_it_shows_is_written_with_a_literal_ellipsis()
    {
        // Messages escaped once as they show (statuses, page problems, notices) take FileCat's own ellipsis as
        // TerminalGlyphs.Ellipsis: a literal '…' there showed as \u{2026} on the Linux console (review round 5, #8). Raw
        // drawn text ("Loading…" put on a row) is folded to '.' by the frame and is not checked.
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Join(dir, "src", "FileCat.Terminal"))) dir = Path.GetDirectoryName(dir);
        if (dir is null) { Assert.Skip("The terminal's sources are not beside this test build."); return; }
        var sink = new System.Text.RegularExpressions.Regex(
            @"\b(_status|Problem|_archiveRecoveryMessage|_interruptedMessage|_createProblem|_searchNotice|_hotlistMessage|" +
            @"_workingSetProblem|_operationDetailMessage)\s*(\?\?=|=)\s*\$?""[^""]*\u2026");
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Join(dir, "src", "FileCat.Terminal"), "*.cs"))
        {
            // Windows-only pages are drawn by Windows consoles, which have the glyph.
            if (Path.GetFileName(file).StartsWith("LocalTerminalSession.Windows", StringComparison.Ordinal)) continue;
            int number = 0;
            foreach (string line in File.ReadLines(file))
            {
                number++;
                if (!line.TrimStart().StartsWith("//", StringComparison.Ordinal) && sink.IsMatch(line))
                    found.Add(Path.GetFileName(file) + ":" + number + ": " + line.Trim());
            }
        }
        Assert.Empty(found);
    }

    [Fact]
    public void FileCats_own_ellipsis_at_its_call_sites_reads_as_the_consoles_dot()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("console-ellipsis-sites");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        // A 7z opens through the archive reader's page, which a TAR's direct listing skips.
        FileCat.Tests.ArchivePasswordReadFixture.Create(Path.Join(fixture.Source, "protected.7z"), rar: false, hidden: false);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("protected.7z", StringComparison.Ordinal)), fixture.Frame());
        // The look that a session on the Linux console has: its safe glyphs draw the ellipsis of a message as the dot.
        var look = TerminalLook.Current;
        TerminalGlyphs.LinuxConsole = true;
        TerminalLook.Current = TerminalLook.Build(new LookInputs { Tier = GlyphTier.Safe });
        try
        {
            // V on a file that lists no checksums: the status's own ellipsis is the console's dot, never its escape (review
            // round 4, #10: the call sites, not a message built here).
            fixture.Key("End");
            fixture.Key("V");
            string status = fixture.Frame(160, 30);
            Assert.DoesNotContain(@"\u{2026}", status, StringComparison.Ordinal);
            Assert.Contains("*.sfv.) to verify", status, StringComparison.Ordinal);
            // The archive opening page compares its status with the same words: it was drawn as a warning row.
            using (new HeldLane(session.IoForTests, fixture.Source))
            {
                fixture.Key("Enter");
                string opening = fixture.Frame(100, 24);
                Assert.Contains("Checking the archive", opening, StringComparison.Ordinal);
                Assert.DoesNotContain("Opening the archive reader", opening, StringComparison.Ordinal);
                Assert.DoesNotContain(@"\u{2026}", opening, StringComparison.Ordinal);
                fixture.Key("Escape");
            }
        }
        finally { TerminalGlyphs.LinuxConsole = false; TerminalLook.Current = look; }
    }

    [Fact]
    public void The_Linux_consoles_font_gets_ascii_for_the_ellipsis()
    {
        TerminalGlyphs.LinuxConsole = true;
        try
        {
            Assert.Equal("..", TerminalText.CutMark);
            var safe = TerminalLook.Build(new LookInputs { Tier = GlyphTier.Safe });
            var frame = new TerminalFrame(20, 2);
            frame.Put(0, 0, "Loading" + (char)0x2026);
            Assert.Equal("Loading.", string.Concat(frame.Compose(safe).Rows[0].Select(cell => cell.Text)).TrimEnd());
            // Only FileCat's own: a name's '…' shows escaped there, never as the look-alike "a.txt" (review round 2), and
            // file content's too.
            string name = "a" + (char)0x2026 + "txt";
            Assert.Equal(@"a\u{2026}txt", TerminalText.Evidence(name));
            Assert.Contains(@"\u{2026}", TerminalText.ContentEvidence(name), StringComparison.Ordinal);
            var named = new TerminalFrame(20, 2);
            named.Put(0, 0, TerminalText.Evidence(name));
            Assert.Equal(@"a\u{2026}txt", string.Concat(named.Compose(safe).Rows[0].Select(cell => cell.Text)).TrimEnd());
            // A '…' with a combining mark is escaped too, and never drawn as a dot with its mark lost (review round 3, L6).
            string marked = "a" + (char)0x2026 + (char)0x0301 + "txt";
            Assert.DoesNotContain((char)0x2026, TerminalText.Evidence(marked));
            var raw = new TerminalFrame(20, 2);
            raw.Put(0, 0, marked);
            Assert.DoesNotContain("a.", string.Concat(raw.Compose(safe).Rows[0].Select(cell => cell.Text)), StringComparison.Ordinal);
            // FileCat's own ellipsis in a message escaped as it shows reads as the console's dot, never as its escape.
            Assert.Equal("Counting 1 folder. Esc stops.",
                TerminalText.Evidence("Counting 1 folder" + TerminalGlyphs.Ellipsis + " Esc stops."));
            // A scrolled field's markers are ASCII: a dot there read as a dot file.
            var field = new TerminalTextField();
            field.Set("0123456789abcdefghijklmnop");
            var (runs, _) = field.Render(8);
            Assert.Equal("<", runs[0].Text);
        }
        finally { TerminalGlyphs.LinuxConsole = false; }
    }

    [Fact]
    public void LS_COLORS_falls_back_in_GNU_ls_order()
    {
        var ls = LsColors.Parse("di=34:ow=34;42:st=37;44:ex=32:*.sh=33:ln=36");
        // tw is not set: ow comes first, then st, then di.
        Assert.Same(ls.Match(LsTypeKey.OtherWritable, "x"), ls.Match(LsTypeKey.StickyOtherWritable, "x"));
        // su is not set: a setuid program takes ex.
        Assert.Same(ls.Match(LsTypeKey.Executable, "x"), ls.Match(LsTypeKey.SetUid, "x"));
        // An orphan without or takes ln.
        Assert.Same(ls.Match(LsTypeKey.Link, "x"), ls.Match(LsTypeKey.Orphan, "x"));
        // A program without ex is colored as a file: its suffix wins.
        var noExec = LsColors.Parse("*.sh=33:fi=0");
        Assert.Same(noExec.Match(LsTypeKey.File, "run.sh"), noExec.Match(LsTypeKey.Executable, "run.sh"));
        Assert.True(ls.Has(LsTypeKey.Executable));
        Assert.False(ls.Has(LsTypeKey.SetUid));
    }

    [Fact]
    public void Key_capture_names_the_right_to_left_choice_and_the_ambiguous_width()
    {
        var look = TerminalLook.Build(new LookInputs { RightToLeft = RightToLeftNames.Escape, RightToLeftReason = TerminalText.Code("tmux"), AmbiguousWide = true });
        Assert.Contains(look.Notes, note => note.ToString().StartsWith("Names: right-to-left letters escaped (tmux); ambiguous characters two cells",
            StringComparison.Ordinal));
    }

    [Fact]
    public void A_cut_cleanup_outcome_ends_in_the_cut_mark_of_the_reviews()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalText.AmbiguousWide = true;
        using var fixture = new TerminalSessionFixture("cleanup-outcome-cut");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("No interrupted jobs found.", StringComparison.Ordinal)), fixture.Frame());
        string reason = string.Join(" ", Enumerable.Repeat("The retained artifact changed before removal.", 20));
        session.ShowCleanupOutcomeForTests(new FileCat.Core.Jobs.DirectCopyCleanupResult(false, LocalizedText.Rendered(reason), null));
        // Too long for its rows, the outcome is cut with the reviews' mark: ".." where '…' draws wide (M-67), as in ASCII.
        string frame = fixture.Frame(60, 18);
        Assert.Contains(".. F3 shows it in full.", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("… F3 shows", frame, StringComparison.Ordinal);
    }

    [Fact]
    public void Bulk_rename_keeps_the_end_of_the_new_name_where_the_terminal_draws_its_arrow_wide()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalText.AmbiguousWide = true;
        const string stem = "quarterly-financial-statements-consolidated-export-of-all-regional-subsidiaries";
        using var fixture = new TerminalSessionFixture("ambiguous-rename");
        File.WriteAllText(Path.Join(fixture.Source, stem + "-part-01.tar.zst"), "1");
        fixture.Start();
        Assert.True(fixture.WaitListed("quarterly"), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("BULK RENAME", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("[N]-x");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 item will be renamed", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in new[] { (60, 18), (80, 24) })
        {
            // The row's arrow takes one cell, so the row fits and the new name keeps its end (H-12).
            string row = Assert.Single(fixture.Frame(width, height).Split('\n'), line => line.Contains("-part-01.tar", StringComparison.Ordinal));
            Assert.EndsWith("part-01.tar-x.zst\"", row.TrimEnd(), StringComparison.Ordinal);
            Assert.Contains(" > ", row, StringComparison.Ordinal);
            Assert.True(TerminalText.Width(row.TrimEnd()) <= width, row);
        }
        fixture.Key("Escape");
    }
}
