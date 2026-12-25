using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// The rules of <c>CATALOG_FORMAT.md</c> §8 for the English texts of a source catalog, after its shape has been read: V-02 for
/// placeholders, V-04, V-05, V-07 to V-12, V-17, V-18 and V-20.
/// </summary>
/// <param name="measure">How long the English texts get.</param>
/// <param name="find">A message of any component by its ID.</param>
internal sealed partial class SourceRules(Findings findings, Language english, Glossary glossary, KeyNamesInText keys, Measure measure, Func<string, SourceMessage?> find)
{
    private const int FewestWordsWithoutNote = 4;
    private const string Ellipsis = "…";

    public void Check(SourceCatalog catalog)
    {
        foreach (var message in catalog.Messages) Check(message);
        CheckTypedWords(catalog);
    }

    /// <summary>
    /// Rule V-10 for the areas of one component. The baseline has such pairs, and a letter that people know is worth more than
    /// a rule, so it is a warning.
    /// </summary>
    public void CheckAccessKeys(IEnumerable<SourceCatalog> catalogs)
    {
        var texts = from message in catalogs.SelectMany(c => c.Messages)
                    from variant in message.Variants
                    where message.Mnemonics.Count > 0
                    from key in AccessKeyMarker.KeysOf(variant.Text.Raw)
                    select new KeyedText<(SourceMessage Message, Variant Variant)>((message, variant), message, variant.Member, key);
        foreach (var ((message, variant), key, group, other) in AccessKeyRules.Duplicates(texts))
            findings.Warning(message.Catalog.Source, variant.Offset, "V-10", $"{message.Id}{variant.Key}: the access key “{key}” is that of {other.Id} too, in the group {group}");
    }

