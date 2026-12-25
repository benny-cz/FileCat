using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabLzxEncoderTests
{
    [Fact]
    public void Parameters_have_the_recorded_values()
    {
        Assert.Equal(4, CabLzxEncoder.UnitFrames);
        Assert.Equal(16, CabLzxEncoder.BlockUnits);
        Assert.Equal(32, CabLzxEncoder.CacheEntries);
        Assert.Equal(CabLzxEncoder.CacheEntries, CabLzxMatchFinder.CacheEntries);
        Assert.Equal(18, CabLzxEncoder.HashBits);
        Assert.Equal(8, CabLzxEncoder.DefaultLiteralBits);
        Assert.Equal(10, CabLzxEncoder.DefaultMatchBits);
        Assert.Equal(7, CabLzxEncoder.DefaultLengthBits);
        Assert.Equal(4096, CabLzxEncoder.CancelEveryCalls);
        Assert.Equal(12_000_000u, CabLzxEncoder.E8Size);
        Assert.Equal(48, CabLzxEncoder.Depth(CabLzxLevel.Normal));
        Assert.Equal(1024, CabLzxEncoder.Depth(CabLzxLevel.Best));
        Assert.Equal(2, CabLzxEncoder.Passes(CabLzxLevel.Normal));
        Assert.Equal(4, CabLzxEncoder.Passes(CabLzxLevel.Best));
        Assert.False(CabLzxEncoder.Extended(CabLzxLevel.Normal));
        Assert.True(CabLzxEncoder.Extended(CabLzxLevel.Best));
        Assert.Equal(8, Marshal.SizeOf(typeof(CabLzxEncoder)
            .GetNestedType("Token", BindingFlags.NonPublic)!));
        Assert.Contains(CabLzxEncoder.UnitFrames, new[] { 2, 4, 8 });
        Assert.InRange(CabLzxEncoder.BlockUnits, 4, 32);
        Assert.InRange(CabLzxMatchFinder.CacheEntries, 16, 32);
        Assert.InRange(CabLzxEncoder.UnitFrames * CabFormat.FrameBytes * CabLzxEncoder.BlockUnits,
            1, 2 * 1024 * 1024);
        Assert.InRange(CabLzxEncoder.NormalDepth, 16, 8192);
        Assert.InRange(CabLzxEncoder.BestDepth, 16, 8192);
        Assert.InRange(CabLzxEncoder.NormalPasses, 1, 8);
        Assert.InRange(CabLzxEncoder.BestPasses, 1, 8);
    }

    [Fact]
    public void Translation_checks_cancellation_inside_a_frame()
    {
        byte[] frame = new byte[CabFormat.FrameBytes];
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            CabLzxEncoder.Translate(frame, 0, 0, CabLzxEncoder.E8Size, source.Token));
    }

    [Fact]
    public void Memory_is_within_the_constant()
    {
        var encoder = new CabLzxEncoder();
        encoder.BeginFolder(21, CabLzxLevel.Best);
        byte[] unit = new byte[CabLzxEncoder.UnitFrames * CabFormat.FrameBytes];
        for (int i = 0; i < unit.Length; i++) unit[i] = (byte)(i % 31);
        // Hold an almost-full pending block, then count every array reachable from the encoder.
        for (int i = 0; i < CabLzxEncoder.BlockUnits - 1; i++)
            encoder.EncodeUnit(unit, static (_, _) => { }, TestContext.Current.CancellationToken);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        long bytes = 0;
        foreach (FieldInfo field in typeof(CabLzxEncoder).GetFields(BindingFlags.Instance |
            BindingFlags.Public | BindingFlags.NonPublic))
        {
            long contribution = CountArrays(field.GetValue(encoder), seen);
            bytes += contribution;
            if (contribution >= 1 << 20)
                TestContext.Current.TestOutputHelper?.WriteLine($"LZX {field.Name}: {contribution} bytes.");
        }
        foreach (Type type in new[] { typeof(CabLzxEncoder), typeof(CabLzxMatchFinder) })
            foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (field.FieldType.IsArray) bytes += CountArrays(field.GetValue(null), seen);
        TestContext.Current.TestOutputHelper?.WriteLine($"LZX retained arrays: {bytes} bytes; limit: {CabLzxEncoder.MaxMemoryBytes} bytes.");
        Assert.InRange(bytes, 1, CabLzxEncoder.MaxMemoryBytes);
        encoder.Finish(static (_, _) => { }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Encode_can_be_called_again_on_the_same_instance()
    {
        CabFixtureInputs.Input[] inputs = CabFixtureInputs.All();
        byte[] stepped = new byte[5 * CabFormat.FrameBytes + 113];
        for (int i = 0; i < stepped.Length; i++)
            stepped[i] = i % 8192 < 4096 ? (byte)(i % 251) : (byte)0;
        // Each call changes the window, the level and the input; the frame guard and a cost split act on the way.
        var calls = new (int Window, CabLzxLevel Level, CabLzxParse Parse, byte[] Input)[]
        {
            (21, CabLzxLevel.Best, CabLzxParse.Optimal, stepped),
            (15, CabLzxLevel.Normal, CabLzxParse.Optimal, inputs[1].Bytes),
            (18, CabLzxLevel.Normal, CabLzxParse.Literals, FrameGuardInput()),
            (21, CabLzxLevel.Normal, CabLzxParse.Optimal, CabFixtureInputs.Random(70_001)),
            (15, CabLzxLevel.Best, CabLzxParse.Optimal, inputs[6].Bytes),
            (17, CabLzxLevel.Normal, CabLzxParse.Literals, CostSplitInput()),
            (16, CabLzxLevel.Best, CabLzxParse.Greedy, inputs[3].Bytes),
            (20, CabLzxLevel.Normal, CabLzxParse.Optimal, inputs[4].Bytes),
        };
        var reused = new CabLzxEncoder();
        int guards = 0, splits = 0;
        foreach (var (window, level, parse, input) in calls)
        {
            var fresh = new CabLzxEncoder { Parse = parse };
            reused.Parse = parse;
            byte[] expected = Encoded(fresh, window, level, input);
            Assert.Equal(expected, Encoded(reused, window, level, input));
            Assert.Equal(fresh.FrameGuardCount, reused.FrameGuardCount);
            Assert.Equal(fresh.CostSplitCount, reused.CostSplitCount);
            guards += reused.FrameGuardCount;
            splits += reused.CostSplitCount;
        }
        Assert.True(guards > 0 && splits > 0, $"Guards {guards}, splits {splits}.");

        static byte[] Encoded(CabLzxEncoder encoder, int window, CabLzxLevel level, byte[] input)
        {
            using var source = new MemoryStream(input, writable: false);
            using var output = new MemoryStream();
            encoder.Encode(window, level, source, input.Length, (payload, cbUncomp) =>
            {
                Span<byte> length = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(length, cbUncomp);
                output.Write(length);
                output.Write(payload.Span);
            }, TestContext.Current.CancellationToken);
            return output.ToArray();
        }
    }

    /// <summary>The input of the frame-guard test of CODECS.md §5.9: one four-frame unit.</summary>
    internal static byte[] FrameGuardInput()
    {
        byte[] input = new byte[4 * CabFormat.FrameBytes];
        for (int i = 0; i < CabFormat.FrameBytes; i++) input[i] = (byte)i;
        for (int i = CabFormat.FrameBytes; i < input.Length; i++) input[i] = (byte)((i & 1) == 0 ? 0x61 : 0x62);
        return input;
    }

    private static byte[] CostSplitInput()
    {
        int unitLength = CabLzxEncoder.UnitFrames * CabFormat.FrameBytes;
        byte[] input = new byte[3 * unitLength];
        for (int i = 0; i < input.Length; i++)
            input[i] = (byte)((i / unitLength == 0 ? 0 : 32) + i % 16);
        return input;
    }

    [Fact]
    public void Encode_reuses_constructor_storage_after_warmup()
    {
        byte[] input = new byte[7 * CabFormat.FrameBytes + 17];
        new Random(0x5142).NextBytes(input);
        for (int i = CabFormat.FrameBytes; i < 5 * CabFormat.FrameBytes; i++)
            input[i] = (byte)(i % 37);
        using var source = new MemoryStream(input, writable: false);
        var encoder = new CabLzxEncoder();
        CancellationToken ct = TestContext.Current.CancellationToken;
        Action<ReadOnlyMemory<byte>, int> discard = static (_, _) => { };
        foreach ((int window, CabLzxLevel level) in new[]
        {
            (15, CabLzxLevel.Normal), (21, CabLzxLevel.Best),
        })
        {
            source.Position = 0;
            encoder.Encode(window, level, source, input.Length, discard, ct);
            Assert.Equal(0, LeastAllocated(() =>
            {
                source.Position = 0;
                encoder.Encode(window, level, source, input.Length, discard, ct);
            }));
        }
    }

    // An encode after warm-up must allocate nothing. Once, in the full parallel Core run on a loaded Windows CI host,
    // such an encode counted 5,504 bytes on its thread that no isolated, unoptimized (DOTNET_JITMinOpts=1) or
    // GC-stressed run reproduced, as a principal-comparison test once counted 656 (2026-11-17 record). The encoder's
    // own allocations repeat in every identical encode, so the least count of up to three is the encoder's.
    private static long LeastAllocated(Action encode)
    {
        long least = long.MaxValue;
        for (int attempt = 0; attempt < 3 && least != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            encode();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }

    private static byte[]? allocationSink;

    [Fact]
    public void The_least_of_three_allocation_counts_still_sees_an_allocation_in_every_call()
    {
        Assert.Equal(0, LeastAllocated(static () => { }));
        Assert.InRange(LeastAllocated(static () => allocationSink = new byte[64]), 64, 1024);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Encode_reuses_storage_through_a_frame_guard_or_cost_split(bool split)
    {
        int frameBytes = CabFormat.FrameBytes;
        int unitFrames = split ? CabLzxEncoder.UnitFrames : 4;
        byte[] input = split ? new byte[3 * unitFrames * frameBytes]
            : new byte[unitFrames * frameBytes];
        if (split)
            for (int i = 0; i < input.Length; i++)
                input[i] = (byte)((i / (unitFrames * frameBytes) == 0 ? 0 : 32) + i % 16);
        else
        {
            for (int i = 0; i < frameBytes; i++) input[i] = (byte)i;
            for (int i = frameBytes; i < input.Length; i++)
                input[i] = (byte)((i & 1) == 0 ? 'a' : 'b');
        }
        using var source = new MemoryStream(input, writable: false);
        var encoder = new CabLzxEncoder(unitFrames: unitFrames) { Parse = CabLzxParse.Literals };
        CancellationToken ct = TestContext.Current.CancellationToken;
        Action<ReadOnlyMemory<byte>, int> discard = static (_, _) => { };
        encoder.Encode(21, CabLzxLevel.Normal, source, input.Length, discard, ct);
        Assert.Equal(0, LeastAllocated(() =>
        {
            source.Position = 0;
            encoder.Encode(21, CabLzxLevel.Normal, source, input.Length, discard, ct);
        }));
        if (split) Assert.True(encoder.CostSplitCount > 0);
        else Assert.Equal(1, encoder.FrameGuardCount);
    }

    private static long CountArrays(object? value, HashSet<object> seen)
    {
        if (value is null) return 0;
        var pending = new Stack<object>();
        pending.Push(value);
        long bytes = 0;
        while (pending.TryPop(out object? next))
        {
            // The encoder's value-type slices point into arrays held by its reference fields.
            // Reflecting into boxed runtime structs can follow unrelated process state.
            if (next is string || next.GetType().IsValueType || !seen.Add(next)) continue;
            if (next is Array array)
            {
                Type element = array.GetType().GetElementType()!;
                bytes += element.IsPrimitive ? Buffer.ByteLength(array) :
                    array.LongLength * (element.IsValueType ? ManagedSizeOf(element) : IntPtr.Size);
                if (!element.IsValueType)
                    foreach (object? member in array)
                        if (member is not null) pending.Push(member);
                continue;
            }
            for (Type? type = next.GetType(); type is not null; type = type.BaseType)
                foreach (FieldInfo field in type.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance |
                    BindingFlags.Public | BindingFlags.NonPublic))
                    if (!field.FieldType.IsPrimitive && !field.FieldType.IsEnum && field.FieldType != typeof(string) &&
                        field.GetValue(next) is { } member)
                        pending.Push(member);
        }
        return bytes;
    }

    private static int ManagedSizeOf(Type type) => (int)typeof(CabLzxEncoderTests)
        .GetMethod(nameof(SizeOf), BindingFlags.NonPublic | BindingFlags.Static)!
        .MakeGenericMethod(type).Invoke(null, null)!;

    private static int SizeOf<T>() => Unsafe.SizeOf<T>();

    [Fact]
    public void Package_merge_matches_the_worked_length_vectors()
    {
        Assert.Equal([1, 3, 3, 3, 4, 4], CabLzxEncoder.Lengths([45, 13, 12, 16, 9, 5], 16));
        Assert.Equal([4, 4, 4, 4, 3, 3, 2, 2], CabLzxEncoder.Lengths([1, 1, 2, 3, 5, 8, 13, 21], 4));
        Assert.Equal([7, 7, 6, 5, 4, 3, 2, 1], CabLzxEncoder.Lengths([1, 1, 2, 3, 5, 8, 13, 21], 16));
        Assert.Equal([3, 3, 2, 2, 2], CabLzxEncoder.Lengths([3, 3, 3, 3, 3], 16));
        Assert.Equal([1, 1, 0, 0], CabLzxEncoder.Lengths([7, 0, 0, 0], 16));
        Assert.Equal([1, 1, 0, 0], CabLzxEncoder.Lengths([0, 0, 0, 0], 16));
    }

    [Fact]
    public void Constructor_owned_package_workspace_matches_the_reference_algorithm()
    {
        var encoder = new CabLzxEncoder();
        var random = new Random(0x4c5a);
        foreach (int symbols in new[] { 4, 8, 20, 249, 656 })
        {
            int limit = symbols == 8 ? 7 : 16;
            for (int sample = 0; sample < 25; sample++)
            {
                int[] counts = new int[symbols];
                for (int i = 0; i < counts.Length; i++)
                    counts[i] = sample % 5 == 0 ? 0 : random.Next(0, 17);
                Assert.Equal(CabLzxEncoder.Lengths(counts, limit),
                    encoder.WorkspaceLengthsForTest(counts, limit));
            }
        }
    }

    [Theory]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(21)]
    public void Raw_fallback_frames_round_trip_with_the_production_decoder(int window)
    {
        byte[] input = CabFixtureInputs.Lines(2 * CabFormat.FrameBytes + 3);
        input[3] = 0xe8;
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4), 1234);
        input[CabFormat.FrameBytes + 19] = 0xe8;
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(CabFormat.FrameBytes + 20), -100);
        var blocks = new List<(byte[] Payload, int Plain)>();
        new CabLzxEncoder().Encode(window, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => blocks.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(3, blocks.Count);
        var decoder = new CabLzxDecoder(window);
        using var result = new MemoryStream();
        foreach (var (payload, plain) in blocks)
        {
            byte[] frame = new byte[plain];
            decoder.DecodeBlock(payload, frame);
            result.Write(frame);
            Assert.InRange(payload.Length, 1, CabLzxEncoder.MaxFramePayload);
        }
        decoder.FinishFolder();
        Assert.Equal(input, result.ToArray());
    }

    [Fact]
    public void Literal_tree_is_used_when_it_beats_the_raw_fallback()
    {
        byte[] input = new byte[CabFormat.FrameBytes];
        byte[]? payload = null;
        new CabLzxEncoder().Encode(21, CabLzxLevel.Best, new MemoryStream(input, false), input.Length,
            (bytes, _) => payload = bytes.ToArray(), TestContext.Current.CancellationToken);
        Assert.NotNull(payload);
        Assert.True(payload.Length < input.Length / 4);
        byte[] result = new byte[input.Length];
        var decoder = new CabLzxDecoder(21);
        decoder.DecodeBlock(payload, result);
        decoder.FinishFolder();
        Assert.Equal(input, result);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Optimal_parser_encodes_long_repeats_more_tightly_than_literal_mode(int level)
    {
        byte[] input = new byte[CabFormat.FrameBytes];
        for (int i = 0; i < input.Length; i++) input[i] = (byte)(i % 17);
        byte[] Encode(CabLzxParse parse)
        {
            byte[]? payload = null;
            new CabLzxEncoder { Parse = parse }.Encode(21, (CabLzxLevel)level, new MemoryStream(input, false), input.Length,
                (bytes, _) => payload = bytes.ToArray(), TestContext.Current.CancellationToken);
            return payload!;
        }
        byte[] optimal = Encode(CabLzxParse.Optimal), literals = Encode(CabLzxParse.Literals);
        Assert.True(optimal.Length < literals.Length / 2, $"Optimal {optimal.Length}, literals {literals.Length}");
        byte[] output = new byte[input.Length];
        var decoder = new CabLzxDecoder(21);
        decoder.DecodeBlock(optimal, output);
        decoder.FinishFolder();
        Assert.Equal(input, output);
    }

    [Theory]
    [InlineData(15, 2)]
    [InlineData(18, 3)]
    [InlineData(21, 2)]
    public void Optimal_parser_round_trips_mixed_match_and_raw_frames(int window, int level)
    {
        byte[] input = new byte[3 * CabFormat.FrameBytes + 11];
        new Random(289).NextBytes(input.AsSpan(0, CabFormat.FrameBytes));
        input.AsSpan(0, CabFormat.FrameBytes).CopyTo(input.AsSpan(CabFormat.FrameBytes));
        for (int i = 2 * CabFormat.FrameBytes; i < input.Length; i++) input[i] = (byte)(i % 31);
        var frames = new List<(byte[] Payload, int Plain)>();
        new CabLzxEncoder().Encode(window, (CabLzxLevel)level, new MemoryStream(input, false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(4, frames.Count);
        var decoder = new CabLzxDecoder(window);
        using var output = new MemoryStream();
        foreach (var (payload, plain) in frames)
        {
            byte[] decoded = new byte[plain];
            decoder.DecodeBlock(payload, decoded);
            output.Write(decoded);
        }
        decoder.FinishFolder();
        Assert.Equal(input, output.ToArray());
    }

    [Fact]
    public void Four_frame_unit_shares_one_compressed_block()
    {
        byte[] input = new byte[4 * CabFormat.FrameBytes];
        for (int i = 0; i < input.Length; i++) input[i] = (byte)(i % 31);
        var frames = new List<(byte[] Payload, int Plain)>();
        new CabLzxEncoder(unitFrames: 4).Encode(21, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(4, frames.Count);
        Assert.True(frames[0].Payload.Length > frames[1].Payload.Length);
        var bits = new CabBitReader(frames[0].Payload, 0, words: true);
        Assert.Equal(1u, bits.Read(1));
        Assert.Equal(CabLzxEncoder.TranslationSize, bits.Read(32));
        Assert.Equal(1u, bits.Read(3));
        Assert.Equal((uint)input.Length, bits.Read(24));
        DecodeAndCompare(frames, input, 21);
    }

    [Fact]
    public void The_frame_guard_emits_the_unit_of_an_oversized_frame_uncompressed()
    {
        Assert.Equal(36_864, CabLzxEncoder.MaxFramePayload);
        byte[] input = FrameGuardInput();
        CancellationToken ct = TestContext.Current.CancellationToken;
        // CODECS.md §5.9: every byte is a literal, 49,280 each of 61 and 62 and 128 of each other value. One frequent
        // value gets a 1-bit code, the other a 2-bit code, 252 rare values 10 bits and two 9 bits.
        int mainCount = LzxEncodedStream.MainElements(21);
        int[] counts = new int[mainCount];
        foreach (byte value in input) counts[value]++;
        Assert.Equal(49_280, counts[0x61]);
        Assert.Equal(49_280, counts[0x62]);
        int[] rareValues = Enumerable.Range(0, 256).Where(value => value is not (0x61 or 0x62)).ToArray();
        Assert.All(rareValues, value => Assert.Equal(128, counts[value]));
        byte[] lengths = CabLzxEncoder.Lengths(counts, 16);
        Assert.Equal(new byte[] { 1, 2 }, new[] { lengths[0x61], lengths[0x62] }.Order());
        Assert.Equal(252, rareValues.Count(value => lengths[value] == 10));
        Assert.Equal(2, rareValues.Count(value => lengths[value] == 9));
        // The unit as a whole is cheaper compressed, so step 1 of §5.6 keeps it; its first frame alone needs more than
        // 40,000 bytes under those codes.
        var histogram = new UnitHistogram(counts, new int[249], new int[8], 0, input.Length);
        Assert.True(Bits(histogram, new byte[mainCount], new byte[249], out _, out _, out _) < 8L * input.Length + 139);
        long firstFrameBits = 0;
        foreach (byte value in input.AsSpan(0, CabFormat.FrameBytes)) firstFrameBits += lengths[value];
        Assert.True(firstFrameBits > 8L * 40_000, $"The first frame needs {firstFrameBits} bits.");
        // No E8 sequence of this input is translated, so the uncompressed block carries the input bytes.
        byte[] translated = input[..CabFormat.FrameBytes];
        CabLzxEncoder.Translate(translated, 0, 0, CabLzxEncoder.E8Size, ct);
        Assert.Equal(input[..CabFormat.FrameBytes], translated);

        var frames = new List<(byte[] Payload, int Plain)>();
        var encoder = new CabLzxEncoder(unitFrames: 4) { Parse = CabLzxParse.Literals };
        encoder.Encode(21, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), ct);
        Assert.Equal(1, encoder.FrameGuardCount);
        Assert.Equal(0, encoder.FrameGuardPrefixCount);
        Assert.Equal(4, frames.Count);
        Assert.All(frames, frame => Assert.Equal(CabFormat.FrameBytes, frame.Plain));
        Assert.All(frames, frame => Assert.InRange(frame.Payload.Length, 1, CabLzxEncoder.MaxFramePayload));
        // One uncompressed LZX block of four frames: stream header, block header and padding (8 bytes), R0 to R2 (12
        // bytes), then the data, which continues through the next three payloads.
        var block = Assert.Single(LzxEncodedStream.Blocks(frames));
        Assert.Equal((3, input.Length, 1u, 1u, 1u), (block.Type, block.Size, block.R0, block.R1, block.R2));
        Assert.Equal(input[..CabFormat.FrameBytes], frames[0].Payload[20..]);
        for (int frame = 1; frame < 4; frame++)
            Assert.Equal(input[(frame * CabFormat.FrameBytes)..((frame + 1) * CabFormat.FrameBytes)],
                frames[frame].Payload);
        Assert.Equal(input, LzxEncodedStream.Decode(frames, 21));

        // Control: text of the same length with the same parser stays compressed and the guard does not act.
        byte[] lines = CabFixtureInputs.Lines(input.Length);
        var controlFrames = new List<(byte[] Payload, int Plain)>();
        var control = new CabLzxEncoder(unitFrames: 4) { Parse = CabLzxParse.Literals };
        control.Encode(21, CabLzxLevel.Normal, new MemoryStream(lines, false), lines.Length,
            (payload, plain) => controlFrames.Add((payload.ToArray(), plain)), ct);
        Assert.Equal(0, control.FrameGuardCount);
        Assert.Equal(4, controlFrames.Count);
        Assert.All(LzxEncodedStream.Blocks(controlFrames), controlBlock => Assert.InRange(controlBlock.Type, 1, 2));
        Assert.All(controlFrames, frame => Assert.InRange(frame.Payload.Length, 1, CabLzxEncoder.MaxFramePayload));
        Assert.Equal(lines, LzxEncodedStream.Decode(controlFrames, 21));
    }

    [Fact]
    public void Frame_guard_keeps_the_full_block_codes_for_the_prefix()
    {
        byte[] input = new byte[8 * CabFormat.FrameBytes];
        for (int i = 0; i < input.Length; i++) input[i] = (byte)((i & 1) == 0 ? 'a' : 'b');
        for (int frame = 0; frame < 4; frame++)
            for (int i = 0; i < CabFormat.FrameBytes / 4; i++)
                input[frame * CabFormat.FrameBytes + i] = (byte)(i % 255);
        for (int i = 4 * CabFormat.FrameBytes; i < 5 * CabFormat.FrameBytes; i++) input[i] = (byte)i;
        var frames = new List<(byte[] Payload, int Plain)>();
        var encoder = new CabLzxEncoder(unitFrames: 4) { Parse = CabLzxParse.Literals };
        encoder.Encode(21, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(1, encoder.FrameGuardCount);
        Assert.Equal(1, encoder.FrameGuardPrefixCount);
        Assert.Equal(8, frames.Count);
        Assert.All(frames, frame => Assert.InRange(frame.Payload.Length, 1, CabLzxEncoder.MaxFramePayload));
        var bits = new CabBitReader(frames[0].Payload, 0, words: true);
        Assert.Equal(1u, bits.Read(1));
        Assert.Equal(CabLzxEncoder.TranslationSize, bits.Read(32));
        Assert.Contains(bits.Read(3), new uint[] { 1, 2 });
        Assert.Equal((uint)(4 * CabFormat.FrameBytes), bits.Read(24));
        var raw = new CabBitReader(frames[4].Payload, 0, words: true);
        Assert.Equal(3u, raw.Read(3));
        Assert.Equal((uint)(4 * CabFormat.FrameBytes), raw.Read(24));
        var solo = new List<byte[]>();
        new CabLzxEncoder(unitFrames: 4) { Parse = CabLzxParse.Literals }.Encode(21, CabLzxLevel.Normal,
            new MemoryStream(input, 0, 4 * CabFormat.FrameBytes, writable: false),
            4 * CabFormat.FrameBytes, (payload, _) => solo.Add(payload.ToArray()), TestContext.Current.CancellationToken);
        Assert.NotEqual(solo[0], frames[0].Payload);
        DecodeAndCompare(frames, input, 21);
        byte[] cabinet = new CabTestBuilder()
            .AddFolder(0x1503, frames.Select(frame => CabTestBuilder.Block.Raw(frame.Payload, frame.Plain)).ToArray())
            .AddFile("guard.bin", 0, 0, (uint)input.Length).Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, false),
            Convert.ToHexString(SHA256.HashData(cabinet)), TestContext.Current.CancellationToken);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(input)), Assert.Single(catalog.Files).Sha256);
    }

    [Fact]
    public void Adjacent_units_share_a_compressed_block()
    {
        byte[] input = new byte[8 * CabFormat.FrameBytes];
        for (int i = 0; i < input.Length; i++) input[i] = (byte)(i % 17);
        var frames = new List<(byte[] Payload, int Plain)>();
        new CabLzxEncoder().Encode(21, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(8, frames.Count);
        var bits = new CabBitReader(frames[0].Payload, 0, words: true);
        Assert.Equal(1u, bits.Read(1));
        Assert.Equal(CabLzxEncoder.TranslationSize, bits.Read(32));
        Assert.Contains(bits.Read(3), new uint[] { 1, 2 });
        Assert.Equal((uint)input.Length, bits.Read(24));
        DecodeAndCompare(frames, input, 21);
    }

    [Fact]
    public void A_cost_split_preserves_the_new_units_tokens_after_rebasing_the_arena()
    {
        int unitLength = CabLzxEncoder.UnitFrames * CabFormat.FrameBytes;
        byte[] input = new byte[3 * unitLength];
        for (int i = 0; i < input.Length; i++)
            input[i] = (byte)((i / unitLength == 0 ? 0 : 32) + i % 16);
        var frames = new List<(byte[] Payload, int Plain)>();
        var encoder = new CabLzxEncoder { Parse = CabLzxParse.Literals };
        encoder.Encode(21, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.True(encoder.CostSplitCount > 0, "The input must exercise the token arena rebase.");
        Assert.Equal(3 * CabLzxEncoder.UnitFrames, frames.Count);
        DecodeAndCompare(frames, input, 21);
    }

    [Fact]
    public void Raw_unit_between_compressed_units_keeps_repeat_history()
    {
        byte[] input = new byte[12 * CabFormat.FrameBytes];
        for (int i = 0; i < 4 * CabFormat.FrameBytes; i++) input[i] = (byte)(i % 17);
        new Random(773).NextBytes(input.AsSpan(4 * CabFormat.FrameBytes, 4 * CabFormat.FrameBytes));
        input.AsSpan(0, 4 * CabFormat.FrameBytes).CopyTo(input.AsSpan(8 * CabFormat.FrameBytes));
        var frames = new List<(byte[] Payload, int Plain)>();
        new CabLzxEncoder(unitFrames: 4).Encode(21, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => frames.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(12, frames.Count);
        Assert.Equal(4 * CabFormat.FrameBytes, frames.Skip(4).Take(4).Sum(frame => frame.Plain));
        DecodeAndCompare(frames, input, 21);
    }

    private static void DecodeAndCompare(List<(byte[] Payload, int Plain)> frames, byte[] input, int window)
    {
        var decoder = new CabLzxDecoder(window);
        using var output = new MemoryStream();
        foreach (var (payload, plain) in frames)
        {
            byte[] decoded = new byte[plain];
            decoder.DecodeBlock(payload, decoded);
            output.Write(decoded);
        }
        decoder.FinishFolder();
        Assert.Equal(input, output.ToArray());
    }

    [Fact]
    public void Match_finder_reports_verified_matches_within_a_frame()
    {
        var finder = new CabLzxMatchFinder(15, 48);
        byte[] frame = new byte[CabFormat.FrameBytes];
        finder.FindFrame(frame, TestContext.Current.CancellationToken);
        Assert.Contains(finder.MatchesAt(1).ToArray(), match => match.Length == 257 && match.Offset == 1);
        Assert.Empty(finder.MatchesAt(frame.Length - 1).ToArray());
        finder.FindFrame(frame, TestContext.Current.CancellationToken);
        Assert.Contains(finder.MatchesAt(0).ToArray(), match => match.Length == 257 && match.Offset == 3);
    }

    [Fact]
    public void Match_cache_keeps_earlier_frames_until_the_whole_unit_is_parsed()
    {
        var finder = new CabLzxMatchFinder(15, 48, unitFrames: 4);
        byte[] frame = new byte[CabFormat.FrameBytes];
        finder.BeginUnit();
        for (int i = 0; i < 4; i++)
            finder.FindUnitFrame(frame, TestContext.Current.CancellationToken);
        finder.SelectFrame(0, frame.Length);
        Assert.Contains(finder.MatchesAt(1).ToArray(), match => match.Length == 257 && match.Offset == 1);
        finder.SelectFrame(3 * frame.Length, frame.Length);
        Assert.Contains(finder.MatchesAt(0).ToArray(), match => match.Length == 257 && match.Offset == 3);
    }

    [Fact]
    public void Match_finder_compacts_before_a_unit_so_its_first_frame_remains_readable()
    {
        var finder = new CabLzxMatchFinder(15, 48);
        byte[] frame = new byte[CabFormat.FrameBytes];
        for (int unit = 0; unit < 3; unit++)
        {
            finder.BeginUnit();
            for (int i = 0; i < CabLzxEncoder.UnitFrames; i++)
                finder.FindUnitFrame(frame, TestContext.Current.CancellationToken);
            finder.SelectFrame(0, frame.Length);
            Assert.Equal(256, finder.RepeatLengthAt(1, 1, 256, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void Match_cache_has_ordered_in_bounds_verified_candidates()
    {
        byte[] input = new byte[8192];
        new Random(91).NextBytes(input);
        input.AsSpan(0, 2048).CopyTo(input.AsSpan(4096));
        for (int i = 6144; i < input.Length; i++) input[i] = (byte)(i % 7);
        var finder = new CabLzxMatchFinder(15, 48);
        for (int frame = 0; frame < 2; frame++)
        {
            int start = frame * 4096, end = start + 4096;
            finder.FindFrame(input.AsSpan(start, 4096), TestContext.Current.CancellationToken);
            for (int i = 0; i < 4096; i++)
            {
                int previousLength = 1;
                foreach (var match in finder.MatchesAt(i))
                {
                    Assert.InRange(match.Length, previousLength + 1, Math.Min(257, end - start - i));
                    Assert.InRange(match.Offset, 1, Math.Min((1 << 15) - 4, start + i));
                    Assert.True(input.AsSpan(start + i, match.Length)
                        .SequenceEqual(input.AsSpan(start + i - match.Offset, match.Length)));
                    previousLength = match.Length;
                }
            }
        }
    }

    [Theory]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(21)]
    public void Greedy_matches_round_trip_across_raw_and_compressed_frames(int window)
    {
        byte[] input = new byte[CabFormat.FrameBytes * 3 + 177];
        new Random(42).NextBytes(input.AsSpan(0, CabFormat.FrameBytes));
        input.AsSpan(0, CabFormat.FrameBytes).CopyTo(input.AsSpan(CabFormat.FrameBytes));
        for (int i = 2 * CabFormat.FrameBytes; i < input.Length; i++)
            input[i] = (byte)(i % 11);
        input[CabFormat.FrameBytes + 100] = 0xe8;
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(CabFormat.FrameBytes + 101), -42);
        var blocks = new List<(byte[] Payload, int Plain)>();
        var encoder = new CabLzxEncoder { Parse = CabLzxParse.Greedy };
        encoder.Encode(window, CabLzxLevel.Normal, new MemoryStream(input, false), input.Length,
            (payload, plain) => blocks.Add((payload.ToArray(), plain)), TestContext.Current.CancellationToken);
        Assert.Equal(4, blocks.Count);
        if (window > 15) Assert.True(blocks[1].Payload.Length < CabFormat.FrameBytes / 2);
        Assert.True(blocks[2].Payload.Length < CabFormat.FrameBytes / 2);
        var decoder = new CabLzxDecoder(window);
        using var result = new MemoryStream();
        foreach (var (payload, plain) in blocks)
        {
            byte[] frame = new byte[plain];
            decoder.DecodeBlock(payload, frame);
            result.Write(frame);
            Assert.InRange(payload.Length, 1, CabLzxEncoder.MaxFramePayload);
        }
        decoder.FinishFolder();
        Assert.Equal(input, result.ToArray());
    }
}
