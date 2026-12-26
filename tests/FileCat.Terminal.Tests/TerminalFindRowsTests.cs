using System.Diagnostics;
using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Terminal.Tests;

/// <summary>
/// M-69: Find results follow a growing result set by copying only its new members, and read it again in full after a
/// removal or a replacement. FILECAT_TEST_FIND_SCALE=1 times following a million results in batches against the old
/// full copy.
/// </summary>
public sealed class TerminalFindRowsTests(ITestOutputHelper output)
{
    private static readonly Location Folder = new("owned-test", "found");

    private static ItemRef Item(int i) => new(Folder, $"member-{i:D7}", EntryKind.File);

    [Fact]
    public void Rows_follow_appends_and_read_the_set_again_after_a_rewrite()
    {
        var set = new ResultSet("find", "Find", "Synthetic references; no files opened");
        List<(ItemRef Item, string Relative)> rows = [];
        long rewrites = -1;
        // The first pass reads the set in full, empty as it is.
        Assert.True(LocalTerminalSession.UpdateRows(set, ref rows, ref rewrites));
        Assert.Empty(rows);
        set.AddRange(Enumerable.Range(0, 3).Select(i => (Item(i), "a")));
        Assert.True(LocalTerminalSession.UpdateRows(set, ref rows, ref rewrites));
        var kept = rows;
        set.AddRange(Enumerable.Range(3, 2).Select(i => (Item(i), "b")));
        Assert.True(LocalTerminalSession.UpdateRows(set, ref rows, ref rewrites));
        // Appends extend the same list.
        Assert.Same(kept, rows);
        Assert.Equal(5, rows.Count);
        Assert.False(LocalTerminalSession.UpdateRows(set, ref rows, ref rewrites));
        // A removal through the set reads it again: no row is left pointing at a removed member.
        set.Remove([Item(1)]);
        Assert.True(LocalTerminalSession.UpdateRows(set, ref rows, ref rewrites));
        Assert.Equal(set.Snapshot(), rows);
        set.Replace(Item(2), Item(20), "c");
        set.Add(Item(30), "d");
        Assert.True(LocalTerminalSession.UpdateRows(set, ref rows, ref rewrites));
        Assert.Equal(set.Snapshot(), rows);
    }

    [Fact]
    public void A_million_results_are_followed_by_their_new_members()
    {
        if (Environment.GetEnvironmentVariable("FILECAT_TEST_FIND_SCALE") != "1")
        {
            Assert.Skip("Set FILECAT_TEST_FIND_SCALE=1 to time following a million results.");
            return;
        }
        // Each run on its own set, so neither pays for the other's garbage: following appends, then what each 150 ms
        // refresh did before, two copies of the whole set.
        const int batch = 10_000;
        var items = Enumerable.Range(0, 1_000_000).Select(i => (Item(i), "deep/folder/below")).ToArray();
        var set = new ResultSet("find", "Find", "Synthetic references; no files opened");
        List<(ItemRef Item, string Relative)> rows = [];
        long rewrites = -1;
        long slowest = 0, slowestFull = 0;
        for (int start = 0; start < items.Length; start += batch)
        {
            set.AddRange(items.AsSpan(start, batch).ToArray());
            var clock = Stopwatch.StartNew();
            LocalTerminalSession.UpdateRows(set, ref rows, ref rewrites);
            slowest = Math.Max(slowest, clock.ElapsedTicks);
        }
        var before = new ResultSet("find", "Find", "Synthetic references; no files opened");
        for (int start = 0; start < items.Length; start += batch)
        {
            before.AddRange(items.AsSpan(start, batch).ToArray());
            var clock = Stopwatch.StartNew();
            _ = before.Snapshot().ToArray();
            slowestFull = Math.Max(slowestFull, clock.ElapsedTicks);
        }
        double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        output.WriteLine($"slowest refresh: {Ms(slowest):F2} ms following appends, {Ms(slowestFull):F2} ms copying the whole set");
        Assert.Equal(1_000_000, rows.Count);
        // The spec asks key latency under 50 ms; a refresh is one of the waits a key can meet.
        Assert.True(Ms(slowest) < 50, $"{Ms(slowest):F2} ms");
    }
}
