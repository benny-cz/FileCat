using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using TreeOp = FileCat.Archives.Writing.CabLzxEncoder.TreeOp;

namespace FileCat.Core.Tests;

public sealed class CabLzxCodeTests
{
    // The trees of CODECS.md §3.1 with their length limits: the main tree at the smallest and the largest window,
    // the length tree, the aligned offset tree and the pretree.
    /// <summary>The trees other than the main tree: length, aligned offset and pretree, with their limits.</summary>
    private static readonly (int Elements, int Limit)[] OtherTreeSizes = [(249, 16), (8, 7), (20, 15)];

    /// <summary>Every tree size: the main tree at each window from 15 to 21, then the other trees.</summary>
    private static readonly (int Elements, int Limit)[] TreeSizes =
        [.. Enumerable.Range(15, 7).Select(window => (LzxEncodedStream.MainElements(window), 16)), .. OtherTreeSizes];

    [Fact]
    public void Lengths_reproduces_the_six_worked_examples()
    {
        var rows = new (int[] Counts, int Limit, byte[] Lengths, string[] Codes)[]
        {
            ([45, 13, 12, 16, 9, 5], 16, [1, 3, 3, 3, 4, 4],
                ["0", "100", "101", "110", "1110", "1111"]),
            ([1, 1, 2, 3, 5, 8, 13, 21], 4, [4, 4, 4, 4, 3, 3, 2, 2],
                ["1100", "1101", "1110", "1111", "100", "101", "00", "01"]),
            ([1, 1, 2, 3, 5, 8, 13, 21], 16, [7, 7, 6, 5, 4, 3, 2, 1],
                ["1111110", "1111111", "111110", "11110", "1110", "110", "10", "0"]),
            ([3, 3, 3, 3, 3], 16, [3, 3, 2, 2, 2],
                ["110", "111", "00", "01", "10"]),
            ([7, 0, 0, 0], 16, [1, 1, 0, 0], ["0", "1", "", ""]),
            ([0, 0, 0, 0], 16, [1, 1, 0, 0], ["0", "1", "", ""]),
        };
        var encoder = new CabLzxEncoder();
        foreach (var row in rows)
        {
            // The encoder's own workspace builds every code it writes; Lengths is the reference it must match.
            Assert.Equal(row.Lengths, encoder.WorkspaceLengthsForTest(row.Counts, row.Limit));
            Assert.Equal(row.Lengths, CabLzxEncoder.Lengths(row.Counts, row.Limit));
            Assert.Equal(row.Codes, CodeStrings(row.Lengths));
        }
    }

    [Fact]
    public void No_used_element_and_one_used_element_give_two_codes_of_length_1()
    {
        var encoder = new CabLzxEncoder();
        foreach (var (elements, limit) in TreeSizes)
        {
            byte[] expected = new byte[elements];
            expected[0] = expected[1] = 1;
            Assert.Equal(expected, encoder.WorkspaceLengthsForTest(new int[elements], limit));
            Assert.Equal(expected, CabLzxEncoder.Lengths(new int[elements], limit));
            foreach (int used in new[] { 0, 1, 2, elements / 2, elements - 1 })
            {
                int[] counts = new int[elements];
                counts[used] = 7;
                expected = new byte[elements];
                expected[used] = 1;
                expected[used == 0 ? 1 : 0] = 1;
                Assert.Equal(expected, encoder.WorkspaceLengthsForTest(counts, limit));
                Assert.Equal(expected, CabLzxEncoder.Lengths(counts, limit));
                // The lower element number gets the code 0, the other the code 1.
                var codes = CodeStrings(expected);
                Assert.Equal("0", codes[Math.Min(used, used == 0 ? 1 : 0)]);
                Assert.Equal("1", codes[Math.Max(used, used == 0 ? 1 : 0)]);
            }
        }
    }

