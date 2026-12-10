using System.Buffers.Binary;

namespace FileCat.Archives.Writing;

internal ref struct CabBitReader
{
    private readonly ReadOnlySpan<byte> payload;
    private readonly int start, unitBytes, unitBits;
    private readonly long bitLimit;
    private long bits;

    internal CabBitReader(ReadOnlySpan<byte> payload, int start, bool words)
    {
        if ((uint)start > (uint)payload.Length) throw new ArgumentOutOfRangeException(nameof(start));
        this.payload = payload;
        this.start = start;
        unitBytes = words ? 2 : 1;
        unitBits = unitBytes * 8;
        bitLimit = (long)((payload.Length - start) / unitBytes) * unitBits;
    }

    internal readonly bool Overrun => bits > bitLimit;
    internal readonly int Position => start + (int)((Math.Min(bits, bitLimit) + unitBits - 1) / unitBits) * unitBytes;

    internal readonly uint Peek(int count)
    {
        if (count is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(count));
        long position = bits;
        uint value = 0;
        while (count != 0 && position < bitLimit)
        {
            int offset = (int)(position % unitBits);
            int take = Math.Min(count, unitBits - offset);
            int index = start + (int)(position / unitBits) * unitBytes;
            uint unit = unitBytes == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(payload[index..]) : payload[index];
            value = (value << take) | ((unit >> (unitBits - offset - take)) & ((1u << take) - 1));
            count -= take;
            position += take;
        }
        return value << count;
    }

    internal void Skip(int count)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        bits += count;
    }

    internal uint Read(int count)
    {
        if ((uint)count > 32) throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0) return 0;
        if (count > 16) return (Read(16) << (count - 16)) | Read(count - 16);
        uint value = Peek(count);
        Skip(count);
        return value;
    }

    internal void AlignWord() => AlignWord(skipAlignedWord: false);
    internal void AlignWord(bool skipAlignedWord)
    {
        if (unitBytes != 2) throw new InvalidOperationException("Word alignment requires a word stream.");
        int padding = 16 - (int)(bits & 15);
        if (padding != 16 || skipAlignedWord) Skip(padding);
    }
}
