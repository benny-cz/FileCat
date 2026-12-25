using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using System.Reflection;

namespace FileCat.Core.Tests;

public sealed partial class CabLzxEncoderTests
{
    [Fact]
    public void A_literal_only_parse_round_trips_at_every_window()
    {
        byte[] input = CabFixtureInputs.Lines(CabFormat.FrameBytes + 113);
        for (int window = 15; window <= 21; window++)
            RoundTripWithParser(input, window, CabLzxLevel.Normal, CabLzxParse.Literals);
    }

    [Fact]
    public void A_greedy_parse_round_trips_at_every_window()
    {
        byte[] first = CabFixtureInputs.Repeat(2 * CabFormat.FrameBytes + 23);
        byte[] second = CabFixtureInputs.Lines(CabFormat.FrameBytes + 113);
        for (int window = 15; window <= 21; window++)
        {
            var reused = new CabLzxEncoder { Parse = CabLzxParse.Greedy };
            RoundTripWithParser(first, window, CabLzxLevel.Normal, CabLzxParse.Greedy, reused);
            RoundTripWithParser(second, window, CabLzxLevel.Normal, CabLzxParse.Greedy, reused);
            RoundTripWithParser(second, window, CabLzxLevel.Normal, CabLzxParse.Greedy);
        }
    }

    [Fact]
    public void Both_levels_round_trip_at_every_window()
    {
        byte[] input = CabFixtureInputs.Lines(2 * CabFormat.FrameBytes + 17);
        for (int window = 15; window <= 21; window++)
            foreach (CabLzxLevel level in new[] { CabLzxLevel.Normal, CabLzxLevel.Best })
                RoundTripWithParser(input, window, level, CabLzxParse.Optimal);
    }

    [Fact]
    public void The_stream_header_carries_bit_1_and_12000000()
    {
        foreach (byte[] input in new[]
        {
            new byte[] { 0x51 }, CabFixtureInputs.Lines(100_000), CabFixtureInputs.Random(65_536)
        })
        {
            byte[]? first = null;
            new CabLzxEncoder().Encode(21, CabLzxLevel.Normal,
                new MemoryStream(input, writable: false), input.Length,
                (payload, _) => first ??= payload.ToArray(), TestContext.Current.CancellationToken);
            Assert.NotNull(first);
            Assert.Equal(new byte[] { 0x5B, 0x80, 0x80, 0x8D }, first.AsSpan(0, 4).ToArray());
        }
    }