    [Fact]
    public void Lengths_are_complete_and_within_16_7_and_15_bits()
    {
        var encoder = new CabLzxEncoder();
        var random = new Random(0x5a17);
        foreach (var (elements, limit) in TreeSizes)
        {
            int atLimit = 0;
            for (int sample = 0; sample < 1_000; sample++)
            {
                int[] counts = new int[elements];
                for (int i = 0; i < elements; i++)
                {
                    if (random.Next(4) == 0) continue;
                    // Even samples are flat; odd samples spread over 24 binary orders of magnitude, so that an
                    // unlimited code would need more bits than the limit allows.
                    counts[i] = sample % 2 == 0 ? random.Next(1, 32) : (int)Math.Pow(2, random.NextDouble() * 24);
                }
                byte[] lengths = encoder.WorkspaceLengthsForTest(counts, limit);
                if (sample % 10 == 0) Assert.Equal(CabLzxEncoder.Lengths(counts, limit), lengths);
                AssertComplete(counts, lengths, limit);
                if (lengths.Max() == limit) atLimit++;
            }
            // The limit binds wherever a tree has more elements than the limit has bits.
            if (elements > limit + 1) Assert.True(atLimit > 0, $"No sample of {elements} elements reached {limit} bits.");
        }

        int[] fibonacci = new int[40];
        fibonacci[0] = fibonacci[1] = 1;
        for (int i = 2; i < fibonacci.Length; i++) fibonacci[i] = fibonacci[i - 1] + fibonacci[i - 2];
        byte[] bounded = encoder.WorkspaceLengthsForTest(fibonacci, 16);
        Assert.Equal(CabLzxEncoder.Lengths(fibonacci, 16), bounded);
        AssertComplete(fibonacci, bounded, 16);
        // Without the limit the two rarest elements would need 39 bits.
        Assert.Equal(16, bounded.Max());
        Assert.Equal([3, 3, 2, 2, 2], encoder.WorkspaceLengthsForTest([3, 3, 3, 3, 3], 16));
        Assert.Equal([2, 2, 2, 2], encoder.WorkspaceLengthsForTest([9, 9, 9, 9], 16));
        Assert.Equal([3, 3, 3, 3, 1], encoder.WorkspaceLengthsForTest([4, 4, 4, 4, 30], 16));
    }

