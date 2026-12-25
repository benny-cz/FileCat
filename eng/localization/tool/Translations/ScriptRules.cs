using System.Text;
using System.Text.RegularExpressions;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>
/// Rules V-14 and V-16: a translation is written in the letters of its language, and it is one, not the English text again.
/// Both ask a person to look.
/// </summary>
internal sealed partial class ScriptRules(SourceSet set, TranslationSet translations)
{
    /// <summary>The comment on an entry whose right translation is the English text.</summary>
    public const string SameAsEnglish = "Same as English";

    private readonly Script _script = Scripts.Of(translations.Language.Script);
    private readonly HashSet<string> _englishUnits = [.. UnitsIn(set, null)];
    private readonly HashSet<string> _units = [.. UnitsIn(set, null), .. UnitsIn(set, translations.Text)];

    public IEnumerable<EntryProblem> Check(SourceEntry source, PoEntry entry, IReadOnlyList<MessageText> texts)
    {
        // Rule V-18 decides which letters such a word has, and where it stays the English one.
        bool isTypedWord = source.Message.Role == TypedWords.Role;
        if (isTypedWord && TypedWords.IsFixed(source.Main.Raw, translations.Language)) yield break;
        bool isSame = texts.All(t => source.Texts.Any(e => e.Raw == t.Raw));
        bool hasWords = WordsBeside(source.Message.Shown(source.Main.Skeleton)).Any(w => !_englishUnits.Contains(w));
        if (isSame && hasWords && !entry.Comments.Contains(SameAsEnglish))
            yield return EntryProblem.Warning("V-16", null, $"the text is the English one; translate it, or say with the comment “# {SameAsEnglish}” that this is right");
        if (isTypedWord || source.Message.Role == "keywords") yield break; // these have the words that people type, English ones too

        string english = source.Message.Shown(source.Main.Skeleton);
        var known = Word.Matches(english).Select(w => w.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var (form, text) in texts.Index())
        {
            string own = Literals(source.Message, text);
            if (WordsBeside(own).FirstOrDefault(w => !known.Contains(w) && !_units.Contains(w) && w.EnumerateRunes().Any(IsForeign)) is { } foreign)
                yield return EntryProblem.Warning("V-14", form, $"{Findings.Quote(foreign)} is not written in the letters of the language, and the English text does not have it");
            if (_script != Script.Latin && hasWords && !(isSame && entry.Comments.Contains(SameAsEnglish)) && !own.EnumerateRunes().Any(r => Scripts.Of(r) == _script))
                yield return EntryProblem.Warning("V-14", form, "the text has no letter of the language's script");
        }
    }

    /// <summary>The words of a text without the names that stay as they are.</summary>
    private IEnumerable<string> WordsBeside(string text)
    {
        foreach (var term in set.Glossary.DoNotTranslate.OrderByDescending(t => t.Text.Length))
            foreach (int at in WholeWords.Find(text, term.Text).Reverse()) text = text.Remove(at, term.Text.Length).Insert(at, " ");
        foreach (string option in TermFinder.OptionsIn(text).ToList()) text = text.Replace(option, " ", StringComparison.Ordinal);
        return Word.Matches(text).Select(w => w.Value);
    }

    private bool IsForeign(Rune rune) => Rune.IsLetter(rune) && Scripts.Of(rune) != _script;

    /// <summary>What the translator has written in the language itself: not what a directive holds, nor a Latin access key.</summary>
    private string Literals(SourceMessage message, MessageText text)
    {
        string own = string.Concat(text.Parts.Select(p => p.Kind is PartKind.Literal or PartKind.RightToLeft or PartKind.Key ? p.Value : " "));
        if (message.Mnemonics.Count == 0) return own;
        return AccessKeyMarker.Strip(translations.Language.LatinAccessKeys ? LatinKey.Replace(own, "") : own);
    }

    /// <summary>The symbols of sizes and times in a language's own texts for them: "KB", "min".</summary>
    private static IEnumerable<string> UnitsIn(SourceSet set, Translation? texts) =>
        from message in set.CatalogsOf(ComponentCompiler.RegistryComponent).Where(c => c.Area == "Units").SelectMany(c => c.Messages)
        where message.Name.StartsWith("Size", StringComparison.Ordinal) || message.Name.StartsWith("Duration", StringComparison.Ordinal) || message.Name == "ByteSymbol"
        from variant in message.Variants
        let text = texts is null ? variant.Text : texts(message, variant.Member, variant.Category, variant.Step)?.Text
        where text is not null
        from word in Word.Matches(text.Skeleton)
        select word.Value;

    [GeneratedRegex(@"[\p{L}\p{M}][\p{L}\p{M}\p{N}]*")]
    private static partial Regex Word { get; }

    [GeneratedRegex(@"\(_\p{L}\)")]
    private static partial Regex LatinKey { get; }
}
