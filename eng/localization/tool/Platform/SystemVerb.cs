using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>system</c>: the texts by which an operating system or a store presents FileCat, in the form that each of them reads
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §7.5 and §8). The packaging scripts run it, so it prints errors alone.
/// </summary>
internal static partial class SystemVerb
{
    public const string Component = "FileCat.System", DesktopEntryFile = "desktop-entry.lines";

    /// <summary>Stands between the words of a message that is a list of them.</summary>
    public const char BetweenWords = ';';

    private const string Kind = "--kind", Out = "--out", DesktopEntry = "DesktopEntry", Winget = "Winget";

    /// <summary>The longest line of the description in winget's manifest; a longer word has a line of its own.</summary>
    private const int DescriptionWidth = 82;

    public static Verb Verb { get; } = new("system", $"{Kind} desktop-entry|appstream|appstream-flatpak|polkit|winget {Out} <folder> [{BuildFlavors.EnglishOnly}]", [Kind, Out], [BuildFlavors.EnglishOnly], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"system takes no argument {options.Plain[0]}");
        string folder = options.Needed(Out);
        var (area, template) = options.Needed(Kind) switch
        {
            "desktop-entry" => (DesktopEntry, null),
            "appstream" => (SystemTemplate.Metainfo.Area, SystemTemplate.Metainfo),
            "appstream-flatpak" => (SystemTemplate.FlatpakMetainfo.Area, SystemTemplate.FlatpakMetainfo),
            "polkit" => (SystemTemplate.Policy.Area, SystemTemplate.Policy),
            "winget" => (Winget, (SystemTemplate?)null),
            var other => throw new UsageException($"{Kind} is desktop-entry, appstream, appstream-flatpak, polkit or winget, not {other}"),
        };
        var findings = new Findings();
        var set = SourceSet.Read(repository, c => c == Component, findings);
        var catalogs = PlatformText.Checked(set, Component, a => a == area, findings);
        if (catalogs.Count == 0) findings.Error($"{Repository.OtherCatalogs}/{Component}/{area}{Repository.CatalogEnding}", Generated.Rule, "the file is missing");
        foreach (var message in catalogs.SelectMany(c => c.Messages))
            if (message.Variants.Any(v => v.Text.Skeleton.Contains('\n')))
                findings.Error(message.Catalog.Source, message.Offset, "V-02", $"{message.Id}: a text of a system file has no line break");

        string? name = null, text = null;
        if (findings.Errors == 0)
            (name, text) = template is not null ? (template.FileName, template.Read(repository, catalogs[0], findings))
                : area == DesktopEntry ? (DesktopEntryFile, $"GenericName={EntryValue("GenericName")}\nComment={EntryValue("Comment")}\n")
                : ($"winget.{set.English.Windows}.yaml", Fragment());
        if (findings.Errors > 0)
        {
            findings.WriteErrorsTo(output);
            return ToolMain.CheckFailed;
        }
        Generated.WriteIfChanged(Path.Combine(folder, name!), Encoding.UTF8.GetBytes(text!));
        return ToolMain.Success;

        string English(string message) => PlatformText.Needed(catalogs, Component, area, message, findings)?.Variants[0].Text.Skeleton ?? "";

        // A desktop entry writes a backslash twice.
        string EntryValue(string message) => English(message).Replace("\\", "\\\\", StringComparison.Ordinal);

        string Fragment() => $"""
            ShortDescription: {Scalar(English("ShortDescription"))}
            Description: |-
            {string.Concat(Lines(English("Description"), DescriptionWidth).Select(l => $"  {l}\n"))}Tags:
            {string.Concat(English("Tags").Split(BetweenWords, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => $"  - {Scalar(t)}\n"))}
            """.ReplaceLineEndings("\n");
    }

    /// <summary>A value of one line in YAML: as it is, or in quotation marks when a character of it could mean something else there.</summary>
    private static string Scalar(string text) => PlainScalar.IsMatch(text) ? text : $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>The words of a text on lines of at most this many characters.</summary>
    private static IEnumerable<string> Lines(string text, int width)
    {
        var line = new StringBuilder();
        foreach (string word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                yield return line.ToString();
                line.Clear();
            }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        yield return line.ToString();
    }

    [GeneratedRegex(@"^\p{L}(?:[\p{L}\p{M}\p{Nd} ,.()/-]*[\p{L}\p{M}\p{Nd}.)])?\z")]
    private static partial Regex PlainScalar { get; }
}
