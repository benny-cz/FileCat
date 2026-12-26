using System.Globalization;
using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>
/// The texts of a pseudo-language, which are made of the English ones by the rules of <c>CATALOG_FORMAT.md</c> §11. They
/// show what the product does with longer, wider or mirrored text, and which texts are in no catalog.
/// </summary>
internal sealed class PseudoTexts(SourceSet set, Language language)
{
    public const string LongWord = "ĺóñĝŵóŕďťĥáťçáññóťŵŕápáťáĺĺš";

    /// <summary>A text longer than this gets the long word.</summary>
    private const int LongText = 30;

    private const string Accented = "aácçdďeégĝhĥiíjĵkķlĺnñoórŕsštťuúwŵyýzžAÁCÇDĎEÉGĜHĤIÍJĴKĶLĹNÑOÓRŔSŠTŤUÚWŴYÝZŽ";
    private const string Hebrew = "aאbבcכdדeעfטgגhהiיjזkקlלmמnנoוpפqקrרsסtתuוvבwשxצyיzז";
    private const string FullWidth = ",，.。:：;；?？!！";
    private const string Han = "文件夹复制移动删除打开保存设置查看编辑搜";
    private const string Vowels = "áéíóúÁÉÍÓÚ";
    private static readonly string[] Wrapping =
        ["dialogBody", "question", "tooltip", "notification", "status", "help", "report", "commandDescription", "accessibleHelp", "error", "installer", "native", "consoleHelp"];

    /// <summary>A text of up to so many characters gets so many tenths of its length.</summary>
    private static readonly (int Characters, int Tenths)[] Expansion = [(10, 25), (20, 20), (30, 18), (50, 16), (70, 14), (int.MaxValue, 13)];

    private readonly Measure _english = new(set, set.English);

    /// <summary>A character of the text that a person reads, or a placeholder or directive, which stays as it is.</summary>
    private readonly record struct Sign(char Character, bool IsMarked = false, TextPart? Part = null)
    {
        public bool IsSpace => Part is null && Character is ' ' or '\u00A0';
        public bool IsWord => Part is null && char.IsLetterOrDigit(Character);
    }

    /// <summary>What a compiler asks for.</summary>
    public (MessageText Text, SlotState State)? Text(SourceMessage message, string? member, string? category, int? step) =>
        (Of(message, message.Text(member, category, step)), SlotState.Reviewed);

    public MessageText Of(SourceMessage message, MessageText english)
    {
        bool isTyped = message.Role == TypedWords.Role, isPlain = isTyped || message.Role is "keywords" or "proposedName";
        // An accented or a Chinese keyboard types the English word; the mirrored language has its own letters.
        if (isTyped && language.Pseudo != "mirror") return english;
        var signs = SignsOf(message, english);
        var (opening, closing) = ('[', ']');
        switch (language.Pseudo)
        {
            case "expand": signs = Expand(message, english, signs, isPlain); break;
            case "mirror": signs = Mapped(signs, c => c switch { '→' => '←', '▸' => '◂', _ => In(Hebrew, char.ToLowerInvariant(c)) ?? c }); break;
            default:
                signs = Widen(message, signs, isPlain);
                (opening, closing) = ('［', '］');
                break;
        }
        return MessageText.Parse(Raw(message, isPlain ? signs : [new(opening), .. signs, new(closing)]));
    }

    private List<Sign> Expand(SourceMessage message, MessageText english, List<Sign> signs, bool isPlain)
    {
        signs = Mapped(signs, c => In(Accented, c) ?? c);
        if (isPlain) return signs;
        int length = LengthOf(signs);
        int? room = Room(message, english);
        signs = message.Role == "hint" ? [.. Items(signs).SelectMany(item => item.IsGap ? item.Signs : Lengthened(item.Signs, ref room))] : Lengthened(signs, ref room);
        if (length <= LongText || room is not null || !Wrapping.Contains(message.Role)) return signs;
        bool hasMark = signs[^1] is { Part: null, Character: '.' or ':' or '!' or '?' or '…' };
        signs.InsertRange(signs.Count - (hasMark ? 1 : 0), $" {LongWord}".Select(c => new Sign(c)));
        return signs;
    }

    /// <summary>
    /// How many characters a text may still get beside its brackets, when the message has a limit. The placeholders count
    /// with their longest values, as in rule V-09.
    /// </summary>
    private int? Room(SourceMessage message, MessageText english)
    {
        int own = english.Skeleton.Length;
        int? characters = message.Max - (_english.Longest(message, english)?.Length ?? own), cells = message.Cells - (_english.Cells(message, english) ?? own);
        int? room = characters is null || cells < characters ? cells : characters;
        return room is null ? null : Math.Max(room.Value - 2, 0);
    }

