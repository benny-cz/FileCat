using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The key rows of the pages: their items, the row that a narrow terminal shows, and the chips of their keys
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.2).
/// </summary>
public sealed class HintRowTests
{
    private const string Pseudo = "qps-ploc";

    [Fact]
    public void Splits_at_runs_of_two_or_more_spaces()
    {
        var items = HintRow.Split(Row("{Enter} Commit  {F4} Editor   {F5} Save copy     Arrows"));
        Assert.Equal(["Enter Commit", "F4 Editor", "F5 Save copy", "Arrows"], items.Select(item => item.Segments.ToString()));
    }

    [Fact]
    public void Pairs_joined_by_single_spaces_are_one_item()
    {
        var item = Assert.Single(HintRow.Split(Row("{F1} Help {F3} View {F5} Copy")));
        Assert.Equal("F1 Help F3 View F5 Copy", item.Segments.ToString());
        Assert.Equal(["F1 Help", "F3 View", "F5 Copy"], HintRow.Pairs(item.Segments).Select(pair => string.Concat(pair.Segments.Select(part => part.Text))));
    }

    [Fact]
    public void Item_key_is_the_chord_of_its_first_key_segment()
    {
        var items = HintRow.Split(Row("{I}/{Escape} Back  Pack unavailable  Type delete, then {Enter}"));
        Assert.Equal([KeyChord.Parse("I"), null, KeyChord.Parse("Enter")], items.Select(item => item.Key));
    }

    /// <summary>
    /// Every key row that filecat-tui has: in English, in a language whose texts are longer, in one with wide characters and in one
    /// that is written from right to left.
    /// </summary>
    [Theory]
    [InlineData("en")]
    [InlineData(Pseudo)]
    [InlineData("qps-ploca")]
    [InlineData("qps-plocm")]
    public void Keeps_the_Escape_item_at_every_width(string language)
    {
        using var scope = Loc.UseForTest(language, keyNames: KeyNameUse.Terminal);
        var rows = CatalogForTests.All("FileCat.Terminal").Where(message => message.Role == "hint")
            .SelectMany(message => message.VariantKeys.SelectMany(variant => Enumerable.Range(1, message.Steps)
                .Select(step => (Id: $"{message.Id}{variant}@{step}", Items: HintRow.Split(CatalogForTests.Sample(message, variant, step).ToSegments()))))).ToList();
        Assert.NotEmpty(rows);
        foreach (var (id, items) in rows)
        {
            int required = items.Index().LastOrDefault(item => item.Item.Segments.Any(IsEscape), (Index: -1, Item: default)).Index;
            if (required < 0) continue;
            string way = string.Join("  ", items.Skip(required).Select(item => item.Segments.ToString()));
            for (int width = 20; width <= 200; width++)
            {
                string shown = HintRow.Fit(items, width).ToString();
                Assert.True(TerminalText.Width(shown) <= width, $"{id} at {width}: {shown}");
                Assert.True(TerminalText.Width(way) <= width ? shown.EndsWith(way, StringComparison.Ordinal)
                    : shown == TerminalText.Cell(way, width), $"{id} at {width}: {shown}");
            }
        }
    }

    [Fact]
    public void Escape_is_found_anywhere_in_an_item()
    {
        var items = HintRow.Split(Row("{Up}/{Down} Scroll   {Enter} Open   {I}/{Escape} Back"));
        Assert.Equal("I/Esc Back", HintRow.Fit(items, 16).ToString());
        Assert.Equal("Up/Down Scroll  I/Esc Back", HintRow.Fit(items, 26).ToString());
    }

    [Fact]
    public void Keeps_the_last_item_of_a_row_without_Escape()
    {
        var items = HintRow.Split(Row("{F1} Help  {F5} Copy  {F10} Quit"));
        Assert.Equal("F10 Quit", HintRow.Fit(items, 12).ToString());
        Assert.Equal("F1 Help  F10 Quit", HintRow.Fit(items, 20).ToString());
    }

    [Fact]
    public void Adds_items_from_the_left_while_the_required_items_still_fit()
    {
        var items = HintRow.Split(Row("{A} One  {B} Two  {D} Three  {E} Four  {Escape} Back"));
        Assert.Equal("A One  B Two  Esc Back", HintRow.Fit(items, "A One  B Two  Esc Back".Length).ToString());
    }

    [Fact]
    public void Required_items_alone_are_cut_at_the_width()
    {
        var items = HintRow.Split(Row("{Enter} Open  {Escape} Back to the list of jobs  {F10} Quit"));
        Assert.Equal(TerminalText.Cell("Esc Back to the list of jobs  F10 Quit", 14), HintRow.Fit(items, 14).ToString());
        Assert.Equal("Esc Back to the list of jobs  F10 Quit", HintRow.Fit(items, 38).ToString());
    }

