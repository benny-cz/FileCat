using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// A pattern for paths from the repository's root: <c>*</c> stands for any characters of one name, <c>?</c> for one of them,
/// and <c>**</c> for any number of folders. Case counts, on every system.
/// </summary>
internal sealed class Glob
{
    private readonly Regex _pattern;

    public Glob(string text)
    {
        Text = text;
        var pattern = new StringBuilder("^");
        for (int i = 0; i < text.Length; i++)
        {
            if (text.AsSpan(i).StartsWith("**/")) { pattern.Append("(?:[^/]+/)*"); i += 2; }
            else if (text.AsSpan(i).StartsWith("**")) { pattern.Append(".*"); i++; }
            else pattern.Append(text[i] switch { '*' => "[^/]*", '?' => "[^/]", var other => Regex.Escape(other.ToString()) });
        }
        _pattern = new Regex(pattern.Append("\\z").ToString(), RegexOptions.CultureInvariant);
    }

    public string Text { get; }

    public bool Matches(string path) => _pattern.IsMatch(path);
}

/// <summary>The files that one of some patterns matches and none of the others.</summary>
internal sealed class FileSet(IEnumerable<string> files, IEnumerable<string>? exclude = null)
{
    private readonly Glob[] _files = [.. files.Select(f => new Glob(f))];
    private readonly Glob[] _exclude = [.. (exclude ?? []).Select(f => new Glob(f))];

    public IEnumerable<string> Files => _files.Select(f => f.Text);
    public IEnumerable<string> Exclude => _exclude.Select(f => f.Text);

    public bool Contains(string path) => _files.Any(f => f.Matches(path)) && !Excludes(path);

    public bool Excludes(string path) => _exclude.Any(f => f.Matches(path));
}
