using System.Buffers.Binary;
using System.Diagnostics;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Writing;

internal enum CabLzxLevel { Normal = 2, Best = 3 }
internal enum CabLzxParse { Optimal, Greedy, Literals }

/// <summary>Bounded LZX bitstream encoder with a raw-block fallback.</summary>
internal sealed partial class CabLzxEncoder
{
    internal readonly record struct Code(uint Value, byte Bits);
    internal readonly record struct TreeOp(int Symbol, int Extra = 0, int Bits = 0);
    // A token occupies the eight bytes reserved by CODECS §5.11. Keeping the
    // distance first avoids the padding of the original positional record.
    private readonly struct Token
    {
        internal readonly int Offset;
        internal readonly ushort Length;
        internal readonly byte Literal;
        internal readonly byte Choice;
        internal Token(byte literal, ushort length, int offset, byte choice)
        { Offset = offset; Length = length; Literal = literal; Choice = choice; }
    }
    internal const int CacheEntries = 32;
    internal const int HashBits = 18;
    internal const int DefaultLiteralBits = 8;
    internal const int DefaultMatchBits = 10;
    internal const int DefaultLengthBits = 7;
    internal const int CancelEveryCalls = 4096;
    internal const uint E8Size = 12_000_000;
    internal const uint TranslationSize = E8Size;
    internal const int MaxFramePayload = 36_864;
    internal const int UnitFrames = 4;
    internal const int BlockUnits = 16;
    internal const int NormalDepth = 48;
    internal const int BestDepth = 1024;
    internal const int NormalPasses = 2;
    internal const int BestPasses = 4;
    internal const long MaxMemoryBytes = ArchiveCabBudget.MaxLzxRetainedBytes;
    internal static int Depth(CabLzxLevel level) => level == CabLzxLevel.Best ? BestDepth : NormalDepth;
    internal static int Passes(CabLzxLevel level) => level == CabLzxLevel.Best ? BestPasses : NormalPasses;
    internal static bool Extended(CabLzxLevel level) => level == CabLzxLevel.Best;
    private readonly int unitFrameCount;
    private readonly int blockUnitCount;
    internal CabLzxParse Parse { get; set; } = CabLzxParse.Optimal;
    internal int FrameGuardCount { get; private set; }
    internal int FrameGuardPrefixCount { get; private set; }
    internal int CostSplitCount { get; private set; }
    private byte[]? oldMain, oldLengths;
    private CabLzxMatchFinder? finder;
    private readonly byte[][] mainByWindow;
    private readonly byte[] reusableLengths = new byte[249];
    private readonly byte[] unitInput;
    private readonly byte[][] stagedFrames;
    private readonly ReadOnlyMemory<byte>[] preparedFrames;
    private readonly int[] preparedOffsets;
    private int frameCursor;
    private readonly Token[] tokens = new Token[CabFormat.FrameBytes];
    private readonly Token[] blockTokens;
    private int tokenCursor;
    private uint r0, r1, r2;
    private long frameOffset;
    private int blockIndex;
    private readonly List<EncodedUnit> pendingUnits;
    private readonly List<EncodedUnit> mergedUnits;
    private readonly EncodedUnit[] unitPool;
    private readonly EncodedUnit[] closedUnits;
    private readonly UnitFrame[] flatFrames;
    private readonly byte[][] outputBuffers;
    private readonly WordWriter[] outputWriters;
    private readonly Payload[] outputPayloads;
    private readonly Histogram[] combinedHistograms = new Histogram[7];
    private readonly Estimate[] costResults = new Estimate[3];
    private readonly byte[][] costNextMainByWindow = new byte[7][];
    private readonly byte[] costNextLengths = new byte[249];
    private readonly byte[] costAlignedLengths = new byte[8];
    private readonly WordWriter costWriter = new(countOnly: true);
    private int costCursor;
    private readonly byte[][] compressedMainLengthsByWindow = new byte[7][];
    private readonly byte[] compressedLengthLengths = new byte[249];
    private readonly byte[] compressedAlignedLengths = new byte[8];
    private readonly byte[][] compressedNextMainByWindow = new byte[7][];
    private readonly byte[] compressedNextLengths = new byte[249];
    private readonly Code[][] compressedMainCodesByWindow = new Code[7][];
    private readonly Code[] compressedLengthCodes = new Code[249];
    private readonly Code[] compressedAlignedCodes = new Code[8];
    private int activeWindowIndex;
    private bool finished;
    internal long FindTicks { get; private set; }
    internal long ParseTicks { get; private set; }
    internal long CostTicks { get; private set; }
    internal long EmitTicks { get; private set; }
    internal long ExpandedPositions { get; private set; }
    internal long RelaxAttempts { get; private set; }
    internal long CandidateVisits { get; private set; }
    internal long FullLengthSteps { get; private set; }