    [Fact]
    public void FitKeys_takes_the_first_step_that_fits_and_the_last_when_none_does()
    {
        using var scenario = new TerminalScenarioSession(9_210_000);
        var steps = MtpMsg.UploadKeysWithHiddenMarks(ReviewKeys.Review);
        string wide = "Enter Copy  F9 Queue  F3 Paths  F4 Hidden  Esc Cancel", narrow = "Enter Copy  F9 Queue  F4 Hidden  Esc Cancel";
        Assert.Equal([wide, narrow], steps.Select(step => step.ToString()));
        Assert.Equal(wide, scenario.Session.FitKeys(wide.Length, steps).ToString());
        Assert.Equal(narrow, scenario.Session.FitKeys(wide.Length - 1, steps).ToString());
        Assert.Equal(narrow, scenario.Session.FitKeys(20, steps).ToString());
    }

    [Fact]
    public void A_list_of_one_step_is_shown_as_it_is()
    {
        using var scenario = new TerminalScenarioSession(9_210_001);
        var row = MtpMsg.UploadUnavailableKeysText(ReviewKeys.Review);
        Assert.Same(row, scenario.Session.FitKeys(200, [row]));
        Assert.Same(row, scenario.Session.FitKeys(10, [row]));
    }

    [Fact]
    public void Glues_a_key_to_its_label()
    {
        var text = Row("Go there with {Enter} Open now");
        // The line has room for the key, but not for the word that says what the key does.
        Assert.Equal(["Go there with ", "Enter Open now"], TerminalText.WordWrap(text, 20).Select(line => line.Text));
    }

    /// <summary>
    /// What is painted as a key is a key's part of the text, or a sign between two of them, whatever its label's words are: in
    /// this language each text stands in brackets, and the arrow keys are symbols.
    /// </summary>
    [Fact]
    public void Key_chips_come_from_key_segments()
    {
        Assert.Equal(["End"], Chips(Row("{End} End")));
        Assert.Equal(["F1/?", "?/F1", "/", "n/N"], Chips(Row("{F1}/? Help  ?/{F1} Help  / Find  n/N Hits")));
        using var scope = Loc.UseForTest(Pseudo, keyNames: KeyNameUse.Terminal);
        Assert.Equal([Name("Up") + "/" + Name("Down"), Name("Enter")], Chips(Row("[{Up}/{Down} Ŝćŕóļļ]   [{Enter} Up]")));
        foreach (var row in new[] { MtpMsg.RenameKeys(ReviewKeys.Details)[0], SessionMsg.ArchiveDeleteKeys(SessionMsg.TypedWordDeleteText)[0] })
        {
            string[] keys = [.. row.ToSegments().Where(part => part.Key is not null).Select(part => part.Text)];
            Assert.Equal(keys, Chips(row.ToSegments()).SelectMany(chip => chip.Split('/')));
        }

        static string Name(string key) => KeyNames.Display(KeyChord.Parse(key));
    }

    /// <summary>
    /// A key that no chord names is one all the same where its message says so: the "-S" of the viewer, the "n" of its
    /// search, the "1-9" of a list.
    /// </summary>
    [Fact]
    public void Written_keys_are_keys_of_the_row()
    {
        using var scope = Loc.UseForTest(Pseudo, keyNames: KeyNameUse.Terminal);
        var row = SessionMsg.FindAgainForwardKeys()[0].ToSegments();
        Assert.Equal(["n", "N"], Chips(row));
        Assert.All(HintRow.Split(row), item => Assert.Single(HintRow.Pairs(item.Segments)));
        // Where the key and the word after it fit on a line, it breaks before them and not between them.
        var sentence = SessionMsg.LongLinesWrapSAgainPansText.ToSegments();
        Assert.Contains(sentence, part => HintRow.IsKey(part) && part.Text == "-S");
        for (int width = 16; width < 40; width++)
            Assert.DoesNotContain(TerminalText.WordWrap(sentence, width), line => line.Text.TrimEnd().EndsWith("-S", StringComparison.Ordinal));
    }

    /// <summary>The key chips of a page's last row.</summary>
    private static List<string> Chips(TextSegments row)
    {
        var frame = new TerminalFrame(200, 4);
        frame.Put(3, 0, row);
        var chips = new List<string>();
        bool inside = false;
        foreach (var cell in frame.Compose(TerminalLook.Current).Rows[^1])
        {
            bool isKey = cell.Role == TerminalRole.ChipKey;
            if (isKey && inside) chips[^1] += cell.Text;
            else if (isKey) chips.Add(cell.Text);
            inside = isKey;
        }
        return chips;
    }

    private static bool IsEscape(TextSegment part) => part.Key is { Key: "Escape", Mods: KeyMods.None };

    /// <summary>A row as a catalog writes it, with the keys in braces: "{Enter} Commit  {Escape} Keep".</summary>
    internal static TextSegments Row(string row)
    {
        var parts = new List<TextSegment>();
        for (int at = 0; at < row.Length;)
        {
            int open = row.IndexOf('{', at), words = open < 0 ? row.Length : open;
            if (words > at) parts.Add(new TextSegment(row[at..words], SegmentKind.Literal, null, null));
            if (open < 0) break;
            int close = row.IndexOf('}', open);
            parts.AddRange(LocalizedText.Of(MessageArg.Key(KeyChord.Parse(row[(open + 1)..close]))).ToSegments());
            at = close + 1;
        }
        return new TextSegments(parts, leftToRightBase: true);
    }
}