    private static void AssertComplete(int[] counts, byte[] lengths, int limit)
    {
        int used = 0, unusedWithCode = -1, usedWithoutCode = -1;
        long kraft = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            Assert.True(lengths[i] <= limit, $"Element {i} has {lengths[i]} bits.");
            if (lengths[i] != 0) kraft += 1L << (limit - lengths[i]);
            if (counts[i] > 0) used++;
            if (counts[i] > 0 && lengths[i] == 0) usedWithoutCode = i;
            if (counts[i] == 0 && lengths[i] != 0) unusedWithCode = i;
        }
        Assert.Equal(-1, usedWithoutCode);
        if (used >= 2) Assert.Equal(-1, unusedWithCode);
        // Kraft sum exactly 1.
        Assert.Equal(1L << limit, kraft);
        // Equal counts are ordered by element number: along (count, element), lengths never grow.
        int[] order = Enumerable.Range(0, counts.Length).Where(i => counts[i] > 0).ToArray();
        Array.Sort(order, (a, b) => counts[a] != counts[b] ? counts[a].CompareTo(counts[b]) : a.CompareTo(b));
        for (int i = 1; i < order.Length; i++)
            if (lengths[order[i - 1]] < lengths[order[i]])
                Assert.Fail($"Element {order[i - 1]} (count {counts[order[i - 1]]}) is shorter than element {order[i]}.");
    }

    [Fact]
    public void Sending_a_tree_reproduces_the_worked_example()
    {
        byte[] old = new byte[24];
        byte[] fresh = [0, 0, 0, 0, 0, 0, 3, 3, 3, 3, 3, 2,
            0, 0, 0, 0, 0, 0, 0, 0, 4, 4, 5, 5];
        Assert.Equal(new TreeOp[]
        {
            new(17, 2, 4), new(19, 1, 1), new(14), new(15),
            new(17, 4, 4), new(13), new(13), new(12), new(12),
        }, Operations(old, fresh));
    }

    [Fact]
    public void Trees_are_sent_with_operations_17_18_and_19_as_specified()
    {
        // Zero runs: 4 to 19 are one 17, 20 to 51 one 18; a longer run is sent in pieces of at most 51, then 19,
        // and what is left below 4 as single deltas. A zero is sent as 17 or 18 whatever its old length.
        foreach (byte oldLength in new byte[] { 0, 5 })
            for (int run = 1; run <= 300; run++)
            {
                byte[] old = Enumerable.Repeat(oldLength, run).ToArray();
                Assert.Equal(ZeroRun(run, oldLength), Operations(old, new byte[run]));
            }
        Assert.Equal(new TreeOp[] { new(17, 0, 4) }, Operations(new byte[4], new byte[4]));
        Assert.Equal(new TreeOp[] { new(17, 15, 4) }, Operations(new byte[19], new byte[19]));
        Assert.Equal(new TreeOp[] { new(18, 0, 5) }, Operations(new byte[20], new byte[20]));
        Assert.Equal(new TreeOp[] { new(18, 31, 5) }, Operations(new byte[51], new byte[51]));
        Assert.Equal(new TreeOp[] { new(18, 31, 5), new(0) }, Operations(new byte[52], new byte[52]));
        Assert.Equal(new TreeOp[] { new(18, 31, 5), new(17, 0, 4) }, Operations(new byte[55], new byte[55]));
        Assert.Equal(new TreeOp[] { new(18, 31, 5), new(18, 0, 5) }, Operations(new byte[71], new byte[71]));

        // Equal runs of a length other than 0: 4 and 5 are one 19 and the delta of the run's first element; longer
        // runs in pieces of at most 5, with what is left below 4 as single deltas.
        for (int run = 1; run <= 12; run++)
        {
            byte[] old = Enumerable.Range(0, run).Select(i => (byte)(i % 17)).ToArray();
            byte[] fresh = Enumerable.Repeat((byte)7, run).ToArray();
            Assert.Equal(EqualRun(old, 7), Operations(old, fresh));
        }
        Assert.Equal(new TreeOp[] { new(19, 0, 1), new(14) }, Operations(new byte[4], [3, 3, 3, 3]));
        Assert.Equal(new TreeOp[] { new(19, 1, 1), new(14) }, Operations(new byte[5], [3, 3, 3, 3, 3]));
        Assert.Equal(new TreeOp[] { new(19, 1, 1), new(14), new(14) }, Operations(new byte[6], [3, 3, 3, 3, 3, 3]));
        Assert.Equal(new TreeOp[] { new(19, 1, 1), new(1), new(19, 0, 1), new(1) },
            Operations([4, 4, 4, 4, 4, 4, 4, 4, 4], [3, 3, 3, 3, 3, 3, 3, 3, 3]));

        // The encoder writes these operations: two used literals around a zero run of every length that fits the
        // literal range, read back from its stream and by CabLzxDecoder.
        var encoder = new CabLzxEncoder { Parse = CabLzxParse.Literals };
        for (int run = 1; run <= 254; run++)
        {
            byte[] input = new byte[256];
            for (int i = 0; i < input.Length; i++) input[i] = (byte)(i % 2 == 0 ? 0 : run + 1);
            TreeOp[] expected = [new(16), .. ZeroRun(run, 0), new(16), .. ZeroRun(254 - run, 0)];
            Assert.Equal(expected, SendAndReadBack(encoder, input).Ranges[0].Operations);
        }

        // An equal run of 4 whose delta, 14, no other operation uses: the pretree has a code for it only because the
        // operation that follows a 19 is counted.
        byte[] four = Literals(('A', 100), ('B', 100), ('C', 100), ('D', 100), ('X', 1000));
        var sent = SendAndReadBack(encoder, four);
        TreeOp[] operations = sent.Ranges[0].Operations;
        TreeOp[] expectedFour = [.. ZeroRun('A', 0), new(19, 0, 1), new(14), .. ZeroRun('X' - 'D' - 1, 0), new(16),
            .. ZeroRun(255 - 'X', 0)];
        Assert.Equal(expectedFour, operations);
        Assert.Single(operations, operation => operation.Symbol == 14);
        Assert.NotEqual(0, sent.Ranges[0].Pretree[14]);

        // Equal runs of 5, of 6 (5 and a single delta) and of 10 (two runs of 5), each in a tree of its own.
        byte[] five = Literals(('a', 50), ('b', 50), ('c', 50), ('d', 50), ('e', 50), ('m', 50), ('o', 50), ('q', 50));
        TreeOp[] expectedFive = [.. ZeroRun('a', 0), new(19, 1, 1), new(14), .. ZeroRun('m' - 'e' - 1, 0), new(14),
            new(0), new(14), new(0), new(14), .. ZeroRun(255 - 'q', 0)];
        Assert.Equal(expectedFive, SendAndReadBack(encoder, five).Ranges[0].Operations);
        byte[] six = Literals(('a', 50), ('b', 50), ('c', 50), ('d', 50), ('e', 50), ('f', 50), ('y', 50), ('z', 50));
        TreeOp[] expectedSix = [.. ZeroRun('a', 0), new(19, 1, 1), new(14), new(14), .. ZeroRun('y' - 'f' - 1, 0),
            new(14), new(14), .. ZeroRun(255 - 'z', 0)];
        Assert.Equal(expectedSix, SendAndReadBack(encoder, six).Ranges[0].Operations);
        byte[] ten = Literals([.. "0123456789xyz{|}".Select(value => (value, 40))]);
        TreeOp[] expectedTen = [.. ZeroRun('0', 0), new(19, 1, 1), new(13), new(19, 1, 1), new(13),
            .. ZeroRun('x' - '9' - 1, 0), new(19, 1, 1), new(13), new(13), .. ZeroRun(255 - '}', 0)];
        Assert.Equal(expectedTen, SendAndReadBack(encoder, ten).Ranges[0].Operations);
    }

    [Fact]
    public void Lengths_persist_between_blocks_and_across_an_uncompressed_block()
    {
        const int unit = 2 * CabFormat.FrameBytes;
        byte[] first = new byte[unit], second = new byte[unit], third = CabFixtureInputs.Random(unit);
        byte[] fourth = new byte[3_000];
        for (int i = 0; i < unit; i++)
        {
            first[i] = (byte)('a' + i % 16);
            second[i] = (byte)("aaaaaaaabbbbccde"[i % 16]);
        }
        for (int i = 0; i < fourth.Length; i++) fourth[i] = (byte)('e' + i % 8);
        byte[] input = [.. first, .. second, .. third, .. fourth];
        var frames = new List<(byte[] Payload, int Plain)>();
        new CabLzxEncoder(unitFrames: 2) { Parse = CabLzxParse.Literals }.Encode(15, CabLzxLevel.Normal,
            new MemoryStream(input, writable: false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);

        // Four LZX blocks: the two text units split, the random unit is uncompressed, the last unit compressed.
        var blocks = LzxEncodedStream.Blocks(frames);
        Assert.Equal([1, 1, 3, 1], blocks.Select(block => block.Type));
        Assert.Equal([0, 2, 4, 6], blocks.Select(block => block.FirstFrame));
        int mainCount = LzxEncodedStream.MainElements(15);
        byte[] zeros = new byte[mainCount], noLengths = new byte[249];
        byte[] l0 = LiteralLengths(first, mainCount), l1 = LiteralLengths(second, mainCount);
        byte[] l3 = LiteralLengths(fourth, mainCount);
        // No block uses a length element, so each length tree is elements 0 and 1 with the length 1.
        byte[] lengthTree = CabLzxEncoder.Lengths(new int[249], 16);

        var trees0 = LzxEncodedStream.ReadTrees(frames[0].Payload, streamHeader: true, zeros, noLengths);
        Assert.Equal(l0, trees0.Main);
        Assert.Equal(lengthTree, trees0.Length);
        // The second block's deltas are against the first block's lengths.
        var trees1 = LzxEncodedStream.ReadTrees(frames[2].Payload, streamHeader: false, l0, lengthTree);
        Assert.Equal(l1, trees1.Main);
        Assert.Equal(lengthTree, trees1.Length);
        Assert.Equal(Operations(l0[..256], l1[..256]), trees1.Ranges[0].Operations);
        Assert.Equal(Operations(l0[256..], l1[256..]), trees1.Ranges[1].Operations);
        Assert.Equal(Operations(lengthTree, lengthTree), trees1.Ranges[2].Operations);
        Assert.NotEqual(l1, LzxEncodedStream.ReadTrees(frames[2].Payload, false, zeros, noLengths).Main);
        // The uncompressed block leaves them in force: the last block's deltas are against the second block's.
        var trees3 = LzxEncodedStream.ReadTrees(frames[6].Payload, streamHeader: false, l1, lengthTree);
        Assert.Equal(l3, trees3.Main);
        Assert.Equal(lengthTree, trees3.Length);
        Assert.Equal(Operations(l1[..256], l3[..256]), trees3.Ranges[0].Operations);
        Assert.NotEqual(l3, LzxEncodedStream.ReadTrees(frames[6].Payload, false, zeros, noLengths).Main);
        Assert.NotEqual(l3, LzxEncodedStream.ReadTrees(frames[6].Payload, false, l0, lengthTree).Main);

        // CabLzxDecoder holds the same lengths after every frame, also through the uncompressed block.
        byte[][] inForce = [l0, l0, l1, l1, l1, l1, l3];
        Assert.Equal(input, LzxEncodedStream.Decode(frames, 15, (frame, decoder) =>
            Assert.Equal(inForce[frame], LzxEncodedStream.DecoderLengths(decoder, mainCount).Main)));
    }

    private static LzxEncodedStream.Trees SendAndReadBack(CabLzxEncoder encoder, byte[] input)
    {
        var frames = new List<(byte[] Payload, int Plain)>();
        encoder.Encode(15, CabLzxLevel.Normal, new MemoryStream(input, writable: false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        var (payload, _) = Assert.Single(frames);
        int mainCount = LzxEncodedStream.MainElements(15);
        byte[] expected = LiteralLengths(input, mainCount);
        // No length element is used, so elements 0 and 1 of the length tree get the length 1.
        byte[] expectedLength = CabLzxEncoder.Lengths(new int[249], 16);
        var trees = LzxEncodedStream.ReadTrees(payload, streamHeader: true, new byte[mainCount], new byte[249]);
        Assert.Equal(1, trees.Type);
        Assert.Equal(expected, trees.Main);
        Assert.Equal(expectedLength, trees.Length);
        for (int range = 0; range < 3; range++)
        {
            ReadOnlySpan<byte> fresh = range switch
            {
                0 => expected.AsSpan(0, 256), 1 => expected.AsSpan(256), _ => expectedLength,
            };
            int size = range == 0 ? 256 : range == 1 ? mainCount - 256 : 249;
            TreeOp[] written = trees.Ranges[range].Operations;
            Assert.Equal(Operations(new byte[size], fresh.ToArray()), written);
            // The pretree is built from the counts of all operations written, the one after each 19 included.
            int[] counts = new int[20];
            foreach (var operation in written) counts[operation.Symbol]++;
            Assert.Equal(CabLzxEncoder.Lengths(counts, 15), trees.Ranges[range].Pretree);
        }
        Assert.Equal(input, LzxEncodedStream.Decode(frames, 15, (_, decoder) =>
        {
            var (main, length) = LzxEncodedStream.DecoderLengths(decoder, mainCount);
            Assert.Equal(expected, main);
            Assert.Equal(expectedLength, length);
        }));
        return trees;
    }

    private static byte[] Literals(params (char Value, int Count)[] literals)
    {
        var bytes = new List<byte>();
        for (int round = 0; round < literals.Max(literal => literal.Count); round++)
            foreach (var (value, count) in literals)
                if (round < count) bytes.Add((byte)value);
        return bytes.ToArray();
    }

    private static byte[] LiteralLengths(ReadOnlySpan<byte> bytes, int mainCount)
    {
        int[] counts = new int[mainCount];
        foreach (byte value in bytes) counts[value]++;
        return CabLzxEncoder.Lengths(counts, 16);
    }

    private static IEnumerable<TreeOp> ZeroRun(int run, byte oldLength)
    {
        for (; run >= 20; run -= Math.Min(run, 51)) yield return new(18, Math.Min(run, 51) - 20, 5);
        if (run >= 4)
        {
            yield return new(17, run - 4, 4);
            run = 0;
        }
        for (; run > 0; run--) yield return new(oldLength % 17);
    }

    private static IEnumerable<TreeOp> EqualRun(byte[] old, byte value)
    {
        for (int i = 0; i < old.Length;)
        {
            int run = old.Length - i;
            if (run >= 4)
            {
                int take = Math.Min(run, 5);
                yield return new(19, take - 4, 1);
                yield return new((old[i] - value + 17) % 17);
                i += take;
            }
            else
            {
                yield return new((old[i] - value + 17) % 17);
                i++;
            }
        }
    }

    private static string[] CodeStrings(byte[] lengths) => CabLzxEncoder.Canonical(lengths).Select(code =>
        code.Bits == 0 ? "" : Convert.ToString((long)code.Value, 2).PadLeft(code.Bits, '0')).ToArray();

    private static TreeOp[] Operations(byte[] old, byte[] fresh)
    {
        var buffer = new TreeOp[2 * fresh.Length];
        int work = 0;
        int count = CabLzxEncoder.BuildTreeOperations(old, fresh, buffer, ref work, CancellationToken.None);
        return buffer[..count];
    }
}
