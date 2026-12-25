using System.Collections.Concurrent;
using FileCat.Core.Commands;
using System.Text;
using Terminal.Gui.Drivers;
using Terminal.Gui.Time;

namespace FileCat.Terminal.Tests;

/// <summary>
/// X10 mouse reports (ESC [ M and three bytes) from a terminal that ignores the SGR and URXVT report formats: the pinned
/// toolkit swallows the prefix and passes the three bytes on as typed keys (the second UX review's H1). They go through the
/// toolkit's own ANSI input processor here, as the host's input does, with mouse input on as that processor sets it: its
/// parser takes ESC [ M for a mouse report before it asks a key pattern. Earlier tests fed a bare parser with mouse input
/// off, where a key pattern saw the prefix, and passed while the installed terminal typed every report.
/// </summary>
public sealed class TerminalMouseReportTests
{
    private static readonly string Esc = ((char)0x1B).ToString();

    /// <summary>
    /// The host's input path: the toolkit's input processor with FileCat's pattern and watch installed, and the host's key
    /// handler, which drops what the filter drops. Each other key is written as its text, or its chord in angle brackets.
    /// </summary>
    private sealed class Host
    {
        private readonly ConcurrentQueue<char> _queue = new();
        private readonly AnsiInputProcessor _processor;
        private readonly StringBuilder _typed = new();

        internal long Now = 1_000;

        internal Host(bool install = true)
        {
            _processor = new AnsiInputProcessor(_queue, new VirtualTimeProvider());
            var filter = new X10MouseReportFilter(() => Now);
            if (install) Assert.True(LegacyKeyPattern.Install(_processor.GetParser(), filter));
            _processor.KeyDown += (_, key) =>
            {
                if (install && filter.Drops(key)) return;
                var (chord, text) = TerminalKeyTranslation.Translate(key);
                if (!string.IsNullOrEmpty(text)) _typed.Append(text);
                else _typed.Append('<').Append(chord).Append('>');
            };
            // Mouse reports the toolkit reads as such are written as their flags in square brackets.
            _processor.MouseEventParsed += (_, mouse) => _typed.Append('[').Append(mouse.Flags).Append(']');
        }

        /// <summary>What the session is handed for <paramref name="input"/>, read from the terminal in one go.</summary>
        internal string Type(string input)
        {
            _typed.Clear();
            foreach (char c in input) _queue.Enqueue(c);
            _processor.ProcessQueue();
            return _typed.ToString();
        }
    }

    [Fact]
    public void The_toolkit_alone_types_the_report_bytes()
    {
        // A toolkit update that consumes the report itself makes the filter redundant; this test then says so.
        Assert.Equal("CF*", new Host(install: false).Type(Esc + "[MCF*"));
    }

    [Fact]
    public void Report_bytes_are_dropped_and_keys_around_them_are_typed()
    {
        var host = new Host();
        // Pointer motion over columns 74-76 (C = motion, j k l = column + 32, * = row + 32), a left press, and keys.
        Assert.Equal("az", host.Type("a" + Esc + "[MCj*" + Esc + "[MCk*" + Esc + "[MCl*" + Esc + "[M !!" + "z"));
        // The installed package test's reports: C (Actions), F (Find files) and ] (history forward) are never typed.
        Assert.Equal("", host.Type(Esc + "[MCF*" + Esc + "[MC]*" + Esc + "[M#F*"));
        // Ordinary keys that look like parts of a report stay keys.
        Assert.Equal("M[Ckj*", host.Type("M[Ckj*"));
        // A legacy key still arrives as its key, and an SGR report is not typed either.
        Assert.Equal("<" + new KeyChord("Home", KeyMods.None) + ">x", host.Type(Esc + "[7~x"));
        Assert.Equal("[" + global::Terminal.Gui.Input.MouseFlags.PositionReport + "]y", host.Type(Esc + "[<35;38;10My"));
    }

    [Fact]
    public void Reports_written_one_at_a_time_are_each_dropped()
    {
        var host = new Host();
        // As the installed package test writes them: one report per write, each a while after the last.
        foreach (string report in new[] { "[MCF*", "[MC]*", "[M#F*" })
        {
            Assert.Equal("", host.Type(Esc + report));
            host.Now += 250;
        }
        Assert.Equal("ok", host.Type("ok"));
    }

    [Fact]
    public void A_key_after_the_window_is_typed()
    {
        var host = new Host();
        // A prefix with no report bytes after it, then a key typed a second later.
        Assert.Equal("", host.Type(Esc + "[M"));
        host.Now += 1_000;
        Assert.Equal("r", host.Type("r"));
    }

