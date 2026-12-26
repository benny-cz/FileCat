using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// The job manager's write admission (a live-device scan's owner keeps its own file changes off the scanned disk): every
/// change hands in what it writes before it is admitted, and a refusal stops it before any job, journal or write exists.
/// </summary>
public sealed class JobWriteAdmissionTests
{
    [Fact]
    public void A_refused_change_leaves_no_job_journal_or_folder_and_an_admitted_one_runs()
    {
        using var root = new TempDir();
        var paths = AppPaths.Resolve(dataRoot: root.Path);
        var manager = Manager(paths);
        string blocked = root.Dir("scanned"), other = root.Dir("other");
        var seen = new List<IReadOnlyList<string>?>();
        manager.WriteAdmission = writes =>
        {
            seen.Add(writes);
            return writes is not null && writes.Any(w => w.StartsWith(blocked, StringComparison.Ordinal))
                ? LocalizedText.Rendered("On the disk being scanned.") : null;
        };
        var refusal = Assert.Throws<IOException>(() => manager.Submit(Mkdir(blocked, "new")));
        Assert.Equal("On the disk being scanned.", refusal.Message);
        Assert.Empty(manager.Jobs);
        Assert.False(Directory.Exists(Path.Join(blocked, "new")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(paths.JournalDirectory));
        Assert.Equal([Path.Join(blocked, "new")], seen.Single()!);

        var job = manager.Submit(Mkdir(other, "new"));
        Assert.True(SpinWait.SpinUntil(() => job.State.IsFinished(), TimeSpan.FromSeconds(20)));
        Assert.Equal(JobState.Completed, job.State);
        Assert.True(Directory.Exists(Path.Join(other, "new")));
        Assert.Equal([Path.Join(other, "new")], seen[1]!);
    }

    [Fact]
    public void A_direct_change_names_its_writes_or_is_refused_while_they_are_checked()
    {
        using var root = new TempDir();
        var manager = Manager(AppPaths.Resolve(dataRoot: root.Path));
        using (manager.BeginDirectMutation()) { }
        manager.WriteAdmission = writes => writes is null ? LocalizedText.Rendered("Say where it writes.") : null;
        Assert.Equal("Say where it writes.", Assert.Throws<IOException>(() => manager.BeginDirectMutation()).Message);
        using (manager.BeginDirectMutation([root.Dir("named")])) { }
        manager.WriteAdmission = null;
        using (manager.BeginDirectMutation()) { }
    }

    [Fact]
    public void A_move_or_delete_hands_in_its_sources_as_writes_too()
    {
        using var root = new TempDir();
        var manager = Manager(AppPaths.Resolve(dataRoot: root.Path));
        string source = Path.Join(root.Dir("from"), "a.txt");
        File.WriteAllText(source, "a");
        string target = root.Dir("to");
        var seen = new List<IReadOnlyList<string>?>();
        manager.WriteAdmission = writes => { seen.Add(writes); return LocalizedText.Rendered("refused"); };
        Assert.Throws<IOException>(() => manager.Submit(new JobRequest
        {
            Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)], Destination = Location.FileSystem(target),
        }));
        Assert.Throws<IOException>(() => manager.Submit(new JobRequest
        {
            Kind = JobKind.Delete, Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
        }));
        Assert.Contains(source, seen[0]!);
        Assert.Contains(Path.Join(target, "a.txt"), seen[0]!);
        Assert.Equal([source], seen[1]!);
        Assert.True(File.Exists(source));
        Assert.Empty(manager.Jobs);
        Assert.True(JobManager.IsUnboundedWriteScope("<all locations>"));
        Assert.False(JobManager.IsUnboundedWriteScope(source));
    }

    private static JobManager Manager(AppPaths paths)
    {
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        return new JobManager(new PortableFileOperations(), providers, paths.JournalDirectory,
            ArchiveJobBackends.Empty, new NoStorageTransforms());
    }

    private static JobRequest Mkdir(string parent, string name) => new()
    {
        Kind = JobKind.CreateDirectory, Destination = Location.FileSystem(parent), NewName = name,
    };
}
