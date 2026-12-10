using System.Buffers.Binary;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Writing;

internal sealed class CabLzxDecoder
{
    internal const int MaxHeadersPerFrame = 64; // C-LZX-HEADERS-PER-FRAME
    private const int Verbatim = 1, Aligned = 2, Uncompressed = 3;
    private static readonly int[] SlotBases;
    private byte[] window = [];
    private int windowSize, windowMask, mainCount;
    private readonly byte[] mainLengths = new byte[256 + 8 * 50];
    private readonly byte[] lengthLengths = new byte[249];
    private readonly DecodeTable main = new(16);
    private readonly DecodeTable length = new(16);
    private readonly DecodeTable aligned = new(7);
    private readonly DecodeTable pretree = new(15);
    private long produced;
    private int position, blocks, blockType, blockSize, remaining;
    private uint r0 = 1, r1 = 1, r2 = 1, translationSize;
    private bool headerRead, translate;

    static CabLzxDecoder() => SlotBases = BuildSlotBases();

    internal CabLzxDecoder(int windowBits) => Reset(windowBits);

    /// <summary>
    /// Starts a new CAB folder (CABR-Q4): the state, the repeated offsets and the code lengths start afresh, and the
    /// window is reused when it is large enough. Its old bytes are never read, because a match may not reach before the
    /// folder's first byte (<c>offset &gt; produced</c> is damage), so the window needs no zeroing; a reader that decodes
    /// many small CAB folders pays for their data, not for a new window and tables each.
    /// </summary>
    internal void Reset(int windowBits)
    {
        int slots = windowBits switch
        {
            15 => 30, 16 => 32, 17 => 34, 18 => 36, 19 => 38, 20 => 42, 21 => 50,
            _ => throw new ArgumentOutOfRangeException(nameof(windowBits)),
        };
        windowSize = 1 << windowBits;
        if (window.Length < windowSize) window = new byte[windowSize];
        windowMask = windowSize - 1;
        mainCount = 256 + 8 * slots;
        Array.Clear(mainLengths);
        Array.Clear(lengthLengths);
        produced = 0;
        position = blocks = blockType = blockSize = remaining = 0;
        r0 = r1 = r2 = 1;
        translationSize = 0;
        headerRead = translate = false;
        PadPending = false;
        LastConsumed = 0;
    }

    internal bool PadPending { get; private set; }
    internal int LastConsumed { get; private set; }

    internal void DecodeBlock(ReadOnlySpan<byte> payload, Span<byte> output)
    {
        if (output.Length is < 1 or > CabFormat.FrameBytes) throw new ArgumentOutOfRangeException(nameof(output));
        var reader = new CabBitReader(payload, 0, words: true);
        if (!headerRead)
        {
            translate = Read(ref reader, 1) != 0;
            if (translate) translationSize = Read(ref reader, 32);
            headerRead = true;
        }

        int headers = 0;
        int done = 0;
        while (done < output.Length)
        {
            if (remaining == 0)
            {
                if (PadPending)
                {
                    int next = reader.Position;
                    RequireBytes(payload, next, 1);
                    reader = new CabBitReader(payload, next + 1, words: true);
                    PadPending = false;
                }
                if (++headers > MaxHeadersPerFrame) throw new InvalidDataException(CabTexts.LzxBlock);
                ReadHeader(ref reader);
                if (blockType == Uncompressed)
                {
                    int next = reader.Position;
                    RequireBytes(payload, next, 12);
                    r0 = BinaryPrimitives.ReadUInt32LittleEndian(payload[next..]);
                    r1 = BinaryPrimitives.ReadUInt32LittleEndian(payload[(next + 4)..]);
                    r2 = BinaryPrimitives.ReadUInt32LittleEndian(payload[(next + 8)..]);
                    reader = new CabBitReader(payload, next + 12, words: true);
                }
            }

            int take = Math.Min(remaining, output.Length - done);
            if (blockType == Uncompressed)
            {
                int next = reader.Position;
                RequireBytes(payload, next, take);
                var raw = payload.Slice(next, take);
                raw.CopyTo(output[done..]);
                int first = Math.Min(take, windowSize - position);
                raw[..first].CopyTo(window.AsSpan(position));
                raw[first..].CopyTo(window);
                position = (position + take) & windowMask;
                produced += take;
                reader = new CabBitReader(payload, next + take, words: true);
                PadPending = take == remaining && (blockSize & 1) != 0;
            }
            else DecodeTokens(ref reader, output.Slice(done, take));
            remaining -= take;
            done += take;
        }
        if (blockType != Uncompressed)
        {
            reader.AlignWord();
            RequireBits(ref reader);
        }
        LastConsumed = reader.Position;
        if (translate) Untranslate(output, produced - output.Length, blocks, translationSize);
        blocks++;
    }

