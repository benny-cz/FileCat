using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;

namespace FileCat.Core.Tests;

public sealed class CabLzxMatchFinderTests
{
    [Fact]
    public void Every_reported_match_is_real_and_at_most_the_window_minus_4_away()
    {
        byte[] input = FourSymbolSequence(4 * CabFormat.FrameBytes);
        for (int window = 15; window <= 21; window++)
        {
            var finder = new CabLzxMatchFinder(window, 48);
            finder.BeginUnit();
            for (int start = 0; start < input.Length; start += CabFormat.FrameBytes)
            {
                finder.FindUnitFrame(input.AsSpan(start, CabFormat.FrameBytes),
                    TestContext.Current.CancellationToken);
                for (int i = 0; i < CabFormat.FrameBytes; i++)
                    foreach (CabLzxMatch match in finder.MatchesAt(i))
                    {
                        int position = start + i;
                        Assert.InRange(match.Length, 2, Math.Min(257, CabFormat.FrameBytes - i));
                        Assert.InRange(match.Offset, 1, Math.Min((1 << window) - 4, position));
                        Assert.True(input.AsSpan(position, match.Length).SequenceEqual(
                            input.AsSpan(position - match.Offset, match.Length)),
                            $"Window {window}, position {position}, offset {match.Offset}, length {match.Length}");
                        if (position == 33_874 && match.Offset == 1_234)
                            Assert.True(match.Length <= 3);
                    }
            }
        }
    }

    [Fact]
    public void Lengths_increase_and_each_offset_is_the_smallest_for_its_length_or_longer()
    {
        byte[] input = FourSymbolSequence(CabFormat.FrameBytes);
        var finder = new CabLzxMatchFinder(15, 1_024);
        finder.FindFrame(input, TestContext.Current.CancellationToken);
        int populated = 0;
        for (int i = 0; i < input.Length; i++)
        {
            ReadOnlySpan<CabLzxMatch> matches = finder.MatchesAt(i);
            if (matches.Length > 1) populated++;
            for (int j = 1; j < matches.Length; j++)
            {
                Assert.True(matches[j - 1].Length < matches[j].Length);
                Assert.True(matches[j - 1].Offset < matches[j].Offset);
            }
        }
        Assert.True(populated > 0);

        CabLzxMatch[] reports = [new(2, 10), new(3, 8), new(4, 20), new(5, 7), new(6, 30)];
        var scratch = new CabLzxMatch[reports.Length];
        var selected = new CabLzxMatch[CabLzxMatchFinder.CacheEntries];
        int count = CabLzxMatchFinder.NormalizeReports(reports, scratch, selected);
        Assert.Equal(new CabLzxMatch[] { new(5, 7), new(6, 30) }, selected[..count]);
    }

    [Fact]
    public void No_match_crosses_a_frame_end_or_exceeds_257_bytes()
    {
        byte[] first = new byte[CabFormat.FrameBytes];
        Array.Fill(first, (byte)'a');
        first[^2] = (byte)'Q';
        first[^1] = (byte)'R';
        var finder = new CabLzxMatchFinder(15, 48);
        finder.FindFrame(first, TestContext.Current.CancellationToken);
        Assert.Empty(finder.MatchesAt(first.Length - 1).ToArray());
        Assert.All(finder.MatchesAt(1).ToArray(), match => Assert.True(match.Length <= 257));
        Assert.Contains(finder.MatchesAt(1).ToArray(), match => match.Length == 257);

        finder.FindFrame(new byte[] { (byte)'Q', (byte)'R', (byte)'Z' },
            TestContext.Current.CancellationToken);
        Assert.Contains(finder.MatchesAt(0).ToArray(), match => match.Length == 2 && match.Offset == 2);
    }

    [Fact]
    public void The_two_byte_table_gives_the_most_recent_position_of_a_pair()
    {
        byte[] input = [(byte)'A', (byte)'B', (byte)'C', (byte)'D',
            (byte)'A', (byte)'B', (byte)'E', (byte)'F', (byte)'A', (byte)'B'];
        var finder = new CabLzxMatchFinder(15, 48);
        finder.FindFrame(input, TestContext.Current.CancellationToken);
        Assert.Contains(finder.MatchesAt(4).ToArray(), match => match.Length == 2 && match.Offset == 4);
        Assert.Contains(finder.MatchesAt(8).ToArray(), match => match.Length == 2 && match.Offset == 4);
    }

    [Fact]
    public void The_cache_keeps_its_shortest_and_longest_halves()
    {
        CabLzxMatch[] reports = Enumerable.Range(2, 49)
            .Select(length => new CabLzxMatch((ushort)length, length - 1)).ToArray();
        var scratch = new CabLzxMatch[reports.Length];
        foreach (int capacity in new[] { 16, 32 })
        {
            var selected = new CabLzxMatch[capacity];
            Assert.Equal(capacity, CabLzxMatchFinder.NormalizeReports(reports, scratch, selected));
            int shortCount = capacity / 2;
            int longCount = capacity - shortCount;
            int[] expectedLengths = Enumerable.Range(2, shortCount)
                .Concat(Enumerable.Range(51 - longCount, longCount)).ToArray();
            Assert.Equal(expectedLengths, selected.Select(match => (int)match.Length));
            Assert.Equal(expectedLengths.Select(length => length - 1),
                selected.Select(match => match.Offset));
        }
    }

    [Fact]
    public void A_search_visits_at_most_its_depth_and_stops_beyond_the_largest_offset()
    {
        foreach (var (candidate, expectedVisits) in new[] { (32_764, 1), (32_765, 0) })
        {
            byte[] input = new byte[CabFormat.FrameBytes];
            input[0] = input[candidate] = 1;
            input[1] = input[candidate + 1] = 2;
            input[2] = input[candidate + 2] = 3;
            var visits = new int[input.Length];
            var farthestOffsets = new int[input.Length];
            var finder = new CabLzxMatchFinder(15, 1)
            {
                SearchVisitObserver = (position, count, farthest) =>
                {
                    visits[position] = count;
                    farthestOffsets[position] = farthest;
                }
            };
            finder.FindFrame(input, TestContext.Current.CancellationToken);
            Assert.All(visits, count => Assert.InRange(count, 0, 1));
            Assert.All(farthestOffsets, offset => Assert.InRange(offset, 0, (1 << 15) - 4));
            Assert.Equal(expectedVisits, visits[candidate]);
            if (expectedVisits == 1)
                Assert.Contains(finder.MatchesAt(candidate).ToArray(),
                    match => match.Offset == candidate && match.Length >= 3);
            else
                Assert.Empty(finder.MatchesAt(candidate).ToArray());
        }
    }

    private static byte[] FourSymbolSequence(int length)
    {
        byte[] bytes = new byte[length];
        uint state = 1;
        for (int i = 0; i < bytes.Length; i++)
        {
            state = unchecked(1_664_525 * state + 1_013_904_223);
            bytes[i] = (byte)(state >> 30);
        }
        return bytes;
    }
}
