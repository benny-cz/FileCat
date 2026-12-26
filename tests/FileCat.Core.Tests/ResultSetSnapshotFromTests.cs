using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Core.Tests;

/// <summary>
/// M-69: a reader can follow a growing result set by copying only what was appended, and learns from Rewrites when the
/// set was changed otherwise and must be read again whole.
/// </summary>
public sealed class ResultSetSnapshotFromTests
{
    private static readonly Location Folder = new("owned-test", "found");

    private static ItemRef Item(int i) => new(Folder, $"member-{i:D7}", EntryKind.File);

    [Fact]
    public void Appended_members_come_from_where_the_reader_stopped()
    {
        var set = new ResultSet("find", "Find", "Synthetic references; no files opened");
        for (int i = 0; i < 5; i++) set.Add(Item(i), "a");
        var (first, rewrites) = set.SnapshotFrom(0);
        Assert.Equal(5, first.Count);
        Assert.Equal(0, rewrites);
        set.AddRange(Enumerable.Range(5, 3).Select(i => (Item(i), "b")));
        var (more, after) = set.SnapshotFrom(first.Count);
        Assert.Equal(rewrites, after);
        Assert.Equal(["member-0000005", "member-0000006", "member-0000007"], more.Select(row => row.Item.Name));
        Assert.All(more, row => Assert.Equal("b", row.Relative));
        Assert.Empty(set.SnapshotFrom(8).Items);
        Assert.Empty(set.SnapshotFrom(99).Items);
        Assert.Equal(8, set.SnapshotFrom(-1).Items.Count);
    }

    [Fact]
    public void A_removal_a_replacement_or_a_followed_move_counts_as_a_rewrite()
    {
        var set = new ResultSet("find", "Find", "Synthetic references; no files opened");
        for (int i = 0; i < 4; i++) set.Add(Item(i), "a");
        Assert.Equal(0, set.Rewrites);
        Assert.Equal(1, set.Remove([Item(0)]));
        Assert.Equal(1, set.Rewrites);
        Assert.Equal(0, set.Remove([Item(0)]));
        Assert.Equal(1, set.Rewrites);
        Assert.True(set.Replace(Item(1), Item(10)));
        Assert.Equal(2, set.Rewrites);
        var moved = new Dictionary<ItemRef, (ItemRef Replacement, string? RelativeFolder)> { [Item(2)] = (Item(20), null) };
        Assert.Equal(1, set.ReplaceRange(moved));
        Assert.Equal(3, set.Rewrites);
        set.Add(Item(30), "a");
        Assert.Equal(3, set.Rewrites);
    }

    [Fact]
    public void Following_a_large_set_by_its_appends_matches_a_full_read()
    {
        var set = new ResultSet("find", "Find", "Synthetic references; no files opened");
        set.AddRange(Enumerable.Range(0, 300_000).Select(i => (Item(i), "deep/folder")));
        var copy = set.SnapshotFrom(0).Items;
        set.AddRange(Enumerable.Range(300_000, 1000).Select(i => (Item(i), "deep/folder")));
        var (added, _) = set.SnapshotFrom(copy.Count);
        Assert.Equal(1000, added.Count);
        copy.AddRange(added);
        Assert.Equal(set.Snapshot().Select(row => row.Item), copy.Select(row => row.Item));
    }
}