    [Fact]
    public void A_press_and_its_release_in_one_read_type_nothing()
    {
        var host = new Host();
        // Left press and release at column 10, row 8 (the third review: the press's space marked a row), then a key.
        Assert.Equal("z", host.Type(Esc + "[M *(" + Esc + "[M#*(" + "z"));
        // A decision's letters in the column byte (k Keep both, r Replace) and a drag of many reports in one read.
        Assert.Equal("", host.Type(Esc + "[M k(" + Esc + "[M#k(" + Esc + "[M r(" + Esc + "[M#r("));
        var drag = new StringBuilder();
        for (int column = 30; column < 80; column++) drag.Append(Esc).Append("[M@").Append((char)(32 + column)).Append('*');
        Assert.Equal("Y", host.Type(drag + "Y"));
        // Nothing is left pending afterwards: the next ordinary keys are typed.
        Assert.Equal("ok", host.Type("ok"));
    }

    [Fact]
    public void A_fresh_screens_filter_replaces_the_earlier_one()
    {
        var queue = new ConcurrentQueue<char>();
        var processor = new AnsiInputProcessor(queue, new VirtualTimeProvider());
        var parser = processor.GetParser();
        long now = 1_000;
        var first = new X10MouseReportFilter(() => now);
        var second = new X10MouseReportFilter(() => now);
        Assert.True(LegacyKeyPattern.Install(parser, first));
        Assert.True(LegacyKeyPattern.Install(parser, second));
        int raised = 0;
        processor.KeyDown += (_, key) =>
        {
            if (!second.Drops(key)) raised++;
        };
        foreach (char c in Esc + "[MCF*") queue.Enqueue(c);
        processor.ProcessQueue();
        // The second screen's filter marked the report (so its handler dropped all three bytes); the first saw nothing.
        Assert.Equal(0, raised);
        Assert.False(first.Consume());
    }

    [Fact]
    public void The_toolkit_alone_reads_the_back_and_forward_buttons_as_a_left_and_a_middle_button()
    {
        // A toolkit update that reads buttons 8 and 9 itself makes the watch's reading redundant; this test then says so.
        var host = new Host(install: false);
        Assert.Contains("LeftButtonPressed", host.Type(Esc + "[<128;10;5M"), StringComparison.Ordinal);
        Assert.Contains("MiddleButtonPressed", host.Type(Esc + "[<129;10;5M"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_back_and_forward_buttons_move_as_alt_left_and_alt_right_and_click_nothing()
    {
        var host = new Host();
        string back = "<" + new KeyChord("Left", KeyMods.Alt) + ">", forward = "<" + new KeyChord("Right", KeyMods.Alt) + ">";
        // A press and its release, as terminals send them: one move, and no click on the row under the pointer.
        Assert.Equal(back, host.Type(Esc + "[<128;10;5M" + Esc + "[<128;10;5m"));
        Assert.Equal(forward, host.Type(Esc + "[<129;40;12M" + Esc + "[<129;40;12m"));
        // With Shift, Meta or Ctrl held (4, 8, 16) the button still moves; motion while it is held (32) does nothing.
        Assert.Equal(back + back + back, host.Type(Esc + "[<132;1;1M" + Esc + "[<136;1;1M" + Esc + "[<144;1;1M"));
        Assert.Equal("", host.Type(Esc + "[<160;3;3M" + Esc + "[<161;4;4M"));
        // Keys around them are typed, and the other buttons stay the toolkit's mouse reports.
        Assert.Equal("a" + back + "z", host.Type("a" + Esc + "[<128;10;5M" + Esc + "[<128;10;5mz"));
        string left = host.Type(Esc + "[<0;10;5M" + Esc + "[<0;10;5m");
        Assert.Contains("LeftButtonPressed", left, StringComparison.Ordinal);
        Assert.DoesNotContain("<", left, StringComparison.Ordinal);
        Assert.Contains("WheeledUp", host.Type(Esc + "[<64;10;5M"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[<128;10;5M", MouseReportWatch.BackCode)]
    [InlineData("[<129;10;5M", MouseReportWatch.ForwardCode)]
    [InlineData("[<128;10;5m", MouseReportWatch.IgnoredCode)]
    [InlineData("[<129;10;5m", MouseReportWatch.IgnoredCode)]
    [InlineData("[<160;10;5M", MouseReportWatch.IgnoredCode)]
    [InlineData("[<0;10;5M", null)]
    [InlineData("[<2;10;5M", null)]
    [InlineData("[<64;10;5M", null)]
    [InlineData("[<130;10;5M", null)]
    [InlineData("[128;10;5M", null)]
    public void Only_the_back_and_forward_buttons_reports_read_otherwise(string report, int? code)
    {
        string? readsAs = MouseReportWatch.ExtraButtonReadsAs(Esc + report);
        Assert.Equal(code is null ? null : Esc + "[" + code + "~", readsAs);
    }

    [Fact]
    public void Mouse_tracking_reports_buttons_but_not_pointer_motion()
    {
        Assert.Equal(Esc + "[?1003l" + Esc + "[?1002h", TerminalEntry.MouseButtonEventTracking);
        // Restoring the terminal turns off what FileCat itself turned on (the third review's N5).
        Assert.Equal(Esc + "[?1002l" + Esc + "[?1000l", TerminalEntry.MouseTrackingOff);
    }
}