    internal CabLzxEncoder(int unitFrames = UnitFrames, int blockUnits = BlockUnits)
    {
        if (unitFrames is not (2 or 4 or 8) || blockUnits is < 4 or > 32 ||
            (long)unitFrames * blockUnits * CabFormat.FrameBytes > 2_097_152)
            throw new ArgumentOutOfRangeException(nameof(unitFrames));
        unitFrameCount = unitFrames;
        blockUnitCount = blockUnits;
        unitInput = new byte[unitFrames * CabFormat.FrameBytes];
        stagedFrames = new byte[unitFrames * blockUnits][];
        preparedFrames = new ReadOnlyMemory<byte>[unitFrames];
        preparedOffsets = new int[unitFrames];
        blockTokens = new Token[unitFrames * blockUnits * CabFormat.FrameBytes];
        pendingUnits = new List<EncodedUnit>(blockUnits);
        mergedUnits = new List<EncodedUnit>(blockUnits + 1);
        unitPool = new EncodedUnit[blockUnits + 1];
        closedUnits = new EncodedUnit[blockUnits];
        flatFrames = new UnitFrame[unitFrames * blockUnits];
        outputBuffers = new byte[unitFrames * blockUnits][];
        outputWriters = new WordWriter[unitFrames * blockUnits];
        outputPayloads = new Payload[unitFrames * blockUnits];
        unitPassTokens = Enumerable.Range(0, unitFrames)
            .Select(_ => new Token[CabFormat.FrameBytes]).ToArray();
        unitPassCounts = new int[unitFrames];
        mainByWindow = new byte[7][];
        for (int window = 15; window <= 21; window++)
        {
            int slots = window switch { 15 => 30, 16 => 32, 17 => 34, 18 => 36,
                19 => 38, 20 => 42, _ => 50 };
            mainByWindow[window - 15] = new byte[256 + 8 * slots];
        }
        for (int i = 0; i < stagedFrames.Length; i++)
            stagedFrames[i] = new byte[CabFormat.FrameBytes];
        for (int i = 0; i < unitPool.Length; i++)
            unitPool[i] = new EncodedUnit(mainByWindow, unitFrames);
        for (int i = 0; i < combinedHistograms.Length; i++)
        {
            combinedHistograms[i] = new Histogram(mainByWindow[i].Length);
            costNextMainByWindow[i] = new byte[mainByWindow[i].Length];
            compressedMainLengthsByWindow[i] = new byte[mainByWindow[i].Length];
            compressedNextMainByWindow[i] = new byte[mainByWindow[i].Length];
            compressedMainCodesByWindow[i] = new Code[mainByWindow[i].Length];
        }
        for (int i = 0; i < costResults.Length; i++)
            costResults[i] = new Estimate(mainByWindow);
        for (int i = 0; i < outputBuffers.Length; i++)
        {
            outputBuffers[i] = new byte[MaxFramePayload];
            outputWriters[i] = new WordWriter(outputBuffers[i]);
        }
        finder = new CabLzxMatchFinder(21, BestDepth, unitFrames);
        AllocateParsePrices();
    }

    internal void BeginFolder(int windowExponent, CabLzxLevel level)
    {
        if (windowExponent is < 15 or > 21 || level is not (CabLzxLevel.Normal or CabLzxLevel.Best))
            throw new ArgumentOutOfRangeException(nameof(windowExponent));
        activeWindowIndex = windowExponent - 15;
        oldMain = mainByWindow[activeWindowIndex];
        oldLengths = reusableLengths;
        Array.Clear(oldMain);
        Array.Clear(oldLengths);
        ResetParsePrices(windowExponent, level);
        int depth = Depth(level);
        finder!.Reset(windowExponent, depth);
        r0 = r1 = r2 = 1;
        frameOffset = 0;
        blockIndex = 0;
        FrameGuardCount = 0;
        FrameGuardPrefixCount = 0;
        CostSplitCount = 0;
        pendingUnits.Clear();
        tokenCursor = 0;
        frameCursor = 0;
        finished = false;
        FindTicks = ParseTicks = CostTicks = EmitTicks = 0;
        ExpandedPositions = RelaxAttempts = CandidateVisits = FullLengthSteps = 0;
    }