    internal void FinishFolder()
    {
        if (remaining != 0) throw new InvalidDataException(CabTexts.LzxShort);
    }

    private void ReadHeader(ref CabBitReader reader)
    {
        blockType = (int)Read(ref reader, 3);
        blockSize = remaining = (int)Read(ref reader, 24);
        if (blockType is < Verbatim or > Uncompressed || remaining == 0)
            throw new InvalidDataException(CabTexts.LzxBlock);
        if (blockType == Uncompressed)
        {
            reader.AlignWord(skipAlignedWord: true);
            RequireBits(ref reader);
            return;
        }
        if (blockType == Aligned)
        {
            Span<byte> lengths = stackalloc byte[8];
            for (int i = 0; i < lengths.Length; i++) lengths[i] = (byte)Read(ref reader, 3);
            aligned.Build(lengths);
        }
        ReadLengths(ref reader, mainLengths.AsSpan(0, 256));
        ReadLengths(ref reader, mainLengths.AsSpan(256, mainCount - 256));
        main.Build(mainLengths.AsSpan(0, mainCount));
        ReadLengths(ref reader, lengthLengths);
        length.Build(lengthLengths);
    }

    private void ReadLengths(ref CabBitReader reader, Span<byte> lengths)
    {
        Span<byte> preLengths = stackalloc byte[20];
        for (int i = 0; i < preLengths.Length; i++) preLengths[i] = (byte)Read(ref reader, 4);
        pretree.Build(preLengths);
        for (int i = 0; i < lengths.Length;)
        {
            int code = pretree.ReadSymbol(ref reader);
            int run = 1, value = 0;
            switch (code)
            {
                case 17:
                    run = 4 + (int)Read(ref reader, 4);
                    break;
                case 18:
                    run = 20 + (int)Read(ref reader, 5);
                    break;
                case 19:
                    run = 4 + (int)Read(ref reader, 1);
                    int delta = pretree.ReadSymbol(ref reader);
                    if (delta > 16) throw new InvalidDataException(CabTexts.LzxTree);
                    value = (lengths[i] - delta + 17) % 17;
                    break;
                default:
                    value = (lengths[i] - code + 17) % 17;
                    break;
            }
            if (run > lengths.Length - i) throw new InvalidDataException(CabTexts.LzxTree);
            lengths.Slice(i, run).Fill((byte)value);
            i += run;
        }
    }

    private void DecodeTokens(ref CabBitReader reader, Span<byte> output)
    {
        for (int done = 0; done < output.Length;)
        {
            int symbol = main.ReadSymbol(ref reader);
            if (symbol < 256)
            {
                PutByte((byte)symbol, output, done++);
                produced++;
                continue;
            }

            int matchCode = symbol - 256;
            int size = (matchCode & 7) + 2;
            if (size == 9) size += length.ReadSymbol(ref reader);
            uint offset = ReadOffset(ref reader, matchCode >> 3);
            if (size > output.Length - done || offset == 0 || offset > windowSize - 3 || offset > produced)
                throw new InvalidDataException(CabTexts.LzxMatch);
            int source = (position - (int)offset) & windowMask;
            for (int i = 0; i < size; i++)
                PutByte(window[(source + i) & windowMask], output, done++);
            produced += size;
        }
    }

