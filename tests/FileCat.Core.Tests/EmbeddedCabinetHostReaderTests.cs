using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Resources;
using FileCat.Tests;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace FileCat.Core.Tests;

public sealed class EmbeddedCabinetHostReaderTests : IDisposable
{
    private readonly TempDir directory = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkWindows(string link, string existing, nint securityAttributes);
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int CreateHardLinkUnix(string existing, string link);
    public void Dispose() => directory.Dispose();

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(directory.Path, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void A_program_file_lists_its_cabinets_and_each_opens_as_a_nested_cabinet()
    {
        byte[] cab = CabFixtures.B0().Build();
        string path = Write("both.exe", PeTestBuilder.Build(resourceCabinet: cab, overlay: cab).Bytes);
        using var reader = EmbeddedCabinetHostReader.Open(path, null, Ct, allowCabSiblings: true);
        var warnings = new List<string>();
        var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
        Assert.Equal("Cabinets in a program file", reader.Format);
        Assert.Equal(2, reader.CabinetCount);
        Assert.False(reader.SharesCursor);
        Assert.Empty(warnings);
        Assert.Equal(new[] { "RCDATA-CABINET-1033.cab", members[1].Path }, members.Select(m => m.Path));
        Assert.StartsWith("overlay-", members[1].Path);
        Assert.All(members, m => { Assert.Equal(cab.Length, m.Size); Assert.Equal(m.Size, m.CompressedSize); Assert.Null(m.ModifiedUtc); });
        using var a = reader.Open(0, Ct);
        using var b = reader.Open(1, Ct);
        Assert.True(a.CanSeek && b.CanSeek);
        Assert.False(a.CanWrite || b.CanWrite);
        a.Position = 99;
        b.Position = 7;
        byte[] first = new byte[100], second = new byte[100];
        a.ReadExactly(first);
        b.ReadExactly(second);
        Assert.Equal(cab.AsSpan(99, 100).ToArray(), first);
        Assert.Equal(cab.AsSpan(7, 100).ToArray(), second);
        Assert.Equal([path], reader.VolumePaths);
        Assert.Equal([path], reader.Rediscover());
        Assert.True(ArchiveFormats.ContainsCabinets(path, Ct));
        Assert.Equal(ArchiveKind.EmbeddedCabinets, Signature(path));
    }

    [Fact]
    public void An_installer_package_lists_its_streams_and_the_cabinets_beside_it()
    {
        string path = Write("fixture.msi", File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Installer.msi")));
        byte[] external = File.ReadAllBytes(CabFixtures.Committed("FCEXT1.CAB"));
        string sibling = Write("FCEXT1.CAB", external);
        using var reader = EmbeddedCabinetHostReader.Open(path, null, Ct, allowCabSiblings: true);
        var warnings = new List<string>();
        var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
        Assert.Equal("Cabinets in an installer package", reader.Format);
        Assert.Equal(["sample.cab", "FCEXT1.CAB"], members.Select(m => m.Path));
        Assert.StartsWith("Stream of the package, ", members[0].Details);
        Assert.Equal("File beside the package, named by its Media table", members[1].Details);
        Assert.Contains("The files inside these cabinets are named by the installer's internal keys, not by the names they get when installed.", reader.Notes.Shown());
        Assert.Empty(warnings);
        Assert.Equal([path, sibling], reader.VolumePaths);
        Assert.Equal([path, sibling], reader.Rediscover());
        using var content = reader.Open(1, Ct);
        Assert.Equal(external, ReadAll(content));
        Assert.True(ArchiveFormats.ContainsCabinets(path, Ct));
        Assert.Equal(ArchiveKind.EmbeddedCabinets, Signature(path));
    }

    [Fact]
    public void Package_streams_are_found_by_content_in_raw_name_order()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        byte[] invalid = (byte[])cabinet.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(16), (uint)invalid.Length + 1);
        byte[] package = new CompoundFileTestWriter()
            .AddStream("z.cab", cabinet)
            .AddStream(MsiTestTableWriter.EncodeName("Media", true), cabinet)
            .AddStream("tiny", "MSCF"u8.ToArray())
            .AddStream("fake", invalid)
            .AddStream("a.cab", cabinet)
            .Build();
        var files = new MemoryFiles(("ordered.msi", package));
        using (var reader = EmbeddedCabinetHostReader.Open(files.Path("ordered.msi"), files, Ct))
        {
            Assert.Equal(["a.cab", "z.cab"], reader.List(_ => { }, Ct).Select(member => member.Path));
        }

        byte[] shared = new CompoundFileTestWriter()
            .AddStream("first.cab", cabinet).AddStream("second.cab", cabinet).Build();
        uint firstSector = BinaryPrimitives.ReadUInt32LittleEndian(shared.AsSpan(512 + 128 + 116));
        BinaryPrimitives.WriteUInt32LittleEndian(shared.AsSpan(512 + 256 + 116), firstSector);
        files.Set("shared.msi", shared);
        using var sharedReader = EmbeddedCabinetHostReader.Open(files.Path("shared.msi"), files, Ct);
        Assert.Equal("first.cab", Assert.Single(sharedReader.List(_ => { }, Ct)).Path);
    }

    [Fact]
    public void An_embedded_cabinet_with_a_short_chain_is_not_listed()
    {
        byte[] cabinet = CabFixtures.DataAndEmpty().Build();
        byte[] padded = new byte[4096];
        cabinet.CopyTo(padded, 0);
        byte[] package = new CompoundFileTestWriter()
            .AddStream("broken.cab", padded)
            .AddStream("good.cab", cabinet)
            .Build();
        // The first regular stream has eight sectors, but its directory entry claims far more.
        CompoundFileTestWriter.U64(package, 512 + 128 + 120, 7_602_176);
        var files = new MemoryFiles(("host.msi", package));

        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        var member = Assert.Single(reader.List(_ => { }, Ct));
        Assert.Equal("good.cab", member.Path);
        using var stream = reader.Open(member.Index, Ct);
        Assert.Equal(cabinet, ReadAll(stream));
    }

