using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

internal sealed class CabTestSource(byte[] bytes) : ICabSource
{
    public long Length => bytes.LongLength;
    internal List<(long Start, int Count)> Reads { get; } = [];
    internal Action<long>? OnRead { get; set; }
    public void ReadExactly(long offset, Span<byte> buffer)
    {
        if (offset < 0 || buffer.Length > bytes.LongLength - offset) throw new EndOfStreamException();
        Reads.Add((offset, buffer.Length));
        bytes.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
        OnRead?.Invoke(offset);
    }

    internal static CabHeader Header(byte[] bytes, CancellationToken ct) => CabHeader.Read(new CabTestSource(bytes), 0, bytes.Length, ct);
}

public sealed class CabHeaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_makecab_fixture_reads_to_its_recorded_header_and_tables()
    {
        foreach (string path in Directory.EnumerateFiles(CabFixtures.FixtureDirectory, "FileCat.Cab*.cab"))
        {
            byte[] bytes = File.ReadAllBytes(path);
            Check(CabTestParser.Parse(bytes), CabTestSource.Header(bytes, Ct));
        }
    }

    [Fact]
    public void A_36_byte_cabinet_has_no_CAB_folders_and_no_files()
    {
        var header = CabTestSource.Header(new CabTestBuilder().Build(), Ct);
        Assert.Empty(header.Folders);
        Assert.Empty(header.Files);
        Assert.Equal((36, 0, null), (header.HeaderEnd, header.TableBytes, header.FileTableDamage));
    }

    [Fact]
    public void Optional_fields_are_read_in_the_order_reserve_previous_next()
    {
        var builder = new CabTestBuilder().Reserve(8, 2, 0, "reserved"u8.ToArray()).AddFolder(0)
            .Set(8671, 1, "previous.cab", "Disk 1", "next.cab", "Disk 3");
        var header = CabTestSource.Header(builder.Build(), Ct);
        Assert.Equal(7, header.Flags);
        Assert.Equal((8, 2, 0), ((int)header.CbCFHeader, (int)header.CbCFFolder, (int)header.CbCFData));
        Assert.True(header.HeaderReserve.Span.SequenceEqual("reserved"u8));
        Assert.True(header.CabinetPrev!.Value.Span.SequenceEqual("previous.cab"u8));
        Assert.True(header.DiskPrev!.Value.Span.SequenceEqual("Disk 1"u8));
        Assert.True(header.CabinetNext!.Value.Span.SequenceEqual("next.cab"u8));
        Assert.True(header.DiskNext!.Value.Span.SequenceEqual("Disk 3"u8));
        header = CabTestSource.Header(builder.Set(8671, 0, null, "", "next.cab", "Disk 2").Build(), Ct);
        Assert.Null(header.CabinetPrev);
        Assert.Null(header.DiskPrev);
    }

    [Fact]
    public void Entries_keep_every_field_and_the_name_bytes_as_stored()
    {
        byte[] reserved = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab"));
        Check(CabTestParser.Parse(reserved), CabTestSource.Header(reserved, Ct));
        var set = new CabTestBuilder().Set(6, 1, "a.cab", "Disk 1", "c.cab", "Disk 3").AddFolder(3, Block.Stored([1]))
            .AddFile("a", 0xfffd, 0, 1, 0xffff, 23, 45).AddFile("b", 0xfffe, 1, 2, 0x00a7, 0, 0)
            .AddFile(new CabTestBuilder.Entry([0x9e], 0xffff, 3, 4, 0x0100));
        byte[] bytes = set.Build();
        Check(CabTestParser.Parse(bytes), CabTestSource.Header(bytes, Ct));
    }

    [Fact]
    public void TableBytes_counts_the_two_tables_as_stored()
    {
        foreach (string name in new[] { "Reserve", "Names" })
        {
            byte[] bytes = File.ReadAllBytes(CabFixtures.Committed($"FileCat.Cab.{name}.cab"));
            var header = CabTestSource.Header(bytes, Ct);
            Assert.Equal(header.Folders.Count * (8 + header.CbCFFolder) + header.Files.Sum(entry => 17 + entry.NameBytes.Length), header.TableBytes);
        }
    }

    [Fact]
    public void A_version_other_than_1_3_is_not_a_cabinet()
    {
        foreach (var (major, minor) in new[] { (1, 2), (1, 4), (2, 0), (0, 3) })
        {
            byte[] bytes = CabFixtures.B0().Field("versionMajor", (uint)major).Field("versionMinor", (uint)minor).Build();
            Assert.False(CabHeader.LooksLikeCabinet(bytes));
            Assert.Equal(CabUiText.Fill("CAB-E-VERSION", new Dictionary<string, object> { ["major"] = major, ["minor"] = minor }),
                Assert.Throws<InvalidDataException>(() => CabTestSource.Header(bytes, Ct)).Message);
        }
    }

    [Fact]
    public void LooksLikeCabinet_needs_26_bytes_MSCF_and_03_01()
    {
        var bytes = new CabTestBuilder().Build();
        Assert.False(CabHeader.LooksLikeCabinet(bytes.AsSpan(0, 25)));
        Assert.True(CabHeader.LooksLikeCabinet(bytes.AsSpan(0, 26)));
        "ISc("u8.CopyTo(bytes);
        Assert.False(CabHeader.LooksLikeCabinet(bytes));
    }

    [Fact]
    public void A_file_that_is_not_a_cabinet_says_why()
    {
        Refusal(CabFixtures.B0().Build()[..35], "its header is cut short");
        Refusal(new byte[64], "it does not start with the cabinet signature");
        Refusal("ABCD000000"u8.ToArray(), "it does not start with the cabinet signature");
        Refusal(CabFixtures.B0().Field("coffFiles", uint.MaxValue).Build(), "its header points outside the file");
        Refusal(CabFixtures.B0().Field("flags", 2).Build()[..37], "a neighbouring cabinet's name in its header has no end");
        Refusal(CabFixtures.B0().Reserve(8, 0, 0).Build()[..39], "its header is cut short");
        Refusal(CabFixtures.B0().Reserve(8, 0, 0).Build()[..41], "its header points outside the file");

        static void Refusal(byte[] bytes, string detail) =>
            Assert.Equal(CabUiText.Fill("CAB-E-NOTCAB", new Dictionary<string, object> { ["detail"] = detail }),
                Assert.Throws<InvalidDataException>(() => CabTestSource.Header(bytes, Ct)).Message);
    }

    [Fact]
    public void An_InstallShield_cabinet_is_named_as_such()
    {
        byte[] bytes = new byte[64];
        "ISc("u8.CopyTo(bytes);
        foreach (byte[] source in new[] { bytes, bytes[..4] })
            Assert.Equal(CabUiText.Text("CAB-E-ISCAB"), Assert.Throws<InvalidDataException>(() => CabTestSource.Header(source, Ct)).Message);
    }

    [Fact]
    public void Reading_never_touches_a_byte_at_or_after_the_limit()
    {
        byte[] bytes = CabFixtures.B1().Build();
        var source = new CabTestSource([.. new byte[512], .. bytes, .. new byte[250]]);
        long limit = 512 + bytes.Length;
        Check(CabTestParser.Parse(bytes), CabHeader.Read(source, 512, limit, Ct));
        Assert.All(source.Reads, read => { Assert.True(read.Start >= 512); Assert.True(read.Start + read.Count <= limit); });
    }

    [Fact]
    public void Counts_larger_than_the_file_are_refused_before_anything_is_sized_from_them()
    {
        byte[] impossible = new CabTestBuilder().Field("cFolders", 65535).Trailing(new byte[64]).Build();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => CabTestSource.Header(impossible, Ct));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
        byte[] shortTable = new CabTestBuilder().AddFolder(0).AddFile("a", 0, 0, 0).AddFile("b", 0, 0, 0).AddFile("c", 0, 0, 0)
            .Field("cFiles", 65535).Build();
        var header = CabTestSource.Header(shortTable, Ct);
        Assert.Equal(3, header.Files.Count);
        Assert.NotNull(header.FileTableDamage);
    }

    [Fact]
    public void The_file_table_stops_at_the_first_bad_entry_and_keeps_the_earlier_ones()
    {
        CheckCut(CabFixtures.TableCut(), "an entry lies outside the file");
        CheckCut(CabFixtures.B0().AddFile(new string('a', 256), 0, 40005, 0).Build(), "a file name is longer than 255 bytes");
        CheckCut(CabFixtures.B0().AddFile("", 0, 40005, 0).Build(), "a file name is empty");

        static void CheckCut(byte[] bytes, string detail)
        {
            var source = new CabTestSource(bytes);
            var result = CabHeader.Read(source, 0, source.Length, Ct);
            Assert.Equal(2, result.Files.Count);
            Assert.Equal(detail, result.FileTableDamage);
            Assert.All(source.Reads, read => Assert.True(read.Start + read.Count <= result.Folders[0].CoffCabStart));
        }
    }

    [Fact]
    public void The_file_table_is_read_through_the_read_buffer()
    {
        byte[] large = LargeTable();
        var source = new CabTestSource(large);
        var parsed = CabHeader.Read(source, 0, source.Length, Ct);
        Assert.Equal(65535, parsed.Files.Count);
        Assert.All(source.Reads, read => Assert.InRange(read.Count, 1, 65524));
        var firstData = parsed.Folders[0].CoffCabStart;
        Assert.InRange(source.Reads.Count(read => read.Start >= parsed.CoffFiles), 1, (int)(firstData - parsed.CoffFiles) / 65524 + 2);
        Assert.All(source.Reads.Where(read => read.Start >= parsed.CoffFiles), read => Assert.True(read.Start + read.Count <= firstData));
    }

    [Fact]
    public void Reserves_of_any_size_that_fits_are_read_and_60001_is_a_strict_refusal()
    {
        foreach (ushort size in new ushort[] { 60000, 60001, 65535 })
        {
            var raw = new byte[size];
            raw[^1] = 0xa1;
            byte[] bytes = CabFixtures.B0().Reserve(size, 255, 255, raw).Build();
            var header = CabTestSource.Header(bytes, Ct);
            Assert.True(header.HeaderReserve.Span.SequenceEqual(raw));
            Assert.Equal((255, 255), ((int)header.CbCFFolder, (int)header.CbCFData));
            Assert.Equal(size == 60000 ? null : CabRefusal.InvalidHeader, CabRules.ClassifyHeader(header, bytes.Length)?.Rule);
        }
    }

    [Fact]
    public void Reserved_fields_unknown_flags_and_a_wrong_cbCabinet_do_not_stop_reading()
    {
        int length = CabFixtures.B0().Build().Length;
        foreach (var (field, value) in new (string, uint)[] { ("reserved1", 1), ("reserved2", 1), ("reserved3", 1), ("flags", 8),
            ("flags", 0x8000), ("cbCabinet", (uint)length + 100), ("cbCabinet", (uint)length - 100), ("cbCabinet", 0) })
            Assert.Equal(2, CabTestSource.Header(CabFixtures.B0().Field(field, value).Build(), Ct).Files.Count);
        Assert.Equal(2, CabTestSource.Header(CabFixtures.B0().Trailing(new byte[16]).Build(), Ct).Files.Count);
    }

    [Fact]
    public void Cancellation_is_seen_within_1024_entries()
    {
        byte[] bytes = LargeTable();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var source = new CabTestSource(bytes) { OnRead = offset => { if (offset == 44) stop.Cancel(); } };
        Assert.Throws<OperationCanceledException>(() => CabHeader.Read(source, 0, source.Length, stop.Token));
        Assert.Single(source.Reads, read => read.Start >= 44);
    }

    private static byte[] LargeTable()
    {
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored([7]));
        for (int i = 0; i < 65535; i++)
            builder.AddFile(FormattableString.Invariant($"{i:D5}.txt"), 0, 0, i == 65534 ? 1u : 0u);
        return builder.Build();
    }

    private static void Check(CabTestParser.Cabinet expected, CabHeader actual)
    {
        var old = expected.Header;
        Assert.Equal((old.Reserved1, (uint)old.CabinetLength, old.Reserved2, (uint)old.FilesAt, old.Reserved3),
            (actual.Reserved1, actual.CbCabinet, actual.Reserved2, actual.CoffFiles, actual.Reserved3));
        Assert.Equal((old.VersionMinor, old.VersionMajor, old.Flags, old.SetId, old.Index, old.HeaderEnd, expected.TablesBytes),
            (actual.VersionMinor, actual.VersionMajor, actual.Flags, actual.SetId, actual.ICabinet, (int)actual.HeaderEnd, (int)actual.TableBytes));
        Assert.Null(actual.FileTableDamage);
        Assert.Equal(old.HeaderReserve, actual.HeaderReserve.ToArray());
        Assert.Equal((old.FolderReserve, old.DataReserve), (actual.CbCFFolder, actual.CbCFData));
        Assert.Equal((old.Previous, old.PreviousDisk, old.Next, old.NextDisk),
            (ReadLink(actual.CabinetPrev), ReadLink(actual.DiskPrev), ReadLink(actual.CabinetNext), ReadLink(actual.DiskNext)));
        Assert.Equal(expected.Folders.Length, actual.Folders.Count);
        Assert.Equal(expected.Entries.Length, actual.Files.Count);
        for (int i = 0; i < expected.Folders.Length; i++)
        {
            var folder = expected.Folders[i];
            var read = actual.Folders[i];
            Assert.Equal(((uint)folder.Start, folder.Method, folder.Blocks.Length), (read.CoffCabStart, read.TypeCompress, (int)read.CCFData));
            Assert.Equal(folder.Reserve, read.Reserve.ToArray());
        }
        for (int i = 0; i < expected.Entries.Length; i++)
        {
            var file = expected.Entries[i];
            var read = actual.Files[i];
            Assert.Equal((file.Length, file.Offset, file.Folder, file.Date, file.Time, file.Attributes),
                (read.CbFile, read.UoffFolderStart, read.IFolder, read.Date, read.Time, read.Attribs));
            Assert.Equal(file.Name, read.NameBytes.ToArray());
        }

        static string? ReadLink(ReadOnlyMemory<byte>? name) => name is { } bytes ? CabTestParser.Cp1252.GetString(bytes.Span) : null;
    }
}
