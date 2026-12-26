using System.Text.Json;

internal static partial class Program
{
    private sealed record MatrixRun(string Schema, string Mode, string Machine, string SourceMachine,
        string Commit, MatrixCabinet[] Cabinets);

    private static int CompareMatrix(string[] reports, string report)
    {
        if (reports.Length != 5 || File.Exists(report) || !Directory.Exists(Path.GetDirectoryName(report)))
            throw new ArgumentException("Compare needs three write reports, two Windows extract reports, and a new output path.");
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        MatrixRun[] runs = reports.Select(path =>
            JsonSerializer.Deserialize<MatrixRun>(File.ReadAllBytes(path), options) ??
                throw new InvalidDataException($"Empty matrix report: {path}")).ToArray();
        if (runs.Any(run => run.Schema != "filecat-cab-interop/1" ||
                run.Cabinets.Length == 0 || run.Cabinets.Any(cabinet => cabinet.Result != "passed")) ||
            runs.Select(run => run.Commit).Distinct(StringComparer.Ordinal).Count() != 1)
            throw new InvalidDataException("A matrix report failed or names another source commit.");
        MatrixRun[] writes = runs.Where(run => run.Mode == "write").ToArray();
        MatrixRun[] extracts = runs.Where(run => run.Mode == "extract").ToArray();
        if (writes.Length != 3 || extracts.Length != 2 ||
            !new[] { "linux-test", "macos-test", "windows-test" }
                .SequenceEqual(writes.Select(run => run.Machine)
                    .OrderBy(name => name, StringComparer.Ordinal)) ||
            writes.Any(run => run.Machine != run.SourceMachine) ||
            extracts.Any(run => run.Machine != "windows-test") ||
            !extracts.Select(run => run.SourceMachine).OrderBy(name => name, StringComparer.Ordinal)
                .SequenceEqual(new[] { "linux-test", "macos-test" }))
            throw new InvalidDataException("The five reports do not cover the three writers and two Windows cross-extractions.");

        string checkout = MatrixCheckout();
        string[] required = [.. MatrixCases(checkout).Select(test => test.File),
            "W-18-largest-stored.cab", "W-18-largest-raw-mszip.cab"];
        string[] crossExtractRequired = required.Where(file =>
            !file.StartsWith("W-18-", StringComparison.Ordinal)).ToArray();
        if (required.Distinct(StringComparer.Ordinal).Count() != required.Length)
            throw new InvalidDataException("Duplicate CAB matrix recipe.");
        var rows = new List<object>();
        var byMachine = writes.ToDictionary(run => run.Machine, StringComparer.Ordinal);
        var windows = Index(byMachine["windows-test"], required);
        foreach (MatrixRun run in writes)
        {
            var cabinets = Index(run, required);
            foreach (string file in required)
            {
                MatrixCabinet cabinet = cabinets[file];
                RequiredCells(cabinet, run.Machine == "windows-test",
                    run.Machine == "windows-test");
                if (file == "W-07-attributes.cab")
                {
                    rows.Add(new { sourceMachine = run.Machine, file, cabinet.Sha256,
                        comparison = "platform-specific" });
                    continue;
                }
                MatrixCabinet reference = windows[file];
                bool msZipWritten = file.StartsWith("W-02-", StringComparison.Ordinal) ||
                    file == "W-08-add-mszip.cab" || file == "W-10-delete-file.cab";
                if (msZipWritten)
                {
                    if (cabinet.TablesSha256 is null || reference.TablesSha256 is null ||
                        cabinet.TablesSha256 != reference.TablesSha256 ||
                        !MembersEqual(cabinet.Members, reference.Members))
                        throw new InvalidDataException($"Cross-platform MSZIP tables or members differ in {file}.");
                }
                else if (cabinet.Sha256 != reference.Sha256 || cabinet.Bytes != reference.Bytes ||
                    !MembersEqual(cabinet.Members, reference.Members))
                    throw new InvalidDataException($"Cross-platform CAB bytes differ in {file}.");
                rows.Add(new { sourceMachine = run.Machine, file, cabinet.Sha256,
                    comparison = msZipWritten ? "tables-and-members" : "identical-bytes" });
            }
        }
        foreach (MatrixRun run in extracts)
        {
            var cabinets = Index(run, crossExtractRequired);
            var source = Index(byMachine[run.SourceMachine], required);
            foreach (string file in crossExtractRequired)
            {
                MatrixCabinet cabinet = cabinets[file], written = source[file];
                if (cabinet.Sha256 != written.Sha256 || cabinet.Bytes != written.Bytes ||
                    !MembersEqual(cabinet.Members, written.Members))
                    throw new InvalidDataException($"The Windows cross-extraction used different cabinet bytes for {file}.");
                RequiredCells(cabinet, windows: true, extractLargest: false);
            }
        }
        using var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(output, new
        {
            schema = "filecat-cab-interop-comparison/1",
            commit = runs[0].Commit,
            reports = reports.Select(path => new { file = Path.GetFileName(path), sha256 = FileSha256(path) }),
            cabinetsPerMachine = required.Length,
            crossExtractCabinetsPerMachine = crossExtractRequired.Length,
            rows,
            result = "passed",
        }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Console.WriteLine(report);
        return 0;
    }

    private static Dictionary<string, MatrixCabinet> Index(MatrixRun run, string[] required)
    {
        Dictionary<string, MatrixCabinet> cabinets;
        try { cabinets = run.Cabinets.ToDictionary(cabinet => cabinet.File, StringComparer.Ordinal); }
        catch (ArgumentException error) { throw new InvalidDataException("Duplicate cabinet in a matrix report.", error); }
        if (!cabinets.Keys.OrderBy(name => name, StringComparer.Ordinal)
                .SequenceEqual(required.OrderBy(name => name, StringComparer.Ordinal)))
            throw new InvalidDataException($"{run.Machine}/{run.Mode} is missing a matrix cabinet.");
        return cabinets;
    }

    private static void RequiredCells(MatrixCabinet cabinet, bool windows, bool extractLargest)
    {
        bool skippedLargest = cabinet.Id == "W-18" && !extractLargest;
        string[] required = skippedLargest ? [] : windows ?
            ["expand", "extrac32", "explorer", "bsdtar", "7z"] : ["bsdtar"];
        if (cabinet.Extractions.Length != 5 ||
            cabinet.Extractions.Select(cell => cell.Tool).Distinct(StringComparer.Ordinal).Count() != 5)
            throw new InvalidDataException($"Incomplete extractor list for {cabinet.File}.");
        foreach (string tool in required)
        {
            MatrixExtraction cell = cabinet.Extractions.Single(value => value.Tool == tool);
            if (!cell.Present || !cell.Applicable ||
                cell.Result is not ("passed" or "expected difference"))
                throw new InvalidDataException($"Required {tool} cell failed for {cabinet.File}.");
        }
        if (!skippedLargest && cabinet.Extractions.Any(cell => cell.Present &&
                (!cell.Applicable || cell.Result is not ("passed" or "expected difference"))))
            throw new InvalidDataException($"An installed extractor failed for {cabinet.File}.");
        if (skippedLargest && cabinet.Extractions.Any(cell => cell.Applicable ||
                cell.Result != "not applicable"))
            throw new InvalidDataException($"W-18 was unexpectedly extracted in {cabinet.File}.");
    }

    private static bool MembersEqual(MatrixMember[] left, MatrixMember[] right) =>
        left.OrderBy(item => item.Name, StringComparer.Ordinal)
            .SequenceEqual(right.OrderBy(item => item.Name, StringComparer.Ordinal));
}
