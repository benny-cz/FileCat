using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>What stands between two sections of a text that do not need each other. Each joins less tightly than the one before.</summary>
internal enum Joint { Sentence, Dot, Gap, Line }

/// <summary>
/// A section of a text with its outcomes, or sections that a joiner of <c>Fmt</c> puts side by side
/// (<c>CONVERSION_RULES.md</c> §3.3).
/// </summary>
/// <param name="Joint">What joins <paramref name="Sections"/>; null for a section that stands for itself.</param>
/// <param name="Outcomes">Null when there are too many.</param>
internal sealed record TextSection(Joint? Joint, IReadOnlyList<TextSection> Sections, IReadOnlyList<Outcome>? Outcomes)
{
    /// <summary>A gap has more than the two spaces that the joiner writes.</summary>
    public bool HasWideGap { get; init; }
}

/// <summary>Cuts a text at its sentences, middle dots, gaps and lines, so that what code chooses for one of them is chosen for it alone.</summary>
internal static partial class TextSections
{
    /// <summary>What is between two joints is a list of pieces, each with its outcomes.</summary>
    private readonly record struct Item(Joint? Joint, IReadOnlyList<Outcome> Piece, bool IsWide = false);

    /// <param name="pieces">The outcomes of what the text is joined from.</param>
    public static TextSection Of(IReadOnlyList<IReadOnlyList<Outcome>> pieces) => Grouped([.. ItemsOf(pieces)], Joint.Line);

    private static List<Item> ItemsOf(IReadOnlyList<IReadOnlyList<Outcome>> pieces)
    {
        var items = new List<Item>();
        for (int i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (piece is [{ Choices.Count: 0, Parts: [] }]) continue;
            if (piece is [{ Choices.Count: 0, Parts: [{ Words: { } words }] }])
            {
                int start = 0;
                foreach (Match joint in Separator().Matches(words))
                {
                    if (joint.Groups["sentence"].Success && !(joint.Index > 0 || EndsSentence(pieces, i)) || joint.Groups["sentence"].Success && joint.Index + 1 == words.Length && !StartsSentence(pieces, i + 1)) continue;
                    if (joint.Index > start) items.Add(new Item(null, [Outcome.Of(words[start..joint.Index])]));
                    items.Add(new Item(JointOf(joint), [], joint.Groups["gap"].Length > 2));
                    start = joint.Index + joint.Length;
                }
                if (start < words.Length) items.Add(new Item(null, [Outcome.Of(words[start..])]));
                continue;
            }
            var (before, after) = (SharedJoint(piece, atStart: true), SharedJoint(piece, atStart: false));
            if (before is Joint.Sentence && !(EndsSentence(pieces, i) && piece.All(o => o.Parts.Count == 0 || SentenceStart().IsMatch(FirstWords(o).TrimStart())))) before = null;
            if (after is Joint.Sentence && !StartsSentence(pieces, i + 1)) after = null;
            // What is nothing but a separator, for one of the cases, is one and not two.
            if (before is not null && piece.Any(o => o.Parts is [{ Words: { } only }] && only.All(c => c is ' ' or '\n' or '·'))) after = null;
            if (before is { } first) items.Add(new Item(first, []));
            items.Add(new Item(null, [.. piece.Select(o => Trimmed(o, before, after))]));
            if (after is { } last) items.Add(new Item(last, []));
        }
        return items;
    }

    private static TextSection Grouped(List<Item> items, Joint kind)
    {
        var groups = new List<List<Item>> { new() };
        foreach (var item in items)
            if (item.Joint == kind) groups.Add([]);
            else groups[^1].Add(item);
        if (groups.Count > 1 && groups.Any(g => g.Count == 0)) groups.RemoveAll(g => g.Count == 0); // an edge
        if (kind == Joint.Sentence)
        {
            // Sentences without a choice stay together.
            for (int i = groups.Count - 1; i > 0; i--)
                if (IsFixed(groups[i]) && IsFixed(groups[i - 1]))
                {
                    groups[i - 1].AddRange([new Item(null, [Outcome.Of(" ")]), .. groups[i]]);
                    groups.RemoveAt(i);
                }
            var sections = groups.Select(g => new TextSection(null, [], TextOutcomes.Joined(g.Select(i => i.Piece)))).ToArray();
            return sections is [var only] ? only : new TextSection(kind, sections, null);
        }
        var inner = groups.Select(g => Grouped(g, kind - 1)).ToArray();
        return inner is [var alone] ? alone : new TextSection(kind, inner, null) { HasWideGap = kind == Joint.Gap && items.Any(i => i.IsWide) };
    }

