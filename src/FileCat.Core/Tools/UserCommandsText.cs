using System.Text;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.State;

namespace FileCat.Core.Tools;

/// <summary>
/// The Settings text form of the user commands (F9), one command per line and lossless:
/// <c>Group &gt; Name | program | arguments | options</c>. Groups become submenus (nested with more <c>&gt;</c>);
/// arguments are separated by spaces, with double quotes around an argument that contains spaces or <c>|</c>;
/// options are <c>key=HOTKEY</c>, <c>dir=FOLDER</c>, and <c>shell</c>. Lines starting with <c>#</c> are comments.
/// </summary>
public static class UserCommandsText
{
    public static string Format(IEnumerable<ToolDefinition> tools)
    {
        var definitions = tools.ToList();
        var sb = new StringBuilder();
        Format(definitions, string.Empty, sb);
        string concise = sb.ToString().TrimEnd();
        var parsed = Parse(concise, out var error);
        return ToolTextGrammar.PreserveDefinitions(definitions, concise, parsed, error);
    }

    // l10n: technical (the text form of the user commands, which Parse reads)
    private static void Format(IEnumerable<ToolDefinition> tools, string groups, StringBuilder sb)
    {
        foreach (var t in tools)
        {
            if (t.Children is { Count: > 0 } children)
            {
                Format(children, groups + QuoteName(t.Name) + " > ", sb);
                continue;
            }
            sb.Append(groups).Append(QuoteName(t.Name)).Append(" | ").Append(ToolTextGrammar.QuoteField(t.Executable)).Append(" | ")
                .Append(ToolTextGrammar.FormatArguments(t.Arguments));
            var options = new List<string>();
            if (t.Hotkey is not null) options.Add(ToolTextGrammar.Option("key", t.Hotkey));
            if (t.WorkingDirectory != "{dir}") options.Add(ToolTextGrammar.Option("dir", t.WorkingDirectory ?? ""));
            if (t.ShellMode) options.Add(ToolTextGrammar.Option("shell"));
            if (options.Count > 0) sb.Append(" | ").Append(ToolTextGrammar.FormatArguments(options));
            sb.AppendLine();
        }
    }

    private static string QuoteName(string name) => ToolTextGrammar.QuoteField(name, name: true);

    private static string UnquoteName(string segment) => ToolTextGrammar.Field(segment);

    public static List<ToolDefinition> Parse(string? text, out LocalizedText? error)
    {
        error = null;
        var root = new List<ToolDefinition>();
        int lineNumber = 0;
        try
        {
        ToolTextGrammar.CheckLength(text ?? "");
        if (ToolTextGrammar.TryParseDefinitions(text ?? "", out var structured)) return structured;
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var columns = SplitOutsideQuotes(line, '|');
            if (columns.Count is < 2 or > 4 || columns[1].Trim().Length == 0)
            {
                throw Fault.New<FormatException>(ToolsMsg.ExpectedNameProgramArgumentsOptionsTwoText);
            }
            var path = SplitOutsideQuotes(columns[0], '>').Select(UnquoteName).ToArray();
            if (path.Length > 32) throw Fault.New<FormatException>(ToolsMsg.UseAtMost31SubmenuLevelsText);
            if (path.Any(p => p.Length == 0))
            {
                throw Fault.New<FormatException>(ToolsMsg.MenuCommandNameEmptyText);
            }
            var tool = new ToolDefinition
            {
                Name = path[^1],
                Executable = Unquote(columns[1].Trim()),
                Arguments = columns.Count > 2 ? Tokens(columns[2]) : ["{file}"],
            };
            if (string.IsNullOrWhiteSpace(tool.Executable)) throw Fault.New<FormatException>(ToolsMsg.ProgramMissingText);
            if (columns.Count > 3)
            {
                var seenOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var option in Tokens(columns[3]))
                {
                    string optionKey = option.Split('=', 2)[0];
                    if (!seenOptions.Add(optionKey)) throw Fault.New<FormatException>(ToolsMsg.DuplicateOptionText(optionKey));
                    if (option.StartsWith("key=", StringComparison.OrdinalIgnoreCase)) tool.Hotkey = option[4..];
                    else if (option.StartsWith("dir=", StringComparison.OrdinalIgnoreCase)) tool.WorkingDirectory = option[4..];
                    else if (option.Equals("shell", StringComparison.OrdinalIgnoreCase)) tool.ShellMode = true;
                    else
                    {
                        throw Fault.New<FormatException>(ToolsMsg.UnknownOptionOptionUseKeyDirText(option));
                    }
                }
            }
            var level = root;
            foreach (var group in path[..^1])
            {
                var menu = level.FirstOrDefault(t => t.Children is not null && t.Name == group);
                if (menu is null)
                {
                    menu = new ToolDefinition { Name = group, Children = [] };
                    level.Add(menu);
                }
                level = menu.Children!;
            }
            level.Add(tool);
        }
        }
        catch (FormatException ex) { error = ToolsMsg.LineLineDetailText(Math.Max(1, lineNumber), ErrorText.ForPeople(ex)); return []; }
        return root;
    }

    private static List<string> SplitOutsideQuotes(string text, char separator) => ToolTextGrammar.SplitFields(text, separator);
    private static List<string> Tokens(string text) => ToolTextGrammar.ParseArguments(text);
    private static string Unquote(string text) => ToolTextGrammar.Field(text);
}
