using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Without an active text field the terminal's cursor rests, hidden, at the start of the focused row, where screen readers
/// and magnifiers follow it (M-65); a field keeps the visible cursor at its insertion point.
/// </summary>
public sealed class TerminalFocusCursorTests
{
    [Fact]
    public void The_cursor_rests_on_the_focused_row_of_each_list_page()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("focus-cursor");
        foreach (string name in new[] { "a.txt", "b.txt", "c.txt" })
            File.WriteAllText(Path.Join(fixture.Source, name), name);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("c.txt", StringComparison.Ordinal)), fixture.Frame());
        (int X, int Y)? Focus() { fixture.Frame(); return session.Render(80, 24).Focus; }
        string RowAt((int X, int Y)? at) => fixture.Frame().Split('\n')[at!.Value.Y][at.Value.X..];

        // Panels: the active panel's focused row, which moves with Down; Tab moves it to the other panel's column.
        fixture.Key("Home");
        var parent = Focus();
        Assert.NotNull(parent);
        Assert.StartsWith(">", RowAt(parent), StringComparison.Ordinal);
        Assert.Equal(0, parent!.Value.X);
        fixture.Key("Down");
        Assert.Equal((0, parent.Value.Y + 1), Focus());
        Assert.Contains("a.txt", RowAt(Focus()), StringComparison.Ordinal);
        fixture.Key("Tab");
        var right = Focus();
        Assert.NotNull(right);
        Assert.True(right!.Value.X > 0, right.ToString());
        Assert.StartsWith(">", RowAt(right), StringComparison.Ordinal);
        fixture.Key("Tab");

        // The Actions menu: its chosen entry.
        fixture.Key("C");
        Assert.StartsWith("> ", RowAt(Focus()), StringComparison.Ordinal);
        fixture.Key("Escape");

        // Disk usage: the focused row, which moves with Down.
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("c.txt", StringComparison.Ordinal)), fixture.Frame());
        var usage = Focus();
        Assert.StartsWith("> ", RowAt(usage), StringComparison.Ordinal);
        fixture.Key("Down");
        Assert.Equal(usage!.Value.Y + 1, Focus()!.Value.Y);
        fixture.Key("Escape");

        // Help and the viewer: the first text row, the reading position.
        fixture.Key("F1");
        Assert.Equal((0, 4), Focus());
        fixture.Key("Escape");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal((0, 4), Focus());
        fixture.Key("Escape");

        // Operations: the selected job's row.
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.txt"))), fixture.Frame());
        fixture.Key("F12");
        Assert.StartsWith("> ", RowAt(Focus()), StringComparison.Ordinal);
        fixture.Key("Escape");

        // A text field keeps the visible cursor at its insertion point.
        fixture.Key("S");
        fixture.Frame();
        Assert.NotNull(session.Render(80, 24).Cursor);
        fixture.Key("Escape");
    }
}
