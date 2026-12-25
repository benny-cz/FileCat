using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabMszipCodecTests
{
    internal static byte[] VectorBytes() => "hello cabinet, hello cabinet, hello cabinet\r\n"u8.ToArray();
    internal static byte[] VectorPayload() => Convert.FromHexString("434bcb48cdc9c957484e4ccacc4b2dd151c0c7e5e50200");

    [Fact]
    public void The_makecab_vector_decodes_to_its_45_bytes()
    {
        var decoder = new CabMszipDecoder();
        byte[] actual = new byte[45];
        decoder.DecodeBlock(VectorPayload(), actual);
        Assert.Equal(VectorBytes(), actual);
        Assert.Equal(23, decoder.LastConsumed);
    }

    [Fact]
    public void A_block_without_CK_is_refused()
    {
        byte[] invalid = VectorPayload();
        invalid[0] = 0x44;
        Error("CAB-E-MSZIP-SIG", invalid);
        Error("CAB-E-MSZIP-SIG", [0x43]);
    }

    [Fact]
    public void A_cut_block_and_a_wrong_length_are_damage()
    {
        Error("CAB-E-MSZIP-DATA", VectorPayload()[..^1]);
        Error("CAB-E-MSZIP-DATA", VectorPayload(), 44);
        Error("CAB-E-MSZIP-DATA", VectorPayload(), 46);
    }

    [Fact]
    public void Bytes_after_the_deflate_stream_are_tolerated_and_LastConsumed_stops_before_them()
    {
        byte[][] tails = [[0], [0, 0], [0, 0, 0, 0], [0xff]];
        foreach (byte[] tail in tails)
        {
            var decoder = new CabMszipDecoder();
            byte[] actual = new byte[45];
            decoder.DecodeBlock([.. VectorPayload(), .. tail], actual);
            Assert.Equal(VectorBytes(), actual);
            Assert.Equal(23, decoder.LastConsumed);
        }
    }

    [Fact]
    public void A_stream_the_inflater_rejects_is_the_same_damage() => Error("CAB-E-MSZIP-DATA", [0x43, 0x4b, 7]);

    [Fact]
    public void Blocks_that_refer_back_need_the_carried_history()
    {
        var cabinet = CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Mszip.cab")));
        var folder = cabinet.Folders[0];
        Assert.Contains(folder.Blocks, block => Record.Exception(() =>
            new CabMszipDecoder().DecodeBlock(block.Payload, new byte[block.Plain])) is InvalidDataException);
        var decoder = new CabMszipDecoder();
        using var output = new MemoryStream();
        foreach (var block in folder.Blocks)
        {
            byte[] actual = new byte[block.Plain];
            decoder.DecodeBlock(block.Payload, actual);
            Assert.Equal(block.Packed, decoder.LastConsumed);
            output.Write(actual);
        }
        using var pins = CabFixtures.Pins();
        var files = pins.RootElement.GetProperty("cabinets").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == "FileCat.Cab.Mszip.cab").GetProperty("files").EnumerateArray().ToArray();
        for (int i = 0; i < cabinet.Entries.Length; i++)
        {
            var entry = cabinet.Entries[i];
            if (entry.Folder != 0) continue;
            Assert.Equal(files[i].GetProperty("sha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(output.GetBuffer().AsSpan((int)entry.Offset, (int)entry.Length))));
        }
    }

    [Fact]
    public void A_match_at_distance_32768_reaches_the_first_byte_of_the_previous_block()
    {
        var decoder = WithHistory(out byte[] history);
        byte[] actual = new byte[258];
        decoder.DecodeBlock(Distance32768(), actual);
        Assert.Equal(history[..258], actual);
    }

    [Fact]
    public void The_first_block_of_a_CAB_folder_has_no_history() => Error("CAB-E-MSZIP-DATA", Distance32768(), 258);

    [Fact]
    public void A_payload_of_65535_bytes_with_a_full_history_decodes()
    {
        var decoder = WithHistory(out _);
        var bits = new DeflateTestBits();
        for (int i = 0; i < 13099; i++) bits.Stored([], final: false);
        byte[] expected = CabFixtureInputs.Lines(33), actual = new byte[33];
        bits.Stored(expected, final: true);
        byte[] payload = [0x43, 0x4b, .. bits.ToArray()];
        Assert.Equal(65535, payload.Length);
        decoder.DecodeBlock(payload, actual);
        Assert.Equal(expected, actual);
        Assert.Equal(payload.Length, decoder.LastConsumed);
    }

    [Fact]
    public void The_decoder_drives_the_vendored_inflater_and_changes_no_vendored_file()
    {
        string code = File.ReadAllText(Path.Combine(CabUiText.RepositoryRoot, "src", "FileCat.Archives", "Writing", "CabMszipDecoder.cs"));
        Assert.Contains("using SharpCompress.Compressors.Deflate;", code);
        Assert.Contains("ZlibCodec", code);
        Assert.DoesNotContain("System.IO.Compression", code);
        Assert.DoesNotContain("StrictDeflateReadStream", code);
        Error("CAB-E-MSZIP-DATA", VectorPayload()[..^1]);
        The_makecab_vector_decodes_to_its_45_bytes();
    }

    private static CabMszipDecoder WithHistory(out byte[] history)
    {
        history = CabFixtureInputs.Lines(32768);
        var bits = new DeflateTestBits();
        bits.Stored(history, final: true);
        var decoder = new CabMszipDecoder();
        decoder.DecodeBlock([0x43, 0x4b, .. bits.ToArray()], new byte[32768]);
        return decoder;
    }

    private static byte[] Distance32768()
    {
        var bits = new DeflateTestBits();
        bits.StartFixed(final: true);
        bits.Match(258, 32768);
        bits.EndFixed();
        return [0x43, 0x4b, .. bits.ToArray()];
    }

    private static void Error(string id, byte[] payload, int length = 45) =>
        Assert.Equal(CabUiText.Text(id), Assert.Throws<InvalidDataException>(() =>
            new CabMszipDecoder().DecodeBlock(payload, new byte[length])).Message);
}
