using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Messages;

namespace FileCat.Core.Localization;

/// <summary>What joins the last two items of a list.</summary>
public enum ListKind
{
    And,
    Or,

    /// <summary>A comma alone, for a list that is not part of a sentence.</summary>
    Plain,
}

/// <summary>
/// What a list's last item begins with. A Hebrew "and" is one word with a Hebrew item, and has a hyphen before a digit and
/// before any other letter.
/// </summary>
public enum ListNext { OwnScript, Other }

public static partial class Fmt
{
    /// <summary>Whole sentences, one after the other. Here and in the next six, what is null or empty is left out.</summary>
    public static LocalizedText Sentences(params ReadOnlySpan<LocalizedText?> parts) => Joined(MessageIndex.Lists_Sentences, parts);

    public static LocalizedText Lines(params ReadOnlySpan<LocalizedText?> lines) => Joined(MessageIndex.Lists_Lines, lines);

    /// <summary>The parts of a status row or a caption: "12 items · 3 marked".</summary>
    public static LocalizedText Parts(params ReadOnlySpan<LocalizedText?> parts) => Joined(MessageIndex.Lists_Parts, parts);

    /// <summary>Clauses, notes or reasons in one line, where each may hold commas: "not read; the file changed".</summary>
    public static LocalizedText Clauses(params ReadOnlySpan<LocalizedText?> clauses) => Joined(MessageIndex.Lists_Clauses, clauses);

    /// <summary>Two texts on one row with a gap between them.</summary>
    public static LocalizedText Gap(LocalizedText? left, LocalizedText? right) => Joined(MessageIndex.Lists_Gap, left, right);

    public static LocalizedText LabelValue(LocalizedText label, LocalizedText value) => Joined(MessageIndex.Lists_LabelValue, label, value);

    /// <summary>A source and its destination, an old and a new value, or a way through menus.</summary>
    public static LocalizedText Route(LocalizedText from, LocalizedText to) => Joined(MessageIndex.Lists_Route, from, to);

    public static LocalizedText Range(LocalizedText low, LocalizedText high) => Joined(MessageIndex.Lists_Range, low, high);

    /// <summary>A command's title with its English one after it, for a person who has looked for that one.</summary>
    public static LocalizedText TitleWithEnglish(LocalizedText title) => ListsMsg.TitleWithEnglishText(title, new(new RenderedContent(title.ToEnglish(), IsEnglish: true)));

    /// <summary>One line for each item, with a bullet.</summary>
    public static LocalizedText Bullets(IEnumerable<LocalizedText> items) => Lines([.. items.Where(i => !i.IsEmpty).Select(ListsMsg.BulletText)]);

    public static LocalizedText List(IEnumerable<LocalizedText> items, ListKind kind)
    {
        var all = items.ToList();
        if (all.Count < 2) return all.Count == 0 ? LocalizedText.Empty : all[0];

        // From the end, so that each joint holds one item and the rest.
        var list = all[^1];
        for (int i = all.Count - 2; i >= 0; i--) list = Joint(JointOf(kind, isFirst: i == 0, isLast: i == all.Count - 2), all[i], list);
        return list;
    }

    /// <summary>The first items, and how many more there are.</summary>
    /// <param name="max">The number of items that are shown.</param>
    /// <param name="moreCount">The number of those that are not.</param>
    public static LocalizedText List(IEnumerable<LocalizedText> items, ListKind kind, int max, long moreCount) =>
        List(moreCount > 0 ? items.Take(max).Append(ListsMsg.CountMoreText(moreCount)) : items.Take(max), kind);

    public static LocalizedText ListOfNames(IEnumerable<string> names, ListKind kind) => List(names.Select(NameText), kind);

    public static LocalizedText ListOfNames(IEnumerable<string> names, ListKind kind, int max, long moreCount) => List(names.Select(NameText), kind, max, moreCount);

    /// <summary>The text up to the end of its first sentence. A period in a name, in a number or in an abbreviation ends none.</summary>
    public static LocalizedText FirstSentence(LocalizedText text) => new(new FirstSentence(text));

    /// <summary>What the head of a report says about its language; null in English, which needs no such line.</summary>
    public static LocalizedText? LanguageLine() => Loc.Current.IsEnglish ? null : ListsMsg.LanguageLineText(Loc.Language.Endonym, Loc.Language.Id);

    /// <summary>Keys that do the same: "F8 or Del". Two that have one name are one.</summary>
    internal static LocalizedText OneOf(KeyChord[] chords, Rendering rendering)
    {
        var (names, keys) = (new HashSet<string>(), new List<LocalizedText>());
        foreach (var chord in chords)
            if (names.Add(KeyNames.Display(chord, rendering.Language, rendering.KeyNames))) keys.Add(LocalizedText.Of(MessageArg.Key(chord)));
        return List(keys, ListKind.Or);
    }

    /// <summary>The message joins the last two items of an "and" list, so the last item chooses its text.</summary>
    internal static bool IsLastJoint(int message) => message is MessageIndex.Lists_ListAndTwo or MessageIndex.Lists_ListAndEnd;

    /// <summary>Looks at the first letter or digit of an item as the reader of the list sees it.</summary>
    internal static ListNext NextOf(LocalizedText? item, Rendering rendering)
    {
        foreach (var character in (item?.Render(rendering.Bare) ?? "").EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(character) || character.Value is '"' or '\'' or '“' or '”' or '„' or '‘' or '’' or '‚' or '«' or '»' or '‹' or '›') continue;
            return Scripts.Of(character) is not Script.Other and var script && script == Scripts.Of(rendering.Language.Script) ? ListNext.OwnScript : ListNext.Other;
        }
        return ListNext.Other;
    }

    private static LocalizedText NameText(string name) => LocalizedText.Of(MessageArg.Name(name));

    private static int JointOf(ListKind kind, bool isFirst, bool isLast) => (kind, isFirst, isLast) switch
    {
        (ListKind.And, true, true) => MessageIndex.Lists_ListAndTwo,
        (ListKind.And, true, false) => MessageIndex.Lists_ListAndStart,
        (ListKind.And, false, false) => MessageIndex.Lists_ListAndMiddle,
        (ListKind.And, false, true) => MessageIndex.Lists_ListAndEnd,
        (ListKind.Or, true, true) => MessageIndex.Lists_ListOrTwo,
        (ListKind.Or, true, false) => MessageIndex.Lists_ListOrStart,
        (ListKind.Or, false, false) => MessageIndex.Lists_ListOrMiddle,
        (ListKind.Or, false, true) => MessageIndex.Lists_ListOrEnd,
        _ => MessageIndex.Lists_ListPlain,
    };

    private static LocalizedText Joined(int message, params ReadOnlySpan<LocalizedText?> parts)
    {
        LocalizedText? joined = null;
        foreach (var part in parts)
            if (part is { IsEmpty: false }) joined = joined is null ? part : Joint(message, joined, part);
        return joined ?? LocalizedText.Empty;
    }

    private static LocalizedText Joint(int message, LocalizedText a, LocalizedText b) =>
        IsLastJoint(message)
            ? Loc.Defer(MessageIndex.Table, message, 0, 0, false, 0, MessageArg.None, a, b)
            : Loc.Defer(MessageIndex.Table, message, 0, 0, false, 0, a, b);
}
