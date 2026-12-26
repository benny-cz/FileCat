using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class WorkingSetTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string StateFile => AppPaths.Resolve(dataRoot: _dir.Path).WorkingSetsFile;

    private (ResultSetProvider Provider, WorkingSets Sets) Open(IFileSystemOperations? files = null)
    {
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var provider = new ResultSetProvider(providers, files ?? new PortableFileOperations());
        providers.Register(provider);
        return (provider, new WorkingSets(StateFile, provider));
    }

    private sealed class Sink(List<EntryData> list) : IEnumerationSink
    {
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (var e in entries) list.Add(e);
        }

        public void ReportIssue(LocalizedText message) { }
    }

    private static async Task<List<EntryData>> List(ResultSetProvider provider, Location location)
    {
        var list = new List<EntryData>();
        await provider.EnumerateAsync(location, new Sink(list), TestContext.Current.CancellationToken);
        return list;
    }

    [Fact]
    public async Task Refreshed_working_set_row_retains_the_collected_metadata_for_transfer_review()
    {
        string path = _dir.File("changed.bin", "old");
        long collectedTime = File.GetLastWriteTimeUtc(path).Ticks;
        var (provider, sets) = Open();
        using (sets)
        {
            var set = sets.Create("Changed source");
            sets.Add(set, [new ItemRef(Location.FileSystem(_dir.Path), "changed.bin", EntryKind.File, 3, collectedTime)]);
            File.WriteAllText(path, "new bytes");
            var location = ResultSetProvider.LocationOf(set);
            var row = Assert.Single(await List(provider, location));
            Assert.Equal(9, row.Size); // The panel shows the current length.
            var selected = provider.GetItemRef(location, row);
            Assert.Equal(3, selected.Size); // The transfer still validates the collected reference.
            Assert.Equal(collectedTime, selected.Modified);
            Assert.False(SourcePathReview.MatchesSelectionMetadata(selected, new PortableFileOperations()));
        }
    }

    [Fact]
    public void Separate_sessions_merge_new_sets_by_id_without_replacing_either_list()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        var (_, first) = Open();
        var (_, second) = Open();
        using (first)
        using (second)
        {
            first.Create("From first session");
            first.Flush();
            second.Create("From second session");
            second.Flush();

            var retained = JsonFileStore.Load(StateFile, StateJsonContext.Default.WorkingSetState,
                WorkingSetState.CurrentSchema, () => new WorkingSetState(), out _);
            Assert.Equal(["From first session", "From second session"],
                retained.Sets.Select(set => set.Name).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Same_set_conflicts_but_an_unrelated_change_keeps_its_unknown_record_fields()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        _ = StateFile;
        File.WriteAllText(StateFile, """
            { "SchemaVersion": 1, "Sets": [
                { "Id": "seed", "Name": "Seed", "Items": [], "FutureField": { "Keep": true } }
            ] }
            """);
        var (_, first) = Open();
        var (_, second) = Open();
        using (first)
        using (second)
        {
            var failures = new List<Exception>();
            second.SaveFailed += failures.Add;
            first.Rename(Assert.Single(first.All), "First name");
            first.Flush();
            second.Rename(Assert.Single(second.All), "Second name");
            second.Flush();
            Assert.Contains("seed", Assert.Single(failures).Message);
            Assert.Equal("First name", Assert.Single(JsonFileStore.Load(StateFile,
                StateJsonContext.Default.WorkingSetState, WorkingSetState.CurrentSchema,
                () => new WorkingSetState(), out _).Sets).Name);
        }
        Assert.Contains("\"Keep\": true", File.ReadAllText(StateFile));
    }

    [Fact]
    public void Deleting_a_set_conflicts_with_a_peer_edit_to_that_set()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        var (_, seed) = Open();
        seed.Create("Keep or remove");
        seed.Flush();
        seed.Dispose();
        var (_, first) = Open();
        var (_, second) = Open();
        using (first)
        using (second)
        {
            var failures = new List<Exception>();
            second.SaveFailed += failures.Add;
            Assert.Equal(1, first.Delete(first.All));
            first.Flush();
            second.Rename(Assert.Single(second.All), "Peer edit");
            second.Flush();
            Assert.Single(failures);
            Assert.Empty(JsonFileStore.Load(StateFile, StateJsonContext.Default.WorkingSetState,
                WorkingSetState.CurrentSchema, () => new WorkingSetState(), out _).Sets);
        }
    }

    [Fact]
    public async Task A_working_set_keeps_references_across_sessions_and_never_touches_the_items()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        var a = _dir.File(Path.Combine("one", "a.txt"), "alpha");
        var b = _dir.File(Path.Combine("two", "b.txt"), "beta");
        var (provider, sets) = Open();
        var release = sets.Create("Release notes");
        Assert.Equal(2, sets.Add(release, [ItemRef.ForFileSystemPath(a, EntryKind.File), ItemRef.ForFileSystemPath(b, EntryKind.File)]));
        Assert.Equal(0, sets.Add(release, [ItemRef.ForFileSystemPath(a, EntryKind.File)])); // already a member
        Assert.Equal("A working set with this name already exists.", sets.ValidateName("release NOTES"));
        Assert.Equal("Working set", sets.SuggestName());
        sets.Dispose(); // saves

        (provider, sets) = Open();
        var loaded = Assert.Single(sets.All);
        Assert.Equal("Release notes", loaded.Title);
        var location = ResultSetProvider.LocationOf(loaded);
        Assert.True(ResultSetProvider.IsWorkingSet(location));
        Assert.Equal(ResultSetProvider.WorkingSetList, provider.GetParent(location));
        var entries = await List(provider, location);
        Assert.Equal(["a.txt", "b.txt"], entries.Select(e => e.Name).Order());
        // Each member shows where it is; copying it keeps no relative folder.
        var tag = Assert.IsType<ResultTag>(entries.First(e => e.Name == "a.txt").Tag);
        Assert.Equal(Path.GetDirectoryName(a), tag.Folder);
        Assert.Equal(string.Empty, provider.GetItemRef(location, entries[0]).RelativeFolder);

        // The list of sets is a location of its own.
        var list = await List(provider, ResultSetProvider.WorkingSetList);
        var row = Assert.Single(list);
        Assert.Equal(("Release notes", "2 items"), (row.Name, ((WorkingSetTag)row.Tag!).DetailsText));
        Assert.Equal(location, provider.GetChildLocation(ResultSetProvider.WorkingSetList, row));

        // Removing members and deleting the set forget references only.
        Assert.Equal(1, provider.Remove(location, [provider.GetItemRef(location, entries.First(e => e.Name == "a.txt"))]));
        Assert.Equal(1, sets.Delete([loaded]));
        sets.Dispose();
        Assert.True(File.Exists(a) && File.Exists(b));
        (_, sets) = Open();
        Assert.Empty(sets.All);
        sets.Dispose();
    }

    [Fact]
    public async Task Vanished_and_renamed_members_are_shown_as_unavailable_or_followed()
    {
        var a = _dir.File("report.txt", "r");
        var (provider, sets) = Open();
        var set = sets.Create("Reports");
        sets.Add(set, [ItemRef.ForFileSystemPath(a, EntryKind.File)]);
        var location = ResultSetProvider.LocationOf(set);
        File.Move(a, Path.Combine(_dir.Path, "report-final.txt"));
        var entry = Assert.Single(await List(provider, location));
        Assert.True(entry.Flags.HasFlag(EntryFlags.Unavailable));

        var old = provider.GetItemRef(location, entry);
        Assert.True(set.Replace(old, new ItemRef(old.Parent, "report-final.txt", EntryKind.File)));
        entry = Assert.Single(await List(provider, location));
        Assert.Equal("report-final.txt", entry.Name);
        Assert.False(entry.Flags.HasFlag(EntryFlags.Unavailable));
        sets.Dispose();
    }

    [Fact]
    public async Task A_captured_reparse_tag_remains_a_session_hint_while_the_observed_metadata_agrees()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        string source = Path.Join(_dir.Path, "link");
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var observed = new FileSystemItemInfo(source, false, true, 12, time, time, FileAttributes.ReparsePoint);
        var files = new ObservedFiles(observed);
        var (provider, sets) = Open(files);
        using (sets)
        {
            var original = new EntryData("link", EntryKind.File, 12, time.Ticks)
            {
                Attributes = (uint)FileAttributes.ReparsePoint,
                NativeReparseTag = ReparseLinks.SymbolicLinkTag,
            };
            var result = provider.Create("Matches", "Fixture");
            result.Add(ItemRef.FromEntry(Location.FileSystem(_dir.Path), original), "folder");
            var resultLocation = ResultSetProvider.LocationOf(result);
            var resultEntry = Assert.Single(await List(provider, resultLocation));
            var provenance = Assert.IsType<ResultTag>(resultEntry.Tag);
            Assert.Equal("folder", provenance.RelativeFolder);
            var captured = provider.GetItemRef(resultLocation, resultEntry);
            Assert.Equal(ReparseLinks.SymbolicLinkTag, captured.NativeReparseTag);
            Assert.Equal(1, files.Reads);

            var set = sets.Create("Links");
            var analysisMember = new ItemRef(new Location(Schemes.AnalysisFolder, "captured"), "link", EntryKind.File);
            Assert.Equal(1, sets.Add(set, [analysisMember, captured]));
            var location = ResultSetProvider.LocationOf(set);
            Assert.Equal(ReparseLinks.SymbolicLinkTag, Assert.Single(await List(provider, location)).NativeReparseTag);
            Assert.Equal(2, files.Reads);

            files.Current = observed with { ModifiedUtc = time.AddSeconds(1) };
            Assert.Equal(0u, Assert.Single(await List(provider, location)).NativeReparseTag);
            files.Current = observed with { Attributes = FileAttributes.Normal, IsLink = false };
            Assert.Equal(0u, Assert.Single(await List(provider, location)).NativeReparseTag);
            files.Current = null;
            var missing = Assert.Single(await List(provider, location));
            Assert.Equal(0u, missing.NativeReparseTag);
            Assert.Equal(EntryFlags.Unavailable, missing.Flags);
        }

        files.Current = observed;
        (provider, sets) = Open(files);
        using (sets)
        {
            var location = ResultSetProvider.LocationOf(Assert.Single(sets.All));
            Assert.Equal(0u, Assert.Single(await List(provider, location)).NativeReparseTag);
        }
    }

    private sealed class ObservedFiles(FileSystemItemInfo observed) : PortableFileOperations
    {
        private readonly string _path = observed.Path;
        public FileSystemItemInfo? Current { get; set; } = observed;
        public int Reads { get; private set; }

        public override FileSystemItemInfo? TryGetInfo(string path)
        {
            Assert.Equal(_path, path);
            Reads++;
            return Current;
        }
    }

    [Fact]
    public void A_damaged_file_keeps_what_it_can_and_a_newer_one_is_never_overwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
        var parent = Location.FileSystem(_dir.Path).Serialize();
        File.WriteAllText(StateFile, $$"""
            {
              "SchemaVersion": 1,
              "Sets": [
                { "Id": "a1", "Name": "Dup", "Items": [ { "Parent": {{parent}}, "Name": "x.txt", "Kind": "File" }, { "Name": "no-parent.txt", "Kind": "File" } ] },
                { "Id": "a2", "Name": "dup\u0007", "Items": [] },
                { "Id": "a1", "Name": "Same id again", "Items": [] },
                { "Id": "", "Name": "No id", "Items": [] }
              ]
            }
            """);
        var (_, sets) = Open();
        Assert.Equal(["Dup", "dup (2)"], sets.All.Select(s => s.Title));
        Assert.Equal(1, sets.All[0].Count);
        sets.Dispose();

        File.WriteAllText(StateFile, """{ "SchemaVersion": 99, "Sets": [ { "Id": "z", "Name": "From the future", "Items": [] } ] }""");
        (_, sets) = Open();
        Assert.True(sets.IsReadOnly);
        sets.Create("Local only");
        sets.Dispose();
        Assert.Contains("From the future", File.ReadAllText(StateFile));
        Assert.DoesNotContain("Local only", File.ReadAllText(StateFile));

        File.WriteAllText(StateFile, "{ not json");
        (_, sets) = Open();
        Assert.Equal(StateLoadStatus.CorruptUsingDefaults, sets.Status);
        Assert.Empty(sets.All);
        sets.Dispose();
        Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(StateFile)!, "working-sets.json.corrupt-*"));
    }

    [Fact]
    public void Names_are_validated_and_sets_stop_at_their_limit()
    {
        var (_, sets) = Open();
        Assert.Equal("The name cannot be empty.", sets.ValidateName("   "));
        Assert.NotNull(sets.ValidateName(new string('n', WorkingSets.MaxNameLength + 1)));
        Assert.NotNull(sets.ValidateName("tab\there"));
        Assert.Throws<ArgumentException>(() => sets.Create(""));
        var set = sets.Create("Big");
        var parent = Location.FileSystem(_dir.Path);
        int added = sets.Add(set, Enumerable.Range(0, WorkingSets.MaxMembers + 5).Select(i => new ItemRef(parent, $"f{i}", EntryKind.File)));
        Assert.Equal(WorkingSets.MaxMembers, added);
        // Sets are never members of sets.
        Assert.Equal(0, sets.Add(sets.Create("Other"), [new ItemRef(ResultSetProvider.WorkingSetList, "Big", EntryKind.Directory)]));
        sets.Dispose();
    }
}
