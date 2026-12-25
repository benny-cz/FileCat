using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Every number the terminal shows is formatted in one way ("1,006", "1.5 MiB/s"): by <see cref="Fmt"/> in FileCat's texts, and
/// invariantly in data. A Mac's region grouped counts with no-break spaces that a LANG=C terminal drew as "1?006", and screens
/// mixed those with invariant counts.
/// </summary>
public sealed class TerminalNumberFormatTests
{
    /// <summary>
    /// A culture-dependent number format with no format provider: an interpolation hole or a ToString call with a
    /// standard grouping, fixed-point, percent, exponent, currency or general format and its precision ("N0", "F1"),
    /// or a custom format with a decimal or group separator ("0.0", "#,0"). Hex (X), plain or zero-padded digits and a
    /// Guid's "N" read the same in every culture.
    /// </summary>
    private static readonly Regex CultureNumber = new(
        @"\{[^{}""]+:(?:[NFPECG]\d+|[0#]*[.,][0#.,]*)\}|\.ToString\(""(?:[NFPECG]\d+|[0#]*[.,][0#.,]*)""\)",
        RegexOptions.CultureInvariant);

    internal static string? TerminalSource()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string source = Path.Combine(directory.FullName, "src", "FileCat.Terminal");
            if (File.Exists(Path.Combine(source, "FileCat.Terminal.csproj"))) return source;
        }
        return null;
    }

    [Fact]
    public void The_terminal_formats_no_number_in_the_current_culture()
    {
        if (TerminalSource() is not { } source)
        {
            Assert.Skip("The FileCat sources are not beside this test build.");
            return;
        }
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                foreach (Match match in CultureNumber.Matches(lines[i])) found.Add($"{relative}:{i + 1}: {match.Value}");
            }
        }
        Assert.Empty(found);
    }

    /// <summary>
    /// A count's noun agrees with its number ("1 root", "3 roots"), never "root(s)". Reviews of the captured pages found
    /// "1 item(s)" beside counts that agree; pages no review had captured still held 43 of them.
    /// </summary>
    [Fact]
    public void No_count_leaves_its_plural_open()
    {
        if (TerminalSource() is not { } source)
        {
            Assert.Skip("The FileCat sources are not beside this test build.");
            return;
        }
        var hedge = new Regex(@"[A-Za-z]\(s\)", RegexOptions.CultureInvariant);
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                foreach (Match match in hedge.Matches(lines[i])) found.Add($"{relative}:{i + 1}: {match.Value}");
            }
        }
        Assert.Empty(found);
    }

    [Fact]
    public void Counts_on_one_screen_are_all_grouped_as_the_region_groups_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("grouped-clipboard");
        for (int i = 0; i < 1006; i++)
            File.WriteAllBytes(Path.Join(fixture.Source, $"f{i:D4}.bin"), [0x4D]);

        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            fixture.Start();
            // FileCat's texts follow the regional format (rule E-09).
            string count = Fmt.Number(1006);
            Assert.True(fixture.WaitListed(count + " items"), fixture.Frame());
            fixture.Key("A", KeyMods.Ctrl);
            Assert.True(fixture.WaitFor(frame => frame.Contains(count + " marked", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("C", KeyMods.Ctrl);
            Assert.True(fixture.WaitFor(frame => frame.Contains($"Internal clipboard: {count} items to copy", StringComparison.Ordinal)),
                fixture.Frame());
            Assert.Empty(fixture.Journals());
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
            Assert.Equal(1006, Directory.GetFiles(fixture.Source).Length);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
}
