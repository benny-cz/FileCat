using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Themes;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Attribute snapshots (spec §3.11) of real pages in every look: ANSI on a dark and a light terminal, monochrome, and the
/// eight painted themes at truecolor. They check M-37's hierarchy (one cursor bar, titles as labels with a rule, key chips,
/// nothing underlined but column labels and content escapes) and M-45's criterion against the reference palettes.
/// </summary>
public sealed class TerminalLookSnapshotTests
{
    private static readonly TerminalRole[] CursorRoles =
        [TerminalRole.CursorBar, TerminalRole.CursorMarked, TerminalRole.WarningCursor, TerminalRole.ErrorCursor];

    private static readonly TerminalRole[] ReverseAllowed =
        [TerminalRole.ChipKey, TerminalRole.PromptSelection, TerminalRole.SearchHit, TerminalRole.ErrorChip, TerminalRole.TitleDestructive];

    internal static IEnumerable<(string Name, TerminalLook Look)> Looks(LsColors? ls = null)
    {
        yield return ("ANSI dark", TerminalLook.Build(new LookInputs { LsColors = ls }));
        yield return ("ANSI light", TerminalLook.Build(new LookInputs { Light = true, Background = BackgroundSource.Osc11, LsColors = ls }));
        yield return ("monochrome", TerminalLook.Build(new LookInputs { Depth = new ColorDepthDetection(TerminalColorDepth.Monochrome, 2, LocalizedText.Rendered("NO_COLOR")) }));
        foreach (var tokens in ThemeTokens.All)
            yield return (tokens.Name, TerminalLook.Build(new LookInputs
            {
                Theme = new ThemeChoice(tokens.Name, tokens.DisplayName, tokens, LocalizedText.Rendered("test")),
                Depth = new ColorDepthDetection(TerminalColorDepth.TrueColor, 4, LocalizedText.Rendered("COLORTERM")),
                LsColors = ls,
            }));
    }

