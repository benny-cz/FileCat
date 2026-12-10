using FileCat.Core.Archives.Cab;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FileCat.Archives.Writing;

internal sealed partial class CabLzxEncoder
{
    private sealed class UnitFrame
    {
        internal ReadOnlyMemory<byte> Bytes;
        internal ReadOnlyMemory<Token> Tokens;
        internal uint R0, R1, R2;
        internal void Set(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<Token> tokens, uint r0, uint r1, uint r2)
        { Bytes = bytes; Tokens = tokens; R0 = r0; R1 = r1; R2 = r2; }
    }
    private sealed class Histogram(int mainElements)
    {
        internal readonly int[] Main = new int[mainElements];
        internal readonly int[] Length = new int[249];
        internal readonly int[] Aligned = new int[8];
        internal long FooterBits;
        internal void Clear()
        { Array.Clear(Main); Array.Clear(Length); Array.Clear(Aligned); FooterBits = 0; }
    }
    private sealed class Estimate
    {
        private readonly byte[][] mainByWindow;
        internal byte[] Main { get; private set; }
        internal readonly byte[] Length = new byte[249];
        internal long Bits;
        internal Estimate(byte[][] mainShapes)
        {
            mainByWindow = new byte[mainShapes.Length][];
            for (int i = 0; i < mainShapes.Length; i++)
                mainByWindow[i] = new byte[mainShapes[i].Length];
            Main = mainByWindow[^1];
        }
        internal void SelectWindow(int index) => Main = mainByWindow[index];
    }
    private readonly record struct Payload(ReadOnlyMemory<byte> Bytes, bool Overflow)
    {
        internal int Length => Overflow ? MaxFramePayload + 1 : Bytes.Length;
    }
    private sealed class EncodedUnit
    {
        private readonly UnitFrame[][] frameVariants;
        private readonly Histogram[] histograms;
        internal UnitFrame[] Frames { get; private set; }
        internal int Length, FirstFrame;
        internal uint EndR0, EndR1, EndR2;
        internal Histogram Histogram { get; private set; }
        internal EncodedUnit(byte[][] mainByWindow, int unitFrames)
        {
            var frames = new UnitFrame[unitFrames];
            for (int i = 0; i < frames.Length; i++) frames[i] = new UnitFrame();
            frameVariants = new UnitFrame[unitFrames][];
            for (int count = 1; count <= unitFrames; count++)
                frameVariants[count - 1] = frames.AsSpan(0, count).ToArray();
            Frames = frameVariants[^1];
            histograms = new Histogram[mainByWindow.Length];
            for (int i = 0; i < histograms.Length; i++)
                histograms[i] = new Histogram(mainByWindow[i].Length);
            Histogram = histograms[^1];
        }
        internal void Reset(int frameCount, int windowIndex)
        {
            Frames = frameVariants[frameCount - 1];
            Histogram = histograms[windowIndex];
            Histogram.Clear();
        }
        internal void Set(int length, int firstFrame, uint r0, uint r1, uint r2)
        { Length = length; FirstFrame = firstFrame; EndR0 = r0; EndR1 = r1; EndR2 = r2; }
    }

    private EncodedUnit AcquireUnit(int frameCount)
    {
        foreach (EncodedUnit candidate in unitPool)
            if (!pendingUnits.Contains(candidate))
            {
                candidate.Reset(frameCount, activeWindowIndex);
                return candidate;
            }
        throw new InvalidOperationException("The LZX unit block exceeded its bounded storage.");
    }

    /// <summary>Encodes one complete unit, or the final shorter unit of a folder.</summary>
    internal void EncodeUnit(ReadOnlySpan<byte> input, Action<ReadOnlyMemory<byte>, int> writeBlock,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writeBlock);
        if (finished || oldMain is null || oldLengths is null || finder is null ||
            input.Length < 1 || input.Length > unitFrameCount * CabFormat.FrameBytes)
            throw new InvalidOperationException("Start an LZX CAB folder before encoding its units.");
        ct.ThrowIfCancellationRequested();
        costCursor = 0;
        int count = (input.Length + CabFormat.FrameBytes - 1) / CabFormat.FrameBytes;
        int unitTokenStart = tokenCursor;
        if (frameCursor > stagedFrames.Length - count)
            throw new InvalidOperationException("The LZX frame block exceeded its bounded storage.");
        EncodedUnit unit = AcquireUnit(count);
        UnitFrame[] frames = unit.Frames;
        ReadOnlyMemory<byte>[] prepared = preparedFrames;
        int[] offsets = preparedOffsets;
        int firstBlockIndex = blockIndex;
        finder.BeginUnit();
        for (int i = 0, at = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            int length = Math.Min(CabFormat.FrameBytes, input.Length - at);
            byte[] buffer = stagedFrames[frameCursor++];
            input.Slice(at, length).CopyTo(buffer);
            Span<byte> bytes = buffer.AsSpan(0, length);
            Translate(bytes, frameOffset, blockIndex, TranslationSize, ct);
            long started = Stopwatch.GetTimestamp();
            finder.FindUnitFrame(bytes, ct);
            FindTicks += Stopwatch.GetTimestamp() - started;
            prepared[i] = buffer.AsMemory(0, length);
            offsets[i] = at;
            frameOffset += length;
            blockIndex++;
            at += length;
        }