    private void PutByte(byte value, Span<byte> output, int index)
    {
        output[index] = value;
        window[position] = value;
        position = (position + 1) & windowMask;
    }

    private uint ReadOffset(ref CabBitReader reader, int slot)
    {
        switch (slot)
        {
            case 0: return r0;
            case 1:
                (r0, r1) = (r1, r0);
                return r0;
            case 2:
                (r0, r2) = (r2, r0);
                return r0;
        }
        int bits = FooterBits(slot);
        uint footer = blockType == Aligned && bits >= 3
            ? (Read(ref reader, bits - 3) << 3) | (uint)aligned.ReadSymbol(ref reader)
            : Read(ref reader, bits);
        r2 = r1;
        r1 = r0;
        return r0 = (uint)(SlotBases[slot] - 2) + footer;
    }

    private static int FooterBits(int slot) => slot < 4 ? 0 : Math.Min(17, slot / 2 - 1);

    private static int[] BuildSlotBases()
    {
        var bases = new int[50];
        for (int i = 1; i < bases.Length; i++) bases[i] = bases[i - 1] + (1 << FooterBits(i - 1));
        return bases;
    }

    private static uint Read(ref CabBitReader reader, int count)
    {
        uint value = reader.Read(count);
        RequireBits(ref reader);
        return value;
    }

    private static void RequireBits(ref CabBitReader reader)
    {
        if (reader.Overrun) throw new InvalidDataException(CabTexts.LzxShort);
    }

    private static void RequireBytes(ReadOnlySpan<byte> payload, int start, int count)
    {
        if (count > payload.Length - start) throw new InvalidDataException(CabTexts.LzxShort);
    }

    internal static void Untranslate(Span<byte> frame, long frameOffset, int blockIndex, uint size)
    {
        if (blockIndex >= 32768) return;
        for (int i = 0; i < frame.Length - 10;)
        {
            if (frame[i] != 0xe8)
            {
                i++;
                continue;
            }
            Span<byte> operand = frame.Slice(i + 1, 4);
            long value = BinaryPrimitives.ReadInt32LittleEndian(operand);
            long current = frameOffset + i;
            if (value >= -current && value < size)
                BinaryPrimitives.WriteUInt32LittleEndian(operand, unchecked((uint)(value >= 0 ? value - current : value + size)));
            i += 5;
        }
    }

    private sealed class DecodeTable(int maximumWidth)
    {
        private readonly ushort[] entries = new ushort[1 << maximumWidth];
        private int width;

        internal void Build(ReadOnlySpan<byte> lengths)
        {
            Span<int> counts = stackalloc int[17];
            counts.Clear();
            width = 0;
            foreach (int bits in lengths)
            {
                if (bits == 0) continue;
                counts[bits]++;
                width = Math.Max(width, bits);
            }
            if (width == 0) return;

            Span<int> nextCode = stackalloc int[17];
            int code = 0;
            for (int bits = 1; bits <= width; bits++)
            {
                code = (code + counts[bits - 1]) << 1;
                nextCode[bits] = code;
            }
            if (code + counts[width] != 1 << width) throw new InvalidDataException(CabTexts.LzxTree);

            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                int bits = lengths[symbol];
                if (bits == 0) continue;
                int pad = width - bits;
                entries.AsSpan(nextCode[bits]++ << pad, 1 << pad).Fill((ushort)((symbol << 5) | bits));
            }
        }

        internal int ReadSymbol(ref CabBitReader reader)
        {
            if (width == 0) throw new InvalidDataException(CabTexts.LzxTree);
            int entry = entries[reader.Peek(width)];
            reader.Skip(entry & 31);
            RequireBits(ref reader);
            return entry >> 5;
        }
    }
}
