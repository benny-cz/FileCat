using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;

namespace FileCat.Core.Tests;

/// <summary>Opt-in, per-machine CPU checks for the CAB worker allowances in WP-W10-M1.</summary>
[Collection(ArchiveWorkerIntegrationCollection.Name)]
public sealed class CabBudgetMeasurementTests
{
    private sealed record Item(string Id, string File, long Bytes, string Sha256, string Path);

    [Theory]
    [InlineData(15)]
    [InlineData(21)]
    public void The_strict_catalog_needs_at_most_half_its_allowance(int window)
    {
        Item[] items = Corpus();
        using var scratch = new TempDir();
        string cabinet = Path.Combine(scratch.Path, $"solid-{window}.cab");
        WriteCab(cabinet, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, 3), items);
        using var source = File.OpenRead(cabinet);
        string revision = Convert.ToHexString(SHA256.HashData(source));
        source.Position = 0;
        TimeSpan before = Process.GetCurrentProcess().TotalProcessorTime;
        var catalog = StrictCabCatalog.Read(source, revision, TestContext.Current.CancellationToken);
        double seconds = (Process.GetCurrentProcess().TotalProcessorTime - before).TotalSeconds;
        double allowance = source.Length / (double)(1 << 20);
        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"CAB_STRICT_CPU window={window} compressedBytes={source.Length} members={catalog.Files.Count} processorSeconds={seconds:F6} halfAllowanceSeconds={allowance:F6}"));
        Assert.Equal(items.Length, catalog.Files.Count);
        Assert.True(seconds <= allowance,
            $"Strict CAB decoding at window {window} used {seconds:F6} CPU seconds; half its allowance is {allowance:F6}.");
    }

    [Theory]
    [InlineData("stored", "C1", 10)]
    [InlineData("stored", "C3", 10)]
    [InlineData("mszip3", "C1", 10)]
    [InlineData("mszip3", "C3", 10)]
    [InlineData("lzx2", "C1", 15)]
    [InlineData("lzx2", "C3", 15)]
    [InlineData("lzx3", "C1", 30)]
    [InlineData("lzx3", "C3", 30)]
    public void Encoding_needs_at_most_half_its_allowance(string method, string itemId, int tenthsOfSecondPerMiB)
    {
        Item item = Corpus().Single(candidate => candidate.Id == itemId);
        ArchiveWriteProfile profile = method switch
        {
            "stored" => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            "mszip3" => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 3),
            "lzx2" => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2),
            "lzx3" => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
        using var scratch = new TempDir();
        string cabinet = Path.Combine(scratch.Path, $"{method}-{itemId}.cab");
        TimeSpan before = Process.GetCurrentProcess().TotalProcessorTime;
        StageMeasurement stage = WriteCab(cabinet, profile, [item]);
        double seconds = (Process.GetCurrentProcess().TotalProcessorTime - before).TotalSeconds;
        double allowance = item.Bytes / (double)(1 << 20) * tenthsOfSecondPerMiB / 10;
        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"CAB_ENCODE_CPU method={method} item={itemId} inputBytes={item.Bytes} processorSeconds={seconds:F6} halfAllowanceSeconds={allowance:F6} maxNoWriteSeconds={stage.MaxNoWriteSeconds:F6} peakLiveHeapBytes={stage.PeakLiveHeapBytes} peakPrivateBytes={stage.PeakPrivateBytes}"));
        Assert.True(seconds <= allowance,
            $"{method} on {itemId} used {seconds:F6} CPU seconds; half its allowance is {allowance:F6}.");
        Assert.True(stage.MaxNoWriteSeconds < 30,
            $"{method} on {itemId} went {stage.MaxNoWriteSeconds:F6} seconds without an output write.");
    }

    [Fact]
    public void Every_LZX_tuning_has_a_protocol_write_within_thirty_seconds()
    {
        Item item = Corpus().Single(candidate => candidate.Id == "C3");
        using var scratch = new TempDir();
        for (int window = 15; window <= 21; window++)
        {
            foreach (int level in new[] { 2, 3 })
            {
                string cabinet = Path.Combine(scratch.Path, $"lzx-{window}-{level}.cab");
                StageMeasurement stage = WriteCab(cabinet,
                    ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, level), [item]);
                TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
                    $"CAB_PROGRESS window={window} level={level} inputBytes={item.Bytes} maxNoWriteSeconds={stage.MaxNoWriteSeconds:F6} peakLiveHeapBytes={stage.PeakLiveHeapBytes} peakPrivateBytes={stage.PeakPrivateBytes}"));
                Assert.True(stage.MaxNoWriteSeconds < 30,
                    $"LZX window {window}, level {level} went {stage.MaxNoWriteSeconds:F6} seconds without an output write.");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Maximum_member_count_stays_within_the_worker_memory_limits(bool maximumLengthNames)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FILECAT_CAB_CORPUS_DIR")))
            Assert.Skip("Set FILECAT_CAB_CORPUS_DIR for the WP-W10-M1 process measurement.");
        using var scratch = new TempDir();
        const int count = 65_535;
        string prefix = maximumLengthNames ? new string('a', 250) : "f";
        var additions = new ArchiveTransformAddition[count];
        var inputs = new ArchiveTransformInput[count];
        string emptySha = Convert.ToHexString(SHA256.HashData([]));
        var timestamp = new ArchiveTimestamp(new DateTimeOffset(2026, 1, 15, 12, 34, 56, TimeSpan.Zero)
            .ToUnixTimeSeconds(), 0);
        for (int i = 0; i < additions.Length; i++)
        {
            int id = i + 1;
            inputs[i] = new ArchiveTransformInput(id, 0, emptySha, timestamp,
                localOffsetMinutes: 0, dosAttributes: 0x20);
            additions[i] = new(prefix + i.ToString("D5", System.Globalization.CultureInfo.InvariantCulture),
                ArchiveMemberType.File, id);
        }
        string cabinet = Path.Combine(scratch.Path, maximumLengthNames ? "maximum-names.cab" : "short-names.cab");
        using var stage = new MeasuredStage(cabinet);
        var manifest = CabRewriteEngine.Rebuild(null, null, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            stage, [], additions, inputs, _ => new MemoryStream([], writable: false),
            TestContext.Current.CancellationToken);
        StageMeasurement sample = stage.Finish();
        Assert.Equal(count, manifest.Members.Count);
        stage.Position = 0;
        string revision = Convert.ToHexString(SHA256.HashData(stage));
        stage.Position = 0;
        var catalog = StrictCabCatalog.Read(stage, revision, TestContext.Current.CancellationToken);
        Assert.Equal(count, catalog.Files.Count);
        using var process = Process.GetCurrentProcess();
        long liveHeap = GC.GetTotalMemory(forceFullCollection: false);
        long processFootprint = CurrentProcessFootprint(process);
        long peakWorkingSet = process.PeakWorkingSet64;
        long workerProcessLimit = OperatingSystem.IsWindows() ? 1L << 30 : 768L << 20;
        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"CAB_MEMBER_MEMORY maximumLengthNames={maximumLengthNames} members={count} cabinetBytes={stage.Length} peakLiveHeapBytes={Math.Max(sample.PeakLiveHeapBytes, liveHeap)} peakProcessFootprintBytes={Math.Max(sample.PeakPrivateBytes, processFootprint)} peakWorkingSetBytes={peakWorkingSet} processLimitBytes={workerProcessLimit}"));
        Assert.True(Math.Max(sample.PeakPrivateBytes, processFootprint) > 0,
            "The platform did not provide a process-footprint measurement.");
        Assert.True(Math.Max(sample.PeakPrivateBytes, processFootprint) < workerProcessLimit,
            $"The {count}-member CAB exceeded the platform worker memory limit.");
        if (!OperatingSystem.IsWindows())
            Assert.True(Math.Max(sample.PeakLiveHeapBytes, liveHeap) < (384L << 20),
                $"The {count}-member CAB exceeded the Unix worker managed-heap limit.");
    }

    private sealed record StageMeasurement(double MaxNoWriteSeconds, long PeakLiveHeapBytes, long PeakPrivateBytes);

    private sealed class MeasuredStage(string path) : FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)
    {
        private long lastWrite = Stopwatch.GetTimestamp();
        private double maxNoWriteSeconds;
        private long peakLiveHeapBytes;
        private long peakPrivateBytes;
        private int writes;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(buffer);
            Sample();
        }

        public override void Write(byte[] array, int offset, int count)
        {
            base.Write(array, offset, count);
            Sample();
        }

        internal StageMeasurement Finish()
        {
            Sample(forceMemorySample: true);
            return new(maxNoWriteSeconds, peakLiveHeapBytes, peakPrivateBytes);
        }

        private void Sample(bool forceMemorySample = false)
        {
            long now = Stopwatch.GetTimestamp();
            maxNoWriteSeconds = Math.Max(maxNoWriteSeconds, Stopwatch.GetElapsedTime(lastWrite, now).TotalSeconds);
            lastWrite = now;
            if (!forceMemorySample && (++writes & 15) != 0) return;
            peakLiveHeapBytes = Math.Max(peakLiveHeapBytes, GC.GetTotalMemory(forceFullCollection: false));
            using var process = Process.GetCurrentProcess();
            long footprint = CurrentProcessFootprint(process, forceMemorySample || (writes & 1023) == 0);
            if (footprint > 0) peakPrivateBytes = Math.Max(peakPrivateBytes, footprint);
        }
    }

    private static long CurrentProcessFootprint(Process process, bool allowSlowFallback = true)
    {
        long privateBytes = process.PrivateMemorySize64;
        if (privateBytes > 0) return privateBytes;
        long workingSet = process.WorkingSet64;
        if (workingSet > 0) return workingSet;
        if (!allowSlowFallback || !OperatingSystem.IsMacOS()) return 0;
        using var ps = Process.Start(new ProcessStartInfo("ps")
        {
            ArgumentList = { "-o", "rss=", "-p", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            RedirectStandardOutput = true,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("Could not measure the macOS process footprint.");
        string output = ps.StandardOutput.ReadToEnd().Trim();
        ps.WaitForExit();
        return ps.ExitCode == 0 && long.TryParse(output, out long kib) ? checked(kib * 1024) : 0;
    }

    private static StageMeasurement WriteCab(string path, ArchiveWriteProfile profile, Item[] items)
    {
        var timestamp = new ArchiveTimestamp(new DateTimeOffset(2026, 1, 15, 12, 34, 56, TimeSpan.Zero)
            .ToUnixTimeSeconds(), 0);
        ArchiveTransformInput[] inputs = items.Select((item, index) =>
            new ArchiveTransformInput(index + 1, item.Bytes, item.Sha256.ToUpperInvariant(), timestamp,
                localOffsetMinutes: 0, dosAttributes: 0x20)).ToArray();
        ArchiveTransformAddition[] additions = items.Select((item, index) =>
            new ArchiveTransformAddition(item.File, ArchiveMemberType.File, index + 1)).ToArray();
        using var stage = new MeasuredStage(path);
        CabRewriteEngine.Rebuild(null, null, profile, stage, [], additions, inputs,
            id => File.OpenRead(items[id - 1].Path), TestContext.Current.CancellationToken);
        StageMeasurement measurement = stage.Finish();
        stage.Flush(flushToDisk: true);
        return measurement;
    }

    private static Item[] Corpus()
    {
        string? directory = Environment.GetEnvironmentVariable("FILECAT_CAB_CORPUS_DIR");
        if (string.IsNullOrWhiteSpace(directory))
            Assert.Skip("Set FILECAT_CAB_CORPUS_DIR to the frozen six-item CAB corpus for WP-W10-M1.");
        string root = directory!;
        var checkout = new DirectoryInfo(AppContext.BaseDirectory);
        while (checkout is not null && !File.Exists(Path.Combine(checkout.FullName, "FileCat.slnx")))
            checkout = checkout.Parent;
        if (checkout is null) throw new FileNotFoundException("The CAB corpus record needs the source checkout.");
        string record = Path.Combine(checkout.FullName, "docs", "validation", "cab-archive", "CORPUS.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(record));
        var items = document.RootElement.GetProperty("items").EnumerateArray().Select(element =>
        {
            string name = element.GetProperty("file").GetString()!;
            return new Item(element.GetProperty("id").GetString()!, name,
                element.GetProperty("bytes").GetInt64(), element.GetProperty("sha256").GetString()!,
                Path.Combine(root, name));
        }).ToArray();
        Assert.Equal(new[] { "C1", "C2", "C3", "C4", "C5", "C6" }, items.Select(item => item.Id));
        foreach (Item item in items)
        {
            var file = new FileInfo(item.Path);
            Assert.Equal(item.Bytes, file.Length);
            using var input = file.OpenRead();
            Assert.Equal(item.Sha256, Convert.ToHexStringLower(SHA256.HashData(input)));
        }
        return items;
    }
}
