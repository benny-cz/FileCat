using System.Text;
using FileCat.Core.Tools;

namespace FileCat.Terminal;

internal sealed class TerminalCommandLine
{
    private readonly List<(int Start, int Length)> _names = [];

    internal TerminalCommandLine()
    {
        Field = new TerminalTextField(Replaced) { LiteralBackslash = true };
        Field.Set("", TerminalHandoff.CommandLineLimit);
    }

    internal TerminalTextField Field { get; }

    internal string? InsertName(string name)
    {
        if (name.Any(char.IsControl)) return "The focused name contains a control character.";
        var (start, length) = Field.Selection ?? (Field.Cursor, 0);
        bool alreadyLiteral = _names.Any(span => span.Start < start && start + length < span.Start + span.Length);
        if (Field.Insert(name) != TerminalTextField.Result.Changed) return "The name would make the command too long.";
        if (!alreadyLiteral)
        {
            int after = _names.FindIndex(span => span.Start > start);
            _names.Insert(after < 0 ? _names.Count : after, (start, name.Length));
        }
        return null;
    }

    internal (string Line, string? Problem) Expand(string? focused, Func<IReadOnlyList<string>> getMarked)
    {
        var result = ShellQuoting.ExpandTerminalCommand(Field.Text, OperatingSystem.IsWindows(), focused, getMarked, _names,
            TerminalHandoff.CommandLineLimit);
        if (result.Problem is null && !OperatingSystem.IsWindows() &&
            Encoding.UTF8.GetByteCount(result.Line) > TerminalHandoff.CommandLineLimit)
            return ("", "The expanded command is too long for this shell.");
        return result;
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
