using System.Text.Json.Nodes;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// The journals of two versions: FileCat 1.2.0 finds the English that it knows in a journal of this program, whatever language
/// this program spoke, and this program reads the journals of FileCat 1.2.0. The old reader is a frozen copy
/// (<c>Baseline/JournalRecord.cs</c>), the old files were written by the old program (<c>Baseline/records</c>).
/// </summary>
public sealed class StoredRecordCompatibilityTests : IDisposable
{
    private const string Pseudo = "qps-ploc";
    private static readonly string s_records = Path.Combine(AppContext.BaseDirectory, "Baseline", "records");

    private readonly TempDir _root = new();

    static StoredRecordCompatibilityTests() => Loc.AddCatalogsForTest(CoreCatalog.Table);

    public void Dispose() => _root.Dispose();

    /// <summary>Every text in a record, however deep, also those of the JSON that a field holds as a text.</summary>
    private static IEnumerable<string> Texts(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject fields: return fields.SelectMany(field => Texts(field.Value));
            case JsonArray items: return items.SelectMany(Texts);
            case JsonValue value when value.TryGetValue<string>(out var text):
                return text.StartsWith('{') ? [text, .. Texts(JsonNode.Parse(text))] : [text];
            default: return [];
        }
    }

    private static bool IsPseudo(string text) => text.StartsWith('[') && text.EndsWith(']');

    [Fact]
    public void Baseline_reader_reads_new_journal()
    {
        string source = Path.GetFullPath(_root.File("source/a.txt")), other = Path.GetFullPath(_root.File("source/b.txt")), destination = _root.Dir("destination"), journals = _root.Dir("journals");
        var request = new JobRequest { Kind = JobKind.Copy, Destination = Location.FileSystem(destination), OnlyAsCompared = true,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File), ItemRef.ForFileSystemPath(other, EntryKind.File)] };
        string path;
        using (Loc.UseForTest(Pseudo))
        {
            var title = new JobManager(new PortableFileOperations(), new ProviderRegistry(), journals).Describe(request).Title;
            Assert.True(IsPseudo(title), title);
            var job = new Job(request, title, "test", [], []);
            using var journal = JobJournal.Create(journals, job);
            path = journal.Path;
            job.SetState(JobState.Running);
            job.Cancel();
            var summary = job.Summarize(out var named);
            Assert.True(IsPseudo(summary), summary);
            journal.Finish(JobState.Canceled, summary, named);
        }

        var records = FileCat.Tests.Baseline.JournalRecord.ReadRecords(File.ReadLines(path), () => Assert.Fail("a record is damaged")).ToList();
        var begin = Assert.Single(records, record => record.Type == "begin");
        Assert.Equal("Copy 2 items to " + destination, begin.Get("title"));
        Assert.Equal(nameof(JobKind.Copy), begin.Get("kind"));
        Assert.Equal([source, other], begin.Node["sources"]!.AsArray().Select(item => (string?)item));
        Assert.Equal(2, (int?)begin.Node["sourceCount"]);
        Assert.Equal(Location.FileSystem(destination), Location.Deserialize(begin.Get("dest")));
        Assert.Equal("The original operation has comparison or edit-commit conditions that must be reviewed again.", begin.Get("transferIntentProblem"));
        var end = Assert.Single(records, record => record.Type == "end");
        Assert.Equal("Canceled", end.Get("state"));
        // FileCat 1.2.0 recognizes by this word that the operation was stopped, not finished.
        Assert.Equal("Stopping", end.Get("summary"));
        Assert.DoesNotContain(records.SelectMany(record => Texts(record.Node)), IsPseudo);
    }

    [Theory]
    [InlineData("interrupted-copy.fcj", @"Copy 2 items to D:\Archive", 2)]
    [InlineData("interrupted-compared-copy.fcj", "Synchronize: copy new items", 1)]
    public void New_reader_reads_baseline_journal(string record, string title, int sources)
    {
        string journals = _root.Dir("journals");
        File.Copy(Path.Combine(s_records, record), Path.Combine(journals, "job-20261223200000-1a2b3c4d.fcj"));
        using var scope = Loc.UseForTest(Pseudo);
        using var ordinary = ProcessAuthorityScopes.Ordinary();

        var job = Assert.Single(JournalRecovery.Scan(journals));
        Assert.Equal(title, job.Title);
        Assert.Equal(title, job.TitleText.ToString());
        Assert.Equal(nameof(JobKind.Copy), job.Kind);
        Assert.Equal(sources, job.SourceCount);
        Assert.False(job.JournalDamaged);
        if (record.Contains("compared", StringComparison.Ordinal) && OperatingSystem.IsWindows()) // the paths are paths of Windows
            Assert.Contains("The original operation has comparison or edit-commit conditions that must be reviewed again.", job.TransferIntentProblem?.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("canceled-while-stopping.fcj", "Canceled", "Stopping")]
    [InlineData("completed-with-counts.fcj", "Completed", "1,234 done, 1 skipped")]
    public void New_reader_reads_baseline_end(string record, string state, string summary)
    {
        using var scope = Loc.UseForTest(Pseudo);

        var records = JobJournal.ReadAll(Path.Combine(s_records, record));
        Assert.Equal(@"Copy 2 items to D:\Archive", JournalRecovery.TitleOf(records[0]).ToString());
        var end = Assert.IsType<JournalEnd>(JournalEnd.Of(records));
        Assert.Equal(state, end.StoredState);
        Assert.Equal(Enum.Parse<JobState>(state), end.State);
        Assert.Equal(summary, end.Summary.ToString());
    }

    /// <summary>The old cache keeps finished English under keys of another version, so its entries are left alone.</summary>
    [Fact]
    public void New_reader_reads_baseline_verification_cache()
    {
        string file = Path.Combine(_root.Path, "verification-cache.jsonl");
        File.Copy(Path.Combine(s_records, "verification-cache.jsonl"), file);
        byte[] before = File.ReadAllBytes(file);

        var cache = new Verification.VerificationCache(file);
        Assert.Null(cache.Get(Verification.VerificationCache.KeyOf(@"C:\Work\a.txt", 1024, 638700000000000000, [("a.txt.sha256", 74L, 638700000000000000L)])));
        Assert.Equal(before, File.ReadAllBytes(file));
    }
}
