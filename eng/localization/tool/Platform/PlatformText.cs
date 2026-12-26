namespace FileCat.Localization.Tool;

/// <summary>What the texts of programs, installers and system files, which have no compiled catalogs, share.</summary>
internal static class PlatformText
{
    /// <summary>A text in the notation of the file that shows it.</summary>
    /// <param name="literal">How that file writes what the text itself says.</param>
    /// <param name="placeholder">How it writes the placeholder with this position.</param>
    public static string Of(SourceMessage message, MessageText text, Func<string, string> literal, Func<int, string> placeholder) => string.Concat(text.Parts.Select(p => p.Kind switch
    {
        PartKind.Placeholder => placeholder(message.PositionOf(message.Arg(p.Value)!)),
        PartKind.LeftToRight => $"{CompiledText.LeftToRight}{literal(p.Value)}{CompiledText.EndOfIsolate}",
        PartKind.RightToLeft => $"{CompiledText.RightToLeft}{literal(p.Value)}{CompiledText.EndOfIsolate}",
        _ => literal(p.Value),
    }));

    /// <summary>The areas of one component that a build step reads, each after the rules for its English texts.</summary>
    public static IReadOnlyList<SourceCatalog> Checked(SourceSet set, string component, Func<string, bool> areas, Findings findings)
    {
        List<SourceCatalog> catalogs = [.. set.CatalogsOf(component).Where(c => areas(c.Area))];
        var rules = set.Rules(findings);
        foreach (var catalog in catalogs) rules.Check(catalog);
        return catalogs;
    }

    /// <summary>A message that the generated file cannot do without; null, with a finding, when there is none.</summary>
    public static SourceMessage? Needed(IEnumerable<SourceCatalog> catalogs, string component, string area, string name, Findings findings)
    {
        if (catalogs.FirstOrDefault(c => c.Area == area)?.Messages.FirstOrDefault(m => m.Name == name) is { } message) return message;
        findings.Error($"{Repository.OtherCatalogs}/{component}/{area}{Repository.CatalogEnding}", Generated.Rule, $"the message {area}.{name} is missing");
        return null;
    }
}
