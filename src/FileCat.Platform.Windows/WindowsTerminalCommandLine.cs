using System.Text;

namespace FileCat.Platform.Windows;

/// <summary>
/// A model of how Windows Terminal reads the command line FileCat gives wt.exe (H-19), from its source
/// (microsoft/terminal, src/cascadia): wt.exe passes its arguments on unchanged after its own unquoted name
/// (wt/shim.cpp); WindowsTerminal.exe splits that command line by CommandLineToArgvW (WindowEmperor.cpp); each
/// argument split into another command at every ';' that no backslash precedes, the regex <c>^;|[^\\];</c>, with every
/// <c>\;</c> then turned into ';' (AppCommandlineArgs.cpp, Commandline.cpp); a new tab's options, here <c>-d</c> and its
/// folder, then the remaining arguments joined with spaces, quoted only where they hold a space and never escaped
/// (_getNewTerminalArgs); and that command line's %variables% expanded before its program starts
/// (ConptyConnection.cpp). FileCat lets a line through wt.exe only where the model gives back exactly the folder and the
/// command line it built.
/// </summary>
internal static class WindowsTerminalCommandLine
{
    /// <summary>The name Windows Terminal gives each command after the first (AppCommandlineArgs::PlaceholderExeName).</summary>
    private const string PlaceholderProgram = "wt.exe";

    /// <summary>
    /// The commands Windows Terminal makes of <paramref name="arguments"/>, everything after its own name on its command
    /// line; each command starts with a program name, which Windows Terminal skips.
    /// </summary>
    internal static List<List<string>> Commands(string arguments)
    {
        string[] argv = ProcessIdentity.Arguments(PlaceholderProgram + " " + arguments)
            ?? throw new ArgumentException("Windows could not split the command line.", nameof(arguments));
        var commands = new List<List<string>> { new() };
        foreach (string argument in argv) AddCommands(commands, argument);
        return commands;
    }

    /// <summary>AppCommandlineArgs::_addCommandsForArg.</summary>
    private static void AddCommands(List<List<string>> commands, string argument)
    {
        string remaining = argument;
        while (true)
        {
            int match = FindDelimiter(remaining, out int length);
            if (match < 0)
            {
                commands[^1].Add(Unescape(remaining));
                return;
            }
            // "^;" matches the ';' itself; "[^\\];" also the character before it, which stays with this argument.
            int delimiter = length == 1 ? match : match + 1;
            if (delimiter > 0) commands[^1].Add(Unescape(remaining[..delimiter]));
            commands.Add([PlaceholderProgram]);
            remaining = remaining[(match + length)..];
            if (remaining.Length == 0) return;
        }
    }

    /// <summary>The leftmost match of <c>^;|[^\\];</c> (ECMAScript, alternatives in order), or -1.</summary>
    private static int FindDelimiter(string text, out int length)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (i == 0 && text[0] == ';')
            {
                length = 1;
                return 0;
            }
            if (text[i] != '\\' && i + 1 < text.Length && text[i + 1] == ';')
            {
                length = 2;
                return i;
            }
        }
        length = 0;
        return -1;
    }

    /// <summary>Commandline::AddArg: every <c>\;</c> becomes ';', left to right.</summary>
    private static string Unescape(string argument) => argument.Replace("\\;", ";", StringComparison.Ordinal);

    /// <summary>A new tab's folder (<c>-d</c>), and the command line it starts, as rebuilt and expanded; null where the command has another shape.</summary>
    internal static (string Folder, string? CommandLine, string? Expanded)? NewTab(IReadOnlyList<string> command)
    {
        if (command.Count < 3 || command[1] != "-d") return null;
        if (command.Count == 3) return (command[2], null, null);
        string line = Rebuild(command.Skip(3));
        return (command[2], line, Environment.ExpandEnvironmentVariables(line));
    }

    /// <summary>The new tab's command line: arguments joined with spaces, quoted only where they hold a space.</summary>
    internal static string Rebuild(IEnumerable<string> arguments) =>
        string.Join(' ', arguments.Select(a => a.Contains(' ', StringComparison.Ordinal) ? "\"" + a + "\"" : a));

    /// <summary>
    /// Why Windows Terminal, given <paramref name="arguments"/>, would not start <paramref name="program"/> with exactly
    /// <paramref name="programArguments"/> in exactly <paramref name="folder"/>; null when it would.
    /// </summary>
    internal static string? CommandProblem(string folder, string arguments, string program, string programArguments)
    {
        var commands = Commands(arguments);
        if (commands.Count != 1)
            return folder.Contains(';', StringComparison.Ordinal)
                ? $"Windows Terminal would read the ';' in the folder \"{folder}\" as the start of another command"
                : "Windows Terminal would split the line at ';' and run the rest as another command";
        if (NewTab(commands[0]) is not { } tab || tab.Folder != folder)
            return $"Windows Terminal would not open the folder \"{folder}\" as it is named";
        if (tab.CommandLine != Rebuild([program]) + " " + programArguments)
            return arguments.Contains("\\;", StringComparison.Ordinal)
                ? "Windows Terminal would read \\; as ;"
                : "Windows Terminal would quote the line differently";
        if (tab.Expanded != tab.CommandLine)
            return "Windows Terminal would expand its %variables% itself before cmd.exe reads it";
        return null;
    }

    /// <summary>Why <c>wt.exe <paramref name="arguments"/></c> would not open exactly <paramref name="folder"/> with the user's own shell; null when it would.</summary>
    internal static string? FolderProblem(string folder, string arguments)
    {
        var commands = Commands(arguments);
        if (commands.Count == 1 && NewTab(commands[0]) is { CommandLine: null } tab && tab.Folder == folder) return null;
        return folder.Contains(';', StringComparison.Ordinal)
            ? $"Windows Terminal reads ';' as the start of another command, so it cannot open \"{folder}\""
            : $"Windows Terminal would not open the folder \"{folder}\" as it is named";
    }

    /// <summary>One argument for a program that splits its command line with CommandLineToArgvW, always in quotes.</summary>
    internal static string QuoteArgument(string value)
    {
        var quoted = new StringBuilder(value.Length + 2).Append('"');
        int backslashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
