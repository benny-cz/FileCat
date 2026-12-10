using System.Runtime.CompilerServices;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Writing;

internal sealed partial class CabLzxEncoder
{
    private enum ParseStepKind : byte { Literal, Match, MatchLiteralMatch, LiteralMatch }

    private struct ParseStep
    {
        internal int Cost, Previous, Offset;
        internal ushort Length1, Length2;
        internal uint R0, R1, R2;
        internal byte Choice;
        internal ParseStepKind Kind;
    }

    private readonly ParseStep[] parseSteps = new ParseStep[CabFormat.FrameBytes + 1];
    private readonly Token[][] unitPassTokens;
    private readonly int[] unitPassCounts;
    private int[]? mainPrices, lengthPrices;
    private int[]? matchPrices;
    private readonly int[][] mainPricesByWindow = new int[7][];
    private readonly int[][] matchPricesByWindow = new int[7][];
    private readonly int[] reusableLengthPrices = new int[249];
    private readonly int[][] priceMainCountsByWindow = new int[7][];
    private readonly int[] priceLengthCounts = new int[249];
    private int[]? priceMainCounts;
    private readonly byte[][] priceMainLengthsByWindow = new byte[7][];
    private readonly byte[] priceLengthLengths = new byte[249];
    private byte[]? priceMainLengths;
    private CabLzxLevel parseLevel;
    private CancellationToken parseCancellation;
    private int parseWork;

    private void CheckParseWork()
    {
        if ((++parseWork & (CancelEveryCalls - 1)) == 0)
            parseCancellation.ThrowIfCancellationRequested();
    }

    private void AllocateParsePrices()
    {
        for (int i = 0; i < mainByWindow.Length; i++)
        {
            int elements = mainByWindow[i].Length;
            mainPricesByWindow[i] = new int[elements];
            matchPricesByWindow[i] = new int[((elements - 256) / 8) * 258];
            priceMainCountsByWindow[i] = new int[elements];
            priceMainLengthsByWindow[i] = new byte[elements];
        }
    }

    private void ResetParsePrices(int windowExponent, CabLzxLevel level)
    {
        parseLevel = level;
        mainPrices = mainPricesByWindow[windowExponent - 15];
        lengthPrices = reusableLengthPrices;
        matchPrices = matchPricesByWindow[windowExponent - 15];
        priceMainCounts = priceMainCountsByWindow[windowExponent - 15];
        priceMainLengths = priceMainLengthsByWindow[windowExponent - 15];
        int mainElements = mainPrices.Length;
        Array.Fill(mainPrices, DefaultLiteralBits, 0, 256);
        Array.Fill(mainPrices, DefaultMatchBits, 256, mainElements - 256);
        Array.Fill(lengthPrices, DefaultLengthBits);
    }

    private int ParseOptimal(ReadOnlySpan<byte> frame, CabLzxMatchFinder matches, CancellationToken ct)
    {
        int count = 0;
        uint start0 = r0, start1 = r1, start2 = r2;
        int passes = Passes(parseLevel);
        for (int pass = 0; pass < passes; pass++)
        {
            BuildMatchPrices(ct);
            (count, r0, r1, r2) = ParseOptimalPass(frame, matches, start0, start1, start2,
                Extended(parseLevel), ct);
            PriceTokens(tokens.AsSpan(0, count), ct);
        }
        return count;
    }

    private void ParseOptimalUnit(ReadOnlyMemory<byte>[] bytes, int[] offsets, UnitFrame[] frames,
        CabLzxMatchFinder matches, CancellationToken ct)
    {
        uint start0 = r0, start1 = r1, start2 = r2;
        int frameCount = frames.Length;
        int passes = Passes(parseLevel);
        for (int pass = 0; pass < passes; pass++)
        {
            uint current0 = start0, current1 = start1, current2 = start2;
            // PriceUnit updates the tables only after every frame in this pass.
            BuildMatchPrices(ct);
            for (int i = 0; i < frameCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                matches.SelectFrame(offsets[i], bytes[i].Length);
                uint frame0 = current0, frame1 = current1, frame2 = current2;
                (int count, current0, current1, current2) = ParseOptimalPass(bytes[i].Span, matches,
                    frame0, frame1, frame2, Extended(parseLevel), ct);
                tokens.AsSpan(0, count).CopyTo(unitPassTokens[i]);
                unitPassCounts[i] = count;
                if (pass == passes - 1)
                    frames[i].Set(bytes[i], StoreTokens(count), frame0, frame1, frame2);
            }
            PriceUnit(frameCount, ct);
            r0 = current0; r1 = current1; r2 = current2;
        }
    }

