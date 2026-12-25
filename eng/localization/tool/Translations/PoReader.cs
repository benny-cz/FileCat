using System.Globalization;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// Reads a translation file as gettext's tools and the editors write it: strings that go over several lines, references and
/// flags of other programs. What cannot be read is an error of rule V-01.
/// </summary>
internal sealed class PoReader
{
    private const string Rule = "V-01";

    private readonly SourceText _source;
    private readonly Findings _findings;
    private readonly List<PoEntry> _entries = [];
    private PoHeader? _header;
    private Draft _entry = new();
    private bool _isBroken;

    private PoReader(SourceText source, Findings findings) => (_source, _findings) = (source, findings);

    /// <summary>What has been read of the present entry.</summary>
    private sealed class Draft
    {
        public List<string> Comments { get; } = [];
        public List<string> Extracted { get; } = [];
        public List<string> Flags { get; } = [];
        public List<(StringBuilder Text, int Line)> Texts { get; } = [];
        public StringBuilder? Context { get; set; }
        public StringBuilder? English { get; set; }
        public StringBuilder? Plural { get; set; }
        public StringBuilder? Previous { get; set; }
        public StringBuilder? PreviousPlural { get; set; }
        public int Line { get; set; } = -1;
        public bool IsObsolete { get; set; }

        /// <summary>The entry has a finding. What else is wrong with it follows from that, mostly, and is not reported.</summary>
        public bool IsBroken { get; set; }

        /// <summary>What a line with a string alone continues.</summary>
        public StringBuilder? Last { get; set; }

        public bool HasKeywords => Line >= 0;
    }

    /// <summary>Null, with the findings, when the file cannot be read as a whole.</summary>
    public static PoFile? Read(SourceText source, Findings findings)
    {
        var reader = new PoReader(source, findings);
        string[] lines = source.Text.Split('\n');
        for (int i = 0; i < lines.Length; i++) reader.Read(lines[i].Trim(' ', '\t', '\r'), i);
        reader.Finish();
        reader.CheckIds();
        return reader._isBroken ? null : new PoFile { Header = reader._header, Entries = reader._entries };
    }