    [Fact]
    public void Arguments_outside_their_ranges_are_refused()
    {
        var encoder = new CabLzxEncoder();
        Action<ReadOnlyMemory<byte>, int> discard = static (_, _) => { };
        CancellationToken ct = TestContext.Current.CancellationToken;
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            encoder.Encode(14, CabLzxLevel.Normal, new MemoryStream(new byte[1]), 1, discard, ct));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            encoder.Encode(22, CabLzxLevel.Normal, new MemoryStream(new byte[1]), 1, discard, ct));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            encoder.Encode(15, CabLzxLevel.Normal, new MemoryStream(new byte[1]), 0, discard, ct));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            encoder.Encode(15, CabLzxLevel.Normal, new MemoryStream(new byte[1]),
                0x7FFF8001, discard, ct));
        Assert.Throws<EndOfStreamException>(() =>
            encoder.Encode(15, CabLzxLevel.Normal, new MemoryStream(Array.Empty<byte>()), 1, discard, ct));
    }

    [Fact]
    public void Data_that_codes_do_not_shrink_goes_into_uncompressed_blocks()
    {
        byte[] input = CabFixtureInputs.Random(65_536);
        var frames = Capture(input, 21, CabLzxLevel.Normal);
        Assert.All(frames, frame => Assert.InRange(frame.Payload.Length, 1, 32_789));
        DecodeAndCompare(frames, input, 21);
    }

    [Fact]
    public void An_odd_last_unit_written_uncompressed_ends_with_its_padding_byte()
    {
        byte[] input = CabFixtureInputs.Random(32_769);
        var frames = Capture(input, 21, CabLzxLevel.Normal);
        Assert.Equal(2, frames.Count);
        Assert.Equal(0, frames[^1].Payload[^1]);
        var decoder = new CabLzxDecoder(21);
        byte[] decoded = new byte[input.Length];
        int at = 0;
        foreach (var frame in frames)
        {
            decoder.DecodeBlock(frame.Payload, decoded.AsSpan(at, frame.Plain));
            at += frame.Plain;
        }
        Assert.True(decoder.PadPending);
        Assert.Equal(frames[^1].Payload.Length - 1, decoder.LastConsumed);
        decoder.FinishFolder();
        Assert.Equal(input, decoded);
    }

    [Fact]
    public void A_length_of_one_byte_and_of_exactly_one_frame_encode()
    {
        RoundTripWithParser(new byte[] { 0x51 }, 15, CabLzxLevel.Normal, CabLzxParse.Optimal);
        RoundTripWithParser(CabFixtureInputs.Lines(CabFormat.FrameBytes), 21,
            CabLzxLevel.Best, CabLzxParse.Optimal);
    }

    [Fact]
    public void Prices_start_at_8_10_and_7_and_an_unused_element_costs_the_longest_length_plus_one()
    {
        var encoder = new CabLzxEncoder();
        encoder.BeginFolder(21, CabLzxLevel.Normal);
        int[] mainPrices = Field<int[]>(encoder, "mainPrices");
        int[] lengthPrices = Field<int[]>(encoder, "lengthPrices");
        Assert.All(mainPrices.Take(256), price => Assert.Equal(8, price));
        Assert.All(mainPrices.Skip(256), price => Assert.Equal(10, price));
        Assert.All(lengthPrices, price => Assert.Equal(7, price));
        encoder.EncodeUnit(new byte[] { 0x51 }, static (_, _) => { }, TestContext.Current.CancellationToken);
        byte[] mainLengths = Field<byte[]>(encoder, "priceMainLengths");
        int[] mainCounts = Field<int[]>(encoder, "priceMainCounts");
        int expectedUnused = Math.Min(16, mainLengths.Max() + 1);
        for (int i = 0; i < mainPrices.Length; i++)
            Assert.Equal(mainCounts[i] == 0 ? expectedUnused : mainLengths[i], mainPrices[i]);
        Assert.All(lengthPrices, price => Assert.Equal(7, price));
        encoder.Finish(static (_, _) => { }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Every_frame_but_the_last_is_32768_bytes_and_every_payload_at_most_36864()
    {
        byte[] input = CabFixtureInputs.Lines(5 * CabFormat.FrameBytes + 123);
        using var source = new ReadAuditStream(input);
        var frames = new List<(byte[] Payload, int Plain)>();
        new CabLzxEncoder().Encode(21, CabLzxLevel.Normal, source, input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(input.Length, source.Position);
        Assert.InRange(source.MaximumRead, 1, CabLzxEncoder.UnitFrames * CabFormat.FrameBytes);
        Assert.Equal(6, frames.Count);
        Assert.All(frames.Take(5), frame => Assert.Equal(CabFormat.FrameBytes, frame.Plain));
        Assert.Equal(123, frames[^1].Plain);
        Assert.All(frames, frame => Assert.InRange(frame.Payload.Length, 1, CabLzxEncoder.MaxFramePayload));
        DecodeAndCompare(frames, input, 21);
    }

    private static List<(byte[] Payload, int Plain)> Capture(byte[] input, int window, CabLzxLevel level,
        CabLzxEncoder? encoder = null)
    {
        var frames = new List<(byte[] Payload, int Plain)>();
        (encoder ?? new CabLzxEncoder()).Encode(window, level, new MemoryStream(input, writable: false),
            input.Length, (payload, plain) => frames.Add((payload.ToArray(), plain)),
            TestContext.Current.CancellationToken);
        return frames;
    }

    private static T Field<T>(CabLzxEncoder encoder, string name) where T : class =>
        Assert.IsType<T>(typeof(CabLzxEncoder).GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(encoder));

    private static void RoundTripWithParser(byte[] input, int window, CabLzxLevel level,
        CabLzxParse parse, CabLzxEncoder? encoder = null)
    {
        encoder ??= new CabLzxEncoder();
        encoder.Parse = parse;
        DecodeAndCompare(Capture(input, window, level, encoder), input, window);
    }

    private sealed class ReadAuditStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        internal int MaximumRead { get; private set; }
        public override int Read(Span<byte> buffer)
        {
            MaximumRead = Math.Max(MaximumRead, buffer.Length);
            return base.Read(buffer);
        }
    }
}
