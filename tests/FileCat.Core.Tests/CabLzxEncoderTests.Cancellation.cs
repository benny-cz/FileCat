using System.Diagnostics;
using System.Reflection;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabLzxEncoderTests
{
    [Fact]
    public async Task Cancellation_is_seen_during_match_search_and_parsing()
    {
        Assert.Equal(4_096, CabLzxEncoder.CancelEveryCalls);
        CancellationToken ct = TestContext.Current.CancellationToken;

        // A search that would visit more than 4,096 nodes by itself, at the largest depth of CODECS.md §5.10, sees
        // the cancellation: the observer never reports that position.
        byte[] deep = SearchRecords(chain: 5_000, walkers: 8);
        int[] visits = Visits(new CabLzxMatchFinder(21, 8_192), deep);
        int first = Array.FindIndex(visits, count => count > CabLzxEncoder.CancelEveryCalls);
        Assert.True(first > 0, "No search visits more than 4,096 nodes.");
        var finder = new CabLzxMatchFinder(21, 8_192);
        using (var source = new CancellationTokenSource())
        {
            int reported = -1;
            finder.SearchVisitObserver = (position, _, _) =>
            {
                reported = position;
                if (position == first - 1) source.Cancel();
            };
            Assert.Throws<OperationCanceledException>(() => finder.FindFrame(deep, source.Token));
            Assert.Equal(first - 1, reported);
        }

        // Through the encoder at Best, whose searches visit up to 1,024 nodes each: cancelled between two searches,
        // the encoder stops within 4,096 work items of the searches that follow.
        byte[] records = SearchRecords(chain: 1_100, walkers: 1_000);
        var control = new CabLzxEncoder();
        control.BeginFolder(21, CabLzxLevel.Best);
        var controlVisits = new List<int>();
        Field<CabLzxMatchFinder>(control, "finder").SearchVisitObserver = (_, count, _) => controlVisits.Add(count);
        control.EncodeUnit(records, static (_, _) => { }, ct);
        Assert.Equal(records.Length, controlVisits.Count);
        int cancelAt = 6 * 1_400;
        Assert.InRange(controlVisits.Skip(cancelAt + 1).Take(8).Max(), 500, CabLzxEncoder.Depth(CabLzxLevel.Best));
        // Without a check inside the searches, the rest of the frame would be far more work.
        Assert.True(controlVisits.Skip(cancelAt + 1).Sum(count => count + 1L) > 50L * CabLzxEncoder.CancelEveryCalls);
        var encoder = new CabLzxEncoder();
        encoder.BeginFolder(21, CabLzxLevel.Best);
        using (var source = new CancellationTokenSource())
        {
            long after = 0;
            bool cancelled = false;
            int position = 0;
            Field<CabLzxMatchFinder>(encoder, "finder").SearchVisitObserver = (_, count, _) =>
            {
                // A position's work is its outer step and one item per visited node.
                if (cancelled) after += 1 + count;
                Assert.Equal(controlVisits[position], count);
                if (position++ == cancelAt)
                {
                    cancelled = true;
                    source.Cancel();
                }
            };
            var error = Assert.Throws<OperationCanceledException>(() =>
                encoder.EncodeUnit(records, static (_, _) => { }, source.Token));
            Assert.Contains(nameof(CabLzxMatchFinder), error.StackTrace);
            Assert.InRange(after, 0, CabLzxEncoder.CancelEveryCalls - 1);
        }

        // Mid-pass. The parser calls nothing a test can observe, so another thread cancels while a pass of Best runs,
        // and the parse counts its relaxations and candidate visits (parseWork) to the check that throws.
        FieldInfo work = typeof(CabLzxEncoder).GetField("parseWork", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var parsed = new CabLzxEncoder();
        parsed.BeginFolder(21, CabLzxLevel.Best);
        // Four units of text, so that the passes run long enough for the other thread to catch one.
        byte[][] text = Enumerable.Range(0, 4)
            .Select(i => CabFixtureInputs.Lines(CabLzxEncoder.UnitFrames * CabFormat.FrameBytes, 0xC1UL + (ulong)i))
            .ToArray();
        using (var source = new CancellationTokenSource())
        {
            var encoding = Task.Factory.StartNew(() =>
                {
                    foreach (byte[] unit in text) parsed.EncodeUnit(unit, static (_, _) => { }, source.Token);
                },
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var clock = Stopwatch.StartNew();
            int seen;
            // Past the pass's first 32,769 items, which set up its steps, and away from a multiple of 4,096, so that a
            // read of the counter that lags the parse a little cannot fall before the last check.
            while (((seen = (int)work.GetValue(parsed)!) < 40_000 || (seen & 4_095) is < 1_024 or > 3_072) &&
                !encoding.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(60))
                Thread.SpinWait(16);
            source.Cancel();
            int atCancel = (int)work.GetValue(parsed)!;
            long relaxationsAtCancel = parsed.RelaxAttempts;
            var error = await Assert.ThrowsAsync<OperationCanceledException>(() => encoding);
            int atThrow = (int)work.GetValue(parsed)!;
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Parse work at cancel {atCancel}, at the throw {atThrow}; relaxations {relaxationsAtCancel} to {parsed.RelaxAttempts}.");
            Assert.True(relaxationsAtCancel > 0);
            Assert.Contains("ParseOptimalPass", error.StackTrace);
            Assert.InRange(atThrow - atCancel, 0, CabLzxEncoder.CancelEveryCalls);
        }
    }

    /// <summary>
    /// Six-byte records: "XYZ", a big-endian key and a filler byte. Rising keys from 0x8000 build a chain in the binary
    /// tree of the hash of "XYZ" (and of the filler's), at one node per record; every later key below them, rising
    /// too, walks that whole chain, up to the search depth.
    /// </summary>
    private static byte[] SearchRecords(int chain, int walkers)
    {
        byte[] bytes = new byte[6 * (chain + walkers)];
        for (int record = 0; record < chain + walkers; record++)
        {
            int key = record < chain ? 0x8000 + record : 1 + record - chain;
            "XYZ"u8.CopyTo(bytes.AsSpan(6 * record));
            bytes[6 * record + 3] = (byte)(key >> 8);
            bytes[6 * record + 4] = (byte)key;
            bytes[6 * record + 5] = (byte)'.';
        }
        return bytes;
    }

    private static int[] Visits(CabLzxMatchFinder finder, byte[] frame)
    {
        int[] visits = new int[frame.Length];
        finder.SearchVisitObserver = (position, count, _) => visits[position] = count;
        finder.FindFrame(frame, TestContext.Current.CancellationToken);
        return visits;
    }
}
