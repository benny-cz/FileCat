extern alias tool;

using System.Text.Json;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>The texts of the three pseudo-languages, by the rules of <c>docs/design/localization/CATALOG_FORMAT.md</c> §11.</summary>
public sealed class PseudoTests : IDisposable
{
    private const string Expanded = "qps-ploc", Wide = "qps-ploca", Mirrored = "qps-plocm";
    private const string LongWord = "ĺóñĝŵóŕďťĥáťçáññóťŵŕápáťáĺĺš";
    private const string WideCharacters = "文件夹复制移动删除打开保存设置查看编辑搜";
    private const string Key = "\"mnemonics\": [\"sample\"],";
    private readonly FixtureRepository _repository = new();

    public void Dispose() => _repository.Dispose();

    /// <summary>The text of a pseudo-language for an English text.</summary>
    /// <param name="fields">Further fields of the message, each with a comma after it.</param>
    /// <param name="args">The placeholders, each written <c>name: type</c>.</param>
    private string Of(string language, string english, string role = "label", string fields = "", params string[] args)
    {
        string types = string.Join(", ", args.Select(a => a.Split(": ", 2)).Select(a => $"\"{a[0]}\": {(a[1].StartsWith('{') ? a[1] : $"\"{a[1]}\"")}"));
        _repository.WriteMessages($"\"Case\": {{ \"text\": {JsonSerializer.Serialize(english)}, \"args\": {{ {types} }}, \"role\": \"{role}\", {fields} \"note\": \"A text of a test.\" }}");
        var findings = new Findings();
        var set = SourceSet.Read(new Repository(_repository.Root), _ => true, findings);
        Assert.Empty(findings.All);
        var message = set.Find("Core.Sample.Case")!;
        return new PseudoTexts(set, set.Languages!.Find(language)!).Of(message, message.Variants[0].Text).Raw;
    }

    private static string Many(char character, int times) => new(character, times);

    [Theory]
    [InlineData(1, 3)]
    [InlineData(10, 25)]
    [InlineData(11, 22)]
    [InlineData(20, 40)]
    [InlineData(21, 38)]
    [InlineData(30, 54)]
    [InlineData(31, 50)]
    [InlineData(50, 80)]
    [InlineData(51, 72)]
    [InlineData(70, 98)]
    [InlineData(71, 93)]
    [InlineData(200, 260)]
    public void Expansion_tiers(int length, int expected) =>
        Assert.Equal($"[{Many('á', 1 + expected - length)}{Many('b', length - 1)}]", Of(Expanded, "a" + Many('b', length - 1)));

