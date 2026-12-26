using System.Buffers.Binary;

namespace FileCat.Tests;

// Hand-assembled deflate used only by fixtures that need particular block or match encodings.
internal sealed class DeflateTestBits
{
    private static readonly int[] LengthBases = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly int[] DistanceBases = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513,
        769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private readonly List<byte> bytes = [];
    private int current, size;

    internal void Stored(ReadOnlySpan<byte> plain, bool final)
    {
        ushort length = checked((ushort)plain.Length);
        Put(final ? 1 : 0, 3);
        Align();
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(header, length);
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], (ushort)~length);
        foreach (byte value in header) bytes.Add(value);
        foreach (byte value in plain) bytes.Add(value);
    }

    internal void StartFixed(bool final) => Put(final ? 3 : 2, 3);
    internal void Literal(byte value) => Symbol(value);
    internal void EndFixed() => Symbol(256);

    internal void Match(int length, int distance)
    {
        if (length is < 3 or > 258 || distance is < 1 or > 32768) throw new ArgumentOutOfRangeException(nameof(length));
        int l = Array.FindLastIndex(LengthBases, value => value <= length);
        Symbol(l + 257);
        Put(length - LengthBases[l], l is < 8 or 28 ? 0 : (l - 4) / 4);
        int d = Array.FindLastIndex(DistanceBases, value => value <= distance);
        Prefix(d, 5);
        Put(distance - DistanceBases[d], Math.Max(0, d / 2 - 1));
    }

    internal byte[] ToArray()
    {
        Align();
        return bytes.ToArray();
    }

    private void Symbol(int value)
    {
        switch (value)
        {
            case <= 143: Prefix(48 + value, 8); break;
            case <= 255: Prefix(400 + value - 144, 9); break;
            case <= 279: Prefix(value - 256, 7); break;
            default: Prefix(192 + value - 280, 8); break;
        }
    }

    private void Prefix(int value, int length)
    {
        for (int i = length - 1; i >= 0; i--) Put((value >> i) & 1, 1);
    }

    private void Put(int value, int length)
    {
        for (int i = 0; i < length; i++)
        {
            current |= ((value >> i) & 1) << size;
            if (++size == 8) Align();
        }
    }

    private void Align()
    {
        if (size == 0) return;
        bytes.Add((byte)current);
        current = size = 0;
    }
}
