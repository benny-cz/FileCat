namespace FileCat.Tests;

/// <summary>
/// A fixture that the code before a change wrote, so that a test can say what the change must not alter. One line for each
/// record, its cells separated by tabs, the lines in ordinal order (<c>docs/design/localization/TESTS.md</c> §1).
/// </summary>
/// <param name="project">The test project that holds the file in its folder <c>Baseline</c>.</param>
/// <param name="name">The file's name.</param>
internal sealed class BaselineFile(string project, string name)
{
    /// <summary>With <c>FILECAT_WRITE_BASELINE=1</c> a test writes its fixture in place of comparing with it.</summary>
    public static bool IsWritten => Environment.GetEnvironmentVariable("FILECAT_WRITE_BASELINE") == "1";

    /// <summary>The name of this system in a fixture that has lines for each.</summary>
    public static string ThisSystem => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    /// <summary>The lines of the copy beside the test program, each cut into its cells. An absent text is an empty cell.</summary>
    public string[][] Read() => [.. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baseline", name)).Select(Cells)];

    /// <summary>Replaces this system's lines in the repository's file and leaves the other systems' lines as they are.</summary>
    /// <param name="lines">The cells of each line; null is an absent text.</param>
    /// <param name="systemColumn">Where the system's name stands in a line; null for a fixture that is the same on every system.</param>
    public void Write(IEnumerable<string?[]> lines, int? systemColumn = null)
    {
        string path = Path.Combine(CatalogForTests.Root, "tests", project, "Baseline", name);
        string[] others = systemColumn is { } column && File.Exists(path)
            ? [.. File.ReadAllLines(path).Where(line => Cells(line)[column] != ThisSystem)] : [];
        string[] all = [.. others, .. lines.Select(cells => string.Join('\t', cells.Select(Written)))];
        Array.Sort(all, StringComparer.Ordinal);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(all.Select(line => line + "\n")));
    }

    private static string Written(string? cell) => (cell ?? "").Replace(@"\", @"\\", StringComparison.Ordinal)
        .Replace("\t", @"\t", StringComparison.Ordinal).Replace("\n", @"\n", StringComparison.Ordinal);

    private static string[] Cells(string line) => [.. line.Split('\t').Select(Read)];

    private static string Read(string cell)
    {
        if (!cell.Contains('\\')) return cell;
        var text = new System.Text.StringBuilder(cell.Length);
        for (int i = 0; i < cell.Length; i++)
            text.Append(cell[i] != '\\' ? cell[i] : cell[++i] switch { 't' => '\t', 'n' => '\n', var other => other });
        return text.ToString();
    }
}
