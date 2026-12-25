namespace FileCat.Terminal.Tests;

/// <summary>
/// The Interrupted page's scan states (H-11): "No interrupted jobs found." only once the scan finished; while it runs the
/// page says it is scanning and C explains the wait, and a refused scan says why, never "none found".
/// </summary>
public sealed class TerminalInterruptedScanTests
{
    [Fact]
    public void A_slow_scan_says_it_is_scanning_and_c_explains_the_wait()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("interrupted-slow");
        using var gate = new ManualResetEventSlim();
        var session = fixture.Start();
        session.BeforeInterruptedScanForTests = () => gate.Wait(TimeSpan.FromSeconds(30));
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        try
        {
            fixture.Key("F12");
            fixture.Key("I");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Scanning the journals", StringComparison.Ordinal)), fixture.Frame());
            Assert.DoesNotContain("No interrupted jobs found", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("C");
            string waiting = fixture.Frame();
            Assert.Contains("Wait for the scan to finish", waiting, StringComparison.Ordinal);
            Assert.DoesNotContain("Nothing to clean up", waiting, StringComparison.Ordinal);
        }
        finally { gate.Set(); }
        Assert.True(fixture.WaitFor(frame => frame.Contains("No interrupted jobs found.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("C");
        Assert.Contains("Nothing to clean up: no interrupted job is left.", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_scan_says_why_and_never_that_nothing_was_found()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("interrupted-refused");
        var session = fixture.Start();
        session.BeforeInterruptedScanForTests = () => throw new UnauthorizedAccessException("Access to the journal folder is denied.");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Scan failed: Access was denied. System message: “Access to the journal folder", StringComparison.Ordinal)),
            fixture.Frame());
        foreach (var (width, height) in new[] { (60, 18), (80, 24) })
            Assert.DoesNotContain("No interrupted jobs found", fixture.Frame(width, height), StringComparison.Ordinal);
        fixture.Key("C");
        Assert.Contains("the scan failed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    /// <summary>
    /// RC rehearsal, 18 December 2026: a copy canceled in the desktop's review was announced on the next terminal start as
    /// "stopped when an earlier session ended". The journal cannot tell a Cancel from a session's end, so the notice
    /// says both.
    /// </summary>
    [Fact]
    public void The_first_screen_does_not_blame_an_earlier_session_for_a_cancel()
    {
        Assert.Equal("1 job was canceled in the last hour, by Cancel or as a session ended. F12 then I shows them.",
            LocalTerminalSession.EndedWorkNotice(0, 1));
        Assert.Equal("2 interrupted jobs found. 3 jobs were canceled in the last hour, by Cancel or as a session ended. F12 then I shows them.",
            LocalTerminalSession.EndedWorkNotice(2, 3));
        Assert.Equal("1 interrupted job found. F12 then I shows them.", LocalTerminalSession.EndedWorkNotice(1, 0));
    }
}
