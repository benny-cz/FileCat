using System.Text;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Elevation;

/// <summary>
/// What the administrator helper shows for consent (ADR-14, AI-13). The displayed plan is the consent boundary: a
/// same-user program can hand the helper a plan of its own, so every step the helper would run is shown, in pages the
/// consent window moves through, with a count of each kind of step (release issue I17: steps after the sixtieth used
/// to be summed up as "more steps of the same plan", and any HKU hive was called the requesting user's own).
/// </summary>
public static class ElevationConsent
{
    /// <summary>
    /// Steps per page: the task dialog does not scroll, so a page must leave its buttons on a 1080-pixel screen at 150%
    /// scaling (60 lines pushed them below the screen's edge in a runtime check).
    /// </summary>
    public const int PageSize = 20;

    /// <summary>Every step, numbered, in pages of <see cref="PageSize"/>; a plan of more than one page says which steps each shows.</summary>
    [DisplayText]
    public static IReadOnlyList<string> Pages(ElevationPlan plan)
    {
        var pages = new List<string>();
        for (int start = 0; start < plan.Steps.Count; start += PageSize)
        {
            int end = Math.Min(start + PageSize, plan.Steps.Count);
            var lines = new List<LocalizedText>(PageSize + 1);
            if (plan.Steps.Count > PageSize) lines.Add(ElevationMsg.StepsShownText(start + 1, end, plan.Steps.Count));
            for (int i = start; i < end; i++)
                lines.Add(ElevationMsg.NumberedStepText(i + 1, ElevationPlanCodec.Describe(plan.Steps[i], plan.UserSid)));
            pages.Add(Fmt.Lines([.. lines]).ToString());
        }
        return pages;
    }

    /// <summary>
    /// Plan fields are untrusted text. Keep them on one visible line: a NUL would terminate a native dialog string,
    /// and line or bidirectional controls could hide or rearrange the operations whose approval is being requested.
    /// Generated page separators are added after this conversion; the plan and the operations retain their exact bytes.
    /// </summary>
    public static string DisplayText(string text)
    {
        static bool Escape(char c) => char.IsControl(c) ||
            c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or
                '\u061C' or '\u200E' or '\u200F' or '\u2028' or '\u2029';
        if (!text.Any(Escape)) return text;
        var shown = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            // l10n: technical (an escaped character)
            if (Escape(c)) shown.Append($"\\u{(int)c:X4}");
            else shown.Append(c);
        }
        return shown.ToString();
    }

    /// <summary>
    /// A path or a key as the consent text shows it: whole, however long it is (every other text shortens a long one), and
    /// with the escapes of <see cref="DisplayText"/>. The bound is that of a stored text; Windows takes half of it.
    /// </summary>
    internal static LocalizedText Whole(PathValue path) => LocalizedText.Of(MessageArg.Path(path, max: ushort.MaxValue));

    /// <summary>The name of a value or a key as the consent text shows it, whole.</summary>
    internal static LocalizedText Whole(string name) => LocalizedText.Of(MessageArg.Name(name, max: ushort.MaxValue));

    /// <summary>
    /// What one approval covers, in the consent page's words: "This approval covers only these 940 steps: …; the helper exits
    /// when they finish." One step reads "this 1 step … when it finishes" (I669: "these 1 step … they finish").
    /// </summary>
    public static LocalizedText Coverage(ElevationPlan plan) => ElevationMsg.CoverageText(plan.Steps.Count, EachKind(plan));

    /// <summary>How many steps of each kind the plan holds, all kinds named: "940 steps: 900 permanent deletions, 40 Registry changes".</summary>
    public static LocalizedText Kinds(ElevationPlan plan) => ElevationMsg.StepKindsText(plan.Steps.Count, EachKind(plan));

    private static LocalizedText EachKind(ElevationPlan plan) => Fmt.List(plan.Steps.GroupBy(s => s.Verb).OrderBy(g => g.Key)
        .Select(g => KindText(g.Key, g.Count())), ListKind.Plain);

    private static LocalizedText KindText(ElevatedVerb verb, int count) => verb switch
    {
        ElevatedVerb.Registry => ElevationMsg.KindRegistryChangesText(count),
        ElevatedVerb.DeleteTree => ElevationMsg.KindPermanentDeletionsText(count),
        ElevatedVerb.CopyTree => ElevationMsg.KindCopiesText(count),
        ElevatedVerb.MoveItem => ElevationMsg.KindMovesText(count),
        ElevatedVerb.Rename => ElevationMsg.KindRenamesText(count),
        ElevatedVerb.CreateDirectory => ElevationMsg.KindNewFoldersText(count),
        ElevatedVerb.SetAttributes => ElevationMsg.KindAttributeChangesText(count),
        ElevatedVerb.ReadDevice => ElevationMsg.KindDriveReadsText(count),
        ElevatedVerb.EnumerateNtfsMetadata => ElevationMsg.KindMetadataReadsText(count),
        _ => ElevationMsg.KindOtherStepsText(count),
    };
}
