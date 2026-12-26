namespace FileCat.Terminal.Tests;

/// <summary>
/// M-46 and L-28: below 60 x 18, down to 40 x 12, one panel browses and the viewer reads; reviews and approvals wait behind
/// the resize notice, which says "Approval paused" only where there is an approval.
/// </summary>
[Collection(PrivateHostPty.Collection)]
public sealed class TerminalCompactTests
{
    private static bool Until(Func<bool> condition) => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10));

    private static TerminalSessionFixture Browsable(string name)
    {
        var fixture = new TerminalSessionFixture(name);
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        File.WriteAllText(Path.Join(fixture.Source, "sub", "inner.txt"), "hello compact");
        File.WriteAllText(Path.Join(fixture.Source, "top.txt"), "top");
        fixture.Start();
        return fixture;
    }

    [Theory]
    [InlineData(40, 12)]
    [InlineData(50, 15)]
    [InlineData(59, 17)]
    public void A_compact_terminal_browses_opens_folders_and_views_files(int width, int height)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Browsable("compact");
        // Each frame at this size: keys act on the size last drawn.
        string Frame() => fixture.Frame(width, height);
        Assert.True(Until(() => Frame().Contains("sub/", StringComparison.Ordinal)), Frame());
        string panel = Frame();
        Assert.DoesNotContain("Resize to at least", panel, StringComparison.Ordinal);
        Assert.StartsWith("Enter Open  Bksp Up  F3 View", panel.Split('\n')[^1], StringComparison.Ordinal);
        fixture.Key("Down");
        Frame();
        fixture.Key("Enter");
        Assert.True(Until(() => Frame().Contains("inner.txt", StringComparison.Ordinal)), Frame());
        fixture.Key("End");
        Frame();
        fixture.Key("F3");
        Assert.True(Until(() => Frame().Contains("hello compact", StringComparison.Ordinal)), Frame());
        Assert.Contains("READ-ONLY VIEW", Frame(), StringComparison.Ordinal);
        // The viewer's two key rows keep whole pairs at every compact size: at 40 columns the first was cut mid-pair.
        string[] pairs = ["Up/Down PgUp/PgDn Scroll", "Up/Down PgUp/PgDn Home/End", "Up/Down PgUp/PgDn", "Home/End", "Left/Right Pan",
            "/ Find", "n/N Hits", ": Go", ": Go to", "Tab Hex", "C Tabs", "I Facts", "I Static facts", "F8 Encoding", "R Reload",
            "Shift+H Help", "Ctrl+G Actions", "Esc Back"];
        foreach (string row in Frame().Split('\n')[^2..])
        {
            Assert.True(TerminalText.Width(row.TrimEnd()) <= width, row);
            Assert.All(row.TrimEnd().Split("  "), pair => Assert.Contains(pair, pairs));
        }
        fixture.Key("Escape");
        Assert.True(Until(() => Frame().Contains("inner.txt", StringComparison.Ordinal)), Frame());
        fixture.Key("Back");
        Assert.True(Until(() => Frame().Contains("top.txt", StringComparison.Ordinal)), Frame());
    }

    [Fact]
    public void A_compact_terminal_refuses_keys_that_open_reviews_and_says_which_keys_act()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Browsable("compact-refuse");
        string Frame() => fixture.Frame(50, 15);
        Assert.True(Until(() => Frame().Contains("top.txt", StringComparison.Ordinal)), Frame());
        fixture.Key("End");
        Frame();
        foreach (string key in new[] { "F5", "F8", "F7", "D", "H" })
        {
            fixture.Key(key);
            string frame = Frame();
            Assert.Contains("That key needs at least 60 x 18", frame, StringComparison.Ordinal);
            Assert.Equal("Panels", fixture.Stack);
        }
        // Grown back, the panels are as they were: no review opened meanwhile.
        Assert.DoesNotContain("F8 Start", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void In_a_compact_terminal_question_mark_opens_help_and_the_refusal_names_the_hosts_keys()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Browsable("compact-help");
        var session = fixture.Session!;
        // GNOME Terminal keeps F1 for its own help: ? is Help's key there (H-14).
        session.Host = TerminalHost.Detect(name => name == "GNOME_TERMINAL_SCREEN" ? "1" : null, kittyKeyboard: false, macOS: false);
        string Frame() => fixture.Frame(50, 15);
        Assert.True(Until(() => Frame().Contains("top.txt", StringComparison.Ordinal)), Frame());
        fixture.Key("F5");
        Assert.EndsWith("Tab and F3 act, and ? opens Help.", session.StatusForTests, StringComparison.Ordinal);
        Frame();
        HostKeys.Send(session, "?");
        Assert.Equal("Panels > Help", fixture.Stack);
        Assert.Contains("KEY ATLAS", Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_review_waits_with_approval_paused_and_a_page_without_one_says_enlarge()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Browsable("compact-notice");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        // Properties has no approval (L-28).
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES", StringComparison.OrdinalIgnoreCase)), fixture.Frame());
        Assert.Contains("Resize to at least 60 x 18.", fixture.Frame(50, 15), StringComparison.Ordinal);
        fixture.Key("R");
        string waiting = fixture.Frame(50, 15);
        Assert.Contains("Enlarge the terminal to continue.", waiting, StringComparison.Ordinal);
        Assert.DoesNotContain("Approval paused", waiting, StringComparison.Ordinal);
        fixture.Key("Escape");
        // A copy review keeps its pause (the approval is the review's).
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Resize to at least 60 x 18.", fixture.Frame(50, 15), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("Approval paused", fixture.Frame(50, 15), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Theory]
    [InlineData(39, 12)]
    [InlineData(40, 11)]
    public void Below_40_by_12_the_panels_wait_behind_the_resize_notice(int width, int height)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Browsable("compact-tiny");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        string tiny = fixture.Frame(width, height);
        Assert.Contains("Resize to at least 40 x 12 to browse, 60 x 18 for the rest.",
            tiny.Replace("\n", " ", StringComparison.Ordinal), StringComparison.Ordinal);
        fixture.Key("Down");
        Assert.Contains("Enlarge the terminal to continue.", fixture.Frame(width, height).Replace("\n", " ", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(40, 12)]
    [InlineData(50, 15)]
    [InlineData(59, 17)]
    public void The_real_host_browses_and_views_in_a_compact_terminal(int columns, int rows)
    {
        if (!PrivateHostPty.Available)
        {
            Assert.Skip("The PTY tests use util-linux script.");
            return;
        }
        using var pty = new PrivateHostPty(columns, rows, source =>
        {
            Directory.CreateDirectory(Path.Join(source, "sub"));
            File.WriteAllText(Path.Join(source, "sub", "inner.txt"), "hello compact");
        });
        Assert.True(pty.WaitFor(output => output.Contains("sub/", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        Assert.DoesNotContain("Resize to at least", pty.Output, StringComparison.Ordinal);
        pty.Keys(PrivateHostPty.Down, PrivateHostPty.Enter);
        Assert.True(pty.WaitFor(output => output.Contains("inner.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(15)), pty.Printable);
        pty.Keys(PrivateHostPty.End, PrivateHostPty.F3);
        Assert.True(pty.WaitFor(output => output.Contains("hello compact", StringComparison.Ordinal), TimeSpan.FromSeconds(15)),
            pty.Printable);
    }
}