    private (int Count, uint R0, uint R1, uint R2) ParseOptimalPass(ReadOnlySpan<byte> frame,
        CabLzxMatchFinder matches, uint start0, uint start1, uint start2, bool extended, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        parseCancellation = ct;
        parseWork = 0;
        int n = frame.Length;
        ParseStep[] steps = parseSteps;
        ref ParseStep firstStep = ref steps[0];
        int[] prices = matchPrices!;
        int[] literalPrices = mainPrices!;
        int maxOffset = matches.MaxOffset;
        for (int i = 0; i <= n; i++)
        {
            CheckParseWork();
            steps[i].Cost = int.MaxValue;
        }
        steps[0].Cost = 0;
        steps[0].R0 = start0;
        steps[0].R1 = start1;
        steps[0].R2 = start2;
        int next = 0;
        Span<uint> repeats = stackalloc uint[3];
        Span<int> lengths = stackalloc int[3];
        for (int i = 0; i < n; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (i < next || steps[i].Cost == int.MaxValue) continue;
            ExpandedPositions++;
            ParseStep origin = steps[i];
            int limit = n - i;
            if (limit > 257) limit = 257;
            int position = matches.PositionAt(i);
            repeats[0] = origin.R0; repeats[1] = origin.R1; repeats[2] = origin.R2;
            lengths.Clear();
            for (int k = 0; k < 3; k++)
            {
                if (repeats[k] > position || repeats[k] > maxOffset ||
                    (k == 1 && repeats[1] == repeats[0]) ||
                    (k == 2 && (repeats[2] == repeats[0] || repeats[2] == repeats[1]))) continue;
                int length = matches.RepeatLengthAt(i, (int)repeats[k], limit, ct);
                if (length >= 2) lengths[k] = length;
            }
            ReadOnlySpan<CabLzxMatch> candidates = matches.MatchesAt(i);

            // A full 257-byte match rules out expanding its 256 covered positions.
            if (limit == 257)
            {
                int cheapest = int.MaxValue, bestOffset = 0;
                byte bestChoice = 0;
                for (byte k = 0; k < 3; k++)
                    if (lengths[k] == 257 && MatchPriceSlot(257, k) is var price && price < cheapest)
                    { cheapest = price; bestChoice = k; bestOffset = (int)repeats[k]; }
                if (!candidates.IsEmpty && candidates[^1].Length == 257 &&
                    candidates[^1].Offset != origin.R0 && candidates[^1].Offset != origin.R1 &&
                    candidates[^1].Offset != origin.R2 &&
                    MatchPriceSlot(257, Slot(candidates[^1].Offset)) is var explicitPrice && explicitPrice < cheapest)
                { cheapest = explicitPrice; bestChoice = 3; bestOffset = candidates[^1].Offset; }
                if (cheapest < int.MaxValue)
                {
                    var end = AfterChoice(origin, bestChoice, bestOffset);
                    Relax(i, i + 257, origin.Cost + cheapest, end, ParseStepKind.Match, bestOffset,
                        257, 0, bestChoice);
                    next = i + 257;
                    FullLengthSteps++;
                    continue;
                }
            }

            RelaxAttempts++;
            CheckParseWork();
            int literalCost = origin.Cost + literalPrices[frame[i]];
            ref ParseStep literalTarget = ref steps[i + 1];
            if (literalCost < literalTarget.Cost)
                literalTarget = new ParseStep { Cost = literalCost, Previous = i,
                    R0 = origin.R0, R1 = origin.R1, R2 = origin.R2, Kind = ParseStepKind.Literal };
            for (byte k = 0; k < 3; k++)
            {
                int max = lengths[k];
                if (max < 2) continue;
                int offset = (int)repeats[k];
                var end = AfterChoice(origin, k, offset);
                int priceBase = k * 258;
                ref int firstPrice = ref prices[priceBase];
                // Charge a bounded range at once unless it crosses the next
                // cancellation check; then preserve the exact 4,096-work cadence.
                int workItems = max - 1;
                bool checkWork = (parseWork & (CancelEveryCalls - 1)) + workItems >= CancelEveryCalls;
                if (!checkWork) parseWork += workItems;
                RelaxAttempts += workItems;
                for (int length = 2; length <= max; length++)
                {
                    if (checkWork) CheckParseWork();
                    int cost = origin.Cost + Unsafe.Add(ref firstPrice, length);
                    // max is bounded by the remaining frame bytes, so this
                    // index is within the initialized 0..n parse range.
                    ref ParseStep target = ref Unsafe.Add(ref firstStep, i + length);
                    if (cost < target.Cost)
                        target = new ParseStep { Cost = cost, Previous = i, Offset = offset,
                            Length1 = (ushort)length, R0 = end.R0, R1 = end.R1, R2 = end.R2,
                            Choice = k, Kind = ParseStepKind.Match };
                }
                if (extended) RelaxMatchLiteralMatch(frame, matches, i, max, offset, k, end,
                    origin.Cost + MatchPriceSlot(max, k), ct);
            }
            int previousLength = 1;
            CandidateVisits += candidates.Length;
            foreach (var candidate in candidates)
            {
                CheckParseWork();
                int offset = candidate.Offset;
                if (offset != origin.R0 && offset != origin.R1 && offset != origin.R2)
                {
                    int slot = Slot(offset);
                    var end = AfterChoice(origin, 3, offset);
                    int priceBase = slot * 258;
                    ref int firstPrice = ref prices[priceBase];
                    int workItems = candidate.Length - previousLength;
                    bool checkWork = (parseWork & (CancelEveryCalls - 1)) + workItems >= CancelEveryCalls;
                    if (!checkWork) parseWork += workItems;
                    RelaxAttempts += workItems;
                    for (int length = previousLength + 1; length <= candidate.Length; length++)
                    {
                        if (checkWork) CheckParseWork();
                        int cost = origin.Cost + Unsafe.Add(ref firstPrice, length);
                        ref ParseStep target = ref Unsafe.Add(ref firstStep, i + length);
                        if (cost < target.Cost)
                            target = new ParseStep { Cost = cost, Previous = i, Offset = offset,
                                Length1 = (ushort)length, R0 = end.R0, R1 = end.R1, R2 = end.R2,
                                Choice = 3, Kind = ParseStepKind.Match };
                    }
                    if (extended) RelaxMatchLiteralMatch(frame, matches, i, candidate.Length, offset, 3,
                        end, origin.Cost + MatchPriceSlot(candidate.Length, slot), ct);
                }
                previousLength = candidate.Length;
            }
            if (extended && i + 3 <= n && origin.R0 <= position + 1 && origin.R0 <= maxOffset)
            {
                int offset = (int)origin.R0;
                int max = matches.RepeatLengthAt(i + 1, offset, Math.Min(257, n - i - 1), ct);
                for (int length = 2; length <= max; length++)
                    Relax(i, i + 1 + length, origin.Cost + mainPrices![frame[i]] + MatchPriceSlot(length, 0),
                        origin, ParseStepKind.LiteralMatch, offset, length, 0, 0);
            }
        }
        if (steps[n].Cost == int.MaxValue) throw new InvalidOperationException("No LZX parse reached the frame end.");
        int tokenCount = 0, cursor = n;
        while (cursor > 0)
        {
            CheckParseWork();
            ParseStep step = steps[cursor];
            int from = step.Previous;
            switch (step.Kind)
            {
                case ParseStepKind.Literal:
                    tokens[tokenCount++] = new(frame[from], 0, 0, 0);
                    break;
                case ParseStepKind.Match:
                    tokens[tokenCount++] = new(0, step.Length1, step.Offset, step.Choice);
                    break;
                case ParseStepKind.MatchLiteralMatch:
                    tokens[tokenCount++] = new(0, step.Length2, step.Offset, 0);
                    tokens[tokenCount++] = new(frame[from + step.Length1], 0, 0, 0);
                    tokens[tokenCount++] = new(0, step.Length1, step.Offset, step.Choice);
                    break;
                case ParseStepKind.LiteralMatch:
                    tokens[tokenCount++] = new(0, step.Length1, step.Offset, 0);
                    tokens[tokenCount++] = new(frame[from], 0, 0, 0);
                    break;
                default: throw new InvalidOperationException("An LZX parse step is missing.");
            }
            cursor = from;
        }
        for (int left = 0, right = tokenCount - 1; left < right; left++, right--)
        {
            CheckParseWork();
            (tokens[left], tokens[right]) = (tokens[right], tokens[left]);
        }
        return (tokenCount, steps[n].R0, steps[n].R1, steps[n].R2);
    }

