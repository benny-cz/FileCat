using System.Text;

namespace FileCat.Core.Tools;

/// <summary>
/// A "Run through the shell" command expanded for cmd.exe or /bin/sh (H-19): each placeholder's value is quoted for that
/// shell so that it reaches the program exactly as written, inside one argument, or the expansion carries a problem that
/// says why it cannot. FileCat quotes the values; where the command's own text would undo that quoting (a placeholder
/// inside quotes the command writes, or right after an escape character), the placeholder is refused instead.
/// </summary>
internal static class ShellCommandTemplate
{
    internal readonly record struct Expansion(string Line, string? Problem);

    /// <summary>
    /// For cmd.exe, run as <c>cmd.exe /d /v:off /s /c "&lt;line&gt;"</c> with the line passed raw. A placeholder must stand
    /// outside the command's own quotes, not touch one of its quotes, and not follow an escaping <c>^</c>; before it the
    /// command must not write a quote that cmd.exe and programs read differently (<c>\"</c>, <c>^"</c>, or <c>""</c>
    /// inside quotes), because cmd.exe would then see FileCat's quotes in other places than the program does.
    /// </summary>
    internal static Expansion ExpandCmd(string template, IReadOnlyDictionary<string, string> values)
    {
        var line = new StringBuilder(template.Length + 32);
        string? problem = null, divergent = null, previousPlaceholder = null;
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
            if (TryPlaceholder(template, i, values, out string placeholder, out string value))
            {
                if (inQuotes) problem ??= InsideQuotes(placeholder, "cmd.exe");
                else if (escaped) problem ??= $"{placeholder} follows a ^, which would escape the quote FileCat puts around its value. Remove the ^.";
                else if (i > 0 && template[i - 1] == '"') problem ??= TouchesQuote(placeholder);
                else if (divergent is not null) problem ??= $"The command writes {divergent} before {placeholder}, which cmd.exe and the program read differently, so FileCat cannot quote the value for both.";
                string? dash = LeadingDash(placeholder, value, wordStart, ".\\", out string written);
                problem ??= dash;
                ShellQuoting.AppendCmd(line, written, ref closedByValue, quoteAll);
                i += placeholder.Length;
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
                if (afterValue) problem ??= TouchesQuote(previousPlaceholder!);
                bool literal = !inQuotes && escaped; // ^" outside quotes: a literal quote to cmd.exe, a quote to programs
                if (literal) divergent ??= "^\"";
                else if (backslashes % 2 == 1) divergent ??= "\\\""; // a literal quote to programs, a quote to cmd.exe
                else if (!inQuotes && closedSpan) divergent ??= "\"\" inside quotes"; // programs read "" there as a literal quote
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
        }
        return new Expansion(line.ToString(), problem);
    }

    /// <summary>
    /// For <c>/bin/sh -c</c>: each value single-quoted. A placeholder must stand outside the command's own quotes and
    /// backquotes, and not follow an escaping backslash, a <c>$</c> (which would expand a bare value, or read
    /// <c>$'…'</c> as escapes in bash) or a <c>~</c> (a home folder).
    /// </summary>
    internal static Expansion ExpandPosix(string template, IReadOnlyDictionary<string, string> values)
    {
        var line = new StringBuilder(template.Length + 32);
        string? problem = null;
        bool inSingle = false, inDouble = false, inBackquote = false, escaped = false, wordStart = true;
        // bash reads $'…' as one string with escapes and dash as $ and a quoted string; a here-document's lines expand
        // $( ) and backquotes. After either, FileCat cannot quote a value (review round 5).
        bool dollarQuote = false, heredoc = false, inHeredoc = false;
        char previous = '\0';
        bool previousEscaped = false;
        for (int i = 0; i < template.Length;)
        {
            if (TryPlaceholder(template, i, values, out string placeholder, out string value))
            {
                if (dollarQuote) problem ??= $"{placeholder} follows $'…', which shells read differently (bash as one quoted string with escapes, dash as $ and a quoted string), so FileCat cannot tell whether it stands inside quotes. Write '…' or \"…\" instead of $'…'.";
                else if (inHeredoc) problem ??= $"{placeholder} stands inside a here-document, where the shell expands $( ) and backquotes in the name. Pass the name as an argument instead.";
                else if (inSingle || inDouble) problem ??= InsideQuotes(placeholder, "the shell");
                else if (inBackquote) problem ??= $"{placeholder} stands inside backquotes, where the shell reads quotes differently. Use $(…) instead.";
                else if (escaped) problem ??= $"{placeholder} follows a backslash, which would escape the quote FileCat puts around its value. Remove the backslash.";
                else if ((previous == '$' && !previousEscaped) || (previous == '{' && i >= 2 && template[i - 2] == '$'))
                    problem ??= $"{placeholder} follows a $, so the shell would expand its value instead of passing it. Remove the $.";
                else if (previous == '~' && !previousEscaped) problem ??= $"{placeholder} follows a ~, which the shell could expand to a home folder. Remove the ~.";
                string? dash = LeadingDash(placeholder, value, wordStart, "./", out string written);
                problem ??= dash;
                line.Append(ShellQuoting.QuotePosix(written));
                i += placeholder.Length;
                wordStart = escaped = previousEscaped = false;
                previous = '\0';
                continue;
            }
            char c = template[i++];
            line.Append(c);
            bool wasEscaped = escaped;
            escaped = false;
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
        }
        return new Expansion(line.ToString(), problem);
    }

    /// <summary>A placeholder FileCat knows at <paramref name="i"/>; anything else in braces is the command's own text.</summary>
    private static bool TryPlaceholder(string template, int i, IReadOnlyDictionary<string, string> values, out string placeholder, out string value)
    {
        placeholder = value = "";
        if (template[i] != '{') return false;
        int close = template.IndexOf('}', i);
        if (close < 0 || !values.TryGetValue(template[i..(close + 1)], out var found)) return false;
        placeholder = template[i..(close + 1)];
        value = found;
        return true;
    }

    /// <summary>
    /// A value that starts with '-' could be read as an option. Where <c>{name}</c> or <c>{stem}</c> starts a word it is
    /// written with its folder (<c>.\</c> or <c>./</c>), added before quoting; anywhere else such a value is refused, as
    /// program mode refuses it at the start of a token.
    /// </summary>
    private static string? LeadingDash(string placeholder, string value, bool wordStart, string folder, out string written)
    {
        written = value;
        if (!value.StartsWith('-')) return null;
        if (wordStart && placeholder is "{name}" or "{stem}")
        {
            written = folder + value;
            return null;
        }
        return placeholder is "{name}" or "{stem}"
            ? $"\"{value}\" starts with '-', and {placeholder} does not start a word here, so a program could read it as an option. Put {placeholder} at the start of a word (FileCat then writes {folder}{value}), or use {{file}} (the full path)."
            : $"\"{value}\" starts with '-', so a program could read it as an option; use {{file}} (the full path) instead of {placeholder}.";
    }

    private static string InsideQuotes(string placeholder, string shell) =>
        $"{placeholder} stands inside quotes in the command. Remove them: FileCat quotes each value for {shell} itself.";

    private static string TouchesQuote(string placeholder) =>
        $"{placeholder} touches a quote in the command. Remove the quotes around it: FileCat quotes each value for cmd.exe itself.";
}
