extern alias tool;

using System.Runtime.CompilerServices;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>eng/localization/parts.json</c> of this repository against its files (<c>CONVERSION_RULES.md</c> §8.4).</summary>
public sealed class PartsTests
{
    // The files without an area hold no text for people. A new kind of file here needs its reason.
    private static readonly FileSet s_withoutArea = new(
    [
        "src/FileCat.ArchiveWorker/**", // a worker process, whose output another process of FileCat's reads
        "src/FileCat.Terminal.CompatHost/*.cs", "src/FileCat.Terminal.PrivateHost/*.cs", "src/FileCat.Terminal.WindowsHost/*.cs", // they start the terminal and hold no text of their own
        "src/FileCat.Permissions.Linux/*.c", "src/FileCat.Permissions.Linux/*.h", // English by the main plan, §4.15
        "src/FileCat.App/MacOS/archive-worker-launcher.c", // English by the main plan, §4.15
        "src/FileCat.Archives.Rar15/**", // an independent library, whose errors FileCat.Archives words
    ]);

    private readonly Repository _repository = new(Repository.FindRoot(AppContext.BaseDirectory)!);
    private readonly PartsFile _parts;

    public PartsTests()
    {
        var findings = new Findings();
        _parts = PartsFile.Read(_repository, findings);
        Assert.Equal(0, findings.Errors);
        SdkCompiler.Load(_repository);
    }

    [Fact]
    public void Part_IDs_are_the_listed_ones() => Assert.Equal(
        ["L-B2a", "L-B2b", "L-B3a", "L-B3b", "L-B4a", "L-B4b", "L-B6a", "L-B6b", "L-B6c", "L-B7a", "L-B7b", "L-B8a", "L-B9a", "L-B10a", "L-B10b", "L-B11a", "L-B11b", "L-B12a", "L-B13a",
            "L-B14a", "L-B15a", "L-B15b", "L-B15c", "L-B16a"],
        _parts.Parts.Select(p => p.Id));

    [Fact]
    public void Every_product_file_belongs_to_exactly_one_part_and_gets_an_area()
    {
        string[] files = ProductFiles();
        Assert.True(files.Length > 1_500, $"Only {files.Length} files were found.");

        Assert.Equal([], files.Select(f => (File: f, Parts: string.Join(", ", _parts.PartsOf(f).Select(p => p.Id)))).Where(f => f.Parts.Length == 0 || f.Parts.Contains(',')));
        Assert.Equal([], files.Where(f => _parts.AreaOf(f) is null != s_withoutArea.Contains(f)));
    }

    [Fact]
    public void Every_area_belongs_to_exactly_one_part()
    {
        var areas = _parts.Areas.Select(a => (a.Component, a.Area)).Distinct().ToArray();

        Assert.Equal([], areas.Where(a => _parts.Parts.Count(p => p.Component == a.Component && p.Areas.Contains(a.Area)) > 1));
        Assert.Equal([], _parts.Parts.SelectMany(p => p.Areas.Select(a => (p.Component!, a))).Except(areas));
    }

    // The type is loaded only here, after the compiler that its members need.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private string[] ProductFiles() => [.. ProductCode.FilesOnDisk(_repository, ".cs", ".axaml", ".c", ".cpp", ".h", ".m", ".mm")];
}