    [Fact]
    public void An_embedded_mini_cabinet_with_a_short_root_chain_is_not_listed()
    {
        byte[] cabinet = CabFixtures.DataAndEmpty().Build();
        byte[] broken = new byte[1500], good = new byte[4096];
        cabinet.CopyTo(broken, 0);
        cabinet.CopyTo(good, 0);
        byte[] package = new CompoundFileTestWriter()
            .AddStream("broken.cab", broken)
            .AddStream("good.cab", good)
            .Build();
        int fatSector = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(76)));
        int rootStart = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(512 + 116)));
        CompoundFileTestWriter.U32(package, (fatSector + 1) * 512 + rootStart * 4, 0xffff_fffe);
        var files = new MemoryFiles(("host.msi", package));

        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        var member = Assert.Single(reader.List(_ => { }, Ct));
        Assert.Equal("good.cab", member.Path);
        using var stream = reader.Open(member.Index, Ct);
        Assert.Equal(good, ReadAll(stream));
    }

    [Fact]
    public void Member_names_end_in_cab_and_are_safe_and_unique()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        byte[] package = new CompoundFileTestWriter()
            .AddStream("Data1", cabinet).AddStream("x.CAB", cabinet)
            .AddStream("Data 1", cabinet).AddStream("Data_1", cabinet).Build();
        var files = new MemoryFiles(("names.msi", package));
        using (var reader = EmbeddedCabinetHostReader.Open(files.Path("names.msi"), files, Ct))
            Assert.Equal(["Data_1.cab", "Data1.cab", "Data_1 (2).cab", "x.CAB"],
                reader.List(_ => { }, Ct).Select(member => member.Path));

        files.Set("external.msi", MsiTestTableWriter.Build(["setup.bin"]));
        files.Set("setup.bin", cabinet);
        using var external = EmbeddedCabinetHostReader.Open(files.Path("external.msi"), files, Ct);
        Assert.Equal("setup.bin.cab", Assert.Single(external.List(_ => { }, Ct)).Path);
    }

    [Fact]
    public void A_file_without_cabinets_fails_with_CAB_H_01_and_a_compound_file_that_is_no_package_with_CAB_H_02()
    {
        string ordinary = Write("ordinary.bin", "ordinary"u8.ToArray());
        Assert.Contains("ordinary.bin", Assert.Throws<InvalidDataException>(() => ArchiveFormats.ContainsCabinets(ordinary, Ct)).Message);
        string emptyPe = Write("empty.exe", PeTestBuilder.Build().Bytes);
        using (var reader = EmbeddedCabinetHostReader.Open(emptyPe, null, Ct, allowCabSiblings: false))
        {
            Assert.Equal(0, reader.CabinetCount);
            Assert.Contains("empty.exe", Assert.Throws<InvalidDataException>(() => reader.List(_ => { }, Ct).ToArray()).Message);
        }
        Assert.False(ArchiveFormats.ContainsCabinets(emptyPe, Ct));
        string noPackage = Write("compound.msi", new CompoundFileTestWriter().Build(rootClass: Guid.Empty));
        Assert.Contains("compound.msi", Assert.Throws<InvalidDataException>(() => ArchiveFormats.ContainsCabinets(noPackage, Ct)).Message);
    }

    [Fact]
    public void ContainsCabinets_answers_without_navigating()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        Assert.True(ArchiveFormats.ContainsCabinets(Write("yes.exe", PeTestBuilder.Build(resourceCabinet: cabinet).Bytes), Ct));
        Assert.False(ArchiveFormats.ContainsCabinets(Write("none.exe", PeTestBuilder.Build().Bytes), Ct));
        Assert.False(ArchiveFormats.ContainsCabinets(Write("short.exe", "MZ"u8.ToArray()), Ct));
        byte[] damaged = new CompoundFileTestWriter().AddStream("cab", cabinet).Build();
        damaged[26] = 5; // A compound signature with an invalid major version has no discoverable cabinet.
        Assert.False(ArchiveFormats.ContainsCabinets(Write("damaged.msi", damaged), Ct));
        Assert.Contains("text.bin", Assert.Throws<InvalidDataException>(() =>
            ArchiveFormats.ContainsCabinets(Write("text.bin", "plain"u8.ToArray()), Ct)).Message);
        Assert.Contains("other.msi", Assert.Throws<InvalidDataException>(() =>
            ArchiveFormats.ContainsCabinets(Write("other.msi", new CompoundFileTestWriter().Build(rootClass: Guid.Empty)), Ct)).Message);
    }

    [Fact]
    public void BySignature_gives_EmbeddedCabinets_for_MZ_and_compound_files_after_every_existing_test()
    {
        Assert.Equal(ArchiveKind.EmbeddedCabinets,
            ArchiveFormats.BySignature(new MemoryStream(PeTestBuilder.Build().Bytes)));
        Assert.Equal(ArchiveKind.EmbeddedCabinets,
            ArchiveFormats.BySignature(new MemoryStream(new CompoundFileTestWriter().Build())));

        string fixtures = Path.Combine(AppContext.BaseDirectory, "TestData", "Archives");
        foreach (var (file, kind) in new (string, ArchiveKind)[]
                 {
                     ("7Zip.LZMA2.7z", ArchiveKind.SevenZip),
                     ("Rar5.rar", ArchiveKind.Rar),
                     ("Rar.rar", ArchiveKind.Rar),
                     ("FileCat.Cab.Mszip.cab", ArchiveKind.Cab),
                     ("Tar.tar.xz", ArchiveKind.Xz),
                     ("Tar.tar.zst", ArchiveKind.Zstd),
                     ("FileCat.Bomb.tar.bz2", ArchiveKind.Bzip2),
                 })
        {
            using var input = File.OpenRead(Path.Combine(fixtures, file));
            Assert.Equal(kind, ArchiveFormats.BySignature(input));
        }
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write("x"u8);
        compressed.Position = 0;
        Assert.Equal(ArchiveKind.Gzip, ArchiveFormats.BySignature(compressed));

        using var tarBytes = new MemoryStream();
        using (var tar = new TarWriter(tarBytes, TarEntryFormat.Ustar, leaveOpen: true))
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "x")
                { DataStream = new MemoryStream("x"u8.ToArray()) });
        tarBytes.Position = 0;
        Assert.Equal(ArchiveKind.Tar, ArchiveFormats.BySignature(tarBytes));

        string image = Path.Combine(directory.Path, "sample.iso");
        var builder = new DiscUtils.Iso9660.CDBuilder { UseJoliet = true };
        builder.AddFile("x", new byte[1]);
        builder.Build(image);
        using var disc = File.OpenRead(image);
        Assert.Equal(ArchiveKind.DiscImage, ArchiveFormats.BySignature(disc));
    }

    [Fact]
    public void Sixty_four_cabinets_are_complete_and_a_sixty_fifth_cuts_the_list()
    {
        byte[] cab = CabFixtures.B0().Build();
        foreach (int count in new[] { 64, 65 })
        {
            string path = Write($"many{count}.msi", Enumerable.Range(0, count).Aggregate(
                new CompoundFileTestWriter(), (writer, i) => writer.AddStream($"C{i:000}.cab", cab)).Build());
            using var reader = EmbeddedCabinetHostReader.Open(path, null, Ct, allowCabSiblings: false);
            var warnings = new List<string>();
            Assert.Equal(64, reader.List(warning => warnings.Add(warning), Ct).Count());
            Assert.Equal(count == 65, reader.Cut);
            Assert.Equal(count == 65, warnings.Count == 1);
        }
    }

    [Fact]
    public void Forty_package_streams_and_thirty_neighbours_share_the_sixty_four_cabinet_limit()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        string[] externalNames = [.. Enumerable.Range(0, 30).Select(i => $"E{i:00}.CAB")];
        byte[] tablePackage = MsiTestTableWriter.Build(externalNames);
        using var tableStream = new MemoryStream(tablePackage);
        using var compound = CompoundFileReader.Open(new CabStreamSource(tableStream),
            new HostBudget(tablePackage.Length), Ct);
        var writer = new CompoundFileTestWriter();
        foreach (var entry in compound.RootStreams)
        {
            using var content = compound.OpenStream(entry, Ct);
            writer.AddStream(entry.RawName, ReadAll(content));
        }
        foreach (int i in Enumerable.Range(0, 40))
            writer.AddStream($"S{i:00}.CAB", cabinet);

        var files = new MemoryFiles([("host.msi", writer.Build(4)),
            .. externalNames.Select(name => (name, cabinet))]);
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        var warnings = new List<string>();
        var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
        Assert.Equal(64, reader.CabinetCount);
        Assert.Equal(64, members.Length);
        Assert.Equal(40, members.Count(member => member.Path.StartsWith("S", StringComparison.Ordinal)));
        Assert.Equal(externalNames.Take(24), members.Skip(40).Select(member => member.Path));
        Assert.True(reader.Cut);
        Assert.Single(warnings);
    }

    [Fact]
    public void An_exhausted_budget_ends_the_search_with_the_warning()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        byte[] decoy = new byte[36];
        "MSCF"u8.CopyTo(decoy);
        decoy[24] = 3;
        decoy[25] = 1;
        PeTestBuilder.U32(decoy, 8, 36);
        byte[] overlay = [.. cabinet, .. Enumerable.Range(0, HostBudget.MaxCandidates + 1).SelectMany(_ => decoy)];
        var files = new MemoryFiles(("budget.exe", PeTestBuilder.Build(overlay: overlay).Bytes));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("budget.exe"), files, Ct);
        var warnings = new List<string>();
        Assert.Equal(1, reader.CabinetCount);
        Assert.True(reader.Cut);
        Assert.Single(reader.List(warning => warnings.Add(warning), Ct));
        Assert.Contains("more places that look like cabinets", Assert.Single(warnings));
    }

    [Fact]
    public void External_cabinets_follow_neighbour_rules_and_rediscovery_detects_changes()
    {
        byte[] msi = MsiTestTableWriter.Build(["FCEXT1.CAB", "../bad.cab", "MISSING.CAB"]);
        string path = Write("package.msi", msi);
        string sibling = Write("FCEXT1.CAB", CabFixtures.B0().Build());
        using var reader = EmbeddedCabinetHostReader.Open(path, null, Ct, allowCabSiblings: true);
        Assert.Equal(["FCEXT1.CAB"], reader.List(_ => { }, Ct).Select(m => m.Path));
        Assert.Equal(2, reader.Notes.Count(n => n.ToString().Contains("but it cannot be opened:", StringComparison.Ordinal)));
        Assert.Equal([path, sibling], reader.Rediscover());
        File.WriteAllBytes(sibling, CabFixtures.Signed());
        Assert.Throws<IOException>(() => reader.Rediscover());
    }

    [Fact]
    public void Two_external_cabinet_cursors_keep_independent_offsets_after_one_is_disposed()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        var files = new MemoryFiles(("host.msi", MsiTestTableWriter.Build(["ONE.CAB"])),
            ("ONE.CAB", cabinet));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        Assert.Equal("ONE.CAB", Assert.Single(reader.List(_ => { }, Ct)).Path);
        using var first = reader.Open(0, Ct);
        using var second = reader.Open(0, Ct);
        first.Position = 17;
        second.Position = 4;
        byte[] firstBytes = new byte[32], secondBytes = new byte[32];
        first.ReadExactly(firstBytes);
        second.ReadExactly(secondBytes);
        Assert.Equal(cabinet.AsSpan(17, 32).ToArray(), firstBytes);
        Assert.Equal(cabinet.AsSpan(4, 32).ToArray(), secondBytes);
        first.Dispose();
        second.Position = 64;
        second.ReadExactly(secondBytes);
        Assert.Equal(cabinet.AsSpan(64, 32).ToArray(), secondBytes);
    }

    [Fact]
    public void A_neighbour_with_a_valid_prefix_but_invalid_header_is_rejected_and_a_later_arrival_invalidates()
    {
        byte[] valid = CabFixtures.B0().Build();
        byte[] invalid = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(16), (uint)invalid.Length + 1);
        Assert.True(CabHeader.LooksLikeCabinet(invalid.AsSpan(0, 26)));
        var files = new MemoryFiles(("host.msi", MsiTestTableWriter.Build(["GOOD.CAB", "BAD.CAB", "LATER.CAB"])),
            ("GOOD.CAB", valid), ("BAD.CAB", invalid));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        Assert.Equal("GOOD.CAB", Assert.Single(reader.List(_ => { }, Ct)).Path);
        Assert.Contains(reader.Notes, note => note.ToString().Contains("BAD.CAB", StringComparison.Ordinal) &&
            note.ToString().Contains("it is not a cabinet", StringComparison.Ordinal));
        Assert.Equal([files.Path("host.msi"), files.Path("GOOD.CAB")], reader.Rediscover());
        Assert.Equal([files.Path("host.msi"), files.Path("GOOD.CAB")], reader.Rediscover());
        files.Set("LATER.CAB", valid);
        Assert.Throws<IOException>(() => reader.Rediscover());
    }

    [Fact]
    public void A_hard_link_to_the_package_is_not_followed_as_an_external_cabinet()
    {
        string host = Write("host.msi", MsiTestTableWriter.Build(["ALIAS.MSI", "GOOD.CAB"]));
        string alias = Path.Combine(directory.Path, "ALIAS.MSI");
        bool linked = OperatingSystem.IsWindows()
            ? CreateHardLinkWindows(alias, host, 0)
            : CreateHardLinkUnix(host, alias) == 0;
        Assert.True(linked, $"Hard-link creation failed: {Marshal.GetLastPInvokeError()}");
        string good = Write("GOOD.CAB", CabFixtures.B0().Build());
        using var reader = EmbeddedCabinetHostReader.Open(host, null, Ct, allowCabSiblings: true);
        Assert.Equal("GOOD.CAB", Assert.Single(reader.List(_ => { }, Ct)).Path);
        Assert.Contains(reader.Notes, note => note.ToString().Contains("ALIAS.MSI", StringComparison.Ordinal) &&
            note.ToString().Contains("its name is not one FileCat follows", StringComparison.Ordinal));
        Assert.Equal([host, good], reader.Rediscover());
    }

    [Fact]
    public void Rediscovery_refuses_a_replaced_parent_and_retains_the_opened_cabinet()
    {
        string active = Path.Combine(directory.Path, "selected");
        string replacement = Path.Combine(directory.Path, "replacement");
        Directory.CreateDirectory(active);
        Directory.CreateDirectory(replacement);
        byte[] package = MsiTestTableWriter.Build(["GOOD.CAB"]);
        byte[] cabinet = CabFixtures.B0().Build();
        foreach (string folder in new[] { active, replacement })
        {
            File.WriteAllBytes(Path.Combine(folder, "host.msi"), package);
            File.WriteAllBytes(Path.Combine(folder, "GOOD.CAB"), cabinet);
        }
        using var reader = EmbeddedCabinetHostReader.Open(Path.Combine(active, "host.msi"),
            null, Ct, allowCabSiblings: true);
        Assert.Equal("GOOD.CAB", Assert.Single(reader.List(_ => { }, Ct)).Path);
        Assert.Equal(2, reader.Rediscover().Count);
        Exception? moveError = Record.Exception(() => Directory.Move(active, Path.Combine(directory.Path, "retired")));
        if (moveError is null)
        {
            Directory.Move(replacement, active);
            Assert.Throws<IOException>(() => reader.Rediscover());
        }
        else
        {
            Assert.True(OperatingSystem.IsWindows());
            Assert.True(moveError is IOException or UnauthorizedAccessException, moveError.ToString());
            Assert.Equal(2, reader.Rediscover().Count);
        }
        using var member = reader.Open(0, Ct);
        Assert.Equal(cabinet, ReadAll(member));
    }

    [Fact]
    public void A_cut_overlay_with_no_candidates_reports_the_cut_without_a_member()
    {
        var image = PeTestBuilder.Build(overlay: new byte[PeCabinetLocator.MaxOverlayScan + 64]);
        var files = new MemoryFiles(("empty.exe", image.Bytes));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("empty.exe"), files, Ct);
        Assert.Equal(0, reader.CabinetCount);
        Assert.True(reader.Cut);
        var warnings = new List<string>();
        Assert.Empty(reader.List(warning => warnings.Add(warning), Ct));
        Assert.Single(warnings);
    }

    [Fact]
    public void A_member_opens_through_the_existing_nested_archive_spool()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] cab = CabFixtures.B0().Build();
        using var fixture = new CabProviderFixture(PeTestBuilder.Build(resourceCabinet: cab).Bytes, "host.exe");
        Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
        var member = Assert.Single(fixture.List(host).Entries);
        Location nested = fixture.Archives.GetChildLocation(host, member)!;
        Assert.Equal("RCDATA-CABINET-1033.cab", member.Name);
        Assert.Equal(["a.txt", "b.txt"], fixture.List(nested).Entries.Select(e => e.Name).Order());
        Assert.Equal("bravo"u8.ToArray(), fixture.Read(nested, "b.txt"));
    }

    [Fact]
    public void An_elevated_host_warns_and_refuses_nested_open_but_allows_a_cabinet_copy()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        using var fixture = new CabProviderFixture(PeTestBuilder.Build(resourceCabinet: cabinet).Bytes, "host.exe");
        using var authority = ProcessAuthorityScopes.ElevatedOrRoot(true);
        Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
        var listing = fixture.List(host);
        Assert.Contains(listing.Notes, note => note.Contains("cannot open these cabinets in place", StringComparison.Ordinal));
        var member = Assert.Single(listing.Entries);
        Location nested = fixture.Archives.GetChildLocation(host, member)!;
        Assert.Contains("because they require a user-local spool.",
            Assert.Throws<IOException>(() => fixture.List(nested)).Message);
        Assert.Equal(cabinet, fixture.Read(host, member.Name));
    }

    [Fact]
    public void A_cabinet_copied_out_of_its_host_opens_as_an_ordinary_cabinet()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        using var fixture = new CabProviderFixture(PeTestBuilder.Build(resourceCabinet: cabinet).Bytes, "host.exe");
        Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
        var member = Assert.Single(fixture.List(host).Entries);
        string copy = fixture.FileAt("copied.cab");
        File.WriteAllBytes(copy, fixture.Read(host, member.Name));
        Assert.Equal(cabinet, File.ReadAllBytes(copy));
        Location ordinary = ArchiveProvider.ForFile(copy, ArchiveKind.Cab);
        Assert.Equal(["a.txt", "b.txt"], fixture.List(ordinary).Entries.Select(entry => entry.Name));
        Assert.Equal("bravo"u8.ToArray(), fixture.Read(ordinary, "b.txt"));
    }

    [Fact]
    public void A_reopened_host_computes_the_same_names_and_reports_a_name_that_is_gone()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        using var fixture = new CabProviderFixture(PeTestBuilder.Build(resourceCabinet: cabinet, overlay: cabinet).Bytes,
            "host.exe");
        Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
        string[] before = fixture.List(host).Entries.Select(entry => entry.Name).ToArray();
        fixture.Archives.Release(fixture.Path);
        Assert.Equal(before, fixture.List(host).Entries.Select(entry => entry.Name));

        File.WriteAllBytes(fixture.Path, PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        fixture.Archives.Release(fixture.Path);
        Assert.Equal(["RCDATA-CABINET-1033.cab"], fixture.List(host).Entries.Select(entry => entry.Name));
        string vanished = Assert.Single(before, name => name.StartsWith("overlay-", StringComparison.Ordinal));
        Assert.Contains($"“{vanished}” is not in the archive.",
            Assert.Throws<FileNotFoundException>(() => fixture.Read(host, vanished)).Message);
    }

    [Fact]
    public void A_mini_stream_cabinet_reads_through_its_sector_chain()
    {
        byte[] cabinet = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Build();
        string path = Write("mini.msi", new CompoundFileTestWriter().AddStream("mini.cab", cabinet).Build());
        using var reader = EmbeddedCabinetHostReader.Open(path, null, Ct, allowCabSiblings: false);
        Assert.Equal("mini.cab", Assert.Single(reader.List(_ => { }, Ct)).Path);
        using var content = reader.Open(0, Ct);
        Assert.Equal(cabinet, ReadAll(content));
    }

    [Fact]
    public void Mini_stream_and_fragmented_cabinets_spool_to_their_exact_bytes()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] mini = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Build();
        byte[] plain = Enumerable.Range(0, 6000).Select(i => (byte)(i * 37)).ToArray();
        byte[] large = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(plain))
            .AddFile("data.bin", 0, 0, (uint)plain.Length).Build();
        byte[] fragmented = new CompoundFileTestWriter().AddStream("large.cab", large).Build();
        int fatSector = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(fragmented.AsSpan(76)));
        int fatAt = (fatSector + 1) * 512;
        int first = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(fragmented.AsSpan(512 + 128 + 116)));
        int second = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(fragmented.AsSpan(fatAt + first * 4)));
        int third = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(fragmented.AsSpan(fatAt + second * 4)));
        uint fourth = BinaryPrimitives.ReadUInt32LittleEndian(fragmented.AsSpan(fatAt + third * 4));
        byte[] saved = fragmented.AsSpan((second + 1) * 512, 512).ToArray();
        fragmented.AsSpan((third + 1) * 512, 512).CopyTo(fragmented.AsSpan((second + 1) * 512, 512));
        saved.CopyTo(fragmented, (third + 1) * 512);
        BinaryPrimitives.WriteUInt32LittleEndian(fragmented.AsSpan(fatAt + first * 4), (uint)third);
        BinaryPrimitives.WriteUInt32LittleEndian(fragmented.AsSpan(fatAt + third * 4), (uint)second);
        BinaryPrimitives.WriteUInt32LittleEndian(fragmented.AsSpan(fatAt + second * 4), fourth);

        foreach ((string name, byte[] package, byte[] cabinet) in new[]
                 {
                     ("mini.msi", new CompoundFileTestWriter().AddStream("mini.cab", mini).Build(), mini),
                     ("fragmented.msi", fragmented, large),
                 })
        {
            var files = new MemoryFiles((name, package));
            using (var reader = EmbeddedCabinetHostReader.Open(files.Path(name), files, Ct))
            {
                Assert.Single(reader.List(_ => { }, Ct));
                using var content = reader.Open(0, Ct);
                Assert.Equal(SHA256.HashData(cabinet), SHA256.HashData(ReadAll(content)));
            }
            using var fixture = new CabProviderFixture(package, name);
            Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
            var member = Assert.Single(fixture.List(host).Entries);
            Assert.Equal(SHA256.HashData(cabinet), SHA256.HashData(fixture.Read(host, member.Name)));
            Location nested = fixture.Archives.GetChildLocation(host, member)!;
            Assert.Single(fixture.List(nested).Entries);
            if (name == "fragmented.msi") Assert.Equal(plain, fixture.Read(nested, "data.bin"));
        }
    }

    [Fact]
    public void Unsafe_missing_and_invalid_external_names_add_notes_without_following_them()
    {
        byte[] package = MsiTestTableWriter.Build(["GOOD.CAB", "BAD.CAB", "MISSING.CAB", "sub\\X.CAB",
            "..", "A:B.CAB", "host.msi", "ALIAS.CAB"]);
        var files = new MemoryFiles(("host.msi", package), ("GOOD.CAB", CabFixtures.B0().Build()),
            ("BAD.CAB", "not a cabinet"u8.ToArray()), ("ALIAS.CAB", CabFixtures.B0().Build()));
        files.Alias("ALIAS.CAB", "host.msi");
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        Assert.Equal("GOOD.CAB", Assert.Single(reader.List(_ => { }, Ct)).Path);
        Assert.Equal(7, reader.Notes.Count(note => note.ToString().Contains("but it cannot be opened:", StringComparison.Ordinal)));
        Assert.Equal(1, files.Listings);
        Assert.Equal([("host.msi", true), ("GOOD.CAB", false), ("BAD.CAB", false)], files.Opened);
        Assert.Equal(1, files.Opened.Count(open => open.Name == "host.msi"));
    }

    [Fact]
    public void External_cabinet_failures_keep_their_distinct_notes()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        string[] requests = ["MISSING.CAB", "mixed.cab", "IO.CAB", "DENIED.CAB", "BAD.CAB",
            "sub\\X.CAB", "..", "A:B.CAB", "x\u0081.cab", "x\uFFFD.cab", "host.msi", "LONGNAME1.CAB"];
        var files = new MemoryFiles(("host.msi", MsiTestTableWriter.Build(requests)),
            ("MiXeD.CAB", cabinet), ("MIXED.CAB", cabinet), ("IO.CAB", cabinet),
            ("DENIED.CAB", cabinet), ("BAD.CAB", "not a cabinet"u8.ToArray()),
            ("LONGNAME1.CAB", cabinet));
        files.FailOpen("IO.CAB", unauthorized: false);
        files.FailOpen("DENIED.CAB", unauthorized: true);
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        Assert.Equal("LONGNAME1.CAB", Assert.Single(reader.List(_ => { }, Ct)).Path);
        Assert.Equal(1, files.Listings);
        foreach ((string name, string reason) in new[]
                 {
                     ("MISSING.CAB", "it was not found"),
                     ("mixed.cab", "more than one file matches its name"),
                     ("IO.CAB", "it could not be opened as a regular file"),
                     ("DENIED.CAB", "it could not be opened as a regular file"),
                     ("BAD.CAB", "it is not a cabinet"),
                     ("sub\\X.CAB", "its name is not one FileCat follows"),
                     ("..", "its name is not one FileCat follows"),
                     ("A:B.CAB", "its name is not one FileCat follows"),
                     ("x\u0081.cab", "its name is not one FileCat follows"),
                     ("x\uFFFD.cab", "its name is not one FileCat follows"),
                     ("host.msi", "its name is not one FileCat follows"),
                 })
            Assert.Contains(reader.Notes, note => note.ToString().Contains($"“{CabTexts.ShortName(name)}”", StringComparison.Ordinal) &&
                note.ToString().Contains(reason, StringComparison.Ordinal));
        Assert.DoesNotContain(files.Opened, opened => !opened.Follow &&
            (opened.Name is "sub\\X.CAB" or ".." or "A:B.CAB" or "x\u0081.cab" or "x\uFFFD.cab"));
    }

    [Fact]
    public void Sixty_four_external_names_are_tried_whether_or_not_they_open()
    {
        string[] names = [.. Enumerable.Range(0, 64).Select(i => $"M{i:00}.CAB"), "LAST.CAB"];
        var exactlySixtyFour = new MemoryFiles(("exact.msi", MsiTestTableWriter.Build(names[..64])));
        using (var complete = EmbeddedCabinetHostReader.Open(exactlySixtyFour.Path("exact.msi"), exactlySixtyFour, Ct))
        {
            Assert.False(complete.Cut);
            Assert.Equal(64, complete.Notes.Count(note => note.ToString().Contains("but it cannot be opened:", StringComparison.Ordinal)));
        }
        var files = new MemoryFiles(("host.msi", MsiTestTableWriter.Build(names)),
            ("LAST.CAB", CabFixtures.B0().Build()));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        var warnings = new List<string>();
        Assert.Empty(reader.List(warning => warnings.Add(warning), Ct));
        Assert.True(reader.Cut);
        Assert.Single(warnings);
        Assert.Equal(64, reader.Notes.Count(note => note.ToString().Contains("but it cannot be opened:", StringComparison.Ordinal)));
        Assert.DoesNotContain(files.Opened, open => open.Name == "LAST.CAB");
    }

    [Fact]
    public void Unreadable_tables_keep_the_package_streams_with_note_CAB_H_05()
    {
        byte[] original = MsiTestTableWriter.Build(["MISSING.CAB"], badReference: true);
        using var originalStream = new MemoryStream(original);
        using var package = CompoundFileReader.Open(new CabStreamSource(originalStream), new HostBudget(original.Length), Ct);
        var writer = new CompoundFileTestWriter();
        foreach (var entry in package.RootStreams)
        {
            using var stream = package.OpenStream(entry, Ct);
            writer.AddStream(entry.RawName, ReadAll(stream));
        }
        writer.AddStream("Data1.cab", CabFixtures.B0().Build());
        byte[] tables = writer.Build(4);
        using var file = new MemoryStream(tables);
        using var compound = CompoundFileReader.Open(new CabStreamSource(file), new HostBudget(tables.Length), Ct);
        Assert.Null(MsiCabinetIndex.ExternalCabinets(compound, Ct));
        var files = new MemoryFiles(("host.msi", tables));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        Assert.Contains("This package's tables could not be read, so cabinets stored beside it are not listed.", reader.Notes.Shown());
        Assert.Equal(1, reader.CabinetCount);
        Assert.Equal("Data1.cab", Assert.Single(reader.List(_ => { }, Ct)).Path);
        Assert.DoesNotContain(files.Opened, opened => opened.Name == "MISSING.CAB");
    }

    [Fact]
    public void A_package_whose_Media_table_has_no_rows_names_no_cabinet_beside_it_and_has_no_CAB_H_05()
    {
        // A table without rows has no stream. A database without a Media stream names no cabinet beside the package:
        // its tables were read, so there is no CAB-H-05.
        byte[] original = MsiTestTableWriter.Build(["one.cab"]);
        using var originalStream = new MemoryStream(original);
        using var source = CompoundFileReader.Open(new CabStreamSource(originalStream), new HostBudget(original.Length), Ct);
        var writer = new CompoundFileTestWriter();
        foreach (var entry in source.RootStreams)
        {
            if (MsiCabinetIndex.DecodeStreamName(entry.RawName, out bool table) == "Media" && table) continue;
            using var stream = source.OpenStream(entry, Ct);
            writer.AddStream(entry.RawName, ReadAll(stream));
        }
        writer.AddStream("Data1.cab", CabFixtures.B0().Build());
        byte[] package = writer.Build(4);
        using var file = new MemoryStream(package);
        using var compound = CompoundFileReader.Open(new CabStreamSource(file), new HostBudget(package.Length), Ct);
        Assert.Empty(MsiCabinetIndex.ExternalCabinets(compound, Ct)!);
        var files = new MemoryFiles(("host.msi", package));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
        Assert.Equal("Data1.cab", Assert.Single(reader.List(_ => { }, Ct)).Path);
        Assert.DoesNotContain(CabUiText.Text("CAB-H-05"), reader.Notes.Shown());
        Assert.False(reader.Cut);
    }

    [Fact]
    public async Task Damaged_hosts_are_refused_or_listed_never_crashed_on()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        (string Name, byte[] Bytes)[] originals =
        [
            ("pe.exe", PeTestBuilder.Build(resourceCabinet: cabinet, overlay: cabinet).Bytes),
            ("msi.msi", File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Installer.msi"))),
        ];
        foreach ((string name, byte[] original) in originals)
        for (int round = 0; round < 100; round++)
        {
            var random = new Random(round * 7919 + name.Length * 31);
            byte[] damaged = (byte[])original.Clone();
            int flips = 1 + random.Next(round < 20 ? 4 : 32);
            for (int flip = 0; flip < flips; flip++)
            {
                int at = random.Next(3) switch
                {
                    0 => random.Next(Math.Min(damaged.Length, 1024)),
                    1 => damaged.Length - 1 - random.Next(Math.Min(damaged.Length, 1024)),
                    _ => random.Next(damaged.Length),
                };
                damaged[at] = random.Next(3) switch
                {
                    0 => 0xFF,
                    1 => 0,
                    _ => (byte)random.Next(256),
                };
            }
            if (random.Next(16) == 0) damaged = damaged[..random.Next(1, damaged.Length)];
            var files = new MemoryFiles((name, damaged));
            long allocated = 0;
            Task check = Task.Run(() =>
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    using var reader = EmbeddedCabinetHostReader.Open(files.Path(name), files, Ct);
                    foreach (var member in reader.List(_ => { }, Ct))
                    {
                        using var stream = reader.Open(member.Index, Ct);
                        byte[] buffer = new byte[32768];
                        long remaining = Math.Min(stream.Length, 1 << 20);
                        while (remaining > 0)
                        {
                            int count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                            if (count == 0) break;
                            remaining -= count;
                        }
                    }
                }
                catch (Exception error) when (error is InvalidDataException or IOException) { }
                finally { allocated = GC.GetAllocatedBytesForCurrentThread() - before; }
            }, Ct);
            await check.WaitAsync(TimeSpan.FromSeconds(60), Ct);
            Assert.InRange(allocated, 0, 512L << 20);
        }
    }

    [Fact]
    public void External_cabinets_follow_the_neighbour_rules_and_each_failure_is_note_CAB_H_06()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] cabinet = CabFixtures.B0().Build();
        byte[] notCabinet = (byte[])cabinet.Clone();
        notCabinet[24] = 2; // MSCF with version 1.2: the first 26 bytes do not satisfy LooksLikeCabinet
        Assert.False(CabHeader.LooksLikeCabinet(notCabinet.AsSpan(0, 26)));
        string backslash = ((char)92).ToString(), control = "x" + (char)0x81 + ".cab";
        var failures = new (string Value, string Shown, string Reason)[]
        {
            ("MISSING.CAB", "MISSING.CAB", "it was not found"),
            ("mixed.cab", "mixed.cab", "more than one file matches its name"),
            ("IO.CAB", "IO.CAB", "it could not be opened as a regular file"),
            ("DENIED.CAB", "DENIED.CAB", "it could not be opened as a regular file"),
            ("BAD.CAB", "BAD.CAB", "it is not a cabinet"),
            ("sub" + backslash + "X.CAB", "sub" + backslash + "X.CAB", "its name is not one FileCat follows"),
            ("..", "..", "its name is not one FileCat follows"),
            ("A:B.CAB", "A:B.CAB", "its name is not one FileCat follows"),
            (control, "x" + backslash + "u0081.cab", "its name is not one FileCat follows"), // UI_TEXT.md §1: escaped
            ("host.msi", "host.msi", "its name is not one FileCat follows"),
        };
        var files = new MemoryFiles(("host.msi", MsiTestTableWriter.Build([.. failures.Select(f => f.Value), "LONGNAME1.CAB"])),
            ("MiXeD.CAB", cabinet), ("MIXED.CAB", cabinet), ("IO.CAB", cabinet), ("DENIED.CAB", cabinet),
            ("BAD.CAB", notCabinet), ("LONGNAME1.CAB", cabinet));
        files.FailOpen("IO.CAB", unauthorized: false);
        files.FailOpen("DENIED.CAB", unauthorized: true);
        using (var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct))
        {
            var warnings = new List<string>();
            // A name longer than 8.3 is opened and is a member.
            Assert.Equal("LONGNAME1.CAB", Assert.Single(reader.List(warning => warnings.Add(warning), Ct)).Path);
            Assert.Empty(warnings);
            // Not members, each with exactly one note CAB-H-06: its Media value and its reason of UI_TEXT.md §8.4.
            Assert.Equal([CabUiText.Text("CAB-H-03"), .. failures.Select(f => Note(f.Shown, f.Reason))], reader.Notes.Shown());
            // Beside the package only: after the host file, every request is a plain name of the package's directory,
            // asked for without following a final link; the refused names were never asked for.
            string directory = Path.GetDirectoryName(files.Path("host.msi"))!;
            Assert.Equal((files.Path("host.msi"), true), files.Requests[0]);
            Assert.All(files.Requests.Skip(1), request =>
            {
                Assert.False(request.Follow);
                Assert.True(CabNames.IsNeighbourName(Path.GetFileName(request.Path)));
                Assert.Equal(Path.Combine(directory, Path.GetFileName(request.Path)), request.Path);
            });
            Assert.Equal(["IO.CAB", "DENIED.CAB", "BAD.CAB", "LONGNAME1.CAB"],
                files.Requests.Skip(1).Select(request => Path.GetFileName(request.Path)));
            Assert.Equal(1, files.Listings);
        }

        // The value with U+FFFD that ExternalCabinets returns for a name in another code page: never asked for.
        byte[] highByte = [0x9e, (byte)'e', (byte)'n', (byte)'a', (byte)'.', (byte)'c', (byte)'a', (byte)'b'];
        string replaced = (char)0xFFFD + "ena.cab";
        var codePage = new MemoryFiles(("cp.msi", MsiTestTableWriter.Build(["placeholder", "LONGNAME1.CAB"],
            codePage: 1250, replacementValue: highByte)), ("LONGNAME1.CAB", cabinet), (replaced, cabinet), ("ena.cab", cabinet));
        using (var file = CompoundFileReader.Open(new PeTestBuilder.Source(codePage.Content("cp.msi")),
            new HostBudget(codePage.Content("cp.msi").Length), Ct))
            Assert.Equal([replaced, "LONGNAME1.CAB"], MsiCabinetIndex.ExternalCabinets(file, Ct));
        using (var reader = EmbeddedCabinetHostReader.Open(codePage.Path("cp.msi"), codePage, Ct))
        {
            Assert.Equal("LONGNAME1.CAB", Assert.Single(reader.List(_ => { }, Ct)).Path);
            Assert.Equal([CabUiText.Text("CAB-H-03"), Note(replaced, "its name is not one FileCat follows")], reader.Notes.Shown());
            Assert.Equal([("cp.msi", true), ("LONGNAME1.CAB", false)], codePage.Opened);
        }

        static string Note(string name, string reason) =>
            CabUiText.Fill("CAB-H-06", [new("name", name), new("reason", reason)]);
    }

    [Fact]
    public void Unreadable_tables_keep_the_package_s_streams_with_note_CAB_H_05()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] cabinet = CabFixtures.B0().Build();
        // H:msi-built whose Media table has a string reference out of range, with two cabinet streams, and the
        // cabinets its other rows name lying beside it.
        foreach (byte[] tables in new[]
                 {
                     MsiTestTableWriter.Build(["ONE.CAB", "TWO.CAB"], badReference: true),
                     MsiTestTableWriter.Build(["ONE.CAB", "TWO.CAB"], badMediaRowWidth: true),
                 })
        {
            var writer = new CompoundFileTestWriter();
            foreach (var (name, bytes) in RootStreams(tables)) writer.AddStream(name, bytes);
            byte[] package = writer.AddStream("Data1.cab", cabinet).AddStream("Data2.cab", cabinet).Build(4);
            using (var compound = CompoundFileReader.Open(new PeTestBuilder.Source(package), new HostBudget(package.Length), Ct))
                Assert.Null(MsiCabinetIndex.ExternalCabinets(compound, Ct));
            var files = new MemoryFiles(("host.msi", package), ("ONE.CAB", cabinet), ("TWO.CAB", cabinet));
            using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
            var warnings = new List<string>();
            // The cabinet streams are listed; no external cabinet is, although they are there.
            Assert.Equal(["Data1.cab", "Data2.cab"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Empty(warnings);
            Assert.False(reader.Cut);
            Assert.Equal([CabUiText.Text("CAB-H-03"), CabUiText.Text("CAB-H-05")], reader.Notes.Shown());
            Assert.Equal([files.Path("host.msi")], reader.VolumePaths);
            Assert.Equal([("host.msi", true)], files.Opened);
            Assert.Equal(0, files.Listings);
        }
    }

    [Fact]
    public void At_most_64_cabinets_are_listed_and_the_cut_is_a_warning()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] cabinet = CabFixtures.B0().Build();
        string cutWarning = CabUiText.Text("CAB-H-04");
        foreach (int count in new[] { 64, 65 })
        {
            bool cut = count > HostBudget.MaxCabinets;
            // H:pe-many: resources that are cabinets, each its own range.
            var program = PeTestBuilder.BuildResources([.. Enumerable.Range(0, count).SelectMany(_ => cabinet)],
                [.. Enumerable.Range(0, count).Select(i => (i * cabinet.Length, cabinet.Length))]);
            Check(new MemoryFiles(("many.exe", program.Bytes)), "many.exe",
                [.. Enumerable.Range(0, 64).Select(i => $"RCDATA-CABINET-{1033 + i}.cab")]);

            // Package streams.
            var streams = new CompoundFileTestWriter();
            for (int i = 0; i < count; i++) streams.AddStream($"S{i:D2}.cab", cabinet);
            Check(new MemoryFiles(("streams.msi", streams.Build(4))), "streams.msi",
                [.. Enumerable.Range(0, 64).Select(i => $"S{i:D2}.cab")]);

            // 40 package streams and cabinets beside the package count together: 24 beside make 64, 30 make 70.
            string[] beside = [.. Enumerable.Range(0, cut ? 30 : 24).Select(i => $"E{i:D2}.CAB")];
            var writer = new CompoundFileTestWriter();
            foreach (var (name, bytes) in RootStreams(MsiTestTableWriter.Build(beside))) writer.AddStream(name, bytes);
            for (int i = 0; i < 40; i++) writer.AddStream($"S{i:D2}.cab", cabinet);
            Check(new MemoryFiles([("both.msi", writer.Build(4)), .. beside.Select(name => (name, cabinet))]), "both.msi",
                [.. Enumerable.Range(0, 40).Select(i => $"S{i:D2}.cab"), .. beside.Take(24)]);

            void Check(MemoryFiles files, string host, string[] members)
            {
                using var reader = EmbeddedCabinetHostReader.Open(files.Path(host), files, Ct);
                var warnings = new List<string>();
                Assert.Equal(members, reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
                Assert.Equal(HostBudget.MaxCabinets, reader.CabinetCount);
                Assert.Equal(cut, reader.Cut);
                // CAB-H-04 is a warning (the listing is incomplete), never a note.
                Assert.Equal(cut ? [cutWarning] : Array.Empty<string>(), warnings);
                Assert.DoesNotContain(cutWarning, reader.Notes.Shown());
            }
        }

        // Through the provider the warning is the listing's issue, so the listing is incomplete.
        foreach (int count in new[] { 64, 65 })
        {
            var program = PeTestBuilder.BuildResources([.. Enumerable.Range(0, count).SelectMany(_ => cabinet)],
                [.. Enumerable.Range(0, count).Select(i => (i * cabinet.Length, cabinet.Length))]);
            using var fixture = new CabProviderFixture(program.Bytes, "many.exe");
            var listing = fixture.List(ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets));
            Assert.Equal(HostBudget.MaxCabinets, listing.Entries.Count);
            Assert.Equal(count > HostBudget.MaxCabinets ? [cutWarning] : Array.Empty<string>(), listing.Issues);
        }
    }

    [Fact]
    public async Task An_elevated_FileCat_gets_note_CAB_H_07_and_cannot_enter_a_member()
    {
        // No test run is elevated: the shared scope assumes an administrator window or root (TESTS.md §1.1), through
        // ProcessAuthority's injection point, which every decision of the elevated case reads.
        byte[] cabinet = CabFixtures.B0().Build();
        byte[] program = PeTestBuilder.Build(resourceCabinet: cabinet).Bytes; // H:pe-rcdata
        string authorityText = ProcessAuthorityScopes.RunningAs;
        string note = CabUiText.Text("CAB-H-07", choice: OperatingSystem.IsWindows() ? "administrator" : "root");
        Assert.StartsWith($"FileCat runs {authorityText} and ", note, StringComparison.Ordinal);
        using (var fixture = new CabProviderFixture(program, "host.exe"))
        {
            using var elevated = ProcessAuthorityScopes.ElevatedOrRoot(true);
            Assert.True(FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot);
            Assert.Equal(authorityText, FileCat.Core.State.ProcessAuthority.Account == FileCat.Core.State.ElevatedAccount.Administrator ? "as administrator" : "as root");
            Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
            var listing = fixture.List(host);
            Assert.Equal([note], listing.Notes);
            Assert.Empty(listing.Issues);
            var member = Assert.Single(listing.Entries);
            Assert.Equal("RCDATA-CABINET-1033.cab", member.Name);
            // Entering the member: the existing refusal of a nested archive, with the same authority.
            Location nested = fixture.Archives.GetChildLocation(host, member)!;
            Assert.Equal($"Nested archives cannot be opened while FileCat runs {authorityText} because they require a user-local spool.",
                Assert.Throws<IOException>(() => fixture.List(nested)).Message);
            // F5 of the member: an ordinary copy, which needs no spool.
            var observed = new AuthorityRecordingFiles();
            string destination = Directory.CreateDirectory(fixture.FileAt("copied")).FullName;
            var job = new FileCat.Core.Jobs.JobManager(observed, fixture.Providers, fixture.FileAt("journal")).Submit(
                new FileCat.Core.Jobs.JobRequest
                {
                    Kind = FileCat.Core.Jobs.JobKind.Extract,
                    Sources = [fixture.Archives.GetItemRef(host, member)],
                    Destination = Location.FileSystem(destination),
                });
            while (!FileCat.Core.Jobs.JobStateExtensions.IsFinished(job.State)) await Task.Delay(10, Ct);
            Assert.Empty(job.Issues);
            Assert.Equal(FileCat.Core.Jobs.JobState.Completed, job.State);
            Assert.Equal(cabinet, File.ReadAllBytes(Path.Combine(destination, member.Name)));
            Assert.NotEmpty(observed.Authority);
            Assert.All(observed.Authority, Assert.True); // the job ran under the assumed authority
        }
        using (var fixture = new CabProviderFixture(program, "host.exe"))
        {
            using var ordinary = ProcessAuthorityScopes.Ordinary();
            Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
            var listing = fixture.List(host);
            Assert.Empty(listing.Notes);
            var member = Assert.Single(listing.Entries);
            Assert.Equal(["a.txt", "b.txt"], fixture.List(fixture.Archives.GetChildLocation(host, member)!).Entries
                .Select(entry => entry.Name).Order());
        }
    }

    [Fact]
    public void The_host_file_and_its_external_cabinets_are_volumes()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] package = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Installer.msi")); // H:msi
        byte[] external = File.ReadAllBytes(CabFixtures.Committed("FCEXT1.CAB"));
        string path = Write("fixture.msi", package);
        string sibling = Write("FCEXT1.CAB", external);

        // VolumePaths: the host file, then the external cabinet that was opened; both are held as volume streams.
        // Rediscover resolves the same paths again and opens no file.
        using (var disk = new CabDiskFiles(null, allowCabSiblings: true, Ct))
        {
            var files = new RecordingFiles(disk);
            using var reader = EmbeddedCabinetHostReader.Open(path, files, Ct);
            Assert.Equal(["sample.cab", "FCEXT1.CAB"], reader.List(_ => { }, Ct).Select(member => member.Path));
            Assert.Equal([path, sibling], reader.VolumePaths);
            Assert.Equal(2, reader.VolumeStreams.Count);
            Assert.Equal([(path, true), (sibling, false)], files.Opened);
            int listings = files.Listings;
            files.Opened.Clear();
            Assert.Equal([path, sibling], reader.Rediscover());
            Assert.Equal([path, sibling], reader.Rediscover());
            Assert.Empty(files.Opened);
            Assert.True(files.Listings > listings);
        }

        // Through the provider: once an external cabinet changes, disappears or appears after a listing, the next
        // listing does not reuse the index of the one before; it shows the cabinet as it is now.
        using var fixture = new CabProviderFixture(package, "fixture.msi");
        string beside = fixture.FileAt("FCEXT1.CAB");
        File.WriteAllBytes(beside, external);
        Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
        Assert.Equal([("sample.cab", 0L), ("FCEXT1.CAB", (long)external.Length)], Rows(fixture.List(host)));
        Assert.Equal([("sample.cab", 0L), ("FCEXT1.CAB", (long)external.Length)], Rows(fixture.List(host)));

        byte[] changed = CabFixtures.B0().Build();
        File.WriteAllBytes(beside, changed);
        Assert.Equal([("sample.cab", 0L), ("FCEXT1.CAB", (long)changed.Length)], Rows(fixture.List(host)));

        File.Delete(beside);
        var gone = fixture.List(host);
        Assert.Equal([("sample.cab", 0L)], Rows(gone));
        Assert.Contains(CabUiText.Fill("CAB-H-06", [new("name", "FCEXT1.CAB"), new("reason", "it was not found")]), gone.Notes);

        File.WriteAllBytes(beside, external);
        var back = fixture.List(host);
        Assert.Equal([("sample.cab", 0L), ("FCEXT1.CAB", (long)external.Length)], Rows(back));
        Assert.DoesNotContain(back.Notes, text => text.StartsWith("The package names the cabinet", StringComparison.Ordinal));

        // The size of the package's own stream is not compared: only the external cabinet's row is followed here.
        static (string, long)[] Rows(CabProviderFixture.Sink sink) =>
            [.. sink.Entries.Select(entry => (entry.Name, entry.Name == "sample.cab" ? 0L : entry.Size))];
    }

    [Fact]
    public async Task A_member_copied_out_is_an_ordinary_cabinet_file()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] cabinet = CabFixtures.B0().Build();
        using var fixture = new CabProviderFixture(PeTestBuilder.Build(resourceCabinet: cabinet).Bytes, "host.exe");
        Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
        var member = Assert.Single(fixture.List(host).Entries);
        // F5: the member is copied out of the host listing into a folder.
        string destination = Directory.CreateDirectory(fixture.FileAt("out")).FullName;
        var job = new FileCat.Core.Jobs.JobManager(fixture.Files, fixture.Providers, fixture.FileAt("journal")).Submit(
            new FileCat.Core.Jobs.JobRequest
            {
                Kind = FileCat.Core.Jobs.JobKind.Extract,
                Sources = [fixture.Archives.GetItemRef(host, member)],
                Destination = Location.FileSystem(destination),
            });
        while (!FileCat.Core.Jobs.JobStateExtensions.IsFinished(job.State)) await Task.Delay(10, Ct);
        Assert.Empty(job.Issues);
        Assert.Equal(FileCat.Core.Jobs.JobState.Completed, job.State);
        string copy = Path.Combine(destination, "RCDATA-CABINET-1033.cab");
        Assert.Equal(cabinet, File.ReadAllBytes(copy));

        // It opens by its name: the folder lists it as an archive, and its location carries no session.
        Assert.Equal(ArchiveKind.Cab, ArchiveFormats.ByName(Path.GetFileName(copy)));
        var row = Assert.Single(fixture.List(Location.FileSystem(destination)).Entries);
        Assert.True(row.Has(EntryFlags.Container));
        Location opened = Assert.IsType<Location>(fixture.Archives.GetContainerLocation(copy));
        Assert.Null(opened.Session);
        var listing = fixture.List(opened);
        Assert.Equal(["a.txt", "b.txt"], listing.Entries.Select(entry => entry.Name));
        Assert.Empty(listing.Issues);
        Assert.Equal("bravo"u8.ToArray(), fixture.Read(opened, "b.txt"));
    }

    [Fact]
    public void A_version_3_cabinet_stream_of_more_than_2097152_sectors_is_listed_through_one_retained_chain()
    {
        // Review E-02: a stream's chain was built for the 26-byte probe and again for the retained descriptor, so a
        // version-3 stream of more than half the retained-index limit (2,097,152 sectors, 1 GiB) was never listed.
        using var authority = ProcessAuthorityScopes.Ordinary();
        const int sectors = 2_500_000; // between 2,097,152 and 4,194,304 sectors of 512 bytes: about 1.2 GiB
        byte[] cabinet = CabFixtures.B0().Build();
        var source = new LargeCompoundFile(cabinet, sectors);

        // One chain per candidate, retained once: the 26-byte peek holds no index, the descriptor all of them.
        var budget = new HostBudget(source.Length);
        using (var file = CompoundFileReader.Open(source, budget, Ct))
        {
            var entry = Assert.Single(file.RootStreams);
            Assert.Equal((long)sectors * 512, entry.Size);
            Assert.True(file.StartsLikeCabinet(entry, Ct));
            Assert.True(budget.TryRetainIndices(HostBudget.MaxRetainedIndices));
            budget.ReleaseIndices(HostBudget.MaxRetainedIndices);
            var descriptor = file.RetainStream(entry, Ct);
            Assert.Equal(sectors, descriptor.Chain.Length);
            Assert.True(budget.TryRetainIndices(HostBudget.MaxRetainedIndices - sectors));
            budget.ReleaseIndices(HostBudget.MaxRetainedIndices - sectors);
            Assert.False(budget.Exhausted);
        }

        // The host listing: the cabinet is listed, the search is complete, and CAB-H-04 is absent.
        var files = new SingleFile("large.msi", () => new SourceStream(source));
        using var reader = EmbeddedCabinetHostReader.Open(files.Path, files, Ct);
        var warnings = new List<string>();
        var member = Assert.Single(reader.List(warning => warnings.Add(warning), Ct));
        Assert.Empty(warnings);
        Assert.False(reader.Cut);
        Assert.Equal("big.cab", member.Path);
        Assert.Equal((long)sectors * 512, member.Size);
        // The package has no tables, hence CAB-H-05; there is no CAB-H-04 anywhere.
        Assert.Equal([CabUiText.Text("CAB-H-03"), CabUiText.Text("CAB-H-05")], reader.Notes.Shown());
        using var stream = reader.Open(0, Ct);
        byte[] head = new byte[cabinet.Length];
        stream.ReadExactly(head);
        Assert.Equal(cabinet, head);
    }

    [Fact]
    public void Exactly_64_cabinet_streams_and_a_later_stream_that_is_no_cabinet_give_no_CAB_H_04()
    {
        // Review E-06: at 64 cabinets a further stream cut the list before it was probed, and, after the first fix, a
        // stream that merely starts with MSCF still did, although it is no candidate (EMBEDDED_AND_SIGNATURES.md §2.2
        // step 5). Encoded Binary names (first unit 0x430B) sort after encoded Data names (0x410D) in raw-name order.
        using var authority = ProcessAuthorityScopes.Ordinary();
        byte[] cabinet = CabFixtures.B0().Build();
        // Members come in the order of the raw (encoded) names.
        string[] data = [.. Enumerable.Range(1, 64).Select(i => $"Data{i:D2}.cab")
            .OrderBy(name => MsiTestTableWriter.EncodeName(name, false), StringComparer.Ordinal)];
        string binary = MsiTestTableWriter.EncodeName("Binary.Icon", false);
        Assert.All(data, name => Assert.True(string.CompareOrdinal(binary, MsiTestTableWriter.EncodeName(name, false)) > 0));
        byte[] versionTwelve = new byte[5000];
        "MSCF"u8.CopyTo(versionTwelve);
        versionTwelve[24] = 2;
        versionTwelve[25] = 1;
        Assert.False(CabHeader.LooksLikeCabinet(versionTwelve.AsSpan(0, 26)));
        // A Binary stream that is no cabinet: arbitrary bytes, and bytes that start with MSCF but are no candidate.
        foreach (var (label, other) in new[]
                 {
                     ("arbitrary bytes", Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray()),
                     ("MSCF with version 1.2", versionTwelve),
                 })
        {
            var writer = new CompoundFileTestWriter();
            foreach (string name in data) writer.AddStream(MsiTestTableWriter.EncodeName(name, false), cabinet);
            var files = new MemoryFiles(("host.msi", writer.AddStream(binary, other).Build()));
            using var reader = EmbeddedCabinetHostReader.Open(files.Path("host.msi"), files, Ct);
            var warnings = new List<string>();
            Assert.Equal(data, reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.True(warnings.Count == 0, $"{label}: {string.Join(" ", warnings)}");
            Assert.False(reader.Cut, label);
            Assert.DoesNotContain(CabUiText.Text("CAB-H-04"), reader.Notes.Shown());
        }
        // Control: a 65th cabinet stream in the Binary stream's place does cut the list, with CAB-H-04.
        var cutWriter = new CompoundFileTestWriter();
        foreach (string name in data) cutWriter.AddStream(MsiTestTableWriter.EncodeName(name, false), cabinet);
        var cutFiles = new MemoryFiles(("cut.msi", cutWriter.AddStream(binary, cabinet).Build()));
        using var cutReader = EmbeddedCabinetHostReader.Open(cutFiles.Path("cut.msi"), cutFiles, Ct);
        var cutWarnings = new List<string>();
        Assert.Equal(data, cutReader.List(warning => cutWarnings.Add(warning), Ct).Select(member => member.Path));
        Assert.True(cutReader.Cut);
        Assert.Equal([CabUiText.Text("CAB-H-04")], cutWarnings);
    }

    /// <summary>The root streams of a package, raw name and bytes, to build a package with more streams.</summary>
    private static List<(string Name, byte[] Bytes)> RootStreams(byte[] package)
    {
        using var file = CompoundFileReader.Open(new PeTestBuilder.Source(package), new HostBudget(package.Length), Ct);
        var streams = new List<(string, byte[])>();
        foreach (var entry in file.RootStreams)
        {
            using var stream = file.OpenStream(entry, Ct);
            streams.Add((entry.RawName, ReadAll(stream)));
        }
        return streams;
    }

    /// <summary>Records what the job's threads see of the process authority while it copies.</summary>
    private sealed class AuthorityRecordingFiles : IdentityAwareTestFiles
    {
        internal System.Collections.Concurrent.ConcurrentQueue<bool> Authority { get; } = new();
        public override string? ReadOriginMark(string path)
        {
            Authority.Enqueue(FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot);
            return base.ReadOriginMark(path);
        }
        public override void Move(string source, string destination, bool replaceExisting, bool writeThrough = false)
        {
            Authority.Enqueue(FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot);
            base.Move(source, destination, replaceExisting, writeThrough);
        }
    }

    /// <summary>The file access of the disk, recording what the reader opens and how often it lists the directory.</summary>
    private sealed class RecordingFiles(ICabFileAccess inner) : ICabFileAccess
    {
        internal List<(string Path, bool Follow)> Opened { get; } = [];
        internal int Listings { get; private set; }
        public Stream OpenRead(string path, bool followFinalLink)
        {
            Opened.Add((path, followFinalLink));
            return inner.OpenRead(path, followFinalLink);
        }
        public IReadOnlyList<string> ListNames(string directory)
        {
            Listings++;
            return inner.ListNames(directory);
        }
        public CabLeafState ObserveLeaf(string leaf) => inner.ObserveLeaf(leaf);
    }

    /// <summary>A directory that holds one host file, served by a stream factory.</summary>
    private sealed class SingleFile(string name, Func<Stream> open) : ICabFileAccess
    {
        internal string Path => System.IO.Path.Combine("virtual", name);
        public Stream OpenRead(string path, bool followFinalLink) =>
            followFinalLink && path == Path ? open() : throw new FileNotFoundException("Not in the test directory.");
        public IReadOnlyList<string> ListNames(string directory) => [name];
        public CabLeafState ObserveLeaf(string leaf) => new(leaf, false, null, 0, null);
    }

    /// <summary>A seekable, read-only stream over a generated source.</summary>
    private sealed class SourceStream(ICabSource source) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get; set; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Clamp(Length - Position, 0, buffer.Length);
            source.ReadExactly(Position, buffer[..count]);
            Position += count;
            return count;
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A generated version-3 installer package (512-byte sectors) with one root stream, <c>big.cab</c>, whose chain runs
    /// through <paramref name="sectors"/> consecutive sectors and which starts with <paramref name="cabinet"/>. Sector 0 is
    /// the directory, sectors 1 to <paramref name="sectors"/> the stream, then the FAT sectors and the DIFAT sectors.
    /// Bytes are computed when read.
    /// </summary>
    private sealed class LargeCompoundFile : ICabSource
    {
        private const uint End = 0xffff_fffe, Free = 0xffff_ffff, FatMark = 0xffff_fffd, DifatMark = 0xffff_fffc;
        private readonly byte[] cabinet;
        private readonly long streamSectors, fatSectors, difatSectors, total;

        internal LargeCompoundFile(byte[] cabinet, long sectors)
        {
            this.cabinet = cabinet;
            streamSectors = sectors;
            long fat = 1, difat = 0;
            while (true)
            {
                long all = 1 + sectors + fat + difat;
                long nextFat = (all + 127) / 128, nextDifat = Math.Max(0, (nextFat - 109 + 126) / 127);
                if (nextFat == fat && nextDifat == difat) break;
                (fat, difat) = (nextFat, nextDifat);
            }
            (fatSectors, difatSectors) = (fat, difat);
            total = 1 + sectors + fat + difat;
        }

        public long Length => (total + 1) * 512;

        public void ReadExactly(long offset, Span<byte> buffer)
        {
            if (offset < 0 || buffer.Length > Length - offset) throw new EndOfStreamException();
            Span<byte> sector = stackalloc byte[512];
            while (!buffer.IsEmpty)
            {
                long index = offset / 512 - 1;
                int inside = (int)(offset % 512), piece = Math.Min(buffer.Length, 512 - inside);
                Fill(index, sector);
                sector.Slice(inside, piece).CopyTo(buffer);
                buffer = buffer[piece..];
                offset += piece;
            }
        }

        private void Fill(long index, Span<byte> sector)
        {
            sector.Clear();
            long fatAt = 1 + streamSectors, difatAt = fatAt + fatSectors;
            if (index < 0)
            {
                ReadOnlySpan<byte> signature = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
                signature.CopyTo(sector);
                BinaryPrimitives.WriteUInt16LittleEndian(sector[24..], 0x3e);
                BinaryPrimitives.WriteUInt16LittleEndian(sector[26..], 3);
                BinaryPrimitives.WriteUInt16LittleEndian(sector[28..], 0xfffe);
                BinaryPrimitives.WriteUInt16LittleEndian(sector[30..], 9);
                BinaryPrimitives.WriteUInt16LittleEndian(sector[32..], 6);
                BinaryPrimitives.WriteUInt32LittleEndian(sector[44..], (uint)fatSectors);
                BinaryPrimitives.WriteUInt32LittleEndian(sector[48..], 0);
                BinaryPrimitives.WriteUInt32LittleEndian(sector[56..], 4096);
                BinaryPrimitives.WriteUInt32LittleEndian(sector[60..], End);
                BinaryPrimitives.WriteUInt32LittleEndian(sector[64..], 0);
                BinaryPrimitives.WriteUInt32LittleEndian(sector[68..], difatSectors == 0 ? End : (uint)difatAt);
                BinaryPrimitives.WriteUInt32LittleEndian(sector[72..], (uint)difatSectors);
                for (int i = 0; i < 109; i++)
                    BinaryPrimitives.WriteUInt32LittleEndian(sector[(76 + 4 * i)..], i < fatSectors ? (uint)(fatAt + i) : Free);
            }
            else if (index == 0)
            {
                Entry(sector[..128], "Root Entry", 5, 1, End, 0);
                new Guid("000C1084-0000-0000-C000-000000000046").TryWriteBytes(sector.Slice(80, 16));
                Entry(sector.Slice(128, 128), "big.cab", 2, Free, 1, (uint)(streamSectors * 512));
            }
            else if (index <= streamSectors)
            {
                long at = (index - 1) * 512;
                if (at < cabinet.Length)
                    cabinet.AsSpan((int)at, (int)Math.Min(512, cabinet.Length - at)).CopyTo(sector);
            }
            else if (index < difatAt)
            {
                long first = (index - fatAt) * 128;
                for (int i = 0; i < 128; i++)
                {
                    long covered = first + i;
                    uint value = covered == 0 || covered == streamSectors ? End
                        : covered < streamSectors ? (uint)(covered + 1)
                        : covered < difatAt ? FatMark
                        : covered < total ? DifatMark
                        : Free;
                    BinaryPrimitives.WriteUInt32LittleEndian(sector[(i * 4)..], value);
                }
            }
            else if (index < total)
            {
                long block = index - difatAt;
                for (int i = 0; i < 127; i++)
                {
                    long fat = 109 + block * 127 + i;
                    BinaryPrimitives.WriteUInt32LittleEndian(sector[(i * 4)..], fat < fatSectors ? (uint)(fatAt + fat) : Free);
                }
                BinaryPrimitives.WriteUInt32LittleEndian(sector[508..], block + 1 < difatSectors ? (uint)(index + 1) : End);
            }
        }

        private static void Entry(Span<byte> entry, string name, byte kind, uint child, uint start, uint size)
        {
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(entry);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[64..], (ushort)((name.Length + 1) * 2));
            entry[66] = kind;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[68..], Free);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[72..], Free);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[76..], child);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[116..], start);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[120..], size);
        }
    }

    private static ArchiveKind? Signature(string path)
    {
        using var file = File.OpenRead(path);
        return ArchiveFormats.BySignature(file);
    }

    private static byte[] ReadAll(Stream source)
    {
        using var output = new MemoryStream();
        source.CopyTo(output);
        return output.ToArray();
    }

    private sealed class MemoryFiles(params (string Name, byte[] Bytes)[] entries) : ICabFileAccess
    {
        private readonly Dictionary<string, byte[]> content = entries.ToDictionary(e => e.Name, e => e.Bytes, StringComparer.Ordinal);
        private readonly Dictionary<string, string> aliases = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> openFailures = new(StringComparer.Ordinal);
        internal int Listings { get; private set; }
        internal List<(string Name, bool Follow)> Opened { get; } = [];
        /// <summary>Every <see cref="OpenRead"/> with the path exactly as the reader asked for it.</summary>
        internal List<(string Path, bool Follow)> Requests { get; } = [];
        internal string Path(string leaf) => System.IO.Path.Combine("virtual", leaf);
        internal void Alias(string leaf, string identity) => aliases[leaf] = identity;
        internal void Set(string leaf, byte[] bytes) => content[leaf] = bytes;
        internal byte[] Content(string leaf) => content[leaf];
        internal void FailOpen(string leaf, bool unauthorized) => openFailures[leaf] = unauthorized;
        public Stream OpenRead(string path, bool followFinalLink)
        {
            string leaf = System.IO.Path.GetFileName(path);
            Opened.Add((leaf, followFinalLink));
            Requests.Add((path, followFinalLink));
            if (openFailures.TryGetValue(leaf, out bool unauthorized))
            {
                if (unauthorized) throw new UnauthorizedAccessException("Test refusal.");
                throw new IOException("Test refusal.");
            }
            if (!content.TryGetValue(leaf, out byte[]? bytes)) throw new IOException("Not found.");
            return new MemoryStream(bytes, writable: false);
        }
        public IReadOnlyList<string> ListNames(string directory)
        {
            Listings++;
            return content.Keys.ToArray();
        }
        public CabLeafState ObserveLeaf(string leaf) => content.TryGetValue(leaf, out byte[]? bytes)
            ? new(leaf, true, aliases.GetValueOrDefault(leaf, leaf), bytes.Length,
                Convert.ToHexString(SHA256.HashData(bytes)))
            : new(leaf, false, null, 0, null);
    }
}