    private void RelaxMatchLiteralMatch(ReadOnlySpan<byte> frame, CabLzxMatchFinder matches,
        int from, int firstLength, int offset, byte choice, ParseStep afterFirst, int cost, CancellationToken ct)
    {
        int at = from + firstLength, n = frame.Length;
        if (at + 3 > n) return;
        int max = matches.RepeatLengthAt(at + 1, offset, Math.Min(257, n - at - 1), ct);
        for (int secondLength = 2; secondLength <= max; secondLength++)
            Relax(from, at + 1 + secondLength, cost + mainPrices![frame[at]] + MatchPriceSlot(secondLength, 0),
                afterFirst, ParseStepKind.MatchLiteralMatch, offset, firstLength, secondLength, choice);
    }

    private static ParseStep AfterChoice(ParseStep state, byte choice, int offset)
    {
        switch (choice)
        {
            case 1: (state.R0, state.R1) = (state.R1, state.R0); break;
            case 2: (state.R0, state.R2) = (state.R2, state.R0); break;
            case 3: state.R2 = state.R1; state.R1 = state.R0; state.R0 = (uint)offset; break;
        }
        return state;
    }

    private void Relax(int from, int to, int cost, ParseStep state, ParseStepKind kind,
        int offset, int firstLength, int secondLength, byte choice)
    {
        RelaxAttempts++;
        CheckParseWork();
        if (cost >= parseSteps[to].Cost) return;
        parseSteps[to] = new ParseStep
        {
            Cost = cost, Previous = from, Offset = offset,
            Length1 = (ushort)firstLength, Length2 = (ushort)secondLength,
            R0 = state.R0, R1 = state.R1, R2 = state.R2, Choice = choice, Kind = kind,
        };
    }

