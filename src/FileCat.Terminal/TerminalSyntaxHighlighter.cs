namespace FileCat.Terminal;

/// <summary>
/// A small, linear, bounded lexer for the terminal viewer. It deliberately accepts only the seven qualified file types;
/// arbitrary TextMate grammars and native regular expressions are not run on a held file's bytes.
/// </summary>
internal static class TerminalSyntaxHighlighter
{
    internal const int MaximumLineCharacters = 4096;
    internal const int MaximumTokensPerLine = 256;
    internal const int MaximumDelimiterCharacters = 64;
    internal const int GrammarRevision = 1;

    internal enum Language { CSharp, Json, Xml, Markdown, Shell, Python, PowerShell }
    internal enum Kind { Comment, Keyword, String, Number, Type, Punctuation, Error }
    internal enum Mode { Normal, LineComment, BlockComment, Quote, VerbatimQuote, TripleQuote, HereDoc, HereString, Fence, Disabled }
    internal readonly record struct State(Mode Mode, string? Delimiter = null, int LineCharacters = 0)
    {
        internal static State Normal => new(Mode.Normal);
        internal static State Disabled => new(Mode.Disabled);
    }
    internal readonly record struct Token(int Start, int End, Kind Kind);
    internal readonly record struct Result(IReadOnlyList<Token> Tokens, State Next, bool Complete);

