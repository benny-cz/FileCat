using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tests.Support;

/// <summary>
/// The rows of <c>Data/formatting</c>, which hold what the tables of <c>docs/design/localization/FORMATTING.md</c> say. A
/// character that a person cannot see, or cannot tell from a space, is written as its code there: "{00A0}".
/// </summary>
internal static partial class TestRows
{
    /// <summary>
    /// The rows of one section, which is their first column, without that column. A row with data of the system's own names the
    /// systems that it is for: "counts@macos".
    /// </summary>
    public static IEnumerable<object[]> Of(string file, string section) => Read(file).Where(r => IsOf(section, r[0].Split('@'))).Select(r => r[1..]);

    private static bool IsOf(string section, string[] column) =>
        column[0] == section && (column.Length == 1 || column[1].Split(',').Any(OperatingSystem.IsOSPlatform));

    public static IEnumerable<string[]> Read(string file) =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "formatting", file + ".tsv")).Where(l => !l.StartsWith('#')).Select(l => l.Split('\t'));

    /// <summary>The text that a cell stands for.</summary>
    public static string Text(string cell) => Code.Replace(cell, m => ((char)ushort.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

    /// <summary>The cell for a text, so that a failing test shows the characters that differ.</summary>
    public static string Cell(string text)
    {
        var cell = new StringBuilder();
        foreach (char c in text)
        {
            if (c == ' ' || !(char.IsWhiteSpace(c) || char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse)) cell.Append(c);
            else cell.Append(CultureInfo.InvariantCulture, $"{{{(int)c:X4}}}");
        }
        return cell.ToString();
    }

    [GeneratedRegex(@"\{([0-9A-F]{4})\}")]
    private static partial Regex Code { get; }
}