    /// <summary>Rule V-02 for the areas of the installers: Inno Setup finds a custom message by its name alone, in upper or lower case.</summary>
    public void CheckInstallerNames(IEnumerable<SourceCatalog> catalogs)
    {
        foreach (var same in catalogs.SelectMany(c => c.Messages).GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            foreach (var message in same.Skip(1))
                findings.Error(message.Catalog.Source, message.Offset, "V-02", $"{message.Id}: the installers have a message of that name, {same.First().Id}");
    }

    private void Check(SourceMessage message)
    {
        CheckMetadata(message);
        if (message.Variants.Count == 0) return; // the reader has said why
        foreach (var variant in message.Variants)
        {
            if (variant.Text.Problem is { } problem) Error(message, variant, "V-05", problem);
            if (CharacterRules.Forbidden(variant.Text.Raw) is { } forbidden) Error(message, variant, "V-07", forbidden);
        }
        // A text that cannot be split into its parts has no form that a person reads, which the other rules are about.
        if (message.Variants.Any(v => v.Text.Problem is not null)) return;

        CheckNote(message);
        CheckPlaceholders(message);
        CheckQuotes(message);
        foreach (var variant in message.Variants)
        {
            if (!english.RightToLeft && variant.Text.Parts.Any(p => p.Kind == PartKind.LeftToRight))
                Error(message, variant, "V-05", "“{ltr:…}” stands only in the catalog of a right-to-left language");
            if (CharacterRules.WhiteSpace(variant.Text.Skeleton, message.Role == "hint") is { } space) Error(message, variant, "V-08", space);
            if (variant.Text.Skeleton.Contains('↔') && !message.Sides) Error(message, variant, "V-11", "“↔” stands only in a message with the field “sides”");
            CheckKeys(message, variant);
            CheckStyle(message, variant);
            CheckLength(message, variant);
            if (message.Role == "proposedName" && ProposedNames.Problem(measure, message, variant.Text) is { } name) Error(message, variant, "V-20", name);
        }
    }

    // What a translator reads beside the text goes into the translation files too.
    private void CheckMetadata(SourceMessage message)
    {
        IEnumerable<string?> texts = [message.Note, message.Reference, .. message.Args.Select(a => a.Example)];
        foreach (string text in texts.OfType<string>())
            if (CharacterRules.Forbidden(text) is { } forbidden) Error(message, null, "V-07", forbidden + ", in its note, its reference or an example");
    }

    private void CheckPlaceholders(SourceMessage message)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variant in message.Variants)
            foreach (string name in variant.Text.Placeholders)
            {
                used.Add(name);
                if (message.Arg(name) is not { } arg) Error(message, variant, "V-02", $"the placeholder {{{name}}} is not declared in “args”");
                else if (arg.Kind == PlaceholderKind.Enum) Error(message, variant, "V-02", $"the placeholder {{{name}}} is an enum: it selects the text and never stands in it");
            }
        // One form of a language can stand for many numbers, so a text that does not say its number is no plural text.
        if (message.Plural is { } plural)
            foreach (var variant in message.Variants.Where(v => !v.Text.Placeholders.Contains(plural.Name)))
                Error(message, variant, "V-04", $"the text does not show the number {{{plural.Name}}}; two texts for one thing and for several are selected by OneOrMany");
        foreach (var arg in message.Args)
            if (arg != message.Select && !used.Contains(arg.Name))
                findings.Error(message.Catalog.Source, arg.Offset, "V-02", $"{message.Id}: the placeholder {{{arg.Name}}} is declared, but no text uses it");
    }

    private void CheckKeys(SourceMessage message, Variant variant)
    {
        var text = new FlatText(message, variant.Text);
        foreach (var key in keys.Find(text, message.Role).Where(k => k.IsCertain))
            Error(message, variant, "V-12", $"the text names the key {Findings.Quote(key.Name)}; a “key” or “command” placeholder gives it its name in each language");
        foreach (var word in KeyTokens.Find(text.Value, message.Role == "hint").Where(t => t is { IsWord: true, Decision: KeyDecision.Key }))
            findings.Warning(message.Catalog.Source, variant.Offset, "V-12", $"{message.Id}{variant.Key}: {Findings.Quote(word.Text)} seems to name a key; a “key” placeholder gives it its name in each language");
    }

    private void CheckNote(SourceMessage message)
    {
        if (!string.IsNullOrWhiteSpace(message.Note)) return;
        var texts = message.Variants.Select(v => message.Shown(v.Text.Skeleton)).ToList();
        string? reason =
            texts.Max(t => Words.Count(t)) < FewestWordsWithoutNote ? $"has fewer than {FewestWordsWithoutNote} words"
            : message.Args.FirstOrDefault(a => a.Kind is PlaceholderKind.Text or PlaceholderKind.Msg or PlaceholderKind.Code) is { } arg ? $"has the placeholder {{{arg.Name}}}, whose content only a note can say"
            : texts.Any(t => t.Length > 0 && char.IsLower(t[0])) ? "starts with a lower-case letter"
            : message.Role == "typedWord" ? "is a word that people type"
            : null;
        if (reason is not null) Error(message, null, "V-17", $"the message {reason} and needs a “note” for translators");
    }

    private void CheckStyle(SourceMessage message, Variant variant)
    {
        string text = message.Shown(variant.Text.Skeleton);
        if (text.Contains("(s)", StringComparison.Ordinal) || text.Contains("(es)", StringComparison.Ordinal))
            Error(message, variant, "V-17", "“(s)” or “(es)” stands for a plural; use a plural message");
        if (AndOr.IsMatch(text)) Error(message, variant, "V-17", "the text holds “and/or”");
        if (LatinAbbreviation.Match(text) is { Success: true } abbreviation)
            Error(message, variant, "V-17", $"the text holds the abbreviation {Findings.Quote(abbreviation.Value)}; write “for example”, “that is” or the list");
        if (DoubledMark.Match(text) is { Success: true } mark) Error(message, variant, "V-17", $"the text holds {Findings.Quote(mark.Value)}");
        foreach (Match run in Periods.Matches(text))
        {
            if (run.Length > 2) Error(message, variant, "V-17", "three periods stand for an ellipsis; write “…”");
            else if (!StandsAlone(text, run)) Error(message, variant, "V-17", "two periods stand side by side");
        }

        if (CatalogSchema.SentenceRoles.Contains(message.Role) && text.Length > 0 && char.IsLower(text[0]) && !glossary.StartsWithFixedTerm(text))
            findings.Warning(message.Catalog.Source, variant.Offset, "V-17", $"{message.Id}{variant.Key}: the text of the role {message.Role} starts with a lower-case letter");
        CheckPhrases(message, variant);
    }

    // The name of the parent folder, "..", is a word of its own or a quoted name.
    private static bool StandsAlone(string text, Match run)
    {
        return IsEdge(run.Index - 1) && IsEdge(run.Index + run.Length);
        bool IsEdge(int at) => at < 0 || at >= text.Length || char.IsWhiteSpace(text[at]) || text[at] is '“' or '”' or '"' or '(' or ')';
    }

    private void CheckPhrases(SourceMessage message, Variant variant)
    {
        var before = new StringBuilder();
        foreach (var part in variant.Text.Parts)
        {
            if (part.Kind != PartKind.Placeholder)
            {
                before.Append(part.Value);
                continue;
            }
            string text = before.ToString();
            if (message.Arg(part.Value) is { IsPhrase: true } && text.Length > 0 && !text.EndsWith(": ", StringComparison.Ordinal)
                && text.Count(c => c == '(') <= text.Count(c => c == ')'))
                Error(message, variant, "V-17", $"{{{part.Value}}} is a finished phrase: it stands at the start of the text, after “: ” or inside parentheses, because it cannot take another case");
            before.Append(MessageText.Hole);
        }
    }

    // One message repeats another's text as a name, so the two have to stay the same.
    private void CheckQuotes(SourceMessage message)
    {
        foreach (var quoted in message.Quotes)
        {
            if (find(quoted.Text) is not { } other)
            {
                findings.Error(message.Catalog.Source, quoted.Offset, "V-17", $"{message.Id} quotes {quoted.Text}, which is no message");
                continue;
            }
            var names = other.Variants.Select(v => other.Shown(v.Text.Skeleton)).Select(t => t.EndsWith(Ellipsis, StringComparison.Ordinal) ? t[..^1] : t).ToList();
            foreach (var texts in message.Variants.GroupBy(v => (v.Member, v.Category)))
                if (!texts.Any(v => names.Any(n => message.Shown(v.Text.Skeleton).Contains(n, StringComparison.Ordinal))))
                    Error(message, texts.First(), "V-17", $"the text does not contain that of {other.Id}, which it quotes: {Findings.Quote(names.Count > 0 ? names[0] : "")}");
        }
    }

    private void CheckLength(SourceMessage message, Variant variant)
    {
        if (SystemTemplate.LengthProblem(message, variant.Text.Skeleton) is { } question) Error(message, variant, "V-09", question);
        if (message.Max is { } max && measure.Longest(message, variant.Text) is { } text && text.Length > max)
            Error(message, variant, "V-09", string.Create(CultureInfo.InvariantCulture, $"the text has {text.Length} characters with its placeholders at their longest; the most is {max}"));
        if (measure.Cells(message, variant.Text) is not { } width) return;
        if ((variant.Step ?? message.Steps) == message.Steps && measure.WidthLimit(message) is { } cells && width > cells)
            Error(message, variant, "V-09", string.Create(CultureInfo.InvariantCulture, $"the text takes {width} cells of a terminal with its placeholders at their longest; the most is {cells}"));
        if (variant.Step > 1 && measure.Cells(message, message.Text(variant.Member, variant.Category, variant.Step - 1)) is { } wider && width > wider)
            Error(message, variant, "V-09", string.Create(CultureInfo.InvariantCulture, $"the step takes {width} cells of a terminal, more than the {wider} of the step before it"));
    }

    private void CheckTypedWords(SourceCatalog catalog)
    {
        var words = catalog.Messages.Where(m => m.Role == TypedWords.Role).SelectMany(m => m.Variants.Select(v => (Message: m, Variant: v))).ToList();
        foreach (var (message, variant) in words)
            if (TypedWords.Problem(message, variant.Text.Raw, english) is { } problem) Error(message, variant, "V-18", problem);
        foreach (var ((message, variant), other) in TypedWords.Shared(words.Select(w => (w, w.Message.Id, w.Variant.Text.Raw))))
            Error(message, variant, "V-18", $"{Findings.Quote(variant.Text.Raw)} confirms {other} too; one word confirms one action");
    }

    private void Error(SourceMessage message, Variant? variant, string rule, string problem) =>
        findings.Error(message.Catalog.Source, variant?.Offset ?? message.Offset, rule, $"{message.Id}{variant?.Key}: {problem}");

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    internal static partial Regex Words { get; }

    [GeneratedRegex(@"(?<!\p{L})and/or(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AndOr { get; }

    [GeneratedRegex(@"(?<![\p{L}\p{N}/])(e\.g\.|i\.e\.|etc\.)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LatinAbbreviation { get; }

    [GeneratedRegex(@",,|;;|!!|\?\?")]
    private static partial Regex DoubledMark { get; }

    [GeneratedRegex(@"\.{2,}")]
    private static partial Regex Periods { get; }
}
