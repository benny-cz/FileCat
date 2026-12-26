using System.Text;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Exit while background work's result waits: the owner loop stops first and drops the result, which disposes the work's
/// token source; the session's teardown then cancels that work, and Cancel on a disposed source threw, which stopped the
/// teardown halfway (found by the H-08 viewer test).
/// </summary>
public sealed class TerminalTeardownTests
{
    private static object? Field(object owner, string name) =>
        owner.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(owner);

    [Fact]
    public void Disposing_the_session_stops_the_S_prompts_jump()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("teardown-jump");
        File.WriteAllText(Path.Join(fixture.Source, "notes.md"), "n");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.md", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("S");
        fixture.Type("not");
        // The jump's search waits for the owner loop, which runs only between frames.
        var jump = Assert.IsType<CancellationTokenSource>(Field(session, "_panelJumpStop"));
        session.Dispose();
        Assert.True(jump.IsCancellationRequested);
    }

    [Fact]
    public void A_stopped_folder_count_releases_its_token_source_once_its_folders_are_done()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("teardown-sizing");
        Directory.CreateDirectory(Path.Join(fixture.Source, "folder"));
        File.WriteAllText(Path.Join(fixture.Source, "folder", "inside.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("folder/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Space", FileCat.Core.Commands.KeyMods.Ctrl);
        // Its folders report on the owner loop, which runs only between frames: Esc stops it first.
        object sizing = Assert.IsAssignableFrom<object>(Field(session, "_sizing"));
        var stop = Assert.IsType<CancellationTokenSource>(Field(sizing, "Stop"));
        fixture.Key("Escape");
        Assert.Null(Field(session, "_sizing"));
        Assert.True(fixture.WaitIdle(() =>
        {
            try { _ = stop.Token; return false; }
            catch (ObjectDisposedException) { return true; }
        }), fixture.Frame());
    }

    [Fact]
    public void Quitting_while_a_viewer_search_result_waits_tears_down_without_throwing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var fixture = new TerminalSessionFixture("teardown-dropped-search");
        try
        {
            var lines = new StringBuilder();
            for (int i = 1; i <= 300; i++) lines.Append($"line {i:000}: ").Append(i == 250 ? "mark" : "text").Append('\n');
            File.WriteAllText(Path.Join(fixture.Source, "notes.txt"), lines.ToString());
            fixture.Start();
            Assert.True(fixture.WaitListed("notes.txt"), fixture.Frame());
            fixture.Key("End");
            fixture.Key("F3");
            Assert.True(fixture.WaitFor(frame => frame.Contains("line 001:", StringComparison.Ordinal)), fixture.Frame());
            fixture.Type("/");
            fixture.Type("mark");
            fixture.Frame();
            // The search runs off the loop and posts its result, which nothing drains before the exit.
            fixture.Key("Enter");
            Assert.True(fixture.WaitPending(), "The search posted no result.");
        }
        finally
        {
            // As at exit: the owner loop stops (dropping the result), then the session is disposed.
            fixture.Dispose();
        }
    }
}
