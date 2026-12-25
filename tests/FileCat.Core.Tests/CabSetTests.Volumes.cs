using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Tests;

namespace FileCat.Core.Tests;

// TESTS.md §4.3: what a listed set keeps open and reports (IVolumeStreams, IVolumeRediscovery, IArchiveLength), and the
// consumers Find and Test as far as the set was read.
public sealed partial class CabSetTests
{
    [Fact]
    public void A_set_at_its_entry_budget_is_listed_found_and_tested_as_far_as_it_was_read()
    {
        if (Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_SCALE") != "1")
            Assert.Skip("Set FILECAT_ARCHIVE_SCALE=1 for the set at its entry budget (TESTS.md §1.4).");
        // B:set-files-budget on disk: 16 cabinets of 65,535 file entries. Fifteen fit the index limit of 1,000,000; the
        // sixteenth would pass it, so the set stops before it.
        const int kept = 15, listed = kept * 65_535;
        var clock = Stopwatch.StartNew();
        var parts = Enumerable.Range(0, kept + 1)
            .Select(index => new CabTestBuilder.SetPart($"budget{index:D2}.cab", EmptyFiles(index, nameBytes: 8))).ToArray();
        byte[][] built = CabTestBuilder.BuildSet(7, parts);
        var expected = new HashSet<string>(StringComparer.Ordinal);
        for (int cabinet = 0; cabinet < kept; cabinet++)
            foreach (var entry in CabTestParser.Parse(built[cabinet]).Entries) Assert.True(expected.Add(entry.TextName));
        Assert.Equal(listed, expected.Count);
        using var holder = new CabProviderFixture(built[0], parts[0].Name);
        for (int index = 1; index < built.Length; index++) File.WriteAllBytes(holder.FileAt(parts[index].Name), built[index]);
        string warning = Texts.Incomplete(Reason.TooManyEntries, kept);

        // The listing through the provider holds the files of the fifteen cabinets kept and carries CAB-N-02.
        var sink = holder.List(holder.Root);
        Assert.Equal(listed, sink.Entries.Count);
        Assert.True(expected.SetEquals(sink.Entries.Select(entry => entry.Name)));
        Assert.Equal(warning, Assert.Single(sink.Issues));
        Assert.Empty(sink.Notes);
        holder.Archives.Release(holder.Path);

        // Find reports each of those files once, with the warning as its issue.
        var issues = new List<string>();
        var found = new ProviderArchiveMembers(holder.Providers).List(holder.Path, text => issues.Add(text.ToString()), Ct).Select(item => item.Name).ToList();
        Assert.Equal(listed, found.Count);
        Assert.True(expected.SetEquals(found));
        Assert.Equal(warning, Assert.Single(issues));
        holder.Archives.Release(holder.Path);

        // Test reads the same files (WP-R5).
        var report = holder.Archives.Test(holder.Path, null, Ct);
        Assert.Equal(listed, report.Files);
        TestContext.Current.SendDiagnosticMessage($"B:set-files-budget listed, found and tested in {clock.Elapsed.TotalSeconds:F1} s.");
    }

    [Fact]
    public void ArchiveLength_is_the_sum_of_the_cabinets_and_bounds_the_expansion_of_a_member()
    {
        // B:set-length: big.bin, 73,400,320 zero bytes in one LZX CAB folder that the two cabinets share.
        const long size = 73_400_320;
        byte[][] parts = CabFixtures.SetLength("set-length");
        var files = Parts("set-length", parts);
        using (var reader = Open(files, "set-length.1.cab"))
        {
            var member = Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal(("big.bin", size), (member.Path, member.Size));
            Assert.Equal(parts[0].LongLength + parts[1].LongLength, reader.ArchiveLength);
        }
        using (var reader = Open(files, "set-length.2.cab"))
        {
            Assert.Empty(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal(parts[1].LongLength, reader.ArchiveLength);
        }
        // big.bin is more than the provider's expansion limit (1,000) times the first cabinet, and under 700 times the set.
        Assert.True(size > ArchiveProvider.MaxExpansionRatio * parts[0].LongLength);
        Assert.True(size < 700 * (parts[0].LongLength + parts[1].LongLength));

        // Through the provider, on disk, big.bin reads completely: its limit is measured against the whole set.
        using var holder = new CabProviderFixture(parts[0], "set-length.1.cab");
        File.WriteAllBytes(holder.FileAt("set-length.2.cab"), parts[1]);
        var sink = holder.List(holder.Root);
        Assert.Equal(["big.bin"], sink.Entries.Select(entry => entry.Name));
        Assert.Empty(sink.Issues);
        Assert.Equal([Texts.Complete(2)], sink.Notes);
        var item = new ItemRef(holder.Root, "big.bin", EntryKind.File);
        using var content = ProgressiveContent.Sequential(ArchiveReadOperation.OpenContent(holder.Providers.For(holder.Root), item,
            new ArchiveReadOperation(Ct), null, out _)) ?? throw new InvalidDataException("No content for big.bin.");
        byte[] buffer = new byte[1 << 16];
        long read = 0;
        for (int count; (count = content.Read(read, buffer)) != 0; read += count)
            Assert.True(buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0) < 0);
        Assert.Equal(size, read);
    }

    [Fact]
    public void A_cabinet_replaced_or_added_after_listing_refuses_reuse_of_the_listing()
    {
        // M:SetMszip on disk. The reader: Rediscover gives the cabinets it holds in set order and opens no file; after a
        // held cabinet is replaced (by a copy of itself) or removed, or a missing one appears, it refuses.
        const string changed = "The set of archive volumes changed since its catalog was built.";
        foreach (string change in new[] { "replaced", "removed", "appeared" })
        {
            using var temp = new TempDir();
            string[] paths = Enumerable.Range(1, 4).Select(index => Path.Combine(temp.Path, Name("Mszip", index))).ToArray();
            for (int index = 0; index < paths.Length; index++)
                if (change != "appeared" || index != 2) File.Copy(CabFixtures.Committed(Name("Mszip", index + 1)), paths[index]);
            int opened = 0;
            using var reader = CabReader.Open(paths[0], (_, _) => opened++, Ct, allowCabSiblings: true);
            _ = reader.List(_ => { }, Ct).ToArray();
            string[] held = change == "appeared" ? paths[..2] : paths;
            Assert.Equal(held.Length, opened);
            Assert.Equal(held, reader.VolumePaths);
            Assert.Equal(held, reader.Rediscover());
            Assert.Equal(held, reader.Rediscover());
            switch (change)
            {
                case "replaced": Replace(paths[2]); break;
                case "removed": File.Delete(paths[3]); break;
                default: File.Copy(CabFixtures.Committed(Name("Mszip", 3)), paths[2]); break;
            }
            Assert.Equal(changed, Assert.Throws<IOException>(() => reader.Rediscover()).Message);
            Assert.Equal(held.Length, opened);
        }

        // The provider reuses a listing while the set is unchanged. After each change the listing it keeps can no longer
        // be reused (CanReuse and the checks of its volumes, as the provider makes them before a reuse), and the set is
        // listed anew.
        using var holder = new CabProviderFixture(File.ReadAllBytes(CabFixtures.Committed(Name("Mszip", 1))), Name("Mszip", 1));
        for (int index = 2; index <= 4; index++) File.Copy(CabFixtures.Committed(Name("Mszip", index)), holder.FileAt(Name("Mszip", index)));
        int volumes = 0;
        holder.Archives.GetOpenedSourceIdentity = handle =>
        {
            Interlocked.Increment(ref volumes);
            return holder.Files.GetHandleIdentity(handle);
        };
        var cache = (ConcurrentDictionary<string, ArchiveIndex>)typeof(ArchiveProvider)
            .GetField("_cache", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(holder.Archives)!;
        string[] all = Enumerable.Range(0, 10).Select(index => $"f{index:D2}.txt").ToArray();
        Listed(all, []);
        var kept = Assert.Single(cache.Values);
        Assert.True(CanReuse(kept));
        int opens = volumes;
        Assert.True(opens >= 4);
        Listed(all, []);
        Assert.Same(kept, Assert.Single(cache.Values));
        Assert.Equal(opens, volumes);

        Replace(holder.FileAt(Name("Mszip", 3)));
        Assert.False(CanReuse(kept));
        Listed(all, []);
        Assert.True(volumes > opens, "A replaced cabinet of the set did not refuse the reuse of its listing.");
        kept = Assert.Single(cache.Values);
        Assert.True(CanReuse(kept));
        opens = volumes;
        File.Delete(holder.FileAt(Name("Mszip", 4)));
        Assert.False(CanReuse(kept));
        Listed(all[..8], [Texts.Incomplete(Reason.NotFound(Name("Mszip", 4)), 3)]);
        Assert.True(volumes > opens, "A removed cabinet of the set did not refuse the reuse of its listing.");
        kept = Assert.Single(cache.Values);
        Assert.True(CanReuse(kept));
        opens = volumes;
        File.Copy(CabFixtures.Committed(Name("Mszip", 4)), holder.FileAt(Name("Mszip", 4)));
        Assert.False(CanReuse(kept));
        Listed(all, []);
        Assert.True(volumes > opens, "A cabinet that appeared did not refuse the reuse of the incomplete listing.");
        opens = volumes;
        Listed(all, []);
        Assert.Equal(opens, volumes);

        void Listed(string[] names, string[] issues)
        {
            var sink = holder.List(holder.Root);
            Assert.Equal(names, sink.Entries.Select(entry => entry.Name));
            Assert.Equal(issues, sink.Issues);
            Assert.Equal(issues.Length == 0 ? [Texts.Complete(4)] : [], sink.Notes);
        }

        // What ArchiveProvider.GetIndex asks of a kept listing before it reuses it.
        static bool CanReuse(ArchiveIndex index)
        {
            if (!index.CanReuse) return false;
            try
            {
                index.VerifySource();
                index.VerifyVolumePaths();
                return true;
            }
            catch (IOException) { return false; }
        }

        // A different file under the same name, with the same bytes.
        static void Replace(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            File.Delete(path);
            File.WriteAllBytes(path, bytes);
        }
    }

    [Fact]
    public void Every_cabinet_of_a_listed_set_stays_open_and_is_reported_as_a_volume()
    {
        // M:SetLzx in memory: one path per cabinet in set order; streams that are not FileStreams are not reported.
        using (var reader = Open(Committed("Lzx"), Name("Lzx", 1)))
        {
            Assert.Equal(10, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            Assert.Equal(Enumerable.Range(1, 4).Select(index => Fake(Name("Lzx", index))), reader.VolumePaths);
            Assert.Empty(reader.VolumeStreams);
        }

        // On disk: one FileStream per cabinet in the same order, open while the reader is, also after every file was read.
        using var temp = new TempDir();
        string[] paths = Enumerable.Range(1, 4).Select(index => Path.Combine(temp.Path, Name("Lzx", index))).ToArray();
        for (int index = 0; index < paths.Length; index++) File.Copy(CabFixtures.Committed(Name("Lzx", index + 1)), paths[index]);
        var identities = new IdentityAwareTestFiles();
        IReadOnlyList<FileStream> streams;
        using (var reader = CabReader.Open(paths[0], verifyOpened: null, Ct, allowCabSiblings: true))
        {
            int members = reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count();
            for (int index = 0; index < members; index++) _ = Read(reader, index);
            Assert.Equal(paths, reader.VolumePaths);
            streams = reader.VolumeStreams;
            Assert.Equal(paths.Length, streams.Count);
            for (int index = 0; index < paths.Length; index++)
            {
                Assert.True(streams[index].CanRead);
                Assert.Equal(new FileInfo(paths[index]).Length, streams[index].Length);
                string? identity = identities.GetHandleIdentity(streams[index].SafeFileHandle);
                Assert.NotNull(identity);
                Assert.Equal(identities.GetFileIdentity(paths[index]), identity);
            }
            Assert.Equal(paths, reader.Rediscover());
        }
        Assert.All(streams, stream => Assert.False(stream.CanRead));
    }

    [Fact]
    public void Find_over_an_incomplete_set_reports_the_listed_names_with_its_warning()
    {
        // M:SetMszip without its third cabinet, on disk.
        using var holder = new CabProviderFixture(File.ReadAllBytes(CabFixtures.Committed(Name("Mszip", 1))), Name("Mszip", 1));
        foreach (int index in new[] { 2, 4 })
            File.Copy(CabFixtures.Committed(Name("Mszip", index)), holder.FileAt(Name("Mszip", index)));
        var find = new ProviderArchiveMembers(holder.Providers);

        // The first cabinet reports the names it lists, f00 to f07, and CAB-N-02 as the one issue.
        var issues = new List<string>();
        Assert.Equal(Enumerable.Range(0, 8).Select(index => $"f{index:D2}.txt"),
            find.List(holder.Path, text => issues.Add(text.ToString()), Ct).Select(item => item.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Texts.Incomplete(Reason.NotFound(Name("Mszip", 3)), 2), Assert.Single(issues));

        // The second cabinet lists nothing, and its note does not reach Find.
        issues.Clear();
        Assert.Empty(find.List(holder.FileAt(Name("Mszip", 2)), text => issues.Add(text.ToString()), Ct));
        Assert.Empty(issues);

        // The fourth cabinet, which no cabinet found here leads to, lists itself with its own warning.
        issues.Clear();
        Assert.Equal(["f07.txt", "f08.txt", "f09.txt"],
            find.List(holder.FileAt(Name("Mszip", 4)), text => issues.Add(text.ToString()), Ct).Select(item => item.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Texts.Incomplete(Reason.NoLeadBack, 1), Assert.Single(issues));
    }
    [Fact]
    public void A_set_resolves_with_the_fallbacks_of_volumes_without_128_bit_file_IDs()
    {
        // FAT32, exFAT and UDF give no 128-bit file IDs and list none (CABR-Q2): FileCat then takes the 64-bit file index,
        // the listing with 64-bit IDs and, where there is no change time, the last-write time. The same fallbacks, forced
        // on this volume, find the whole set and read every file as the ordinary lookup does.
        string folder = Path.Combine(Path.GetTempPath(), "filecat-cab-fallbacks", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            for (int part = 1; part <= 4; part++)
                File.Copy(CabFixtures.Committed($"FileCat.CabSet.Mszip.{part}.cab"), Path.Combine(folder, $"FileCat.CabSet.Mszip.{part}.cab"));
            string first = Path.Combine(folder, "FileCat.CabSet.Mszip.1.cab");
            using var ordinary = CabReader.Open(first, verifyOpened: null, Ct, allowCabSiblings: true);
            using var fallback = CabReader.Open(first, verifyOpened: null, Ct, allowCabSiblings: true, volumeFallbacks: true);
            var warnings = new List<string>();
            var members = fallback.List(warning => warnings.Add(warning), Ct).ToArray();
            Assert.Empty(warnings);
            Assert.Null(fallback.IncompleteReason);
            Assert.Equal(ordinary.VolumePaths, fallback.VolumePaths);
            Assert.Equal(ordinary.List(_ => { }, Ct).Select(member => member.Path), members.Select(member => member.Path));
            for (int i = 0; i < members.Length; i++)
            {
                using var expected = new MemoryStream();
                using var actual = new MemoryStream();
                using (var content = ordinary.Open(i, Ct)) content.CopyTo(expected);
                using (var content = fallback.Open(i, Ct)) content.CopyTo(actual);
                Assert.Equal(expected.ToArray(), actual.ToArray());
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
