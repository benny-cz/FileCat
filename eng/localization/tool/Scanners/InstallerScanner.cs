using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>Rule A-11 for the scripts of Inno Setup.</summary>
internal static partial class InstallerScanner
{
    public const string Folder = "eng/installer";
    public const string Ending = ".iss";

    public static void Scan(ScannedFile file, Glossary glossary)
    {
        string section = "";
        foreach (Match line in Line().Matches(file.Text))
        {
            string text = line.Groups["text"].Value;
            if (Section().Match(text) is { Success: true } heading) section = heading.Groups[1].Value;
            else if (section == "Code")
            {
                ScanCode(file, file.Text[line.Index..], line.Index, glossary);
                return;
            }
            else if (text.TrimStart() is [';', .. var comment]) file.AddComment(comment, line.Index);
            else if (section is "Tasks" or "Run" or "Icons" or "Components" or "Types")
            {
                foreach (Match entry in Parameter().Matches(text))
                    if (entry.Groups["name"].Value is "Description" or "GroupDescription" or "StatusMsg" or "Comment" || section == "Icons" && entry.Groups["name"].Value == "Name")
                        Add(entry.Groups["name"].Value, entry.Groups["value"].Value.Replace("\"\"", "\"", StringComparison.Ordinal), line.Index + entry.Groups["value"].Index);
            }
            else if (section is "Messages" or "CustomMessages" && Message().Match(text) is { Success: true } message)
                Add(message.Groups["name"].Value, message.Groups["value"].Value, line.Index + message.Groups["value"].Index);
        }

        void Add(string name, string value, int offset)
        {
            if (HoldsText(value, glossary)) file.Add(OtherText.InOtherFiles, $"[{section}] {name}", value, offset, file.LineOf(offset));
        }
    }

    /// <summary>Pascal: the literals in single quotes.</summary>
    private static void ScanCode(ScannedFile file, string code, int start, Glossary glossary)
    {
        int statement = 0;
        foreach (Match token in Token().Matches(code))
        {
            int offset = start + token.Index;
            if (token.Groups["comment"].Success)
            {
                file.AddComment(token.Value.StartsWith('{') ? token.Value[1..^1] : token.Value[2..], offset);
                continue;
            }
            if (statement == 0) statement = file.LineOf(offset);
            if (token.Groups["text"].Success)
            {
                string value = token.Groups["text"].Value.Replace("''", "'", StringComparison.Ordinal);
                if (ScannedFile.HasTwoWords(value) && HoldsText(value, glossary)) file.Add(OtherText.InOtherFiles, "[Code]", value, offset, statement);
            }
            else if (token.Value is ";" or "begin" or "then" or "else" or "do" or "repeat" or "try" or "except" or "finally") statement = 0;
        }
    }

    /// <summary>A letter is left without the references, the constants, the separators of a path and the names that nobody translates.</summary>
    private static bool HoldsText(string value, Glossary glossary)
    {
        string rest = Constant().Replace(value, " ");
        foreach (string term in glossary.DoNotTranslate.Select(t => t.Text).OrderByDescending(t => t.Length)) rest = rest.Replace(term, " ", StringComparison.Ordinal);
        return rest.Any(char.IsLetter);
    }

    [GeneratedRegex(@"(?<text>[^\r\n]*)\r?\n?", RegexOptions.CultureInvariant)]
    private static partial Regex Line();

    [GeneratedRegex(@"^\s*\[(\w+)\]\s*$")]
    private static partial Regex Section();

    [GeneratedRegex("""
        (?<name>\w+)\s*:\s*(?:"(?<value>(?:[^"]|"")*)"|(?<value>[^;"]*))
        """)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"^\s*(?<name>[\w.]+)\s*=(?<value>.*)$")]
    private static partial Regex Message();

    [GeneratedRegex(@"(?<comment>//[^\n]*|\{[^}]*\})|'(?<text>(?:[^'\n]|'')*)'|\w+|\S")]
    private static partial Regex Token();

    /// <summary><c>{app}</c>, <c>{#Version}</c>, <c>{cm:Name}</c></summary>
    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Constant();
}
