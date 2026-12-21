using System.Text;

namespace FileCat.Core.Tools;

/// <summary>
/// Quotes a name for insertion into a command line of a specific shell (plan §14.2, TV-17). Quoting is
/// shell-specific because Windows has no argument vector: every program parses its own command line.
/// </summary>
public static class ShellQuoting
{
    /// <summary>Expand the terminal command once, keeping inserted name spans literal and checking shell context.</summary>
    public static (string Line, string? Problem) ExpandTerminalCommand(string template, bool windows, string? focused,
        IReadOnlyList<string> marked, IReadOnlyList<(int Start, int Length)> inserted, int limit)
        => ExpandTerminalCommand(template, windows, focused, () => marked, inserted, limit);

    /// <summary>Read the visible marks only if the parsed command needs them.</summary>
    public static (string Line, string? Problem) ExpandTerminalCommand(string template, bool windows, string? focused,
        Func<IReadOnlyList<string>> getMarked, IReadOnlyList<(int Start, int Length)> inserted, int limit)
    {
        var result = ShellCommandTemplate.ExpandTerminal(template, windows, focused, getMarked, inserted, limit);
        return (result.Line, result.Problem);
    }

    /// <summary>
    /// Characters that make cmd.exe, or a program splitting its command line, read a name as more than one plain word.
    /// '+' and '@' too: COPY reads an unquoted <c>a+b.txt</c> as joining the files a and b.txt, and cmd.exe drops a
    /// leading '@' from a command's first word.
    /// </summary>
    private static readonly char[] CmdSpecial = [' ', '&', '|', '<', '>', '^', '(', ')', ',', ';', '=', '%', '!', '\t', '\'', '`', '"', '+', '@'];

    public static string Quote(string text, string shell) => shell.ToLowerInvariant() switch
    {
        "cmd" or "cmd.exe" => QuoteCmd(text),
        "powershell" or "pwsh" => QuotePowerShell(text),
        "posix" or "bash" or "sh" or "zsh" => QuotePosix(text),
        _ => OperatingSystem.IsWindows() ? QuoteCmd(text) : QuotePosix(text),
    };

    /// <summary>
    /// A name or path inserted into the desktop command line, quoted for the configured terminal shell (H-19): cmd.exe's
    /// rules for "auto", "cmd" and "wt", PowerShell's for "powershell" and "pwsh", POSIX for "posix". The name always
    /// starts a word there, so a relative name that starts with '-' is written with its folder (<c>.\</c>, or <c>./</c>
    /// for POSIX), added before quoting, and no program reads it as an option.
    /// </summary>
    public static string QuoteForCommandLine(string text, string shell, bool relativeName)
    {
        bool posix = shell.ToLowerInvariant() switch
        {
            "cmd" or "cmd.exe" or "powershell" or "pwsh" => false,
            "posix" or "bash" or "sh" or "zsh" => true,
            _ => !OperatingSystem.IsWindows(),
        };
        if (relativeName && text.StartsWith('-')) text = (posix ? "./" : ".\\") + text;
        return Quote(text, shell);
    }

    /// <summary>
    /// cmd.exe, then the program's own split of its command line (CommandLineToArgvW and the C runtime's rules): double
    /// quotes protect spaces and <c>&amp; | &lt; &gt; ^ ( ) , ; = ! + @</c>; a percent sign is escaped as <c>^%</c> outside
    /// the quotes, so <c>%NAME%</c> inside a name is never expanded. Backslashes reach the program as written (H-19): a
    /// quoted piece's own trailing backslashes go after its closing quote (<c>C:\a b\%x y</c> becomes
    /// <c>"C:\a b"\^%"x y"</c>), and a double quote, which no Windows file name holds but a remote one can, is written
    /// <c>\^"</c> outside the quotes: cmd.exe reads <c>^"</c> as a quote that opens nothing, a program reads <c>\"</c> as
    /// a literal quote. The result stands alone as one word; inside a longer line,
    /// <see cref="AppendCmd(StringBuilder, string, ref bool, bool)"/> also handles what stands before it.
    /// </summary>
    public static string QuoteCmd(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        bool closed = false;
        AppendCmd(sb, text, ref closed);
        return sb.ToString();
    }

