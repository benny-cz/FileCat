using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Tests;

internal static partial class Program
{
    private sealed record ExpectedFile(string Name, byte[] Bytes, int? DosAttributes = null, int Mode = 0x1a4)
    {
        internal string Sha256 => Convert.ToHexString(SHA256.HashData(Bytes));
    }

    private sealed record MatrixChange(ArchiveChangeKind Kind, string Name, string? NewName = null,
        ExpectedFile? Replacement = null);
    private sealed record WriteCase(string Id, string File, ArchiveWriteProfile Profile,
        byte[]? Source, ExpectedFile[] SourceFiles, MatrixChange[] Changes, ExpectedFile[] Additions);
    private sealed record MatrixMember(string Name, long Bytes, string Sha256);
    private sealed record MatrixCabinet(string Id, string File, long Bytes, string Sha256,
        string? TablesSha256, MatrixMember[] Members, MatrixExtraction[] Extractions, string Result);

    private static readonly ArchiveTimestamp MatrixTimestamp = new(
        new DateTimeOffset(2026, 1, 15, 12, 34, 56, TimeSpan.Zero).ToUnixTimeSeconds(), 0);

    private static int WriteMatrix(string work, string report)
    {
        string checkout = MatrixCheckout();
        PrepareMatrixWork(work, report, checkout);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, args) => { args.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += stop;
        try
        {
            WriteCase[] cases = MatrixCases(checkout);
            var tools = MatrixTools();
            var cabinets = new List<MatrixCabinet>();
            foreach (WriteCase test in cases)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                string cabinet = Path.Combine(work, test.File);
                ExpectedFile[] expected = WriteOne(test, cabinet, cancellation.Token);
                string expectedFolder = cabinet + ".expected";
                WriteExpected(expectedFolder, expected);
                MatrixExtraction[] extractions = ExtractAvailable(test.Id, cabinet, expectedFolder,
                    Path.Combine(work, ".extract"), tools, cancellation.Token);
                bool passed = ExtractionsPassed(extractions);
                cabinets.Add(new(test.Id, test.File, new FileInfo(cabinet).Length, FileSha256(cabinet),
                    MatrixTablesSha256(cabinet),
                    expected.Select(file => new MatrixMember(file.Name, file.Bytes.LongLength,
                        file.Sha256.ToLowerInvariant())).ToArray(), extractions,
                    passed ? "passed" : "failed"));
            }
            cabinets.AddRange(WriteLargest(work, tools, cancellation.Token));
            File.WriteAllText(Path.Combine(work, "cabinet-source.json"),
                JsonSerializer.Serialize(new { machine = MatrixMachine() }));
            WriteMatrixReport(report, checkout, tools, cabinets, "write", MatrixMachine());
            Console.WriteLine(report);
            return cabinets.All(cabinet => cabinet.Result == "passed") ? 0 : 1;
        }
        finally { Console.CancelKeyPress -= stop; }
    }

    private static WriteCase[] MatrixCases(string checkout)
    {
        var fixtureInputs = CabFixtureInputs.All().ToDictionary(input => input.Name, StringComparer.Ordinal);
        ExpectedFile[] mix = FromRecipe("Stored").SourceFiles;
        ExpectedFile ladder = new("ladder.bin", fixtureInputs["ladder.bin"].Bytes);
        ExpectedFile small = new("small.txt", fixtureInputs["small.txt"].Bytes);
        var cases = new List<WriteCase>();
        static WriteCase New(string id, string file, ArchiveWriteProfile profile, params ExpectedFile[] files) =>
            new(id, file, profile, null, [], [], files);
        WriteCase FromRecipe(string recipe)
        {
            CabFixtureRecipes.Recipe row = CabFixtureRecipes.All().Single(item => item.Id == recipe);
            string path = Path.Combine(checkout, "tests", "FileCat.Core.Tests", "TestData", "Archives",
                $"FileCat.Cab.{recipe}.cab");
            var files = row.Files.OfType<CabFixtureRecipes.Placement>()
                .Select(item =>
                {
                    CabFixtureInputs.Input input = fixtureInputs[item.Input];
                    return new ExpectedFile(item.Name.Replace('\\', '/'), input.Bytes);
                }).ToArray();
            return new("source", "", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
                File.ReadAllBytes(path), files, [], []);
        }
        static WriteCase Alter(string id, string file, WriteCase source, MatrixChange[] changes,
            params ExpectedFile[] additions) =>
            source with { Id = id, File = file, Changes = changes, Additions = additions };
        static MatrixChange Delete(string name) => new(ArchiveChangeKind.Delete, name);
        static MatrixChange Rename(string name, string newName) =>
            new(ArchiveChangeKind.Rename, name, newName);
        static MatrixChange Replace(string name, byte[] bytes) =>
            new(ArchiveChangeKind.Replace, name, Replacement: new(name, bytes));

        cases.Add(New("W-01", "W-01-stored.cab", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), mix));
        for (int level = 1; level <= 3; level++)
            cases.Add(New("W-02", $"W-02-mszip-{level}.cab",
                ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: level), mix));
        for (int window = 15; window <= 21; window++)
        {
            ExpectedFile[] files = [.. mix, ladder];
            cases.Add(New("W-03", $"W-03-lzx-{window}-2.cab",
                ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, 2), files));
            cases.Add(New("W-04", $"W-04-lzx-{window}-3.cab",
                ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, 3), files));
        }
        cases.Add(New("W-05", "W-05-empty.cab", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            new ExpectedFile("empty-one.txt", []), new ExpectedFile("empty-two.txt", [])));
        cases.Add(New("W-06", "W-06-names.cab", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            new ExpectedFile("ascii/folder/file.txt", small.Bytes),
            new ExpectedFile("café.txt", "cafe-name"u8.ToArray()),
            new ExpectedFile("řeč-日本.txt", "unicode-name"u8.ToArray()),
            new ExpectedFile("smile-😀.txt", "smile-name"u8.ToArray()),
            new ExpectedFile("😀" + new string('n', 247) + ".txt", "long-name"u8.ToArray())));
        if (OperatingSystem.IsWindows())
            cases.Add(New("W-07", "W-07-attributes.cab", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
                new ExpectedFile("read-only.txt", small.Bytes, 0x21), new ExpectedFile("hidden.txt", small.Bytes, 0x22),
                new ExpectedFile("system.txt", small.Bytes, 0x24), new ExpectedFile("all.txt", small.Bytes, 0x27)));
        else
            cases.Add(New("W-07", "W-07-attributes.cab", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
                new ExpectedFile("no-write.txt", small.Bytes, Mode: 0x124)));

        foreach (string method in new[] { "Stored", "Mszip", "Lzx16" })
            cases.Add(Alter("W-08", $"W-08-add-{method.ToLowerInvariant()}.cab", FromRecipe(method),
                [], new ExpectedFile("added.txt", small.Bytes)));
        foreach (int window in new[] { 15, 18, 21 })
            cases.Add(Alter("W-09", $"W-09-replace-lzx-{window}.cab", FromRecipe($"Lzx{window}"),
                [Replace("ladder.bin", CabFixtureInputs.Lines(80000, 0x573039))]));

        WriteCase mszip = FromRecipe("Mszip");
        cases.Add(Alter("W-10", "W-10-delete-file.cab", mszip, [Delete("small.txt")]));
        WriteCase stored = FromRecipe("Stored");
        string[] secondFolder = stored.SourceFiles.Skip(4).Select(file => file.Name).ToArray();
        cases.Add(Alter("W-10", "W-10-delete-folder.cab", stored,
            secondFolder.Select(Delete).ToArray()));
        cases.Add(Alter("W-10", "W-10-one-file.cab", stored,
            stored.SourceFiles.Where(file => file.Name != "text.txt").Select(file => Delete(file.Name)).ToArray()));
        cases.Add(Alter("W-10", "W-10-no-files.cab", stored,
            stored.SourceFiles.Select(file => Delete(file.Name)).ToArray()));

        cases.Add(Alter("W-11", "W-11-rename.cab", FromRecipe("Lzx18"),
            [Rename("small.txt", "small-renamed.txt"),
                Rename("bin/code.bin", "renamed/code.bin"),
                Rename("bin/random.bin", "renamed/random.bin")]));

        byte[] b0 = CabFixtures.B0().Reserve(40, 0, 0).Build();
        ExpectedFile[] b0Files =
        [
            new("a.txt", CabFixtureInputs.Lines(40000)),
            new("b.txt", "bravo"u8.ToArray()),
        ];
        WriteCase reserved = new("source", "", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            b0, b0Files, [], []);
        cases.Add(Alter("W-12", "W-12-reserve-header.cab", reserved, [],
            new ExpectedFile("added.txt", small.Bytes)));

        WriteCase reserve = FromRecipe("Reserve");
        cases.Add(Alter("W-13", "W-13-rename.cab", reserve,
            [Rename("one.txt", "one-renamed.txt")]));
        cases.Add(Alter("W-13", "W-13-add-empty.cab", reserve, [],
            new ExpectedFile("added-empty.txt", [])));

        WriteCase signed = new("source", "", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            CabFixtures.Signed(), b0Files, [], []);
        cases.Add(Alter("W-14", "W-14-signed-change.cab", signed, [],
            new ExpectedFile("added.txt", small.Bytes)));

        WriteCase emptyFolder = FromRecipe("EmptyFolder");
        cases.Add(Alter("W-15", "W-15-rename-empty-folder.cab", emptyFolder,
            [Rename("after.txt", "after-renamed.txt")]));
        cases.Add(Alter("W-15", "W-15-only-empty-folder.cab", emptyFolder,
            [Delete("text.txt"), Delete("after.txt")]));
        WriteCase empties = new("source", "", ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            CabFixtures.Empties().Build(),
            [
                new("m/one.txt", CabFixtureInputs.Lines(50000, 101)),
                new("m/two.txt", CabFixtureInputs.Lines(10, 102)),
                new("m/three.txt", CabFixtureInputs.Lines(20000, 103)),
                new("l/one.bin", CabFixtureInputs.Lines(70000, 104)),
                new("l/two.bin", CabFixtureInputs.Lines(5, 105)),
                new("s/one.txt", CabFixtureInputs.Lines(5, 106)),
                new("s/two.txt", CabFixtureInputs.Lines(40000, 107)),
                new("e/data.txt", "ten letters"u8.ToArray()),
                new("e/zero1.txt", []), new("e/zero2.txt", []),
            ], [], []);
        cases.Add(Alter("W-15", "W-15-empties.cab", empties, [Delete("e/data.txt")]));
        cases.Add(Alter("W-15", "W-15-no-file-one-folder.cab", FromRecipe("OnlyEmpty"),
            [Delete("empty.txt")]));

        cases.Add(Alter("W-17", "W-17-edited.cab", FromRecipe("Lzx21"),
            [Replace("ladder.bin", CabFixtureInputs.Lines(90000, 0x573137))]));
        return cases.ToArray();
    }

    private static ExpectedFile[] WriteOne(WriteCase test, string path, CancellationToken ct)
    {
        using var source = test.Source is null ? null : new MemoryStream(test.Source, writable: false);
        string? revision = test.Source is null ? null : Convert.ToHexString(SHA256.HashData(test.Source));
        ArchiveWriteManifest? sourceManifest = null;
        ArchiveAssessment? sourceAssessment = null;
        if (source is not null)
        {
            var catalog = StrictCabCatalog.Read(source, revision!, ct);
            sourceManifest = StrictCabCatalog.Manifest(test.Profile, catalog, ct);
            sourceAssessment = new ArchiveAssessment(sourceManifest, revision!, source.Length, revision!)
                { FolderWitnesses = catalog.Witnesses };
            if (catalog.Files.Count != test.SourceFiles.Length ||
                catalog.Files.Where((file, index) => file.Name != test.SourceFiles[index].Name ||
                    file.Sha256 != test.SourceFiles[index].Sha256).Any())
                throw new InvalidDataException($"The source pins differ for {test.File}.");
        }
        var expected = test.SourceFiles.ToList();
        var edits = new List<ArchiveTransformEdit>();
        var additions = new List<ArchiveTransformAddition>();
        var descriptors = new List<ArchiveTransformInput>();
        var inputs = new Dictionary<int, byte[]>();
        int nextId = 1;
        int Grant(ExpectedFile file)
        {
            int id = nextId++;
            descriptors.Add(new ArchiveTransformInput(id, file.Bytes.LongLength, file.Sha256,
                MatrixTimestamp, file.Mode, localOffsetMinutes: 0, dosAttributes: file.DosAttributes));
            inputs.Add(id, file.Bytes);
            return id;
        }
        foreach (MatrixChange change in test.Changes)
        {
            ArchiveManifestMember member = sourceManifest!.Members.Single(candidate => candidate.Name == change.Name);
            var key = new ArchiveMemberKey(revision!, member.Name, member.Type, member.Occurrence);
            int index = expected.FindIndex(file => file.Name == change.Name);
            if (index < 0) throw new InvalidDataException($"Missing source member {change.Name}.");
            switch (change.Kind)
            {
                case ArchiveChangeKind.Delete:
                    edits.Add(new(change.Kind, key));
                    expected.RemoveAt(index);
                    break;
                case ArchiveChangeKind.Rename:
                    edits.Add(new(change.Kind, key, newName: change.NewName));
                    expected[index] = expected[index] with { Name = change.NewName! };
                    break;
                case ArchiveChangeKind.Replace:
                    edits.Add(new(change.Kind, key, inputId: Grant(change.Replacement!)));
                    expected[index] = change.Replacement! with { Name = change.Name };
                    break;
                default: throw new InvalidOperationException("Unknown CAB matrix change.");
            }
        }
        foreach (ExpectedFile file in test.Additions)
        {
            additions.Add(new ArchiveTransformAddition(file.Name, ArchiveMemberType.File, Grant(file)));
            expected.Add(file);
        }
        source?.Position = 0;
        ArchiveCabTransformPlan planned = ArchiveCabTransformPlan.Create(test.Profile, sourceAssessment,
            descriptors, edits, additions, ct);
        using (var stage = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            ArchiveWriteManifest written = CabRewriteEngine.Rebuild(source, revision, test.Profile, stage, edits, additions,
                descriptors.ToArray(), id => new MemoryStream(inputs[id], writable: false), ct);
            if (written.Digest != planned.Expected.Digest)
                throw new InvalidDataException($"The planner and writer disagree for {test.File}.");
            stage.Position = 0;
            string outputRevision = Convert.ToHexString(SHA256.HashData(stage));
            stage.Position = 0;
            var catalog = StrictCabCatalog.Read(stage, outputRevision, ct);
            if (catalog.Files.Count != expected.Count ||
                catalog.Files.Any(file => !expected.Any(item => item.Name == file.Name &&
                    item.Bytes.LongLength == file.Length && item.Sha256 == file.Sha256)))
                throw new InvalidDataException($"The product writer disagrees with its input bytes for {test.File}.");
        }
        return expected.ToArray();
    }

    private static void WriteExpected(string folder, ExpectedFile[] files)
    {
        Directory.CreateDirectory(folder);
        foreach (ExpectedFile file in files)
        {
            string path = Path.Combine(folder, file.Name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(file.Bytes);
        }
    }

    private static void WriteMatrixReport(string report, string checkout, object[] tools,
        List<MatrixCabinet> cabinets, string mode, string sourceMachine)
    {
        object[] recordedTools = tools;
        if (OperatingSystem.IsWindows())
        {
            string cabinet = Path.Combine(Environment.SystemDirectory, "cabinet.dll");
            if (!File.Exists(cabinet)) throw new FileNotFoundException("The Windows CAB decoder is absent.", cabinet);
            recordedTools = [.. tools, new MatrixTool("cabinet.dll", cabinet, true,
                System.Diagnostics.FileVersionInfo.GetVersionInfo(cabinet).FileVersion,
                FileSha256(cabinet))];
        }
        using var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(output, new
        {
            schema = "filecat-cab-interop/1",
            machine = MatrixMachine(),
            sourceMachine,
            mode,
            os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            commit = SourceCommit(checkout),
            tools = recordedTools,
            cabinets,
            summary = new
            {
                cabinetsPassed = cabinets.Count(cabinet => cabinet.Result == "passed"),
                cabinetsFailed = cabinets.Count(cabinet => cabinet.Result == "failed"),
                extractionsPassed = cabinets.Sum(cabinet =>
                    cabinet.Extractions.Count(cell => cell.Result == "passed")),
                extractionsFailed = cabinets.Sum(cabinet =>
                    cabinet.Extractions.Count(cell => cell.Result == "failed")),
                expectedDifferences = cabinets.Sum(cabinet =>
                    cabinet.Extractions.Count(cell => cell.Result == "expected difference")),
                notApplicable = cabinets.Sum(cabinet =>
                    cabinet.Extractions.Count(cell => cell.Result == "not applicable")),
            },
        }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }
}
