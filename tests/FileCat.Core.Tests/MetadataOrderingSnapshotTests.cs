using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Metadata;
using FileCat.Core.Resources;
using FileCat.Core.Verification;

namespace FileCat.Core.Tests;

public sealed class MetadataOrderingSnapshotTests
{
    [Fact]
    public async Task Canonical_principal_comparison_does_not_allocate_for_each_comparison()
    {
        if (!MetadataOrderingAllocationProbe.IsChild)
        {
            string measured = await MetadataOrderingAllocationProbe.RunAsync(allocatingControl: false);
            string rejected = await MetadataOrderingAllocationProbe.RunAsync(allocatingControl: true);
            TestContext.Current.TestOutputHelper?.WriteLine(measured.Trim());
            TestContext.Current.TestOutputHelper?.WriteLine("Rejected allocating control: " + rejected.Trim());
            return;
        }
        Assert.Equal("0", Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"));
        bool allocatingControl = MetadataOrderingAllocationProbe.AllocatingControl;
        var left = new Principal(PrincipalKind.WindowsSid, "S-1-5-21-1-2-3-10");
        var right = new Principal(PrincipalKind.WindowsSid, "S-1-5-21-1-2-3-11");
        for (int i = 0; i < 1000; i++) left.CompareTo(right);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 10_000; i++)
        {
            sum += left.CompareTo(right);
            if (allocatingControl) GC.KeepAlive(left.Id.Split('-'));
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Current.TestOutputHelper?.WriteLine($"PRINCIPAL_ALLOCATION comparisons=10000 allocatedBytes={allocated} allocatingControl={allocatingControl}");
        Assert.True(sum < 0);
        Assert.InRange(allocated, 0, 128);
    }

    [Fact]
    public void Repeated_numbers_and_principals_share_snapshot_local_keys_without_an_unbounded_interner()
    {
        var budget = new IndexMemoryBudget(10_000_000);
        using var snapshot = new MetadataOrderSnapshot(budget);
        for (int i = 0; i < 1000; i++) Assert.True(snapshot.TryAdd(i, default, (long)(i % 300)));
        Assert.Equal(256, snapshot.CanonicalNumberCount);
        Assert.Same(snapshot.Key(0), snapshot.Key(300));
        Assert.Equal(299L, snapshot.Key(899)); // Outside the canonicalization cap, the key remains valid.
        var p = new Principal(PrincipalKind.UnixUser, "42");
        snapshot.TryAdd(1000, new(MetadataState.Available, p), principalName: new(NameStatus.Resolved, "first name"));
        snapshot.TryAdd(1001, new(MetadataState.Available, p), principalName: new(NameStatus.NotFound));
        snapshot.Seal();
        Assert.Same(snapshot.Key(1000), snapshot.Key(1001));
        Assert.Equal(NameStatus.Resolved, snapshot.PrincipalNames![p].Status);
        Assert.InRange(budget.ReservedBytes, 1, budget.LimitBytes);
        snapshot.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bulk_scan_materialization_preserves_fixed_fields_and_in_memory_provider_payloads(bool spilled)
    {
        using var scratch = new TempDir();
        using var store = new EntryStore(scratch.Path, spilled ? 1 : long.MaxValue);
        object payload = new();
        var entry = new EntryData("scan-name", EntryKind.File, 123, 456)
        { Created = 789, Attributes = 42, Flags = EntryFlags.Offline, Tag = spilled ? null : payload };
        store.Append(Enumerable.Repeat(entry, 300).ToArray());
        Assert.Equal(spilled, store.IsSpilled);
        using var scan = new EntryStore.Scan(store, store.Count);
        Assert.Equal(entry, scan.Materialize(299));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Comparisons_freeze_every_key_before_sorting_and_keep_unknowns_last(bool descending)
    {
        using var store = new EntryStore();
        store.Append([new("..", EntryKind.Parent), new("folder", EntryKind.Directory),
            new("two", EntryKind.File), new("ten", EntryKind.File), new("unknown", EntryKind.File)]);
        int calls = 0;
        bool captured = false;
        using var comparer = EntrySorter.CreateComparer(store,
            new SortSpec(SortField.Metadata, descending) { MetadataId = "owner" }, (_, i, _) =>
            {
                Assert.False(captured);
                calls++;
                return i == 4 ? null : i;
            }, store.Count);
        captured = true;
        int[] indices = [4, 3, 2, 1, 0];
        StableSort.Sort(indices, comparer.Comparison);
        Assert.Equal(descending ? [0, 1, 3, 2, 4] : new[] { 0, 1, 2, 3, 4 }, indices);
        Assert.Equal(store.Count, calls);
    }

    [Theory]
    [InlineData("row")]
    [InlineData("characters")]
    [InlineData("bytes")]
    public void Each_capacity_stops_admission_and_unknown_tail_cannot_be_filled_later(string limit)
    {
        var budget = new IndexMemoryBudget(limit == "bytes" ? 14000 : 1_000_000);
        using var snapshot = new MetadataOrderSnapshot(budget, limit == "row" ? 3 : 100,
            limit == "characters" ? 12 : 10_000);
        for (int i = 0; i < 100; i++) snapshot.TryAdd(i, new(MetadataState.Available, "abcd"), i);
        Assert.InRange(snapshot.Count, 1, 3);
        Assert.Equal(limit switch { "row" => MetadataCapacity.Rows, "characters" => MetadataCapacity.Characters,
            _ => MetadataCapacity.SharedMemory }, snapshot.Capacity);
        Assert.False(snapshot.TryValue(99, out _));
        snapshot.Seal();
        Assert.Null(snapshot.Key(99));
        Assert.Throws<InvalidOperationException>(() => snapshot.TryAdd(99, new(MetadataState.Available, "x"), 1));
        Assert.InRange(budget.ReservedBytes, 1, budget.LimitBytes);
    }

    [Fact]
    public void Detached_snapshots_keep_shared_reservations_until_the_last_actual_worker_releases()
    {
        var budget = new IndexMemoryBudget(28000);
        var first = new MetadataOrderSnapshot(budget);
        Assert.True(first.TryAdd(0, new(MetadataState.Available, "first"), 1));
        var oldWorker = first.Lease();
        first.Dispose(); first.Dispose();
        long retiringBytes = budget.ReservedBytes;
        Assert.True(retiringBytes > 0);
        using var second = new MetadataOrderSnapshot(budget);
        Assert.True(second.TryAdd(0, new(MetadataState.Available, "second"), 2));
        Assert.True(budget.ReservedBytes > retiringBytes);
        Assert.False(second.TryAdd(512, new(MetadataState.Available, "third"), 3));
        Assert.Equal(1, first.Key(0));
        oldWorker.Dispose();
        Assert.Equal(second.ReservedBytes, budget.ReservedBytes);
        second.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void Numeric_principals_names_and_culture_are_immutable_and_complete_ids_break_equal_name_ties()
    {
        var budget = new IndexMemoryBudget();
        using var snapshot = new MetadataOrderSnapshot(budget);
        var culture = CultureInfo.GetCultureInfo("en-US").CompareInfo;
        snapshot.TryAdd(0, new(MetadataState.Available, new Principal(PrincipalKind.UnixUser, "10")),
            principalName: new(NameStatus.NotFound), comparison: culture);
        snapshot.TryAdd(1, new(MetadataState.Available, new Principal(PrincipalKind.UnixUser, "2")),
            principalName: new(NameStatus.NotRequested), comparison: culture);
        snapshot.TryAdd(2, new(MetadataState.Available, new Principal(PrincipalKind.UnixUser, "11")),
            principalName: new(NameStatus.Resolved, "Same"), comparison: culture);
        snapshot.TryAdd(3, new(MetadataState.Available, new Principal(PrincipalKind.UnixUser, "3")),
            principalName: new(NameStatus.Resolved, "same"), comparison: culture);
        snapshot.Seal();
        Assert.True(snapshot.Key(1)!.CompareTo(snapshot.Key(0)) < 0);
        Assert.True(snapshot.Key(3)!.CompareTo(snapshot.Key(2)) < 0);
        Assert.True(snapshot.Key(2)!.CompareTo(snapshot.Key(0)) < 0);
        Assert.Equal(4, snapshot.PrincipalNames!.Count);
    }

    [Fact]
    public void Unknown_mutable_payloads_are_never_retained()
    {
        var budget = new IndexMemoryBudget();
        using var snapshot = new MetadataOrderSnapshot(budget);
        Assert.False(snapshot.TryAdd(0, new(MetadataState.Available, new byte[1000]), 1));
        Assert.False(snapshot.TryAdd(1, default, new MutableKey()));
        Assert.Equal(MetadataCapacity.UnsupportedPayload, snapshot.Coverage.Capacity);
        Assert.True(snapshot.TryAdd(2, new(MetadataState.Available, "safe"), "safe"));
        snapshot.Seal();
        Assert.False(snapshot.TryValue(0, out _));
        Assert.False(snapshot.TryValue(1, out _));
        Assert.True(snapshot.TryValue(2, out var retained));
        Assert.Equal("safe", retained.Value);
        Assert.True(budget.ReservedBytes > 0);
        Assert.Null(snapshot.Key(0));
    }

    [Fact]
    public void Bounded_scalars_are_kept_and_records_with_explanations_are_not()
    {
        object?[] kept = [null, "text", 42, 4096L, 3u, (10, 20), new Version(1, 2), DateTime.UnixEpoch, DateTimeOffset.UnixEpoch,
            TimeSpan.FromSeconds(1), (UnixFileMode)420, new Principal(PrincipalKind.UnixUser, "42"), new FileDetailsFields.Cell("1", ["One stream."], 1)];
        Assert.All(kept, value => Assert.True(MetadataOrderSnapshot.CanRetain(value)));
        object[] refused = [new OriginMark(LocalizedText.Rendered("Internet"), ["Zone.Identifier: ZoneId=3, the Internet."]),
            new LinkTargetText("/mnt/c/fixture", "WSL symbolic link: programs in WSL follow this Linux path."),
            new VerificationResult(VerificationState.Matches, LocalizedText.Rendered("Matches"), [LocalizedText.Rendered("A report line.")]),
            new FileDetailsFields.Cell("1", ["A mutable key."], new MutableKey()), new byte[8], new object()];
        Assert.All(refused, value => Assert.False(MetadataOrderSnapshot.CanRetain(value)));
        using var snapshot = new MetadataOrderSnapshot(new IndexMemoryBudget());
        Assert.False(snapshot.TryAdd(0, new(MetadataState.Available, refused[0]), "Internet"));
        Assert.Equal(MetadataCapacity.UnsupportedPayload, snapshot.Capacity);
    }

    /// <summary>
    /// I636: an Origin mark and an app alias's or WSL link's target carry their explanation. The analysis keeps such a
    /// result as its field's sort key, with its state and observation, as it keeps a verification report: every result is
    /// retained, the keys order them, and only the keys' characters are charged.
    /// </summary>
    [Fact]
    public void Record_values_are_retained_as_their_sort_keys_and_charge_only_the_keys()
    {
        string tail = new('x', 400);
        (MetadataField Field, object Value)[] results =
        [
            (BuiltInFields.LinkTarget, new LinkTargetText(@"C:\Program Files\WindowsApps\Fixture\b-alias.exe", "App execution alias: " + tail)),
            (BuiltInFields.LinkTarget, new LinkTargetText("a-relative/wsl-target", "WSL symbolic link: " + tail)),
            (BuiltInFields.Zone, new OriginMark(LocalizedText.Rendered("Internet"), ["Zone.Identifier: ZoneId=3, the Internet.", "Downloaded from: https://example.test/" + tail])),
            (BuiltInFields.Zone, new OriginMark(LocalizedText.Rendered("Intranet"), ["Zone.Identifier: ZoneId=1, the local intranet."])),
        ];
        var budget = new IndexMemoryBudget();
        var snapshot = new MetadataOrderSnapshot(budget);
        var comparison = CultureInfo.GetCultureInfo("en-US").CompareInfo;
        long keyCharacters = 0;
        for (int i = 0; i < results.Length; i++)
        {
            var value = new MetadataValue(MetadataState.Available, results[i].Value);
            Assert.False(MetadataOrderSnapshot.CanRetain(value.Value));
            var key = Assert.IsType<string>(results[i].Field.CaptureKey(value));
            keyCharacters += key.Length;
            Assert.True(snapshot.TryAdd(i, value with { Value = null }, key, comparison: comparison));
        }
        Assert.True(snapshot.TryAdd(results.Length, MetadataValue.Absent));
        snapshot.Seal();
        Assert.Equal((results.Length + 1, MetadataCapacity.None), (snapshot.Count, snapshot.Capacity));
        Assert.Equal(keyCharacters, snapshot.RetainedCharacters);
        Assert.True(snapshot.TryValue(2, out var retained));
        Assert.Equal(new MetadataValue(MetadataState.Available), retained);
        Assert.True(snapshot.Key(1)!.CompareTo(snapshot.Key(0)) < 0); // a-relative/… before C:\…
        Assert.True(snapshot.Key(2)!.CompareTo(snapshot.Key(3)) < 0); // Internet before Intranet
        Assert.Null(snapshot.Key(results.Length));
        snapshot.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void Capture_keeps_later_safe_keys_after_an_unsupported_comparer()
    {
        using var store = new EntryStore();
        store.Append([new("mutable", EntryKind.File), new("safe", EntryKind.File)]);
        using var snapshot = MetadataOrderSnapshot.Capture(store, store.Count, "custom",
            (_, index, _) => index == 0 ? new MutableKey() : 7,
            new IndexMemoryBudget(), TestContext.Current.CancellationToken);
        Assert.Equal(1, snapshot.Coverage.Count);
        Assert.Equal(MetadataCapacity.UnsupportedPayload, snapshot.Coverage.Capacity);
        Assert.Null(snapshot.Key(0));
        Assert.Equal(7, snapshot.Key(1));
    }
    private sealed class MutableKey : IComparable { public int CompareTo(object? other) => 1; }
}
