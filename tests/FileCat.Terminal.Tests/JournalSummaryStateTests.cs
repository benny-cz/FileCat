using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The first screen counts the jobs that a Cancel or the end of a session stopped. A journal of this program names the state
/// beside the summary, one of FileCat 1.2.0 has the English word alone, and both count alike.
/// </summary>
public sealed class JournalSummaryStateTests
{
    [Fact]
    public void Canceled_work_is_counted_with_and_without_the_state_token()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The private terminal fixture requires Linux.");
            return;
        }
        using var fixture = new TerminalSessionFixture("ended-work");
        // An earlier session of the same profile left these journals.
        using (var earlier = PrototypePaths.Open(fixture.Root))
        {
            using (Loc.UseForTest("qps-ploc"))
                Write(earlier, "Copy one", journal => journal.Finish(JobState.Canceled, JobState.Stopping.Describe(), JobState.Stopping));
            Write(earlier, "Copy two", journal => journal.Finish(JobState.Canceled, "Stopping"));
            // Work that ended in another way is not counted.
            Write(earlier, "Copy three", journal => journal.Finish(JobState.Completed, JobState.Stopping.Describe(), JobState.Stopping));
            Write(earlier, "Copy four", journal => journal.Finish(JobState.Canceled, LocalizedText.Rendered("2 done")));
        }

        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("2 jobs were canceled in the last hour", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copy four", StringComparison.Ordinal)), fixture.Frame());
        string[] ended = [.. fixture.Frame(140, 40).Split('\n').Where(line => line.Contains("  Canceled  ", StringComparison.Ordinal))];
        Assert.Equal(3, ended.Length);
        // "Stopping" says nothing about work that has ended; a summary of what was done stays.
        Assert.DoesNotContain(ended, line => line.Contains("Stopping", StringComparison.Ordinal));
        Assert.Contains(ended, line => line.Contains("Copy four - 2 done", StringComparison.Ordinal));

        void Write(PrototypePaths paths, string title, Action<JobJournal> finish)
        {
            var request = new JobRequest { Kind = JobKind.Copy, Destination = Location.FileSystem(fixture.Destination),
                Sources = [ItemRef.ForFileSystemPath(Path.Combine(fixture.Source, title), EntryKind.File)] };
            using var journal = JobJournal.Create(paths.Journals, new Job(request, LocalizedText.Rendered(title), "test", [], []));
            finish(journal);
        }
    }
}
