using System.Text.Json.Nodes;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// The end of an operation in its journal. When there is nothing else to say, its summary is the name of a state; a token
/// beside it says which, so that no reader has to know the name in some language.
/// </summary>
public sealed class JournalSummaryStateTests : IDisposable
{
    private const string Pseudo = "qps-ploc", Mirrored = "qps-plocm";
    private static readonly string s_records = Path.Combine(AppContext.BaseDirectory, "Baseline", "records");

    private readonly TempDir _root = new();

    static JournalSummaryStateTests() => Loc.AddCatalogsForTest(CoreCatalog.Table);

    public void Dispose() => _root.Dispose();

    /// <summary>The journal of a copy that ended, written while FileCat spoke <paramref name="language"/>.</summary>
    private IReadOnlyList<JournalRecord> Ended(string language, JobState final, Action<Job> work, RegionalFormat? regional = null)
    {
        using var scope = Loc.UseForTest(language, regional: regional);
        var request = new JobRequest { Kind = JobKind.Copy, Destination = Location.FileSystem(_root.Dir("destination")),
            Sources = [ItemRef.ForFileSystemPath(_root.File("source/a.txt"), EntryKind.File)] };
        var job = new Job(request, LocalizedText.Rendered("Copy a file"), "test", [], []);
        string path;
        using (var journal = JobJournal.Create(_root.Dir("journals"), job))
        {
            path = journal.Path;
            work(job);
            var summary = job.Summarize(out var named);
            journal.Finish(final, summary, named);
        }
        return JobJournal.ReadAll(path);
    }

    [Fact]
    public void Canceled_while_stopping_writes_the_state_token()
    {
        var records = Ended(Pseudo, JobState.Canceled, job =>
        {
            job.SetState(JobState.Running);
            job.Cancel();
            Assert.Equal(JobState.Stopping, job.State);
        });

        var end = records[^1];
        Assert.Equal("end", end.Type);
        Assert.Equal("Canceled", end.Get("state"));
        Assert.Equal("Stopping", end.Get("summary"));
        Assert.Equal("Stopping", end.Get("summaryState"));
        var read = Assert.IsType<JournalEnd>(JournalEnd.Of(records));
        Assert.Equal(JobState.Canceled, read.State);
        Assert.Equal(JobState.Stopping, read.SummaryState);
        using (Loc.UseForTest("en")) Assert.Equal("Stopping", read.Summary.ToString());
        using (Loc.UseForTest(Mirrored)) Assert.Equal(JobState.Stopping.Describe().ToString(), read.Summary.ToString());
    }

    /// <summary>FileCat 1.2.0 and earlier wrote the English name of the state alone.</summary>
    [Fact]
    public void Old_journal_is_recognized_by_its_English_summary()
    {
        var stopped = Assert.IsType<JournalEnd>(JournalEnd.Of(JobJournal.ReadAll(Path.Combine(s_records, "canceled-while-stopping.fcj"))));
        Assert.Equal(JobState.Canceled, stopped.State);
        Assert.Equal(JobState.Stopping, stopped.SummaryState);

        var counted = Assert.IsType<JournalEnd>(JournalEnd.Of(JobJournal.ReadAll(Path.Combine(s_records, "completed-with-counts.fcj"))));
        Assert.Equal(JobState.Completed, counted.State);
        Assert.Null(counted.SummaryState);
        using var scope = Loc.UseForTest(Pseudo);
        Assert.Equal("1,234 done, 1 skipped", counted.Summary.ToString());
    }

    /// <summary>The recorded English does not depend on the region either: a journal reads the same wherever it is opened.</summary>
    [Fact]
    public void Counts_are_stored_with_invariant_digits()
    {
        var records = Ended(Pseudo, JobState.Completed, job =>
        {
            for (int i = 0; i < 1234; i++) job.ItemDone();
            job.ItemSkipped();
        }, RegionalFormat.ForTest("de-DE"));

        var end = records[^1];
        Assert.Equal("1,234 done, 1 skipped", end.Get("summary"));
        Assert.Null(end.Get("summaryState"));
        Assert.Equal("1,234 done, 1 skipped", (string?)JsonNode.Parse(end.Get("summaryText")!)!["en"]);
        var read = Assert.IsType<JournalEnd>(JournalEnd.Of(records));
        using (Loc.UseForTest("en", regional: RegionalFormat.ForTest("de-DE"))) Assert.Equal("1.234 done, 1 skipped", read.Summary.ToString());
    }

    /// <summary>A journal whose program was killed has no end, and a state that this FileCat does not know keeps its word.</summary>
    [Theory]
    [InlineData("Postponed")]
    [InlineData("77")] // Enum.TryParse takes a number for a value.
    public void End_without_a_known_state_keeps_what_was_written(string state)
    {
        Assert.Null(JournalEnd.Of(JobJournal.ReadAll(Path.Combine(s_records, "interrupted-copy.fcj"))));

        string journal = _root.File("later.fcj", JournalLines.Of(new JsonObject { ["t"] = "end", ["state"] = state, ["summary"] = "2 done" }));
        var end = Assert.IsType<JournalEnd>(JournalEnd.Of(JobJournal.ReadAll(journal)));
        Assert.Null(end.State);
        Assert.Equal(state, end.StoredState);
        Assert.Equal("2 done", end.Summary.ToString());
    }
}
