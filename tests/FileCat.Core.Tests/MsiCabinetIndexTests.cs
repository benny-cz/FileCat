using FileCat.Archives.Cab;
using FileCat.Tests;
using System.Security.Cryptography;

namespace FileCat.Core.Tests;

public sealed class MsiCabinetIndexTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Stream_names_decode_by_the_three_ranges()
    {
        string raw = new(new[] { (char)0x4136, (char)0x44f0, (char)0x422f, (char)0x41be, (char)0x4164 });
        Assert.Equal("sample.cab", MsiCabinetIndex.DecodeStreamName(raw, out bool isTable));
        Assert.False(isTable);
        raw = new(new[] { (char)0x4840, (char)0x3f7f, (char)0x4164, (char)0x422f, (char)0x4836 });
        Assert.Equal("_Tables", MsiCabinetIndex.DecodeStreamName(raw, out isTable));
        Assert.True(isTable);
        Assert.Equal("sample.cab", MsiCabinetIndex.DecodeStreamName(MsiTestTableWriter.EncodeName("sample.cab", false),
            out isTable));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_Media_table_is_read_with_two_and_four_byte_sequence_columns(bool threeByte, bool fourByte)
    {
        byte[] bytes = MsiTestTableWriter.Build(["#sample.cab", "FCEXT1.CAB"], threeByte, fourByte);
        using var file = Open(bytes);
        Assert.Equal(new[] { "FCEXT1.CAB" }, MsiCabinetIndex.ExternalCabinets(file, Ct));
    }

    [Fact]
    public void External_names_come_in_row_order_without_exact_repeats_and_stream_names_are_left_out()
    {
        byte[] bytes = MsiTestTableWriter.Build(["#sample.cab", "first.cab", "first.cab", "FIRST.CAB", "second.cab"]);
        using var file = Open(bytes);
        Assert.Equal(new[] { "first.cab", "FIRST.CAB", "second.cab" }, MsiCabinetIndex.ExternalCabinets(file, Ct));
        string[] many = Enumerable.Range(0, 70).Select(i => $"part{i:D2}.cab").ToArray();
        using var large = Open(MsiTestTableWriter.Build(many));
        Assert.Equal(65, MsiCabinetIndex.ExternalCabinets(large, Ct)!.Count);
    }

    [Fact]
    public void External_names_come_in_row_order_without_repeats_and_stream_names_are_left_out()
    {
        // Values that start with '#' name streams of the package and are left out; an exact repeat is returned once,
        // in the place of its first row; spellings that differ only in case stay, for the exact-first lookup.
        using (var file = Open(MsiTestTableWriter.Build(["#sample.cab", "first.cab", "#other.cab", "first.cab",
                   "FIRST.CAB", "second.cab", "first.cab", "Second.cab"])))
            Assert.Equal(["first.cab", "FIRST.CAB", "second.cab", "Second.cab"], MsiCabinetIndex.ExternalCabinets(file, Ct));

        // 70 distinct external names: the first 64 are requests, the 65th is the proof of a cutoff.
        string[] many = [.. Enumerable.Range(0, 70).Select(i => $"part{i:D2}.cab")];
        using (var file = Open(MsiTestTableWriter.Build(many)))
            Assert.Equal(many[..65], MsiCabinetIndex.ExternalCabinets(file, Ct));

        // Oversized pool strings that many rows name: a 1 MiB value (longer than 1,020 bytes) and a 600-byte value
        // (over 255 units once decoded) each give one bounded preview, in the place of its first row: 254 characters
        // of the value and U+FFFD, a name the host reader always refuses.
        string huge = new('x', 1 << 20), wide = new('y', 600);
        string[] rows = ["first.cab", huge, huge, wide, "second.cab", huge, wide, .. Enumerable.Repeat(huge, 500)];
        using var bounded = Open(MsiTestTableWriter.Build(rows, shareRepeatedValues: true));
        IReadOnlyList<string>? names = null;
        long before = GC.GetAllocatedBytesForCurrentThread();
        names = MsiCabinetIndex.ExternalCabinets(bounded, Ct);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        string replacement = ((char)0xFFFD).ToString();
        string hugePreview = new string('x', 254) + replacement, widePreview = new string('y', 254) + replacement;
        Assert.Equal(["first.cab", hugePreview, widePreview, "second.cab"], names);
        Assert.All(names!, name => Assert.InRange(name.Length, 1, 255));
        Assert.False(FileCat.Core.Archives.Cab.CabNames.IsNeighbourName(hugePreview));
        Assert.False(FileCat.Core.Archives.Cab.CabNames.IsNeighbourName(widePreview));
        // Measured 1.6 MB (the 1 MiB pool data read once, previews of 254 bytes); bound 8 MiB. Decoding the 1 MiB value
        // for each of its 502 rows would allocate about 1 GiB.
        Assert.True(allocated < 8L << 20, FormattableString.Invariant($"Reading the external names allocated {allocated:N0} bytes."));
    }

    [Fact]
    public void Three_byte_string_references_and_long_strings_are_read()
    {
        byte[] bytes = MsiTestTableWriter.Build(["first.cab", new string('x', 1200)],
            threeByteReferences: true, extendedLength: true);
        using var file = Open(bytes);
        var names = MsiCabinetIndex.ExternalCabinets(file, Ct)!;
        Assert.Equal("first.cab", names[0]);
        Assert.Equal(255, names[1].Length);
        Assert.EndsWith("\ufffd", names[1]);
    }

    [Fact]
    public void Unreadable_tables_give_null()
    {
        using var badReference = Open(MsiTestTableWriter.Build(["one.cab"], badReference: true));
        Assert.Null(MsiCabinetIndex.ExternalCabinets(badReference, Ct));
        using var badWidth = Open(MsiTestTableWriter.Build(["one.cab"], badMediaRowWidth: true));
        Assert.Null(MsiCabinetIndex.ExternalCabinets(badWidth, Ct));
    }

    [Fact]
    public void Schema_strings_are_compared_without_decoding_each_reference()
    {
        // A 1 MiB pool string named 64 times by _Tables: decoding each reference would allocate 128 MiB of text.
        using var file = Open(MsiTestTableWriter.Build(["one.cab"], extendedLength: false,
            oversizedTableReferences: 64, oversizedLength: 1 << 20));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(["one.cab"], MsiCabinetIndex.ExternalCabinets(file, Ct));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 32L << 20,
            FormattableString.Invariant($"Reading the MSI schema allocated {allocated:N0} bytes."));
    }

    [Fact]
    public void Inconsistent_Media_schema_is_unusable()
    {
        using var file = Open(MsiTestTableWriter.Build(["one.cab"], duplicateMediaColumnNumber: true));
        Assert.Null(MsiCabinetIndex.ExternalCabinets(file, Ct));
    }

    [Fact]
    public void Pools_tables_and_row_counts_above_their_limits_make_the_table_unusable()
    {
        using var columns = Open(MsiTestTableWriter.Build(["one.cab"],
            columnsPadding: MsiCabinetIndex.MaxTableStreamBytes));
        Assert.Null(MsiCabinetIndex.ExternalCabinets(columns, Ct));
        string[] many = Enumerable.Range(0, MsiCabinetIndex.MaxRows + 1).Select(i => $"f{i:D5}.cab").ToArray();
        using var rows = Open(MsiTestTableWriter.Build(many));
        Assert.Null(MsiCabinetIndex.ExternalCabinets(rows, Ct));
        using var pool = Open(MsiTestTableWriter.Build([new string('x', MsiCabinetIndex.MaxPoolBytes)],
            extendedLength: true));
        Assert.Null(MsiCabinetIndex.ExternalCabinets(pool, Ct));
    }

    [Fact]
    public void A_name_in_another_code_page_is_returned_with_U_FFFD_for_each_high_byte()
    {
        byte[] high = [0x9e, (byte)'e', (byte)'n', (byte)'a', (byte)'.', (byte)'c', (byte)'a', (byte)'b'];
        using var unsupported = Open(MsiTestTableWriter.Build(["placeholder"], codePage: 1250,
            replacementValue: high));
        Assert.Equal(new[] { "\ufffdena.cab" }, MsiCabinetIndex.ExternalCabinets(unsupported, Ct));
        byte[] utf8 = [0xc5, 0xbe, (byte)'e', (byte)'n', (byte)'a', (byte)'.', (byte)'c', (byte)'a', (byte)'b'];
        foreach (int page in new[] { 0, 65001 })
        {
            using var supported = Open(MsiTestTableWriter.Build(["placeholder"], codePage: page,
                replacementValue: utf8));
            Assert.Equal(new[] { "žena.cab" }, MsiCabinetIndex.ExternalCabinets(supported, Ct));
        }
    }

    [Fact]
    public void Malformed_UTF8_in_code_pages_zero_and_65001_is_replaced_per_high_byte()
    {
        byte[] malformed = [0xc3, (byte)'(', (byte)'e', (byte)'n', (byte)'a',
            (byte)'.', (byte)'c', (byte)'a', (byte)'b'];
        foreach (int page in new[] { 0, 65001 })
        {
            using var file = Open(MsiTestTableWriter.Build(["placeholder"], codePage: page,
                replacementValue: malformed));
            Assert.Equal(new[] { "\ufffd(ena.cab" }, MsiCabinetIndex.ExternalCabinets(file, Ct));
        }
    }

    [Fact]
    public void The_committed_package_has_exactly_the_recorded_streams()
    {
        using var pins = CabFixtures.Pins();
        var installer = pins.RootElement.GetProperty("installer");
        foreach (var item in installer.GetProperty("files").EnumerateArray())
        {
            string name = item.GetProperty("name").GetString()!;
            byte[] bytes = File.ReadAllBytes(CabFixtures.Committed(name));
            Assert.Equal(item.GetProperty("length").GetInt64(), bytes.LongLength);
            Assert.Equal(item.GetProperty("sha256").GetString(),
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
        using var file = Open(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Installer.msi")));
        string[] decoded = file.RootStreams.Select(item => MsiCabinetIndex.DecodeStreamName(item.RawName, out _))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(installer.GetProperty("streams").EnumerateArray().Select(item => item.GetString()), decoded);
        Assert.Equal(new[] { "FCEXT1.CAB" }, MsiCabinetIndex.ExternalCabinets(file, Ct));
        CompoundStreamEntry embedded = Assert.Single(file.RootStreams, item =>
            MsiCabinetIndex.DecodeStreamName(item.RawName, out _) == "sample.cab");
        using Stream stream = file.OpenStream(embedded, Ct);
        using var copied = new MemoryStream();
        stream.CopyTo(copied);
        Assert.Equal(installer.GetProperty("embeddedCabinetSha256").GetString(),
            Convert.ToHexString(SHA256.HashData(copied.ToArray())).ToLowerInvariant());
    }

    private static CompoundFileReader Open(byte[] bytes)
    {
        var source = new PeTestBuilder.Source(bytes);
        return CompoundFileReader.Open(source, new HostBudget(source.Length), Ct);
    }
}
