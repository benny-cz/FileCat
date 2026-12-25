using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// What the cells of a text hold in a language that is written from right to left
/// (<c>docs/design/localization/RIGHT_TO_LEFT.md</c> §7). The texts stand here in the order in which they are read, and what is
/// expected in the order of the cells, from the left.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class HebrewRowTests : IDisposable
{
    private const string Mirrored = "qps-plocm";

    private enum Text { Copy, Size, English, Keys, Place, Duration, Delete, Sides, Moves, Typed, Written, Long, Copied }

    private static readonly FixtureTexts s_texts = new(HebrewLanguage.Language,
    [
        new("העתקה אל {0}"),
        new("גודל: {0}"),
        new("3 folders, 12 files", IsMissing: true),
        new("{0} אישור  {1} ביטול", MessageFlags.Keys),
        new("בקובץ {0}, שורה {1}."),
        new("משך: {0}"),
        new("מחק {0}"),
        new("שמאל: {0} ↔ ימין: {1}", MessageFlags.Sides),
        new("{0}/{1} תנועה   {2} חזרה", MessageFlags.Keys),
        new("הקלד {0}, ואז {1}  {2} חזרה", MessageFlags.Keys),
        new("{key:Arrows} תנועה  {0} חזרה", MessageFlags.Keys),
        new("הקבצים האלה נמצאים בשתי התיקיות ולכן לא יועתקו שוב"),
        new("Copied {0} to {1}.", IsMissing: true),
    ]);

    private readonly IDisposable _language;

    public HebrewRowTests()
    {
        TerminalTextPolicy.Reset();
        _language = HebrewLanguage.Use();
    }

    public void Dispose()
    {
        _language.Dispose();
        TerminalTextPolicy.Reset();
    }

    private static LocalizedText Of(Text text, params ReadOnlySpan<MessageArg> values) => s_texts.Of((int)text, values);

    private static MessageArg Path(string path) => MessageArg.Path(new PathValue(path, path.StartsWith('/') ? PathSyntax.Slash : PathSyntax.Windows));

    private static MessageArg Key(string chord) => MessageArg.Key(KeyChord.Parse(chord));

    /// <summary>What the frame writes for one text, without the spaces behind it.</summary>
    private static string Cells(LocalizedText text, int width = 70) => Row(text, width).TrimEnd();

    private static string Row(LocalizedText text, int width)
    {
        var frame = new TerminalFrame(width, 3);
        frame.Put(1, 0, text);
        return RowText(frame, 1);
    }

    private static string RowText(TerminalFrame frame, int row) => frame.Compose(TerminalLook.Build(new LookInputs())).RowText(row).Replace((char)0x00a0, ' ');

    [Theory]
    [InlineData("copy", 70, @"C:\Work\a.txt לא הקתעה")]
    [InlineData("size", 70, "םיטייב 512 :לדוג")]
    [InlineData("english", 70, "3 folders, 12 files")]
    [InlineData("keys", 70, "Enter רושיא  Esc לוטיב")]
    [InlineData("copy", 16, @"…C:\Wor לא הקתעה")]
    public void Worked_rows_give_the_expected_cells(string row, int cells, string expected) => Assert.Equal(expected, Cells(row switch
    {
        "copy" => Of(Text.Copy, Path(@"C:\Work\a.txt")),
        "size" => Of(Text.Size, MessageArg.Size(512, SizeStyle.Exact)),
        "english" => Of(Text.English),
        _ => Of(Text.Keys, Key("Enter"), Key("Escape")),
    }, cells));

    [Fact]
    public void Path_and_number_segments_stay_left_to_right() =>
        Assert.Equal(@".1,234 הרוש ,D:\a b\c.txt ץבוקב", Cells(Of(Text.Place, Path(@"D:\a b\c.txt"), MessageArg.Number(1234))));

    [Fact]
    public void Size_and_duration_segments_follow_their_first_strong_character()
    {
        Assert.Equal("׳נש 3 ׳קד 5 :ךשמ", Cells(Of(Text.Duration, MessageArg.Duration(new TimeSpan(0, 5, 3)))));
        // The unit is not translated here, so the size begins with a Latin letter.
        Assert.Equal("1.5 MB :לדוג", Cells(Of(Text.Size, MessageArg.Size(1536 * 1024))));
        Assert.Equal("pdf.12 חוד קחמ", Cells(Of(Text.Delete, MessageArg.Name("דוח 12.pdf"))));
        Assert.Equal("c בא.txt קחמ", Cells(Of(Text.Delete, MessageArg.Name("c אב.txt"))));
    }

    [Fact]
    public void English_served_and_sides_messages_have_a_left_to_right_base()
    {
        Assert.Equal(@"Copied חוד to D:\x.", Cells(Of(Text.Copied, MessageArg.Name("דוח"), Path(@"D:\x"))));
        Assert.Equal("לאמש: a.txt ↔ ןימי: חוד", Cells(Of(Text.Sides, MessageArg.Name("a.txt"), MessageArg.Name("דוח"))));
    }

    [Fact]
    public void Hint_item_that_begins_with_a_key_keeps_the_key_at_the_left()
    {
        Assert.Equal("Up/Down העונת   Esc הרזח", Cells(Of(Text.Moves, Key("Up"), Key("Down"), Key("Escape"))));
        // An instruction is a sentence of the language; only its item keeps its place.
        Assert.Equal("Enter זאו ,F2 דלקה  Esc הרזח", Cells(Of(Text.Typed, Key("F2"), Key("Enter"), Key("Escape"))));
        // The last row holds a page's keys. There the keys keep their looks, and the words between them have none.
        var frame = new TerminalFrame(40, 2);
        frame.Put(1, 0, Of(Text.Keys, Key("Enter"), Key("Escape")));
        var composed = frame.Compose(TerminalLook.Build(new LookInputs()));
        string keys = string.Concat(composed.Rows[1].Where(cell => cell.Role == TerminalRole.ChipKey).Select(cell => cell.Text));
        Assert.Equal("EnterEsc", keys);
        Assert.StartsWith("Enter רושיא  Esc לוטיב", composed.RowText(1), StringComparison.Ordinal);
    }

    [Fact]
    public void Item_with_a_written_key_is_laid_out_like_a_key_item()
    {
        Assert.Equal("Arrows העונת  Esc הרזח", Cells(Of(Text.Written, Key("Escape"))));
        // A row of the viewer: its first key is written in the text, the second one is a value of it.
        using var mirrored = Loc.UseForTest(Mirrored, keyNames: KeyNameUse.Terminal);
        string[] items = Cells(SessionMsg.FindAgainForwardKeys()[0]).Split("   ");
        Assert.Equal(2, items.Length);
        Assert.Matches(@"^\W?n ", items[0]);
        Assert.Matches(@"^\W?N ", items[1]);
    }

    /// <summary>What a person types stands behind the label and its mark, at the right of both, as in every language.</summary>
    [Fact]
    public void Prompt_mark_stands_at_the_field()
    {
        const string Mark = " >";
        int prompts = 0;
        foreach (var (scenario, frame) in TerminalScenarioRun.In(Mirrored).Frames)
            foreach (var label in frame.Texts.Where(text => text.IsLocalizedText && text.Cut == TextCut.None && text.Text.TrimEnd().EndsWith(Mark, StringComparison.Ordinal)))
            {
                prompts++;
                string cells = TerminalText.SliceCells(frame.Rows[label.Row], label.Column, TerminalText.Width(label.Text.TrimEnd()));
                Assert.True(cells.EndsWith(Mark, StringComparison.Ordinal), $"{scenario} {frame.Width}x{frame.Height} row {label.Row}: {frame.Rows[label.Row]}");
            }
        Assert.InRange(prompts, 20, int.MaxValue);
    }

    [Fact]
    public void A_long_text_is_cut_at_its_logical_end()
    {
        string whole = Cells(Of(Text.Long)), mark = TerminalText.CutMark;
        Assert.Equal("בוש וקתעוי אל ןכלו תויקיתה יתשב םיאצמנ הלאה םיצבקה", whole);
        for (int cells = 2; cells < whole.Length; cells++) Assert.Equal(mark + whole[^(cells - 1)..], Row(Of(Text.Long), cells));
        // A path is shortened from its beginning, so the mark stands before it: at its right.
        Assert.Equal(@"\a.txt…", ((TerminalLine)LocalizedText.Of(MessageArg.Path(new PathValue(@"C:\Work\a.txt", PathSyntax.Windows)))).ReviewTail(7).Cells);
    }

    /// <summary>The order of the components is the order from the root to the file, whatever they are written in, and each has its own direction.</summary>
    [Fact]
    public void Path_evidence_is_an_atomic_visual_run()
    {
        const string hebrew = @"C:\אב\גד.txt", ordered = @"C:\בא\דג.txt";
        const TerminalText.PathStyle windows = TerminalText.PathStyle.Windows; // on every system the tests run on
        Assert.Equal('"' + ordered + '"', TerminalText.PathEvidence(hebrew, windows));
        // The frame does not order the cells of evidence again, in a sentence of the language and in one that is served in English.
        Assert.Equal('"' + ordered + "\" לא הקתעה", Cells(Of(Text.Copy, MessageArg.Msg(TerminalEvidence.Path(hebrew, windows)))));
        Assert.Equal(ordered + " לא הקתעה", Cells(Of(Text.Copy, Path(hebrew))));
        Assert.Equal("Copied a to \"" + ordered + "\".", Cells(Of(Text.Copied, MessageArg.Name("a"), MessageArg.Msg(TerminalEvidence.Path(hebrew, windows)))));
        // Where a slash parts the components, a backslash belongs to a name.
        Assert.Equal(@"/ב\א/דג לא הקתעה", Cells(Of(Text.Copy, Path(@"/א\ב/גד"))));
        // A path that does not fit is cut like every other text, at its logical end.
        Assert.Equal(@"…C:\בא\ג לא הקתעה", Cells(Of(Text.Copy, Path(hebrew)), 17));
    }

    [Fact]
    public void No_bidirectional_control_reaches_the_frame()
    {
        string name = "a" + (char)0x202e + "דוח" + (char)0x200f + ".txt" + (char)0x2069;
        LocalizedText[] texts =
        [
            Of(Text.Copy, Path(@"C:\" + name)), Of(Text.Delete, MessageArg.Name(name)), Of(Text.Delete, MessageArg.Msg(TerminalEvidence.Name(name))),
            Of(Text.Sides, MessageArg.Name(name), MessageArg.Name(name)), Of(Text.Copied, MessageArg.Name(name), Path(@"D:\" + name)),
            Of(Text.Size, MessageArg.Size(-1)), Of(Text.Keys, Key("Enter"), Key("Escape")),
        ];
        foreach (var text in texts)
            foreach (int cells in new[] { 9, 24, 70 })
                Assert.DoesNotContain(Row(text, cells), TerminalFrame.IsUnsafe);
        Assert.Contains(@"\u{202E}", Row(texts[2], 70), StringComparison.Ordinal);
    }

    [Fact]
    public void Row_width_is_exact()
    {
        LocalizedText[] texts =
        [
            Of(Text.Copy, Path(@"C:\אב\文件夹\גד.txt")), Of(Text.Delete, MessageArg.Name("文件 דוח 12.pdf")), Of(Text.Long), Of(Text.English),
            Of(Text.Moves, Key("Up"), Key("Down"), Key("Escape")), Of(Text.Typed, Key("F2"), Key("Enter"), Key("Escape")),
        ];
        foreach (var text in texts)
            for (int cells = 1; cells <= 70; cells++)
                foreach (int row in new[] { 0, 1 }) // the last row holds a page's keys
                {
                    var frame = new TerminalFrame(cells, 2);
                    frame.Put(row, 0, text);
                    var composed = frame.Compose(TerminalLook.Build(new LookInputs()));
                    Assert.Equal(cells, TerminalText.Width(composed.RowText(row)));
                    Assert.Equal(new string(' ', cells), composed.RowText(1 - row));
                }
    }
}