    internal byte[] EncodeFrame(ReadOnlySpan<byte> input, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (oldMain is null || oldLengths is null || finder is null || input.Length is < 1 or > CabFormat.FrameBytes)
            throw new InvalidOperationException("Start an LZX CAB folder before encoding its frames.");
        byte[] frame = input.ToArray();
        Translate(frame, frameOffset, blockIndex, TranslationSize, ct);
        finder.FindFrame(frame, ct);
        uint start0 = r0, start1 = r1, start2 = r2;
        int tokenCount = ParseTokens(frame, finder, ct);
        byte[] raw = RawFrame(frame, blockIndex == 0, r0, r1, r2);
        byte[] nextMain = oldMain.ToArray(), nextLengths = oldLengths.ToArray();
        byte[] compressed = CompressedFrame(frame.Length, blockIndex == 0, tokens.AsSpan(0, tokenCount),
            nextMain, nextLengths, start0, start1, start2);
        bool useCompressed = compressed.Length < raw.Length && compressed.Length <= MaxFramePayload;
        if (useCompressed) { oldMain = nextMain; oldLengths = nextLengths; }
        byte[] payload = useCompressed ? compressed : raw;
        if (payload.Length > MaxFramePayload) throw new InvalidOperationException("An LZX frame exceeded its bound.");
        frameOffset += input.Length;
        blockIndex++;
        return payload;
    }

