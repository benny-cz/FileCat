using System.Buffers.Binary;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabLzxEncoderTests
{
    [Fact]
    public void Every_frame_below_block_32768_is_translated()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        CabFixtureInputs.Input[] inputs = CabFixtureInputs.All();
        byte[] text = inputs[0].Bytes, code = inputs[1].Bytes;
        var encoder = new CabLzxEncoder();
        // I2, the input with call-like E8 sequences, round-trips at every window.
        for (int window = 15; window <= 21; window++)
            Assert.Equal(code, LzxEncodedStream.Decode(Capture(code, window, CabLzxLevel.Normal), window));
        var best = Capture(code, 21, CabLzxLevel.Best);
        Assert.Equal(code, LzxEncodedStream.Decode(best, 21));
        // The stream header is the same for I1, which holds no such sequence: bit 1 and 12,000,000.
        var textFrames = Capture(text, 21, CabLzxLevel.Normal);
        Assert.Equal(new byte[] { 0x5B, 0x80, 0x80, 0x8D }, textFrames[0].Payload[..4]);
        Assert.Equal(best[0].Payload[..4], textFrames[0].Payload[..4]);
        Assert.Equal(CabLzxEncoder.E8Size, ReadTranslationSize(textFrames[0].Payload));
        Assert.Equal(CabLzxEncoder.E8Size, ReadTranslationSize(best[0].Payload));

        // Twelve random frames, written as uncompressed blocks, show the bytes after translation. In every frame an
        // E8 sequence is translated where CODECS.md §3.8 says so, and an E8 in the last ten bytes is written as it is.
        const int frames = 12;
        uint size = CabLzxEncoder.E8Size;
        byte[] input = CabFixtureInputs.Random(frames * CabFormat.FrameBytes, 0xE8);
        for (int i = 0; i < input.Length; i++) if (input[i] == 0xE8) input[i] = 0xE9;
        byte[] expected = input.ToArray();
        for (int frame = 0; frame < frames; frame++)
        {
            int start = frame * CabFormat.FrameBytes, end = start + CabFormat.FrameBytes;
            Plant(start + 100, 1_000, 1_000L + start + 100);
            Plant(start + 200, (int)(size - (start + 200) + 7), 7 - (start + 200));
            Plant(start + 300, -(start + 300) - 5, -(start + 300) - 5);
            if (frame % 2 == 0) Plant(end - 11, 1_000, 1_000L + end - 11);
            else
            {
                Plant(end - 10, 1_000, 1_000);
                Plant(end - 5, 1_000, 1_000);
                input[end - 1] = expected[end - 1] = 0xE8;
            }
        }
        var written = Capture(input, 21, CabLzxLevel.Normal);
        var blocks = LzxEncodedStream.Blocks(written);
        Assert.All(blocks, block => Assert.Equal(3, block.Type));
        for (int frame = 0; frame < frames; frame++)
        {
            int header = frame == 0 ? 20 : blocks.Any(block => block.FirstFrame == frame) ? 16 : 0;
            Assert.Equal(expected.AsSpan(frame * CabFormat.FrameBytes, CabFormat.FrameBytes).ToArray(),
                written[frame].Payload[header..]);
        }
        Assert.Equal(input, LzxEncodedStream.Decode(written, 21));

        void Plant(int at, int relative, long stored)
        {
            input[at] = expected[at] = 0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(at + 1), relative);
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(at + 1), unchecked((int)stored));
        }

        static uint ReadTranslationSize(byte[] payload)
        {
            var reader = new CabBitReader(payload, 0, words: true);
            Assert.Equal(1u, reader.Read(1));
            return reader.Read(32);
        }

        List<(byte[] Payload, int Plain)> Capture(byte[] bytes, int window, CabLzxLevel level)
        {
            var captured = new List<(byte[] Payload, int Plain)>();
            encoder.Encode(window, level, new MemoryStream(bytes, writable: false), bytes.Length,
                (payload, plain) => captured.Add((payload.ToArray(), plain)), ct);
            return captured;
        }
    }

    [Fact]
    public void Translate_and_Untranslate_are_inverse_and_stop_at_block_32768()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const uint size = CabLzxEncoder.E8Size;
        // The boundaries of CODECS.md §3.8 at one position, cur = 200 + 2.
        const long cur = 202;
        foreach (var (relative, stored) in new (long, long)[]
        {
            (1_500, 1_500 + cur), (-1, cur - 1), (-cur, 0), (-cur - 1, -cur - 1), (size - cur - 1, size - 1),
            (size - cur, -cur), (size - 1, -1), (size, size), (int.MaxValue, int.MaxValue), (int.MinValue, int.MinValue),
        })
        {
            byte[] frame = new byte[64];
            frame[2] = 0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(3), unchecked((int)relative));
            byte[] original = frame.ToArray();
            CabLzxEncoder.Translate(frame, 200, 1, size, ct);
            Assert.Equal(unchecked((int)stored), BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(3)));
            CabLzxDecoder.Untranslate(frame, 200, 1, size);
            Assert.Equal(original, frame);
        }

        // Both directions are inverse for any bytes at any offset and block below 32,768.
        var random = new Random(0x3E8);
        int changed = 0;
        for (int sample = 0; sample < 2_000; sample++)
        {
            int length = sample % 10 == 0 ? CabFormat.FrameBytes : random.Next(1, 400);
            long frameOffset = sample % 3 == 0 ? random.NextInt64(0, 0x7FFF8000L - length) : random.Next(0, 70_000);
            byte[] frame = new byte[length];
            random.NextBytes(frame);
            for (int i = 0; i + 5 <= length; i += random.Next(1, 9))
            {
                frame[i] = 0xE8;
                long current = frameOffset + i;
                long value = random.Next(6) switch
                {
                    0 => -current + random.Next(-2, 3),
                    1 => size - current + random.Next(-2, 3),
                    2 => size + random.Next(-2, 3),
                    3 => random.Next(-100_000, 100_000),
                    _ => random.NextInt64(int.MinValue, (long)int.MaxValue + 1),
                };
                BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(i + 1), unchecked((int)value));
            }
            int block = random.Next(0, 32_768);
            byte[] original = frame.ToArray();
            CabLzxEncoder.Translate(frame, frameOffset, block, size, ct);
            if (!frame.AsSpan().SequenceEqual(original)) changed++;
            byte[] translated = frame.ToArray();
            CabLzxDecoder.Untranslate(frame, frameOffset, block, size);
            Assert.Equal(original, frame);
            CabLzxEncoder.Translate(frame, frameOffset, block, size, ct);
            Assert.Equal(translated, frame);
            CabLzxDecoder.Untranslate(translated, frameOffset, block, size);
            CabLzxEncoder.Translate(translated, frameOffset, block, size, ct);
            Assert.Equal(frame, translated);
        }
        Assert.True(changed > 1_000, $"{changed} frames changed.");

        // Both stop at block 32,768; block 32,767 is the last that is translated. The last ten bytes of a frame never
        // start a translated sequence, and a frame of ten bytes or fewer is never changed.
        byte[] sample32 = new byte[4096];
        for (int i = 0; i + 5 <= sample32.Length; i += 5)
        {
            sample32[i] = 0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(sample32.AsSpan(i + 1), 4_096 - i);
        }
        long last = 32_767L * CabFormat.FrameBytes;
        foreach (int block in new[] { 32_768, 32_769, 65_535, int.MaxValue })
        {
            byte[] frame = sample32.ToArray();
            CabLzxEncoder.Translate(frame, last + CabFormat.FrameBytes, block, size, ct);
            Assert.Equal(sample32, frame);
            CabLzxDecoder.Untranslate(frame, last + CabFormat.FrameBytes, block, size);
            Assert.Equal(sample32, frame);
        }
        byte[] lastTranslated = sample32.ToArray();
        CabLzxEncoder.Translate(lastTranslated, last, 32_767, size, ct);
        Assert.NotEqual(sample32, lastTranslated);
        byte[] lastUntranslated = sample32.ToArray();
        CabLzxDecoder.Untranslate(lastUntranslated, last, 32_767, size);
        Assert.NotEqual(sample32, lastUntranslated);

        foreach (int length in new[] { 5, 10, 11, 16 })
        {
            byte[] small = new byte[length];
            small[0] = 0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(small.AsSpan(1), 7);
            byte[] original = small.ToArray();
            CabLzxEncoder.Translate(small, 100, 0, size, ct);
            Assert.Equal(length > 10, !small.AsSpan().SequenceEqual(original));
            CabLzxDecoder.Untranslate(small, 100, 0, size);
            Assert.Equal(original, small);
        }
        byte[] tail = new byte[64];
        foreach (int at in new[] { 53, 54, 59, 63 })
        {
            Array.Clear(tail);
            tail[at] = 0xE8;
            if (at + 5 <= tail.Length) BinaryPrimitives.WriteInt32LittleEndian(tail.AsSpan(at + 1), 7);
            byte[] original = tail.ToArray();
            CabLzxEncoder.Translate(tail, 0, 0, size, ct);
            Assert.Equal(at == 53, !tail.AsSpan().SequenceEqual(original));
            CabLzxDecoder.Untranslate(tail, 0, 0, size);
            Assert.Equal(original, tail);
        }
    }
}
