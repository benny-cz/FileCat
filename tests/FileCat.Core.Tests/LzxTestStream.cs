using System.Buffers.Binary;
using System.Numerics;

namespace FileCat.Tests;

// Test stream construction from CODECS.md §§3, 5.7 and TESTS.md §1.1.
internal static class LzxTestStream
{
    internal sealed record Frame(byte[] Payload, int PlainLength);
    internal sealed record Token(byte Value, int Length, int Offset, int Repeat)
    {
        internal static Token Literal(byte value) => new(value, 1, 0, -1);
        internal static Token Match(int length, int offset) => new(0, length, offset, -1);
        internal static Token Repeated(int length, int repeat) => new(0, length, 0, repeat);
    }

    internal sealed record Block(int Type, int Length, Token[] Tokens, byte[] Bytes, uint R0, uint R1, uint R2)
    {
        internal static Block Raw(byte[] bytes, uint r0 = 1, uint r1 = 1, uint r2 = 1) => new(3, bytes.Length, [], bytes, r0, r1, r2);
        internal static Block Compressed(int type, params Token[] tokens) => new(type, tokens.Sum(token => token.Length), tokens, [], 0, 0, 0);
    }

    private readonly record struct Code(int Value, byte Bits);
    private readonly record struct Operation(int Symbol, int Extra = 0, int Bits = 0);
    private static readonly int[] PositionSlots = [30, 32, 34, 36, 38, 42, 50];
    private static readonly int[] Bases = MakeBases();

    internal static Frame[] Build(int window, int[] frames, Block[] blocks, bool translate = false, uint translationSize = 0,
        bool padLastRawBlock = true)
    {
        if (window is < 15 or > 21 || frames.Any(size => size is < 1 or > 32768) ||
            blocks.Any(block => block.Type is < 1 or > 3 || block.Length is < 1 or > 0xffffff) ||
            frames.Sum() != blocks.Sum(block => block.Length))
            throw new ArgumentException("The LZX frames and blocks must cover the same data.");

        int slots = PositionSlots[window - 15];
        byte[] oldMain = new byte[256 + 8 * slots], oldLengths = new byte[249];
        var payloads = new Frame[frames.Length];
        int blockIndex = -1, blockPosition = 0, tokenIndex = 0;
        Block? current = null;
        Code[] main = [], lengthCodes = [], align = [];
        bool oddRawEnded = false;
        for (int frame = 0; frame < frames.Length; frame++)
        {
            var writer = new RawWriter();
            if (frame == 0)
            {
                writer.Bits(translate ? 1u : 0u, 1);
                if (translate)
                {
                    writer.Bits(translationSize >> 16, 16);
                    writer.Bits(translationSize & 65535, 16);
                }
            }
            int remaining = frames[frame];
            while (remaining > 0)
            {
                if (current is null || blockPosition == current.Length)
                {
                    if (oddRawEnded) writer.Plain([0]);
                    oddRawEnded = false;
                    current = blocks[++blockIndex];
                    blockPosition = tokenIndex = 0;
                    writer.Bits((uint)current.Type, 3);
                    writer.Bits((uint)current.Length, 24);
                    if (current.Type == 3)
                    {
                        writer.PadWord(force: true);
                        writer.U32(current.R0);
                        writer.U32(current.R1);
                        writer.U32(current.R2);
                    }
                    else
                    {
                        (main, lengthCodes, align) = SendBlockTrees(writer, current, slots, oldMain, oldLengths);
                    }
                }

                if (current.Type == 3)
                {
                    int count = Math.Min(remaining, current.Length - blockPosition);
                    writer.Plain(current.Bytes.AsSpan(blockPosition, count));
                    blockPosition += count;
                    remaining -= count;
                    oddRawEnded = blockPosition == current.Length && (current.Length & 1) != 0;
                    continue;
                }

                var token = current.Tokens[tokenIndex++];
                if (token.Length > remaining || token.Length > current.Length - blockPosition)
                    throw new ArgumentException("A token crosses an LZX frame or block boundary.");
                Emit(writer, current.Type, token, slots, main, lengthCodes, align);
                remaining -= token.Length;
                blockPosition += token.Length;
            }
            if (frame == frames.Length - 1 && oddRawEnded && padLastRawBlock) writer.Plain([0]);
            writer.PadWord();
            payloads[frame] = new(writer.ToArray(), frames[frame]);
        }
        return payloads;
    }

