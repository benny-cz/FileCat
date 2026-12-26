using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Core.Archives;

// Test-only, portable structured replay. The Linux libFuzzer driver remains the
// coverage-guided lane; this adds bounded CPU-time and state-parser replay on RIDs
// where that native driver has not been qualified.
internal static class StructuredMutation
{
    private static readonly string[] Targets =
    [
        "tar-strict", "sevenzip-strict", "rar5-strict", "sevenzip-password", "rar5-password",
        "gzip-strict", "bzip2-strict", "zstd-strict", "session-record", "capture-record",
        "save-copy-intent", "save-copy-receipt", "journal-record", "journal-state", "manifest-member",
        "worker-frames", "verify-output", "create-inputs", "update-changes", "stream-faults", "member-keys", "repeated-cancel",
        "standalone-streams", "zip-archives", "publication-races", "sevenzip-writer", "rar5-writer",
        "cab-header", "cab-reader", "cab-set", "cab-mszip-decoder", "cab-lzx-decoder",
        "cab-lzx-tokens", "cab-test", "cab-inspector", "authenticode-signature",
        "pe-cabinet-locator", "cfb-msi", "cab-host-reader", "cab-trust-answer",
        "cab-strict-catalog", "cab-lzx-roundtrip", "cab-mszip-roundtrip", "cab-writer", "cab-plan-assessment"
    ];

