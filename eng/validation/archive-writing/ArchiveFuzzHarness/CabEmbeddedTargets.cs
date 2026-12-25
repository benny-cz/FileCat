using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FileCat.Archives.Cab;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

internal static class CabEmbeddedTargets
{
    internal static readonly string[] Names = ["pe-cabinet-locator", "cfb-msi", "cab-host-reader"];

    internal static bool Exercise(string target, ReadOnlySpan<byte> input)
    {
        try
        {
            return target switch
            {
                "pe-cabinet-locator" => Pe(input),
                "cfb-msi" => Compound(input),
                "cab-host-reader" => Host(input),
                _ => throw new ArgumentException("Unknown embedded CAB fuzz target.", nameof(target)),
            };
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        { return false; }
    }

    internal static IEnumerable<(string Name, byte[] Bytes)> Seeds(string target)
    {
        byte[] tiny = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Build();
        byte[] ordinary = new CabTestBuilder().AddFolder(0,
            CabTestBuilder.Block.Stored("a little cabinet"u8.ToArray())).AddFile("one.txt", 0, 0, 16).Build();
        if (target == "pe-cabinet-locator")
        {
            yield return ("pe-rcdata.bin", PeTestBuilder.Build(resourceCabinet: ordinary).Bytes);
            yield return ("pe-overlay.bin", PeTestBuilder.Build(overlay: [.. ordinary, .. tiny]).Bytes);
            yield return ("pe-both.bin", PeTestBuilder.Build(resourceCabinet: tiny, overlay: ordinary).Bytes);
            yield return ("pe-numeric-resource.bin", PeTestBuilder.Build(resourceCabinet: ordinary,
                resourceType: 266, resourceNameId: 266).Bytes);
            yield return ("pe-none.bin", PeTestBuilder.Build().Bytes);
            yield return ("pe-many.bin", PeTestBuilder.Build(overlay: [.. Enumerable.Range(0, 65).SelectMany(_ => tiny)]).Bytes);
            byte[] decoy = new byte[36];
            "MSCF"u8.CopyTo(decoy); decoy[24] = 3; decoy[25] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(decoy.AsSpan(8), 36);
            yield return ("pe-candidates.bin", PeTestBuilder.Build(overlay:
                [.. Enumerable.Range(0, 5_000).SelectMany(_ => decoy), .. ordinary]).Bytes);
            yield break;
        }
        if (target == "cfb-msi")
        {
            yield return ("cfb-v3.bin", new CompoundFileTestWriter().AddStream("sample.cab", ordinary).Build(3));
            yield return ("cfb-v4.bin", new CompoundFileTestWriter().AddStream("sample.cab", ordinary).Build(4));
            yield return ("cfb-mini.bin", new CompoundFileTestWriter().AddStream("sample.cab", tiny).Build());
            yield return ("msi-built.bin", MsiTestTableWriter.Build(["#sample.cab", "FCEXT1.CAB"]));
            yield return ("msi-committed.bin", Fixture("FileCat.Cab.Installer.msi"));
            yield break;
        }
        if (target == "cab-host-reader")
        {
            yield return ("pe-both.bin", HostSeed(("host.exe", PeTestBuilder.Build(resourceCabinet: tiny, overlay: ordinary).Bytes)));
            yield return ("pe-numeric-resource.bin", HostSeed(("host.exe", PeTestBuilder.Build(
                resourceCabinet: ordinary, resourceType: 266, resourceNameId: 266).Bytes)));
            yield return ("pe-none.bin", HostSeed(("host.exe", PeTestBuilder.Build().Bytes)));
            yield return ("msi-built.bin", HostSeed(("host.msi", MsiTestTableWriter.Build(["FCEXT1.CAB"])),
                ("FCEXT1.CAB", ordinary)));
            yield return ("msi-committed.bin", HostSeed(("host.msi", Fixture("FileCat.Cab.Installer.msi")),
                ("FCEXT1.CAB", Fixture("FCEXT1.CAB"))));
        }
    }

    private static byte[] HostSeed(params (string Name, byte[] Bytes)[] files)
    {
        using var stream = new MemoryStream();
        stream.WriteByte((byte)(files.Length - 1)); stream.WriteByte(1);
        byte[] size = new byte[4];
        foreach (var file in files)
        {
            byte[] name = Encoding.ASCII.GetBytes(file.Name);
            stream.WriteByte((byte)name.Length); stream.Write(name);
            BinaryPrimitives.WriteInt32LittleEndian(size, file.Bytes.Length);
            stream.Write(size); stream.Write(file.Bytes);
        }
        return stream.ToArray();
    }

    private static bool Pe(ReadOnlySpan<byte> input)
    {
        var source = new Source(input.ToArray());
        var budget = new HostBudget(source.Length);
        PeCabinetList found = PeCabinetLocator.Find(source, budget, CancellationToken.None);
        if (found.Cabinets.Count > HostBudget.MaxCabinets || budget.Exhausted && !found.Cut ||
            source.ReadBytes > budget.MaxReadBytes) throw Oracle("PE locator exceeded a host bound.");
        if (budget.Exhausted) Stats.MarkReach("host-budget");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ranges = new HashSet<(long Offset, long Length)>();
        foreach (HostCabinet cabinet in found.Cabinets)
        {
            if (cabinet.Offset < 0 || cabinet.Length < CabFormat.HeaderBytes ||
                cabinet.Offset > source.Length - cabinet.Length || !SafeName(cabinet.Name) ||
                !names.Add(cabinet.Name) || !ranges.Add((cabinet.Offset, cabinet.Length)))
                throw Oracle("PE locator returned an invalid cabinet range or name.");
            var bytes = input.Slice((int)cabinet.Offset, (int)cabinet.Length).ToArray();
            var range = new Source(bytes);
            var header = CabHeader.Read(range, 0, range.Length, CancellationToken.None);
            if (header.FileTableDamage is not null) throw Oracle("A PE member has file-table damage.");
            Stats.MarkReach(cabinet.Name.StartsWith("overlay-", StringComparison.Ordinal) ? "host-overlay" : "host-resource");
        }
        return true;
    }

    private static bool Compound(ReadOnlySpan<byte> input)
    {
        var source = new Source(input.ToArray());
        var budget = new HostBudget(source.Length);
        using var file = CompoundFileReader.Open(source, budget, CancellationToken.None);
        if (file.RootStreams.Count > CompoundFileReader.MaxEntries) throw Oracle("Too many compound-file entries.");
        foreach (CompoundStreamEntry entry in file.RootStreams.Take(64))
        {
            if (entry.Size > 1_048_576) continue;
            try
            {
                using var first = file.OpenStream(entry, CancellationToken.None);
                using var second = file.OpenStream(entry, CancellationToken.None);
                byte[] a = ReadStream(first, entry.Size), b = ReadStream(second, entry.Size);
                if (!a.SequenceEqual(b)) throw Oracle("A compound-file stream changed between independent cursors.");
                if (CabHeader.LooksLikeCabinet(a)) Stats.MarkReach("host-stream");
            }
            catch (InvalidDataException) { }
        }
        var names = MsiCabinetIndex.ExternalCabinets(file, CancellationToken.None);
        if (names is not null && names.Count > EmbeddedCabinetHostReader.MaxExternalNames + 1)
            throw Oracle("The Media table returned too many names.");
        if (source.ReadBytes > budget.MaxReadBytes) throw Oracle("Compound-file reads exceeded the host bound.");
        if (budget.Exhausted) Stats.MarkReach("host-budget");
        return true;
    }

    private static bool Host(ReadOnlySpan<byte> input)
    {
        int cursor = 0;
        if (input.Length < 2) return false;
        int count = 1 + input[cursor++] % 3;
        _ = input[cursor++] % 2;
        var entries = new List<(string Name, byte[] Bytes)>();
        for (int i = 0; i < count; i++)
        {
            if (cursor >= input.Length) return false;
            int nameSize = input[cursor++];
            if (nameSize > 255 || cursor + nameSize + 4 > input.Length) return false;
            string name = Encoding.Latin1.GetString(input.Slice(cursor, nameSize)); cursor += nameSize;
            int size = BinaryPrimitives.ReadInt32LittleEndian(input.Slice(cursor, 4)); cursor += 4;
            if (size < 0 || size > 1_048_576 || cursor + size > input.Length ||
                !CabNames.IsNeighbourName(name) || entries.Any(e => e.Name == name)) return false;
            entries.Add((name, input.Slice(cursor, size).ToArray())); cursor += size;
        }
        var files = new VirtualFiles(entries);
        string path = files.Path(entries[0].Name);
        using var reader = EmbeddedCabinetHostReader.Open(path, files, CancellationToken.None);
        var warnings = new List<string>();
        var members = reader.List(warning => warnings.Add(warning), CancellationToken.None).ToArray();
        if (reader.CabinetCount != members.Length || members.Length > HostBudget.MaxCabinets ||
            files.Listings > 1 || files.Opened.Count(open => !open.Follow) > EmbeddedCabinetHostReader.MaxExternalNames ||
            files.Opened[0] != (entries[0].Name, true) ||
            files.Opened.Skip(1).Any(open => open.Follow || !CabNames.IsNeighbourName(open.Name) || open.Name == entries[0].Name) ||
            reader.VolumePaths.FirstOrDefault() != path)
            throw Oracle("Host reader broke its listing or neighbour bound.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in members)
        {
            if (!SafeName(member.Path)) throw Oracle($"Host member name is invalid: {member.Path}.");
            if (!names.Add(member.Path)) throw Oracle($"Host member name is repeated: {member.Path}.");
            if (member.Size != member.CompressedSize)
                throw Oracle($"Host member sizes disagree: {member.Size} and {member.CompressedSize}.");
            if (member.Size > 1_048_576) throw Oracle($"Host member exceeds the replay bound: {member.Size}.");
            using var stream = reader.Open(member.Index, CancellationToken.None);
            if (!stream.CanSeek || stream.CanWrite || stream.Length != member.Size)
                throw Oracle("A host member cursor is not a read-only range.");
            byte[] actual = ReadStream(stream, member.Size);
            if (!CabHeader.LooksLikeCabinet(actual)) throw Oracle("A host member lacks a CAB header.");
            if (entries[0].Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                Stats.MarkReach(member.Path.StartsWith("overlay-", StringComparison.Ordinal) ? "host-overlay" : "host-resource");
            if (entries[0].Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                if (entries.Skip(1).Any(file => file.Bytes.AsSpan().SequenceEqual(actual))) Stats.MarkReach("host-external");
                else Stats.MarkReach("host-stream");
            }
            var source = new Source(actual);
            var header = CabHeader.Read(source, 0, source.Length, CancellationToken.None);
            if (header.FileTableDamage is not null) throw Oracle("A host member has file-table damage.");
            stream.Position = member.Size / 2;
            byte[] suffix = ReadStream(stream, member.Size - stream.Position);
            if (!suffix.AsSpan().SequenceEqual(actual.AsSpan((int)(member.Size / 2))))
                throw Oracle("A host member cursor disagrees after a seek.");
        }
        if (!reader.Rediscover().SequenceEqual(reader.VolumePaths)) throw Oracle("Host rediscovery changed volume paths.");
        return true;
    }

    private static bool SafeName(string name) => name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase) &&
        name.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-' or '#' or ' ' or '(' or ')');

    private static byte[] ReadStream(Stream source, long length)
    {
        if (length is < 0 or > 1_048_576) throw Oracle("A member exceeds the bounded replay size.");
        byte[] output = new byte[(int)length];
        source.ReadExactly(output);
        if (source.ReadByte() >= 0) throw Oracle("A member read beyond its declared length.");
        return output;
    }

    private static byte[] Fixture(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(System.IO.Path.Combine(root.FullName, "FileCat.slnx"))) root = root.Parent;
        if (root is null) throw new IOException("The CAB fuzz seeds require a candidate source checkout.");
        return File.ReadAllBytes(System.IO.Path.Combine(root.FullName, "tests", "FileCat.Core.Tests", "TestData", "Archives", name));
    }

    private static InvalidOperationException Oracle(string text) => new("CAB embedded oracle: " + text);

    private sealed class Source(byte[] bytes) : ICabSource
    {
        internal long ReadBytes { get; private set; }
        public long Length => bytes.Length;
        public void ReadExactly(long offset, Span<byte> destination)
        {
            if (offset < 0 || destination.Length > bytes.Length - offset) throw Oracle("Source read outside its bounds.");
            ReadBytes += destination.Length;
            bytes.AsSpan((int)offset, destination.Length).CopyTo(destination);
        }
    }

    private sealed class VirtualFiles(IEnumerable<(string Name, byte[] Bytes)> input) : ICabFileAccess
    {
        private readonly Dictionary<string, byte[]> contents = input.ToDictionary(e => e.Name, e => e.Bytes, StringComparer.Ordinal);
        internal int Listings { get; private set; }
        internal List<(string Name, bool Follow)> Opened { get; } = [];
        internal string Path(string leaf) => System.IO.Path.Combine("virtual", leaf);
        public Stream OpenRead(string path, bool followFinalLink)
        {
            string leaf = System.IO.Path.GetFileName(path);
            Opened.Add((leaf, followFinalLink));
            if (!contents.TryGetValue(leaf, out byte[]? data)) throw new IOException("Virtual CAB file was absent.");
            return new MemoryStream(data, writable: false);
        }
        public IReadOnlyList<string> ListNames(string directory)
        {
            Listings++;
            return contents.Keys.ToArray();
        }
        public CabLeafState ObserveLeaf(string leaf) => contents.TryGetValue(leaf, out byte[]? bytes)
            ? new(leaf, true, leaf, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)))
            : new(leaf, false, null, 0, null);
    }
}
