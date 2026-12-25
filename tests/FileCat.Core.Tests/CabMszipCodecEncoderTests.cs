using System.IO.Compression;
using FileCat.Archives.Writing;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabMszipCodecEncoderTests
{
    [Fact]
    public void Each_frame_is_deflated_on_its_own_and_starts_with_CK()
    {
        byte[] first = CabFixtureInputs.Lines(32768);
        byte[] second = CabFixtureInputs.Lines(1000, 17);
        var decoder = new CabMszipDecoder();
        foreach (byte[] frame in new[] { first, second })
        {
            byte[] output = new byte[CabMszipEncoder.MaxBlock];
            int length = CabMszipEncoder.EncodeFrame(frame, 2, output);
            Assert.Equal("CK"u8.ToArray(), output[..2]);
            using (var packed = new MemoryStream(output, 2, length - 2, writable: false))
            using (var runtimeInflater = new DeflateStream(packed, CompressionMode.Decompress))
            using (var independent = new MemoryStream())
            {
                runtimeInflater.CopyTo(independent);
                Assert.Equal(frame, independent.ToArray());
            }
            byte[] plain = new byte[frame.Length];
            decoder.DecodeBlock(output.AsSpan(0, length), plain);
            Assert.Equal(frame, plain);
            Assert.Equal(length, decoder.LastConsumed);
        }
    }

    [Fact]
    public void Five_incompressible_frames_stay_within_32775_bytes_and_use_the_stored_fallback()
    {
        for (int seed = 0; seed < 5; seed++)
        {
            byte[] plain = CabFixtureInputs.Random(32768, 0x46434240UL + (ulong)seed);
            byte[] payload = new byte[CabMszipEncoder.MaxBlock];
            int length = CabMszipEncoder.EncodeFrame(plain, 2, payload);
            Assert.Equal(32775, length);
            Assert.Equal(new byte[] { 0x43, 0x4b, 0x01, 0x00, 0x80, 0xff, 0x7f }, payload[..7]);
            Assert.Equal(plain, payload[7..length]);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Levels_and_boundary_frame_sizes_round_trip(int level)
    {
        var decoder = new CabMszipDecoder();
        foreach (int size in new[] { 1, 32768 })
        {
            byte[] plain = CabFixtureInputs.Lines(size, (ulong)level);
            byte[] payload = new byte[CabMszipEncoder.MaxBlock];
            int length = CabMszipEncoder.EncodeFrame(plain, level, payload);
            byte[] restored = new byte[size];
            decoder.DecodeBlock(payload.AsSpan(0, length), restored);
            Assert.Equal(plain, restored);
            Assert.Equal(length, decoder.LastConsumed);
        }
    }

    [Fact]
    public void Level_three_is_no_larger_than_level_one_on_text()
    {
        byte[] plain = CabFixtureInputs.Repeat(32768);
        var lengths = new int[3];
        for (int level = 1; level <= 3; level++)
        {
            byte[] payload = new byte[CabMszipEncoder.MaxBlock];
            lengths[level - 1] = CabMszipEncoder.EncodeFrame(plain, level, payload);
            byte[] restored = new byte[plain.Length];
            var decoder = new CabMszipDecoder();
            decoder.DecodeBlock(payload.AsSpan(0, lengths[level - 1]), restored);
            Assert.Equal(plain, restored);
            Assert.Equal(lengths[level - 1], decoder.LastConsumed);
        }
        Assert.True(lengths[2] <= lengths[0], $"Level 3: {lengths[2]}; level 1: {lengths[0]}");
    }
}
