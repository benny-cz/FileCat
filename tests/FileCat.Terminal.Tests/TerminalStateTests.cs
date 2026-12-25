using System.Collections.Immutable;
using System.Text;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.Content;
using FileCat.Core.Inspect;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Recovery;
using FileCat.Tests;
using FileCat.Themes;
using Keys = FileCat.Core.Inspect.InspectionSection.Keys;

namespace FileCat.Terminal.Tests;

/// <summary>
/// What the terminal decides by a value, where it once read the words of a text (the rows of CONVERSION_RULES.md §5). Each
/// decision is asked with other words, as another language has them, or with the same words from another place.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalStateTests
{
    [Fact]
    public void T33_The_quit_prompt_shows_on_the_password_page_without_a_message_of_its_own()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("state-quit");
        ArchivePasswordReadFixture.Create(Path.Join(fixture.Source, "protected.7z"), rar: false, hidden: true);
        fixture.Start();
        Assert.True(fixture.WaitListed("protected.7z"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.FramesAdvanceClock = false;
        fixture.Key("Q", KeyMods.Ctrl);
        string[] rows = fixture.Frame().Split('\n');
        Assert.Equal(rows.Length - 1, Array.FindIndex(rows, row => row.Contains("Press Ctrl+Q again within 3 seconds to quit", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("shared", true)]
    [InlineData("directory-allocation", false)]
    public void T34_Hard_links_are_marked_by_the_rows_family(string family, bool marked)
    {
        AnalysisTreeItem[] rows =
        [
            Row("Gemeinsam genutzte Dateien", family, synthetic: true, 4, 5),
            // One member shares its bytes with nobody, and a file's own row counts nothing for others.
            Row("Shared hard-linked files", family, synthetic: true, 6),
            Row("Shared hard-linked files", family, synthetic: false, 7, 8),
        ];
        Assert.Equal(marked ? [4, 5] : [], LocalTerminalSession.SharedMembers(rows).Order());

        static AnalysisTreeItem Row(string name, string family, bool synthetic, params ImmutableArray<ulong> members) =>
            new("shared:scope", "scope", name, null, AnalysisKind.Special, synthetic, true, 80, 0, 0, false, false, family, [], members);
    }

    [Fact]
    public void T36_A_denial_is_told_by_the_failure_and_not_by_its_words()
    {
        string folder = Directory.CreateTempSubdirectory("filecat-state-").FullName;
        try
        {
            // A folder cannot be read as a file: the runtime denies it on every system, also to an administrator.
            var denied = Assert.Throws<UnauthorizedAccessException>(() => File.OpenRead(folder));
            Assert.True(LocalTerminalSession.IsPlainDenial(denied));
            Assert.False(LocalTerminalSession.IsPlainDenial(Assert.Throws<FileNotFoundException>(() => File.OpenRead(Path.Join(folder, "none")))));

            // A refusal of FileCat's own keeps what it says, also where it repeats the runtime's words.
            Assert.False(LocalTerminalSession.IsPlainDenial(Refusal(denied.Message)));
            Assert.False(LocalTerminalSession.IsPlainDenial(Refusal(denied.Message + " It is a link to /data, which can be listed instead.")));
            Assert.False(LocalTerminalSession.IsPlainDenial(null));
        }
        finally { Directory.Delete(folder); }

        static UnauthorizedAccessException Refusal(string message) =>
            Assert.Throws<UnauthorizedAccessException>(void () => throw new UnauthorizedAccessException(message));
    }

    [Fact]
    public void T36_A_denied_folder_says_so_in_two_words()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        if (Environment.IsPrivilegedProcess) { Assert.Skip("Nothing is denied to root."); return; }
        using var fixture = new TerminalSessionFixture("state-denied");
        string closed = Path.Join(fixture.Source, "closed");
        Directory.CreateDirectory(closed, UnixFileMode.None);
        try
        {
            fixture.Start();
            Assert.True(fixture.WaitListed("closed"), fixture.Frame());
            fixture.Key("End");
            fixture.Key("Enter");
            // Wide enough for the panel's own note: the status line may tell something else by then.
            Assert.True(SpinWait.SpinUntil(() => fixture.Frame(140, 24).Contains("Cannot list this folder: permission denied",
                StringComparison.Ordinal), TimeSpan.FromSeconds(10)), fixture.Frame(140, 24));
        }
        finally { File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>The value starts at column 13, as the report sets it; the label is another language's.</summary>
    [Theory]
    [InlineData(Keys.Dimensions, "640 × 480 Pixel", "640 x 480 Pixel")]
    [InlineData(Keys.Resolution, "96 × 96 dpi", "96 x 96 dpi")]
    [InlineData(Keys.Video, "H.264, 1920 × 1080", "H.264, 1920 x 1080")]
    [InlineData(Keys.Video, "a × b, 1920 × 1080", "a × b, 1920 x 1080")]
    [InlineData(Keys.Orientation, "um 90° gedreht", "um 90 degrees gedreht")]
    [InlineData(Keys.Encoding, "µ-law", "mu-law")]
    [InlineData(Keys.MinimumSdk, "3 (Android 1–3)", "3 (Android 1-3)")]
    [InlineData(Keys.TargetSdk, "2 (Android 1–3)", "2 (Android 1-3)")]
    [InlineData(Keys.TargetSdk, "R–S", "R–S")]
    public void T38_A_fields_key_says_which_signs_are_the_inspectors_own(string key, string value, string ascii)
    {
        TerminalGlyphs.LinuxConsole = true;
        try
        {
            Assert.Equal("  Feld       " + ascii, Text(key));
            Assert.Equal("  Feld       " + value, Text(null));
        }
        finally { TerminalGlyphs.LinuxConsole = false; }
        Assert.Equal("  Feld       " + value, Text(key));

        string Text(string? field) => LocalTerminalSession.StaticFactsText(new InspectionLine("  Feld       " + value, InspectionLineKind.Field, 13) { Key = field });
    }

    [Fact]
    public void T40_Every_role_that_a_theme_reports_has_a_name_of_its_own()
    {
        Assert.All(ThemeTokens.All, theme =>
        {
            var names = new PaintedTheme(theme).Resolution.Keys.Select(role => role.DisplayName().ToString()).ToList();
            Assert.Equal(20, names.Count);
            Assert.Equal(names.Distinct(StringComparer.Ordinal), names);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() => TerminalRole.Page.DisplayName());
    }

    [Theory]
    [InlineData(EncodingGuessKind.PlainAscii, "nur ASCII-Zeichen", "ASCII")]
    [InlineData(EncodingGuessKind.ValidUtf8, "plain ASCII", "UTF-8")]
    [InlineData(EncodingGuessKind.Unknown, "plain ASCII", "UTF-8")]
    public void T42_The_viewer_names_ASCII_by_what_was_found(EncodingGuessKind kind, string evidence, string label)
    {
        using var source = new MemoryContent(Encoding.ASCII.GetBytes("plain text\n"));
        using var viewer = new TerminalContentViewer(source, new EncodingGuess(new UTF8Encoding(false), 0, LocalizedText.Rendered(evidence), false) { Kind = kind }, hex: false);
        Assert.Equal(label, viewer.EncodingLabel);
    }

    [Fact]
    public void Every_section_of_Help_has_a_heading_of_its_own()
    {
        var headings = Enum.GetValues<HelpSection>().Select(section => section.DisplayName().ToString()).ToList();
        Assert.Equal(headings.Distinct(StringComparer.Ordinal), headings);
        Assert.All(Enum.GetValues<HelpSection>(), section =>
            Assert.Equal(new HelpParagraph(section.DisplayName(), FrameTone.Accent, section), (HelpParagraph)section));
        // An accented line that names no section is no heading.
        Assert.Null(((HelpParagraph)(HelpSection.Viewer.DisplayName(), FrameTone.Accent)).Section);
    }

    /// <summary>The sections stand in the order of the enumeration, with their key tables and sentences under them.</summary>
    [Fact]
    public void Help_shows_every_section_once_in_order()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("state-help");
        Assert.Equal(Enum.GetValues<HelpSection>().Select(section => section.DisplayName().ToString()),
            fixture.Start().HelpLinesForTests(200).Where(line => line.Tone == FrameTone.Accent).Select(line => line.Text));
    }

    [Theory]
    [InlineData("F1", HelpSection.Panels)]
    [InlineData("F3 F1", HelpSection.Viewer)]
    [InlineData("F F1", HelpSection.FindFiles)]
    [InlineData("F8 F1", HelpSection.Delete)]
    [InlineData("F5 F1", HelpSection.ReviewedTransfers)]
    [InlineData("F12 F1", HelpSection.OperationsAndRecovery)]
    internal void Help_opens_at_the_section_about_the_page(string keys, HelpSection section)
    {
        using var session = new TerminalScenarioSession(9_100_000 + (int)section);
        session.Run(new TerminalScenario("help-" + section, "Help", "alpha01.txt", keys));
        var frame = session.Capture(80, 24);
        Assert.Equal("Help", frame.Page);
        Assert.Single(frame.Rows, row => row.Contains("[" + section.DisplayName() + "]", StringComparison.Ordinal));
        Assert.Equal(section == HelpSection.Panels ? 1 : 0, frame.Rows.Count(row => row.TrimEnd() == HelpSection.Panels.DisplayName()));
    }

    [Theory]
    [InlineData("filecat-no-such-program", true)]
    [InlineData("tools/filecat-no-such-program", false)]
    public void A_missing_program_is_told_from_one_that_is_refused(string command, bool notFound)
    {
        Assert.Null(TerminalHandoff.Resolve(command, out LocalizedText? problem, out bool missing));
        Assert.Equal(notFound, missing);
        Assert.Equal(notFound ? command + " was not found on an absolute PATH entry." : "a program path must be absolute.", problem);
    }

    [Theory]
    [InlineData("full", GlyphTier.Full)]
    [InlineData(" Narrow ", GlyphTier.Narrow)]
    [InlineData("SAFE", GlyphTier.Safe)]
    [InlineData("ascii", GlyphTier.Ascii)]
    [InlineData("wide", null)]
    [InlineData(null, null)]
    internal void The_glyph_tier_that_the_person_chose_is_known_as_theirs(string? variable, GlyphTier? chosen)
    {
        string? Env(string name) => name == "FILECAT_GLYPHS" ? variable : name == "TERM" ? "xterm-kitty" : null;
        Assert.Equal(chosen, TerminalGlyphs.Chosen(Env));
        var (tier, reason) = TerminalGlyphs.Detect(Env, utf8: true, windows: false, hiddenPseudoConsole: false);
        Assert.Equal(chosen is { } own ? (own, "FILECAT_GLYPHS=" + variable!.Trim().ToLowerInvariant()) : (GlyphTier.Full, "kitty"), (tier, reason));
    }

    [Theory]
    [InlineData(0, 0, 0, "", "")]
    [InlineData(2, 0, 0, "2 partly lost", "2 partly lost inside")]
    [InlineData(1200, 3, 1, "1,200 partly lost, 1 incomplete, 3 uncertain", "1,200 partly lost, 1 incomplete, 3 uncertain inside")]
    public void Losses_are_counted_with_and_without_where_they_are(int partial, int uncertain, int incomplete, string counts, string inside)
    {
        var losses = new RecoveryInside(partial, uncertain, incomplete);
        Assert.Equal((counts, inside), (LocalTerminalSession.RecoveryInsideCounts(losses)?.ToString() ?? "", LocalTerminalSession.RecoveryInsideText(losses)?.ToString() ?? ""));
    }

    private sealed class MemoryContent(byte[] bytes) : IHeldContentSource
    {
        public string DisplayName => "sample.txt";
        public long Length => bytes.Length;
        public bool CanSeek => true;
        public string? LocalPath => null;
        public ContentRevision? GetRevision() => new(bytes.Length, 0, "memory");
        public bool IsStillNamed() => true;
        public int Read(long offset, Span<byte> buffer)
        {
            var rest = bytes.AsSpan((int)Math.Min(offset, bytes.Length));
            rest = rest[..Math.Min(rest.Length, buffer.Length)];
            rest.CopyTo(buffer);
            return rest.Length;
        }
        public void Dispose() { }
    }
}
