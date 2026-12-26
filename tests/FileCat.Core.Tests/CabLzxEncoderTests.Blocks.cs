using System.Collections;
using System.Security.Cryptography;
using System.Text;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabLzxEncoderTests
{
    [Fact]
    public void Blocks_join_split_and_close_by_the_cost_rules()
    {
        // The configured geometry: units of two frames, blocks of at most four units.
        const int unit = 2 * CabFormat.FrameBytes;
        byte[][] units =
        [
            CabFixtureInputs.Lines(unit, 0x51), CabFixtureInputs.Lines(unit, 0x52), CabFixtureInputs.Lines(unit, 0x53),
            CabFixtureInputs.Lines(unit, 0x54), CabFixtureInputs.Lines(unit, 0x55), CabFixtureInputs.Random(unit, 0x56),
            Cycle(unit, 0, 1), Cycle(unit, 32, 1), Cycle(unit, 32, 7), Cycle(1_000, 32, 1),
        ];
        var literals = BlockRun(units, unitFrames: 2, blockUnits: 4, CabLzxParse.Literals);
        // Each rule acts at least once: a close at the block limit, a close before an uncompressed unit and that
        // unit's own block, a split, and the close at the end of the CAB folder.
        Assert.Equal(
            [BlockEnd.Limit, BlockEnd.BeforeUncompressed, BlockEnd.Uncompressed, BlockEnd.Split, BlockEnd.End],
            literals.Select(block => block.End));
        Assert.Equal([4, 1, 1, 1, 3], literals.Select(block => block.Units));

        // The same rules decide the blocks of the production parser.
        var optimal = BlockRun(units, unitFrames: 2, blockUnits: 4, CabLzxParse.Optimal);
        Assert.Contains(optimal, block => block.End == BlockEnd.Uncompressed);

        // The production geometry closes a block at sixteen units.
        byte[][] text = Enumerable.Range(0, CabLzxEncoder.BlockUnits + 1)
            .Select(i => CabFixtureInputs.Lines(CabLzxEncoder.UnitFrames * CabFormat.FrameBytes, 0x60UL + (ulong)i))
            .Append(CabFixtureInputs.Lines(77_777, 0x80)).ToArray();
        var production = BlockRun(text, CabLzxEncoder.UnitFrames, CabLzxEncoder.BlockUnits, CabLzxParse.Literals);
        Assert.Equal([BlockEnd.Limit, BlockEnd.End], production.Select(block => block.End));
        Assert.Equal([CabLzxEncoder.BlockUnits, 2], production.Select(block => block.Units));

        static byte[] Cycle(int length, int first, int step)
        {
            byte[] bytes = new byte[length];
            for (int i = 0; i < length; i++) bytes[i] = (byte)(first + i * step % 16);
            return bytes;
        }
    }

    [Fact]
    public void An_aligned_block_is_written_exactly_when_it_is_cheaper()
    {
        // Explicit matches whose footers have at least three bits and the same low three bits: the aligned tree gives
        // that value and one other a 1-bit code, so aligned = 24 + n and verbatim = 3n. Twelve matches tie (36), and
        // a tie is verbatim; thirteen are aligned (37 < 39).
        foreach (int matches in new[] { 11, 12, 13, 14 })
        {
            var (type, aligned, verbatim) = AlignedCase(Enumerable.Repeat(5, matches).ToArray());
            Assert.Equal(aligned < verbatim ? 2 : 1, type);
            Assert.Equal(matches > 12 ? 2 : 1, type);
            Assert.Equal((24L + matches, 3L * matches), (aligned, verbatim));
        }
        // Two values, 7 and 6 times: 24 + 13 = 37 < 39, aligned; 6 and 6: 36 = 36, verbatim.
        Assert.Equal(2, AlignedCase([1, 6, 1, 6, 1, 6, 1, 6, 1, 6, 1, 6, 1]).Type);
        Assert.Equal(1, AlignedCase([1, 6, 1, 6, 1, 6, 1, 6, 1, 6, 1, 6]).Type);
        // Every value twice: each gets 3 bits, 24 + 48 > 48, verbatim.
        Assert.Equal(1, AlignedCase([0, 1, 2, 3, 4, 5, 6, 7, 7, 6, 5, 4, 3, 2, 1, 0]).Type);

        // Phrases repeated at multiples of 64 bytes, through the greedy parser: the comparison picks the aligned type.
        byte[][] phrases = Enumerable.Range(0, 16).Select(_ => new byte[64]).ToArray();
        var random = new Random(1337);
        foreach (byte[] phrase in phrases) random.NextBytes(phrase);
        byte[] input = new byte[4 * CabFormat.FrameBytes];
        for (int i = 0; i < input.Length / 64; i++)
            phrases[random.Next(phrases.Length)].CopyTo(input, i * 64);
        var (frames, histograms) = EncodeUnits([input], unitFrames: 4, blockUnits: CabLzxEncoder.BlockUnits,
            CabLzxParse.Greedy, 21);
        var block = Assert.Single(LzxEncodedStream.Blocks(frames));
        long[] costs = AlignedCosts(histograms[0].Aligned);
        Assert.True(costs[0] < costs[1]);
        Assert.Equal(2, block.Type);
        Assert.Equal(CabLzxEncoder.Lengths(histograms[0].Aligned, 7), block.AlignedLengths);
        Assert.Equal(input, LzxEncodedStream.Decode(frames, 21));
    }

    [Fact]
    public void Each_unit_is_parsed_from_the_end_state_of_the_unit_before_it()
    {
        const int unit = CabLzxEncoder.UnitFrames * CabFormat.FrameBytes;
        byte[] marker = [0xF1, 0x07, 0x9C, 0x3E, 0xA5, 0x18, 0xD2, 0x6B, 0x40, 0xFF, 0x13, 0x8E, 0x2C, 0x77, 0xB9, 0x05];
        byte[] second = [0x0E, 0xC4, 0x5A, 0x91, 0x3B, 0xE6, 0x22, 0xF8, 0x6D, 0x09, 0xA0, 0x54, 0xCB, 0x37, 0x81, 0x1F];
        byte[] first = CabFixtureInputs.Lines(unit, 0x71), random = CabFixtureInputs.Random(unit, 0x72);
        byte[] third = CabFixtureInputs.Lines(unit, 0x73);
        // The random unit ends with a marker that its parse finds in the first unit, 2U − 1,016 bytes back: more
        // than the U bytes in the CAB folder when its uncompressed block starts.
        long offset = 2L * unit - 1_016;
        marker.CopyTo(first, 1_000);
        marker.CopyTo(random, unit - marker.Length);
        // The third unit starts with bytes that lie that offset back, so its parse can use the value as R0.
        second.CopyTo(first, 1_016);
        second.CopyTo(third, 0);
        CancellationToken ct = TestContext.Current.CancellationToken;
        var frames = new List<(byte[] Payload, int Plain)>();
        Action<ReadOnlyMemory<byte>, int> write = (payload, plain) => frames.Add((payload.ToArray(), plain));
        var encoder = new CabLzxEncoder();
        encoder.BeginFolder(21, CabLzxLevel.Normal);
        var observed = new List<(uint[] Start, uint[] End, List<(long At, ObservedToken Token)> Tokens)>();
        long at = 0;
        foreach (byte[] bytes in new[] { first, random, third })
        {
            object parsed = NextUnit(encoder);
            encoder.EncodeUnit(bytes, write, ct);
            var tokens = new List<(long At, ObservedToken Token)>();
            object[] unitFrames = Assert.IsAssignableFrom<Array>(Member(parsed, "Frames")).Cast<object>().ToArray();
            foreach (object unitFrame in unitFrames)
                foreach (ObservedToken token in Tokens(Member(unitFrame, "Tokens")))
                {
                    tokens.Add((at, token));
                    at += token.Length == 0 ? 1 : token.Length;
                }
            observed.Add((States(unitFrames[0], "R"), [Uint(parsed, "EndR0"), Uint(parsed, "EndR1"), Uint(parsed, "EndR2")],
                tokens));
        }
        encoder.Finish(write, ct);
        Assert.Equal(3L * unit, at);

        var blocks = LzxEncodedStream.Blocks(frames);
        Assert.Equal([0, 4, 8], blocks.Select(block => block.FirstFrame));
        Assert.InRange(blocks[0].Type, 1, 2);
        Assert.Equal(3, blocks[1].Type);
        Assert.InRange(blocks[2].Type, 1, 2);
        // The three values in the uncompressed block's header are the end state of its discarded parse, and the
        // parses of the units before and after it start from the end states before them.
        Assert.Equal(observed[1].End, new[] { blocks[1].R0, blocks[1].R1, blocks[1].R2 });
        Assert.Equal(observed[0].End, observed[1].Start);
        Assert.Equal(observed[1].End, observed[2].Start);
        // That state holds the newly found offset, which exceeds the bytes the decoder has when the block starts.
        Assert.Contains(observed[1].Tokens, token => token.Token.Choice == 3 && token.Token.Offset == offset);
        Assert.Equal((uint)offset, blocks[1].R0);
        Assert.True(offset > blocks[1].Start, $"Offset {offset}, block start {blocks[1].Start}.");
        // It is valid when the third unit uses it, as every offset is where it is used: at most the bytes before it
        // and at most W - 4, the largest offset the encoder writes (CODECS.md §5.4).
        var reuse = observed[2].Tokens[0];
        Assert.Equal((2L * unit, 0, (int)offset), (reuse.At, (int)reuse.Token.Choice, reuse.Token.Offset));
        Assert.True(reuse.Token.Length >= second.Length);
        foreach (var (start, token) in observed.SelectMany(item => item.Tokens).Where(item => item.Token.Length != 0))
            Assert.InRange(token.Offset, 1, Math.Min(start, (1 << 21) - 4));
        byte[] input = [.. first, .. random, .. third];
        Assert.Equal(input, LzxEncodedStream.Decode(frames, 21));

        static uint[] States(object frame, string prefix) =>
            [Uint(frame, prefix + "0"), Uint(frame, prefix + "1"), Uint(frame, prefix + "2")];
        static uint Uint(object value, string name) => Assert.IsType<uint>(Member(value, name));
    }

    [Theory]
    [InlineData(2, 4, true)]
    [InlineData(4, 16, false)]
    public void Input_is_read_a_unit_at_a_time_and_output_written_at_least_once_per_closed_block(
        int unitFrames, int blockUnits, bool optimal)
    {
        CabLzxParse parse = optimal ? CabLzxParse.Optimal : CabLzxParse.Literals;
        int unit = unitFrames * CabFormat.FrameBytes;
        // Text that fills a block to its limit, one more text unit, a random unit, and an odd tail.
        byte[] input = [.. CabFixtureInputs.Lines((blockUnits + 1) * unit, 0x91), .. CabFixtureInputs.Random(unit, 0x92),
            .. CabFixtureInputs.Lines(12_345, 0x93)];
        using var source = new CountingStream(input);
        var encoder = new CabLzxEncoder(unitFrames, blockUnits) { Parse = parse };
        long searched = 0;
        Field<CabLzxMatchFinder>(encoder, "finder").SearchVisitObserver = (position, _, _) =>
        {
            // When a position of unit k is searched, exactly units 0 to k have been read.
            Assert.Equal(Math.Min(input.Length, (position / unit + 1L) * unit), source.Position);
            searched++;
        };
        var writes = new List<(long ReadBefore, int Plain, int Payload)>();
        var frames = new List<(byte[] Payload, int Plain)>();
        encoder.Encode(21, CabLzxLevel.Normal, source, input.Length, (payload, plain) =>
        {
            writes.Add((source.Position, plain, payload.Length));
            frames.Add((payload.ToArray(), plain));
        }, TestContext.Current.CancellationToken);
        Assert.Equal(input.Length, searched);
        Assert.Equal(input.Length, source.Position);
        // Input is read one unit at a time, in order.
        Assert.All(source.Requests, request => Assert.InRange(request, 1, unit));
        Assert.Equal((input.Length + unit - 1) / unit, source.Requests.Count);

        // Every closed block is written as soon as it closes: after its own bytes and at most the next unit have been
        // read. So at most one block of input is read between two writes.
        var blocks = LzxEncodedStream.Blocks(frames);
        Assert.True(blocks.Count >= 4, $"{blocks.Count} blocks.");
        for (int frame = 0; frame < frames.Count; frame++)
        {
            var block = blocks.Last(candidate => candidate.FirstFrame <= frame);
            long end = block.Start + block.Size;
            Assert.InRange(writes[frame].ReadBefore, end, Math.Min(input.Length, end + unit));
        }
        long previous = 0;
        foreach (var write in writes)
        {
            Assert.InRange(write.ReadBefore - previous, 0, (long)blockUnits * unit);
            previous = write.ReadBefore;
        }
        Assert.Equal(input, LzxEncodedStream.Decode(frames, 21));
    }

    [Fact]
    public void The_encoder_s_cabinets_pass_the_strict_catalog()
    {
        // Text and code fill the first unit; the odd random tail is the last unit, written uncompressed with its
        // padding byte, the one byte the strict catalog allows after a frame's data.
        byte[] text = CabFixtureInputs.Lines(80_000, 0xA1);
        byte[] code = CabFixtureInputs.All()[1].Bytes[..(CabLzxEncoder.UnitFrames * CabFormat.FrameBytes - text.Length)];
        byte[] tail = CabFixtureInputs.Random(9_999, 0xA2);
        var encoder = new CabLzxEncoder();
        for (int window = 15; window <= 21; window++)
            foreach (CabLzxLevel level in new[] { CabLzxLevel.Normal, CabLzxLevel.Best })
            {
                var (cabinet, frames) = LzxCabinet(encoder, window, level,
                    ("text.txt", text), ("code.bin", code), ("tail.bin", tail));
                var blocks = LzxEncodedStream.Blocks(frames);
                Assert.Equal((3, tail.Length), (blocks[^1].Type, blocks[^1].Size));
                Assert.Equal(0, frames[^1].Payload[^1]);
                var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, writable: false),
                    Convert.ToHexString(SHA256.HashData(cabinet)),
                    TestContext.Current.CancellationToken);
                Assert.Equal(["text.txt", "code.bin", "tail.bin"], catalog.Files.Select(file => file.Name));
                Assert.Equal(new[] { text, code, tail }.Select(Sha256), catalog.Files.Select(file => file.Sha256));
                Assert.Equal(0, Assert.Single(catalog.Witnesses).IncorrectZeroChecksums);
            }

        static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>A one-folder LZX cabinet written by CabArchiveWriter, and the frames the encoder gave it.</summary>
    internal static (byte[] Cabinet, List<(byte[] Payload, int Plain)> Frames) LzxCabinet(CabLzxEncoder encoder,
        int window, CabLzxLevel level, params (string Name, byte[] Bytes)[] files)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        byte[] data = files.SelectMany(file => file.Bytes).ToArray();
        var entries = new List<CabOutputEntry>();
        uint offset = 0;
        foreach (var (name, bytes) in files)
        {
            entries.Add(new((uint)bytes.Length, offset, 0, 0x5c2f, 0x6c5d, 0x20, Encoding.ASCII.GetBytes(name)));
            offset += (uint)bytes.Length;
        }
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage,
            new CabOutputHeader(0, 0, 0, 0, 0, 0,
                Convert.ToHexString(SHA256.HashData([]))),
            [new CabOutputFolderEntry((ushort)(3 | window << 8), -1,
                (data.Length + CabFormat.FrameBytes - 1) / CabFormat.FrameBytes)],
            entries, null, ct);
        writer.WriteTables();
        writer.BeginFolder(0);
        var frames = new List<(byte[] Payload, int Plain)>();
        encoder.Encode(window, level, new MemoryStream(data, writable: false), data.Length, (payload, plain) =>
        {
            frames.Add((payload.ToArray(), plain));
            writer.WriteBlock(payload.Span, plain);
        }, ct);
        writer.EndFolder();
        writer.Complete();
        return (stage.ToArray(), frames);
    }

    private enum BlockEnd { Limit, Split, BeforeUncompressed, Uncompressed, End }

    private sealed record PredictedBlock(int FirstUnit, int Units, int Type, BlockEnd End);

    private sealed record UnitHistogram(int[] Main, int[] Length, int[] Aligned, long FooterBits, int Bytes)
    {
        internal static UnitHistogram Sum(IReadOnlyList<UnitHistogram> units)
        {
            int[] main = new int[units[0].Main.Length], length = new int[249], aligned = new int[8];
            long footer = 0;
            int bytes = 0;
            foreach (var unit in units)
            {
                for (int i = 0; i < main.Length; i++) main[i] += unit.Main[i];
                for (int i = 0; i < length.Length; i++) length[i] += unit.Length[i];
                for (int i = 0; i < aligned.Length; i++) aligned[i] += unit.Aligned[i];
                footer += unit.FooterBits;
                bytes += unit.Bytes;
            }
            return new(main, length, aligned, footer, bytes);
        }
    }

    /// <summary>
    /// The size of a compressed block of the histogram whose trees are sent against the given lengths, as CODECS.md
    /// §5.6 defines it: tokenBits(h) + treeBits(h, base), restated from the text.
    /// </summary>
    private static long Bits(UnitHistogram histogram, byte[] baseMain, byte[] baseLength, out byte[] main,
        out byte[] length, out int type)
    {
        main = CabLzxEncoder.Lengths(histogram.Main, 16);
        length = CabLzxEncoder.Lengths(histogram.Length, 16);
        long[] footer = AlignedCosts(histogram.Aligned);
        type = footer[0] < footer[1] ? 2 : 1;
        long bits = 27 + histogram.FooterBits + (type == 2 ? footer[0] - footer[1] : 0);
        for (int i = 0; i < main.Length; i++) bits += (long)histogram.Main[i] * main[i];
        for (int i = 0; i < length.Length; i++) bits += (long)histogram.Length[i] * length[i];
        return bits + TreeBits(baseMain.AsSpan(0, 256), main.AsSpan(0, 256)) +
            TreeBits(baseMain.AsSpan(256), main.AsSpan(256)) + TreeBits(baseLength, length);
    }

    /// <summary>aligned = 24 + Σ count × aligned length and verbatim = 3 × Σ count (CODECS.md §5.6).</summary>
    private static long[] AlignedCosts(int[] counts)
    {
        byte[] lengths = CabLzxEncoder.Lengths(counts, 7);
        long aligned = 24, verbatim = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            aligned += (long)counts[i] * lengths[i];
            verbatim += 3L * counts[i];
        }
        return [aligned, verbatim];
    }

    private static long TreeBits(ReadOnlySpan<byte> old, ReadOnlySpan<byte> fresh)
    {
        var operations = new CabLzxEncoder.TreeOp[2 * fresh.Length];
        int work = 0;
        int count = CabLzxEncoder.BuildTreeOperations(old, fresh, operations, ref work, CancellationToken.None);
        int[] counts = new int[20];
        for (int i = 0; i < count; i++) counts[operations[i].Symbol]++;
        byte[] pretree = CabLzxEncoder.Lengths(counts, 15);
        long bits = 20 * 4;
        for (int i = 0; i < count; i++) bits += pretree[operations[i].Symbol] + operations[i].Bits;
        return bits;
    }

    /// <summary>The blocks that the rules of CODECS.md §5.6 make of these units.</summary>
    private static List<PredictedBlock> PredictBlocks(IReadOnlyList<UnitHistogram> units, int blockUnits,
        out int splits)
    {
        var blocks = new List<PredictedBlock>();
        var open = new List<int>();
        byte[] inForceMain = new byte[units[0].Main.Length], inForceLength = new byte[249];
        splits = 0;
        for (int k = 0; k < units.Count; k++)
        {
            UnitHistogram? merged = open.Count == 0 ? null : UnitHistogram.Sum(open.Select(i => units[i]).ToArray());
            long before = 0;
            byte[] baseMain = inForceMain, baseLength = inForceLength;
            if (merged is not null)
                before = Bits(merged, inForceMain, inForceLength, out baseMain, out baseLength, out _);
            long own = Bits(units[k], baseMain, baseLength, out _, out _, out _);
            if (own >= 8L * units[k].Bytes + 139)
            {
                Close(BlockEnd.BeforeUncompressed);
                blocks.Add(new(k, 1, 3, BlockEnd.Uncompressed));
                continue;
            }
            if (merged is not null)
            {
                long joined = Bits(UnitHistogram.Sum([merged, units[k]]), inForceMain, inForceLength, out _, out _,
                    out _);
                if (before + own < joined)
                {
                    Close(BlockEnd.Split);
                    splits++;
                }
            }
            open.Add(k);
            if (open.Count == blockUnits) Close(BlockEnd.Limit);
        }
        Close(BlockEnd.End);
        return blocks;

        void Close(BlockEnd end)
        {
            if (open.Count == 0) return;
            Bits(UnitHistogram.Sum(open.Select(i => units[i]).ToArray()), inForceMain, inForceLength,
                out byte[] main, out byte[] length, out int type);
            blocks.Add(new(open[0], open.Count, type, end));
            (inForceMain, inForceLength) = (main, length);
            open.Clear();
        }
    }

    /// <summary>
    /// Encodes the units one by one, checks the blocks written against the blocks the rules predict from the units'
    /// histograms, round-trips, and returns the prediction.
    /// </summary>
    private static List<PredictedBlock> BlockRun(byte[][] units, int unitFrames, int blockUnits, CabLzxParse parse)
    {
        var (frames, histograms) = EncodeUnits(units, unitFrames, blockUnits, parse, 21, out var encoder);
        var predicted = PredictBlocks(histograms, blockUnits, out int splits);
        var written = LzxEncodedStream.Blocks(frames);
        int unit = unitFrames * CabFormat.FrameBytes;
        long length = units.Sum(bytes => (long)bytes.Length);
        // Every LZX block begins and ends on a unit boundary.
        Assert.All(written, block =>
        {
            Assert.Equal(0, block.Start % unit);
            long end = block.Start + block.Size;
            Assert.True(end % unit == 0 || end == length, $"A block ends at {end}.");
        });
        Assert.Equal(predicted.Select(block => (block.FirstUnit, block.Units, block.Type)),
            written.Select(block => ((int)(block.Start / unit), (int)((block.Size + unit - 1) / unit), block.Type)));
        Assert.Equal(splits, encoder.CostSplitCount);
        Assert.Equal(0, encoder.FrameGuardCount);
        Assert.Equal(units.SelectMany(bytes => bytes).ToArray(), LzxEncodedStream.Decode(frames, 21));
        return predicted;
    }

    private static (List<(byte[] Payload, int Plain)> Frames, List<UnitHistogram> Histograms) EncodeUnits(
        byte[][] units, int unitFrames, int blockUnits, CabLzxParse parse, int window) =>
        EncodeUnits(units, unitFrames, blockUnits, parse, window, out _);

    /// <summary>Encodes one unit per call and records the histograms of each unit's parse.</summary>
    private static (List<(byte[] Payload, int Plain)> Frames, List<UnitHistogram> Histograms) EncodeUnits(
        byte[][] units, int unitFrames, int blockUnits, CabLzxParse parse, int window, out CabLzxEncoder encoder)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        encoder = new CabLzxEncoder(unitFrames, blockUnits) { Parse = parse };
        var frames = new List<(byte[] Payload, int Plain)>();
        Action<ReadOnlyMemory<byte>, int> write = (payload, plain) => frames.Add((payload.ToArray(), plain));
        var histograms = new List<UnitHistogram>();
        encoder.BeginFolder(window, CabLzxLevel.Normal);
        foreach (byte[] bytes in units)
        {
            object parsed = NextUnit(encoder);
            encoder.EncodeUnit(bytes, write, ct);
            object histogram = Member(parsed, "Histogram");
            histograms.Add(new(Assert.IsType<int[]>(Member(histogram, "Main")).ToArray(),
                Assert.IsType<int[]>(Member(histogram, "Length")).ToArray(),
                Assert.IsType<int[]>(Member(histogram, "Aligned")).ToArray(),
                Assert.IsType<long>(Member(histogram, "FooterBits")), bytes.Length));
        }
        encoder.Finish(write, ct);
        if (parse == CabLzxParse.Literals)
        {
            // With literals only, a unit's histogram is the byte count of its translated frames.
            long at = 0;
            int frame = 0;
            for (int i = 0; i < units.Length; i++)
            {
                int[] counts = new int[histograms[i].Main.Length];
                for (int start = 0; start < units[i].Length; start += CabFormat.FrameBytes, frame++)
                {
                    byte[] bytes = units[i][start..Math.Min(units[i].Length, start + CabFormat.FrameBytes)];
                    CabLzxEncoder.Translate(bytes, at, frame, CabLzxEncoder.E8Size, ct);
                    foreach (byte value in bytes) counts[value]++;
                    at += bytes.Length;
                }
                Assert.Equal(counts, histograms[i].Main);
            }
        }
        return (frames, histograms);
    }

    /// <summary>The pooled unit the next EncodeUnit call will fill (the encoder takes the first one not pending).</summary>
    private static object NextUnit(CabLzxEncoder encoder)
    {
        var pending = Assert.IsAssignableFrom<IList>(Member(encoder, "pendingUnits"));
        return Assert.IsAssignableFrom<Array>(Member(encoder, "unitPool")).Cast<object>()
            .First(unit => !pending.Contains(unit));
    }

    /// <summary>
    /// A one-unit block of a prefix in which no two-byte sequence repeats, then one 200-byte copy of a separate part
    /// of the prefix for each requested low footer value: through the greedy parser, each copy is one explicit match
    /// whose footer has at least three bits and ends in that value.
    /// </summary>
    private static (int Type, long Aligned, long Verbatim) AlignedCase(int[] lowBits)
    {
        const int prefixLength = 8_192, copy = 200, spacing = 300;
        // Lyndon words over the values 0 to 254 in order (a de Bruijn sequence), then the one byte 255, so that no pair
        // of bytes repeats up to the first copy, and the pair at the start of the first copy is new as well.
        var sequence = new List<byte>();
        for (int a = 0; a < 255 && sequence.Count < prefixLength - 1; a++)
        {
            sequence.Add((byte)a);
            for (int b = a + 1; b < 255 && sequence.Count < prefixLength - 1; b++)
            {
                sequence.Add((byte)a);
                sequence.Add((byte)b);
            }
        }
        byte[] prefix = [.. sequence.Take(prefixLength - 1), 255];
        Assert.Equal(prefix.Length - 1, Enumerable.Range(0, prefix.Length - 1)
            .Select(i => prefix[i] << 8 | prefix[i + 1]).Distinct().Count());
        byte[] input = new byte[prefixLength + copy * lowBits.Length];
        prefix.CopyTo(input, 0);
        int[] expected = new int[8];
        for (int j = 0; j < lowBits.Length; j++)
        {
            int at = prefixLength + copy * j;
            // The footer is offset + 2 − base(slot), and every base of a slot with three footer bits or more is a
            // multiple of 8.
            int source = j * spacing + ((at - j * spacing + 2 - lowBits[j]) & 7);
            Assert.Equal(lowBits[j], (at - source + 2) & 7);
            input.AsSpan(source, copy).CopyTo(input.AsSpan(at));
            expected[lowBits[j]]++;
        }
        var (frames, histograms) = EncodeUnits([input], unitFrames: 4, blockUnits: CabLzxEncoder.BlockUnits,
            CabLzxParse.Greedy, 21);
        Assert.Equal(expected, histograms[0].Aligned);
        long[] costs = AlignedCosts(histograms[0].Aligned);
        var block = Assert.Single(LzxEncodedStream.Blocks(frames));
        Assert.Equal(costs[0] < costs[1] ? 2 : 1, block.Type);
        if (block.Type == 2) Assert.Equal(CabLzxEncoder.Lengths(histograms[0].Aligned, 7), block.AlignedLengths);
        Assert.Equal(input, LzxEncodedStream.Decode(frames, 21));
        return (block.Type, costs[0], costs[1]);
    }

    private sealed class CountingStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream inner = new(bytes, writable: false);
        internal List<int> Requests { get; } = [];
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override int Read(Span<byte> buffer)
        {
            Requests.Add(buffer.Length);
            return inner.Read(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
