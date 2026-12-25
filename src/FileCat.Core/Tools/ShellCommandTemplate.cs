using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Tools;

/// <summary>
/// A "Run through the shell" command expanded for cmd.exe or /bin/sh (H-19): each placeholder's value is quoted for that
/// shell so that it reaches the program exactly as written, inside one argument, or the expansion carries a problem that
/// says why it cannot. FileCat quotes the values; where the command's own text would undo that quoting (a placeholder
/// inside quotes the command writes, or right after an escape character), the placeholder is refused instead.
/// </summary>
internal static class ShellCommandTemplate
{
    internal readonly record struct Expansion(string Line, LocalizedText? Problem);

    private readonly record struct Substitution(string Key, IReadOnlyList<string> Values, bool IsList = false,
        bool IsName = false, bool IsAvailable = true)
    {
        internal int Length => Key.Length;
    }

    /// <summary>
    /// For cmd.exe, run as <c>cmd.exe /d /v:off /s /c "&lt;line&gt;"</c> with the line passed raw. A placeholder must stand
    /// outside the command's own quotes, not touch one of its quotes, and not follow an escaping <c>^</c>; before it the
    /// command must not write a quote that cmd.exe and programs read differently (<c>\"</c>, <c>^"</c>, or <c>""</c>
    /// inside quotes), because cmd.exe would then see FileCat's quotes in other places than the program does.
    /// </summary>
    internal static Expansion ExpandCmd(string template, IReadOnlyDictionary<string, string> values) =>
        ExpandCmd(template, i => BraceSubstitution(template, i, values));

    private static Expansion ExpandCmd(string template, Func<int, Substitution?> substitute, int limit = int.MaxValue)
    {
        var line = new StringBuilder(template.Length + 32);
        LocalizedText? problem = null;
        string? divergent = null, previousPlaceholder = null;
        // A command that writes '%' itself gets every value quoted: a plain one could otherwise name a variable between two.
        bool quoteAll = template.Contains('%', StringComparison.Ordinal);
        bool inQuotes = false;      // cmd.exe's quote state, as the command's own text leaves it
        bool escaped = false;       // the previous character is a ^ that escapes this one (outside quotes)
        bool wordStart = true;      // this position starts an argument as a program splits its command line
        bool closedSpan = false;    // the previous character is a quote that closed a quoted span
        bool closedByValue = false; // the line ends with the closing quote of a value (see ShellQuoting.AppendCmd)
        bool valueEnd = false;      // the previous character ends a placeholder's value
        int backslashes = 0;        // backslashes the command writes just before this position
        for (int i = 0; i < template.Length;)
        {
            if (substitute(i) is { } substitution)
            {
                string placeholder = substitution.Key;
                if (inQuotes) problem ??= ToolsMsg.PlaceholderInsideQuotesCmdText(placeholder);
                else if (escaped) problem ??= ToolsMsg.PlaceholderFollowsWhichWouldEscapeQuoteText(placeholder);
                else if (i > 0 && template[i - 1] == '"') problem ??= ToolsMsg.TouchesQuoteText(placeholder);
                else if (divergent is not null) problem ??= divergent == DoubledQuote
                    ? ToolsMsg.DoubledQuoteBeforePlaceholderText(placeholder) : ToolsMsg.QuoteBeforePlaceholderText(divergent, placeholder);
                problem ??= CheckSubstitution(template, i, substitution);
                foreach (string value in substitution.Values)
                {
                    var dash = LeadingDash(substitution, value, wordStart, ".\\", out string written);
                    problem ??= dash;
                    ShellQuoting.AppendCmd(line, written, ref closedByValue, quoteAll);
                    if (substitution.IsList) { line.Append(' '); closedByValue = false; }
                    if (line.Length > limit) return TooLong();
                }
                if (substitution.IsList && substitution.Values.Count > 0) line.Length--;
                i += substitution.Length;
                previousPlaceholder = placeholder;
                valueEnd = true;
                wordStart = escaped = closedSpan = false;
                backslashes = 0;
                continue;
            }
            char c = template[i++];
            bool afterValue = valueEnd;
            valueEnd = false;
            line.Append(c);
            closedByValue = false;
            if (c == '"')
            {
                if (afterValue) problem ??= ToolsMsg.TouchesQuoteText(previousPlaceholder!);
                bool literal = !inQuotes && escaped; // ^" outside quotes: a literal quote to cmd.exe, a quote to programs
                if (literal) divergent ??= "^\"";
                else if (backslashes % 2 == 1) divergent ??= "\\\""; // a literal quote to programs, a quote to cmd.exe
                else if (!inQuotes && closedSpan) divergent ??= DoubledQuote; // programs read "" there as a literal quote
                bool wasInQuotes = inQuotes;
                if (!literal) inQuotes = !inQuotes;
                closedSpan = wasInQuotes && !inQuotes;
                escaped = wordStart = false;
            }
            else if (c == '^' && !inQuotes && !escaped)
            {
                escaped = true;
                wordStart = closedSpan = false;
            }
            else
            {
                // A caret-escaped space is a literal space to cmd.exe, but programs still split their command line there.
                wordStart = !inQuotes && (c is ' ' or '\t' || !escaped && c is '&' or '|' or '<' or '>' or '(' or ')');
                escaped = closedSpan = false;
            }
            backslashes = c == '\\' ? backslashes + 1 : 0;
            if (line.Length > limit) return TooLong();
        }
        return new Expansion(line.ToString(), problem);
    }