    private int MatchPriceSlot(int length, int slot)
    {
        return matchPrices![slot * 258 + length];
    }

    private void BuildMatchPrices(CancellationToken ct)
    {
        int work = 0;
        for (int slot = 0; slot < matchPrices!.Length / 258; slot++)
        {
            int baseIndex = slot * 258, footer = FooterBits(slot);
            for (int length = 2; length <= 8; length++)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                matchPrices[baseIndex + length] = mainPrices![256 + 8 * slot + length - 2] + footer;
            }
            int main = mainPrices![256 + 8 * slot + 7] + footer;
            for (int length = 9; length <= 257; length++)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                matchPrices[baseIndex + length] = main + lengthPrices![length - 9];
            }
        }
    }

    private void PriceTokens(ReadOnlySpan<Token> parsed, CancellationToken ct)
    {
        int[] mainCounts = priceMainCounts!, lengthCounts = priceLengthCounts;
        Array.Clear(mainCounts);
        Array.Clear(lengthCounts);
        int work = 0;
        foreach (Token token in parsed)
        {
            if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
            if (token.Length == 0) mainCounts[token.Literal]++;
            else
            {
                int slot = token.Choice < 3 ? token.Choice : Slot(token.Offset);
                mainCounts[256 + 8 * slot + Math.Min(token.Length - 2, 7)]++;
                if (token.Length >= 9) lengthCounts[token.Length - 9]++;
            }
        }
        byte[] main = priceMainLengths!, length = priceLengthLengths;
        packageWorkspace.Build(mainCounts, 16, main, ct);
        packageWorkspace.Build(lengthCounts, 16, length, ct);
        int missingMain = Math.Min(16, Highest(main) + 1);
        int missingLength = HasCounts(lengthCounts) ? Math.Min(16, Highest(length) + 1) : 7;
        for (int i = 0; i < main.Length; i++) mainPrices![i] = mainCounts[i] == 0 ? missingMain : main[i];
        for (int i = 0; i < length.Length; i++) lengthPrices![i] = lengthCounts[i] == 0 ? missingLength : length[i];
    }

    private void PriceUnit(int frameCount, CancellationToken ct)
    {
        int[] mainCounts = priceMainCounts!, lengthCounts = priceLengthCounts;
        Array.Clear(mainCounts);
        Array.Clear(lengthCounts);
        int work = 0;
        for (int frame = 0; frame < frameCount; frame++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (Token token in unitPassTokens[frame].AsSpan(0, unitPassCounts[frame]))
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                if (token.Length == 0) mainCounts[token.Literal]++;
                else
                {
                    int slot = token.Choice < 3 ? token.Choice : Slot(token.Offset);
                    mainCounts[256 + 8 * slot + Math.Min(token.Length - 2, 7)]++;
                    if (token.Length >= 9) lengthCounts[token.Length - 9]++;
                }
            }
        }
        byte[] main = priceMainLengths!, length = priceLengthLengths;
        packageWorkspace.Build(mainCounts, 16, main, ct);
        packageWorkspace.Build(lengthCounts, 16, length, ct);
        int missingMain = Math.Min(16, Highest(main) + 1);
        int missingLength = HasCounts(lengthCounts) ? Math.Min(16, Highest(length) + 1) : 7;
        for (int i = 0; i < main.Length; i++) mainPrices![i] = mainCounts[i] == 0 ? missingMain : main[i];
        for (int i = 0; i < length.Length; i++) lengthPrices![i] = lengthCounts[i] == 0 ? missingLength : length[i];
    }

    private static int Highest(ReadOnlySpan<byte> lengths)
    {
        int highest = 0;
        foreach (byte length in lengths) highest = Math.Max(highest, length);
        return highest;
    }

    private static bool HasCounts(ReadOnlySpan<int> counts)
    {
        foreach (int count in counts) if (count != 0) return true;
        return false;
    }
}
