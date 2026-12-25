using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Operations keeps its selection by job identity (M-68): a finished job trimmed from the list while it is read moves the
/// rows, and C or P must still act on the job that was selected, never on the one that took its row.
/// </summary>
public sealed class TerminalOperationsSelectionTests
{
    [Fact]
    public void C_cancels_the_selected_job_after_an_older_one_is_trimmed_from_the_list()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("operations-selection");
        File.WriteAllBytes(Path.Join(fixture.Source, "large.bin"), new byte[8 << 20]);
        JobManager? manager = null;
        fixture.Start((files, providers) => manager = JobManager.WithUnixPermissions(files, providers, fixture.Paths!.Journals,
            fixture.Paths.MutationOwner));
        Assert.True(fixture.WaitFor(frame => frame.Contains("large.bin", StringComparison.Ordinal)), fixture.Frame());

        // An older job that finishes, then a slow copy (1 MiB/s) that keeps running.
        var older = manager!.Submit(new JobRequest
        {
            Kind = JobKind.CreateDirectory, Sources = [], Destination = Location.FileSystem(fixture.Destination), NewName = "older",
        });
        Assert.True(fixture.WaitIdle(() => older.State.IsFinished()), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F5");
        // The capturing page takes no key but Esc: F7 waits for the review.
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 MiB/s", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return manager.Jobs.Count == 2 && manager.Jobs[1].State == JobState.Running; },
            TimeSpan.FromSeconds(10)), fixture.Frame());
        var copy = manager.Jobs[1];

        // Operations selects the newest job, the copy, on the second row.
        fixture.Key("F12");
        string list = fixture.Frame(120, 24);
        Assert.Contains("> " + copy.ShortId, list, StringComparison.Ordinal);

        // Another job is submitted while the list is read; the older finished one makes room, so the rows move up.
        manager.KeepFinished = 0;
        var newer = manager.Submit(new JobRequest
        {
            Kind = JobKind.CreateDirectory, Sources = [], Destination = Location.FileSystem(fixture.Destination), NewName = "newer",
        });
        Assert.DoesNotContain(older, manager.Jobs);
        Assert.Same(copy, manager.Jobs[0]);

        // C, pressed before any frame shows the moved rows, cancels the copy it had selected, and nothing else; the highlight
        // stays on the copy.
        fixture.Key("C");
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return copy.State is JobState.Stopping or JobState.Canceled; },
            TimeSpan.FromSeconds(10)), copy.State.ToString());
        Assert.Contains("> " + copy.ShortId, fixture.Frame(120, 24), StringComparison.Ordinal);
        Assert.True(fixture.WaitIdle(() => newer.State.IsFinished()), fixture.Frame());
        Assert.NotEqual(JobState.Canceled, newer.State);
    }
}
