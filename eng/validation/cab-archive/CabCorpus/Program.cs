using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class Program
{
    private const string Commit = "1ec1207f5fe26d10be806a4896ab0cad49ff0af5";
    private const string Sdk = "10.0.101";
    private const string CoreProject = @"src\FileCat.Core\FileCat.Core.csproj";
    private const string RecordRelativePath = "docs/validation/cab-archive/CORPUS.json";
    private const string Schema = "filecat-cab-corpus/1";
    private static readonly Item[] Items =
    [
        new("C1", "text-source.txt", 6291456, "a048b2550c3c41ba3415a72e9581c86ceec7fc091d17dfe60afff2fe93675a45"),
        new("C2", "text-docs.txt", 2713735, "6dad7bfc0bdfe056fa3dd2682499775ccb080dbefe39b8fa4862441e73f538cd"),
        new("C3", "code-x64.bin", 16297984, "569a79b55140bc74306fcfb3162da5c1ecda686af646608e1a172b43c7e2e0aa"),
        new("C4", "compressed.bin", 4508265, "a182664e3936e03966bc6f810b0bf794b4c6806977b23cf1beb7656b6bb10745"),
        new("C5", "repetitive.bin", 4194304, "eb1ca052cc19c47bf401bb350c8eb44a68fa717aa6905cec4ed2e7d50ee9c919"),
        new("C6", "sparse.bin", 4194304, "b00e86a6e3125196bb5a39e98d1d46126aedaee3e384c6812d8957035bb944d9"),
    ];

    private sealed record Item(string id, string file, long bytes, string sha256);
    private sealed record X86(string id, string file, long bytes, string sha256, string rid, string[] command);
    private sealed record Blob(string Name, string Id);

    private static int Main(string[] args)
    {
        try
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i += 2)
            {
                if (i + 1 == args.Length || args[i] is not ("--repository" or "--output" or "--record") ||
                    !options.TryAdd(args[i], args[i + 1]))
                    throw new ArgumentException("Use --repository <checkout> --output <outside folder> [--record <new JSON file>].");
            }
            if (!options.TryGetValue("--repository", out var repoPath) || !options.TryGetValue("--output", out var outputPath))
                throw new ArgumentException("The repository and output folder are required.");
            string repo = Path.GetFullPath(repoPath), output = Path.GetFullPath(outputPath);
            if (!File.Exists(Path.Combine(repo, "FileCat.slnx"))) throw new ArgumentException("The repository folder has no FileCat solution.");
            string relative = Path.GetRelativePath(repo, output);
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new ArgumentException("The corpus must be kept outside the repository.");
            Directory.CreateDirectory(output);
            string? record = options.TryGetValue("--record", out var recordPath) ? Path.GetFullPath(recordPath) : null;
            string existingRecord = Path.Combine(repo, RecordRelativePath);
            if (record is not null && (File.Exists(record) || File.Exists(existingRecord)))
                throw new IOException("The corpus record already exists and is frozen.");
            var contingency = record is null ? ReadContingency(existingRecord) : null;
            bool fresh = !Directory.EnumerateFileSystemEntries(output).Any();
            if (fresh)
            {
                RequireCorpusMachine(repo);
                Build(repo, output, contingency is not null);
            }
            CheckItems(output);
            if (contingency is not null)
                CheckX86(output, contingency);
            if (record is not null)
            {
                RequireCorpusMachine(repo);
                contingency = OwnerConfirmedSix(repo) ? null : FreezeX86(repo, output);
                WriteRecord(record, contingency);
            }
            Console.WriteLine(record ?? output);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or InvalidDataException or System.ComponentModel.Win32Exception or JsonException or BadImageFormatException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static bool OwnerConfirmedSix(string repo)
    {
        string ledger = Path.Combine(repo, "docs/validation/cab-archive/IMPLEMENTATION_STATUS.md");
        if (!File.Exists(ledger)) return false;
        string? decision = File.ReadLines(ledger).SingleOrDefault(line => line.StartsWith("| OQ-7 |", StringComparison.Ordinal));
        return decision?.Split('|', StringSplitOptions.TrimEntries) is
            ["", "OQ-7", "Question", "Owner", _, "owner-confirmed-six", "Passed", _, ""];
    }

    private static void RequireCorpusMachine(string repo)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.X64 ||
            Text(repo, "dotnet", "--version").Trim() != Sdk)
            throw new InvalidOperationException($"Building a pinned CAB corpus requires the .NET SDK {Sdk} on Windows x64.");
    }

    private static void Build(string repo, string output, bool frozenContingency)
    {
        var tree = Tree(repo);
        using (var blobs = new GitBlobs(repo))
        {
            Join(blobs, output, Items[0], tree.Where(blob => blob.Name.StartsWith("src/FileCat.Core/", StringComparison.Ordinal)
                && blob.Name.EndsWith(".cs", StringComparison.Ordinal)), 685, capped: true);
            Join(blobs, output, Items[1], tree.Where(blob => blob.Name.StartsWith("docs/design/", StringComparison.Ordinal)
                && !blob.Name.AsSpan("docs/design/".Length).Contains('/') && blob.Name.EndsWith(".md", StringComparison.Ordinal)), 32);
            Join(blobs, output, Items[3], tree.Where(blob =>
                (blob.Name.StartsWith("docs/images/", StringComparison.Ordinal) || blob.Name.StartsWith("docs/screenshots/", StringComparison.Ordinal))
                && (blob.Name.EndsWith(".png", StringComparison.Ordinal) || blob.Name.EndsWith(".jpg", StringComparison.Ordinal))), 24);
        }
        Repetitive(output);
        Sparse(output);
        File.WriteAllBytes(Path.Combine(output, Items[2].file), ReadyToRun(repo, "win-x64", Machine.Amd64));
        if (frozenContingency) File.WriteAllBytes(Path.Combine(output, "code-x86.bin"), ReadyToRun(repo, "win-x86", Machine.I386));
    }

    private static Blob[] Tree(string repo) =>
        Text(repo, "git", "ls-tree", "-rz", "--full-tree", Commit, "--", "src/FileCat.Core", "docs/design", "docs/images", "docs/screenshots")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(row =>
            {
                int tab = row.IndexOf('\t');
                string[] fields = row[..tab].Split(' ');
                if (fields[1] != "blob") throw new InvalidDataException("Unexpected non-blob in corpus source tree.");
                return new Blob(row[(tab + 1)..], fields[2]);
            }).OrderBy(blob => Encoding.UTF8.GetBytes(blob.Name),
                Comparer<byte[]>.Create((left, right) => left.AsSpan().SequenceCompareTo(right))).ToArray();

    private static void Join(GitBlobs source, string output, Item item, IEnumerable<Blob> inputs, int expected, bool capped = false)
    {
        var names = inputs.ToArray();
        if (names.Length != expected) throw new InvalidDataException($"{item.id} has {names.Length} inputs. Expected {expected}.");
        using var file = new FileStream(Path.Combine(output, item.file), FileMode.CreateNew, FileAccess.Write);
        foreach (var name in names)
        {
            source.Copy(name.Id, file, capped ? item.bytes - file.Length : long.MaxValue);
            if (capped && file.Length == item.bytes) break;
        }
    }

    private static void Repetitive(string output)
    {
        byte[] plain = new byte[65536];
        using (var text = File.OpenRead(Path.Combine(output, Items[0].file))) text.ReadExactly(plain);
        using var file = new FileStream(Path.Combine(output, Items[4].file), FileMode.CreateNew, FileAccess.Write);
        for (int i = 0; i < 64; i++)
        {
            int offset = i * 1021 % plain.Length;
            plain[offset] ^= (byte)(i + 1);
            file.Write(plain);
            plain[offset] ^= (byte)(i + 1);
        }
    }

    private static void Sparse(string output)
    {
        var bytes = new byte[4194304];
        ulong state = 0x46434142;
        for (int offset = 1000; offset <= bytes.Length - 16; offset += 4096)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset), Next(ref state));
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset + 8), Next(ref state));
        }
        File.WriteAllBytes(Path.Combine(output, Items[5].file), bytes);
    }

    private static ulong Next(ref ulong state)
    {
        unchecked
        {
            ulong value = state += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    private static byte[] ReadyToRun(string repo, string rid, Machine machine)
    {
        var scratch = Directory.CreateTempSubdirectory("filecat-cab-corpus-");
        try
        {
            string export = scratch.CreateSubdirectory("export").FullName, output = scratch.CreateSubdirectory("out").FullName;
            string archive = Path.Combine(scratch.FullName, "source.tar");
            _ = Text(repo, "git", "-c", "core.autocrlf=true", "archive", "--format=tar", "-o", archive, Commit);
            _ = Text(repo, Path.Combine(Environment.SystemDirectory, "tar.exe"), "-xf", archive, "-C", export);
            _ = Text(export, "dotnet", "publish", CoreProject, "-c", "Release", "-r", rid, "--self-contained", "false",
                "-p:PublishReadyToRun=true", "-p:DebugType=none", "-p:ContinuousIntegrationBuild=true", "-p:Deterministic=true",
                $"-p:PathMap={export}=/_/", "-nodeReuse:false", "-o", output);
            byte[] result = File.ReadAllBytes(Path.Combine(output, "FileCat.Core.dll"));
            CheckImage(result, machine);
            return result;
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static void CheckImage(byte[] data, Machine machine)
    {
        using var image = new PEReader(new MemoryStream(data, writable: false));
        if (image.PEHeaders.CoffHeader.Machine != machine ||
            image.PEHeaders.CorHeader is not { ManagedNativeHeaderDirectory: { Size: > 0, RelativeVirtualAddress: > 0 } })
            throw new InvalidDataException($"The {machine} corpus build did not yield the expected ReadyToRun image.");
    }

    private static X86 FreezeX86(string repo, string output)
    {
        byte[] first = ReadyToRun(repo, "win-x86", Machine.I386);
        byte[] second = ReadyToRun(repo, "win-x86", Machine.I386);
        if (!first.AsSpan().SequenceEqual(second))
            throw new InvalidDataException($"C7 differs between clean exports ({Hash(first)} and {Hash(second)}).");
        string file = "code-x86.bin";
        string path = Path.Combine(output, file);
        if (File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(first))
            throw new InvalidDataException("The existing C7 file differs from the two clean builds.");
        if (!File.Exists(path)) File.WriteAllBytes(path, first);
        return new("C7", file, first.Length, Hash(first), "win-x86", Recipe("C7", "win-x86"));
    }

    private static X86? ReadContingency(string record)
    {
        if (!File.Exists(record)) return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(record));
        if (document.RootElement.GetProperty("schema").GetString() != Schema)
            throw new InvalidDataException("Unexpected corpus record schema.");
        return document.RootElement.GetProperty("x86Contingency").Deserialize<X86>();
    }

    private static void CheckX86(string output, X86 item)
    {
        if (item is not { id: "C7", file: "code-x86.bin", rid: "win-x86" })
            throw new InvalidDataException("Unexpected C7 corpus record.");
        byte[] bytes = File.ReadAllBytes(Path.Combine(output, item.file));
        if (bytes.Length != item.bytes || Hash(bytes) != item.sha256)
            throw new InvalidDataException("C7 differs from its frozen length or SHA-256.");
        CheckImage(bytes, Machine.I386);
        Console.WriteLine($"{item.id} {item.file} {item.bytes} {item.sha256}");
    }

    private static void CheckItems(string output)
    {
        bool matches = true;
        foreach (var item in Items)
        {
            using var file = File.OpenRead(Path.Combine(output, item.file));
            string digest = Convert.ToHexStringLower(SHA256.HashData(file));
            Console.WriteLine($"{item.id} {item.file} {file.Length} {digest}");
            if (file.Length == item.bytes && digest == item.sha256) continue;
            Console.Error.WriteLine($"{item.id} expected {item.bytes} bytes and {item.sha256}.");
            matches = false;
        }
        if (!matches) throw new InvalidDataException("The pinned corpus could not be reproduced.");
    }

    private static string[] Recipe(string id, string rid) =>
    [
        $"git -c core.autocrlf=true archive {Commit} | tar -x -C <export>", "cd <export>",
        $"dotnet publish {CoreProject} -c Release -r {rid} --self-contained false",
        "    -p:PublishReadyToRun=true -p:DebugType=none -p:ContinuousIntegrationBuild=true -p:Deterministic=true",
        "    -p:PathMap=<export>=/_/ -nodeReuse:false -o <out>", $@"{id} = <out>\FileCat.Core.dll",
    ];

    private static void WriteRecord(string path, X86? contingency)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(file, new { schema = Schema, commit = Commit, sdk = Sdk,
            c3Command = Recipe("C3", "win-x64"), items = Items, x86Contingency = contingency },
            new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
        file.WriteByte((byte)'\n');
    }

    private static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static Process Start(string directory, string program, IEnumerable<string> arguments, bool input = false)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input, StandardOutputEncoding = Encoding.UTF8 };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(program)}.");
    }

    private static string Text(string directory, string program, params string[] arguments)
    {
        using var process = Start(directory, program, arguments);
        var error = process.StandardError.ReadToEndAsync();
        string result = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"{Path.GetFileName(program)} {arguments[0]} exited with code {process.ExitCode}.\n{result}{error.GetAwaiter().GetResult()}");
        _ = error.GetAwaiter().GetResult();
        return result;
    }

    private sealed class GitBlobs : IDisposable
    {
        private readonly Process process;
        private readonly Task<string> error;
        private readonly byte[] buffer = new byte[65536];
        internal GitBlobs(string repository)
        {
            process = Start(repository, "git", ["cat-file", "--batch"], input: true);
            process.StandardInput.NewLine = "\n";
            error = process.StandardError.ReadToEndAsync();
        }

        internal void Copy(string id, Stream target, long maximum)
        {
            process.StandardInput.WriteLine(id);
            process.StandardInput.Flush();
            Stream source = process.StandardOutput.BaseStream;
            var header = new StringBuilder();
            int next;
            while ((next = source.ReadByte()) != '\n')
            {
                if (next < 0 || header.Length == 100) throw new InvalidDataException("Incomplete Git blob header.");
                header.Append((char)next);
            }
            string[] fields = header.ToString().Split(' ');
            if (fields.Length != 3 || fields[0] != id || fields[1] != "blob" || !long.TryParse(fields[2], out long length) || length < 0)
                throw new InvalidDataException("Unexpected Git blob.");
            while (length > 0)
            {
                int count = (int)Math.Min(length, buffer.Length), keep = (int)Math.Min(maximum, count);
                source.ReadExactly(buffer.AsSpan(0, count));
                target.Write(buffer.AsSpan(0, keep));
                length -= count;
                maximum -= keep;
            }
            if (source.ReadByte() != '\n') throw new InvalidDataException("Missing Git blob terminator.");
        }

        public void Dispose()
        {
            using (process)
            {
                process.StandardOutput.Dispose();
                process.StandardInput.Dispose();
                process.WaitForExit();
                _ = error.GetAwaiter().GetResult();
            }
        }
    }
}
