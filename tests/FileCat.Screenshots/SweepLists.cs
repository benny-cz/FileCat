using System.Text.RegularExpressions;

namespace FileCat.Screenshots;

/// <summary>The commands that a sweep does not run, each with its reason (<c>sweep-skip.txt</c>).</summary>
internal static class SweepSkips
{
    public const string FileName = "sweep-skip.txt";

    /// <summary>One line per command: its ID, a tab and the reason. A line that begins with <c>#</c> is a comment.</summary>
    public static IReadOnlyList<(string Command, string Reason)> Read(string file)
    {
        var result = new List<(string, string)>();
        foreach (string line in SweepFile.Lines(file))
        {
            int tab = line.IndexOf('\t');
            if (tab <= 0) throw new InvalidDataException($"{file}: \"{line}\" has no tab between the command and the reason.");
            result.Add((line[..tab], line[(tab + 1)..].Trim()));
        }
        return result;
    }
}

/// <summary>
/// Which texts on the screen are names, paths, numbers and values, not FileCat's wording (<c>sweep-data.txt</c>): one entry
/// per line, <c>=</c> and a whole text, or <c>~</c> and a regular expression for a whole text.
/// </summary>
internal sealed class SweepData
{
    public const string FileName = "sweep-data.txt";

    private readonly HashSet<string> _texts = new(StringComparer.Ordinal);
    private readonly List<Regex> _forms = [];

    public static SweepData Read(string file)
    {
        var data = new SweepData();
        foreach (string line in SweepFile.Lines(file))
        {
            if (line[0] == '=') data._texts.Add(line[1..]);
            else if (line[0] == '~') data._forms.Add(new Regex($@"\A(?:{line[1..]})\z", RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1)));
            else throw new InvalidDataException($"{file}: \"{line}\" begins with neither = nor ~.");
        }
        return data;
    }

    public bool Holds(string text)
    {
        string whole = text.Trim();
        return whole.Length == 0 || _texts.Contains(whole) || _forms.Exists(form => form.IsMatch(whole));
    }
}

internal static class SweepFile
{
    /// <summary>The lines of a list, without the empty ones and the comments.</summary>
    public static IEnumerable<string> Lines(string file) => File.ReadLines(file).Select(line => line.TrimEnd()).Where(line => line.Length > 0 && line[0] != '#');
}
