using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;

internal static class Program
{
    private sealed record Item(string Id, string File, long Bytes, string Sha256);
    private sealed record Result(string Layout, int Window, int Level, string[] Items,
        long ReferencePayload, long FileCatPayload, long ReferenceCabinet, long FileCatCabinet,
        double FileCatProcessorSeconds, long PeakWorkingSetBytes, double MaxIdleSeconds,
        double FindSeconds, double ParseSeconds, double CostSeconds, double EmitSeconds,
        long ExpandedPositions, long RelaxAttempts, long CandidateVisits, long FullLengthSteps);

    private static int Main(string[] args)
    {
        try
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i += 2)
                if (i + 1 >= args.Length || !options.TryAdd(args[i], args[i + 1]))
                    throw new ArgumentException("Use --corpus, --output, --record, --window, --level and --layout; --item is optional.");
            string corpus = Full(options, "--corpus"), output = Full(options, "--output");
            string record = Full(options, "--record");
            int window = int.Parse(Required(options, "--window"));
            int level = int.Parse(Required(options, "--level"));
            string layout = Required(options, "--layout");
            if (window is < 15 or > 21 || level is < 2 or > 3 || layout is not ("solid" or "per-file"))
                throw new ArgumentException("Window, level or layout is outside the planned matrix.");
            Item[] frozen = ReadRecord(record);
            bool synthetic = options.TryGetValue("--item", out string? one) && one is "zero" or "abc";
            Item[] items = synthetic ? [] : options.TryGetValue("--item", out one)
                ? [frozen.Single(item => item.Id == one)] : frozen;
            bool direct = options.TryGetValue("--direct", out string? flag) && flag == "1";
            if (direct && (synthetic || items.Length != 1 || layout != "per-file"))
                throw new ArgumentException("A direct run needs one frozen item in the per-file layout.");
            if (items.Length != frozen.Length && layout != "per-file")
                throw new ArgumentException("A one-item probe uses the per-file layout.");
            foreach (Item item in frozen)
            {
                string path = Path.Combine(corpus, item.File);
                if (new FileInfo(path).Length != item.Bytes ||
                    !Hash(path).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"The frozen corpus item {item.Id} changed.");
                File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            }
            CheckPinnedReference();
            if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
                throw new IOException("The output directory must be new or empty.");
            Directory.CreateDirectory(output);
            var results = new List<Result>();
            if (synthetic)
            {
                string speedCorpus = Path.Combine(output, "speed-input");
                Item speedItem = GenerateSpeedInput(speedCorpus, one!);
                results.Add(Measure([speedItem], speedCorpus, Path.Combine(output, speedItem.Id), window, level, layout));
            }
            else if (layout == "solid")
                results.Add(Measure(items, corpus, Path.Combine(output, "solid"), window, level, layout));
            else if (direct)
                results.Add(Measure(items, corpus, output, window, level, layout));
            else if (items.Length == frozen.Length)
                foreach (Item item in items)
                    results.Add(MeasureInChild(item, corpus, record, Path.Combine(output, item.Id), window, level));
            else
                foreach (Item item in items)
                    results.Add(Measure([item], corpus, Path.Combine(output, item.Id), window, level, layout));
            var report = new
            {
                Schema = "filecat-cab-lzx-benchmark/1", RecordSha256 = Hash(record),
                ReferenceMakecabSha256 = Hash(Path.Combine(Environment.SystemDirectory, "makecab.exe")),
                ReferenceCabinetSha256 = Hash(Path.Combine(Environment.SystemDirectory, "cabinet.dll")),
                Window = window, Level = level, Layout = layout,
                Scope = synthetic ? "synthetic-speed-input" :
                    items.Length == frozen.Length ? "owner-confirmed-six" : "one-item-probe",
                Results = results,
                ReferencePayloadSum = results.Sum(result => result.ReferencePayload),
                FileCatPayloadSum = results.Sum(result => result.FileCatPayload),
            };
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(output, "report.json"), json + Environment.NewLine);
            Console.WriteLine(json);
            return 0;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static Result MeasureInChild(Item item, string corpus, string record, string output, int window, int level)
    {
        // Each one-file cabinet is a separate worker-sized run. A process-wide
        // peak cannot be reset between items, so measuring six in one process
        // would charge later cabinets for earlier runtime heaps.
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true,
        };
        foreach (string argument in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "FileCat.CabLzxBenchmark.dll"),
            "--corpus", corpus, "--output", output, "--record", record,
            "--window", window.ToString(), "--level", level.ToString(),
            "--layout", "per-file", "--item", item.Id, "--direct", "1",
        }) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidDataException($"The one-file benchmark for {item.Id} failed: {stderr.Result} {stdout.Result}");
        using JsonDocument report = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "report.json")));
        return report.RootElement.GetProperty("Results")[0].Deserialize<Result>()
            ?? throw new InvalidDataException($"The one-file benchmark for {item.Id} returned no result.");
    }

    private static Item GenerateSpeedInput(string directory, string shape)
    {
        Directory.CreateDirectory(directory);
        string name = shape + ".bin";
        string path = Path.Combine(directory, name);
        byte[] chunk = new byte[64 * 1024];
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            for (int written = 0; written < 16 * 1024 * 1024; written += chunk.Length)
            {
                if (shape == "abc")
                    for (int i = 0; i < chunk.Length; i++) chunk[i] = (byte)('a' + (written + i) % 3);
                stream.Write(chunk);
            }
        }
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        return new Item(shape, name, 16 * 1024 * 1024, Hash(path));
    }

    private static Result Measure(Item[] items, string corpus, string output, int window, int level, string layout)
    {
        Directory.CreateDirectory(output);
        string reference = Path.Combine(output, "reference.cab");
        MakeCab(items, corpus, output, window);
        var referenceSource = new FileSource(reference);
        CabHeader sourceHeader = CabHeader.Read(referenceSource, 0, referenceSource.Length, CancellationToken.None);
        CheckShape(sourceHeader, items, window, referenceSource);
        long referencePayload = PayloadBytes(referenceSource, sourceHeader, items.Sum(item => item.Bytes));
        CheckContents(reference, items);

        string filecat = Path.Combine(output, "filecat.cab");
        double seconds, maxIdleSeconds = 0;
        TimeSpan before = Process.GetCurrentProcess().TotalProcessorTime;
        var encoder = new CabLzxEncoder();
        using (var stage = new FileStream(filecat, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            long lastActivity = Stopwatch.GetTimestamp();
            void Activity()
            {
                long now = Stopwatch.GetTimestamp();
                maxIdleSeconds = Math.Max(maxIdleSeconds, (now - lastActivity) / (double)Stopwatch.Frequency);
                lastActivity = now;
            }
            string emptyDigest = Convert.ToHexString(SHA256.HashData([]));
            var header = new CabOutputHeader(0, sourceHeader.SetId, sourceHeader.ICabinet, 0, 0, 0, emptyDigest);
            var folders = new[] { new CabOutputFolderEntry((ushort)((window << 8) | 3), -1,
                checked((int)((items.Sum(item => item.Bytes) + CabFormat.FrameBytes - 1) / CabFormat.FrameBytes))) };
            var files = sourceHeader.Files.Select(entry => new CabOutputEntry(entry.CbFile, entry.UoffFolderStart,
                entry.IFolder, entry.Date, entry.Time, entry.Attribs, entry.NameBytes)).ToArray();
            var writer = new CabArchiveWriter(stage, header, folders, files, null, CancellationToken.None);
            writer.WriteTables();
            writer.BeginFolder(0);
            using var input = new SequenceStream(items.Select(item => Path.Combine(corpus, item.File)).ToArray(), Activity);
            encoder.Encode(window, (CabLzxLevel)level, input, items.Sum(item => item.Bytes),
                (payload, plain) => { writer.WriteBlock(payload.Span, plain); Activity(); }, CancellationToken.None);
            writer.EndFolder();
            writer.Complete();
            Activity();
            seconds = (Process.GetCurrentProcess().TotalProcessorTime - before).TotalSeconds;
        }
        var actualSource = new FileSource(filecat);
        CabHeader actualHeader = CabHeader.Read(actualSource, 0, actualSource.Length, CancellationToken.None);
        CheckShape(actualHeader, items, window, actualSource);
        CheckMatchingTables(sourceHeader, actualHeader);
        long filecatPayload = PayloadBytes(actualSource, actualHeader, items.Sum(item => item.Bytes));
        if (referenceSource.Length - referencePayload != actualSource.Length - filecatPayload)
            throw new InvalidDataException("CAB packaging overhead differs from the reference.");
        CheckContents(filecat, items);
        return new(layout, window, level, items.Select(item => item.Id).ToArray(),
            referencePayload, filecatPayload, referenceSource.Length, actualSource.Length,
            seconds, Process.GetCurrentProcess().PeakWorkingSet64, maxIdleSeconds,
            encoder.FindTicks / (double)Stopwatch.Frequency, encoder.ParseTicks / (double)Stopwatch.Frequency,
            encoder.CostTicks / (double)Stopwatch.Frequency, encoder.EmitTicks / (double)Stopwatch.Frequency,
            encoder.ExpandedPositions, encoder.RelaxAttempts, encoder.CandidateVisits, encoder.FullLengthSteps);
    }

    private static void MakeCab(Item[] items, string corpus, string output, int window)
    {
        string directive = Path.Combine(output, "reference.ddf");
        var lines = new List<string>
        {
            ".Set CabinetNameTemplate=reference.cab", ".Set DiskDirectoryTemplate=\"" + output + "\"",
            ".Set SourceDir=\"" + corpus + "\"", ".Set RptFileName=nul", ".Set InfFileName=nul",
            ".Set Cabinet=ON", ".Set Compress=ON", ".Set CompressionType=LZX",
            ".Set CompressionMemory=" + window, ".Set MaxDiskSize=0", ".Set MaxCabinetSize=0",
            ".Set FolderSizeThreshold=0", ".Set UniqueFiles=ON",
        };
        lines.AddRange(items.Select(item => item.File));
        File.WriteAllLines(directive, lines, Encoding.ASCII);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"))
        {
            WorkingDirectory = output, UseShellExecute = false, RedirectStandardError = true,
            RedirectStandardOutput = true, CreateNoWindow = true,
        };
        process.StartInfo.ArgumentList.Add("/F");
        process.StartInfo.ArgumentList.Add(directive);
        process.Start();
        string standard = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(Path.Combine(output, "reference.cab")))
            throw new InvalidDataException($"Pinned makecab failed: {standard} {error}");
    }

    private static void CheckShape(CabHeader header, Item[] items, int window, FileSource source)
    {
        if (header.Flags != 0 || header.CbCFHeader != 0 || header.CbCFFolder != 0 || header.CbCFData != 0 ||
            header.Folders.Count != 1 || header.Files.Count != items.Length ||
            header.Folders[0].TypeCompress != (window << 8 | 3) ||
            header.Folders[0].CCFData != (items.Sum(item => item.Bytes) + CabFormat.FrameBytes - 1) / CabFormat.FrameBytes ||
            header.CbCabinet != source.Length || header.FileTableDamage is not null)
            throw new InvalidDataException("The CAB has an unexpected header, folder or file count.");
        long offset = 0;
        for (int i = 0; i < items.Length; i++)
        {
            var file = header.Files[i];
            if (!file.NameBytes.Span.SequenceEqual(Encoding.ASCII.GetBytes(items[i].File)) ||
                file.CbFile != items[i].Bytes || file.UoffFolderStart != offset || file.IFolder != 0)
                throw new InvalidDataException($"The CAB file table differs at {items[i].Id}.");
            offset += items[i].Bytes;
        }
    }

    private static void CheckMatchingTables(CabHeader reference, CabHeader actual)
    {
        if (reference.Flags != actual.Flags || reference.SetId != actual.SetId ||
            reference.ICabinet != actual.ICabinet || reference.VersionMajor != actual.VersionMajor ||
            reference.VersionMinor != actual.VersionMinor || reference.Files.Count != actual.Files.Count)
            throw new InvalidDataException("The CAB headers differ outside compressed data.");
        for (int i = 0; i < reference.Files.Count; i++)
        {
            var a = reference.Files[i]; var b = actual.Files[i];
            if (a.CbFile != b.CbFile || a.UoffFolderStart != b.UoffFolderStart || a.IFolder != b.IFolder ||
                a.Date != b.Date || a.Time != b.Time || a.Attribs != b.Attribs ||
                !a.NameBytes.Span.SequenceEqual(b.NameBytes.Span))
                throw new InvalidDataException($"The CAB metadata differs at file {i}.");
        }
    }

    private static long PayloadBytes(FileSource source, CabHeader header, long plain)
    {
        long payload = 0, produced = 0, at = header.Folders[0].CoffCabStart;
        var row = new byte[CabFormat.DataHeaderBytes];
        for (int i = 0; i < header.Folders[0].CCFData; i++)
        {
            source.ReadExactly(at, row);
            var block = CabBlockHeader.Read(row);
            int expectedPlain = (int)Math.Min(CabFormat.FrameBytes, plain - produced);
            if (block.Plain != expectedPlain || block.Packed is < 1 or > CabFormat.MaxLzxBlock)
                throw new InvalidDataException($"CAB data block {i} has unexpected framing.");
            byte[] data = new byte[block.Packed];
            source.ReadExactly(at + row.Length, data);
            if (block.Checksum != CabChecksum.Compute(row.AsSpan(4), data))
                throw new InvalidDataException($"CAB data block {i} has an invalid checksum.");
            payload += block.Packed;
            produced += block.Plain;
            at += row.Length + data.Length;
        }
        if (produced != plain || at != source.Length)
            throw new InvalidDataException("The CAB data run has a gap or trailing bytes.");
        return payload;
    }

    private static void CheckContents(string path, Item[] items)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var catalog = StrictCabCatalog.Read(stream, Hash(path), CancellationToken.None);
        if (catalog.Files.Count != items.Length)
            throw new InvalidDataException("The decoded CAB file count changed.");
        for (int i = 0; i < items.Length; i++)
            if (!catalog.Files[i].Sha256.Equals(items[i].Sha256, StringComparison.OrdinalIgnoreCase) ||
                catalog.Files[i].Length != items[i].Bytes)
                throw new InvalidDataException($"The decoded CAB member {items[i].Id} changed.");
    }

    private static Item[] ReadRecord(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "filecat-cab-corpus/1")
            throw new InvalidDataException("The corpus record schema changed.");
        Item[] items = root.GetProperty("items").EnumerateArray().Select(item => new Item(
            item.GetProperty("id").GetString()!, item.GetProperty("file").GetString()!,
            item.GetProperty("bytes").GetInt64(), item.GetProperty("sha256").GetString()!)).ToArray();
        if (items.Length != 6 || !items.Select(item => item.Id).SequenceEqual(["C1", "C2", "C3", "C4", "C5", "C6"]))
            throw new InvalidDataException("The six-item corpus order changed.");
        if (Hash(path) != "91C91CA53F0062D6472DC0A41B3998CAF52331E9CB218AB8BD383CC9C728FDD0")
            throw new InvalidDataException("The frozen corpus record hash changed.");
        return items;
    }

    private static void CheckPinnedReference()
    {
        if (!OperatingSystem.IsWindows() ||
            Hash(Path.Combine(Environment.SystemDirectory, "makecab.exe")) !=
                "0580E09A7C12F3144FCEF1EEA64067B5BA36A2070D31DB01B697CAC1CA64D369" ||
            Hash(Path.Combine(Environment.SystemDirectory, "cabinet.dll")) !=
                "5A40A149FA96A2788BA281E2E964AC983DE3C6EA931E9DF44B6693F1FAE10EDF")
            throw new InvalidDataException("The makecab or cabinet.dll hash differs from the pinned reference.");
    }

    private static string Full(Dictionary<string, string> options, string key) => Path.GetFullPath(Required(options, key));
    private static string Required(Dictionary<string, string> options, string key) =>
        options.TryGetValue(key, out string? value) ? value : throw new ArgumentException($"Missing {key}.");
    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private sealed class FileSource(string path) : ICabSource
    {
        public long Length => new FileInfo(path).Length;
        public void ReadExactly(long offset, Span<byte> destination)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            file.Position = offset;
            file.ReadExactly(destination);
        }
    }

    private sealed class SequenceStream(string[] paths, Action onRead) : Stream
    {
        private int index;
        private FileStream? current;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            while (index < paths.Length)
            {
                current ??= new FileStream(paths[index], FileMode.Open, FileAccess.Read, FileShare.Read);
                int read = current.Read(buffer);
                if (read != 0) { onRead(); return read; }
                current.Dispose(); current = null; index++;
            }
            return 0;
        }
        protected override void Dispose(bool disposing) { if (disposing) current?.Dispose(); base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