    private void Read(string line, int number)
    {
        if (line.Length == 0) return;
        if (line[0] != '#')
        {
            Content(line, number, isObsolete: false, isPrevious: false);
            return;
        }
        char kind = line.Length > 1 ? line[1] : ' ';
        string rest = line.Length > 2 ? line[2..].TrimStart(' ', '\t') : "";
        if (kind == '~')
        {
            if (rest.StartsWith('|')) Content(rest[1..].TrimStart(' ', '\t'), number, isObsolete: true, isPrevious: true);
            else if (rest.Length > 0) Content(rest, number, isObsolete: true, isPrevious: false);
            return;
        }
        // A comment stands before its entry, so one that follows a text belongs to the next entry.
        if (_entry.Texts.Count > 0 || _entry.IsBroken) Finish();
        switch (kind)
        {
            case '|': Content(rest, number, isObsolete: false, isPrevious: true); break;
            case '.': _entry.Extracted.Add(WithoutMark(line, 2)); break;
            case ',': _entry.Flags.AddRange(rest.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)); break;
            case ':': break; // the places in the code, which FileCat's files do not name
            default: _entry.Comments.Add(WithoutMark(line, 1)); break;
        }
    }

    private static string WithoutMark(string line, int length) => line.Length > length && line[length] == ' ' ? line[(length + 1)..] : line[length..];

    /// <summary>A line with a keyword and a string, or with a string that goes on.</summary>
    private void Content(string line, int number, bool isObsolete, bool isPrevious)
    {
        int quote = line.IndexOf('"');
        string keyword = quote < 0 ? line : line[..quote].TrimEnd(' ', '\t');
        if (quote < 0 || Unescaped(line[quote..], number) is not { } text)
        {
            if (quote < 0) Error(number, $"{Findings.Quote(line)} is no line of a translation file");
            return;
        }
        if (keyword.Length == 0)
        {
            if (_entry.Last is { } last) last.Append(text);
            else Error(number, "a string stands here without a keyword before it");
            return;
        }

        // The entry before is complete, and this line begins the next one.
        if (_entry.Texts.Count > 0 && (isPrevious || keyword is "msgctxt" or "msgid") || _entry.IsBroken && !isPrevious && keyword == "msgctxt") Finish();
        if (!isPrevious)
        {
            if (!_entry.HasKeywords) _entry.Line = number;
            else if (_entry.IsObsolete != isObsolete) Error(number, "an entry is partly obsolete");
            _entry.IsObsolete = isObsolete;
        }
        if (Start(keyword, text, number, isPrevious) is { } started) _entry.Last = started;
        else Error(number, $"{Findings.Quote((isPrevious ? "#| " : "") + keyword)} cannot stand here");
    }

    /// <summary>Null when the keyword is not known or stands in the wrong place.</summary>
    private StringBuilder? Start(string keyword, string text, int number, bool isPrevious)
    {
        var value = new StringBuilder(text);
        switch (keyword)
        {
            case "msgctxt" when isPrevious: return value; // an ID never changes, so the files have no old one
            case "msgid" when isPrevious && _entry.Previous is null: return _entry.Previous = value;
            case "msgid_plural" when isPrevious && _entry is { Previous: not null, PreviousPlural: null }: return _entry.PreviousPlural = value;
            case "msgctxt" when _entry is { Context: null, English: null }: return _entry.Context = value;
            case "msgid" when !isPrevious && _entry.English is null: return _entry.English = value;
            case "msgid_plural" when !isPrevious && _entry is { English: not null, Plural: null, Texts.Count: 0 }: return _entry.Plural = value;
        }
        if (isPrevious || _entry.English is null) return null;
        int form = keyword == "msgstr" && _entry.Plural is null ? 0
            : _entry.Plural is not null && keyword.StartsWith("msgstr[", StringComparison.Ordinal) && keyword[^1] == ']' && int.TryParse(keyword.AsSpan(7, keyword.Length - 8), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index
            : -1;
        // The forms stand in their order, and none is left out.
        if (form != _entry.Texts.Count) return null;
        _entry.Texts.Add((value, number));
        return value;
    }

    private void Finish()
    {
        // Comments at the end of the file belong to nothing.
        if (_entry is { HasKeywords: true, IsBroken: false }) Add(_entry);
        _entry = new Draft();
    }

    private void Add(Draft entry)
    {
        if (entry.English is not { } english || entry.Texts.Count == 0)
        {
            Error(entry.Line, "the entry has no “msgid” or no “msgstr”");
            return;
        }
        var texts = entry.Texts.Select(t => t.Text.ToString()).ToArray();
        if (entry.Context is null && english.Length == 0 && !entry.IsObsolete)
        {
            if (_header is not null) Error(entry.Line, "the file has a second header");
            _header = new PoHeader([.. texts[0].Split('\n').Where(f => f.Contains(':')).Select(f => KeyValuePair.Create(f[..f.IndexOf(':')].Trim(), f[(f.IndexOf(':') + 1)..].Trim()))])
            {
                Comments = entry.Comments, Line = entry.Line,
            };
            return;
        }
        if (entry.Context is null)
        {
            Error(entry.Line, "the entry has no “msgctxt”, which holds the ID of its message");
            return;
        }
        _entries.Add(new PoEntry
        {
            Id = entry.Context.ToString(),
            English = entry.Plural is null ? [english.ToString()] : [english.ToString(), entry.Plural.ToString()],
            Texts = texts,
            Comments = entry.Comments,
            Extracted = entry.Extracted,
            Flags = entry.Flags,
            Previous = entry.Previous is null ? null : entry.PreviousPlural is null ? [entry.Previous.ToString()] : [entry.Previous.ToString(), entry.PreviousPlural.ToString()],
            IsObsolete = entry.IsObsolete,
            Line = entry.Line,
            TextLines = [.. entry.Texts.Select(t => t.Line)],
        });
    }

    private void CheckIds()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in _entries.Where(e => !e.IsObsolete))
            if (!seen.Add(entry.Id)) Report(entry.Line, $"the entry {entry.Id} stands twice in the file");
    }

    /// <summary>The value of the strings on a line. Null, with a finding, when one is not closed or has an unknown escape.</summary>
    private string? Unescaped(string line, int number)
    {
        var text = new StringBuilder(line.Length);
        bool isOpen = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') isOpen = !isOpen;
            else if (!isOpen)
            {
                if (c is ' ' or '\t') continue;
                Error(number, $"{Findings.Quote(line[i..])} stands behind the string");
                return null;
            }
            else if (c != '\\') text.Append(c);
            else if (++i < line.Length && Escape(line[i]) is { } escaped) text.Append(escaped);
            else
            {
                Error(number, i < line.Length ? $"{Findings.Quote("\\" + line[i])} is no escape that FileCat's files use" : "the string is not closed");
                return null;
            }
        }
        if (!isOpen) return text.ToString();
        Error(number, "the string is not closed");
        return null;
    }

    private static char? Escape(char c) => c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '"' => '"', '\\' => '\\', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'v' => '\v', _ => null };

    private void Error(int line, string message)
    {
        if (!_entry.IsBroken) Report(line, message);
        _entry.IsBroken = true;
    }

    private void Report(int line, string message)
    {
        _isBroken = true;
        _findings.Error(_source, _source.Offset(line, 0), Rule, message);
    }
}