        long parseStarted = Stopwatch.GetTimestamp();
        if (Parse == CabLzxParse.Optimal)
            ParseOptimalUnit(prepared, offsets, frames, finder, ct);
        else
        {
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                finder.SelectFrame(offsets[i], prepared[i].Length);
                uint frame0 = r0, frame1 = r1, frame2 = r2;
                int tokenCount = ParseTokens(prepared[i].Span, finder, ct);
                frames[i].Set(prepared[i], StoreTokens(tokenCount), frame0, frame1, frame2);
            }
        }
        ParseTicks += Stopwatch.GetTimestamp() - parseStarted;

        unit.Set(input.Length, firstBlockIndex, r0, r1, r2);
        CountTokens(frames, unit.Histogram, ct);
        byte[] baseMain = oldMain, baseLengths = oldLengths;
        Estimate? before = null;
        if (pendingUnits.Count != 0)
        {
            before = MeasuredCost(Combine(pendingUnits, oldMain.Length, ct), baseMain, baseLengths, ct);
            baseMain = before.Main;
            baseLengths = before.Length;
        }
        Estimate own = MeasuredCost(unit.Histogram, baseMain, baseLengths, ct);
        if (own.Bits >= 8L * input.Length + 139)
        {
            FlushPending(writeBlock, ct);
            long started = Stopwatch.GetTimestamp();
            EmitRaw(unit, writeBlock, ct);
            EmitTicks += Stopwatch.GetTimestamp() - started;
            tokenCursor = 0;
            frameCursor = 0;
            return;
        }
        if (pendingUnits.Count != 0)
        {
            mergedUnits.Clear();
            mergedUnits.AddRange(pendingUnits);
            mergedUnits.Add(unit);
            Estimate joined = MeasuredCost(Combine(mergedUnits, oldMain.Length, ct), oldMain, oldLengths, ct);
            if (before!.Bits + own.Bits < joined.Bits)
            {
                CostSplitCount++;
                int unitTokenCount = tokenCursor - unitTokenStart;
                FlushPending(writeBlock, ct);
                RebaseUnitTokens(unit, unitTokenStart, unitTokenCount);
                RebaseUnitFrames(unit);
            }
        }
        pendingUnits.Add(unit);
        if (pendingUnits.Count == blockUnitCount) FlushPending(writeBlock, ct);
    }

    internal void Finish(Action<ReadOnlyMemory<byte>, int> writeBlock, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writeBlock);
        if (finished || oldMain is null || oldLengths is null)
            throw new InvalidOperationException("Finish an active LZX CAB folder once.");
        FlushPending(writeBlock, ct);
        finished = true;
    }

    private void FlushPending(Action<ReadOnlyMemory<byte>, int> writeBlock, CancellationToken ct)
    {
        if (pendingUnits.Count == 0) return;
        int count = pendingUnits.Count;
        for (int i = 0; i < count; i++) closedUnits[i] = pendingUnits[i];
        pendingUnits.Clear();
        long started = Stopwatch.GetTimestamp();
        EmitCompressedGuarded(closedUnits.AsSpan(0, count), writeBlock, ct);
        EmitTicks += Stopwatch.GetTimestamp() - started;
        tokenCursor = 0;
        frameCursor = 0;
    }

    private void RebaseUnitTokens(EncodedUnit unit, int source, int count)
    {
        // FlushPending has closed the older block. Move the new unit's complete
        // contiguous token range before remapping individual frame slices.
        blockTokens.AsSpan(source, count).CopyTo(blockTokens);
        int at = 0;
        for (int i = 0; i < unit.Frames.Length; i++)
        {
            UnitFrame frame = unit.Frames[i];
            frame.Tokens = blockTokens.AsMemory(at, frame.Tokens.Length);
            at += frame.Tokens.Length;
        }
        tokenCursor = count;
    }

    private void RebaseUnitFrames(EncodedUnit unit)
    {
        // The older block has been emitted. Move the pending unit's translated
        // frames to the front so the next block can use the whole staging arena.
        for (int i = 0; i < unit.Frames.Length; i++)
        {
            UnitFrame frame = unit.Frames[i];
            byte[] destination = stagedFrames[frameCursor++];
            frame.Bytes.Span.CopyTo(destination);
            frame.Bytes = destination.AsMemory(0, frame.Bytes.Length);
        }
    }

    private void EmitCompressedGuarded(ReadOnlySpan<EncodedUnit> units,
        Action<ReadOnlyMemory<byte>, int> writeBlock, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ReadOnlySpan<Payload> payloads = Compress(units, oldMain!, oldLengths!, ct,
            out byte[] nextMain, out byte[] nextLengths);
        int badFrame = -1;
        for (int i = 0; i < payloads.Length; i++)
            if (payloads[i].Length > MaxFramePayload) { badFrame = i; break; }
        if (badFrame < 0)
        {
            oldMain = nextMain; oldLengths = nextLengths;
            Emit(payloads, flatFrames.AsSpan(0, payloads.Length), writeBlock, ct);
            return;
        }
        int offender = 0, cursor = 0;
        while (cursor + units[offender].Frames.Length <= badFrame)
            cursor += units[offender++].Frames.Length;
        if (offender > 0)
        {
            FrameGuardPrefixCount++;
            // The guard keeps the code lengths and block type chosen for the full block.
            // Only the 24-bit uncompressed block length changes when the prefix closes.
            // Rebuilding codes from the prefix histogram here can make a previously
            // measured frame larger than the guard limit and changes the agreed stream.
            ReadOnlySpan<EncodedUnit> prefix = units[..offender];
            Histogram fullHistogram = Combine(units, oldMain!.Length, ct);
            ReadOnlySpan<Payload> prefixPayloads = Compress(prefix, oldMain, oldLengths!, ct,
                out byte[] prefixMain, out byte[] prefixLengths, fullHistogram);
            foreach (Payload payload in prefixPayloads)
                if (payload.Length > MaxFramePayload)
                    throw new InvalidOperationException("An LZX guard prefix exceeded its measured frame bound.");
            oldMain = prefixMain; oldLengths = prefixLengths;
            Emit(prefixPayloads, flatFrames.AsSpan(0, prefixPayloads.Length), writeBlock, ct);
        }
        FrameGuardCount++;
        EmitRaw(units[offender], writeBlock, ct);
        if (offender + 1 < units.Length)
            EmitCompressedGuarded(units[(offender + 1)..], writeBlock, ct);
    }

    private ReadOnlySpan<Payload> Compress(ReadOnlySpan<EncodedUnit> units, byte[] oldMain, byte[] oldLengths,
        CancellationToken ct,
        out byte[] nextMain, out byte[] nextLengths, Histogram? fixedHistogram = null)
    {
        int frameCount = 0, length = 0;
        foreach (EncodedUnit unit in units)
        {
            length += unit.Length;
            foreach (UnitFrame frame in unit.Frames) flatFrames[frameCount++] = frame;
        }
        ReadOnlySpan<UnitFrame> frames = flatFrames.AsSpan(0, frameCount);
        return CompressedUnit(frames, length, units[0].FirstFrame == 0,
            oldMain, oldLengths, frames[0].R0, frames[0].R1, frames[0].R2,
            fixedHistogram ?? Combine(units, oldMain.Length, ct), ct,
            out nextMain, out nextLengths);
    }

    private static void CountTokens(UnitFrame[] frames, Histogram histogram, CancellationToken ct)
    {
        long footerBits = 0;
        int work = 0;
        foreach (UnitFrame frame in frames)
            foreach (Token token in frame.Tokens.Span)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                if (token.Length == 0) { histogram.Main[token.Literal]++; continue; }
                int slot = token.Choice < 3 ? token.Choice : Slot(token.Offset);
                histogram.Main[256 + 8 * slot + Math.Min(token.Length - 2, 7)]++;
                if (token.Length >= 9) histogram.Length[token.Length - 9]++;
                if (token.Choice == 3)
                {
                    int bits = FooterBits(slot);
                    footerBits += bits;
                    if (bits >= 3) histogram.Aligned[(token.Offset + 2 - SlotBases[slot]) & 7]++;
                }
            }
        histogram.FooterBits = footerBits;
    }

    private Histogram Combine(IReadOnlyList<EncodedUnit> units, int mainElements, CancellationToken ct)
    {
        if (units is List<EncodedUnit> list)
            return Combine(CollectionsMarshal.AsSpan(list), mainElements, ct);
        throw new InvalidOperationException("The LZX unit collection is not a bounded list.");
    }

    private Histogram Combine(ReadOnlySpan<EncodedUnit> units, int mainElements, CancellationToken ct)
    {
        Histogram combined = combinedHistograms[activeWindowIndex];
        if (combined.Main.Length != mainElements)
            throw new InvalidOperationException("The LZX histogram disagrees with its window.");
        combined.Clear();
        long footerBits = 0;
        int work = 0;
        foreach (EncodedUnit unit in units)
        {
            for (int i = 0; i < mainElements; i++)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                combined.Main[i] += unit.Histogram.Main[i];
            }
            for (int i = 0; i < 249; i++)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                combined.Length[i] += unit.Histogram.Length[i];
            }
            for (int i = 0; i < 8; i++)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                combined.Aligned[i] += unit.Histogram.Aligned[i];
            }
            footerBits += unit.Histogram.FooterBits;
        }
        combined.FooterBits = footerBits;
        return combined;
    }

    private Estimate Cost(Histogram histogram, byte[] oldMain, byte[] oldLengths, CancellationToken ct)
    {
        if (costCursor == costResults.Length)
            throw new InvalidOperationException("The LZX cost workspace is too small.");
        Estimate result = costResults[costCursor++];
        result.SelectWindow(activeWindowIndex);
        byte[] main = result.Main, lengths = result.Length, aligned = costAlignedLengths;
        packageWorkspace.Build(histogram.Main, 16, main, ct);
        packageWorkspace.Build(histogram.Length, 16, lengths, ct);
        packageWorkspace.Build(histogram.Aligned, 7, aligned, ct);
        long verbatim = 0;
        foreach (int count in histogram.Aligned) verbatim += 3L * count;
        long alignedCost = 24;
        for (int i = 0; i < 8; i++) alignedCost += (long)histogram.Aligned[i] * aligned[i];
        bool useAligned = alignedCost < verbatim;
        long bits = 27 + histogram.FooterBits + (useAligned ? alignedCost - verbatim : 0);
        for (int i = 0; i < main.Length; i++) bits += (long)histogram.Main[i] * main[i];
        for (int i = 0; i < lengths.Length; i++) bits += (long)histogram.Length[i] * lengths[i];
        costWriter.Reset();
        byte[] nextMain = costNextMainByWindow[activeWindowIndex];
        oldMain.CopyTo(nextMain, 0);
        oldLengths.CopyTo(costNextLengths, 0);
        SendLengths(costWriter, nextMain.AsSpan(0, 256), main.AsSpan(0, 256), ct);
        SendLengths(costWriter, nextMain.AsSpan(256), main.AsSpan(256), ct);
        SendLengths(costWriter, costNextLengths, lengths, ct);
        result.Bits = bits + costWriter.BitCount;
        return result;
    }

    private Estimate MeasuredCost(Histogram histogram, byte[] oldMain, byte[] oldLengths, CancellationToken ct)
    {
        long started = Stopwatch.GetTimestamp();
        Estimate result = Cost(histogram, oldMain, oldLengths, ct);
        CostTicks += Stopwatch.GetTimestamp() - started;
        return result;
    }

    private void EmitRaw(EncodedUnit unit, Action<ReadOnlyMemory<byte>, int> writeBlock,
        CancellationToken ct) =>
        Emit(RawUnit(unit.Frames, unit.Length, unit.FirstFrame == 0,
            unit.EndR0, unit.EndR1, unit.EndR2, ct), unit.Frames, writeBlock, ct);

    private static void Emit(ReadOnlySpan<Payload> payloads, ReadOnlySpan<UnitFrame> frames,
        Action<ReadOnlyMemory<byte>, int> writeBlock, CancellationToken ct)
    {
        for (int i = 0; i < frames.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (payloads[i].Length > MaxFramePayload)
                throw new InvalidOperationException("An LZX frame exceeded its bound.");
            writeBlock(payloads[i].Bytes, frames[i].Bytes.Length);
        }
    }

    private ReadOnlySpan<Payload> RawUnit(UnitFrame[] frames, int length, bool firstFrame,
        uint r0, uint r1, uint r2, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        WordWriter writer = outputWriters[0];
        writer.Reset();
        if (firstFrame) WriteStreamHeader(writer);
        writer.Bits(3, 3);
        writer.Bits((uint)length, 24);
        writer.PadWord(force: true);
        writer.U32(r0); writer.U32(r1); writer.U32(r2);
        writer.Plain(frames[0].Bytes.Span);
        if (frames.Length == 1 && (length & 1) != 0) writer.Plain([0]);
        outputPayloads[0] = new(writer.ToMemory(), writer.Overflow);
        for (int i = 1; i < frames.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            writer = outputWriters[i];
            writer.Reset();
            writer.Plain(frames[i].Bytes.Span);
            if (i == frames.Length - 1 && (length & 1) != 0) writer.Plain([0]);
            outputPayloads[i] = new(writer.ToMemory(), writer.Overflow);
        }
        return outputPayloads.AsSpan(0, frames.Length);
    }

    private ReadOnlySpan<Payload> CompressedUnit(ReadOnlySpan<UnitFrame> frames, int length, bool firstFrame,
        byte[] oldMain, byte[] oldLengths, uint r0, uint r1, uint r2,
        Histogram histogram, CancellationToken ct,
        out byte[] nextMain, out byte[] nextLengths)
    {
        ct.ThrowIfCancellationRequested();
        byte[] main = compressedMainLengthsByWindow[activeWindowIndex];
        byte[] lengths = compressedLengthLengths, aligned = compressedAlignedLengths;
        packageWorkspace.Build(histogram.Main, 16, main, ct);
        packageWorkspace.Build(histogram.Length, 16, lengths, ct);
        packageWorkspace.Build(histogram.Aligned, 7, aligned, ct);
        int verbatimBits = 0;
        foreach (int count in histogram.Aligned) verbatimBits += 3 * count;
        int alignedBits = 24;
        for (int i = 0; i < histogram.Aligned.Length; i++) alignedBits += histogram.Aligned[i] * aligned[i];
        bool useAligned = alignedBits < verbatimBits;
        nextMain = ReferenceEquals(oldMain, mainByWindow[activeWindowIndex])
            ? compressedNextMainByWindow[activeWindowIndex] : mainByWindow[activeWindowIndex];
        nextLengths = ReferenceEquals(oldLengths, reusableLengths) ? compressedNextLengths : reusableLengths;
        oldMain.CopyTo(nextMain, 0);
        oldLengths.CopyTo(nextLengths, 0);
        Code[] codes = compressedMainCodesByWindow[activeWindowIndex];
        Code[] lengthCodes = compressedLengthCodes, alignedCodes = compressedAlignedCodes;
        Canonical(main, codes, ct);
        Canonical(lengths, lengthCodes, ct);
        Canonical(aligned, alignedCodes, ct);
        int work = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            WordWriter writer = outputWriters[i];
            writer.Reset();
            if (i == 0)
            {
                if (firstFrame) WriteStreamHeader(writer);
                writer.Bits(useAligned ? 2u : 1u, 3);
                writer.Bits((uint)length, 24);
                if (useAligned)
                    foreach (byte width in aligned) writer.Bits(width, 3);
                SendLengths(writer, nextMain.AsSpan(0, 256), main.AsSpan(0, 256), ct);
                SendLengths(writer, nextMain.AsSpan(256), main.AsSpan(256), ct);
                SendLengths(writer, nextLengths, lengths, ct);
            }
            if (r0 != frames[i].R0 || r1 != frames[i].R1 || r2 != frames[i].R2)
                throw new InvalidOperationException("An LZX frame disagrees with its repeat state.");
            foreach (Token token in frames[i].Tokens.Span)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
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
                    int footer = token.Offset + 2 - SlotBases[slot];
                    int footerBits = FooterBits(slot);
                    if (useAligned && footerBits >= 3)
                    {
                        writer.Bits((uint)(footer >> 3), footerBits - 3);
                        writer.Put(alignedCodes[footer & 7]);
                    }
                    else writer.Bits((uint)footer, footerBits);
                    r2 = r1; r1 = r0; r0 = (uint)token.Offset;
                }
            }
            writer.PadWord();
            outputPayloads[i] = new(writer.ToMemory(), writer.Overflow);
        }
        return outputPayloads.AsSpan(0, frames.Length);
    }

    private static void WriteStreamHeader(WordWriter writer)
    {
        writer.Bits(1, 1);
        writer.Bits(TranslationSize >> 16, 16);
        writer.Bits(TranslationSize & 65535, 16);
    }
}
