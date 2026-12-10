using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Writing;

internal readonly record struct CabLzxMatch(ushort Length, int Offset);

/// <summary>The bounded two-byte and binary-tree search over translated folder bytes.</summary>
internal sealed class CabLzxMatchFinder
{
    internal const int CacheEntries = CabLzxEncoder.CacheEntries;
    private readonly int unitBytes;
    private readonly byte[] data;
    private readonly int[] root = new int[1 << CabLzxEncoder.HashBits];
    private readonly int[] last2 = new int[1 << 16];
    private readonly int[] lower = new int[1 << 21], higher = new int[1 << 21];
    private readonly CabLzxMatch[] cache;
    private readonly byte[] counts;
    private readonly CabLzxMatch[] foundBuffer = new CabLzxMatch[257];
    private readonly CabLzxMatch[] normalizedBuffer = new CabLzxMatch[257];
    private int mask, maxOffset, depth;
    private long bufferStart, bufferEnd;
    private long unitStart;
    private int frameLength;
    private int frameStart;
    private int frameCacheStart;

    internal CabLzxMatchFinder(int windowExponent, int depth, int unitFrames = CabLzxEncoder.UnitFrames)
    {
        if (unitFrames is not (2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(unitFrames));
        unitBytes = unitFrames * CabFormat.FrameBytes;
        data = new byte[2 * (1 << 21) + unitBytes];
        cache = new CabLzxMatch[unitBytes * CacheEntries];
        counts = new byte[unitBytes];
        Reset(windowExponent, depth);
    }

    internal void Reset(int windowExponent, int depth)
    {
        if (windowExponent is < 15 or > 21 || depth is < 1 or > 8192)
            throw new ArgumentOutOfRangeException(nameof(windowExponent));
        int window = 1 << windowExponent;
        mask = window - 1;
        maxOffset = window - 4;
        this.depth = depth;
        bufferStart = bufferEnd = unitStart = 0;
        frameLength = 0;
        Array.Fill(root, -1);
        Array.Fill(last2, -1);
    }

    internal void FindFrame(ReadOnlySpan<byte> frame, CancellationToken ct = default)
    {
        BeginUnit();
        FindUnitFrame(frame, ct);
    }

    internal void BeginUnit()
    {
        // The entire unit must remain available while its frames are parsed.
        // Compacting while finding a later frame would discard earlier frame
        // bytes before repeat matches in those frames are priced.
        if (bufferEnd - bufferStart + unitBytes > data.Length)
        {
            int keep = (int)Math.Min(mask + 1L, bufferEnd - bufferStart);
            data.AsSpan((int)(bufferEnd - bufferStart) - keep, keep).CopyTo(data);
            bufferStart = bufferEnd - keep;
        }
        unitStart = bufferEnd;
    }

    internal void FindUnitFrame(ReadOnlySpan<byte> frame, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (frame.Length is < 1 or > CabFormat.FrameBytes || bufferEnd > CabFormat.MaxFolderBytes - frame.Length)
            throw new ArgumentOutOfRangeException(nameof(frame));
        long cacheStart = bufferEnd - unitStart;
        if (cacheStart < 0 || cacheStart > unitBytes - frame.Length)
            throw new ArgumentOutOfRangeException(nameof(frame));
        if (bufferEnd - bufferStart + frame.Length > data.Length)
            throw new InvalidOperationException("An LZX unit escaped its bounded buffer.");
        int destination = (int)(bufferEnd - bufferStart);
        frame.CopyTo(data.AsSpan(destination));
        long start = bufferEnd;
        bufferEnd += frame.Length;
        frameLength = frame.Length;
        frameStart = (int)start;
        frameCacheStart = (int)cacheStart;
        int work = 0;
        for (int i = 0; i < frame.Length; i++)
        {
            if ((++work & (CabLzxEncoder.CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
            FindAt((int)start + i, (int)bufferEnd, frameCacheStart + i, ct, ref work);
        }
    }

    internal void SelectFrame(int unitOffset, int length)
    {
        if (unitOffset < 0 || length is < 1 or > CabFormat.FrameBytes ||
            unitOffset > unitBytes - length || unitStart + unitOffset + length > bufferEnd)
            throw new ArgumentOutOfRangeException(nameof(unitOffset));
        frameStart = checked((int)(unitStart + unitOffset));
        frameLength = length;
        frameCacheStart = unitOffset;
    }

    internal ReadOnlySpan<CabLzxMatch> MatchesAt(int frameIndex)
    {
        if ((uint)frameIndex >= (uint)frameLength) throw new ArgumentOutOfRangeException(nameof(frameIndex));
        int index = frameCacheStart + frameIndex;
        return cache.AsSpan(index * CacheEntries, counts[index]);
    }

    internal int MaxOffset => maxOffset;
    internal Action<int, int, int>? SearchVisitObserver { get; set; }
    internal int PositionAt(int frameIndex) => frameStart + frameIndex;

    internal int RepeatLengthAt(int frameIndex, int offset, int limit, CancellationToken ct)
    {
        int position = frameStart + frameIndex;
        if (offset < 1 || offset > maxOffset || offset > position || position - offset < bufferStart) return 0;
        return CommonLength(position, position - offset, limit, ct);
    }

    private byte At(int position) => data[(int)(position - bufferStart)];

    private int CommonLength(int first, int second, int limit, CancellationToken ct = default)
    {
        int a = (int)(first - bufferStart), b = (int)(second - bufferStart);
        if (a < 0 || b < 0 || limit < 0 || a > data.Length - limit || b > data.Length - limit)
            throw new InvalidOperationException("An LZX match escaped its bounded buffer.");
        ref byte start = ref MemoryMarshal.GetArrayDataReference(data);
        int length = 0;
        while (length + 8 <= limit)
        {
            ulong difference = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, a + length)) ^
                Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, b + length));
            if (!BitConverter.IsLittleEndian) difference = BinaryPrimitives.ReverseEndianness(difference);
            if (difference != 0) return length + (BitOperations.TrailingZeroCount(difference) >> 3);
            length += 8;
            if ((length & 127) == 0) ct.ThrowIfCancellationRequested();
        }
        while (length < limit && Unsafe.Add(ref start, a + length) == Unsafe.Add(ref start, b + length))
            length++;
        return length;
    }

