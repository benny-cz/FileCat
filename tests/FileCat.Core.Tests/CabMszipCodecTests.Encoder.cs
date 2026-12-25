using System.IO.Compression;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>The encoder half of TESTS.md §2.18 (WP-W4): <see cref="CabMszipEncoder"/>, CODECS.md §2.3.</summary>
public sealed partial class CabMszipCodecTests
{
    // Five SplitMix64 seeds (CODECS.md §7.1), from the seed of input I3 on: 32,768 bytes of each are incompressible.
    private static readonly ulong[] IncompressibleSeeds = [0x46434203, 0x46434204, 0x46434205, 0x46434206, 0x46434207];

    [Fact]
    public void Five_incompressible_frames_stay_within_32775_bytes()
    {
        foreach (ulong seed in IncompressibleSeeds)
        {
            byte[] frame = CabFixtureInputs.Random(CabFormat.FrameBytes, seed);
            for (int level = 1; level <= 3; level++)
            {
                // C-CAB-BLOCK-MSZIP-W: a payload buffer of 32,775 bytes is all the encoder may need, below FDI's 32,780.
                byte[] payload = new byte[32775];
                int length = CabMszipEncoder.EncodeFrame(frame, level, payload);
                Assert.InRange(length, 3, 32775);
                var decoder = new CabMszipDecoder();
                byte[] restored = new byte[frame.Length];
                decoder.DecodeBlock(payload.AsSpan(0, length), restored);
                Assert.Equal(frame, restored);
                Assert.Equal(length, decoder.LastConsumed);
            }
        }
    }

    [Fact]
    public void The_stored_fallback_is_one_final_stored_block()
    {
        foreach (ulong seed in IncompressibleSeeds)
        {
            byte[] frame = CabFixtureInputs.Random(CabFormat.FrameBytes, seed);
            for (int level = 1; level <= 3; level++)
            {
                byte[] payload = new byte[CabMszipEncoder.MaxBlock];
                int length = CabMszipEncoder.EncodeFrame(frame, level, payload);
                // CK, then one deflate block with BFINAL 1 and BTYPE 00 (stored), LEN 0x8000 and NLEN 0x7FFF, then the frame.
                Assert.Equal([0x43, 0x4b, 0x01, 0x00, 0x80, 0xff, 0x7f, .. frame], payload[..length]);
                // That block is the whole stream: the runtime's inflater gives the frame from the bytes after CK.
                Assert.Equal(frame, Inflate(payload[2..length]));
            }
        }
    }

    [Fact]
    public void A_frame_of_one_byte_and_of_32768_bytes_encode()
    {
        byte[][] fullFrames = [CabFixtureInputs.Lines(CabFormat.FrameBytes), CabFixtureInputs.Random(CabFormat.FrameBytes)];
        foreach (byte[] full in fullFrames)
        {
            for (int level = 1; level <= 3; level++)
            {
                // A CAB folder whose last frame is one byte: decoded in sequence by one decoder, and each payload also
                // as the first block of a CAB folder.
                byte[][] frames = [full, full[^1..]];
                var folder = new CabMszipDecoder();
                foreach (byte[] frame in frames)
                {
                    byte[] payload = new byte[CabMszipEncoder.MaxBlock];
                    int length = CabMszipEncoder.EncodeFrame(frame, level, payload);
                    Assert.Equal("CK"u8.ToArray(), payload[..2]);
                    foreach (var decoder in new[] { folder, new CabMszipDecoder() })
                    {
                        byte[] restored = new byte[frame.Length];
                        decoder.DecodeBlock(payload.AsSpan(0, length), restored);
                        Assert.Equal(frame, restored);
                        Assert.Equal(length, decoder.LastConsumed);
                    }
                }
            }
        }
        // Outside 1 to 32,768 bytes there is no frame (CODECS.md §2.3).
        byte[] buffer = new byte[CabMszipEncoder.MaxBlock];
        Assert.Throws<ArgumentOutOfRangeException>(() => CabMszipEncoder.EncodeFrame([], 2, buffer));
        Assert.Throws<ArgumentOutOfRangeException>(() => CabMszipEncoder.EncodeFrame(new byte[CabFormat.FrameBytes + 1], 2, buffer));
    }

    [Fact]
    public void Levels_1_2_and_3_round_trip_and_3_is_not_larger_than_1_on_text()
    {
        // Input I1 (TESTS.md §3.1) in frames of 32,768 bytes, the last one 3,392 bytes.
        byte[][] frames = CabFixtureInputs.Lines(200000).Chunk(CabFormat.FrameBytes).ToArray();
        Assert.Equal(7, frames.Length);
        // C-MSZIP-LEVELS: level 1 is Fastest, 2 Optimal and 3 SmallestSize.
        CompressionLevel[] levels = [CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize];
        long[] totals = new long[levels.Length];
        for (int level = 1; level <= 3; level++)
        {
            // One CAB folder: one decoder takes the payloads in sequence.
            var decoder = new CabMszipDecoder();
            foreach (byte[] frame in frames)
            {
                byte[] payload = new byte[CabMszipEncoder.MaxBlock];
                int length = CabMszipEncoder.EncodeFrame(frame, level, payload);
                // After CK, the output of the runtime's deflater at the level's setting: text never needs the stored fallback.
                Assert.Equal([0x43, 0x4b, .. Deflate(frame, levels[level - 1])], payload[..length]);
                byte[] restored = new byte[frame.Length];
                decoder.DecodeBlock(payload.AsSpan(0, length), restored);
                Assert.Equal(frame, restored);
                Assert.Equal(length, decoder.LastConsumed);
                totals[level - 1] += length;
            }
        }
        Assert.True(totals[2] <= totals[0], $"Level 3 gave {totals[2]} bytes and level 1 {totals[0]}.");
    }

    private static byte[] Deflate(byte[] frame, CompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var deflater = new DeflateStream(output, level, leaveOpen: true))
            deflater.Write(frame);
        return output.ToArray();
    }

    private static byte[] Inflate(byte[] stream)
    {
        using var input = new MemoryStream(stream, writable: false);
        using var inflater = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        inflater.CopyTo(output);
        return output.ToArray();
    }
}
