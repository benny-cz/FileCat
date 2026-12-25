using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FileCat.Tests;

// FileCat-owned inputs from the CAB test plan, TESTS.md §3.1.
internal static class CabFixtureInputs
{
    internal sealed record Input(int Number, string Name, byte[] Bytes, FileAttributes Attributes = FileAttributes.Archive)
    {
        internal string Sha256 => Convert.ToHexStringLower(SHA256.HashData(Bytes));
    }

    internal static readonly DateTime ModifiedUtc = new(2026, 1, 15, 12, 34, 56, DateTimeKind.Utc);
    internal static ReadOnlySpan<byte> Small => "hello cabinet, hello cabinet, hello cabinet\r\n"u8;

    internal static Input[] All()
    {
        static ulong Seed(int i) => 0x46434200UL + (ulong)i;
        List<Input> inputs =
        [
            new(1, "text.txt", Lines(200000, Seed(1))),
            new(2, "code.bin", Code(131072, Seed(2))),
            new(3, "random.bin", Random(65536, Seed(3))),
            new(4, "repeat.txt", Repeat(100000)),
            new(5, "sparse.bin", Sparse(100000, Seed(5))),
            new(6, "exact.bin", Lines(32768, Seed(6))),
            new(7, "odd.bin", Lines(45113, Seed(7))),
            new(8, "empty.txt", []),
            new(9, "ladder.bin", Ladder(Seed(9))),
            new(10, "small.txt", Small.ToArray()),
        ];
        int[] setLengths = [90000, 5000, 400000, 30, 250000, 0, 120000, 700000, 64, 200000];
        for (int i = 0; i < setLengths.Length; i++)
        {
            byte[] bytes = new byte[setLengths[i]];
            int half = bytes.Length / 2;
            ulong state = Seed(i + 11);
            Lines(bytes.AsSpan(0, half), ref state);
            Random(bytes.AsSpan(half), ref state);
            inputs.Add(new(i + 11, FormattableString.Invariant($"f{i:D2}.txt"), bytes));
        }
        inputs.Add(new(21, "attr-ra.txt", Small.ToArray(), FileAttributes.ReadOnly | FileAttributes.Archive));
        inputs.Add(new(22, "attr-ha.txt", Small.ToArray(), FileAttributes.Hidden | FileAttributes.Archive));
        inputs.Add(new(23, "attr-sa.txt", Small.ToArray(), FileAttributes.System | FileAttributes.Archive));
        inputs.Add(new(24, "attr-rhs.txt", Small.ToArray(), FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
        inputs.Add(new(25, "attr-none.txt", Small.ToArray(), FileAttributes.Normal));
        return inputs.ToArray();
    }

    internal static byte[] Lines(int length, ulong seed = 0x46434201)
    {
        byte[] result = new byte[length];
        Lines(result, ref seed);
        return result;
    }

    private static void Lines(Span<byte> bytes, ref ulong state)
    {
        Span<byte> line = stackalloc byte[55];
        "FileCat cabinet fixture line "u8.CopyTo(line);
        line[36] = (byte)' ';
        line[53] = 13;
        line[54] = 10;
        for (int k = 0; !bytes.IsEmpty; k++)
        {
            Encoding.ASCII.GetBytes(k.ToString("D7", CultureInfo.InvariantCulture), line[29..36]);
            Encoding.ASCII.GetBytes(Next(ref state).ToString("x16", CultureInfo.InvariantCulture), line[37..53]);
            int count = Math.Min(line.Length, bytes.Length);
            line[..count].CopyTo(bytes);
            bytes = bytes[count..];
        }
    }

    internal static byte[] Random(int length, ulong seed = 0x46434203)
    {
        byte[] result = new byte[length];
        Random(result, ref seed);
        return result;
    }

    private static void Random(Span<byte> bytes, ref ulong state)
    {
        while (bytes.Length >= 8)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, Next(ref state));
            bytes = bytes[8..];
        }
        if (!bytes.IsEmpty)
        {
            Span<byte> final = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(final, Next(ref state));
            final[..bytes.Length].CopyTo(bytes);
        }
    }

    internal static byte[] Repeat(int length)
    {
        byte[] result = new byte[length];
        Repeat(result);
        return result;
    }

    private static void Repeat(Span<byte> bytes)
    {
        var line = "FileCat repeats this line so that every method finds matches.\r\n"u8;
        while (!bytes.IsEmpty)
        {
            int count = Math.Min(line.Length, bytes.Length);
            line[..count].CopyTo(bytes);
            bytes = bytes[count..];
        }
    }

    internal static byte[] Sparse(int length, ulong seed)
    {
        byte[] bytes = new byte[length];
        for (int offset = 1000; offset <= bytes.Length - 16; offset += 4096)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset), Next(ref seed));
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset + 8), Next(ref seed));
        }
        return bytes;
    }

    private static byte[] Code(int length, ulong seed)
    {
        byte[] bytes = new byte[length];
        Span<byte> instruction = stackalloc byte[5];
        instruction[0] = 0xE8;
        for (int offset = 0; offset < bytes.Length;)
        {
            int prefix = 8 + (int)(Next(ref seed) % 33);
            for (int i = 0; i < prefix && offset < bytes.Length; i++)
                bytes[offset++] = (byte)(0x40 + Next(ref seed) % 16);
            BinaryPrimitives.WriteInt32LittleEndian(instruction[1..], (int)(Next(ref seed) % 65536) - 32768);
            int count = Math.Min(instruction.Length, bytes.Length - offset);
            instruction[..count].CopyTo(bytes.AsSpan(offset));
            offset += count;
        }
        return bytes;
    }

    private static byte[] Ladder(ulong seed)
    {
        byte[] result = new byte[3149824];
        var tail = result.AsSpan();
        for (int i = 0; i < 7; i++)
        {
            int distance = 24576 << i;
            var shared = tail[..4096];
            Random(shared, ref seed);
            Repeat(tail[4096..distance]);
            shared.CopyTo(tail[distance..]);
            tail = tail[(distance + shared.Length)..];
        }
        return result;
    }

    private static ulong Next(ref ulong state)
    {
        unchecked
        {
            ulong value = state += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }
}
