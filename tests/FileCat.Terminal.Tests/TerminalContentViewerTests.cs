using System.Text;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;

namespace FileCat.Terminal.Tests;

public sealed class TerminalContentViewerTests
{
    [Fact]
    public void TextAndHexUseHeldPagedBytesAndEscapeTerminalControls()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Join(Path.GetTempPath(), "filecat-viewer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "note.txt");
            File.WriteAllText(path, "alpha\n\u001b[31mred\nlast", new UTF8Encoding(false));
            using var source = LinuxHeldContentSource.Open(path);
            byte[] prefix = File.ReadAllBytes(path);
            using var viewer = new TerminalContentViewer(source, TextDecoding.Detect(prefix), hex: false);
            var screen = Wait(viewer);
            Assert.Contains(screen.Lines, line => line.Text.Contains("alpha", StringComparison.Ordinal));
            Assert.Contains(screen.Lines, line => line.Text.Contains(@"\u{1B}", StringComparison.Ordinal));
            Assert.DoesNotContain(screen.Lines, line => line.Text.Contains('\u001b'));
            Assert.Equal(viewer.Length, screen.NextOffset);
            viewer.ToggleHex(80);
            screen = Wait(viewer);
            Assert.Contains(screen.Lines, line => line.Text.Contains("61 6C 70 68 61", StringComparison.Ordinal));
            Assert.Contains(screen.Lines, line => line.Text.Contains("alpha", StringComparison.Ordinal));
            long escape = viewer.Find("1B 5B 33 31", 0, backward: false, CancellationToken.None);
            Assert.Equal(6, escape);
            viewer.Jump(escape);
            screen = Wait(viewer);
            Assert.Contains(screen.Lines, line => line.Text.Contains("1B 5B 33 31", StringComparison.Ordinal));
            viewer.ToggleHex(80);
            long red = viewer.Find("red", 0, backward: false, CancellationToken.None);
            Assert.Equal(11, red);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Utf16PagesAdvanceAtCodeUnitBoundaries()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Join(Path.GetTempPath(), "filecat-viewer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "unicode.txt");
            File.WriteAllText(path, "one\ntwo\nthree", Encoding.Unicode);
            using var source = LinuxHeldContentSource.Open(path);
            var bytes = File.ReadAllBytes(path);
            using var viewer = new TerminalContentViewer(source, TextDecoding.Detect(bytes), hex: false);
            var screen = Wait(viewer, rows: 2);
            Assert.Equal(2, viewer.Offset);
            Assert.Equal(18, screen.NextOffset); // BOM plus two four-unit lines.
            viewer.Forward(screen.NextOffset);
            screen = Wait(viewer, rows: 2);
            Assert.Contains(screen.Lines, line => line.Text.Contains("three", StringComparison.Ordinal));
            viewer.PageUp(80, 2);
            Assert.Equal(2, viewer.Offset);
            viewer.ToggleHex(80);
            Assert.Equal(0, viewer.Offset);
            screen = Wait(viewer, rows: 2);
            Assert.Contains(screen.Lines, line => line.Text.Contains("FF FE", StringComparison.Ordinal));
            viewer.ToggleHex(80);
            long? thirdLine = viewer.FindLine(3, CancellationToken.None);
            Assert.Equal(18, thirdLine);
            viewer.Jump(thirdLine!.Value);
            screen = Wait(viewer, rows: 2);
            Assert.Contains(screen.Lines, line => line.Text.Contains("three", StringComparison.Ordinal));
            Assert.Null(viewer.FindLine(99, CancellationToken.None));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void LineNumbersHitsAtTheirLineStartAndModeSwitchesKeepThePlace()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Join(Path.GetTempPath(), "filecat-viewer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "notes.txt");
            var text = new StringBuilder();
            for (int i = 1; i <= 40; i++) text.Append(i == 31 ? "line thirty-one has the MARK word\n" : $"line {i}\n");
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            using var source = LinuxHeldContentSource.Open(path);
            using var viewer = new TerminalContentViewer(source, TextDecoding.Detect(File.ReadAllBytes(path)), hex: false);
            // From the start the gutter counts lines, and paging forward keeps counting.
            var screen = Wait(viewer, rows: 4);
            Assert.StartsWith("       1 │ line 1", screen.Lines[0].Text, StringComparison.Ordinal);
            viewer.Forward(screen.NextOffset);
            screen = Wait(viewer, rows: 4);
            Assert.StartsWith("       5 │ line 5", screen.Lines[0].Text, StringComparison.Ordinal);

            // A hit shows from the start of its line, with the matched cells marked.
            long hit = viewer.Find("MARK", 0, backward: false, CancellationToken.None);
            viewer.JumpToHit(hit, viewer.EncodedLength("MARK"), 80);
            screen = Wait(viewer, rows: 4);
            var first = screen.Lines[0];
            Assert.Contains("line thirty-one has the MARK word", first.Text, StringComparison.Ordinal);
            // The view starts at the hit's line. Its number is unknown after a jump: the gutter shows an ellipsis (never a
            // byte offset in place of a number) until it is counted.
            Assert.True(viewer.Offset < hit);
            Assert.StartsWith("       … │ line thirty-one", first.Text, StringComparison.Ordinal);
            Assert.NotNull(first.Mark);
            Assert.Equal("MARK", TerminalText.SliceCells(first.Text, first.Mark.Value.Column, first.Mark.Value.Cells));
            long counted = Assert.IsType<long>(viewer.ComputeLine(viewer.Offset, CancellationToken.None));
            viewer.SetTopLine(viewer.Offset, counted);
            screen = Wait(viewer, rows: 4);
            Assert.StartsWith("      31 │ line thirty-one", screen.Lines[0].Text, StringComparison.Ordinal);

            // Tab keeps the place: hex starts at the row holding it, and text comes back to the start of the same line,
            // never in the middle of one.
            long place = viewer.Offset;
            viewer.ToggleHex(80);
            Assert.Equal(place - place % 16, viewer.Offset);
            screen = Wait(viewer, rows: 2);
            Assert.Contains(screen.Lines, line => line.Mark is not null);
            viewer.ToggleHex(80);
            Assert.Equal(place, viewer.Offset);
            viewer.Home();
            Assert.Equal(1, viewer.TopLine);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void LongUtf8LineCanBePannedAndCrossesTheByteWindowWithoutReplacement()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Join(Path.GetTempPath(), "filecat-viewer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "long.txt");
            string content = "left" + new string('x', 120) + "right\n" + new string('y', 4095) + "😺tail";
            File.WriteAllText(path, content, new UTF8Encoding(false));
            using var source = LinuxHeldContentSource.Open(path);
            using var viewer = new TerminalContentViewer(source,
                TextDecoding.Detect(Encoding.UTF8.GetBytes(content).AsSpan(0, 4096)), hex: false);
            var screen = Wait(viewer, rows: 1);
            Assert.DoesNotContain("right", screen.Lines[0].Text);
            viewer.Pan(124);
            screen = Wait(viewer, rows: 1);
            Assert.Contains("right", screen.Lines[0].Text);
            viewer.Forward(screen.NextOffset);
            viewer.Pan(-124);
            screen = Wait(viewer, rows: 2);
            Assert.DoesNotContain(screen.Lines, line => line.Text.Contains('�'));
            viewer.Forward(screen.NextOffset);
            screen = Wait(viewer, rows: 2);
            Assert.Contains(screen.Lines, line => line.Text.Contains("😺tail", StringComparison.Ordinal));
            Assert.DoesNotContain(screen.Lines, line => line.Text.Contains('�'));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Lines_scroll_one_at_a_time_End_shows_the_last_lines_and_nothing_pages_past_the_end()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Join(Path.GetTempPath(), "filecat-viewer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "notes.txt");
            var text = new StringBuilder();
            for (int i = 1; i <= 300; i++) text.Append($"{i:000}: the quick brown fox\n");
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            using var source = LinuxHeldContentSource.Open(path);
            using var viewer = new TerminalContentViewer(source, TextDecoding.Detect(File.ReadAllBytes(path)), hex: false);
            var screen = Wait(viewer, rows: 5);
            // Down and Up move one line and keep counting.
            viewer.LineDown(80);
            viewer.LineDown(80);
            screen = Wait(viewer, rows: 5);
            Assert.StartsWith("       3 │ 003:", screen.Lines[0].Text, StringComparison.Ordinal);
            viewer.LineUp(80);
            screen = Wait(viewer, rows: 5);
            Assert.StartsWith("       2 │ 002:", screen.Lines[0].Text, StringComparison.Ordinal);

            // End shows the last lines, numbered once counted, with an end marker; no page follows it.
            viewer.End(80, 5);
            screen = Wait(viewer, rows: 6);
            Assert.StartsWith("       … │ 296:", screen.Lines[0].Text, StringComparison.Ordinal);
            Assert.Contains("300:", screen.Lines[4].Text, StringComparison.Ordinal);
            Assert.Contains("end of file", screen.Lines[5].Notice?.ToString(), StringComparison.Ordinal);
            viewer.SetTopLine(viewer.Offset, Assert.IsType<long>(viewer.ComputeLine(viewer.Offset, CancellationToken.None)));
            screen = Wait(viewer, rows: 6);
            Assert.StartsWith("     296 │ 296:", screen.Lines[0].Text, StringComparison.Ordinal);
            long end = viewer.Offset;
            viewer.Forward(screen.NextOffset);
            Assert.Equal(end, viewer.Offset);

            // A page up from there is the five lines before; a change of encoding keeps the place and the number.
            viewer.PageUp(80, 5);
            screen = Wait(viewer, rows: 5);
            Assert.StartsWith("     291 │ 291:", screen.Lines[0].Text, StringComparison.Ordinal);
            long place = viewer.Offset;
            viewer.CycleEncoding();
            Assert.Equal(place, viewer.Offset);

            // Tab from a hex row in the middle of a line returns to that line's start.
            viewer.ToggleHex(80);
            viewer.LineDown(80);
            viewer.ToggleHex(80);
            Assert.True(viewer.Offset <= place + 16 && viewer.Offset >= place, $"{viewer.Offset} vs {place}");
            screen = Wait(viewer, rows: 2);
            Assert.Contains(": the quick", screen.Lines[0].Text, StringComparison.Ordinal);
            Assert.DoesNotContain("+ │", screen.Lines[0].Text, StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static (IReadOnlyList<TerminalContentViewer.ScreenLine> Lines, long NextOffset, bool Loading)
        Wait(TerminalContentViewer viewer, int rows = 4)
    {
        (IReadOnlyList<TerminalContentViewer.ScreenLine> Lines, long NextOffset, bool Loading) result = default;
        Assert.True(SpinWait.SpinUntil(() =>
        {
            result = viewer.Screen(80, rows);
            return !result.Loading;
        }, TimeSpan.FromSeconds(5)));
        return result;
    }
}
