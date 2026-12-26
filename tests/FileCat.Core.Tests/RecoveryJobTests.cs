using System.Buffers.Binary;
using FileCat.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;
using FileCat.Recovery;

namespace FileCat.Core.Tests;

/// <summary>F5 from a recovery location: an ordinary copy job that never passes lost bytes off as data.</summary>
public sealed class RecoveryJobTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ProviderRegistry _providers = new();
    private readonly RecoveryProvider _recovery = new();
    private readonly JobManager _jobs;

    public RecoveryJobTests()
    {
        _providers.Register(new LocalFileSystemProvider());
        _providers.Register(_recovery);
        _jobs = new JobManager(new IdentityAwareTestFiles(), _providers, Path.Combine(_dir.Path, "journal"));
    }

    public void Dispose()
    {
        _recovery.CloseAll();
        _dir.Dispose();
    }

    private sealed class Sink : IEnumerationSink
    {
        public List<EntryData> Entries { get; } = [];
        public List<string> Issues { get; } = [];
        public List<string> Progress { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries) => Entries.AddRange(entries.ToArray());
        public void ReportIssue(LocalizedText message) => Issues.Add(message);
        public void ReportProgress(string text) => Progress.Add(text);
    }

    private async Task<Sink> ListAsync(Location location)
    {
        var sink = new Sink();
        await _recovery.EnumerateAsync(location, sink, TestContext.Current.CancellationToken);
        return sink;
    }

    private static async Task<Job> WaitAsync(Job job)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!job.State.IsFinished())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Job still {job.State}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        return job;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disk_image_efs_protection_controls_recovery_drag_and_spool(bool encrypted)
    {
        if (encrypted && (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_TEST_EFS") != "1"))
            Assert.Skip("Requires the Windows EFS qualification fixture.");
        string image = Path.Combine(_dir.Path, "source.img");
        File.Copy(RecoveryFixtures.Image("fat16"), image);
        if (encrypted && OperatingSystem.IsWindows()) File.Encrypt(image);
        var files = new IdentityAwareTestFiles();
        _recovery.GetSourceIdentity = files.GetFileIdentity;
        _recovery.GetOpenedSourceIdentity = files.GetHandleIdentity;
        var location = RecoveryProvider.ForImage(image, 1).WithPath("docs");
        var row = (await ListAsync(location)).Entries.Single(e => e.Name == "report.txt");
        var item = _recovery.GetItemRef(location, row);
        var expected = RecoveryFixtures.Content("report.txt", 10000);
        using (var preview = _recovery.OpenContent(item)!)
        {
            var bytes = new byte[expected.Length];
            Assert.Equal(bytes.Length, preview.Read(0, bytes));
            Assert.Equal(expected, bytes);
        }

        string cache = Path.Combine(_dir.Path, "cache");
        string drag = Path.Combine(_dir.Path, "drag-root");
        string destination = _dir.Dir("destination");
        var archives = new ArchiveProvider(cache, _providers);
        var member = location.WithPath("docs/report.txt");
        var copied = await WaitAsync(_jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [item], Destination = Location.FileSystem(destination),
        }));

        if (encrypted)
        {
            Assert.Equal(JobState.Failed, copied.State);
            Assert.Contains("disk image uses Windows EFS", Assert.Single(copied.Issues).Message, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            var staged = DragStaging.Stage([item], _providers, files, drag, TestContext.Current.CancellationToken);
            Assert.Null(staged.Paths);
            Assert.Contains("disk image uses Windows EFS", staged.Refusal, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(drag, "*", SearchOption.AllDirectories));
            Assert.Contains("disk image uses Windows EFS", Assert.Throws<IOException>(() => archives.OpenSpool(member)).Message, StringComparison.Ordinal);
            Assert.False(Directory.Exists(cache));
            Assert.True(File.GetAttributes(image).HasFlag(FileAttributes.Encrypted));
        }
        else
        {
            Assert.Equal(JobState.Completed, copied.State);
            Assert.Equal(expected, File.ReadAllBytes(Path.Combine(destination, item.Name)));
            if (!FileCat.Core.State.WindowsTokenAuthority.IsHighIntegrity)
            {
                var staged = DragStaging.Stage([item], _providers, files, drag, TestContext.Current.CancellationToken);
                Assert.Null(staged.Refusal);
                var paths = Assert.IsAssignableFrom<IReadOnlyList<string>>(staged.Paths);
                Assert.Equal(expected, File.ReadAllBytes(Assert.Single(paths)));
                DragStaging.Discard(paths, drag);
                IUnprotectedContentOutput output = _recovery;
                output.RequireClearOutputSource(location, ContentOutputKind.DiskCache);
                using var source = output.OpenUnprotectedOutput(item, ContentOutputKind.DiskCache)!;
                var bytes = new byte[expected.Length];
                Assert.Equal(bytes.Length, source.Read(0, bytes));
                Assert.Equal(expected, bytes);
            }
        }
    }

    [Fact]
    public async Task A_recovery_output_reader_stops_when_its_open_disk_image_becomes_encrypted()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_TEST_EFS") != "1",
            "Requires the Windows EFS qualification fixture.");
        string image = Path.Combine(_dir.Path, "source.img");
        File.Copy(RecoveryFixtures.Image("fat16"), image);
        var files = new IdentityAwareTestFiles();
        _recovery.GetSourceIdentity = files.GetFileIdentity;
        _recovery.GetOpenedSourceIdentity = files.GetHandleIdentity;
        var location = RecoveryProvider.ForImage(image, 1).WithPath("docs");
        var row = Assert.Single((await ListAsync(location)).Entries, entry => entry.Name == "report.txt");
        var item = _recovery.GetItemRef(location, row);
        IUnprotectedContentOutput output = _recovery;
        using var reader = Assert.IsAssignableFrom<IContentSource>(
            output.OpenUnprotectedOutput(item, ContentOutputKind.Extraction, out var provenance));
        var observed = Assert.IsType<OutputEfsObservation>(provenance);
        var before = observed.Freeze();
        Assert.Equal(OutputEfsObservation.State.Clear, before.Protection);
        var contributor = Assert.Single(before.Contributors);

        byte[] buffer = new byte[512];
        Assert.Equal(buffer.Length, reader.Read(0, buffer));
        Assert.Equal(RecoveryFixtures.Content("report.txt", 10000)[..buffer.Length], buffer);

        File.Encrypt(image);
        Assert.True(File.GetAttributes(image).HasFlag(FileAttributes.Encrypted));
        Array.Fill(buffer, (byte)0xA5);
        var refused = Assert.Throws<IOException>(() => reader.Read(buffer.Length, buffer));
        Assert.Contains("disk image uses Windows EFS", refused.Message, StringComparison.Ordinal);
        Assert.All(buffer, value => Assert.Equal((byte)0xA5, value));
        var after = observed.Freeze();
        Assert.Equal(OutputEfsObservation.State.Encrypted, after.Protection);
        Assert.Equal(contributor, Assert.Single(after.Contributors));
    }

    [Fact]
    public async Task A_volume_without_deleted_items_says_so()
    {
        // A blank FAT12 floppy: a boot sector, two empty tables, and an empty root folder.
        var image = new byte[64 * 512];
        image[0] = 0xEB;
        image[1] = 0x3C;
        image[2] = 0x90;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(11), 512);
        image[13] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(14), 1);
        image[16] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(17), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(19), 64);
        image[21] = 0xF8;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(22), 1);
        image[510] = 0x55;
        image[511] = 0xAA;
        string path = Path.Combine(_dir.Path, "blank.img");
        File.WriteAllBytes(path, image);
        var rows = await ListAsync(RecoveryProvider.ForImage(path, 1));
        Assert.Empty(rows.Entries);
        Assert.StartsWith("No deleted items were found on this FAT12 volume.", Assert.Single(rows.Issues), StringComparison.Ordinal);
    }

    /// <summary>A scan opened from a folder goes to that folder, or as close to it as the scan goes.</summary>
    [Fact]
    public async Task The_closest_scanned_folder_to_where_the_user_was_is_found_letter_case_aside()
    {
        var root = RecoveryProvider.ForImage(RecoveryFixtures.Image("fat32"), 1);
        Assert.Null(_recovery.ClosestFolder(root, "docs")); // not scanned yet
        await ListAsync(root);
        Assert.Equal(root.WithPath("docs"), _recovery.ClosestFolder(root, "DOCS"));
        Assert.Equal(root.WithPath("docs"), _recovery.ClosestFolder(root, "docs/not here/deeper"));
        Assert.Equal(root.WithPath("photos"), _recovery.ClosestFolder(root, "photos/")); // a deleted folder, when no live one has the name
        Assert.Equal(root, _recovery.ClosestFolder(root, "nothing deleted here"));
        Assert.Equal(root, _recovery.ClosestFolder(root, ""));
    }

    [Fact]
    public async Task Row_details_come_with_the_parts_that_a_host_formats_and_escapes_itself()
    {
        // The desktop's text is the parts with " · " and the label as read; a terminal words the same parts itself and
        // escapes the label, the one part that comes from the image.
        var volume = Assert.Single((await ListAsync(RecoveryProvider.ForImage(RecoveryFixtures.Image("fat12")))).Entries);
        var tag = Assert.IsType<RecoveryVolumeTag>(volume.Tag);
        var facts = Assert.IsType<RecoveryVolumeFacts>(tag.Facts);
        Assert.Equal(tag.Details, facts.Describe());
        Assert.Equal("FIXTURE · 4.0 MiB · 9 deleted items", tag.DetailsText);
        Assert.Equal(("FIXTURE", 4L << 20, 9, false), (facts.Label, facts.Length, facts.Count, facts.WholeFileSystem));
        Assert.Equal((VolumeOrigin.Table, 0L, false), (facts.Origin, facts.Offset, facts.DamagedStart));

        var root = RecoveryProvider.ForImage(RecoveryFixtures.Image("fat32"), 1);
        var docs = Assert.Single((await ListAsync(root)).Entries, e => e.Name == "docs");
        var docsTag = Assert.IsType<RecoveryEntryTag>(docs.Tag);
        Assert.True(docsTag is { Live: true, State: null, DeletedInside: > 0 });
        Assert.Matches(@"^Holds \d+ deleted items?\.", docsTag.DetailsText);
        // A review root keeps the row's own details, so a review screen formats them as the listing does.
        Assert.Same(docs.Tag, _recovery.GetItemRef(root, docs).RecoveryDetails);
    }

    [Fact]
    public async Task A_partly_lost_file_names_its_zero_filled_ranges_and_its_folder_counts_it()
    {
        // FAT keeps no list of a deleted file's pieces: frag-a.bin's first 16 KiB come back, the other 24 KiB as zeros.
        var image = RecoveryFixtures.Image("fat12");
        var volume = Assert.Single((await ListAsync(RecoveryProvider.ForImage(image))).Entries);
        // frag-a.bin's gap is where FAT's one-run guess met other data: counted as incomplete, not partly lost.
        Assert.True(Assert.IsType<RecoveryVolumeTag>(volume.Tag).Inside.Incomplete >= 1);
        var root = RecoveryProvider.ForImage(image, 1);
        var rows = (await ListAsync(root)).Entries;
        var frag = Assert.IsType<RecoveryEntryTag>(Assert.Single(rows, e => e.Name == "frag-a.bin").Tag);
        Assert.Equal(RecoveryState.Partial, frag.State);
        Assert.Equal(new (long Offset, long Length)[] { (16384, 24576) }, frag.ZeroFilled);
        var tiny = Assert.IsType<RecoveryEntryTag>(Assert.Single(rows, e => e.Name == "tiny.txt").Tag);
        Assert.Empty(tiny.ZeroFilled);
        Assert.Null(tiny.Loss);
        Assert.Equal("FAT12", _recovery.FileSystemOf(root));
        // The loss as numbers, for a host's own words and sizes; the sentence says which it is (here: other data uses that
        // space now, nothing is unreadable), and the notes leave that sentence out.
        // FAT keeps no list of the pieces, so the run past the first cluster is a guess: what it runs into was not found,
        // and frag-a.bin's real second piece is intact in free space (the fixture writes it after frag-b and frag-c).
        Assert.Equal(new RecoveryLoss(24576, 40960, InUse: true, Unreadable: false, Guessed: true), frag.Loss);
        Assert.True(frag.RunGuessed);
        const string loss = "24.0 KiB of 40.0 KiB were not found: the one run FileCat reads continues into space other data uses now; " +
            "those bytes come back as zeros.";
        Assert.StartsWith(loss, frag.Reasons, StringComparison.Ordinal);
        Assert.Equal(loss + " " + frag.Notes, frag.Reasons);
        // A deleted folder counts what it holds, as a folder that still exists does; the desktop's text stays its own notes.
        var photos = Assert.IsType<RecoveryEntryTag>(Assert.Single(rows, e => e.Name == "photos").Tag);
        Assert.True(photos.DeletedFolder);
        Assert.Equal(2, photos.DeletedInside);
        Assert.DoesNotContain("Holds", photos.DetailsText, StringComparison.Ordinal);
        // Its one run is where its list of contents starts, in unallocated space.
        Assert.Equal(ExtentState.Free, Assert.Single(photos.Runs).State);
        // The display path's parts: the image, no volume for a one-volume image, then the folders inside it.
        var (source, volumeName, folders) = _recovery.GetDisplayParts(root.WithPath("old"));
        Assert.EndsWith("fat12.img", source, StringComparison.Ordinal);
        Assert.Null(volumeName);
        Assert.Equal(["old"], folders);
    }

    [Fact]
    public async Task A_disk_s_volumes_give_their_place_and_its_search_hint_counts_every_gap_it_reads()
    {
        var disk = RecoveryProvider.ForImage(RecoveryFixtures.Image("disk-mbr"));
        var rows = await ListAsync(disk);
        var facts = rows.Entries.Select(e => Assert.IsType<RecoveryVolumeTag>(e.Tag).Facts!).OrderBy(f => f.Offset).ToArray();
        Assert.Equal(2, facts.Length);
        Assert.Equal((1L << 20, 20L << 20, VolumeOrigin.Table, 1), (facts[0].Offset, facts[0].Length, facts[0].Origin, facts[0].Count));
        Assert.Equal(21L << 20, facts[1].Offset);
        // A 48 MiB disk with two 20 MiB partitions: the search reads the 1 MiB before the first and the 7 MiB after the last.
        Assert.Equal(new RecoveryProvider.DiskSearch(8L << 20, false), _recovery.DescribeDiskSearch(disk));
        Assert.Equal(2, _recovery.ItemCount(disk));
        Assert.Contains(rows.Issues, issue => issue.StartsWith("8.0 MiB of this disk is in no partition.", StringComparison.Ordinal));
        // A host words the hint itself; the provider gives it the numbers.
        var terminal = new RecoveryProvider { SearchHint = hint => LocalizedText.Rendered($"{hint.Kind} {hint.Bytes} {hint.Searched}") };
        try
        {
            var sink = new Sink();
            await terminal.EnumerateAsync(disk, sink, TestContext.Current.CancellationToken);
            Assert.Contains($"Disk {8L << 20} False", sink.Issues);
        }
        finally { terminal.CloseAll(); }
    }

    [Fact]
    public async Task Recovered_folders_and_files_arrive_whole_and_partial_ones_say_what_is_lost()
    {
        var root = RecoveryProvider.ForImage(RecoveryFixtures.Image("fat32"), 1);
        var rows = await ListAsync(root);
        var docs = Assert.Single(rows.Entries, e => e.Name == "docs" && e.Kind == EntryKind.Directory);
        // A folder that was not deleted says so, and why it is listed, rather than two blank cells.
        Assert.Equal("Not deleted", ((IDisplayDetails)docs.Tag!).KindText);
        Assert.Matches(@"^Holds \d+ deleted items?\.", ((IDisplayDetails)docs.Tag!).DetailsText);
        var photos = rows.Entries.Single(e => e.Name == "photos");
        Assert.Equal("Deleted folder", ((IDisplayDetails)photos.Tag!).KindText); // its items carry their own states
        var frag = rows.Entries.Single(e => e.Name == "frag-a.bin");
        Assert.Equal("Partly lost", ((IDisplayDetails)frag.Tag!).KindText);
        Assert.Contains("one continuous run", ((IDisplayDetails)frag.Tag!).DetailsText, StringComparison.Ordinal);

        var target = _dir.Dir("recovered");
        var job = await WaitAsync(_jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [_recovery.GetItemRef(root, photos), _recovery.GetItemRef(root, frag)],
            Destination = Location.FileSystem(target),
        }));
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Equal(RecoveryFixtures.Content("a.jpg", 70000), File.ReadAllBytes(Path.Combine(target, "photos", "a.jpg")));
        Assert.Equal(RecoveryFixtures.Content("b.jpg", 12345), File.ReadAllBytes(Path.Combine(target, "photos", "b.jpg")));
        var copied = File.ReadAllBytes(Path.Combine(target, "frag-a.bin"));
        Assert.Equal(RecoveryFixtures.Content("frag-a.bin", 16384), copied[..16384]);
        Assert.All(copied[16384..], b => Assert.Equal(0, b));
        var warning = Assert.Single(job.Issues);
        Assert.Equal("frag-a.bin", warning.Path);
        // "24.0 KiB of 40.0 KiB are lost (bytes 16,384–40,959) …", in the user's number format.
        Assert.StartsWith(PartialContent.Describe([(16384, 24576)], 40960), warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_whose_start_is_a_guess_is_recovered_with_a_warning_that_says_so()
    {
        // Windows erased half of its start, and nothing around it tells which place is right (ErasedFatStartTests).
        var image = new Fat32Image();
        var data = Fat32Image.Data(600, 6);
        image.Put(2, Fat32Image.Deleted("LONE    BIN", 0x10000 + 500, data));
        image.Put(0x10000 + 500, data);
        string path = Path.Combine(_dir.Path, "erased.img");
        image.Save(path);
        var root = RecoveryProvider.ForImage(path, 1);
        var row = (await ListAsync(root)).Entries.Single();
        Assert.Equal("Uncertain", ((IDisplayDetails)row.Tag!).KindText);
        Assert.False(row.Has(EntryFlags.Unavailable));

        var target = _dir.Dir("guessed");
        var job = await WaitAsync(_jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [_recovery.GetItemRef(root, row)], Destination = Location.FileSystem(target) }));
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(target, row.Name)));
        Assert.StartsWith(RecoveryNotes.UncertainStart.ToString(), Assert.Single(job.Issues).Message, StringComparison.Ordinal);

        // Dragging would hand the file over without that warning: it goes through F5.
        var (staged, refusal) = FileCat.Core.Operations.DragStaging.Stage([_recovery.GetItemRef(root, row)], _providers, new IdentityAwareTestFiles(), _dir.Dir("drag"), TestContext.Current.CancellationToken);
        Assert.Null(staged);
        Assert.Contains("is a guess", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Free_space_is_searched_when_asked_and_the_listing_says_how_far_it_got()
    {
        // ErasedFatStartTests.FarListing: a deleted folder whose listing goes on where nothing points.
        var image = new Fat32Image();
        uint folder = 0x10000 + 20_000, far = 120_000;
        image.Put(2, Fat32Image.Entry("BIG        ", 0x10, folder, 0, deleted: true));
        image.Folder(folder, 0, [.. Enumerable.Range(0, 14).Select(i => Fat32Image.Deleted($"F{i:D2}     BIN", folder + 1 + (uint)i, new byte[100]))]);
        var late = Fat32Image.Text(200, "late");
        image.Put(far, Fat32Image.Deleted("LATE    TXT", far + 1, late));
        image.Put(far + 1, late);
        string path = Path.Combine(_dir.Path, "far.img");
        image.Save(path);
        var root = RecoveryProvider.ForImage(path, 1);

        var quick = await ListAsync(root);
        Assert.Contains(quick.Issues, i => i.StartsWith("The list of contents of 1 deleted folder may go on", StringComparison.Ordinal));
        Assert.Empty(quick.Progress);
        var offer = _recovery.DescribeFreeSpaceSearch(root)!;
        Assert.Equal((1, false), (offer.OpenListings, offer.Searched));
        Assert.Null(_recovery.DescribeFreeSpaceSearch(RecoveryProvider.ForImage(path))); // the list of volumes: none chosen yet

        _recovery.SearchFreeSpace(root);
        var deep = await ListAsync(root);
        Assert.DoesNotContain(deep.Issues, i => i.StartsWith("The list", StringComparison.Ordinal));
        Assert.StartsWith("Searching free space: 0%", deep.Progress[0], StringComparison.Ordinal);
        Assert.StartsWith("Searching free space: 100%", deep.Progress[^1], StringComparison.Ordinal);
        Assert.True(_recovery.DescribeFreeSpaceSearch(root)!.Searched);
        // Nothing names the folder the far piece belongs to (it has no subfolder), so it is listed apart.
        Assert.Equal(["Orphans", "_IG"], deep.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
        var lost = root.WithPath("Orphans/Lost folder 1");
        Assert.Equal("_ATE.TXT", (await ListAsync(lost)).Entries.Single().Name);
    }

    [Fact]
    public void Search_progress_reads_as_a_share_and_a_time_left()
    {
        Assert.StartsWith("Searching free space: 25% (", RecoveryProvider.SearchProgress(256L << 20, 1L << 30, TimeSpan.FromSeconds(1)), StringComparison.Ordinal);
        Assert.EndsWith("about 3 minutes left", RecoveryProvider.SearchProgress(256L << 20, 1L << 30, TimeSpan.FromSeconds(60)), StringComparison.Ordinal);
        Assert.EndsWith("about 30 seconds left", RecoveryProvider.SearchProgress(512L << 20, 1L << 30, TimeSpan.FromSeconds(30)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Overwritten_items_are_listed_but_never_copied()
    {
        var root = RecoveryProvider.ForImage(RecoveryFixtures.Image("fat16"), 1);
        var old = root.WithPath("old");
        var row = (await ListAsync(old)).Entries.Single(e => e.Name == "overwritten.txt");
        Assert.True(row.Has(EntryFlags.Unavailable));
        Assert.Equal("Overwritten", ((IDisplayDetails)row.Tag!).KindText);
        var target = _dir.Dir("out");
        var job = await WaitAsync(_jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [_recovery.GetItemRef(old, row)], Destination = Location.FileSystem(target) }));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("overwritten", Assert.Single(job.Issues).Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Fact]
    public async Task A_drive_is_recovered_only_to_another_disk()
    {
        // A stand-in for a drive read through the administrator helper: the same engine, a different source.
        string stick = RecoveryFixtures.Image("fat16");
        const string device = @"\\?\Volume{12345678-1234-1234-1234-123456789abc}";
        var opened = new List<string>();
        _recovery.OpenDevice = (d, name, _) =>
        {
            opened.Add(d);
            return new ImageFileSource(stick);
        };
        bool sameDisk = true;
        _recovery.SharesDisk = (_, _) => sameDisk;
        var root = _recovery.ForDevice(device, "drive E: (STICK)", 1);
        Assert.Contains("drive E: (STICK) › deleted items", _recovery.GetDisplayPath(root), StringComparison.Ordinal);
        Assert.Equal(new Location(Schemes.Computer, string.Empty), _recovery.GetParent(root));
        var sink = await ListAsync(root.WithPath("docs"));
        Assert.Contains(sink.Issues, i => i.Contains("in use while FileCat reads it", StringComparison.Ordinal));
        var report = sink.Entries.Single(e => e.Name == "report.txt");

        var target = _dir.Dir("same-disk");
        var refused = await WaitAsync(_jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [_recovery.GetItemRef(root.WithPath("docs"), report)], Destination = Location.FileSystem(target) }));
        Assert.Equal(JobState.Failed, refused.State);
        Assert.Contains("same physical disk", Assert.Single(refused.Issues).Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));

        sameDisk = false;
        var copied = await WaitAsync(_jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [_recovery.GetItemRef(root.WithPath("docs"), report)], Destination = Location.FileSystem(target) }));
        Assert.Equal(JobState.Completed, copied.State);
        Assert.Equal(RecoveryFixtures.Content("report.txt", 10000), File.ReadAllBytes(Path.Combine(target, "report.txt")));

        // Reread scans again through the same session: no second approval for the same drive.
        _recovery.Forget(root);
        await ListAsync(root);
        Assert.Equal([device], opened);
        _recovery.CloseAll();
    }

    [Fact]
    public async Task A_drive_opens_only_as_the_user_chose_it()
    {
        // Release plan V09 (I09): a drive's scan is started from the drive, after its checks; a device location reached
        // otherwise (a bookmark, the folder history of an earlier session) opens nothing. A disk that took the chosen one's
        // name meanwhile (another stick plugged in under the same number) is refused by its size.
        string stick = RecoveryFixtures.Image("fat16");
        long size = new FileInfo(stick).Length;
        const string device = @"\\.\PhysicalDrive7";
        var opened = new List<string>();
        _recovery.OpenDevice = (d, _, _) =>
        {
            opened.Add(d);
            return new ImageFileSource(stick);
        };
        var unchosen = new Location(Schemes.Recovery, string.Empty, new Location(Schemes.Device, device));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ListAsync(unchosen));
        Assert.Empty(opened);

        var swapped = _recovery.ForDevice(device, "disk 7 (STICK)", length: size + 512);
        var error = await Assert.ThrowsAsync<IOException>(() => ListAsync(swapped));
        Assert.Contains("is not the disk that was chosen", error.Message, StringComparison.Ordinal);
        Assert.Equal([device], opened);

        var chosen = _recovery.ForDevice(device, "disk 7 (STICK)", length: size);
        Assert.Equal(["Volume 1"], (await ListAsync(chosen)).Entries.Select(e => e.Name));
        Assert.Equal([device, device], opened);
        _recovery.CloseAll();
    }

    [Fact]
    public async Task A_partitioned_disk_lists_its_volumes_and_nothing_changes_the_image()
    {
        var image = RecoveryFixtures.Image("disk-gpt");
        var before = File.ReadAllBytes(image);
        var volumes = await ListAsync(RecoveryProvider.ForImage(image));
        Assert.Equal(["Volume 1", "Volume 2"], volumes.Entries.Select(e => e.Name));
        Assert.Equal(["FAT16", "exFAT"], volumes.Entries.Select(e => ((IDisplayDetails)e.Tag!).KindText));
        var second = _recovery.GetChildLocation(RecoveryProvider.ForImage(image), volumes.Entries[1])!;
        Assert.Equal("2", second.Session);
        Assert.Equal("second.txt", Assert.Single((await ListAsync(second)).Entries).Name);
        Assert.Equal(RecoveryProvider.ForImage(image), _recovery.GetParent(second));
        Assert.Contains("deleted items", _recovery.GetDisplayPath(second), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(image));
        Assert.Equal(LocationCapabilities.Enumerate | LocationCapabilities.ReadContent, _recovery.GetCapabilities(second));
    }
}
