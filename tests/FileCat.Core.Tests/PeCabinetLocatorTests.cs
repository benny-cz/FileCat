using FileCat.Archives.Cab;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class PeCabinetLocatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_cabinet_in_an_RCDATA_resource_is_found_with_name_range_and_details()
    {
        byte[] cab = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(resourceCabinet: cab);
        var source = new PeTestBuilder.Source(image.Bytes);
        var found = PeCabinetLocator.Find(source, new HostBudget(source.Length), Ct);
        Assert.False(found.Cut);
        Assert.Equal((image.ResourceAt, cab.Length, "RCDATA-CABINET-1033.cab",
            "Resource RCDATA/CABINET, language 1033"), Shown(Assert.Single(found.Cabinets)));
    }

    [Fact]
    public void Names_follow_the_table_of_EMBEDDED_2_2()
    {
        byte[] cab = CabFixtures.B0().Build();
        var numericName = PeTestBuilder.Build(resourceCabinet: cab, resourceNameId: 7);
        Assert.Equal("RCDATA-#7-1033.cab", Assert.Single(Find(numericName).Cabinets).Name);
        var numericType = PeTestBuilder.Build(resourceCabinet: cab, resourceType: 23);
        Assert.Equal("TYPE23-CABINET-1033.cab", Assert.Single(Find(numericType).Cabinets).Name);
        var namedType = PeTestBuilder.Build(resourceCabinet: cab, namedType: "X Y", resourceName: "A B/C");
        Assert.Equal("X_Y-A_B_C-1033.cab", Assert.Single(Find(namedType).Cabinets).Name);
        var longName = PeTestBuilder.Build(resourceCabinet: cab, resourceName: new string('a', 80));
        Assert.Equal($"RCDATA-{new string('a', 64)}-1033.cab", Assert.Single(Find(longName).Cabinets).Name);
    }

    [Fact]
    public void A_range_that_an_earlier_resource_already_had_is_skipped()
    {
        var image = PeTestBuilder.Build(resourceCabinet: CabFixtures.B0().Build(), resourceCopies: 100);
        var budget = new HostBudget(image.Bytes.Length);
        for (int i = 0; i < HostBudget.MaxCandidates - 1; i++) Assert.True(budget.TryCandidate());
        var found = PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), budget, Ct);
        Assert.Single(found.Cabinets);
        Assert.False(found.Cut);
    }

    [Fact]
    public void Resource_loops_and_huge_counts_end_within_25000_entries()
    {
        var image = PeTestBuilder.Build(resourceCabinet: CabFixtures.B0().Build(), resourceCopies: 65_535);
        var found = Find(image);
        Assert.Single(found.Cabinets);
        Assert.True(found.Cut);
        image = PeTestBuilder.Build(resourceCabinet: CabFixtures.B0().Build());
        PeTestBuilder.U32(image.Bytes, 0x200 + 20, 0x8000_0000);
        Assert.Empty(Find(image).Cabinets);
    }

    [Fact]
    public void A_resource_walk_cut_at_its_entry_limit_still_scans_the_overlay()
    {
        byte[] cab = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(resourceCabinet: cab, resourceCopies: 65_535, overlay: cab);
        var found = Find(image);
        Assert.True(found.Cut);
        Assert.Equal(2, found.Cabinets.Count);
        Assert.Equal("RCDATA-CABINET-1033.cab", found.Cabinets[0].Name);
        Assert.StartsWith("overlay-", found.Cabinets[1].Name, StringComparison.Ordinal);
        Assert.Equal(cab.Length, found.Cabinets[1].Length);
    }

    [Fact]
    public void A_candidate_must_parse_inside_its_own_range()
    {
        byte[] cab = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(resourceCabinet: cab);
        PeTestBuilder.U32(image.Bytes, 0x200 + 76, 40);
        Assert.Empty(Find(image).Cabinets);
        image = PeTestBuilder.Build(resourceCabinet: cab);
        PeTestBuilder.U32(image.Bytes, 0x200 + 72, 0x1000 + 4096);
        Assert.Empty(Find(image).Cabinets);
        image = PeTestBuilder.Build(resourceCabinet: CabFixtures.TableCut());
        Assert.Empty(Find(image).Cabinets);
    }

    [Fact]
    public void Candidates_count_against_the_shared_budget()
    {
        byte[] decoy = new byte[36];
        "MSCF"u8.CopyTo(decoy);
        decoy[24] = 3;
        decoy[25] = 1;
        PeTestBuilder.U32(decoy, 8, 36);
        byte[] overlay = [.. Enumerable.Range(0, HostBudget.MaxCandidates + 1).SelectMany(_ => decoy),
            .. CabFixtures.B0().Build()];
        var image = PeTestBuilder.Build(overlay: overlay);
        var budget = new HostBudget(image.Bytes.Length);
        var found = PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), budget, Ct);
        Assert.Empty(found.Cabinets);
        Assert.True(found.Cut);
        Assert.True(budget.Exhausted);
    }

    [Fact]
    public void Reads_count_against_the_shared_budget()
    {
        var image = PeTestBuilder.Build(resourceCabinet: CabFixtures.B0().Build());
        var budget = new HostBudget(image.Bytes.Length);
        Assert.True(budget.TryRead(budget.MaxReadBytes - 100));
        var found = PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), budget, Ct);
        Assert.Empty(found.Cabinets);
        Assert.True(found.Cut);
        Assert.True(budget.Exhausted);
    }

    [Fact]
    public void Candidates_and_reads_count_against_the_budget()
    {
        byte[] cabinet = CabFixtures.B0().Build();

        // H:pe-candidates: 4,097 decoys that pass LooksLikeCabinet (MSCF, version 1.3, coffFiles 0), then B0.
        byte[] decoy = new byte[36];
        "MSCF"u8.CopyTo(decoy);
        decoy[24] = 3;
        decoy[25] = 1;
        PeTestBuilder.U32(decoy, 8, 36);
        Assert.True(CabHeader.LooksLikeCabinet(decoy.AsSpan(0, 26)));
        var decoys = PeTestBuilder.Build(overlay:
            [.. Enumerable.Range(0, HostBudget.MaxCandidates + 1).SelectMany(_ => decoy), .. cabinet]);
        var budget = new HostBudget(decoys.Bytes.Length);
        var found = PeCabinetLocator.Find(new PeTestBuilder.Source(decoys.Bytes), budget, Ct);
        Assert.Empty(found.Cabinets);
        Assert.True(found.Cut);
        Assert.False(budget.TryCandidate());
        // The same cabinet after 4,095 decoys is found: the 4,096th candidate is still allowed.
        var fewer = PeTestBuilder.Build(overlay:
            [.. Enumerable.Range(0, HostBudget.MaxCandidates - 1).SelectMany(_ => decoy), .. cabinet]);
        found = Find(fewer);
        Assert.False(found.Cut);
        Assert.Equal(fewer.OverlayAt + (HostBudget.MaxCandidates - 1) * 36L, Assert.Single(found.Cabinets).Offset);

        // H:pe-read-budget: one cabinet image whose file table of 60,000 entries fills 1 MiB and whose last entry has
        // no NUL, 100 resources that start at that image with sizes that differ by one byte, then B0 in a later one.
        byte[] image = CostlyTables();
        var entries = Enumerable.Range(0, 100).Select(i => (0, image.Length - i)).Append((image.Length, cabinet.Length)).ToArray();
        var costly = PeTestBuilder.BuildResources([.. image, .. cabinet], entries);
        Assert.InRange(costly.Bytes.Length, 1_100_000, 1_300_000);
        var reads = new HostBudget(costly.Bytes.Length);
        Assert.Equal(HostBudget.MinimumReadBytes, reads.MaxReadBytes);
        found = PeCabinetLocator.Find(new PeTestBuilder.Source(costly.Bytes), reads, Ct);
        Assert.Empty(found.Cabinets);
        Assert.True(found.Cut);
        Assert.True(reads.Exhausted);
        Assert.False(reads.TryRead(64 << 10)); // less than one 64 KiB read of the candidate tables was left
        Assert.True(reads.TryCandidate()); // the reads, not the candidates, stopped the search
        // Control: with the costly tables only twice, the later resource's cabinet is found.
        var cheap = PeTestBuilder.BuildResources([.. image, .. cabinet],
            [entries[0], entries[1], entries[^1]]);
        found = Find(cheap);
        Assert.False(found.Cut);
        Assert.Equal((cheap.ResourceAt + image.Length, cabinet.Length, "RCDATA-CABINET-1035.cab",
            "Resource RCDATA/CABINET, language 1035"), Shown(Assert.Single(found.Cabinets)));
    }

    /// <summary>
    /// The cabinet image of <c>H:pe-read-budget</c>: a header for one CAB folder without data blocks and 60,000 file
    /// entries (1 MiB of file table) whose last name runs to the end of the image without a NUL.
    /// </summary>
    private static byte[] CostlyTables()
    {
        const int files = 60_000, lastName = 200;
        int length = 36 + 8 + (files - 1) * 18 + 16 + lastName;
        byte[] image = new byte[length];
        "MSCF"u8.CopyTo(image);
        PeTestBuilder.U32(image, 8, (uint)(length - 100)); // within every one of the 100 ranges
        PeTestBuilder.U32(image, 16, 44);
        image[24] = 3;
        image[25] = 1;
        PeTestBuilder.U16(image, 26, 1);
        PeTestBuilder.U16(image, 28, files);
        PeTestBuilder.U32(image, 36, 44); // the CAB folder's data offset; it has no data block
        for (int i = 0, at = 44; i < files; i++)
        {
            PeTestBuilder.U16(image, at + 14, 0x20);
            if (i < files - 1)
            {
                image[at + 16] = (byte)'a';
                at += 18;
            }
            else image.AsSpan(at + 16, lastName).Fill((byte)'z');
        }
        Assert.True(CabHeader.LooksLikeCabinet(image.AsSpan(0, 26)));
        Assert.InRange(length - 44, 1_000_000, 1_100_000);
        return image;
    }

    [Fact]
    public void Cancellation_is_checked_before_host_reads()
    {
        var image = PeTestBuilder.Build(resourceCabinet: CabFixtures.B0().Build());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes),
            new HostBudget(image.Bytes.Length), cts.Token));
    }

    private sealed class CancelAfterRead(byte[] bytes, CancellationTokenSource cancellation,
        Func<long, int, bool> trigger) : ICabSource
    {
        public long Length => bytes.Length;
        public bool Triggered { get; private set; }
        public int ReadsAfterCancellation { get; private set; }

        public void ReadExactly(long offset, Span<byte> buffer)
        {
            if (cancellation.IsCancellationRequested) ReadsAfterCancellation++;
            bytes.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
            if (!Triggered && trigger(offset, buffer.Length))
            {
                Triggered = true;
                cancellation.Cancel();
            }
        }
    }

    [Fact]
    public void Cancellation_is_seen_per_entry_per_64_KiB_and_per_candidate()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        var resources = PeTestBuilder.Build(resourceCabinet: cabinet, resourceCopies: 65);
        Check(resources, (offset, count) => offset == 0x200 + 64 && count == 65 * 8);

        var longOverlay = PeTestBuilder.Build(overlay: new byte[PeCabinetLocator.MaxOverlayScan]);
        Check(longOverlay, (_, count) => count == PeCabinetLocator.ScanBufferBytes);

        var candidate = PeTestBuilder.Build(overlay: cabinet);
        Check(candidate, (offset, count) => offset == candidate.OverlayAt && count == 26);

        static void Check(PeTestBuilder.Image image, Func<long, int, bool> trigger)
        {
            using var cancellation = new CancellationTokenSource();
            var source = new CancelAfterRead(image.Bytes, cancellation, trigger);
            Assert.Throws<OperationCanceledException>(() => PeCabinetLocator.Find(source,
                new HostBudget(source.Length), cancellation.Token));
            Assert.True(source.Triggered);
            Assert.Equal(0, source.ReadsAfterCancellation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PE32_and_PE32_plus_images_are_read(bool pe32)
    {
        byte[] cab = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(resourceCabinet: cab, pe32: pe32);
        var found = PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), new HostBudget(image.Bytes.Length), Ct);
        Assert.Equal("RCDATA-CABINET-1033.cab", Assert.Single(found.Cabinets).Name);
    }

    [Fact]
    public void Cabinets_in_the_overlay_are_found_and_decoys_skipped()
    {
        byte[] cab = CabFixtures.B0().Build();
        byte[] wrongVersion = new byte[26];
        "MSCF"u8.CopyTo(wrongVersion);
        wrongVersion[24] = 2;
        wrongVersion[25] = 1;
        byte[] cut = cab[..40];
        PeTestBuilder.U32(cut, 8, 40);
        byte[] overlay = [.. cab, .. wrongVersion, .. cut, .. cab];
        var image = PeTestBuilder.Build(overlay: overlay);
        var source = new PeTestBuilder.Source(image.Bytes);
        var found = PeCabinetLocator.Find(source, new HostBudget(source.Length), Ct);
        Assert.False(found.Cut);
        Assert.Equal(2, found.Cabinets.Count);
        long second = image.OverlayAt + cab.Length + wrongVersion.Length + cut.Length;
        Assert.Equal((image.OverlayAt, cab.Length, $"overlay-{image.OverlayAt:X8}.cab",
            $"Appended data at offset {image.OverlayAt}"), Shown(found.Cabinets[0]));
        Assert.Equal((second, cab.Length, $"overlay-{second:X8}.cab",
            $"Appended data at offset {second}"), Shown(found.Cabinets[1]));
    }

    [Fact]
    public void The_overlay_ends_at_the_certificate_table()
    {
        byte[] cab = CabFixtures.B0().Build();
        byte[] overlay = [.. cab, 1, 2, 3, 4, .. cab];
        var image = PeTestBuilder.Build(overlay: overlay);
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 112 + 4 * 8, (uint)(image.OverlayAt + cab.Length));
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 112 + 4 * 8 + 4, 4);
        var found = PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), new HostBudget(image.Bytes.Length), Ct);
        Assert.Equal(image.OverlayAt, Assert.Single(found.Cabinets).Offset);
        Assert.False(found.Cut);
    }

    [Fact]
    public void An_overlay_without_resources_is_found_even_when_the_certificate_offset_is_outside_the_file()
    {
        byte[] cab = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(overlay: cab);
        Assert.Equal(image.OverlayAt, Assert.Single(Find(image).Cabinets).Offset);

        // An invalid certificate directory cannot truncate a sound overlay.
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 112 + 4 * 8,
            checked((uint)image.Bytes.Length + 1));
        PeTestBuilder.U32(image.Bytes, image.OptionalAt + 112 + 4 * 8 + 4, 16);
        var found = Find(image);
        Assert.False(found.Cut);
        Assert.Equal(image.OverlayAt, Assert.Single(found.Cabinets).Offset);
    }

    [Fact]
    public void A_zero_record_folder_at_its_end_is_valid_after_an_invalid_overlay_size()
    {
        byte[] empty = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Build();
        Assert.Equal((uint)empty.Length,
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(empty.AsSpan(36)));
        Assert.Single(Find(PeTestBuilder.Build(resourceCabinet: empty)).Cabinets);

        byte[] invalid = CabFixtures.B0().Build();
        PeTestBuilder.U32(invalid, 8, uint.MaxValue);
        byte[] ordinary = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(overlay: [.. invalid, .. empty, .. ordinary]);
        var found = Find(image);
        Assert.False(found.Cut);
        Assert.Equal(new long[] { image.OverlayAt + invalid.Length,
                image.OverlayAt + invalid.Length + empty.Length },
            found.Cabinets.Select(cabinet => cabinet.Offset));
    }

    [Fact]
    public void The_overlay_is_scanned_through_64_KiB_reads()
    {
        byte[] cab = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(overlay: [.. new byte[65_534], .. cab]);
        var source = new PeTestBuilder.Source(image.Bytes);
        var found = PeCabinetLocator.Find(source, new HostBudget(source.Length), Ct);
        Assert.Equal(image.OverlayAt + 65_534, Assert.Single(found.Cabinets).Offset);
        Assert.InRange(source.LargestRead, 1, PeCabinetLocator.ScanBufferBytes);
    }

    [Fact]
    public void The_scan_covers_16_MiB_and_a_found_cabinet_does_not_use_it_up()
    {
        byte[] cab = CabFixtures.B0().Build();
        foreach (int zeros in new[] { 15_500_000, 16_900_000 })
        {
            var image = PeTestBuilder.Build(overlay: [.. cab, .. new byte[zeros], .. cab]);
            var found = PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), new HostBudget(image.Bytes.Length), Ct);
            Assert.Equal(zeros == 15_500_000 ? 2 : 1, found.Cabinets.Count);
            Assert.Equal(zeros == 16_900_000, found.Cut);
        }
    }

    [Fact]
    public void Sixty_four_cabinets_are_listed_and_the_cut_is_flagged()
    {
        byte[] cab = CabFixtures.B0().Build();
        var image = PeTestBuilder.Build(overlay: Enumerable.Range(0, 65).SelectMany(_ => cab).ToArray());
        var found = PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), new HostBudget(image.Bytes.Length), Ct);
        Assert.Equal(HostBudget.MaxCabinets, found.Cabinets.Count);
        Assert.True(found.Cut);
    }

    [Fact]
    public void Headers_that_lie_give_an_empty_list()
    {
        var image = PeTestBuilder.Build();
        PeTestBuilder.U32(image.Bytes, 0x3c, PeCabinetLocator.MaxHeaderOffset + 1);
        Assert.Empty(PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes),
            new HostBudget(image.Bytes.Length), Ct).Cabinets);

        image = PeTestBuilder.Build();
        PeTestBuilder.U16(image.Bytes, 0x86, PeCabinetLocator.MaxSections + 1);
        Assert.Empty(PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes),
            new HostBudget(image.Bytes.Length), Ct).Cabinets);

        image = PeTestBuilder.Build();
        PeTestBuilder.U16(image.Bytes, image.OptionalAt, 0x1234);
        Assert.Empty(PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes),
            new HostBudget(image.Bytes.Length), Ct).Cabinets);
    }

    private static (long Offset, long Length, string Name, string Details) Shown(HostCabinet cabinet) =>
        (cabinet.Offset, cabinet.Length, cabinet.Name, cabinet.Details.ToString());

    private static PeCabinetList Find(PeTestBuilder.Image image) =>
        PeCabinetLocator.Find(new PeTestBuilder.Source(image.Bytes), new HostBudget(image.Bytes.Length), Ct);
}