    // A complete 17-symbol main tree with two used literals of lengths 9 and 10.
    // It deliberately spends the entire 38,912-byte FDI allowance on one frame.
    internal static Frame LongCodeLimitFrame()
    {
        const int plain = 32768, payloadLimit = 38912;
        var writer = new RawWriter();
        writer.Bits(0, 1); // no E8 translation
        writer.Bits(1, 3); // verbatim block
        writer.Bits(plain, 24);
        byte[] main = new byte[496], oldMain = new byte[main.Length], oldLengths = new byte[249];
        main[0] = 9;
        main[1] = 10;
        for (int i = 1; i <= 8; i++) main[i + 1] = (byte)i;
        for (int i = 11; i <= 15; i++) main[i - 1] = (byte)i;
        main[15] = main[16] = 16;
        SendLengths(writer, oldMain.AsSpan(0, 256), main.AsSpan(0, 256));
        SendLengths(writer, oldMain.AsSpan(256), main.AsSpan(256));
        SendLengths(writer, oldLengths, new byte[oldLengths.Length]);
        int tenBitLiterals = payloadLimit * 8 - writer.BitLength - 9 * plain;
        if (tenBitLiterals is < 0 or > plain) throw new InvalidOperationException("The LZX limit tree is too large.");
        for (int i = 0; i < plain; i++)
            writer.Bits(i < tenBitLiterals ? 1022u : 510u, i < tenBitLiterals ? 10 : 9);
        writer.PadWord();
        byte[] payload = writer.ToArray();
        if (payload.Length != payloadLimit) throw new InvalidOperationException("The LZX limit payload changed.");
        return new(payload, plain);
    }

    private static (Code[], Code[], Code[]) SendBlockTrees(RawWriter writer, Block block, int slots, byte[] oldMain, byte[] oldLengths)
    {
        bool[] usedMain = new bool[oldMain.Length], usedLengths = new bool[oldLengths.Length], usedAligned = new bool[8];
        foreach (var token in block.Tokens)
        {
            if (token.Length == 1)
            {
                usedMain[token.Value] = true;
                continue;
            }
            var (slot, footer, bits) = Position(token, slots);
            usedMain[MainElement(token.Length, slot)] = true;
            if (token.Length >= 9) usedLengths[token.Length - 9] = true;
            if (block.Type == 2 && bits >= 3) usedAligned[footer & 7] = true;
        }
        byte[] main = CompleteLengths(usedMain), lengths = CompleteLengths(usedLengths), aligned = CompleteLengths(usedAligned);
        if (block.Type == 2)
            foreach (byte bits in aligned) writer.Bits(bits, 3);
        SendLengths(writer, oldMain.AsSpan(0, 256), main.AsSpan(0, 256));
        SendLengths(writer, oldMain.AsSpan(256), main.AsSpan(256));
        SendLengths(writer, oldLengths, lengths);
        return (Canonical(main), Canonical(lengths), Canonical(aligned));
    }

    private static void Emit(RawWriter writer, int type, Token token, int slots, Code[] main, Code[] lengths, Code[] aligned)
    {
        if (token.Length == 1)
        {
            writer.Put(main[token.Value]);
            return;
        }
        var (slot, footer, bits) = Position(token, slots);
        writer.Put(main[MainElement(token.Length, slot)]);
        if (token.Length >= 9) writer.Put(lengths[token.Length - 9]);
        if (type == 2 && bits >= 3)
        {
            writer.Bits((uint)(footer >> 3), bits - 3);
            writer.Put(aligned[footer & 7]);
        }
        else writer.Bits((uint)footer, bits);
    }

    private static int MainElement(int length, int slot) => 256 + 8 * slot + Math.Min(length - 2, 7);

    private static (int Slot, int Value, int Bits) Position(Token token, int slots)
    {
        if (token.Length is < 2 or > 257) throw new ArgumentOutOfRangeException(nameof(token));
        if (token.Repeat is >= 0 and <= 2) return (token.Repeat, 0, 0);
        int form = checked(token.Offset + 2);
        if (token.Offset < 1 || form >= Bases[slots]) throw new ArgumentOutOfRangeException(nameof(token));
        int slot = 3;
        while (Bases[slot + 1] <= form) slot++;
        return (slot, form - Bases[slot], FooterBits(slot));
    }

