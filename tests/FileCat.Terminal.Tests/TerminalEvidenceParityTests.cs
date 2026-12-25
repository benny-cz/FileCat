using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A value from outside FileCat inside one of its sentences shows exactly the characters that the helper of
/// <see cref="TerminalText"/> writes: escaped once, in the order of their cells, and in no place a second time.
/// </summary>
public sealed class TerminalEvidenceParityTests
{
    /// <summary>A name that looks like another one, a space at the end, an ellipsis that is part of the name, a backslash, a control character and Hebrew letters.</summary>
    public static TheoryData<string> Values =>
    [
        "re" + (char)0x0301 + "sume" + (char)0x0301 + ".txt", "report.txt ", "re" + (char)0x2026 + "port.txt", "re...port.txt", @"back\slash.txt",
        "line" + (char)0x000A + "two.txt", "" + (char)0x05D0 + (char)0x05D1 + (char)0x05D2 + ".txt",
    ];

    [Theory]
    [MemberData(nameof(Values))]
    public void A_sentence_holds_what_the_helpers_write(string value)
    {
        string path = Path.Join(Path.GetTempPath(), value), member = "folder/" + value;
        foreach (var (evidence, text) in new[]
        {
            (TerminalText.NameEvidence(value), TerminalEvidence.Name(value)), (TerminalText.NameEvidence(value, twin: true), TerminalEvidence.Name(value, twin: true)),
            (TerminalText.PathEvidence(path), TerminalEvidence.Path(path)), (TerminalText.PathEvidence("/srv/data", '/', value), TerminalEvidence.Path("/srv/data", '/', value)),
            (TerminalText.MemberPathEvidence(member, '/'), TerminalEvidence.MemberPath(member, '/')), (TerminalText.Evidence(value), TerminalEvidence.OutsideText(value)),
        })
        {
            Assert.Equal(evidence, text.ToString());
            var sentence = DisplayMsg.NoteDShowsAllText(text);
            Assert.Equal(evidence + " (D shows all)", sentence.ToString());
            // The status row and the lists escape what a page did not; a text that holds evidence is left as it is.
            Assert.Equal(sentence.ToString(), TerminalText.Evidence(sentence).ToString());
            Assert.Equal(evidence, Assert.Single(sentence.ToSegments(), part => part.Kind == SegmentKind.OrderedTerminalEvidence).Text);
        }
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void A_frame_shows_the_same_cells_for_both(string value)
    {
        var frame = new TerminalFrame(120, 6);
        frame.Put(1, 0, TerminalText.NameEvidence(value) + " (D shows all)", limit: 119);
        frame.Put(2, 0, DisplayMsg.NoteDShowsAllText(TerminalEvidence.Name(value)), limit: 119);
        frame.Put(3, 0, Assert.Single(TerminalText.WordWrap(DisplayMsg.NoteDShowsAllText(TerminalEvidence.Name(value)), 118)), limit: 119);
        string[] rows = frame.AsMonospaceText().Split('\n');
        Assert.Contains("(D shows all)", rows[1], StringComparison.Ordinal);
        Assert.Equal(rows[1], rows[2]);
        Assert.Equal(rows[1], rows[3]);
    }
}