    [Theory]
    [InlineData(Expanded, "ábçďéfĝĥíĵķĺmñópqŕšťúvŵxýž", "ÁBÇĎÉFĜĤÍĴĶĹMÑÓPQŔŠŤÚVŴXÝŽ")]
    [InlineData(Mirrored, "אבכדעטגהיזקלמנופקרסתובשציז", "אבכדעטגהיזקלמנופקרסתובשציז")]
    public void Letter_maps_are_the_tables_of_the_format(string language, string lower, string upper)
    {
        Assert.Equal(lower, Of(language, "abcdefghijklmnopqrstuvwxyz", "proposedName"));
        Assert.Equal(upper, Of(language, "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "proposedName"));
    }

    [Fact]
    public void Lengthening_doubles_vowels_in_turn_and_stops_at_max_or_cells()
    {
        Assert.Equal($"[F{Many('í', 6)} b{Many('á', 5)}ď]", Of(Expanded, "Fi bad")); // 6 characters become 15
        Assert.Equal("[Bfv~~~~~]", Of(Expanded, "Bfv"));

        Assert.Equal("[ÓÓpééñ ťĥém]", Of(Expanded, "Open them", fields: "\"max\": 13,"));
        Assert.Equal("[ÓÓpéñ ťĥém]", Of(Expanded, "Open them", fields: "\"max\": 12,"));
        Assert.Equal("[Ópéñ ťĥém]", Of(Expanded, "Open them", fields: "\"max\": 11,"));
        Assert.Equal("[Ópéñ ťĥém]", Of(Expanded, "Open them", fields: "\"max\": 9,"));
        Assert.Equal("[ÓÓpééñ ťĥém]", Of(Expanded, "Open them", "hint", "\"cells\": 13,"));
        Assert.Equal("[ÓÓpéñ ťĥém]", Of(Expanded, "Open them", "hint", "\"cells\": 13, \"max\": 12,"));

        // The limit is that of the text with its values, and a name takes up to 80 characters.
        Assert.Equal("[ÓÓpéñ {name}]", Of(Expanded, "Open {name}", fields: "\"max\": 88,", args: "name: name"));
    }

    [Fact]
    public void Long_word_is_added_above_30_characters_in_wrapping_roles_only()
    {
        string longer = Many('b', 31);
        Assert.DoesNotContain(LongWord, Of(Expanded, Many('b', 30), "status"), StringComparison.Ordinal);
        Assert.EndsWith($"~ {LongWord}]", Of(Expanded, longer, "status"), StringComparison.Ordinal);
        Assert.EndsWith($"{{name}} {LongWord}]", Of(Expanded, "This folder has the longest name: {name}", "status", args: "name: name"), StringComparison.Ordinal);
        foreach (char mark in ".:!?…") Assert.EndsWith($"ŵ {LongWord}{mark}]", Of(Expanded, $"The folder was here and is gone now{mark}", "status"), StringComparison.Ordinal);
        Assert.DoesNotContain(LongWord, Of(Expanded, longer, "status", "\"max\": 200,"), StringComparison.Ordinal);

        string[] wrapping = ["dialogBody", "question", "tooltip", "notification", "status", "help", "report", "commandDescription", "accessibleHelp", "error", "installer", "native", "consoleHelp"];
        foreach (string role in CatalogSchema.Roles.Except(["typedWord"]))
            Assert.Equal((role, wrapping.Contains(role)), (role, Of(Expanded, longer, role).Contains(LongWord, StringComparison.Ordinal)));
    }

    [Fact]
    public void Wide_variant_picks_characters_by_the_rule()
    {
        foreach (string word in new[] { "a", "Copy", "Paste", "x86", "Synchronize", "Äpfel" })
        {
            int first = word.Sum(c => c) % 20;
            Assert.Equal($"［{WideCharacters[first]}{(word.Length > 4 ? WideCharacters[(first + 1) % 20] : "")}］", Of(Wide, word));
        }
        Assert.Equal("［搜文］", Of(Wide, "bbbbk")); // the last character of the list, and after it the first
        Assert.Equal("［2026］", Of(Wide, "2026"));
        Assert.Equal(Of(Wide, "Open")[1..^1] + Of(Wide, "folders")[1..^1], Of(Wide, "Open folders")[1..^1]);
    }

    [Fact]
    public void Wide_variant_uses_full_width_punctuation()
    {
        Assert.Equal("［1，2。3：4；5？6！…］", Of(Wide, "1, 2. 3: 4; 5? 6!…"));
        Assert.Equal("［(1)/2-3“4”］", Of(Wide, "(1) / 2 - 3 “4”"));
        Assert.Equal("［1。\n2。］", Of(Wide, "1.\n2."));
    }

    [Fact]
    public void Typed_words_proposed_names_and_keywords_follow_their_rules()
    {
        Assert.Equal("delete", Of(Expanded, "delete", "typedWord"));
        Assert.Equal("delete", Of(Wide, "delete", "typedWord"));
        Assert.Equal("דעלעתע", Of(Mirrored, "delete", "typedWord"));

        Assert.Equal("Çópý {name}.ťxť", Of(Expanded, "Copy {name}.txt", "proposedName", args: "name: name"));
        Assert.Matches(@"^\p{IsCJKUnifiedIdeographs} \{name\}\.\p{IsCJKUnifiedIdeographs}$", Of(Wide, "Copy {name}.txt", "proposedName", args: "name: name"));
        Assert.Equal("כופי {name}.תצת", Of(Mirrored, "Copy {name}.txt", "proposedName", args: "name: name"));

        Assert.Equal("çópý ťó;móvé", Of(Expanded, "copy to;move", "keywords"));
        Assert.Matches(@"^\p{IsCJKUnifiedIdeographs} \p{IsCJKUnifiedIdeographs};\p{IsCJKUnifiedIdeographs}$", Of(Wide, "copy to;move", "keywords"));
        Assert.Equal("כופי תו;מובע", Of(Mirrored, "copy to;move", "keywords"));
    }

    [Fact]
    public void Mirrored_variant_uses_Hebrew_letters_and_keeps_digits() => Assert.Equal("[טילעס: 12, 3.5 (נוש)]", Of(Mirrored, "Files: 12, 3.5 (now)"));

    [Fact]
    public void Mirrored_variant_turns_the_arrows()
    {
        string[] ends = ["from: path", "to: path"];
        Assert.Equal("[{from} ← {to} ◂]", Of(Mirrored, "{from} → {to} ▸", args: ends));
        Assert.Equal("[{from} → {to}~~~~~]", Of(Expanded, "{from} → {to}", args: ends));
        Assert.Equal("[{key:→} ←]", Of(Mirrored, "{key:→} →")); // the name of a key stays
    }

    [Fact]
    public void Placeholders_directives_and_markers_survive()
    {
        const string text = "_Use {{x}} and {key:Ctrl} for {name}__1…", fields = $"\"max\": 40, {Key}"; // no room for more characters
        Assert.Equal("[_Úšé {{x}} áñď {key:Ctrl} fóŕ {name}__1…]", Of(Expanded, text, "button", fields, "name: name"));
        Assert.Equal("[_וסע {{צ}} אנד {key:Ctrl} טור {name}__1…]", Of(Mirrored, text, "button", fields, "name: name"));
        const string han = @"\p{IsCJKUnifiedIdeographs}";
        Assert.Matches($@"^［{han}\{{\{{{han}\}}\}}{han}\{{key:Ctrl\}}{han}\{{name\}}__1…\(_U\)］$", Of(Wide, text, "button", fields, "name: name"));

        Assert.Equal("［2(_2)］", Of(Wide, "_2", "menuItem", Key));
        Assert.Equal("[á_b]", Of(Expanded, "a_b", fields: "\"max\": 5,")); // no marker in a message without an access key
    }

    [Fact]
    public void Hint_rows_keep_their_item_count()
    {
        const string row = "{enter} Stay here   {key:1-9} Go  {esc} Back";
        string[] args = ["enter: { \"type\": \"key\", \"chord\": \"Enter\" }", "esc: { \"type\": \"key\", \"chord\": \"Escape\" }"];
        string expanded = Of(Expanded, row, "hint", args: args), wide = Of(Wide, row, "hint", args: args), mirrored = Of(Mirrored, row, "hint", args: args);

        Assert.Equal($"[{{enter}} Šť{Many('á', 6)}ý ĥ{Many('é', 6)}ŕ{Many('é', 6)}   {{key:1-9}} Ĝ{Many('ó', 6)}  {{esc}} B{Many('á', 9)}çķ]", expanded); // each item is lengthened by itself
        foreach (string text in new[] { expanded, wide, mirrored }) Assert.Null(HintRow.Problem(MessageText.Parse(row), MessageText.Parse(text)));
    }
}
