using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

public sealed class DeleteJournalBatchTests
{
    [Fact]
    public void Delete_records_the_batch_before_removal_and_checks_later_paths_live()
    {
        using var temp = new TempDir();
        string first = temp.File("first.txt");
        string gone = temp.File("gone.txt");
        string last = temp.File("last.txt");
        string[] paths = [first, gone, last];
        var job = RemovalJob(JobKind.Delete, paths);
        using var journal = JobJournal.Create(temp.Dir("journal"), job);
        var files = new ObservedFiles(beforeDelete: path =>
        {
            if (path != first) return;
            Assert.Equal(paths, IntentPaths(journal, "delete"));
            File.Delete(gone);
        });

        new DeleteExecutor(job, files, journal).Execute();
        journal.Flush();

        Assert.Equal(2, job.ItemsDone);
        Assert.Equal(1, job.ItemsSkipped);
        Assert.Equal([0, 1, 2], job.CompletedRootIndices);
        Assert.All(paths, path => Assert.False(File.Exists(path)));
        Assert.Equal(["Committed", "Skipped", "Committed"],
            JobJournal.ReadAll(journal.Path).Where(record => record.Type == "done").Select(record => record.Get("outcome")));
    }

    [Fact]
    public void Interrupted_delete_exposes_only_the_unfinished_paths_in_the_active_batch()
    {
        using var temp = new TempDir();
        const int batchSize = 256;
        string[] paths = Enumerable.Range(0, batchSize + 1).Select(i => Path.Combine(temp.Path, $"{i}.txt")).ToArray();
        File.WriteAllText(paths[0], "first");
        File.WriteAllText(paths[1], "next");
        File.WriteAllText(paths[^1], "later batch");
        var job = RemovalJob(JobKind.Delete, paths);
        string directory = temp.Dir("journal");
        using (var journal = JobJournal.Create(directory, job))
        {
            var files = new ObservedFiles(beforeDelete: _ => job.Cancel());
            Assert.Throws<OperationCanceledException>(() => new DeleteExecutor(job, files, journal).Execute());
        }

        var interrupted = Assert.Single(JournalRecovery.Scan(directory));
        Assert.Equal(1, interrupted.CompletedSteps);
        Assert.Equal(paths.Skip(1).Take(batchSize - 1), interrupted.OpenIntents.Select(intent => intent.Path));
        Assert.False(File.Exists(paths[0]));
        Assert.True(File.Exists(paths[1]));
        Assert.True(File.Exists(paths[^1]));
    }

    [Fact]
    public void Recycle_records_the_batch_before_dispatch_and_keeps_each_result()
    {
        using var temp = new TempDir();
        string recycled = temp.File("recycled.txt");
        string refused = temp.File("refused.txt");
        string[] paths = [recycled, refused];
        var job = RemovalJob(JobKind.Recycle, paths);
        using var journal = JobJournal.Create(temp.Dir("journal"), job);
        var files = new ObservedFiles(recycle: submitted =>
        {
            Assert.Equal(paths, submitted);
            Assert.Equal(paths, IntentPaths(journal, "recycle"));
            return [new(recycled, RecycleOutcome.Recycled, "bin-id"), new(refused, RecycleOutcome.Aborted)];
        });

        new RecycleExecutor(job, files, journal).Execute();

        Assert.Equal([0], job.CompletedRootIndices);
        Assert.Equal([1], job.FailedRootIndices);
        var undo = Assert.Single(job.UndoSteps);
        Assert.Equal(UndoKind.RestoreRecycled, undo.Kind);
        Assert.Equal("bin-id", undo.From);
        Assert.Equal(recycled, undo.To);
    }

    private static Job RemovalJob(JobKind kind, IEnumerable<string> paths) =>
        new(new JobRequest { Kind = kind, Sources = paths.Select(path => ItemRef.ForFileSystemPath(path, EntryKind.File)).ToArray() },
            LocalizedText.Rendered("Remove files"), "local", [], []);

    private static IEnumerable<string?> IntentPaths(JobJournal journal, string operation) =>
        JobJournal.ReadAll(journal.Path).Where(record => record.Type == "intent" && record.Get("op") == operation)
            .Select(record => record.Get("path"));

    private sealed class ObservedFiles(Action<string>? beforeDelete = null,
        Func<IReadOnlyList<string>, IReadOnlyList<RecycleResult>>? recycle = null) : PortableFileOperations
    {
        public override void DeleteFile(string path)
        {
            beforeDelete?.Invoke(path);
            base.DeleteFile(path);
        }

        public override RecycleClassification ClassifyRecycle(string path, long size) => RecycleClassification.Recyclable;

        public override IReadOnlyList<RecycleResult> Recycle(IReadOnlyList<string> paths, Action<string>? itemStarted, CancellationToken ct) =>
            (recycle ?? throw new InvalidOperationException("No recycle callback was supplied."))(paths);
    }
}