    /// <summary>The checks of M-37's "Done when" (and M-45's criterion for ANSI) on one frame in one look.</summary>
    internal static void Check(string page, TerminalFrame frame, (string Name, TerminalLook Look) look, bool list, bool rows)
    {
        var composed = frame.Compose(look.Look);
        int width = composed.Width, height = composed.Height;
        RoleStyle Style(ComposedCell cell) => ComposedFrame.StyleOf(cell, look.Look);
        string Where(int y) => $"{page}, {look.Name}, row {y}: |{composed.RowText(y)}|\n{composed.AsAttributedText(look.Look)}";
        // At most one cursor bar, and exactly one where a list has rows.
        var cursorRows = Enumerable.Range(0, height).Where(y => composed.Rows[y].Any(cell => CursorRoles.Contains(cell.Role))).ToList();
        Assert.True(cursorRows.Count <= 1, $"{page}, {look.Name}: cursor bars on rows {string.Join(", ", cursorRows)}\n{composed.AsAttributedText(look.Look)}");
        if (list && rows) Assert.True(cursorRows.Count == 1, $"{page}, {look.Name}: no cursor bar\n{composed.AsAttributedText(look.Look)}");
        for (int y = 0; y < height; y++)
        {
            var row = composed.Rows[y];
            bool cursorRow = cursorRows.Contains(y);
            if (look.Look.Kind == LookKind.Painted)
            {
                // No other full-width row background reaches 3:1 against the page.
                var page3 = look.Look.Painted!.Page;
                int strong = row.Count(cell => Style(cell) is var s &&
                    ThemeColor.Contrast((s.Reverse ? s.Foreground : s.Background).Rgb, page3) >= Gates.Cursor);
                if (!cursorRow) Assert.True(strong < width / 2, Where(y));
                // Painted cells never use the terminal's default colors.
                Assert.All(row, cell => Assert.True(Style(cell).Foreground.Kind == TermColorKind.Rgb && Style(cell).Background.Kind == TermColorKind.Rgb, Where(y)));
            }
            else if (!cursorRow)
            {
                // Reverse elsewhere only in chips, selections and search hits.
                foreach (var cell in row)
                    if (Style(cell).Reverse && cell.Text.Trim().Length > 0)
                        Assert.True(ReverseAllowed.Contains(cell.Role), $"{cell.Role} reversed: " + Where(y));
            }
            else
            {
                // On the cursor row of ANSI and monochrome, bars are # on -, never blocks reverse video would invert.
                Assert.DoesNotContain(row, cell => cell.Text is "█" or "░");
            }
            foreach (var cell in row)
            {
                var style = Style(cell);
                // Nothing but column labels and content escapes is underlined, and no blank is.
                if (style.Underline)
                    Assert.True(cell.Role is TerminalRole.ColumnHeader or TerminalRole.Escape && cell.Text.Trim().Length > 0,
                        $"{cell.Role} '{cell.Text}' underlined: " + Where(y));
                if (look.Look.Kind == LookKind.Ansi && style.Foreground.Kind == TermColorKind.Indexed && !style.Reverse && cell.Text.Trim().Length > 0)
                {
                    // M-45: no colored role adds bold, and each color passes on every reference palette of its class.
                    Assert.False(style.Bold, $"{cell.Role} colored and bold: " + Where(y));
                    foreach (var palette in look.Look.Light ? TerminalPalette.LightReferences : TerminalPalette.DarkReferences)
                        Assert.True(AnsiTheme.Passes(palette[style.Foreground.Value]!.Value, palette),
                            $"{cell.Role} index {style.Foreground.Value} on {palette.Name}: " + Where(y));
                }
            }
        }
        // Titles are text-only labels with a rule to the end of their row.
        if (composed.Rows[0].Any(cell => cell.Role is TerminalRole.TitleActive or TerminalRole.TitleTarget or TerminalRole.TitleDestructive))
        {
            // The rule runs to the end of the row (in the two-panel view, to the end of the right panel); a label that
            // already fills the row has no room for one.
            var last = composed.Rows[0].Last(cell => cell.Role != TerminalRole.Page);
            Assert.True(Array.LastIndexOf(composed.Rows[0], last) >= width - 2, Where(0));
            Assert.True(last.Role is TerminalRole.RuleActive or TerminalRole.RuleTarget or TerminalRole.RuleDestructive ||
                composed.Rows[0].All(cell => cell.Role is TerminalRole.TitleActive or TerminalRole.TitleTarget or TerminalRole.TitleDestructive),
                Where(0));
            Assert.All(composed.Rows[0].Where(cell => cell.Role is TerminalRole.TitleActive or TerminalRole.TitleTarget),
                cell => Assert.False(Style(cell).Reverse, Where(0)));
        }
        // Footers draw keys and labels apart.
        var keyRow = composed.Rows[height - 1];
        if (keyRow.Any(cell => cell.Role == TerminalRole.ChipKey) && keyRow.Any(cell => cell.Role == TerminalRole.ChipLabel))
            Assert.NotEqual(look.Look.Style(TerminalRole.ChipKey, TerminalRegion.KeyRow), look.Look.Style(TerminalRole.ChipLabel, TerminalRegion.KeyRow));
    }

