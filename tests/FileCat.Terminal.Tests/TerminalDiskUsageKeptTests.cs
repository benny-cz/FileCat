namespace FileCat.Terminal.Tests;

/// <summary>
/// I-05: finished analyses are kept, as the desktop keeps tabs. D returns to the latest one that covers the folder, [ and ]
/// step through them, and a kept analysis measures again from its final snapshot.
/// </summary>
public sealed class TerminalDiskUsageKeptTests
{
    private static string Heading(string frame) => frame.Split('\n')[0];

    private static void WaitDone(TerminalSessionFixture fixture) =>
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("Share", StringComparison.Ordinal)), fixture.Frame());

    [Fact]
    public void D_returns_to_the_kept_analysis_and_brackets_step_through_them()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("du-kept");
        Directory.CreateDirectory(Path.Join(fixture.Source, "alpha"));
        Directory.CreateDirectory(Path.Join(fixture.Source, "beta"));
        File.WriteAllBytes(Path.Join(fixture.Source, "alpha", "a.bin"), new byte[5000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "beta", "b.bin"), new byte[9000]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("alpha/", StringComparison.Ordinal)), fixture.Frame());
        // Into alpha, analyze it, back to the panels.
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        WaitDone(fixture);
        Assert.Contains("/alpha", Heading(fixture.Frame(200, 24)), StringComparison.Ordinal);
        fixture.Key("Escape");
        // Then beta: alpha's analysis is kept, not discarded.
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("beta/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        WaitDone(fixture);
        Assert.Contains("/beta", Heading(fixture.Frame(200, 24)), StringComparison.Ordinal);
        Assert.Contains("[ ] 2 analyses", fixture.Frame(200, 24), StringComparison.Ordinal);
        // ] shows alpha's, [ goes back to beta's.
        fixture.Session!.OnKey(new FileCat.Core.Commands.KeyChord("]", FileCat.Core.Commands.KeyMods.None), "]");
        Assert.Contains("/alpha", Heading(fixture.Frame(200, 24)), StringComparison.Ordinal);
        Assert.Contains("Done:", fixture.Frame(200, 24), StringComparison.Ordinal);
        session.OnKey(new FileCat.Core.Commands.KeyChord("[", FileCat.Core.Commands.KeyMods.None), "[");
        Assert.Contains("/beta", Heading(fixture.Frame(200, 24)), StringComparison.Ordinal);
        // Back on the panels in alpha, D returns to alpha's kept analysis without reading it again.
        fixture.Key("Escape");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("alpha/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        string kept = fixture.Frame(200, 24);
        Assert.Contains("/alpha", Heading(kept), StringComparison.Ordinal);
        Assert.Contains("Done:", kept, StringComparison.Ordinal);
        Assert.Equal("The analysis kept from before; R reads it again.", session.StatusForTests);
    }

    [Fact]
    public void A_kept_analysis_measures_again_from_its_snapshot_and_asks_for_a_read_to_export()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("du-kept-measure");
        Directory.CreateDirectory(Path.Join(fixture.Source, "alpha"));
        Directory.CreateDirectory(Path.Join(fixture.Source, "beta"));
        File.WriteAllBytes(Path.Join(fixture.Source, "alpha", "a.bin"), new byte[5000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "beta", "b.bin"), new byte[9000]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("alpha/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        WaitDone(fixture);
        fixture.Key("Escape");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("beta/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        WaitDone(fixture);
        session.OnKey(new FileCat.Core.Commands.KeyChord("]", FileCat.Core.Commands.KeyMods.None), "]");
        Assert.Contains("/alpha", Heading(fixture.Frame(200, 24)), StringComparison.Ordinal);
        // Measured again from the kept snapshot: a file count of 1 for a.bin.
        foreach (string unused in new[] { "file size", "unique file size", "files" }) fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("measure: files", StringComparison.Ordinal) &&
            frame.Contains("Files", StringComparison.Ordinal) && !frame.Contains("Not analyzed", StringComparison.Ordinal)), fixture.Frame());
        // The scan it released is what an export needs: the footer offers no E, and E says why.
        Assert.DoesNotContain("E Export", fixture.Frame(200, 24), StringComparison.Ordinal);
        fixture.Key("E");
        Assert.Equal("This kept analysis no longer holds its scan; R reads it again to export it.", session.StatusForTests);
    }

    [Fact]
    public void X_says_that_D_returns_to_a_kept_analysis_covering_the_folder()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("du-kept-discard");
        Directory.CreateDirectory(Path.Join(fixture.Source, "beta"));
        File.WriteAllBytes(Path.Join(fixture.Source, "beta", "b.bin"), new byte[9000]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("beta/", StringComparison.Ordinal)), fixture.Frame());
        // The whole folder, then beta on its own (R in beta): the whole one is kept, and it covers the panel's folder.
        fixture.Key("D");
        WaitDone(fixture);
        fixture.Key("Home");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 24) is var frame && Heading(frame).Contains("/beta", StringComparison.Ordinal) &&
            frame.Contains("Done:", StringComparison.Ordinal), TimeSpan.FromSeconds(10)), fixture.Frame(200, 24));
        fixture.Key("X");
        fixture.Key("Y");
        Assert.Equal("Panels", fixture.Stack);
        Assert.Equal("The analysis was discarded; D returns to the kept analysis of " + TerminalText.PathEvidence(fixture.Source) + ".",
            session.StatusForTests);
        fixture.Key("D");
        Assert.Equal("The analysis kept from before; R reads it again.", session.StatusForTests);
        Assert.DoesNotContain("/beta", Heading(fixture.Frame(200, 24)), StringComparison.Ordinal);
    }

    /// <summary>The platform's analysis source, except that reading <paramref name="held"/> waits for <paramref name="gate"/>.</summary>
    private sealed class HeldBackend(FileCat.Core.Analysis.IAnalysisBackend inner, string held, ManualResetEventSlim gate)
        : FileCat.Core.Analysis.IAnalysisBackend
    {
        public FileCat.Core.Analysis.RootBinding Root => inner.Root;
        public FileCat.Core.Analysis.AnalysisEntry RootEntry => inner.RootEntry;
        public string Basis => inner.Basis;
        public string IoDeviceKey => inner.IoDeviceKey;
        public IEnumerable<FileCat.Core.Analysis.AnalysisEntry> Children(FileCat.Core.Analysis.AnalysisEntry directory,
            CancellationToken cancellation)
        {
            if (directory.Name == held) gate.Wait(cancellation);
            return inner.Children(directory, cancellation);
        }
        public void ValidateReadScope(FileCat.Core.Analysis.AnalysisEntry directory) => inner.ValidateReadScope(directory);
        public FileCat.Core.Analysis.AnalysisRootContainment ContainsRoot(FileCat.Core.Analysis.IAnalysisBackend other) =>
            inner.ContainsRoot(other is HeldBackend wrapped ? wrapped.Inner : other);
        private FileCat.Core.Analysis.IAnalysisBackend Inner => inner;
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void The_issues_pages_offer_E_only_once_the_scan_is_finished_and_say_why_E_waits()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("du-issues-running");
        Directory.CreateDirectory(Path.Join(fixture.Source, "fast", "held"));
        File.WriteAllBytes(Path.Join(fixture.Source, "fast", "f.bin"), new byte[4000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "fast", "held", "h.bin"), new byte[9000]);
        using var gate = new ManualResetEventSlim();
        var session = fixture.Start();
        session.AnalysisBackendForTests = path => new HeldBackend(new FileCat.Core.Analysis.UnixAnalysisBackend(path), "held", gate);
        Assert.True(fixture.WaitFor(frame => frame.Contains("fast/", StringComparison.Ordinal)), fixture.Frame());
        try
        {
            fixture.Key("D");
            Assert.True(fixture.WaitFor(frame => frame.Contains("fast/", StringComparison.Ordinal) &&
                frame.Contains("DISK USAGE", StringComparison.Ordinal)), fixture.Frame());
            // The issues list while the scan runs: no E, and E pressed there says why (review round 2, #5).
            fixture.Key("I");
            string issues = fixture.Frame(200, 24);
            Assert.Contains("not read or not entered", issues, StringComparison.Ordinal);
            Assert.DoesNotContain("E Export", issues, StringComparison.Ordinal);
            fixture.Key("E");
            Assert.Contains("Wait for the captured table before exporting", fixture.Frame(200, 24), StringComparison.Ordinal);
        }
        finally { gate.Set(); }
        // Done, the issues list offers E.
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 24) is var frame && frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("E Export", StringComparison.Ordinal), TimeSpan.FromSeconds(10)), fixture.Frame(200, 24));
    }

    [Fact]
    public void R_below_the_top_waits_while_the_finished_scan_is_summarized()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("du-reread-summarizing");
        Directory.CreateDirectory(Path.Join(fixture.Source, "fast", "held"));
        File.WriteAllBytes(Path.Join(fixture.Source, "fast", "f.bin"), new byte[4000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "fast", "held", "h.bin"), new byte[9000]);
        using var scan = new ManualResetEventSlim();
        using var summary = new ManualResetEventSlim();
        var session = fixture.Start();
        session.AnalysisBackendForTests = path => new HeldBackend(new FileCat.Core.Analysis.UnixAnalysisBackend(path), "held", scan);
        Assert.True(fixture.WaitFor(frame => frame.Contains("fast/", StringComparison.Ordinal)), fixture.Frame());
        try
        {
            // A table from the running scan, then the scan ends and its last summary waits: the heading says Summarizing.
            fixture.Key("D");
            Assert.True(fixture.WaitFor(frame => frame.Contains("fast/", StringComparison.Ordinal) &&
                frame.Contains("DISK USAGE", StringComparison.Ordinal)), fixture.Frame());
            session.HoldFinalUsageBuildForTests = () => summary.Wait(TimeSpan.FromSeconds(30));
            scan.Set();
            Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 24).Contains("Summarizing", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)), fixture.Frame(200, 24));
            fixture.Key("Home");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("f.bin", StringComparison.Ordinal)), fixture.Frame());
            // R in fast/ would throw the finished analysis away before it can be kept: it waits (review round 2, #6).
            fixture.Key("R");
            Assert.Equal("Wait for this scan to finish, or C stops it, before reading a folder below on its own.", session.StatusForTests);
        }
        finally { scan.Set(); summary.Set(); }
        WaitDone(fixture);
        fixture.Key("R");
        Assert.Equal("Reading " + TerminalText.PathEvidence(Path.Join(fixture.Source, "fast")) +
            " on its own; [ returns to the whole analysis.", session.StatusForTests);
    }

    [Fact]
    public void R_below_the_top_waits_for_the_scan_and_then_names_the_key_back_to_the_whole_analysis()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("du-reread-running");
        // The scan reads one folder at a time, depth first: fast/held is read right after fast/, and waits there.
        Directory.CreateDirectory(Path.Join(fixture.Source, "fast", "held"));
        Directory.CreateDirectory(Path.Join(fixture.Source, "zeta"));
        File.WriteAllBytes(Path.Join(fixture.Source, "fast", "f.bin"), new byte[4000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "fast", "held", "h.bin"), new byte[9000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "zeta", "z.bin"), new byte[2000]);
        using var gate = new ManualResetEventSlim();
        var session = fixture.Start();
        session.AnalysisBackendForTests = path => new HeldBackend(new FileCat.Core.Analysis.UnixAnalysisBackend(path), "held", gate);
        Assert.True(fixture.WaitFor(frame => frame.Contains("zeta/", StringComparison.Ordinal)), fixture.Frame());
        try
        {
            // An analysis of zeta first, so the whole one is not the only one kept.
            fixture.Key("End");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("z.bin", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("D");
            WaitDone(fixture);
            fixture.Key("Escape");
            fixture.Key("Back");
            Assert.True(fixture.WaitFor(frame => frame.Contains("fast/", StringComparison.Ordinal)), fixture.Frame());
            // The whole folder: its scan reads fast/ and waits in fast/held.
            fixture.Key("D");
            Assert.True(fixture.WaitFor(frame => frame.Contains("fast/", StringComparison.Ordinal) &&
                frame.Contains("DISK USAGE", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("N");
            fixture.Key("Home");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("f.bin", StringComparison.Ordinal)), fixture.Frame());
            Assert.DoesNotContain("Done:", fixture.Frame(200, 24), StringComparison.Ordinal);
            // R in fast/ would throw the unfinished scan away: it waits for it instead.
            fixture.Key("R");
            Assert.Equal("Wait for this scan to finish, or C stops it, before reading a folder below on its own.", session.StatusForTests);
            Assert.DoesNotContain("/fast", Heading(fixture.Frame(200, 24)), StringComparison.Ordinal);
        }
        finally { gate.Set(); }
        WaitDone(fixture);
        fixture.Key("R");
        Assert.Equal("Reading " + TerminalText.PathEvidence(Path.Join(fixture.Source, "fast")) +
            " on its own; [ returns to the whole analysis.", session.StatusForTests);
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 24) is var frame && Heading(frame).Contains("/fast", StringComparison.Ordinal) &&
            frame.Contains("Done:", StringComparison.Ordinal), TimeSpan.FromSeconds(10)), fixture.Frame(200, 24));
        // [ is the key back: the whole analysis is the latest kept, zeta's the oldest.
        session.OnKey(new FileCat.Core.Commands.KeyChord("[", FileCat.Core.Commands.KeyMods.None), "[");
        string whole = Heading(fixture.Frame(200, 24));
        Assert.Contains("/src", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("/fast", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("/zeta", whole, StringComparison.Ordinal);
    }
}