    private static readonly HashSet<string> CSharpWords = new(StringComparer.Ordinal)
    {
        "using", "namespace", "class", "struct", "record", "interface", "enum", "public", "private", "protected",
        "internal", "static", "readonly", "const", "new", "return", "if", "else", "for", "foreach", "while", "switch",
        "case", "default", "try", "catch", "finally", "throw", "async", "await", "var", "void", "int", "long",
        "string", "bool", "null", "true", "false", "this", "base", "is", "as", "in", "out", "ref", "get", "set",
    };
    private static readonly HashSet<string> PythonWords = new(StringComparer.Ordinal)
    {
        "def", "class", "import", "from", "as", "return", "if", "elif", "else", "for", "while", "in", "is",
        "not", "and", "or", "try", "except", "finally", "raise", "with", "yield", "async", "await", "pass",
        "break", "continue", "None", "True", "False", "lambda", "global", "nonlocal",
    };
    private static readonly HashSet<string> ShellWords = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "fi", "for", "while", "until", "do", "done", "case", "esac", "in",
        "function", "return", "export", "local", "readonly", "set", "unset", "source",
    };
    private static readonly HashSet<string> PowerShellWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "function", "param", "begin", "process", "end", "if", "elseif", "else", "foreach", "for", "while",
        "switch", "try", "catch", "finally", "throw", "return", "break", "continue", "class", "enum",
        "using", "namespace", "true", "false", "null",
    };

    internal static Language? ForPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" or ".csx" => Language.CSharp,
        ".json" => Language.Json,
        ".xml" or ".xaml" or ".svg" => Language.Xml,
        ".md" or ".markdown" => Language.Markdown,
        ".sh" or ".bash" or ".zsh" => Language.Shell,
        ".py" or ".pyw" => Language.Python,
        ".ps1" or ".psm1" or ".psd1" => Language.PowerShell,
        _ => null,
    };

    /// <summary>Tokenize one bounded logical-line segment; a segment that reaches the hard line cap becomes plain.</summary>
    internal static Result Parse(Language language, string line, State before, bool completeLine = true)
    {
        if (before.Mode == Mode.Disabled || line.Length > MaximumLineCharacters - before.LineCharacters ||
            !completeLine && line.Length >= MaximumLineCharacters - before.LineCharacters)
            return new([], State.Disabled, false);
        var tokens = new List<Token>();
        Result Finish(State next) => new(tokens,
            next.Mode == Mode.LineComment && completeLine ? State.Normal :
            next with { LineCharacters = completeLine ? 0 : before.LineCharacters + line.Length }, true);
        void Add(int from, int to, Kind kind)
        {
            if (from >= to || tokens.Count >= MaximumTokensPerLine) return;
            tokens.Add(new(from, to, kind));
        }
        int n = line.Length, i = 0;
        State state = before;
        if (state.Mode == Mode.LineComment)
        {
            Add(0, n, Kind.Comment);
            return Finish(state);
        }
        if (state.Mode == Mode.HereDoc)
        {
            if (!completeLine) return new([], State.Disabled, false);
            bool end = before.LineCharacters == 0 && line.TrimStart('\t').Equals(state.Delimiter, StringComparison.Ordinal);
            Add(0, n, end ? Kind.Punctuation : Kind.String);
            return Finish(end ? State.Normal : state);
        }
        if (state.Mode == Mode.HereString)
        {
            if (!completeLine) return new([], State.Disabled, false);
            bool end = before.LineCharacters == 0 && line.Trim().Equals(state.Delimiter, StringComparison.Ordinal);
            Add(0, n, end ? Kind.Punctuation : Kind.String);
            return Finish(end ? State.Normal : state);
        }
        if (state.Mode == Mode.Fence)
        {
            if (!completeLine) return new([], State.Disabled, false);
            bool end = before.LineCharacters == 0 && line.TrimStart().StartsWith(state.Delimiter!, StringComparison.Ordinal);
            Add(0, n, end ? Kind.Punctuation : Kind.String);
            return Finish(end ? State.Normal : state);
        }
        if (language == Language.Markdown && before.LineCharacters == 0 && line.TrimStart() is { } trimmed)
        {
            int margin = n - trimmed.Length;
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                if (!completeLine) return new([], State.Disabled, false);
                string fence = trimmed[..3];
                Add(margin, n, Kind.Punctuation);
                return Finish(new(Mode.Fence, fence));
            }
            if (trimmed.StartsWith('#') && (trimmed.Length == 1 || trimmed[1] == ' '))
            {
                Add(margin, n, Kind.Keyword);
                return Finish(State.Normal);
            }
        }
        string? pendingHereDoc = null;
        while (i < n)
        {
            int start = i;
            if (state.Mode == Mode.BlockComment)
            {
                string close = language switch { Language.Xml => "-->", Language.PowerShell => "#>", _ => "*/" };
                int at = line.IndexOf(close, i, StringComparison.Ordinal);
                i = at < 0 ? n : at + close.Length;
                Add(start, i, Kind.Comment);
                if (at >= 0) state = State.Normal;
                continue;
            }
            if (state.Mode is Mode.Quote or Mode.VerbatimQuote or Mode.TripleQuote)
            {
                string quote = state.Delimiter ?? "\"";
                if (state.Mode == Mode.TripleQuote)
                {
                    int at = line.IndexOf(quote, i, StringComparison.Ordinal);
                    i = at < 0 ? n : at + quote.Length;
                    Add(start, i, Kind.String);
                    if (at >= 0) state = State.Normal;
                    continue;
                }
                bool closed = false;
                while (i < n)
                {
                    if (state.Mode == Mode.VerbatimQuote && i + 1 < n && line[i] == '"' && line[i + 1] == '"')
                    { i += 2; continue; }
                    if (state.Mode == Mode.Quote && line[i] == '\\' && i + 1 < n) { i += 2; continue; }
                    if (line[i++] == quote[0]) { closed = true; break; }
                }
                Add(start, i, Kind.String);
                if (closed) state = State.Normal;
                else if (language is Language.CSharp or Language.Json or Language.Xml) state = State.Normal;
                continue;
            }
            if (language == Language.CSharp && i + 1 < n && line.AsSpan(i).StartsWith("//"))
            { Add(i, n, Kind.Comment); state = new(Mode.LineComment); break; }
            if (language == Language.CSharp && i + 1 < n && line.AsSpan(i).StartsWith("/*"))
            { state = new(Mode.BlockComment); continue; }
            if (language == Language.Xml && line.AsSpan(i).StartsWith("<!--"))
            { state = new(Mode.BlockComment); continue; }
            if (language == Language.PowerShell && line.AsSpan(i).StartsWith("<#"))
            { state = new(Mode.BlockComment); continue; }
            if ((language is Language.Shell or Language.Python or Language.PowerShell) && line[i] == '#' &&
                (language != Language.Shell || i == 0 || char.IsWhiteSpace(line[i - 1]) || line[i - 1] == ';'))
            { Add(i, n, Kind.Comment); state = new(Mode.LineComment); break; }
            if (language == Language.PowerShell && (line.AsSpan(i).StartsWith("@\"") ||
                line.AsSpan(i).StartsWith("@'")))
            {
                if (!completeLine) return new([], State.Disabled, false);
                string close = line[i + 1] == '"' ? "\"@" : "'@";
                Add(i, n, Kind.String);
                return Finish(new(Mode.HereString, close));
            }
            if (language == Language.Shell && line.AsSpan(i).StartsWith("<<"))
            {
                int p = i + 2;
                if (p < n && line[p] == '-') p++;
                while (p < n && char.IsWhiteSpace(line[p])) p++;
                int from = p;
                if (p < n && line[p] is '\'' or '"')
                {
                    char quote = line[p++]; from = p;
                    while (p < n && line[p] != quote) p++;
                    pendingHereDoc = line[from..p];
                    if (p < n) p++;
                }
                else
                {
                    while (p < n && (char.IsAsciiLetterOrDigit(line[p]) || line[p] == '_')) p++;
                    pendingHereDoc = line[from..p];
                }
                if (pendingHereDoc.Length > MaximumDelimiterCharacters || !completeLine)
                    return new([], State.Disabled, false);
                if (pendingHereDoc.Length > 0) { Add(i, p, Kind.Punctuation); i = p; continue; }
            }
            if (language == Language.Python && (line.AsSpan(i).StartsWith("\"\"\"") || line.AsSpan(i).StartsWith("'''")) ||
                language == Language.CSharp && line.AsSpan(i).StartsWith("\"\"\""))
            {
                string delimiter = line.Substring(i, 3);
                int close = line.IndexOf(delimiter, i + 3, StringComparison.Ordinal);
                i = close < 0 ? n : close + 3;
                Add(start, i, Kind.String);
                state = close < 0 ? new(Mode.TripleQuote, delimiter) : State.Normal;
                continue;
            }
            if (language == Language.CSharp && line.AsSpan(i).StartsWith("@\""))
            {
                i += 2;
                bool closed = false;
                while (i < n)
                {
                    if (i + 1 < n && line[i] == '"' && line[i + 1] == '"') { i += 2; continue; }
                    if (line[i++] == '"') { closed = true; break; }
                }
                Add(start, i, Kind.String);
                state = closed ? State.Normal : new(Mode.VerbatimQuote, "\"");
                continue;
            }
            if (line[i] == '"' || line[i] == '\'' && language != Language.Json)
            {
                char quote = line[i++];
                bool closed = false;
                while (i < n)
                {
                    if (line[i] == '\\' && i + 1 < n) { i += 2; continue; }
                    if (line[i++] == quote) { closed = true; break; }
                }
                Add(start, i, Kind.String);
                state = closed || language is Language.CSharp or Language.Json or Language.Xml ? State.Normal
                    : new(Mode.Quote, quote.ToString());
                continue;
            }
            if (char.IsAsciiDigit(line[i]))
            {
                i++;
                while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '.' or '_')) i++;
                Add(start, i, Kind.Number);
                continue;
            }
            if (char.IsLetter(line[i]) || line[i] == '_')
            {
                i++;
                while (i < n && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                string word = line[start..i];
                bool keyword = language switch
                {
                    Language.CSharp => CSharpWords.Contains(word), Language.Json => word is "true" or "false" or "null",
                    Language.Shell => ShellWords.Contains(word), Language.Python => PythonWords.Contains(word),
                    Language.PowerShell => PowerShellWords.Contains(word), _ => false,
                };
                if (keyword) Add(start, i, Kind.Keyword);
                else if (language == Language.Xml && (start > 0 && line[start - 1] == '<' ||
                    start > 1 && line[start - 2] == '<' && line[start - 1] == '/'))
                    Add(start, i, Kind.Type);
                else if (language is Language.CSharp or Language.Python or Language.PowerShell && char.IsUpper(word[0]))
                    Add(start, i, Kind.Type);
                continue;
            }
            if (language == Language.Json && !char.IsWhiteSpace(line[i]) && "{}[]:,.-+".IndexOf(line[i]) < 0)
                Add(i, i + 1, Kind.Error);
            else if ("{}[]():,.;<>/=$@#*+-|&!?`".IndexOf(line[i]) >= 0)
                Add(i, i + 1, Kind.Punctuation);
            i++;
        }
        if (tokens.Count >= MaximumTokensPerLine) return new([], State.Disabled, false);
        if (pendingHereDoc is not null) state = new(Mode.HereDoc, pendingHereDoc);
        return Finish(state);
    }
}
