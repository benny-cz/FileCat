using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Quit names every piece of work that keeps FileCat open, from the same list HasActiveWork reads; F12 opens Operations
/// from it; its text fits at 60×18; and F10 during a cleanup check says why it waits (M-60).
/// </summary>
public sealed class TerminalQuitTests
{
    private static LocalTerminalSession.ActiveWork With(params System.Reflection.PropertyInfo[] properties)
    {
        object boxed = new LocalTerminalSession.ActiveWork();
        foreach (var property in properties) property.SetValue(boxed, property.PropertyType == typeof(bool) ? true : 1);
        return (LocalTerminalSession.ActiveWork)boxed;
    }

    private static System.Reflection.PropertyInfo[] Sources() =>
        typeof(LocalTerminalSession.ActiveWork).GetProperties().Where(property => property.CanWrite).ToArray();

    [Fact]
    public void Every_source_of_active_work_is_named_in_its_own_words()
    {
        var sources = Sources();
        Assert.True(sources.Length >= 15, string.Join(", ", sources.Select(source => source.Name)));
        var named = new Dictionary<string, string>();
        foreach (var source in sources)
        {
            var work = With(source);
            Assert.True(work.Any, source.Name);
            string reasons = string.Join(" ", LocalTerminalSession.QuitReasons(work).Select(reason => reason.Text));
            Assert.False(reasons.Length == 0, source.Name);
            named.Add(source.Name, reasons);
        }
        Assert.Equal(named.Count, named.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.False(new LocalTerminalSession.ActiveWork().Any);
        Assert.Empty(LocalTerminalSession.QuitReasons(new LocalTerminalSession.ActiveWork()));
    }

    [Fact]
    public void Every_source_at_once_fits_the_rows_quit_has_at_60_by_18()
    {
        // Quit's reasons use rows 2 to 15 at 60×18, one row each at 59 cells: with jobs working, and with none.
        foreach (var work in new[] { With(Sources()), With(Sources().Where(source => source.PropertyType == typeof(bool)).ToArray()) })
        {
            var reasons = LocalTerminalSession.QuitReasons(work).ToList();
            Assert.True(reasons.Count <= 14, string.Join(" ", reasons.Select(reason => reason.Text)));
            Assert.All(reasons, reason => Assert.True(TerminalText.Width(reason.Text) <= 59, reason.Text));
        }
    }

    [Fact]
    public void Quit_names_a_running_job_fits_at_60_by_18_and_F12_opens_Operations()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("quit-reasons");
        File.WriteAllBytes(Path.Join(fixture.Source, "large.bin"), new byte[8 << 20]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("large.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F5");
        // The capturing page takes no key but Esc: F7 waits for the review.
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 MiB/s", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.Jobs.Any(job => job.State == JobState.Running); },
            TimeSpan.FromSeconds(10)), fixture.Frame());
        fixture.Key("F10");
        string quit = fixture.Frame(60, 18);
        string[] rows = quit.Split('\n');
        Assert.Contains("Quit FileCat", quit, StringComparison.Ordinal);
        // The reason has a row of its own, whole; the key row names F12 and still ends with Esc.
        Assert.Contains(rows, row => row.TrimEnd() == "1 job still working.");
        Assert.Contains(rows, row => row.TrimEnd().EndsWith("F12 Ops  Esc Stay", StringComparison.Ordinal));
        fixture.Key("F12");
        Assert.Contains("=^.^=  Operations", fixture.Frame(60, 18), StringComparison.Ordinal);
        // Esc closes Operations onto Quit, as it was.
        fixture.Key("Escape");
        Assert.Contains("1 job still working.", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");
        session.Jobs.First(job => job.State == JobState.Running).Cancel();
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
    }

    [Fact]
    public void F10_during_a_cleanup_check_says_why_it_waits()
    {
        LinuxX64Lanes.Require("Reviewed cleanup of an interrupted copy");
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        {
            if (OperatingSystem.IsLinux()) Assert.Skip("The private cleanup fixture requires an ordinary Linux account.");
            return;
        }
        using var fixture = new TerminalSessionFixture("quit-cleanup");
        string source = Path.Join(fixture.Source, "a.bin");
        string artifact = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(source, "A\0a"u8.ToArray());
        File.WriteAllBytes(artifact, "A"u8.ToArray());
        var session = fixture.Start();
        using (var opened = File.OpenHandle(artifact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            string? birth = UnixFiles.LinuxBirthStamp(opened);
            if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); return; }
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(opened)).Identity.ToString();
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(fixture.Destination),
            };
            using var journal = JobJournal.Create(fixture.Paths!.Journals,
                new Job(request, LocalizedText.Rendered("Incomplete direct copy"), "device", [source], [artifact]));
            journal.CopyArtifactCreated(source, artifact, artifact, identity, birth, 3);
        }
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Named artifacts 1", StringComparison.Ordinal)), fixture.Frame());
        // C starts the check; its result reaches the page only when the owner's queue is drained, so F10 lands while it runs.
        fixture.Key("C");
        fixture.Key("F10");
        string waiting = session.Render(60, 18).AsMonospaceText();
        Assert.Contains("The cleanup check is running; quit after it ends.", waiting, StringComparison.Ordinal);
        Assert.DoesNotContain("Quit FileCat", waiting, StringComparison.Ordinal);
        // The check then ends as before: its confirmation opens, and nothing was removed.
        Assert.True(fixture.WaitFor(frame => frame.Contains("Delete incomplete copy artifact?", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.True(File.Exists(artifact));
        fixture.Key("Escape");
    }
}