    internal static int Run(string target, string seedDirectory, string secondsText, string randomSeedText, string reportPath)
    {
        if (!Targets.Contains(target, StringComparer.Ordinal) ||
            !int.TryParse(secondsText, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) ||
            seconds is < 1 or > 86400 ||
            !int.TryParse(randomSeedText, NumberStyles.None, CultureInfo.InvariantCulture, out int randomSeed))
            throw new ArgumentException("Choose a known target, 1..86400 seconds, and an unsigned 32-bit seed.");
        string directory = Path.GetFullPath(seedDirectory);
        string report = Path.GetFullPath(reportPath);
        if (!Directory.Exists(directory) || !Directory.Exists(Path.GetDirectoryName(report)) ||
            File.Exists(report) || File.Exists(report + ".tmp"))
            throw new ArgumentException("The seed directory and fresh report parent must exist.");

        var files = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
            .Where(path => !Path.GetFileName(path).Equals("manifest.json", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        if (files.Length is < 1 or > 256 || Directory.EnumerateDirectories(directory).Any())
            throw new ArgumentException("The corpus must contain 1..256 ordinary seed files without child directories.");
        var corpus = new List<byte[]>();
        var inventory = new List<object>();
        long total = 0;
        foreach (string file in files)
        {
            var info = new FileInfo(file);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length is < 1 or > 1048576 ||
                (total += info.Length) > 16 * 1048576)
                throw new ArgumentException("The seed corpus exceeds its file, link, or total budget.");
            byte[] bytes = File.ReadAllBytes(file);
            if (bytes.Length != info.Length) throw new IOException("A seed changed during the bounded read.");
            corpus.Add(bytes);
            inventory.Add(new { name = Path.GetFileName(file), bytes = bytes.Length,
                sha256 = Convert.ToHexString(SHA256.HashData(bytes)) });
        }
        if (target.EndsWith("-strict", StringComparison.Ordinal) || target.EndsWith("-password", StringComparison.Ordinal))
            Format.Bind(target);

        using var process = Process.GetCurrentProcess();
        TimeSpan initialCpu = process.TotalProcessorTime;
        var timer = Stopwatch.StartNew();
        var random = new Random(randomSeed);
        long calls = 0, accepted = 0, refused = 0;
        long maxPrivateBytes = 0;
        bool finished = false;
        string? failure = null;
        // Live managed heap after each published interval: growth across executions is a leak finding (FZ12).
        var heap = new List<object>(); TimeSpan published = TimeSpan.Zero;
        void Publish()
        {
            process.Refresh();
            maxPrivateBytes = Math.Max(maxPrivateBytes, process.PrivateMemorySize64);
            published = timer.Elapsed;
            if (heap.Count == 256) heap.RemoveAt(128);
            heap.Add(new { calls, seconds = Math.Round(timer.Elapsed.TotalSeconds, 1), live_bytes = GC.GetTotalMemory(true),
                committed_bytes = GC.GetGCMemoryInfo().TotalCommittedBytes });
            var value = new { target, random_seed = randomSeed, requested_wall_seconds = seconds,
                elapsed_wall_seconds = timer.Elapsed.TotalSeconds,
                process_cpu_seconds = (process.TotalProcessorTime - initialCpu).TotalSeconds,
                calls, accepted, refused, max_private_bytes = maxPrivateBytes, oracle_skipped = Stats.OracleSkipped,
                reach = Stats.Reach,
                managed_heap = heap, seed_inventory = inventory, complete = finished, failure };
            File.WriteAllText(report + ".tmp", JsonSerializer.Serialize(value));
            // On Windows a scanner (Defender's real-time protection on the test VM) may still hold the previous report open
            // for a moment; a replace that loses that race is retried instead of ending the lane as a harness failure.
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(report + ".tmp", report, true); break; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException && attempt < 20) { Thread.Sleep(25 * attempt); }
            }
        }
        try
        {
            foreach (byte[] seed in corpus)
            {
                if (Exercise(target, seed)) accepted++; else refused++;
                calls++;
            }
            Publish();
            while (timer.Elapsed.TotalSeconds < seconds)
            {
                byte[] input = Mutate(corpus[random.Next(corpus.Count)], random);
                try
                {
                    if (Exercise(target, input)) accepted++; else refused++;
                }
                catch
                {
                    string reproducer = report + ".failure.bin";
                    File.WriteAllBytes(reproducer, input);
                    throw;
                }
                calls++;
                // Fast targets publish at a 4,096-call boundary at most once a second (each publish takes a full collection
                // for the heap sample and replaces the report file); slow ones every 15 seconds.
                if (timer.Elapsed - published > TimeSpan.FromSeconds((calls & 4095) == 0 ? 1 : 15)) Publish();
            }
            finished = true;
            Publish();
            Console.WriteLine(JsonSerializer.Serialize(new { target, calls, accepted, refused,
                cpu_seconds = (process.TotalProcessorTime - initialCpu).TotalSeconds }));
            return 0;
        }
        catch (Exception error)
        {
            failure = error.ToString();
            Publish();
            throw;
        }
    }

    /// <summary>
    /// Cross-RID regression replay: every file of one target's corpus (a native campaign's final corpus and its seeds) runs
    /// once in this process. Typed refusals count as refused; any other exception is a failure with its file, type and
    /// message. Exit status 1 when anything failed.
    /// </summary>
    internal static int ReplayCorpus(string target, string corpusDirectory, string reportPath)
    {
        if (!Targets.Contains(target, StringComparer.Ordinal)) throw new ArgumentException("Choose a known target.");
        string directory = Path.GetFullPath(corpusDirectory), report = Path.GetFullPath(reportPath);
        if (!Directory.Exists(directory) || !Directory.Exists(Path.GetDirectoryName(report)) || File.Exists(report))
            throw new ArgumentException("The corpus directory and a fresh report path's parent must exist.");
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).ToArray();
        if (files.Length is < 1 or > 200_000) throw new ArgumentException("The corpus must hold 1..200,000 files.");
        if (target.EndsWith("-strict", StringComparison.Ordinal) || target.EndsWith("-password", StringComparison.Ordinal))
            Format.Bind(target);
        using var process = Process.GetCurrentProcess();
        TimeSpan initialCpu = process.TotalProcessorTime; var timer = Stopwatch.StartNew();
        long accepted = 0, refused = 0, bytes = 0; var failures = new List<object>();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in files)
        {
            var info = new FileInfo(file);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 1048576)
                throw new ArgumentException("A corpus entry is a link or exceeds 1 MiB: " + Path.GetFileName(file));
            byte[] input = File.ReadAllBytes(file); bytes += input.Length;
            digest.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(file) + "\n")); digest.AppendData(SHA256.HashData(input));
            try { if (Exercise(target, input)) accepted++; else refused++; }
            catch (Exception error) when (failures.Count < 64)
            { failures.Add(new { file = Path.GetFileName(file), type = error.GetType().FullName, message = error.Message }); }
        }
        long liveAfter = GC.GetTotalMemory(true); var gcInfo = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var value = new { target, files = files.Length, bytes, corpus_sha256 = Convert.ToHexString(digest.GetHashAndReset()),
            accepted, refused, failures, live_bytes_after = liveAfter, committed_bytes_after = gcInfo.TotalCommittedBytes,
            reach = Stats.Reach,
            generation_bytes_after = gcInfo.GenerationInfo.ToArray().Select(g => g.SizeAfterBytes).ToArray(),
            os = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier,
            elapsed_wall_seconds = timer.Elapsed.TotalSeconds, process_cpu_seconds = (process.TotalProcessorTime - initialCpu).TotalSeconds };
        File.WriteAllText(report, JsonSerializer.Serialize(value));
        Console.WriteLine(JsonSerializer.Serialize(new { target, files = files.Length, accepted, refused, failed = failures.Count }));
        return failures.Count == 0 ? 0 : 1;
    }

    private static bool Exercise(string target, byte[] input)
    {
        Heap.Settle();
        try
        {
            return target switch
            {
                "session-record" => Session.Exercise(input),
                "capture-record" => Capture.Exercise(input),
                "save-copy-intent" => Intent.Exercise(input),
                "save-copy-receipt" => Receipt.Exercise(input),
                "journal-record" => Journal.Exercise(input),
                "journal-state" => JournalState.Exercise(input),
                "manifest-member" => ManifestMember.Exercise(input),
                "worker-frames" => WorkerFrames.Exercise(input),
                "verify-output" => VerifyOutput.Exercise(input),
                "create-inputs" => CreateInputs.Exercise(input),
                "update-changes" => UpdateChanges.Exercise(input),
                "stream-faults" => StreamFaults.Exercise(input),
                "member-keys" => MemberKeys.Exercise(input),
                "repeated-cancel" => RepeatedCancellation.Exercise(input),
                "standalone-streams" => StandaloneStreams.Exercise(input),
                "zip-archives" => ZipArchives.Exercise(input),
                "publication-races" => PublicationRaces.Exercise(input),
                "sevenzip-writer" => ContainerWriters.Exercise(input, rar: false),
                "rar5-writer" => ContainerWriters.Exercise(input, rar: true),
                "cab-header" or "cab-reader" or "cab-set" or "cab-mszip-decoder" or "cab-lzx-decoder" or
                    "cab-lzx-tokens" or "cab-test" or "cab-inspector" or "authenticode-signature" => CabReadTargets.Exercise(target, input),
                "pe-cabinet-locator" or "cfb-msi" or "cab-host-reader" => CabEmbeddedTargets.Exercise(target, input),
                "cab-trust-answer" => CabSignatureTargets.Exercise(input),
                "cab-strict-catalog" or "cab-lzx-roundtrip" or "cab-mszip-roundtrip" or "cab-writer" or "cab-plan-assessment" => CabWriteTargets.Exercise(target, input),
                "tar-strict" or "sevenzip-strict" or "rar5-strict" or "sevenzip-password" or "rar5-password" or
                    "gzip-strict" or "bzip2-strict" or "zstd-strict" => Format.Exercise(input, target),
                _ => throw new ArgumentException("Unknown structured fuzz target.")
            };
        }
        catch (ArchiveWriteException) { return false; }
    }

    private static byte[] Mutate(byte[] seed, Random random)
    {
        byte[] value = (byte[])seed.Clone();
        int offset = random.Next(value.Length);
        switch (random.Next(8))
        {
            case 0: value[offset] ^= (byte)(1 << random.Next(8)); break;
            case 1: value[offset] = (byte)(random.Next(2) == 0 ? 0 : 255); break;
            case 2: value = value[..(offset + 1)]; break;
            case 3:
                if (value.Length < 1048576)
                    value = [.. value.AsSpan(0, offset), (byte)random.Next(256), .. value.AsSpan(offset)];
                break;
            case 4:
                if (value.Length > 1) value = [.. value.AsSpan(0, offset), .. value.AsSpan(offset + 1)];
                break;
            case 5:
                if (value.Length <= 1048576 - Math.Min(16, value.Length - offset))
                {
                    int length = Math.Min(16, value.Length - offset);
                    value = [.. value.AsSpan(0, offset), .. value.AsSpan(offset, length), .. value.AsSpan(offset)];
                }
                break;
            case 6:
                for (int index = offset; index < Math.Min(value.Length, offset + 8); index++)
                    value[index] = (byte)(random.Next(2) == 0 ? 0 : 255);
                break;
            default:
                int count = Math.Min(random.Next(1, 9), value.Length - offset);
                random.NextBytes(value.AsSpan(offset, count));
                break;
        }
        return value;
    }
}
