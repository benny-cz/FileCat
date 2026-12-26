using System.Buffers.Binary;
using System.Reflection;
using FileCat.Archives.Writing;

namespace FileCat.Tests;

// Reads back what CabLzxEncoder wrote, independently of CabLzxDecoder: the LZX block headers, which FileCat's
// encoder places at frame starts (CODECS.md §3.3, §3.4, §5.2), and the tree sections of compressed blocks (§3.5).
internal static class LzxEncodedStream
{
    internal sealed record Block(int FirstFrame, long Start, int Type, int Size, byte[] AlignedLengths,
        uint R0, uint R1, uint R2);

    internal sealed record TreeRange(byte[] Pretree, CabLzxEncoder.TreeOp[] Operations);

    internal sealed record Trees(int Type, int Size, byte[] AlignedLengths, TreeRange[] Ranges, byte[] Main,
        byte[] Length);

    /// <summary>Every LZX block of a CAB folder, read from the frame at which it starts.</summary>
    internal static List<Block> Blocks(IReadOnlyList<(byte[] Payload, int Plain)> frames)
    {
        var blocks = new List<Block>();
        long position = 0, blockEnd = 0;
        for (int frame = 0; frame < frames.Count; frame++)
        {
            Assert.True(position <= blockEnd, $"An LZX block ends inside frame {frame - 1}.");
            if (position == blockEnd)
            {
                byte[] payload = frames[frame].Payload;
                var reader = new CabBitReader(payload, 0, words: true);
                if (frame == 0)
                {
                    Assert.Equal(1u, reader.Read(1));
                    Assert.Equal(CabLzxEncoder.E8Size, reader.Read(32));
                }
                int type = (int)reader.Read(3), size = (int)reader.Read(24);
                Assert.InRange(type, 1, 3);
                Assert.InRange(size, 1, 0xFFFFFF);
                byte[] aligned = [];
                uint r0 = 0, r1 = 0, r2 = 0;
                if (type == 2)
                {
                    aligned = new byte[8];
                    for (int i = 0; i < aligned.Length; i++) aligned[i] = (byte)reader.Read(3);
                }
                else if (type == 3)
                {
                    reader.AlignWord(skipAlignedWord: true);
                    int at = reader.Position;
                    r0 = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at));
                    r1 = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at + 4));
                    r2 = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at + 8));
                }
                Assert.False(reader.Overrun);
                blocks.Add(new(frame, position, type, size, aligned, r0, r1, r2));
                blockEnd = position + size;
            }
            position += frames[frame].Plain;
        }
        Assert.Equal(blockEnd, position);
        return blocks;
    }

    /// <summary>The header and the three tree ranges of the compressed block that starts the payload.</summary>
    internal static Trees ReadTrees(byte[] payload, bool streamHeader, byte[] oldMain, byte[] oldLength)
    {
        var reader = new CabBitReader(payload, 0, words: true);
        if (streamHeader)
        {
            Assert.Equal(1u, reader.Read(1));
            Assert.Equal(CabLzxEncoder.E8Size, reader.Read(32));
        }
        int type = (int)reader.Read(3), size = (int)reader.Read(24);
        Assert.InRange(type, 1, 2);
        byte[] aligned = new byte[8];
        if (type == 2)
            for (int i = 0; i < aligned.Length; i++) aligned[i] = (byte)reader.Read(3);
        byte[] main = oldMain.ToArray(), length = oldLength.ToArray();
        TreeRange[] ranges =
        [
            ReadRange(ref reader, main.AsSpan(0, 256)),
            ReadRange(ref reader, main.AsSpan(256)),
            ReadRange(ref reader, length),
        ];
        Assert.False(reader.Overrun);
        return new(type, size, aligned, ranges, main, length);
    }

    private static TreeRange ReadRange(ref CabBitReader reader, Span<byte> lengths)
    {
        byte[] pretree = new byte[20];
        for (int i = 0; i < pretree.Length; i++) pretree[i] = (byte)reader.Read(4);
        CabLzxEncoder.Code[] codes = CabLzxEncoder.Canonical(pretree);
        var operations = new List<CabLzxEncoder.TreeOp>();
        for (int i = 0; i < lengths.Length;)
        {
            int symbol = Symbol(ref reader, codes);
            switch (symbol)
            {
                case 17:
                {
                    int extra = (int)reader.Read(4);
                    operations.Add(new(17, extra, 4));
                    lengths.Slice(i, 4 + extra).Clear();
                    i += 4 + extra;
                    break;
                }
                case 18:
                {
                    int extra = (int)reader.Read(5);
                    operations.Add(new(18, extra, 5));
                    lengths.Slice(i, 20 + extra).Clear();
                    i += 20 + extra;
                    break;
                }
                case 19:
                {
                    int extra = (int)reader.Read(1);
                    int delta = Symbol(ref reader, codes);
                    Assert.InRange(delta, 0, 16);
                    operations.Add(new(19, extra, 1));
                    operations.Add(new(delta));
                    lengths.Slice(i, 4 + extra).Fill((byte)((lengths[i] - delta + 17) % 17));
                    i += 4 + extra;
                    break;
                }
                default:
                    operations.Add(new(symbol));
                    lengths[i] = (byte)((lengths[i] - symbol + 17) % 17);
                    i++;
                    break;
            }
        }
        return new(pretree, operations.ToArray());
    }

    private static int Symbol(ref CabBitReader reader, CabLzxEncoder.Code[] codes)
    {
        uint value = 0;
        for (int bits = 1; bits <= 15; bits++)
        {
            value = value << 1 | reader.Read(1);
            for (int symbol = 0; symbol < codes.Length; symbol++)
                if (codes[symbol].Bits == bits && codes[symbol].Value == value) return symbol;
        }
        Assert.Fail("No pretree code matches the stream.");
        return -1;
    }

    /// <summary>
    /// The round trip of TESTS.md §2.19: decode with CabLzxDecoder at the same window and require that every payload is
    /// consumed, except the one padding byte that an odd uncompressed last block may leave.
    /// </summary>
    internal static byte[] Decode(IReadOnlyList<(byte[] Payload, int Plain)> frames, int window,
        Action<int, CabLzxDecoder>? afterFrame = null)
    {
        var decoder = new CabLzxDecoder(window);
        using var output = new MemoryStream();
        for (int frame = 0; frame < frames.Count; frame++)
        {
            var (payload, plain) = frames[frame];
            byte[] decoded = new byte[plain];
            decoder.DecodeBlock(payload, decoded);
            if (frame == frames.Count - 1 && decoder.PadPending)
            {
                Assert.Equal(payload.Length - 1, decoder.LastConsumed);
                Assert.Equal(0, payload[^1]);
            }
            else Assert.Equal(payload.Length, decoder.LastConsumed);
            afterFrame?.Invoke(frame, decoder);
            output.Write(decoded);
        }
        decoder.FinishFolder();
        return output.ToArray();
    }

    /// <summary>The main and length tree lengths the decoder holds.</summary>
    internal static (byte[] Main, byte[] Length) DecoderLengths(CabLzxDecoder decoder, int mainCount)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var main = Assert.IsType<byte[]>(typeof(CabLzxDecoder).GetField("mainLengths", flags)!.GetValue(decoder));
        var length = Assert.IsType<byte[]>(typeof(CabLzxDecoder).GetField("lengthLengths", flags)!.GetValue(decoder));
        return (main[..mainCount], length.ToArray());
    }

    internal static int MainElements(int window) => 256 + 8 * window switch
    {
        15 => 30, 16 => 32, 17 => 34, 18 => 36, 19 => 38, 20 => 42, 21 => 50,
        _ => throw new ArgumentOutOfRangeException(nameof(window)),
    };
}
