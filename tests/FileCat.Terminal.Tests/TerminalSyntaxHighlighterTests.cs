using System.Text;
using System.Diagnostics;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Themes;

namespace FileCat.Terminal.Tests;

public sealed class TerminalSyntaxHighlighterTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("sample.cs", "/* open", "still */ public string Name = \"cat\";", "Comment")]
    [InlineData("sample.json", "{\"name\": 42}", "{\"ready\": true}", "String")]
    [InlineData("sample.xml", "<!-- open", "still --> <item value=\"cat\"/>", "Comment")]
    [InlineData("sample.md", "```csharp", "public string Name;", "String")]
    [InlineData("sample.sh", "cat <<EOF", "the content", "String")]
    [InlineData("sample.py", "\"\"\"open", "still\"\"\" def hello():", "String")]
    [InlineData("sample.ps1", "@\"", "hello", "String")]
    public void Qualified_languages_keep_multiline_state_and_return_to_code(string path, string first, string second,
        string continuedKind)
    {
        var language = Assert.IsType<TerminalSyntaxHighlighter.Language>(TerminalSyntaxHighlighter.ForPath(path));
        var opened = TerminalSyntaxHighlighter.Parse(language, first, TerminalSyntaxHighlighter.State.Normal);
        Assert.True(opened.Complete);
        var continued = TerminalSyntaxHighlighter.Parse(language, second, opened.Next);
        Assert.True(continued.Complete);
        Assert.Contains(continued.Tokens, token => token.Kind.ToString() == continuedKind);
        Assert.All(continued.Tokens, token => Assert.True(token.Start >= 0 && token.End <= second.Length && token.Start < token.End));
        if (language is TerminalSyntaxHighlighter.Language.CSharp or TerminalSyntaxHighlighter.Language.Xml or
            TerminalSyntaxHighlighter.Language.Python or TerminalSyntaxHighlighter.Language.Json)
            Assert.Equal(TerminalSyntaxHighlighter.Mode.Normal, continued.Next.Mode);
        if (language is TerminalSyntaxHighlighter.Language.Shell or TerminalSyntaxHighlighter.Language.PowerShell or
            TerminalSyntaxHighlighter.Language.Markdown)
        {
            string closer = language switch
            {
                TerminalSyntaxHighlighter.Language.Shell => "EOF",
                TerminalSyntaxHighlighter.Language.PowerShell => "\"@",
                _ => "```",
            };
            Assert.Equal(TerminalSyntaxHighlighter.Mode.Normal,
                TerminalSyntaxHighlighter.Parse(language, closer, continued.Next).Next.Mode);
        }
    }

    [Fact]
    public void Unknown_and_oversized_lines_stay_plain_with_bounded_state()
    {
        Assert.Null(TerminalSyntaxHighlighter.ForPath("notes.txt"));
        var language = TerminalSyntaxHighlighter.Language.CSharp;
        var longLine = TerminalSyntaxHighlighter.Parse(language,
            new string('x', TerminalSyntaxHighlighter.MaximumLineCharacters + 1), TerminalSyntaxHighlighter.State.Normal);
        Assert.False(longLine.Complete);
        Assert.Equal(TerminalSyntaxHighlighter.Mode.Disabled, longLine.Next.Mode);
        Assert.Empty(TerminalSyntaxHighlighter.Parse(language, "public class C {}", longLine.Next).Tokens);
        var punctuation = TerminalSyntaxHighlighter.Parse(TerminalSyntaxHighlighter.Language.Json,
            new string(',', TerminalSyntaxHighlighter.MaximumTokensPerLine + 1), TerminalSyntaxHighlighter.State.Normal);
        Assert.False(punctuation.Complete);
        Assert.Empty(punctuation.Tokens);
    }

    [Fact]
    public void Language_specific_comment_and_tag_boundaries_keep_their_lexical_roles()
    {
        var plain = TerminalSyntaxHighlighter.State.Normal;
        var python = TerminalSyntaxHighlighter.Parse(TerminalSyntaxHighlighter.Language.Python, "x=1#note", plain);
        Assert.Contains(python.Tokens, token => token.Kind == TerminalSyntaxHighlighter.Kind.Comment && token.Start == 3);
        var shell = TerminalSyntaxHighlighter.Parse(TerminalSyntaxHighlighter.Language.Shell, "echo x#part;#note", plain);
        Assert.Contains(shell.Tokens, token => token.Kind == TerminalSyntaxHighlighter.Kind.Comment && token.Start == 12);
        var xml = TerminalSyntaxHighlighter.Parse(TerminalSyntaxHighlighter.Language.Xml, "<item/>", plain);
        Assert.Contains(xml.Tokens, token => token.Kind == TerminalSyntaxHighlighter.Kind.Type && token.Start == 1);
    }

    [Theory]
    [InlineData("sample.cs", "// first part", "second part", "public class C {}")]
    [InlineData("sample.py", "# first part", "second part", "def hello():")]
    [InlineData("sample.sh", "# first part", "second part", "if true; then")]
    public void Wrapped_line_comments_continue_then_reset_at_newline(string path, string first, string second, string next)
    {
        var language = Assert.IsType<TerminalSyntaxHighlighter.Language>(TerminalSyntaxHighlighter.ForPath(path));
        var opened = TerminalSyntaxHighlighter.Parse(language, first, TerminalSyntaxHighlighter.State.Normal, completeLine: false);
        Assert.True(opened.Complete);
        Assert.Equal(TerminalSyntaxHighlighter.Mode.LineComment, opened.Next.Mode);
        var continued = TerminalSyntaxHighlighter.Parse(language, second, opened.Next, completeLine: true);
        Assert.All(continued.Tokens, token => Assert.Equal(TerminalSyntaxHighlighter.Kind.Comment, token.Kind));
        Assert.Equal(TerminalSyntaxHighlighter.Mode.Normal, continued.Next.Mode);
        Assert.Equal(0, continued.Next.LineCharacters);
        Assert.Contains(TerminalSyntaxHighlighter.Parse(language, next, continued.Next).Tokens,
            token => token.Kind == TerminalSyntaxHighlighter.Kind.Keyword);
    }

    [Fact]
    public void Logical_line_cap_applies_across_wrapped_segments()
    {
        var language = TerminalSyntaxHighlighter.Language.CSharp;
        var first = TerminalSyntaxHighlighter.Parse(language, new string('a', 2500),
            TerminalSyntaxHighlighter.State.Normal, completeLine: false);
        Assert.True(first.Complete);
        Assert.Equal(2500, first.Next.LineCharacters);
        var second = TerminalSyntaxHighlighter.Parse(language, new string('b', 1597), first.Next, completeLine: true);
        Assert.False(second.Complete);
        Assert.Equal(TerminalSyntaxHighlighter.Mode.Disabled, second.Next.Mode);
    }

    [Fact]
    public void Semantic_ink_meets_the_text_gate_on_both_painted_panel_pages()
    {
        TerminalRole[] roles =
        [
            TerminalRole.SyntaxComment, TerminalRole.SyntaxKeyword, TerminalRole.SyntaxString,
            TerminalRole.SyntaxNumber, TerminalRole.SyntaxType, TerminalRole.SyntaxPunctuation,
            TerminalRole.SyntaxError,
        ];
        foreach (var tokens in ThemeTokens.All)
        {
            var painted = new PaintedTheme(tokens);
            foreach (TerminalRole role in roles)
            {
                var style = painted.Style(role);
                Assert.Equal(TermColorKind.Rgb, style.Foreground.Kind);
                Assert.True(ThemeColor.Contrast(style.Foreground.Rgb, painted.Page) >= Gates.Text,
                    $"{tokens.Name} {role} on active page");
                Assert.True(ThemeColor.Contrast(style.Foreground.Rgb, painted.TargetPage) >= Gates.Text,
                    $"{tokens.Name} {role} on target page");
            }
        }
    }

    [Fact]
    public void Viewer_is_off_by_default_and_preserves_search_and_positions_when_enabled()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The held-file route needs Linux."); return; }
        string root = Path.Join(Path.GetTempPath(), "filecat-syntax-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "sample.cs");
            string sourceText = "public class Cat {\n\tstring name = \"Miaow\"; // note\n}\n";
            File.WriteAllText(path, sourceText, new UTF8Encoding(false));
            using var source = LinuxHeldContentSource.Open(path);
            using var viewer = new TerminalContentViewer(source, TextDecoding.Detect(File.ReadAllBytes(path)), hex: false);
            Assert.True(viewer.SyntaxAvailable);
            Assert.False(viewer.SyntaxEnabled);
            var plain = Wait(viewer);
            Assert.All(plain.Lines, line => Assert.Empty(line.Syntax ?? []));
            viewer.SyntaxEnabled = true;
            var colored = Wait(viewer);
            Assert.Equal(plain.NextOffset, colored.NextOffset);
            Assert.Equal(plain.Lines.Select(line => line.Text), colored.Lines.Select(line => line.Text));
            Assert.Contains(colored.Lines.SelectMany(line => line.Syntax ?? []), span => span.Role == TerminalRole.SyntaxKeyword);
            long hit = viewer.Find("Miaow", 0, backward: false, CancellationToken.None);
            viewer.JumpToHit(hit, viewer.EncodedLength("Miaow"), 80);
            var searched = Wait(viewer);
            Assert.Contains(searched.Lines, line => line.Mark is not null &&
                TerminalText.SliceCells(line.Text, line.Mark.Value.Column, line.Mark.Value.Cells) == "Miaow");
            long before = viewer.Offset;
            viewer.Wrap = true;
            var wrapped = Wait(viewer, width: 28);
            Assert.All(wrapped.Lines.SelectMany(line => line.Syntax ?? []), span =>
                Assert.InRange(span.Column + span.Cells, 1, 28));
            Assert.Equal(before, viewer.Offset);
            viewer.ToggleHex(80);
            Assert.All(Wait(viewer).Lines, line => Assert.Empty(line.Syntax ?? []));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Deep_jump_without_checkpoint_stays_plain_and_sequential_checkpoint_recovers()
    {
        string line = "public class Cat " + new string('x', 2048) + "\n";
        byte[] bytes = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(line, 200)));
        using var source = new MemorySource(bytes);
        using var viewer = new TerminalContentViewer(source, TextDecoding.Detect(bytes.AsSpan(0, 4096)), hex: false)
        { SyntaxEnabled = true };
        long deep = line.Length * 170L;
        viewer.Jump(deep);
        var plain = Wait(viewer);
        Assert.All(plain.Lines, row => Assert.Empty(row.Syntax ?? []));
        Assert.InRange(viewer.LastSyntaxRecoveryBytes, 0, 256 * 1024);
        Assert.InRange(source.BytesRead, 0, 128 * 1024);
        viewer.Home();
        for (int step = 0; viewer.Offset <= deep && step < 300; step++)
        {
            var screen = Wait(viewer);
            if (screen.NextOffset >= deep) break;
            viewer.Forward(screen.NextOffset);
        }
        viewer.Jump(deep);
        var colored = Wait(viewer);
        Assert.Contains(colored.Lines.SelectMany(row => row.Syntax ?? []), span => span.Role == TerminalRole.SyntaxKeyword);
        Assert.InRange(viewer.SyntaxCachedStates, 1, 512);
        Assert.InRange(viewer.LastSyntaxRecoveryBytes, 0, 256 * 1024);
        source.Replace(Encoding.ASCII.GetBytes("/* new comment\ncontinued */ public class Cat {}\n"));
        Assert.True(viewer.Refresh());
        Assert.Equal(1, viewer.SyntaxCachedStates);
    }

    [Fact]
    public void Viewer_key_toggles_syntax_without_changing_text_or_hex_mode()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal session needs Linux."); return; }
        using var fixture = new TerminalSessionFixture("syntax-toggle");
        File.WriteAllText(Path.Join(fixture.Source, "sample.cs"), "public class Cat { string Name = \"Miaow\"; }\n");
        fixture.Start();
        Assert.True(fixture.WaitListed("sample.cs"), fixture.Frame());
        fixture.Key("Home");
        for (int i = 0; i < 4 && !fixture.Frame().Split('\n').Any(row =>
            row.StartsWith('>') && row.Contains("sample.cs", StringComparison.Ordinal)); i++) fixture.Key("Down");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("public class Cat", StringComparison.Ordinal)), fixture.Frame());
        var plain = fixture.Session!.Render(80, 24);
        Assert.DoesNotContain(plain.Runs, run => run.Role is TerminalRole.SyntaxKeyword or TerminalRole.SyntaxString);
        fixture.Key("S");
        Assert.Contains("Syntax colors on", fixture.Frame(), StringComparison.Ordinal);
        var colored = fixture.Session.Render(80, 24);
        Assert.Contains(colored.Runs, run => run.Role == TerminalRole.SyntaxKeyword);
        Assert.Contains("public class Cat", colored.AsMonospaceText(), StringComparison.Ordinal);
        fixture.Key("Tab");
        Assert.DoesNotContain(fixture.Session.Render(80, 24).Runs, run => run.Role is TerminalRole.SyntaxKeyword or TerminalRole.SyntaxString);
        fixture.Key("Tab");
        Assert.Contains(fixture.Session.Render(80, 24).Runs, run => run.Role == TerminalRole.SyntaxKeyword);
        fixture.Key("S");
        Assert.DoesNotContain(fixture.Session.Render(80, 24).Runs, run => run.Role is TerminalRole.SyntaxKeyword or TerminalRole.SyntaxString);
    }

    [Fact]
    public void Baseline_cached_screen_measurement_keeps_syntax_work_inside_the_declared_caps()
    {
        byte[] bytes = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(
            "public class Cat { string Name = \"Miaow\"; }\n", 200)));
        using var source = new MemorySource(bytes);
        using var viewer = new TerminalContentViewer(source, TextDecoding.Detect(bytes.AsSpan(0, 4096)), hex: false);
        Wait(viewer);
        const int trials = 200;
        var plainClock = Stopwatch.StartNew();
        for (int i = 0; i < trials; i++) viewer.Screen(80, 5);
        plainClock.Stop();
        viewer.SyntaxEnabled = true;
        Wait(viewer);
        var syntaxClock = Stopwatch.StartNew();
        for (int i = 0; i < trials; i++) viewer.Screen(80, 5);
        syntaxClock.Stop();
        output.WriteLine($"Cached 5-row viewer: plain {plainClock.Elapsed.TotalMilliseconds:0.00} ms/{trials} screens; " +
            $"syntax {syntaxClock.Elapsed.TotalMilliseconds:0.00} ms/{trials} screens; source bytes {source.BytesRead}.");
        Assert.InRange(viewer.LastSyntaxRecoveryBytes, 0, 256 * 1024);
        Assert.InRange(viewer.SyntaxCachedStates, 1, 512);
    }

    private sealed class MemorySource(byte[] bytes) : IHeldContentSource
    {
        private byte[] _bytes = bytes;
        private int _version;
        private int _bytesRead;
        internal int BytesRead => Volatile.Read(ref _bytesRead);
        public string DisplayName => "sample.cs";
        public long Length => _bytes.Length;
        public bool CanSeek => true;
        public string? LocalPath => null;
        public ContentRevision? GetRevision() => new(_bytes.Length, _version, "memory");
        public bool IsStillNamed() => true;
        public int Read(long offset, Span<byte> buffer)
        {
            if (offset >= _bytes.Length) return 0;
            int count = (int)Math.Min(buffer.Length, _bytes.Length - offset);
            _bytes.AsSpan((int)offset, count).CopyTo(buffer);
            Interlocked.Add(ref _bytesRead, count);
            return count;
        }
        internal void Replace(byte[] value) { _bytes = value; _version++; }
        public void Dispose() { }
    }

    private static (IReadOnlyList<TerminalContentViewer.ScreenLine> Lines, long NextOffset, bool Loading)
        Wait(TerminalContentViewer viewer, int width = 80)
    {
        (IReadOnlyList<TerminalContentViewer.ScreenLine> Lines, long NextOffset, bool Loading) result = default;
        Assert.True(SpinWait.SpinUntil(() =>
        {
            result = viewer.Screen(width, 5);
            return !result.Loading;
        }, TimeSpan.FromSeconds(5)));
        return result;
    }
}
