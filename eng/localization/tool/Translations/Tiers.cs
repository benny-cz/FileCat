namespace FileCat.Localization.Tool;

/// <summary>
/// How much of a kind of text a native reader sees before a language is called reviewed (decision D-L63): all of tier A, and
/// a sample of the other two.
/// </summary>
internal enum Tier { A, B, C }

/// <summary>The tier of each role (<c>CONVERSION_RULES.md</c> §8.6).</summary>
internal static class Tiers
{
    /// <summary>In the order of the roles there.</summary>
    public static IReadOnlyDictionary<Tier, string[]> Roles { get; } = new Dictionary<Tier, string[]>
    {
        [Tier.A] =
        [
            "button", "choice", "menuHeader", "menuItem", "commandTitle", "keyBar", "title", "label", "column", "question", TypedWords.Role, "placeholderText", "proposedName", "installer", "system", "native",
        ],
        [Tier.B] = ["commandDescription", "tooltip", "status", "notification", "dialogBody", "help", "hint", "accessibleName", "accessibleHelp", "announcement", "keywords", "consoleHelp"],
        [Tier.C] = ["error", "report", "inspectorLabel", "inspectorValue"],
    };

    private static readonly Dictionary<string, Tier> s_byRole = Roles.SelectMany(t => t.Value.Select(r => (Role: r, Tier: t.Key))).ToDictionary(r => r.Role, r => r.Tier, StringComparer.Ordinal);

    /// <summary>A message about something that cannot be undone is read by a person, whatever its role.</summary>
    public static Tier Of(SourceMessage message) => message.Safety ? Tier.A : s_byRole[message.Role];

    /// <summary>The words of a message's English text, without what its placeholders show: those of its longest variant.</summary>
    public static int WordsOf(SourceMessage message) => message.Variants.Max(v => SourceRules.Words.Count(v.Text.Skeleton));

    /// <summary>The messages that every translated language has an entry for, in the order of the catalogs.</summary>
    public static IEnumerable<SourceMessage> Translated(SourceSet set) => set.Translated.SelectMany(c => c.Messages).Where(m => !m.English);
}