    private static bool IsFixed(List<Item> group) => group.All(i => i.Piece is [_]);

    private static Joint JointOf(Match separator) =>
        separator.Groups["line"].Success ? Joint.Line : separator.Groups["gap"].Success ? Joint.Gap : separator.Groups["dot"].Success ? Joint.Dot : Joint.Sentence;

    /// <summary>The separator with which every outcome that is not empty begins or ends; null when they differ or have none.</summary>
    private static Joint? SharedJoint(IReadOnlyList<Outcome> piece, bool atStart)
    {
        var joints = piece.Where(o => o.Parts.Count > 0).Select(o => atStart ? LeadOf(FirstWords(o)) : TrailOf(LastWords(o))).Distinct().ToArray();
        return joints is [{ } only] ? only : null;
    }

    private static Joint? LeadOf(string words) => words switch
    {
        ['\n', '\n', ..] => null,
        ['\n', ..] => Joint.Line,
        [' ', '·', ' ', ..] => Joint.Dot,
        [' ', ' ', ..] => Joint.Gap,
        [' ', ..] => Joint.Sentence,
        _ => null,
    };

    private static Joint? TrailOf(string words) => words switch
    {
        [.., '\n', '\n'] => null,
        [.., '\n'] => Joint.Line,
        [.., ' ', '·', ' '] => Joint.Dot,
        [.., ' ', ' '] => Joint.Gap,
        [.., ' '] when SentenceEnd().IsMatch(words[..^1]) => Joint.Sentence,
        _ => null,
    };

    private static Outcome Trimmed(Outcome outcome, Joint? before, Joint? after)
    {
        var parts = outcome.Parts.ToList();
        if (before is { } first && parts.Count > 0) parts[0] = new OutcomePart(Without(parts[0].Words!, first, atStart: true), null);
        if (after is { } last && parts.Count > 0 && parts[^1].Words is { } words) parts[^1] = new OutcomePart(Without(words, last, atStart: false), null);
        parts.RemoveAll(p => p.Words?.Length == 0);
        return outcome with { Parts = parts };
    }

    private static string Without(string words, Joint joint, bool atStart) => joint switch
    {
        Joint.Gap => atStart ? words.TrimStart(' ') : words.TrimEnd(' '),
        Joint.Dot => atStart ? words[3..] : words[..^3],
        _ => atStart ? words[1..] : words[..^1],
    };

    private static string FirstWords(Outcome outcome) => outcome.Parts is [{ Words: { } words }, ..] ? words : "";

    private static string LastWords(Outcome outcome) => outcome.Parts is [.., { Words: { } words }] ? words : "";

    /// <summary>Whatever is chosen, the text before this piece ends with a whole sentence.</summary>
    private static bool EndsSentence(IReadOnlyList<IReadOnlyList<Outcome>> pieces, int before)
    {
        for (int i = before - 1; i >= 0; i--)
        {
            if (!pieces[i].All(o => o.Parts.Count == 0 || SentenceEnd().IsMatch(LastWords(o)))) return false;
            if (pieces[i].All(o => o.Parts.Count > 0)) return true;
        }
        return false;
    }

    /// <summary>Whatever is chosen, the text from this piece on begins with a new sentence, or there is none.</summary>
    private static bool StartsSentence(IReadOnlyList<IReadOnlyList<Outcome>> pieces, int from)
    {
        for (int i = from; i < pieces.Count; i++)
        {
            if (!pieces[i].All(o => o.Parts.Count == 0 || o.Parts[0].Words is null || SentenceStart().IsMatch(FirstWords(o)))) return false;
            if (pieces[i].All(o => o.Parts.Count > 0)) return true;
        }
        return from < pieces.Count;
    }

    [GeneratedRegex(@"(?<line>(?<!\n)\n(?!\n))|(?<gap>  +)|(?<dot> · )|(?<sentence>(?:(?<=[.!?…][”""’')\]]?)|\A) (?=[\p{Lu}“""(\[]|\z))")]
    private static partial Regex Separator();

    [GeneratedRegex(@"[.!?…][”""’')\]]*\z")]
    private static partial Regex SentenceEnd();

    /// <summary>A new sentence begins with a capital, a quoted name or a value.</summary>
    [GeneratedRegex(@"\A(?:[\p{Lu}“""(\[]|\z)")]
    private static partial Regex SentenceStart();
}
