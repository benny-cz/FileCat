using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// A file that is not C#, as a scanner reads it (<c>CONVERSION_RULES.md</c> §9.5): its text, its markers, and the report that
/// the scanner fills.
/// </summary>
internal sealed partial class ScannedFile
{
    private readonly List<int> _lineStarts = [0];
    private readonly List<Marker> _markers = [];
    private readonly bool _mayCoverFile;

    /// <param name="mayCoverFile">The files of this kind may have one marker for the whole file.</param>
    public ScannedFile(string path, string project, string text, bool mayCoverFile = false)
    {
        Text = text;
        Report = new FileReport(path, project) { Markers = _markers };
        _mayCoverFile = mayCoverFile;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') _lineStarts.Add(i + 1);
    }

    public string Text { get; }
    public FileReport Report { get; }

    public static ScannedFile Read(Repository repository, string path, string project, bool mayCoverFile = false) =>
        new(path, project, File.ReadAllText(repository.Full(path)), mayCoverFile);

    /// <summary>The line of a character, from 1.</summary>
    public int LineOf(int offset)
    {
        int line = _lineStarts.BinarySearch(offset);
        return line < 0 ? ~line : line + 1;
    }

    /// <summary>The offset at which a line starts.</summary>
    public int StartOf(int line) => _lineStarts[line - 1];

    /// <summary>Takes a comment, which may be a marker.</summary>
    /// <param name="comment">What the comment says, without the characters that make it one.</param>
    public void AddComment(string comment, int offset)
    {
        int line = LineOf(offset);
        if (Marker.Read(comment, Report.Path, line, Report.Findings) is not { } marker) return;
        if (marker.CoversFile && !_mayCoverFile)
            Report.Findings.Add(new Finding(Report.Path, line, 1, FindingLevel.Error, Marker.Rule, "a marker for a whole file is for C#, C and C++ sources"));
        else _markers.Add(marker);
    }

    /// <summary>Takes a text that people see, and counts it unless a marker covers it.</summary>
    /// <param name="first">The line on which the element or statement begins that holds the text; a marker stands on the line before.</param>
    public void Add(string rule, string sink, string text, int offset, int first)
    {
        int line = LineOf(offset), column = offset - _lineStarts[line - 1] + 1;
        var marker = _markers.FirstOrDefault(m => m.CoversFile || m.Line == first - 1);
        string which = marker is null ? rule : marker.Kind;
        Report.Texts.Add(new ProductText(Report.Path, line, column, which, "literal", sink, text, HasTwoWords(text), null));
        if (marker is null) Report.Findings.Add(new Finding(Report.Path, line, column, FindingLevel.Error, rule, $"the text {Findings.Quote(text)} is in no catalog"));
    }

    /// <summary>A marker covers the texts of an element of XML.</summary>
    public bool IsMarked(System.Xml.IXmlLineInfo element) => _markers.Any(m => m.CoversFile || m.Line == element.LineNumber - 1);

    /// <summary>Two pieces between white space hold a letter.</summary>
    public static bool HasTwoWords(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetter)) >= 2;

    /// <summary>The text of a literal of C, C++ or Pascal without the escapes that a person does not see.</summary>
    public static string Unescape(string literal) => Escape().Replace(literal, m => m.Value[1] switch
    {
        'n' => "\n",
        't' => "\t",
        'r' or '\n' or '\r' or '0' => "",
        'x' or 'u' or 'U' => new Rune(Convert.ToInt32(m.Value[2..], 16)).ToString(),
        var other => other.ToString(),
    });

    [GeneratedRegex(@"\\(?:x[0-9A-Fa-f]{1,4}|u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8}|\r\n|[\s\S])")]
    private static partial Regex Escape();
}
