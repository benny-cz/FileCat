using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Past 4 GiB an offset takes a ninth hex digit (M-52): the viewer's search hit and the hex editor's cursor and staged mark
/// sit on the bytes they name, on a sparse 6 GiB file near its end.
/// </summary>
public sealed class TerminalHexWideOffsetTests
{
    private const long Size = 6L << 30, Marked = Size - 32;

    private static string MakeSparse(TerminalSessionFixture fixture)
    {
        string path = Path.Join(fixture.Source, "notes.bin");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        file.SetLength(Size);
        file.Position = Marked;
        file.Write([0xAB, 0xCD]);
        return path;
    }

    [Fact]
    public void A_search_hit_past_4_GiB_is_drawn_on_its_bytes_in_the_viewer()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-wide-viewer");
        MakeSparse(fixture);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("[HEX]", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type(":");
        fixture.Type("0x17FFFFFE0");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("17FFFFFE0 │", StringComparison.Ordinal)), fixture.Frame(100, 24));
        fixture.Type("/");
        fixture.Type("AB CD");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Found at 0x17FFFFFE0", StringComparison.Ordinal)), fixture.Frame(100, 24));
        // The hit's page may still be loading after the message: wait for its bytes.
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(100, 24); return session.Render(100, 24).Runs.Any(run => run.Emphasis &&
            run.Text.Contains("AB", StringComparison.Ordinal)); }, TimeSpan.FromSeconds(10)), fixture.Frame(100, 24));
        // Nine digits, then " │ ": the hit's two bytes start at cell 12.
        var hit = Assert.Single(session.Render(100, 24).Runs, run => run.Emphasis && run.Text.Contains("AB", StringComparison.Ordinal));
        Assert.Equal(12, hit.X);
        Assert.Equal("AB CD", hit.Text);
    }

    [Fact]
    public void The_hex_editor_cursor_and_a_staged_byte_past_4_GiB_sit_on_their_byte()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-wide-editor");
        string path = MakeSparse(fixture);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX PATCH / LOCAL", StringComparison.Ordinal)), fixture.Frame());
        fixture.Frame(100, 24);
        // The second byte of a 16-byte row: AB CD are at 0x17FFFFFE0.
        fixture.Key("G");
        fixture.Type("17FFFFFE1");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Frame(100, 24).Contains("At 0x17FFFFFE1.", StringComparison.Ordinal)), fixture.Frame(100, 24));
        // The byte page may still be loading after the message: wait for the cursor's byte.
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(100, 24); return session.Render(100, 24).Runs.Any(run => run.Emphasis &&
            run.Text == "CD"); }, TimeSpan.FromSeconds(10)), fixture.Frame(100, 24));
        var cursor = Assert.Single(session.Render(100, 24).Runs, run => run.Emphasis && run.Text == "CD");
        Assert.Equal(12 + 3, cursor.X);
        fixture.Key("E");
        fixture.Type("12");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Frame(100, 24).Contains("CD → 12", StringComparison.Ordinal)), fixture.Frame(100, 24));
        fixture.Key("Enter");
        Assert.Contains("1 changed", fixture.Frame(100, 24), StringComparison.Ordinal);
        // The byte page is read again after staging: under load the staged byte draws a frame later.
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(100, 24); return session.Render(100, 24).Runs.Any(run => run.Text == "12" &&
            run.X == 15); }, TimeSpan.FromSeconds(10)), fixture.Frame(100, 24));
        var runs = session.Render(100, 24).Runs;
        // Staging moves the cursor on; the staged byte keeps its cell and its mark.
        Assert.Contains(runs, run => run.Text == "12" && run.X == 15);
        Assert.Contains(runs, run => run.Text == "*" && run.X == 17);
        // Nothing is written until a reviewed save.
        Assert.Equal(Size, new FileInfo(path).Length);
        fixture.Key("Escape");
        fixture.Key("D");
    }
}
