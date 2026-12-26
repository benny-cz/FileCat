using FileCat.Core.Localization;

namespace FileCat.Core.Tools;

/// <summary>
/// A <c>cd</c> typed on a command line, which moves the active panel in both apps: a shell that ran it would change its own
/// folder and end.
/// </summary>
public static class CdCommand
{
    /// <summary>
    /// Whether <paramref name="text"/> is a cd: "cd", "cd..", "cd\x", "cd/x", "cd x" or "chdir x", in any case, with
    /// cmd.exe's "/d" or without it ("cd /d x", "cd/d x"). The folder stands from <paramref name="start"/> to
    /// <paramref name="end"/>, with the quotes it was typed with; the two are equal where none was typed.
    /// </summary>
    public static bool TryFind(string text, out int start, out int end)
    {
        ArgumentNullException.ThrowIfNull(text);
        end = text.Length;
        while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
        int command = 0;
        while (command < end && char.IsWhiteSpace(text[command])) command++;
        start = end;
        var typed = text.AsSpan(command, end - command);
        if (typed.Equals("cd", StringComparison.OrdinalIgnoreCase)) return true;
        if (Starts(typed, "cd..") || Starts(typed, "cd\\") || Starts(typed, "cd/")) start = command + 2;
        else if (Starts(typed, "cd ") || Starts(typed, "chdir ")) start = SkipSpace(text, command + typed.IndexOf(' ') + 1, end);
        else return false;
        // With no folder after it, /d is still cmd.exe's switch on Windows; elsewhere it is a folder's name.
        var typedFolder = text.AsSpan(start, end - start);
        if (Starts(typedFolder, "/d ") || OperatingSystem.IsWindows() && typedFolder.Equals("/d", StringComparison.OrdinalIgnoreCase))
            start = SkipSpace(text, start + 2, end);
        return true;

        static bool Starts(ReadOnlySpan<char> value, [Technical] string prefix) => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        static int SkipSpace(string value, int at, int until)
        {
            while (at < until && char.IsWhiteSpace(value[at])) at++;
            return at;
        }
    }

    /// <summary>As <see cref="TryFind"/>, with the folder itself, without the double quotes around it.</summary>
    public static bool TryParse(string text, out string folder)
    {
        folder = string.Empty;
        if (!TryFind(text, out int start, out int end)) return false;
        folder = text[start..end].Trim('"');
        return true;
    }
}