    [Fact]
    public void Every_page_in_every_look_has_one_cursor_bar_ruled_titles_chips_and_no_underlined_names()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("look-snapshots");
        Directory.CreateDirectory(Path.Join(fixture.Source, "docs"));
        File.WriteAllText(Path.Join(fixture.Source, "a_b.txt"), "underscore");
        File.WriteAllText(Path.Join(fixture.Source, "a b.txt"), "space");
        File.WriteAllText(Path.Join(fixture.Source, "notes.md"), string.Join("\n", Enumerable.Range(0, 80).Select(i => $"line {i}: needle here")));
        File.WriteAllBytes(Path.Join(fixture.Source, "big.bin"), new byte[40_000]);
        File.WriteAllText(Path.Join(fixture.Source, "run.sh"), "#!/bin/sh\n");
        File.SetUnixFileMode(Path.Join(fixture.Source, "run.sh"), (UnixFileMode)0b111_101_101);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.md", StringComparison.Ordinal)), fixture.Frame());
        var pages = new List<(string Page, TerminalFrame Frame, bool List, bool Rows)>();
        void Take(string page, bool list, bool rows, int width = 80, int height = 24)
        {
            fixture.Frame(width, height);
            pages.Add((page, session.Render(width, height), list, rows));
        }
        // The panels with a mark, at 80x24 (both panels) and 70x20 (one panel).
        session.OnKey(new KeyChord("+", KeyMods.Shift), "+");
        fixture.Type("notes.md");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 marked", StringComparison.Ordinal)), fixture.Frame());
        Take("panels", true, true);
        Take("one panel", true, true, 70, 20);
        // A prompt over the panels.
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Type("/tm");
        Take("Location prompt", true, true);
        fixture.Key("Escape");
        // The Actions menu and Help, Key capture and the theme picker.
        fixture.Key("C");
        Take("Actions", true, true);
        fixture.Key("Escape");
        fixture.Key("F1");
        Take("Help", false, false);
        fixture.Key("K");
        Take("Key capture", false, false);
        fixture.Key("Escape");
        fixture.Key("Escape");
        fixture.Key("T");
        Take("Theme picker", true, true);
        fixture.Key("Escape");
        fixture.Key("Escape");
        // The viewer with a search hit, and the hex view.
        fixture.Key("Home");
        while (!fixture.Frame().Split('\n').Any(line => line.StartsWith(">", StringComparison.Ordinal) && line.Contains("notes.md", StringComparison.Ordinal)))
            fixture.Key("Down");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("line 0", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("/");
        fixture.Type("needle");
        fixture.Key("Enter");
        fixture.WaitFor(frame => frame.Contains("needle", StringComparison.Ordinal));
        Take("Viewer", false, false);
        fixture.Key("Escape");
        fixture.Key("X");
        // The bytes load after the page opens: a busy machine showed "Loading held file bytes…" with no cursor bar yet.
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX PATCH", StringComparison.Ordinal) &&
            !frame.Contains("Loading held file bytes", StringComparison.Ordinal) &&
            frame.Split('\n').Any(line => line.StartsWith("0000", StringComparison.Ordinal))), fixture.Frame());
        Take("Hex", true, true);
        fixture.Key("Escape");
        fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal));
        // The copy review of the marked file.
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Destination", StringComparison.Ordinal)), fixture.Frame());
        Take("Copy review", false, false);
        fixture.Key("Escape");
        // Disk usage with its bars, and its issues list.
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("Share", StringComparison.Ordinal) && frame.Contains("big.bin", StringComparison.Ordinal)), fixture.Frame());
        Take("Disk usage", true, true);
        Take("Disk usage at 100x30", true, true, 100, 30);
        fixture.Key("I");
        Take("Disk usage issues", true, false);
        fixture.Key("Escape");
        fixture.Key("Escape");
        // Operations.
        fixture.Key("F12");
        Take("Operations", true, false);
        fixture.Key("Escape");
        foreach (var (page, frame, list, rows) in pages)
            foreach (var look in Looks())
                Check(page, frame, look, list, rows);
        // a_b and a b render differently: no name is underlined, so the underscore and the space stay themselves.
        var panels = pages[0].Frame.Compose(TerminalLook.Current);
        Assert.Contains(panels.Rows, row => composedText(row).Contains("a_b.txt", StringComparison.Ordinal));
        Assert.Contains(panels.Rows, row => composedText(row).Contains("a b.txt", StringComparison.Ordinal));
        static string composedText(ComposedCell[] row) => string.Concat(row.Select(cell => cell.Text));
    }

    [Fact]
    public void Folders_have_one_role_in_the_panels_and_in_disk_usage_and_disk_usage_bars_use_blocks()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("look-folders");
        Directory.CreateDirectory(Path.Join(fixture.Source, "photos"));
        File.WriteAllBytes(Path.Join(fixture.Source, "photos", "one.raw"), new byte[30_000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "big.iso"), new byte[50_000]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("big.iso", StringComparison.Ordinal)), fixture.Frame());
        // The parent row takes the focus, so photos/ is drawn as a name, not under the cursor bar.
        fixture.Key("Home");
        fixture.Frame();
        var panels = session.Render(80, 24).Compose(TerminalLook.Current);
        var folderInPanels = panels.Rows.SelectMany(row => row).First(cell => cell.Text == "p" && cell.Role == TerminalRole.Folder);
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("photos/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Frame();
        var usage = session.Render(80, 24).Compose(TerminalLook.Current);
        // photos/ is not focused (the largest row is): it is drawn in the folder role, as in the panels.
        Assert.True(usage.Rows.Any(row => row.Any(cell => cell.Text == "p" && cell.Role == folderInPanels.Role)),
            usage.AsAttributedText(TerminalLook.Current));
        // Bars: blocks on a track, no [####------].
        string text = usage.Text();
        Assert.DoesNotContain("[#", text, StringComparison.Ordinal);
        Assert.Contains(usage.Rows, row => row.Any(cell => cell.Text == "█" && cell.Role == TerminalRole.BarFill));
        Assert.Contains(usage.Rows, row => row.Any(cell => cell.Text == "░" && cell.Role == TerminalRole.BarTrack));
        // On the cursor row the ANSI look draws # on -.
        var cursorRow = usage.Rows.Single(row => row.Any(cell => cell.Role == TerminalRole.CursorBar));
        Assert.Contains(cursorRow, cell => cell.Text is "#" or "-");
        // A painted theme draws eighth blocks on a track background in the full tier.
        var terminal = Looks().Single(look => look.Name == "Terminal").Look;
        var painted = session.Render(80, 24).Compose(terminal);
        Assert.Contains(painted.Rows, row => row.Any(cell => cell.Role == TerminalRole.BarTrack && cell.Text == " "));
        Assert.Equal(terminal.Painted!.BarTrack, terminal.Style(TerminalRole.BarTrack).Background.Rgb);
    }

    [Fact]
    public void GNU_dircolors_defaults_in_ANSI_keep_folder_roles_for_sticky_and_other_writable_folders()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("look-dircolors");
        foreach (var (name, mode) in new[] { ("ow-dir", 0b111_111_111), ("st-dir", 0b1_111_101_101), ("tw-dir", 0b1_111_111_111), ("plain-dir", 0b111_101_101) })
        {
            string path = Path.Join(fixture.Source, name);
            Directory.CreateDirectory(path);
            File.SetUnixFileMode(path, (UnixFileMode)mode);
        }
        File.WriteAllText(Path.Join(fixture.Source, "pack.tar"), "tar");
        File.WriteAllText(Path.Join(fixture.Source, "notes~"), "backup");
        var ls = LsColors.Parse(LsColors.GnuDefaults);
        var session = fixture.Start();
        session.LsColorsForTests = ls;
        Assert.True(fixture.WaitFor(frame => frame.Contains("tw-dir", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (name, look) in Looks(ls).Where(look => look.Look.Kind == LookKind.Ansi))
        {
            ComposedFrame? latest = null;
            var folder = look.Style(TerminalRole.Folder);
            // The ls -lF facts (the folders' mode bits) are read off the loop: wait until tw-dir is known as sticky and
            // other-writable (before, it is an ordinary di folder, bold blue).
            Assert.True(SpinWait.SpinUntil(() =>
            {
                fixture.Frame();
                latest = session.Render(80, 24).Compose(look);
                return ComposedFrame.StyleOf(NameCell(latest, "tw-dir"), look) == folder;
            }, TimeSpan.FromSeconds(10)), latest?.AsAttributedText(look));
            var composed = latest!;
            // ow=34;42, st=37;44 and tw=30;42 lose their backgrounds; what is left fails the class or is the foreground's twin.
            Assert.Equal(folder, ComposedFrame.StyleOf(NameCell(composed, "tw-dir"), look));
            if (!look.Light) Assert.Equal(folder, ComposedFrame.StyleOf(NameCell(composed, "ow-dir"), look));
            else Assert.Equal(new RoleStyle(TermColor.Index(4), TermColor.Default), ComposedFrame.StyleOf(NameCell(composed, "ow-dir"), look));
            Assert.Equal(folder, ComposedFrame.StyleOf(NameCell(composed, "st-dir"), look));
            // di=01;34 as the person's ls shows it; *.tar=01;31.
            Assert.Equal(new RoleStyle(TermColor.Index(4), TermColor.Default, Bold: true), ComposedFrame.StyleOf(NameCell(composed, "plain-dir"), look));
            Assert.Equal(new RoleStyle(TermColor.Index(1), TermColor.Default, Bold: true), ComposedFrame.StyleOf(NameCell(composed, "pack.tar"), look));
            // No name is black on a dark terminal or white on a light one.
            foreach (var cell in composed.Rows.SelectMany(row => row))
            {
                var style = ComposedFrame.StyleOf(cell, look);
                if (style.Foreground.Kind != TermColorKind.Indexed) continue;
                Assert.DoesNotContain(style.Foreground.Value, look.Light ? new[] { 7, 15 } : new[] { 0, 8 });
            }
        }
    }

    [Fact]
    public void A_link_row_s_orphan_and_folder_target_states_come_from_the_facts_read_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("look-link-facts");
        // The targets sit in the other panel's folder: the listed folder's own watcher sees nothing of them.
        string target = Path.Join(fixture.Destination, "target.txt");
        File.WriteAllText(target, "t");
        Directory.CreateDirectory(Path.Join(fixture.Destination, "target-dir"));
        File.CreateSymbolicLink(Path.Join(fixture.Source, "z-link.txt"), target);
        File.CreateSymbolicLink(Path.Join(fixture.Source, "a-link-dir"), Path.Join(fixture.Destination, "target-dir"));
        var ls = LsColors.Parse("ln=01;36:or=01;31");
        int Index(LsColors colors, LsTypeKey key, string name) => colors.IndexOf(colors.Match(key, name)!) + 1;
        var session = fixture.Start();
        session.LsColorsForTests = ls;
        Assert.True(fixture.WaitListed("z-link.txt", "a-link-dir"), fixture.Frame());
        // Focused, the link's detail line names its target once its facts are read.
        fixture.Key("End");
        Assert.True(fixture.WaitFor(frame => frame.Contains("z-link.txt\" -> ", StringComparison.Ordinal)), fixture.Frame());
        // Nothing is read in the background from here on: the rows' facts and where their links lead come from these two lanes.
        using (var facts = HeldLane.Named(session.IoForTests, LocalTerminalSession.FactsLane(fixture.Source)))
        using (var targets = HeldLane.Named(session.IoForTests, LocalTerminalSession.LinkTargetLane(target)))
        {
            Assert.True(SpinWait.SpinUntil(() => facts.IsHeld && targets.IsHeld, TimeSpan.FromSeconds(10)));
            fixture.Frame();
            Assert.Equal(Index(ls, LsTypeKey.Link, "z-link.txt"), session.NameStyleForTests("z-link.txt").Ls);
            // The target goes. Frames draw from those facts and check nothing themselves, so the row is as it was read.
            File.Delete(target);
            for (int i = 0; i < 5; i++) fixture.Frame();
            Assert.Equal(Index(ls, LsTypeKey.Link, "z-link.txt"), session.NameStyleForTests("z-link.txt").Ls);
        }
        // Read again, the link is an orphan.
        fixture.Key("R", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(_ => session.NameStyleForTests("z-link.txt").Ls == Index(ls, LsTypeKey.Orphan, "z-link.txt")),
            fixture.Frame());
        // ln=target colors a link to a folder as a folder, from the same facts.
        var asTarget = LsColors.Parse("ln=target:di=01;34");
        session.LsColorsForTests = asTarget;
        Assert.True(fixture.WaitFor(_ => session.NameStyleForTests("a-link-dir").Ls == Index(asTarget, LsTypeKey.Directory, "a-link-dir")),
            fixture.Frame());
    }

    [Fact]
    public void A_link_whose_target_never_answers_holds_neither_the_facts_nor_the_other_links()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("look-hung-target");
        const UnixFileMode Runnable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string script = Path.Join(fixture.Source, "run.sh");
        File.WriteAllText(script, "#!/bin/sh\n");
        File.SetUnixFileMode(script, Runnable);
        // A link into a different mount that stopped answering: reading where it leads blocks until the test ends.
        // A directory named "stalled-mount" under Destination is still on Destination's mount and would correctly
        // serialize this read with the healthy link's target read on the same per-mount lane.
        string stalled = Path.Join("/proc", "filecat-stalled-target-" + Guid.NewGuid().ToString("N"));
        File.CreateSymbolicLink(Path.Join(fixture.Source, "a-stalled-link"), stalled);
        File.CreateSymbolicLink(Path.Join(fixture.Source, "b-dead-link"), Path.Join(fixture.Destination, "gone"));
        Assert.NotEqual(LocalTerminalSession.LinkTargetLane(stalled),
            LocalTerminalSession.LinkTargetLane(Path.Join(fixture.Destination, "gone")));
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        string inner = Path.Join(fixture.Source, "sub", "inner.sh");
        File.WriteAllText(inner, "#!/bin/sh\n");
        File.SetUnixFileMode(inner, Runnable);
        using var release = new ManualResetEventSlim();
        var session = fixture.Start();
        session.FactsDeadline = TimeSpan.FromMilliseconds(500);
        session.LinkTargetReader = target =>
        {
            if (target == stalled) release.Wait(TimeSpan.FromSeconds(60));
            return TerminalEntryFacts.TargetState(target);
        };
        var ls = LsColors.Parse("ln=01;36:or=01;31");
        int Index(LsTypeKey key, string name) => ls.IndexOf(ls.Match(key, name)!) + 1;
        session.LsColorsForTests = ls;
        try
        {
            // While that read waits, ls -F's markers come, and the other link is drawn as the orphan it is.
            Assert.True(fixture.WaitFor(frame => frame.Contains("run.sh*", StringComparison.Ordinal)), fixture.Frame());
            Assert.True(fixture.WaitFor(_ => session.NameStyleForTests("b-dead-link").Ls == Index(LsTypeKey.Orphan, "b-dead-link")),
                fixture.Frame());
            // The stalled link is drawn as a link: what it leads to is not known.
            Assert.Equal(Index(LsTypeKey.Link, "a-stalled-link"), session.NameStyleForTests("a-stalled-link").Ls);
            // And for the rest of the session: a folder opened later gets its facts.
            fixture.Key("Home");
            fixture.Key("Down");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("inner.sh*", StringComparison.Ordinal)), fixture.Frame());
        }
        finally { release.Set(); }
    }

    private static ComposedCell NameCell(ComposedFrame composed, string name)
    {
        foreach (var row in composed.Rows)
        {
            string text = string.Concat(row.Select(cell => cell.Text.Length == 0 ? "" : cell.Text));
            int at = text.IndexOf(name, StringComparison.Ordinal);
            if (at >= 0 && at < row.Length) return row[at];
        }
        throw new Xunit.Sdk.XunitException(name + " is not on the screen:\n" + composed.Text());
    }

    [Fact]
    public void Titles_rules_and_key_chips_are_composed_from_the_existing_tones()
    {
        var frame = new TerminalFrame(40, 6);
        frame.Put(0, 0, "=^.^=  Operations", true, tone: FrameTone.Accent);
        frame.Put(2, 0, "> row one", true, 40);
        frame.Put(3, 0, "──────", tone: FrameTone.Muted);
        frame.Put(5, 0, HintRowTests.Row("{F1} Help {F3} View  {Escape} Back"), tone: FrameTone.Accent);
        var composed = frame.Compose(TerminalLook.Build(new LookInputs()));
        Assert.Equal("=^.^=  Operations ──────────────────────", composed.RowText(0));
        Assert.Equal(TerminalRole.TitleActive, composed.Rows[0][0].Role);
        Assert.Equal(TerminalRole.RuleActive, composed.Rows[0][39].Role);
        Assert.Equal(TerminalRole.CursorBar, composed.Rows[2][0].Role);
        Assert.Equal(TerminalRole.Separator, composed.Rows[3][0].Role);
        var keys = composed.Rows[5];
        Assert.Equal(TerminalRole.ChipKey, keys[0].Role);
        Assert.Equal(TerminalRole.ChipKey, keys[1].Role);
        Assert.Equal(TerminalRole.ChipLabel, keys[3].Role);
        Assert.Equal(TerminalRole.ChipKey, keys[8].Role);
        Assert.Equal(TerminalRole.ChipKey, keys[17].Role);
        // A warning title is a destructive page's: it carries "!".
        var destructive = new TerminalFrame(40, 3);
        destructive.Put(0, 0, "=^.^=  DELETE PERMANENTLY", true, tone: FrameTone.Warning);
        Assert.StartsWith("=^.^=  ! DELETE PERMANENTLY ─", destructive.Compose(TerminalLook.Build(new LookInputs())).RowText(0), StringComparison.Ordinal);
    }

    [Fact]
    public void Errors_are_text_where_their_color_reads_and_a_short_chip_where_it_does_not()
    {
        var frame = new TerminalFrame(50, 6);
        frame.Put(2, 0, "! Cannot list this folder: permission denied", role: TerminalRole.Error);
        frame.Put(3, 0, "Refused: the folder changed", role: TerminalRole.Error);
        frame.Put(4, 0, "and its rest wraps here", role: TerminalRole.ErrorContinued);
        // ANSI dark: bright red text, every line.
        var ansi = TerminalLook.Build(new LookInputs());
        var dark = frame.Compose(ansi);
        Assert.All(dark.Rows[2].Take(44), cell => Assert.Equal(TerminalRole.Error, cell.Role));
        Assert.Equal(TermColor.Index(9), ComposedFrame.StyleOf(dark.Rows[4][0], ansi).Foreground);
        // Classic Dark: its error sits too close to its marks, so errors chip: "! Cannot" and "Refused" only, then body text.
        var classicDark = TerminalLook.Build(new LookInputs
        {
            Theme = new ThemeChoice("ClassicDark", LocalizedText.Rendered("Classic Dark"), ThemeTokens.ClassicDark, LocalizedText.Rendered("test")),
            Depth = new ColorDepthDetection(TerminalColorDepth.TrueColor, 4, LocalizedText.Rendered("COLORTERM")),
        });
        Assert.True(classicDark.ErrorAsChip);
        var chipped = frame.Compose(classicDark);
        Assert.Equal("! Cannot", string.Concat(chipped.Rows[2].Where(cell => cell.Role == TerminalRole.ErrorChip).Select(cell => cell.Text)));
        Assert.Equal("Refused", string.Concat(chipped.Rows[3].Where(cell => cell.Role == TerminalRole.ErrorChip).Select(cell => cell.Text)));
        Assert.Equal(TerminalRole.Body, chipped.Rows[2][10].Role);
        Assert.Equal(classicDark.Style(TerminalRole.Body), ComposedFrame.StyleOf(chipped.Rows[4][0], classicDark));
        var chip = classicDark.Style(TerminalRole.ErrorChip);
        Assert.True(ThemeColor.Contrast(chip.Foreground.Rgb, chip.Background.Rgb) >= Gates.Text);
    }
}