    /// <summary>
    /// Appends <paramref name="text"/> to a cmd.exe line as <see cref="QuoteCmd"/> quotes it, where the line's cmd.exe
    /// quote state is outside quotes and the text continues the current word. Before every quote it writes (an opening
    /// quote, or the <c>\"</c> of a literal quote) the whole run of backslashes that ends there is doubled, whoever wrote
    /// it, so a program reads them as written and the quote as a quote: <c>C:\work\</c> then <c>"my file"</c> becomes
    /// <c>C:\work\\"my file"</c>. Where the line ends with the closing quote of a value appended just before
    /// (<paramref name="endsWithClosingQuote"/>), the two quoted pieces are joined instead, because programs read
    /// <c>""</c> inside quotes as a literal quote.
    /// </summary>
    /// <remarks>
    /// cmd.exe expands <c>%NAME%</c> before it reads carets, so <c>^%</c> keeps a percent sign only because no variable is
    /// named with what lies between it and the next one: a name that ends at <c>^%</c> ends with <c>^</c>, and one that
    /// starts there starts with FileCat's quote. A value that ends with '%' therefore gets an empty <c>""</c> after its
    /// <c>^%</c>, so the line's next text cannot name a variable (<c>"a"^%OS%</c> would print <c>"a"Windows_NT</c>), and
    /// with <paramref name="quoteAll"/>, for lines that write '%' themselves, even a plain value is quoted, so it cannot
    /// stand between two of their percent signs as a variable's name.
    /// </remarks>
    internal static void AppendCmd(StringBuilder line, string text, ref bool endsWithClosingQuote, bool quoteAll = false)
    {
        if (!quoteAll && text.Length > 0 && text.IndexOfAny(CmdSpecial) < 0)
        {
            line.Append(text);
            endsWithClosingQuote = false;
            return;
        }
        if (text.Length == 0)
        {
            // An empty argument; after a closing quote it adds nothing at all.
            if (!endsWithClosingQuote)
            {
                DoubleTrailingBackslashes(line);
                line.Append("\"\"");
                endsWithClosingQuote = true;
            }
            return;
        }
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('%' or '"')) continue;
            int end = i;
            while (end > start && text[end - 1] == '\\') end--;
            if (end > start)
            {
                if (endsWithClosingQuote) line.Length--;
                else
                {
                    DoubleTrailingBackslashes(line);
                    line.Append('"');
                }
                line.Append(text, start, end - start).Append('"');
                endsWithClosingQuote = true;
            }
            if (i - end > 0)
            {
                line.Append('\\', i - end);
                endsWithClosingQuote = false;
            }
            if (i < text.Length)
            {
                if (text[i] == '"')
                {
                    DoubleTrailingBackslashes(line);
                    line.Append("\\^\"");
                    endsWithClosingQuote = false;
                }
                else
                {
                    line.Append("^%");
                    // A last '%': an empty pair of quotes starts whatever name the next text could give a variable.
                    if (i == text.Length - 1) line.Append("\"\"");
                    endsWithClosingQuote = i == text.Length - 1;
                }
            }
            start = i + 1;
        }
    }

    private static void DoubleTrailingBackslashes(StringBuilder line)
    {
        int run = 0;
        while (run < line.Length && line[line.Length - 1 - run] == '\\') run++;
        line.Append('\\', run);
    }

    /// <summary>
    /// PowerShell: single-quoted literal. Both ASCII and the typographic single quotes PowerShell also
    /// treats as quote characters (U+2018–U+201B) are doubled.
    /// </summary>
    public static string QuotePowerShell(string text)
    {
        var sb = new StringBuilder("'");
        foreach (var c in text)
        {
            sb.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛') sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }

    /// <summary>POSIX shells: single-quoted literal, embedded single quote as <c>'\''</c>.</summary>
    public static string QuotePosix(string text)
    {
        if (text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or '+' or ':' or '@') && text[0] != '-')
            return text;
        return "'" + text.Replace("'", "'\\''") + "'";
    }
}