    private int ParseTokens(ReadOnlySpan<byte> frame, CabLzxMatchFinder matches, CancellationToken ct)
    {
        if (Parse == CabLzxParse.Optimal) return ParseOptimal(frame, matches, ct);
        int count = 0;
        for (int i = 0; i < frame.Length;)
        {
            if ((count & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
            ReadOnlySpan<CabLzxMatch> candidates = matches.MatchesAt(i);
            if (Parse == CabLzxParse.Greedy && !candidates.IsEmpty)
            {
                CabLzxMatch chosen = candidates[^1];
                int offset = chosen.Offset;
                byte choice = offset == r0 ? (byte)0 : offset == r1 ? (byte)1 :
                    offset == r2 ? (byte)2 : (byte)3;
                tokens[count++] = new(0, chosen.Length, offset, choice);
                if (choice == 1) (r0, r1) = (r1, r0);
                else if (choice == 2) (r0, r2) = (r2, r0);
                else if (choice == 3) { r2 = r1; r1 = r0; r0 = (uint)offset; }
                i += chosen.Length;
            }
            else tokens[count++] = new(frame[i++], 0, 0, 0);
        }
        return count;
    }

    private ReadOnlyMemory<Token> StoreTokens(int count)
    {
        if (count < 0 || count > blockTokens.Length - tokenCursor)
            throw new InvalidOperationException("The LZX token block exceeded its bounded storage.");
        tokens.AsSpan(0, count).CopyTo(blockTokens.AsSpan(tokenCursor, count));
        ReadOnlyMemory<Token> result = blockTokens.AsMemory(tokenCursor, count);
        tokenCursor += count;
        return result;
    }

    /// <summary>Length-limited prefix lengths with deterministic package-merge ties.</summary>
    internal static byte[] Lengths(ReadOnlySpan<int> counts, int limit)
    {
        if (counts.Length < 2 || limit is < 1 or > 16 || counts.Length > 1 << limit)
            throw new ArgumentOutOfRangeException(nameof(limit));
        var lengths = new byte[counts.Length];
        var used = new List<CodeNode>();
        for (int symbol = 0; symbol < counts.Length; symbol++)
        {
            if (counts[symbol] < 0) throw new ArgumentOutOfRangeException(nameof(counts));
            if (counts[symbol] > 0) used.Add(new(counts[symbol], symbol));
        }
        if (used.Count <= 1)
        {
            int symbol = used.Count == 0 ? 0 : used[0].Symbol;
            lengths[symbol] = 1;
            lengths[symbol == 0 ? 1 : 0] = 1;
            return lengths;
        }
        used.Sort(static (a, b) => a.Weight != b.Weight ? a.Weight.CompareTo(b.Weight) : a.Symbol.CompareTo(b.Symbol));
        CodeNode[] leaves = used.ToArray();
        CodeNode[] level = leaves;
        for (int depth = 1; depth < limit; depth++)
        {
            var packages = new CodeNode[level.Length / 2];
            for (int i = 0; i < packages.Length; i++)
                packages[i] = new(checked(level[2 * i].Weight + level[2 * i + 1].Weight),
                    level[2 * i], level[2 * i + 1]);
            var merged = new CodeNode[leaves.Length + packages.Length];
            int leaf = 0, package = 0;
            for (int i = 0; i < merged.Length; i++)
                merged[i] = package == packages.Length || leaf < leaves.Length && leaves[leaf].Weight <= packages[package].Weight
                    ? leaves[leaf++] : packages[package++];
            level = merged;
        }
        var stack = new Stack<CodeNode>();
        for (int i = 0; i < 2 * leaves.Length - 2; i++) stack.Push(level[i]);
        while (stack.TryPop(out var node))
        {
            if (node.Symbol >= 0) lengths[node.Symbol]++;
            else { stack.Push(node.Left!); stack.Push(node.Right!); }
        }
        if (lengths.Any(size => size > limit)) throw new InvalidOperationException("The LZX code exceeds its length limit.");
        return lengths;
    }

    private sealed class CodeNode
    {
        internal long Weight { get; }
        internal int Symbol { get; }
        internal CodeNode? Left { get; }
        internal CodeNode? Right { get; }
        internal CodeNode(long weight, int symbol) { Weight = weight; Symbol = symbol; }
        internal CodeNode(long weight, CodeNode left, CodeNode right)
        { Weight = weight; Symbol = -1; Left = left; Right = right; }
    }

    internal void Encode(int windowExponent, CabLzxLevel level, Stream input, long length,
        Action<ReadOnlyMemory<byte>, int> writeBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(writeBlock);
        if (length is < 1 or > CabFormat.MaxFolderBytes || !input.CanRead)
            throw new ArgumentOutOfRangeException(nameof(length));
        BeginFolder(windowExponent, level);
        long offset = 0;
        while (offset < length)
        {
            ct.ThrowIfCancellationRequested();
            int count = (int)Math.Min(unitInput.Length, length - offset);
            input.ReadExactly(unitInput.AsSpan(0, count));
            EncodeUnit(unitInput.AsSpan(0, count), writeBlock, ct);
            offset += count;
        }
        Finish(writeBlock, ct);
    }

    internal static void Translate(Span<byte> frame, long frameOffset, int blockIndex, uint size,
        CancellationToken ct)
    {
        if (blockIndex >= 32768) return;
        int work = 0;
        for (int i = 0; i < frame.Length - 10;)
        {
            if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
            if (frame[i] != 0xe8) { i++; continue; }
            Span<byte> operand = frame.Slice(i + 1, 4);
            long relative = BinaryPrimitives.ReadInt32LittleEndian(operand);
            long current = frameOffset + i;
            if (relative >= -current && relative < (long)size - current)
                BinaryPrimitives.WriteUInt32LittleEndian(operand, unchecked((uint)(relative + current)));
            else if (relative >= (long)size - current && relative < size)
                BinaryPrimitives.WriteUInt32LittleEndian(operand, unchecked((uint)(relative - size)));
            i += 5;
        }
    }

    internal static byte[] RawFrame(ReadOnlySpan<byte> frame, bool firstFrame,
        uint r0 = 1, uint r1 = 1, uint r2 = 1)
    {
        if (frame.Length is < 1 or > CabFormat.FrameBytes) throw new ArgumentOutOfRangeException(nameof(frame));
        var writer = new WordWriter();
        if (firstFrame)
        {
            writer.Bits(1, 1);
            writer.Bits(TranslationSize >> 16, 16);
            writer.Bits(TranslationSize & 65535, 16);
        }
        writer.Bits(3, 3);
        writer.Bits((uint)frame.Length, 24);
        writer.PadWord(force: true);
        writer.U32(r0); writer.U32(r1); writer.U32(r2);
        writer.Plain(frame);
        if ((frame.Length & 1) != 0) writer.Plain([0]);
        return writer.ToArray();
    }

    private static byte[] CompressedFrame(int frameLength, bool firstFrame, ReadOnlySpan<Token> tokens,
        byte[] oldMain, byte[] oldLengths, uint r0, uint r1, uint r2)
    {
        int[] mainCount = new int[oldMain.Length];
        int[] lengthCount = new int[249];
        foreach (Token token in tokens)
        {
            if (token.Length == 0) mainCount[token.Literal]++;
            else
            {
                int slot = token.Choice < 3 ? token.Choice : Slot(token.Offset);
                mainCount[256 + 8 * slot + Math.Min(token.Length - 2, 7)]++;
                if (token.Length >= 9) lengthCount[token.Length - 9]++;
            }
        }
        byte[] main = Lengths(mainCount, 16);
        byte[] lengths = Lengths(lengthCount, 16);
        var writer = new WordWriter();
        if (firstFrame)
        {
            writer.Bits(1, 1);
            writer.Bits(TranslationSize >> 16, 16);
            writer.Bits(TranslationSize & 65535, 16);
        }
        writer.Bits(1, 3);
        writer.Bits((uint)frameLength, 24);
        SendLengths(writer, oldMain.AsSpan(0, 256), main.AsSpan(0, 256));
        SendLengths(writer, oldMain.AsSpan(256), main.AsSpan(256));
        SendLengths(writer, oldLengths, lengths);
        Code[] codes = Canonical(main), lengthCodes = Canonical(lengths);
        foreach (Token token in tokens)
        {
            if (token.Length == 0) { writer.Put(codes[token.Literal]); continue; }
            int slot = token.Choice < 3 ? token.Choice : Slot(token.Offset);
            if (token.Choice == 0 && r0 != token.Offset ||
                token.Choice == 1 && r1 != token.Offset ||
                token.Choice == 2 && r2 != token.Offset ||
                token.Choice == 3 && (r0 == token.Offset || r1 == token.Offset || r2 == token.Offset))
                throw new InvalidOperationException("An LZX token disagrees with its repeat state.");
            writer.Put(codes[256 + 8 * slot + Math.Min(token.Length - 2, 7)]);
            if (token.Length >= 9) writer.Put(lengthCodes[token.Length - 9]);
            if (token.Choice == 1) (r0, r1) = (r1, r0);
            else if (token.Choice == 2) (r0, r2) = (r2, r0);
            else if (token.Choice == 3)
            {
                int bits = FooterBits(slot);
                writer.Bits((uint)(token.Offset + 2 - SlotBases[slot]), bits);
                r2 = r1; r1 = r0; r0 = (uint)token.Offset;
            }
        }
        writer.PadWord();
        return writer.ToArray();
    }

    private static readonly int[] SlotBases = BuildSlotBases();
    private static readonly byte[] OffsetSlots = BuildOffsetSlots();
    private static int FooterBits(int slot) => slot < 4 ? 0 : Math.Min(17, slot / 2 - 1);
    private static int[] BuildSlotBases()
    {
        var result = new int[50];
        for (int i = 1; i < result.Length; i++) result[i] = result[i - 1] + (1 << FooterBits(i - 1));
        return result;
    }

    private static int Slot(int offset)
    {
        if ((uint)offset >= (uint)OffsetSlots.Length || offset == 0)
            throw new InvalidOperationException("An LZX offset has no position slot.");
        return OffsetSlots[offset];
    }

    private static byte[] BuildOffsetSlots()
    {
        var slots = new byte[1 << 21];
        int slot = 3;
        for (int offset = 1; offset < slots.Length; offset++)
        {
            while (slot + 1 < SlotBases.Length && SlotBases[slot + 1] <= offset + 2) slot++;
            slots[offset] = (byte)slot;
        }
        return slots;
    }

    private static void SendLengths(WordWriter writer, Span<byte> old, ReadOnlySpan<byte> fresh)
    {
        var operations = new List<TreeOp>();
        for (int i = 0; i < fresh.Length;)
        {
            byte value = fresh[i];
            int run = 1;
            while (i + run < fresh.Length && fresh[i + run] == value) run++;
            if (value == 0 && run >= 20)
            {
                run = Math.Min(run, 51);
                operations.Add(new(18, run - 20, 5));
            }
            else if (value == 0 && run >= 4)
            {
                run = Math.Min(run, 19);
                operations.Add(new(17, run - 4, 4));
            }
            else
            {
                if (run >= 4)
                    run = Math.Min(run, 5);
                int delta = (old[i] - value + 17) % 17;
                if (run >= 4)
                {
                    operations.Add(new(19, run - 4, 1));
                    operations.Add(new(delta));
                }
                else { run = 1; operations.Add(new(delta)); }
            }
            i += run;
        }
        fresh.CopyTo(old);
        int[] counts = new int[20];
        foreach (var operation in operations) counts[operation.Symbol]++;
        byte[] pre = Lengths(counts, 15);
        foreach (byte size in pre) writer.Bits(size, 4);
        Code[] codes = Canonical(pre);
        foreach (var operation in operations)
        {
            writer.Put(codes[operation.Symbol]);
            writer.Bits((uint)operation.Extra, operation.Bits);
        }
    }

    internal static Code[] Canonical(ReadOnlySpan<byte> lengths)
    {
        var result = new Code[lengths.Length];
        Canonical(lengths, result);
        return result;
    }

    private static void Canonical(ReadOnlySpan<byte> lengths, Span<Code> result,
        CancellationToken ct = default)
    {
        if (result.Length != lengths.Length) throw new ArgumentException("The LZX code workspace has the wrong length.");
        result.Clear();
        uint code = 0;
        int previous = 0, work = 0;
        for (int bits = 1; bits <= 16; bits++)
            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                if (lengths[symbol] == bits)
                {
                    code <<= bits - previous;
                    result[symbol] = new(code++, (byte)bits);
                    previous = bits;
                }
            }
    }

    private sealed class WordWriter
    {
        private readonly MemoryStream? stream;
        private readonly byte[]? fixedBuffer;
        private readonly bool countOnly;
        private ushort word;
        private int filled;
        private int position;
        internal long BitCount { get; private set; }
        internal bool Overflow => fixedBuffer is not null && position > fixedBuffer.Length;

        internal WordWriter(bool countOnly = false)
        {
            this.countOnly = countOnly;
            if (!countOnly) stream = new MemoryStream();
        }

        internal WordWriter(byte[] buffer) => fixedBuffer = buffer;

        internal void Reset()
        {
            word = 0;
            filled = 0;
            position = 0;
            BitCount = 0;
            stream?.SetLength(0);
        }

        internal void Bits(uint value, int count)
        {
            if (count is < 0 or > 32) throw new ArgumentOutOfRangeException(nameof(count));
            if (countOnly) { BitCount += count; return; }
            for (int i = count - 1; i >= 0; i--)
            {
                word |= (ushort)(((value >> i) & 1) << (15 - filled));
                if (++filled == 16) Flush();
            }
        }

        internal void Put(Code code)
        {
            if (code.Bits == 0) throw new InvalidOperationException("The LZX code is absent.");
            Bits(code.Value, code.Bits);
        }

        internal void PadWord(bool force = false)
        {
            if (filled != 0 || force) Flush();
        }

        internal void U32(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            Plain(bytes);
        }

        internal void Plain(ReadOnlySpan<byte> bytes)
        {
            if (filled != 0 || countOnly) throw new InvalidOperationException("Bitstream data is not aligned.");
            WriteBytes(bytes);
        }

        internal byte[] ToArray()
        {
            if (filled != 0 || stream is null) throw new InvalidOperationException("The LZX frame was not aligned.");
            return stream.ToArray();
        }

        internal ReadOnlyMemory<byte> ToMemory()
        {
            if (filled != 0 || fixedBuffer is null) throw new InvalidOperationException("The LZX frame was not aligned.");
            return fixedBuffer.AsMemory(0, Math.Min(position, fixedBuffer.Length));
        }

        private void Flush()
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, word);
            WriteBytes(bytes);
            word = 0;
            filled = 0;
        }

        private void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            if (fixedBuffer is null) { stream!.Write(bytes); return; }
            int retained = Math.Max(0, Math.Min(bytes.Length, fixedBuffer.Length - position));
            if (retained != 0) bytes[..retained].CopyTo(fixedBuffer.AsSpan(position));
            position += bytes.Length;
        }
    }
}
