using System.Text.RegularExpressions;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// P3 findings in the viewer, the hex editor and file diff: panning stops at the widest line (L-48), the hex header names
/// its staging limit (L-35), the hex editor's opening message goes when the open is done or given up (L-37), and file diff
/// takes n and N as the viewer does (L-39).
/// </summary>
public sealed partial class TerminalViewerHexDiffP3Tests
{
    private static string Row(string frame, int row) => frame.Split('\n')[row];

    [GeneratedRegex(@"pan \+(\d+)")]
    private static partial Regex PanShown();

    private static int Pan(TerminalSessionFixture fixture) =>
        PanShown().Match(Row(fixture.Frame(), 2)) is { Success: true } match ? int.Parse(match.Groups[1].Value) : 0;

    [Fact]
    public void Panning_stops_where_the_widest_line_shows_its_end()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("viewer-pan-limit");
        File.WriteAllText(Path.Join(fixture.Source, "short.txt"), "one\ntwo\nthree\n");
        File.WriteAllText(Path.Join(fixture.Source, "wide.txt"), "start\n" + new string('w', 200) + "\nend\n");
        fixture.Start();
        Assert.True(fixture.WaitListed("wide.txt"), fixture.Frame());
        // The widest line here is "three": Right stops with its last character in view, and goes no further.
        fixture.Key("Home");
        for (int i = 0; i < 6 && !fixture.Frame().Contains("\"short.txt\"", StringComparison.Ordinal); i++) fixture.Key("Down");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("three", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Right");
        Assert.Equal(4, Pan(fixture));
        fixture.Key("Right");
        Assert.Equal(4, Pan(fixture));
        fixture.Key("Left");
        Assert.Equal(0, Pan(fixture));
        fixture.Key("Escape");
        // A 200-character line pans by 16 until only its last character shows, then Right stops; one Left comes back.
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("start", StringComparison.Ordinal)), fixture.Frame());
        int last = 0;
        for (int i = 0; i < 20; i++)
        {
            fixture.Key("Right");
            int now = Pan(fixture);
            Assert.True(now >= last, $"{now} after {last}");
            last = now;
        }
        Assert.Equal(199, last);
        Assert.Contains("w", Row(fixture.Frame(), 5), StringComparison.Ordinal);
        fixture.Key("Left");
        Assert.Equal(last - 16, Pan(fixture));
        fixture.Key("Escape");
    }

    [Fact]
    public void The_hex_header_names_its_limit_and_the_opening_message_goes_when_the_open_ends()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-opening-message");
        File.WriteAllBytes(Path.Join(fixture.Source, "notes.bin"), new byte[16]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("notes.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX PATCH / LOCAL", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("staging limit 8 MiB", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => !frame.Contains("HEX PATCH", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("Opening a protected hex editor", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain("Opening a protected hex editor", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void File_diff_takes_n_for_the_next_hunk_and_N_for_the_previous_one()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-n");
        var lines = Enumerable.Range(0, 30).Select(i => $"line {i:D2}").ToArray();
        File.WriteAllText(Path.Join(fixture.Source, "three.txt"), string.Join('\n', lines) + "\n");
        var changed = (string[])lines.Clone();
        changed[2] = "changed 02";
        changed[15] = "changed 15";
        changed[28] = "changed 28";
        File.WriteAllText(Path.Join(fixture.Destination, "three.txt"), string.Join('\n', changed) + "\n");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Split("three.txt", StringSplitOptions.None).Length >= 3), fixture.Frame());
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HUNK 1 / 3", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("n");
        Assert.Contains("HUNK 2 / 3", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("n");
        Assert.Contains("HUNK 3 / 3", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("N", KeyMods.Shift);
        Assert.Contains("HUNK 2 / 3", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("k");
        Assert.Contains("HUNK 1 / 3", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("j");
        Assert.Contains("HUNK 2 / 3", fixture.Frame(), StringComparison.Ordinal);
        // p still shows both paths, and Esc leaves them on the same hunk.
        fixture.Type("p");
        Assert.DoesNotContain("HUNK 2 / 3", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("HUNK 2 / 3", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
    }
}