    /// <summary>
    /// For <c>/bin/sh -c</c>: each value single-quoted. A placeholder must stand outside the command's own quotes and
    /// backquotes, and not follow an escaping backslash, a <c>$</c> (which would expand a bare value, or read
    /// <c>$'…'</c> as escapes in bash) or a <c>~</c> (a home folder).
    /// </summary>
    internal static Expansion ExpandPosix(string template, IReadOnlyDictionary<string, string> values) =>
        ExpandPosix(template, i => BraceSubstitution(template, i, values));

    private static Expansion ExpandPosix(string template, Func<int, Substitution?> substitute, int limit = int.MaxValue,
        bool terminal = false)
    {
        var line = new StringBuilder(template.Length + 32);
        LocalizedText? problem = null;
        bool inSingle = false, inDouble = false, inBackquote = false, escaped = false, wordStart = true;
        // bash reads $'…' as one string with escapes and dash as $ and a quoted string; a here-document's lines expand
        // $( ) and backquotes. After either, FileCat cannot quote a value (review round 5).
        bool dollarQuote = false, heredoc = false, inHeredoc = false, complexExpansion = false;
        char previous = '\0';
        bool previousEscaped = false;
        for (int i = 0; i < template.Length;)
        {
            if (substitute(i) is { } substitution)
            {
                string placeholder = substitution.Key;
                if (terminal && placeholder == "%%" && substitution.Values is ["%"] && !complexExpansion)
                {
                    // A percent has no POSIX quoting role. This also permits e.g. printf '%%s'.
                    line.Append('%');
                    if (line.Length > limit) return TooLong();
                    i += 2;
                    previous = '%';
                    previousEscaped = escaped;
                    wordStart = escaped = false;
                    continue;
                }
                if (dollarQuote) problem ??= ToolsMsg.PlaceholderFollowsWhichShellsReadDifferentlyText(placeholder);
                else if (inHeredoc) problem ??= ToolsMsg.PlaceholderInsideHereDocumentText(placeholder, "$( )");
                else if (complexExpansion) problem ??= ToolsMsg.FilenamePlaceholderFollowsParameterArithmeticText;
                else if (inSingle || inDouble) problem ??= ToolsMsg.PlaceholderInsideQuotesPosixText(placeholder);
                else if (inBackquote) problem ??= ToolsMsg.PlaceholderInsideBackquotesText(placeholder, "$(…)");
                else if (escaped) problem ??= ToolsMsg.PlaceholderFollowsBackslashWhichWouldEscapeText(placeholder);
                else if ((previous == '$' && !previousEscaped) || (previous == '{' && i >= 2 && template[i - 2] == '$'))
                    problem ??= ToolsMsg.PlaceholderFollowsSoShellWouldExpandText(placeholder);
                else if (previous == '~' && !previousEscaped) problem ??= ToolsMsg.PlaceholderFollowsWhichShellCouldExpandText(placeholder);
                problem ??= CheckSubstitution(template, i, substitution);
                foreach (string value in substitution.Values)
                {
                    var dash = LeadingDash(substitution, value, wordStart, "./", out string written);
                    problem ??= dash;
                    line.Append(ShellQuoting.QuotePosix(written));
                    if (substitution.IsList) line.Append(' ');
                    if (line.Length > limit) return TooLong();
                }
                if (substitution.IsList && substitution.Values.Count > 0) line.Length--;
                i += substitution.Length;
                wordStart = escaped = previousEscaped = false;
                previous = '\0';
                continue;
            }
            char c = template[i++];
            line.Append(c);
            bool wasEscaped = escaped;
            escaped = false;
            if (terminal && !inSingle && !inDouble && !wasEscaped &&
                (c == '$' && (template.AsSpan(i).StartsWith("((", StringComparison.Ordinal) ||
                    i < template.Length && template[i] == '{') ||
                 c == '<' && i < template.Length && template[i] == '<')) complexExpansion = true;
            if (inSingle) inSingle = c != '\'';
            else if (!wasEscaped && c == '\\') escaped = true;
            else if (!wasEscaped && c == '\'' && !inDouble) inSingle = true;
            else if (!wasEscaped && c == '"') inDouble = !inDouble;
            else if (!wasEscaped && c == '`') inBackquote = !inBackquote;
            if (c == '\'' && inSingle && previous == '$' && !previousEscaped) dollarQuote = true;
            if (c == '<' && previous == '<' && !previousEscaped && !wasEscaped && !inSingle && !inDouble) heredoc = true;
            if (c == '\n' && heredoc && !inSingle && !inDouble) inHeredoc = true;
            wordStart = !inSingle && !inDouble && !wasEscaped && c is ' ' or '\t' or '\n' or ';' or '&' or '|' or '(' or ')' or '<' or '>';
            previous = c;
            previousEscaped = wasEscaped;
            if (line.Length > limit) return TooLong();
        }
        return new Expansion(line.ToString(), problem);
    }