    /// <summary>Doubles the vowels one at a time, from the first to the last and again from the first, until the text has its length.</summary>
    private static List<Sign> Lengthened(List<Sign> signs, ref int? room)
    {
        int length = LengthOf(signs), tenths = Expansion.First(e => length <= e.Characters).Tenths;
        int missing = Math.Min((length * tenths + 9) / 10 - length, room ?? int.MaxValue);
        if (missing <= 0) return signs;
        room -= missing;
        int vowels = signs.Count(IsVowel);
        if (vowels == 0) return [.. signs, .. Enumerable.Repeat(new Sign('~'), missing)];
        var lengthened = new List<Sign>(signs.Count + missing);
        int at = 0;
        foreach (var sign in signs)
        {
            lengthened.Add(sign);
            if (IsVowel(sign)) lengthened.AddRange(Enumerable.Repeat(new Sign(sign.Character), missing / vowels + (at++ < missing % vowels ? 1 : 0)));
        }
        return lengthened;

        static bool IsVowel(Sign sign) => sign.Part is null && Vowels.Contains(sign.Character);
    }

    /// <summary>The items of a row, and the runs of two or more spaces between them.</summary>
    private static IEnumerable<(List<Sign> Signs, bool IsGap)> Items(List<Sign> signs)
    {
        int start = 0;
        for (int i = 0; i < signs.Count; i++)
        {
            int end = i;
            while (end < signs.Count && signs[end].IsSpace) end++;
            if (end - i < 2) continue;
            yield return (signs[start..i], false);
            yield return (signs[i..end], true);
            (start, i) = (end, end - 1);
        }
        yield return (signs[start..], false);
    }

    private static List<Sign> Widen(SourceMessage message, List<Sign> signs, bool isPlain)
    {
        var wide = new List<Sign>();
        var keys = signs.Where(s => s.IsMarked).Select(s => new Sign(char.ToUpperInvariant(s.Character), IsMarked: true)).ToList();
        signs = [.. signs.Select(s => s with { IsMarked = false })];
        for (int i = 0; i < signs.Count;)
        {
            int end = i;
            if (signs[i].IsWord)
            {
                while (end < signs.Count && signs[end].IsWord) end++;
                wide.AddRange(Word(signs[i..end]));
            }
            else if (signs[i].IsSpace)
            {
                while (end < signs.Count && signs[end].IsSpace) end++;
                if (isPlain || message.Role == "hint" && end - i > 1) wide.AddRange(signs[i..end]);
            }
            else
            {
                wide.Add(isPlain || signs[i].Part is not null ? signs[i] : signs[i] with { Character = In(FullWidth, signs[i].Character) ?? signs[i].Character });
                end++;
            }
            i = end;
        }
        foreach (var key in keys) wide.AddRange([new('('), key, new(')')]);
        return wide;

        static List<Sign> Word(List<Sign> word)
        {
            if (word.TrueForAll(s => char.IsAsciiDigit(s.Character))) return word;
            int first = word.Sum(s => s.Character) % Han.Length;
            return word.Count <= 4 ? [new(Han[first])] : [new(Han[first]), new(Han[(first + 1) % Han.Length])];
        }
    }

    private static List<Sign> Mapped(List<Sign> signs, Func<char, char> map) => [.. signs.Select(s => s.Part is null ? s with { Character = map(s.Character) } : s)];

    /// <summary>What follows a character in a table of pairs.</summary>
    private static char? In(string pairs, char character)
    {
        for (int i = 0; i < pairs.Length; i += 2)
            if (pairs[i] == character) return pairs[i + 1];
        return null;
    }

    private static int LengthOf(List<Sign> signs) => signs.Count(s => s.Part is null);

    private static List<Sign> SignsOf(SourceMessage message, MessageText text)
    {
        bool hasKeys = message.Mnemonics.Count > 0;
        var signs = new List<Sign>();
        foreach (var part in text.Parts)
        {
            if (part.Kind != PartKind.Literal)
            {
                signs.Add(new Sign(default, Part: part));
                continue;
            }
            for (int i = 0; i < part.Value.Length; i++)
            {
                // In a text with an access key, "_x" marks the letter and "__" is an underscore.
                bool isMarker = hasKeys && part.Value[i] == '_' && i + 1 < part.Value.Length;
                if (isMarker) i++;
                signs.Add(new Sign(part.Value[i], IsMarked: isMarker && part.Value[i] != '_'));
            }
        }
        return signs;
    }

    private static string Raw(SourceMessage message, IEnumerable<Sign> signs)
    {
        bool hasKeys = message.Mnemonics.Count > 0;
        return MessageText.Write(signs.Select(s => s.Part ?? new TextPart(PartKind.Literal, s.IsMarked ? $"_{s.Character}" : hasKeys && s.Character == '_' ? "__" : s.Character.ToString(CultureInfo.InvariantCulture))));
    }
}