    private static int FooterBits(int slot) => slot < 4 ? 0 : Math.Min(17, slot / 2 - 1);

    private static int[] MakeBases()
    {
        var result = new int[51];
        for (int i = 0; i < result.Length - 1; i++) result[i + 1] = result[i] + (1 << FooterBits(i));
        return result;
    }

    internal static byte[] CompleteLengths(bool[] used)
    {
        int[] elements = Enumerable.Range(0, used.Length).Where(index => used[index]).ToArray();
        byte[] lengths = new byte[used.Length];
        if (elements.Length == 0) return lengths;
        if (elements.Length == 1)
        {
            lengths[elements[0]] = 1;
            lengths[elements[0] == 0 ? 1 : 0] = 1;
            return lengths;
        }
        int bits = BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)elements.Length));
        int shorter = (1 << bits) - elements.Length;
        for (int i = 0; i < elements.Length; i++) lengths[elements[i]] = (byte)(i < shorter ? bits - 1 : bits);
        return lengths;
    }

    private static Code[] Canonical(byte[] lengths)
    {
        var codes = new Code[lengths.Length];
        int code = 0, previousBits = 0;
        foreach (int symbol in Enumerable.Range(0, lengths.Length).Where(symbol => lengths[symbol] != 0).OrderBy(symbol => lengths[symbol]))
        {
            int bits = lengths[symbol];
            code <<= bits - previousBits;
            codes[symbol] = new(code++, (byte)bits);
            previousBits = bits;
        }
        return codes;
    }

    internal static void SendLengths(RawWriter writer, Span<byte> old, ReadOnlySpan<byte> lengths)
    {
        List<Operation> ops = [];
        for (int i = 0; i < lengths.Length;)
        {
            byte value = lengths[i];
            int run = 1;
            while (i + run < lengths.Length && lengths[i + run] == value) run++;
            int delta = (old[i] - value + 17) % 17;
            if (value == 0 && run >= 20)
            {
                run = Math.Min(51, run);
                ops.Add(new(18, run - 20, 5));
            }
            else if (value == 0 && run >= 4)
            {
                run = Math.Min(19, run);
                ops.Add(new(17, run - 4, 4));
            }
            else if (run >= 4)
            {
                run = Math.Min(5, run);
                ops.Add(new(19, run - 4, 1));
                ops.Add(new(delta));
            }
            else
            {
                run = 1;
                ops.Add(new(delta));
            }
            i += run;
        }
        lengths.CopyTo(old);
        bool[] used = new bool[20];
        foreach (var op in ops) used[op.Symbol] = true;
        byte[] pre = CompleteLengths(used);
        foreach (byte size in pre) writer.Bits(size, 4);
        Code[] codes = Canonical(pre);
        foreach (var op in ops)
        {
            writer.Put(codes[op.Symbol]);
            writer.Bits((uint)op.Extra, op.Bits);
        }
    }

    internal sealed class RawWriter
    {
        private readonly List<byte> output = [];
        private int word, bits;
        internal bool IsAligned => bits == 0;
        internal int BitLength => output.Count * 8 + bits;

        internal void Bits(uint value, int length)
        {
            if (length is < 0 or > 32) throw new ArgumentOutOfRangeException(nameof(length));
            for (int i = length - 1; i >= 0; i--)
            {
                word = (word << 1) | (int)((value >> i) & 1);
                if (++bits == 16) EndWord();
            }
        }

        internal void Put(int value, int length) => Bits((uint)value, length);
        private void EndWord()
        {
            output.Add((byte)word);
            output.Add((byte)(word >> 8));
            word = bits = 0;
        }

        internal void PadWord(bool force = false)
        {
            if (bits != 0 || force) Bits(0, 16 - bits);
        }

        internal void Plain(ReadOnlySpan<byte> bytes)
        {
            if (bits != 0) throw new InvalidOperationException("Finish the current word before writing raw bytes.");
            foreach (byte value in bytes) output.Add(value);
        }

        internal void U32(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            Plain(bytes);
        }

        internal byte[] ToArray()
        {
            if (bits != 0) throw new InvalidOperationException("The fixture ends inside a word.");
            return output.ToArray();
        }
    }

    private static void Put(this RawWriter writer, Code code) => writer.Put(code.Value, code.Bits);
}
