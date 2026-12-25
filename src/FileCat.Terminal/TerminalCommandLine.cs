using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Tools;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>
/// A command as it is typed: its text, and which parts of it are inserted names, whose characters never mean anything to
/// a shell.
/// </summary>
internal sealed class TerminalCommandLine
{
    /// <summary>A line as it was, to bring back: its text and its inserted names.</summary>
    internal sealed record Saved(string Text, (int Start, int Length)[] Names)
    {
        internal bool Same(Saved other) => Text == other.Text && Names.SequenceEqual(other.Names);
    }

    /// <summary>
    /// The folder of a typed cd. <see cref="Literal"/>: it starts with an inserted name, or on Linux and macOS with a quoted
    /// ~, so it is a name in the folder shown even where it looks like a home folder or an address. <see cref="Problem"/>
    /// says why the folder cannot be read.
    /// </summary>
    internal sealed record FolderChange(string Folder, bool Literal = false, LocalizedText? Problem = null);

    private readonly List<(int Start, int Length)> _names = [];

    internal TerminalCommandLine()
    {
        Field = new TerminalTextField(Replaced) { LiteralBackslash = true };
        Field.Set("", TerminalHandoff.CommandLineLimit);
    }

    internal TerminalTextField Field { get; }

    internal LocalizedText? InsertName(string name)
    {
        if (name.Any(char.IsControl)) return TerminalMsg.FocusedNameContainsControlCharacterText;
        var (start, length) = Field.Selection ?? (Field.Cursor, 0);
        bool alreadyLiteral = _names.Any(span => span.Start < start && start + length < span.Start + span.Length);
        if (Field.Insert(name) != TerminalTextField.Result.Changed) return TerminalMsg.NameWouldMakeCommandTooLongText;
        if (!alreadyLiteral)
        {
            int after = _names.FindIndex(span => span.Start > start);
            _names.Insert(after < 0 ? _names.Count : after, (start, name.Length));
        }
        return null;
    }

    internal (string Line, LocalizedText? Problem) Expand(string? focused, Func<IReadOnlyList<string>> getMarked)
    {
        var result = ShellQuoting.ExpandTerminalCommand(Field.Text, OperatingSystem.IsWindows(), focused, getMarked, _names,
            TerminalHandoff.CommandLineLimit);
        if (result.Problem is null && !OperatingSystem.IsWindows() &&
            Encoding.UTF8.GetByteCount(result.Line) > TerminalHandoff.CommandLineLimit)
            return ("", TerminalMsg.ExpandedCommandTooLongText);
        return result;
    }

    internal Saved Save() => new(Field.Text, [.. _names]);

    internal void Restore(Saved saved)
    {
        Field.Set(saved.Text, TerminalHandoff.CommandLineLimit);
        _names.Clear();
        _names.AddRange(saved.Names);
    }

    /// <summary>
    /// The folder of a typed cd, which moves the active panel; null for any other command. Quotes, escapes, inserted names,
    /// %f and the environment's variables read as the platform's shell reads them. A line that does more ("cd src &amp;&amp;
    /// make") and what only a shell can expand stay the shell's.
    /// </summary>
    internal FolderChange? FolderOfCd(string? focused, bool windows, Func<string, string?> variable)
    {
        string text = Field.Text;
        if (!CdCommand.TryFind(text, out int start, out int end)) return null;
        // An inserted name that reads "cd x" is the name of a program.
        if (_names.Any(name => name.Start < start)) return null;
        // A name keeps the space it ends with.
        if (_names.Count > 0) end = Math.Max(end, _names[^1].Start + _names[^1].Length);
        var folder = new StringBuilder();
        bool literal = false;
        char quote = '\0';
        bool NameAt(int index) => _names.Any(name => name.Start == index);
        void Literal(string value) { literal |= folder.Length == 0; folder.Append(value); }
        void Quoted(char value) { literal |= folder.Length == 0 && value == '~'; folder.Append(value); }
        for (int i = start; i < end;)
        {
            if (_names.Find(name => name.Start == i) is { Length: > 0 } inserted)
            {
                Literal(text.Substring(i, inserted.Length));
                i += inserted.Length;
                continue;
            }
            char c = text[i];
            char next = i + 1 < end && !NameAt(i + 1) ? text[i + 1] : '\0';
            if (c == '%' && next == '%') { folder.Append('%'); i += 2; continue; }
            if (c == '%' && next is 'f' or 's' && (i + 2 >= end || text[i + 2] != '_' && !char.IsLetterOrDigit(text, i + 2)))
            {
                if (next == 's') return null;
                if (focused is null) return new("", Problem: TerminalMsg.FocusedItemRequiredText);
                Literal(focused);
                i += 2;
                continue;
            }
            if (windows)
            {
                if (c == '"') { quote = quote == '"' ? '\0' : '"'; i++; continue; }
                if (quote == '\0' && c is '&' or '|' or '<' or '>') return null;
                if (c == '%' && text.IndexOf('%', i + 1) is int close && close > 0 && close < end &&
                    variable(text[(i + 1)..close]) is { } value)
                { folder.Append(value); i = close + 1; continue; }
            }
            else if (quote == '\'')
            {
                if (c == '\'') { quote = '\0'; i++; continue; }
            }
            else if (c == '\\' && next != '\0' && (quote == '\0' || next is '\\' or '"' or '$' or '`')) { Quoted(next); i += 2; continue; }
            else if (c == '"') { quote = quote == '"' ? '\0' : '"'; i++; continue; }
            else if (c == '`') return null;
            else if (c == '$' && next != '\0')
            {
                int from = next == '{' ? i + 2 : i + 1, to = from;
                while (to < end && (char.IsAsciiLetterOrDigit(text[to]) || text[to] == '_')) to++;
                if (to == from || char.IsAsciiDigit(text[from]) || next == '{' && (to >= end || text[to] != '}')) return null;
                string name = text[from..to];
                if (variable(name) is not { } value) return new("", Problem: TerminalMsg.VariableNotSetText(TerminalEvidence.OutsideText(name)));
                folder.Append(value);
                i = next == '{' ? to + 1 : to;
                continue;
            }
            else if (quote == '\0')
            {
                if (c == '\'') { quote = '\''; i++; continue; }
                if (c is '&' or ';' or '|' or '<' or '>' or '(' or ')') return null;
            }
            if (quote != '\0' && !windows) Quoted(c);
            else folder.Append(c);
            i++;
        }
        // cmd.exe closes a quote left open at the end; sh reports it.
        return quote != '\0' && !windows ? null : new(folder.ToString(), literal);
    }

    // Keep literal spans through edits around them. A partial edit keeps any surviving name text literal.
    private void Replaced(int start, int removed, int added)
    {
        int end = start + removed;
        for (int i = _names.Count - 1; i >= 0; i--)
        {
            var (nameStart, length) = _names[i];
            int nameEnd = nameStart + length;
            if (end <= nameStart) _names[i] = (nameStart + added - removed, length);
            else if (start < nameEnd)
            {
                int left = Math.Max(0, start - nameStart);
                int right = Math.Max(0, nameEnd - end);
                if (left > 0 && right > 0) _names[i] = (nameStart, left + added + right);
                else if (left > 0) _names[i] = (nameStart, left);
                else if (right > 0) _names[i] = (start + added, right);
                else _names.RemoveAt(i);
            }
        }
    }
}