    /// <summary>A placeholder FileCat knows at <paramref name="i"/>; anything else in braces is the command's own text.</summary>
    private static Substitution? BraceSubstitution(string template, int i, IReadOnlyDictionary<string, string> values)
    {
        if (template[i] != '{') return null;
        int close = template.IndexOf('}', i);
        if (close < 0) return null;
        string key = template[i..(close + 1)];
        return values.TryGetValue(key, out string? found) ? new(key, [found], IsName: key is "{name}" or "{stem}") : null;
    }

    internal static Expansion ExpandTerminal(string template, bool windows, string? focused, Func<IReadOnlyList<string>> getMarked,
        IReadOnlyList<(int Start, int Length)> inserted, int limit)
    {
        if (template.Any(char.IsControl)) return new("", ToolsMsg.CommandCannotContainControlCharactersText);
        int end = 0;
        foreach (var literal in inserted)
        {
            if (literal.Start < end || literal.Length < 1 || literal.Start > template.Length - literal.Length)
                return new("", ToolsMsg.InsertedNameNoLongerMatchesCommandText);
            end = literal.Start + literal.Length;
        }
        int nextLiteral = 0;
        IReadOnlyList<string>? marked = null;
        Substitution? At(int i)
        {
            if (nextLiteral < inserted.Count && inserted[nextLiteral] is { } literal && literal.Start == i)
            {
                nextLiteral++;
                string name = template.Substring(i, literal.Length);
                return new(name, [name], IsName: true);
            }
            if (template[i] != '%' || i + 1 >= template.Length ||
                nextLiteral < inserted.Count && inserted[nextLiteral].Start == i + 1) return null;
            if (template[i + 1] == '%') return new("%%", ["%"]);
            if (i + 2 < template.Length && (template[i + 2] == '_' || char.IsLetterOrDigit(template, i + 2))) return null;
            return template[i + 1] switch
            {
                'f' => new("%f", focused is null ? [] : [focused], IsName: true, IsAvailable: focused is not null),
                's' => Marked(),
                _ => null,
            };
        }
        Substitution Marked()
        {
            marked ??= getMarked();
            return new("%s", marked, IsList: true, IsName: true, IsAvailable: marked.Count != 0);
        }
        return windows ? ExpandCmd(template, At, limit) : ExpandPosix(template, At, limit, terminal: true);
    }

    private static Expansion TooLong() => new("", ToolsMsg.ExpandedCommandTooLongThisShellText);

    private static LocalizedText? CheckSubstitution(string template, int index, Substitution substitution)
    {
        if (!substitution.IsAvailable)
            return substitution.IsList ? ToolsMsg.SRequiresVisibleMarkedItemsText : ToolsMsg.FRequiresFocusedItemOtherThanText;
        if (substitution.IsList && (index > 0 && template[index - 1] != ' ' ||
            index + substitution.Length < template.Length && template[index + substitution.Length] != ' '))
            return ToolsMsg.SMustSeparateWordWithSpaceText;
        return substitution.IsName && substitution.Key is not ("{name}" or "{stem}") &&
            substitution.Values.Any(value => value.Any(char.IsControl))
            ? ToolsMsg.SelectedNameContainsControlCharacterText : null;
    }

    /// <summary>
    /// A value that starts with '-' could be read as an option. Where <c>{name}</c> or <c>{stem}</c> starts a word it is
    /// written with its folder (<c>.\</c> or <c>./</c>), added before quoting; anywhere else such a value is refused, as
    /// program mode refuses it at the start of a token.
    /// </summary>
    private static LocalizedText? LeadingDash(Substitution substitution, string value, bool wordStart, string folder, out string written)
    {
        written = value;
        if (!value.StartsWith('-')) return null;
        if (wordStart && substitution.IsName)
        {
            written = folder + value;
            return null;
        }
        string placeholder = substitution.Key;
        if (substitution.IsName && placeholder is not ("{name}" or "{stem}"))
            return ToolsMsg.NameBeginsWithPutItAtText;
        return substitution.IsName
            ? ToolsMsg.ValueStartsWithPlaceholderDoesNotText(value, placeholder, folder)
            : ToolsMsg.ValueStartsWithSoProgramCouldReadText(value, placeholder);
    }

    /// <summary>Two quotes in a row in the command: cmd.exe opens and closes, a program reads a literal quote.</summary>
    private const string DoubledQuote = "\"\"";
}