    private int CommonLengthInBuffer(int firstIndex, int secondIndex, int limit)
    {
        // FindAt has already bounded both positions to the buffered window and
        // the comparison to the copied frame. Avoid repeating those checks on
        // every binary-tree visit; the outer loop owns cancellation checks.
        ref byte start = ref MemoryMarshal.GetArrayDataReference(data);
        int length = 0;
        while (length + 8 <= limit)
        {
            ulong difference = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, firstIndex + length)) ^
                Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, secondIndex + length));
            if (!BitConverter.IsLittleEndian) difference = BinaryPrimitives.ReverseEndianness(difference);
            if (difference != 0) return length + (BitOperations.TrailingZeroCount(difference) >> 3);
            length += 8;
        }
        while (length < limit && Unsafe.Add(ref start, firstIndex + length) == Unsafe.Add(ref start, secondIndex + length))
            length++;
        return length;
    }

    private void SetLink(int index, bool high, int value)
    {
        if (high) higher[index] = value;
        else lower[index] = value;
    }

    private void FindAt(int p, int frameEnd, int cacheIndex, CancellationToken ct, ref int work)
    {
        Span<CabLzxMatch> found = foundBuffer;
        int used = 0, visits = 0, farthestOffset = 0;
        int dataIndex = (int)(p - bufferStart);
        byte first = data[dataIndex];
        if (frameEnd - p >= 2)
        {
            int key = first | data[dataIndex + 1] << 8;
            int previous = last2[key];
            if (previous >= 0 && p - previous <= maxOffset)
                found[used++] = new(2, p - previous);
            last2[key] = p;
        }
        if (frameEnd - p >= 3)
        {
            int hash = ((first << 10) ^ (data[dataIndex + 1] << 5) ^ data[dataIndex + 2]) &
                (root.Length - 1);
            int current = root[hash];
            root[hash] = p;
            int lowIndex = p & mask, highIndex = lowIndex;
            bool lowHigher = false, highHigher = true;
            int best = 2, steps = depth, limit = Math.Min(257, frameEnd - p);
            while (true)
            {
                if ((++work & (CabLzxEncoder.CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                if (current < 0 || p - current > maxOffset || steps-- == 0)
                {
                    SetLink(lowIndex, lowHigher, -1);
                    SetLink(highIndex, highHigher, -1);
                    break;
                }
                int length = CommonLengthInBuffer((int)(current - bufferStart), dataIndex, limit);
                int offset = p - current;
                visits++;
                farthestOffset = Math.Max(farthestOffset, offset);
                if (length > best)
                {
                    found[used++] = new((ushort)length, offset);
                    best = length;
                }
                else if (length == best && used > 0 && offset < found[used - 1].Offset)
                    found[used - 1] = new((ushort)length, offset);
                if (length == limit)
                {
                    SetLink(lowIndex, lowHigher, lower[current & mask]);
                    SetLink(highIndex, highHigher, higher[current & mask]);
                    break;
                }
                if (At(current + length) < data[dataIndex + length])
                {
                    SetLink(lowIndex, lowHigher, current);
                    lowIndex = current & mask;
                    lowHigher = true;
                    current = higher[lowIndex];
                }
                else
                {
                    SetLink(highIndex, highHigher, current);
                    highIndex = current & mask;
                    highHigher = false;
                    current = lower[highIndex];
                }
            }
        }
        SearchVisitObserver?.Invoke(p, visits, farthestOffset);
        if (used == 0)
            counts[cacheIndex] = 0;
        else if (used == 1)
        {
            cache[cacheIndex * CacheEntries] = found[0];
            counts[cacheIndex] = 1;
        }
        else
            counts[cacheIndex] = (byte)NormalizeReports(found[..used], normalizedBuffer,
                cache.AsSpan(cacheIndex * CacheEntries, CacheEntries));
    }

    internal static int NormalizeReports(ReadOnlySpan<CabLzxMatch> found, Span<CabLzxMatch> normalized,
        Span<CabLzxMatch> selected)
    {
        if (normalized.Length < found.Length || selected.IsEmpty)
            throw new ArgumentException("The match cache has no room for its reports.");
        int write = 0, smallest = int.MaxValue, next = -1;
        for (int i = found.Length - 1; i >= 0; i--)
        {
            smallest = Math.Min(smallest, found[i].Offset);
            if (smallest == next) continue;
            normalized[write++] = new(found[i].Length, smallest);
            next = smallest;
        }
        // The reverse walk above wrote descending lengths; keep the shorter and longer halves.
        if (write > selected.Length)
        {
            int shortCount = selected.Length / 2;
            int longCount = selected.Length - shortCount;
            for (int i = 0; i < shortCount; i++)
                selected[i] = normalized[write - 1 - i];
            for (int i = 0; i < longCount; i++)
                selected[shortCount + i] = normalized[longCount - 1 - i];
            return selected.Length;
        }
        for (int i = 0; i < write; i++)
            selected[i] = normalized[write - 1 - i];
        return write;
    }
}
