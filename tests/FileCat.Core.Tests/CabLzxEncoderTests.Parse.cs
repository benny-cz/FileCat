using System.Reflection;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabLzxEncoderTests
{
    [Fact]
    public void The_parse_never_costs_more_than_literals_under_its_own_prices()
    {
        var parse = typeof(CabLzxEncoder).GetMethod("ParseOptimalPass",
            BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<ParsePass>();
        var encoder = new CabLzxEncoder();
        foreach (byte[] frame in new[]
        {
            CabFixtureInputs.Lines(CabFormat.FrameBytes),
            CabFixtureInputs.Random(4_096),
        })
            foreach (int window in new[] { 15, 21 })
                foreach (CabLzxLevel level in new[] { CabLzxLevel.Normal, CabLzxLevel.Best })
                {
                    encoder.BeginFolder(window, level);
                    var finder = Field<CabLzxMatchFinder>(encoder, "finder");
                    finder.FindFrame(frame, TestContext.Current.CancellationToken);
                    CheckPriceBound();

                    int[] main = Field<int[]>(encoder, "mainPrices");
                    int[] lengths = Field<int[]>(encoder, "lengthPrices");
                    for (int i = 0; i < main.Length; i++) main[i] = 1 + i % 16;
                    for (int i = 0; i < lengths.Length; i++) lengths[i] = 1 + i % 16;
                    CheckPriceBound();

                    void CheckPriceBound()
                    {
                        int[] ownPrices = Field<int[]>(encoder, "mainPrices");
                        int literalCost = frame.Sum(value => ownPrices[value]);
                        parse(encoder, frame, finder, 1, 1, 1,
                            CabLzxEncoder.Extended(level), TestContext.Current.CancellationToken);
                        var steps = Assert.IsAssignableFrom<Array>(Member(encoder, "parseSteps"));
                        int parsedCost = Assert.IsType<int>(Member(steps.GetValue(frame.Length)!, "Cost"));
                        Assert.InRange(parsedCost, 0, literalCost);
                    }
                }
    }

    [Fact]
    public void The_emitted_elements_are_the_elements_the_parser_counted()
    {
        byte[] input = CabFixtureInputs.Lines(3 * CabFormat.FrameBytes);
        var encoder = new CabLzxEncoder();
        var blocks = new List<(byte[] Payload, int Plain)>();
        encoder.BeginFolder(21, CabLzxLevel.Best);
        encoder.EncodeUnit(input, (payload, plain) => blocks.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);

        var main = new int[256 + 8 * 50];
        var lengths = new int[249];
        var aligned = new int[8];
        long footerBits = 0;
        for (int frame = 0; frame < 3; frame++)
        {
            ObservedToken[] parsed = LastPassTokens(encoder, frame);
            ObservedToken[] emitted = UnitFrameTokens(encoder, 0, frame);
            Assert.NotEmpty(parsed);
            Assert.Equal(parsed, emitted);
            foreach (ObservedToken token in emitted)
            {
                if (token.Length == 0)
                {
                    main[token.Literal]++;
                    continue;
                }

                int slot = token.Choice < 3 ? token.Choice : OffsetSlot(token.Offset);
                main[256 + 8 * slot + Math.Min(token.Length - 2, 7)]++;
                if (token.Length >= 9) lengths[token.Length - 9]++;
                if (token.Choice == 3)
                {
                    int bits = slot < 4 ? 0 : Math.Min(17, slot / 2 - 1);
                    footerBits += bits;
                    if (bits >= 3) aligned[(token.Offset + 2 - SlotBase(slot)) & 7]++;
                }
            }
        }

        object histogram = Member(Unit(encoder, 0), "Histogram");
        Assert.Equal(main, Assert.IsType<int[]>(Member(histogram, "Main")));
        Assert.Equal(lengths, Assert.IsType<int[]>(Member(histogram, "Length")));
        Assert.Equal(aligned, Assert.IsType<int[]>(Member(histogram, "Aligned")));
        Assert.Equal(footerBits, Assert.IsType<long>(Member(histogram, "FooterBits")));
        encoder.Finish((payload, plain) => blocks.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);
        Assert.True(blocks.Sum(block => block.Payload.Length) < input.Length);
        DecodeAndCompare(blocks, input, 21);
    }

    [Fact]
    public void A_token_stores_the_parser_s_choice()
    {
        byte[] input = CabFixtureInputs.Lines(3 * CabFormat.FrameBytes);
        var encoder = new CabLzxEncoder();
        var frames = new List<(byte[] Payload, int Plain)>();
        encoder.BeginFolder(21, CabLzxLevel.Best);
        encoder.EncodeUnit(input, (payload, plain) => frames.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);

        int explicitOffsets = 0, repeatOffsets = 0;
        for (int frame = 0; frame < 3; frame++)
        {
            object unitFrame = UnitFrame(encoder, 0, frame);
            uint r0 = Assert.IsType<uint>(Member(unitFrame, "R0"));
            uint r1 = Assert.IsType<uint>(Member(unitFrame, "R1"));
            uint r2 = Assert.IsType<uint>(Member(unitFrame, "R2"));
            foreach (ObservedToken token in UnitFrameTokens(encoder, 0, frame))
            {
                if (token.Length == 0) continue;
                switch (token.Choice)
                {
                    case 0:
                        Assert.Equal(r0, (uint)token.Offset);
                        repeatOffsets++;
                        break;
                    case 1:
                        Assert.Equal(r1, (uint)token.Offset);
                        (r0, r1) = (r1, r0);
                        repeatOffsets++;
                        break;
                    case 2:
                        Assert.Equal(r2, (uint)token.Offset);
                        (r0, r2) = (r2, r0);
                        repeatOffsets++;
                        break;
                    case 3:
                        Assert.DoesNotContain((uint)token.Offset, new[] { r0, r1, r2 });
                        (r0, r1, r2) = ((uint)token.Offset, r0, r1);
                        explicitOffsets++;
                        break;
                    default:
                        Assert.Fail("A match token has no LZX offset choice.");
                        break;
                }
            }
        }

        Assert.True(explicitOffsets > 0);
        Assert.True(repeatOffsets > 0);
        encoder.Finish((payload, plain) => frames.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);
        DecodeAndCompare(frames, input, 21);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void A_full_length_match_is_taken_and_its_positions_are_not_expanded(int period)
    {
        byte[] input = new byte[2 * CabFormat.FrameBytes];
        for (int i = 0; i < input.Length; i++) input[i] = (byte)(i % period);
        var encoder = new CabLzxEncoder(unitFrames: 2);
        var blocks = new List<(byte[] Payload, int Plain)>();
        encoder.BeginFolder(21, CabLzxLevel.Normal);
        encoder.EncodeUnit(input.AsSpan(0, CabFormat.FrameBytes),
            (payload, plain) => blocks.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);
        long expandedBefore = encoder.ExpandedPositions;
        long fullBefore = encoder.FullLengthSteps;
        encoder.EncodeUnit(input.AsSpan(CabFormat.FrameBytes),
            (payload, plain) => blocks.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);

        ObservedToken[] second = UnitFrameTokens(encoder, 1, 0);
        Assert.Equal(128, second.Length);
        Assert.All(second.Take(127), token =>
        {
            Assert.Equal(257, token.Length);
            Assert.Equal(period, token.Offset);
            Assert.Equal(0, token.Choice);
        });
        Assert.Equal(129, second[^1].Length);
        Assert.Equal(period, second[^1].Offset);
        Assert.Equal(0, second[^1].Choice);
        Assert.Equal(127L * CabLzxEncoder.Passes(CabLzxLevel.Normal),
            encoder.FullLengthSteps - fullBefore);
        // Each pass visits the 127 full-match starts and the 129-position tail.
        // The 127 intervening spans of 256 positions are skipped.
        Assert.Equal((127L + 129) * CabLzxEncoder.Passes(CabLzxLevel.Normal),
            encoder.ExpandedPositions - expandedBefore);

        encoder.Finish((payload, plain) => blocks.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);
        DecodeAndCompare(blocks, input, 21);
    }

    private readonly record struct ObservedToken(byte Literal, int Length, int Offset, byte Choice);

    private delegate (int Count, uint R0, uint R1, uint R2) ParsePass(
        CabLzxEncoder encoder, ReadOnlySpan<byte> frame, CabLzxMatchFinder finder,
        uint r0, uint r1, uint r2, bool extended, CancellationToken ct);

    private static object Member(object value, string name)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = value.GetType();
        return (type.GetField(name, flags)?.GetValue(value) ??
            type.GetProperty(name, flags)?.GetValue(value))!;
    }

    private static object Unit(CabLzxEncoder encoder, int index) =>
        Assert.IsAssignableFrom<Array>(Member(encoder, "unitPool")).GetValue(index)!;

    private static object UnitFrame(CabLzxEncoder encoder, int unit, int frame) =>
        Assert.IsAssignableFrom<Array>(Member(Unit(encoder, unit), "Frames")).GetValue(frame)!;

    private static ObservedToken[] UnitFrameTokens(CabLzxEncoder encoder, int unit, int frame) =>
        Tokens(Member(UnitFrame(encoder, unit, frame), "Tokens"));

    private static ObservedToken[] LastPassTokens(CabLzxEncoder encoder, int frame)
    {
        var all = Assert.IsAssignableFrom<Array>(Member(encoder, "unitPassTokens"));
        var counts = Assert.IsType<int[]>(Member(encoder, "unitPassCounts"));
        var tokens = Assert.IsAssignableFrom<Array>(all.GetValue(frame));
        return Enumerable.Range(0, counts[frame]).Select(i => Token(tokens.GetValue(i)!)).ToArray();
    }

    private static ObservedToken[] Tokens(object memory)
    {
        var array = Assert.IsAssignableFrom<Array>(memory.GetType().GetMethod("ToArray")!.Invoke(memory, null));
        return array.Cast<object>().Select(Token).ToArray();
    }

    private static ObservedToken Token(object value) => new(
        Assert.IsType<byte>(Member(value, "Literal")),
        Assert.IsType<ushort>(Member(value, "Length")),
        Assert.IsType<int>(Member(value, "Offset")),
        Assert.IsType<byte>(Member(value, "Choice")));

    private static int OffsetSlot(int offset)
    {
        int slot = 0;
        while (slot < 49 && SlotBase(slot + 1) <= offset + 2) slot++;
        return slot;
    }

    private static int SlotBase(int slot)
    {
        int value = 0;
        for (int i = 0; i < slot; i++) value += 1 << (i < 4 ? 0 : Math.Min(17, i / 2 - 1));
        return value;
    }
}
