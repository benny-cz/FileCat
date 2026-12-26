using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>Identity-bound permanent deletion and trash moves on Linux, against real files in a private folder.</summary>
public sealed class UnixIdentifiedRemovalTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static string Identity(string path) => UnixFiles.Stat(path)!.Value.Identity.ToString();

    [Fact]
    public void A_reviewed_file_is_removed_and_a_replaced_name_is_kept()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound removal is qualified on Linux and macOS.");
        string reviewed = _dir.File("work/a.bin", "A\0a");
        var removed = UnixIdentifiedRemoval.DeleteFile(reviewed, Identity(reviewed), CancellationToken.None);
        Assert.True(removed.Deleted, removed.Reason);
        Assert.False(File.Exists(reviewed));

        string target = _dir.File("work/b.bin", "B\0b");
        string identity = Identity(target);
        string moved = _dir.Path + "/work/b.original";
        File.Move(target, moved);
        File.WriteAllText(target, "substitute");
        var refused = UnixIdentifiedRemoval.DeleteFile(target, identity, CancellationToken.None);
        Assert.False(refused.Deleted);
        Assert.True(refused.Changed);
        Assert.Equal("substitute", File.ReadAllText(target));
        Assert.Equal("B\0b", File.ReadAllText(moved));
    }

    [Fact]
    public void A_substitute_at_the_set_aside_boundary_gets_its_name_back()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound removal is qualified on Linux and macOS.");
        string target = _dir.File("work/c.bin", "C\0c");
        string identity = Identity(target);
        string moved = _dir.Path + "/work/c.original";
        UnixIdentifiedRemoval.BeforeSetAside.Value = name =>
        {
            if (name != "c.bin") return;
            File.Move(target, moved);
            File.WriteAllText(target, "late substitute");
        };
        try
        {
            var refused = UnixIdentifiedRemoval.DeleteFile(target, identity, CancellationToken.None);
            Assert.False(refused.Deleted);
            Assert.True(refused.Changed);
        }
        finally { UnixIdentifiedRemoval.BeforeSetAside.Value = null; }
        Assert.Equal("late substitute", File.ReadAllText(target));
        Assert.Equal("C\0c", File.ReadAllText(moved));
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(_dir.Path + "/work"),
            entry => Path.GetFileName(entry).StartsWith(".filecat-removing-", StringComparison.Ordinal));
    }

    [Fact]
    public void A_reviewed_tree_is_removed_without_following_its_links()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound removal is qualified on Linux and macOS.");
        string outside = _dir.Dir("outside");
        _dir.File("outside/keep.txt", "keep");
        string root = _dir.Dir("tree");
        _dir.File("tree/a.txt", "a");
        _dir.File("tree/sub/b.txt", "b");
        _dir.File("tree/sub/deep/c.txt", "c");
        _dir.File("tree/name with \\ backslash ", "literal");
        Directory.CreateSymbolicLink(root + "/folder-link", outside);
        File.CreateSymbolicLink(root + "/file-link", outside + "/keep.txt");

        var result = UnixIdentifiedRemoval.DeleteTree(root, Identity(root), () => { }, null, CancellationToken.None);
        Assert.Empty(result.Problems);
        Assert.Equal(0, result.Failed);
        Assert.Equal(9, result.Done); // four files, two links, two folders and the root
        Assert.False(Directory.Exists(root));
        Assert.Equal("keep", File.ReadAllText(outside + "/keep.txt"));
    }

    [Fact]
    public void A_replaced_root_and_a_nested_substitute_are_kept()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound removal is qualified on Linux and macOS.");
        string root = _dir.Dir("replaced");
        _dir.File("replaced/x.txt", "x");
        string identity = Identity(root);
        Directory.Move(root, _dir.Path + "/replaced.original");
        Directory.CreateDirectory(root);
        File.WriteAllText(root + "/new.txt", "new");
        var refused = UnixIdentifiedRemoval.DeleteTree(root, identity, () => { }, null, CancellationToken.None);
        Assert.Equal(0, refused.Done);
        Assert.Equal("new", File.ReadAllText(root + "/new.txt"));
        Assert.Equal("x", File.ReadAllText(_dir.Path + "/replaced.original/x.txt"));

        string tree = _dir.Dir("nested");
        string victim = _dir.File("nested/inner/victim.txt", "reviewed");
        _dir.File("nested/other.txt", "o");
        UnixIdentifiedRemoval.BeforeSetAside.Value = name =>
        {
            if (name != "victim.txt") return;
            File.Move(victim, _dir.Path + "/victim.original");
            File.WriteAllText(victim, "substitute");
        };
        BoundTreeDeletion partial;
        try { partial = UnixIdentifiedRemoval.DeleteTree(tree, Identity(tree), () => { }, null, CancellationToken.None); }
        finally { UnixIdentifiedRemoval.BeforeSetAside.Value = null; }
        Assert.True(partial.Failed > 0);
        Assert.Contains(partial.Problems, problem => problem.ToString().Contains("victim.txt", StringComparison.Ordinal));
        Assert.Equal("substitute", File.ReadAllText(victim));
        Assert.Equal("reviewed", File.ReadAllText(_dir.Path + "/victim.original"));
        Assert.True(Directory.Exists(tree));
    }

    [Fact]
    public void A_declined_read_only_file_keeps_its_folders()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound removal is qualified on Linux and macOS.");
        string root = _dir.Dir("guarded");
        string locked = _dir.File("guarded/sub/locked.txt", "l");
        _dir.File("guarded/free.txt", "f");
        File.SetUnixFileMode(locked, UnixFileMode.UserRead);
        var asked = new List<string>();
        var result = UnixIdentifiedRemoval.DeleteTree(root, Identity(root), () => { }, path => { asked.Add(path); return false; },
            CancellationToken.None);
        Assert.Equal([root + "/sub/locked.txt"], asked);
        Assert.Equal(1, result.ReadOnlyKept);
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(root + "/free.txt"));
        Assert.True(Directory.Exists(root + "/sub"));
    }

    [Fact]
    public void Trash_moves_the_reviewed_item_with_its_record_and_puts_back_a_substitute()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound trash moves are qualified on Linux and macOS.");
        var trash = PrivateTrash();
        string item = _dir.File("docs/report.txt", "one");
        var moved = UnixIdentifiedRemoval.Trash(item, Identity(item), trash, CancellationToken.None);
        Assert.Equal(RecycleOutcome.Recycled, moved.Outcome);
        Assert.False(File.Exists(item));
        Assert.Equal("one", File.ReadAllText(moved.RecycledId!));
        if (trash.Info is not null)
            Assert.StartsWith("[Trash Info]\nPath=" + UnixTrash.Escape(item) + "\nDeletionDate=",
                File.ReadAllText(UnixTrash.InfoFileFor(moved.RecycledId!)!));

        string second = _dir.File("docs/report.txt", "two");
        string identity = Identity(second);
        UnixIdentifiedRemoval.BeforeSetAside.Value = name =>
        {
            if (name != "report.txt") return;
            File.Move(second, _dir.Path + "/docs/report.original");
            File.WriteAllText(second, "substitute");
        };
        RecycleResult refused;
        try { refused = UnixIdentifiedRemoval.Trash(second, identity, trash, CancellationToken.None); }
        finally { UnixIdentifiedRemoval.BeforeSetAside.Value = null; }
        Assert.Equal(RecycleOutcome.Aborted, refused.Outcome);
        Assert.Equal("substitute", File.ReadAllText(second));
        Assert.Equal("two", File.ReadAllText(_dir.Path + "/docs/report.original"));
        Assert.Single(Directory.GetFileSystemEntries(trash.Files));
        if (trash.Info is not null) Assert.Single(Directory.GetFiles(trash.Info));
    }

    [Fact]
    public void Reviewed_delete_and_trash_jobs_bind_each_root_and_refuse_a_changed_one()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound removal is qualified on Linux and macOS.");
        var trash = PrivateTrash();
        var files = new UnixFileOperations { TrashFor = _ => trash };
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(files, providers, _dir.Dir("journal"));

        string folder = _dir.Dir("delete/folder");
        _dir.File("delete/folder/inside.txt", "inside");
        string changing = _dir.File("delete/changing.txt", "before");
        var folderItem = ItemRef.ForFileSystemPath(folder, EntryKind.Directory);
        var changingItem = ItemRef.ForFileSystemPath(changing, EntryKind.File);
        var reviews = new Dictionary<ItemRef, SourcePathReview>
        {
            [folderItem] = SourcePathReview.Capture(folder, files)!,
            [changingItem] = SourcePathReview.Capture(changing, files)!,
        };
        File.AppendAllText(changing, " and after");
        var delete = manager.Submit(new JobRequest
        {
            Kind = JobKind.Delete, Sources = [folderItem, changingItem], ExpectedSources = reviews,
        });
        Assert.True(SpinWait.SpinUntil(() => delete.State.IsFinished(), TimeSpan.FromSeconds(20)));
        Assert.Equal(JobState.CompletedWithIssues, delete.State);
        Assert.False(Directory.Exists(folder));
        Assert.Equal("before and after", File.ReadAllText(changing));
        Assert.Equal([0], delete.CompletedRootIndices);

        string trashed = _dir.File("trash-me/item.txt", "trash");
        var trashedItem = ItemRef.ForFileSystemPath(trashed, EntryKind.File);
        var recycle = manager.Submit(new JobRequest
        {
            Kind = JobKind.Recycle, Sources = [trashedItem],
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview> { [trashedItem] = SourcePathReview.Capture(trashed, files)! },
        });
        Assert.True(SpinWait.SpinUntil(() => recycle.State.IsFinished(), TimeSpan.FromSeconds(20)));
        Assert.Equal(JobState.Completed, recycle.State);
        Assert.False(File.Exists(trashed));
        Assert.Equal("trash", File.ReadAllText(Assert.Single(Directory.GetFiles(trash.Files))));
    }

    [Fact]
    public void A_reviewed_folder_moves_by_identity_never_replaces_and_puts_back_a_substitute()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound moves are qualified on Linux and macOS.");
        string folder = _dir.Dir("moves/docs");
        _dir.File("moves/docs/x.txt", "x");
        string renamed = _dir.Path + "/moves/renamed";
        var moved = UnixIdentifiedRemoval.MoveIdentified(folder, renamed, Identity(folder), CancellationToken.None);
        Assert.True(moved.Moved, moved.Reason);
        Assert.Equal("x", File.ReadAllText(renamed + "/x.txt"));
        Assert.False(Directory.Exists(folder));

        string other = _dir.Dir("moves/other");
        _dir.File("moves/other/y.txt", "y");
        var occupied = UnixIdentifiedRemoval.MoveIdentified(other, renamed, Identity(other), CancellationToken.None);
        Assert.False(occupied.Moved);
        Assert.Equal("y", File.ReadAllText(other + "/y.txt"));
        Assert.Equal("x", File.ReadAllText(renamed + "/x.txt"));

        string item = _dir.File("moves/item.txt", "reviewed");
        string identity = Identity(item);
        UnixIdentifiedRemoval.BeforeSetAside.Value = name =>
        {
            if (name != "item.txt") return;
            File.Move(item, _dir.Path + "/moves/item.original");
            File.WriteAllText(item, "substitute");
        };
        BoundMove late;
        try { late = UnixIdentifiedRemoval.MoveIdentified(item, _dir.Path + "/moves/item2.txt", identity, CancellationToken.None); }
        finally { UnixIdentifiedRemoval.BeforeSetAside.Value = null; }
        Assert.False(late.Moved);
        Assert.True(late.Changed);
        Assert.Equal("substitute", File.ReadAllText(item));
        Assert.Equal("reviewed", File.ReadAllText(_dir.Path + "/moves/item.original"));
        Assert.False(File.Exists(_dir.Path + "/moves/item2.txt"));
    }

    [Fact]
    public void A_reviewed_keep_both_rename_requires_the_native_parent_identity()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        { Assert.Skip("Native reviewed parent renames require Linux or macOS."); return; }
        string parent = _dir.Dir("reviewed-conflict");
        string source = _dir.File("reviewed-conflict/old.bin", "OLD");
        string destination = Path.Join(parent, "old (2).bin");
        string identity = Identity(source);
        string wrongParent = Identity(_dir.Dir("other-conflict-parent"));
        var refused = UnixIdentifiedRemoval.MoveIdentified(source, destination, identity, CancellationToken.None,
            wrongParent, wrongParent);
        Assert.False(refused.Moved);
        Assert.Equal("OLD", File.ReadAllText(source));
        Assert.False(File.Exists(destination));

        string approvedParent = Identity(parent);
        var moved = UnixIdentifiedRemoval.MoveIdentified(source, destination, identity, CancellationToken.None,
            approvedParent, approvedParent);
        Assert.True(moved.Moved, moved.Reason);
        Assert.False(File.Exists(source));
        Assert.Equal("OLD", File.ReadAllText(destination));
    }

    [Fact]
    public void An_unqualified_file_system_refuses_before_any_trash_folder_or_removal()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Identity-bound removal is qualified on Linux and macOS.");
        if (Environment.GetEnvironmentVariable("FILECAT_TEST_UNQUALIFIED_DIR") is not { Length: > 0 } outside)
        { Assert.Skip("Set FILECAT_TEST_UNQUALIFIED_DIR to a writable folder on a non-native file system (9p, NFS, FUSE)."); return; }
        string root = Path.Join(outside, "filecat-unqualified-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string item = Path.Join(root, "keep.txt");
            File.WriteAllText(item, "keep");
            string folder = Path.Join(root, "folder");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Join(folder, "inner.txt"), "inner");
            Assert.NotNull(ReviewedRemovalRoute.Refusal(item));
            var trash = new UnixTrash.Location(Path.Join(root, ".Trash-test"), Path.Join(root, ".Trash-test", "files"),
                Path.Join(root, ".Trash-test", "info"), root);
            Assert.Equal(RecycleOutcome.Aborted, UnixIdentifiedRemoval.Trash(item, Identity(item), trash, CancellationToken.None).Outcome);
            Assert.False(UnixIdentifiedRemoval.DeleteFile(item, Identity(item), CancellationToken.None).Deleted);
            Assert.Equal(0, UnixIdentifiedRemoval.DeleteTree(folder, Identity(folder), () => { }, null, CancellationToken.None).Done);
            Assert.Equal("keep", File.ReadAllText(item));
            Assert.Equal("inner", File.ReadAllText(Path.Join(folder, "inner.txt")));
            Assert.False(Directory.Exists(trash.Root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private UnixTrash.Location PrivateTrash()
    {
        string root = _dir.Path + "/Trash";
        // Finder's Trash is one folder without records; the freedesktop.org trash has files and info folders.
        return OperatingSystem.IsMacOS() ? new UnixTrash.Location(root, root, null, null)
            : new UnixTrash.Location(root, root + "/files", root + "/info", null);
    }
}
