using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// L-66: beyond the panels and the viewer's wheel, list pages take the wheel and clicks (a click chooses a row, a double
/// click opens it as Enter does there), and reviews and approvals stay keyboard-only.
/// </summary>
public sealed class TerminalMouseP3Tests
{
    private static string[] Rows(string frame) => frame.Split('\n');

    [Fact]
    public void Find_results_take_a_click_and_a_double_click_and_help_takes_the_wheel()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mouse-lists");
        foreach (string folder in new[] { "one", "two", "three" })
        {
            Directory.CreateDirectory(Path.Join(fixture.Source, folder));
            File.WriteAllText(Path.Join(fixture.Source, folder, "match.txt"), folder);
        }
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("three/", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("match.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done  ", StringComparison.Ordinal) &&
            frame.Contains("3 found", StringComparison.Ordinal)), fixture.Frame());
        // A click on the third result's row (results start on row 3) chooses it.
        const int third = 5;
        Assert.StartsWith("> ", Rows(fixture.Frame())[3], StringComparison.Ordinal);
        Assert.Contains("match.txt", Rows(fixture.Frame())[third], StringComparison.Ordinal);
        Assert.True(session.OnMouse(5, third, TerminalMouseAction.Focus));
        string chosen = Rows(fixture.Frame())[third];
        Assert.StartsWith("> ", chosen, StringComparison.Ordinal);
        string folder3 = chosen.Contains("one", StringComparison.Ordinal) ? "one" : chosen.Contains("two", StringComparison.Ordinal) ? "two" : "three";
        // A double click goes to it, as Enter does.
        Assert.True(session.OnMouse(5, third, TerminalMouseAction.Open));
        Assert.True(fixture.WaitFor(_ => session.PanelLocationForTests(0)?.Path == Path.Join(fixture.Source, folder3)), fixture.Frame());
        // Help scrolls three rows a wheel step.
        fixture.Key("F1");
        Assert.Contains("Key atlas 1-", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(session.OnMouse(10, 8, TerminalMouseAction.WheelDown));
        Assert.Contains("Key atlas 4-", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(session.OnMouse(10, 8, TerminalMouseAction.WheelUp));
        Assert.Contains("Key atlas 1-", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Fact]
    public void Operations_take_clicks_and_a_review_ignores_the_mouse()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mouse-operations");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("b.txt", StringComparison.Ordinal)),
            fixture.Frame());
        foreach (string name in new[] { "a.txt", "b.txt" })
        {
            fixture.Key("Home");
            for (int i = 0; i < 4 && !fixture.Frame().Contains($"\"{name}\"", StringComparison.Ordinal); i++) fixture.Key("Down");
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
            // A review takes no click or wheel: approvals stay keyboard-only.
            string before = fixture.Frame();
            Assert.False(session.OnMouse(2, 10, TerminalMouseAction.Open));
            Assert.False(session.OnMouse(2, 10, TerminalMouseAction.WheelDown));
            Assert.Equal(before, fixture.Frame());
            fixture.Key("F8");
            Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, name))), fixture.Frame());
        }
        Assert.Equal(2, fixture.Journals().Length);
        fixture.Key("F12");
        // The newest job is chosen; a click on the first job's row chooses that one, a double click shows its details.
        string[] rows = Rows(fixture.Frame());
        int first = Array.FindIndex(rows, row => row.Contains(session.Jobs[0].ShortId, StringComparison.Ordinal));
        Assert.False(rows[first].StartsWith('>'));
        Assert.True(session.OnMouse(4, first, TerminalMouseAction.Focus));
        Assert.StartsWith("> " + session.Jobs[0].ShortId, Rows(fixture.Frame())[first], StringComparison.Ordinal);
        Assert.True(session.OnMouse(4, first, TerminalMouseAction.Open));
        Assert.Equal("Panels > Operations > OperationDetail", fixture.Stack);
        Assert.Contains("a.txt", fixture.Frame(120, 30), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
    }
}
