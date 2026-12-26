using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Texts that are rendered later (<c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.3).</summary>
public sealed class LocalizedTextTests
{
    private static readonly SampleMessages Sample = new("""
        "Copied": { "text": "Copied “{name}”, {size}", "args": { "name": "name", "size": "size" }, "deferred": true, "role": "status" },
        "Moved": { "text": { "recycleBin": { "one": "Moved {count} item to the Recycle Bin", "other": "Moved {count} items to the Recycle Bin" },
                             "trash": { "one": "Moved {count} item to the Trash", "other": "Moved {count} items to the Trash" } },
                   "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] }, "count": "count" },
                   "select": "bin", "plural": "count", "deferred": true, "role": "status" },
        "Because": { "text": "It stopped: {reason}", "args": { "reason": "msg" }, "deferred": true, "role": "status" },
        "Leave": { "fit": ["{esc} Back to where it was", "{esc} Back"], "args": { "esc": { "type": "key", "chord": "Escape" } }, "deferred": true, "role": "hint" },
        "Plain": { "text": "Nothing to show here", "role": "status" }
        """,
        ("qps-ploc", "Copied", "[{size}: “{name}”]"), ("qps-ploc", "Because", "[{reason}]"), ("qps-ploc", "Leave", "[{esc} Back]"),
        ("qps-ploc", "Moved[trash].one", "[{count} bin]"), ("qps-ploc", "Moved[trash].other", "[{count} bins]"));

    [Fact]
    public void Renders_in_the_UI_language()
    {
        var text = Copied("a.txt", 1536);

        using (In("en")) Assert.Equal("Copied “a.txt”, 1.5 KB", text);
        using (In("qps-ploc")) Assert.Equal($"[{Fmt.Size(1536)}: “a.txt”]", text); // the unit is a text of FileCat.Core in the same language
        using (In("en")) Assert.Equal("Copied “a.txt”, 1.5 KB", text);
    }

    [Fact]
    public void ToEnglish_uses_invariant_formats()
    {
        using var scope = Loc.UseForTest(Sample.Language("qps-ploc"), isolation: true, regional: RegionalFormat.ForTest("de-DE"));
        var moment = new DateTime(2026, 12, 21, 14, 5, 9);

        Assert.Equal("Copied “a.txt”, 1.5 KB", Copied("a.txt", 1536).ToEnglish());
        Assert.Equal("Moved 1,234 items to the Trash", Moved(1, 1234).ToEnglish());
        Assert.Equal("1,234,567 bytes", LocalizedText.Of(MessageArg.Size(1_234_567, SizeStyle.Exact)).ToEnglish());
        Assert.Equal("42 %", LocalizedText.Of(MessageArg.Percent(0.42)).ToEnglish());
        Assert.Equal("Esc", LocalizedText.Of(MessageArg.Key(KeyNames.Chord("Escape"))).ToEnglish());
        Assert.Equal(["2026-12-21 14:05:09", "2026-12-21 14:05", "2026-12-21 14:05:09", "2026-12-21 14:05"],
            new[] { DateStyle.Regional, DateStyle.RegionalMinutes, DateStyle.ColumnSeconds, DateStyle.ColumnMinutes }.Select(s => LocalizedText.Of(MessageArg.DateAndTime(moment, s)).ToEnglish()));
        Assert.Equal(["2026-12-21", "2026-12-21"], new[] { DateStyle.Regional, DateStyle.Column }.Select(s => LocalizedText.Of(MessageArg.Date(moment, s)).ToEnglish()));
        Assert.Equal(["14:05:09", "14:05"], new[] { DateStyle.Regional, DateStyle.RegionalMinutes }.Select(s => LocalizedText.Of(MessageArg.Time(moment, s)).ToEnglish()));
    }

    [Fact]
    public void Implicit_conversion_equals_ToString()
    {
        using var scope = In("qps-ploc");
        var text = Copied("a.txt", 5);
        string converted = text;

        Assert.Equal(text.ToString(), converted);
        Assert.Equal($"[{Fmt.Size(5)}: “a.txt”]", converted);
    }

    [Fact]
    public void Null_converts_to_null()
    {
        LocalizedText? none = null;
        string? converted = none;

        Assert.Null(converted);
    }

    [Fact]
    public void Equal_message_variant_and_arguments_are_equal_with_equal_hashes()
    {
        Equal(Copied("a.txt", 5), Copied("a.txt", 5));
        Equal(Moved(1, 5), Moved(1, 5));
        Equal(Because(Copied("a.txt", 5)), Because(Copied("a.txt", 5)));
        Equal(Because(LocalizedText.Rendered("x")), Because(LocalizedText.Rendered("x")));
        Equal(LocalizedText.Of(MessageArg.Number(2)), LocalizedText.Of(MessageArg.Number(2.0, NumberStyle.Integer)));
        Equal(LocalizedText.Of(MessageArg.Keys(KeyNames.Chord("F8"), KeyNames.Chord("Delete"))), LocalizedText.Of(MessageArg.Keys(KeyNames.Chord("F8"), KeyNames.Chord("Delete"))));
        Equal(Leave(0), Leave(1)); // the width that a text is for does not make it another one

        LocalizedText[] others =
        [
            Copied("a.txt", 5), Copied("A.txt", 5), Copied("a.txt", 6), Moved(0, 5), Moved(1, 5), Moved(1, 6), Because(Copied("a.txt", 5)), Because(Copied("b.txt", 5)), Because(LocalizedText.Rendered("x")), Leave(0),
            LocalizedText.Rendered("a.txt"), LocalizedText.Foreign("a.txt"), LocalizedText.Of(MessageArg.Name("a.txt")), LocalizedText.Of(MessageArg.Name("a.txt", 40)), LocalizedText.Of(MessageArg.Code("a.txt")),
            LocalizedText.Of(MessageArg.Size(5)), LocalizedText.Of(MessageArg.Size(5, SizeStyle.Exact)), LocalizedText.Of(MessageArg.Count(5)), LocalizedText.Of(MessageArg.Key(KeyNames.Chord("F8"))),
            LocalizedText.Of(MessageArg.Path(new PathValue("a.txt", PathSyntax.Slash))), LocalizedText.Of(MessageArg.Path(new PathValue("a.txt", PathSyntax.Windows))),
            LocalizedText.FromStored(null, "a.txt"), LocalizedText.FromStored(null, "b.txt"), LocalizedText.Rendered(""),
        ];
        for (int i = 0; i < others.Length; i++)
            for (int k = 0; k < others.Length; k++)
                Assert.Equal(i == k, others[i] == others[k]);
        Assert.False(others[0].Equals(null));
        Assert.True(others[0] != null!);
        Assert.True((LocalizedText?)null == null);
        Assert.Single(new HashSet<LocalizedText>([Copied("a.txt", 5), Copied("a.txt", 5)]));

        static void Equal(LocalizedText left, LocalizedText right)
        {
            Assert.Equal(left, right);
            Assert.True(left == right);
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
        }
    }

    [Fact]
    public void Foreign_texts_are_equal_by_text()
    {
        Assert.Equal(LocalizedText.Foreign("reply"), LocalizedText.Foreign("reply"));
        Assert.NotEqual(LocalizedText.Foreign("reply"), LocalizedText.Foreign("Reply"));
    }

    private sealed record Issue(string Path, LocalizedText Message, LocalizedText? Detail);

    [Fact]
    public void Records_with_a_LocalizedText_member_compare_by_value()
    {
        Assert.Equal(new Issue("a", Copied("a.txt", 5), null), new Issue("a", Copied("a.txt", 5), null));
        Assert.NotEqual(new Issue("a", Copied("a.txt", 5), null), new Issue("a", Copied("a.txt", 5), LocalizedText.Rendered("x")));
        Assert.NotEqual(new Issue("a", Copied("a.txt", 5), null), new Issue("a", Copied("a.txt", 6), null));
    }

    [Fact]
    public void ToSegments_keeps_key_segments_with_their_chords()
    {
        using var scope = In("en");

        var segments = Leave(0).ToSegments();

        Assert.Equal([("Esc", "key"), (" Back to where it was", null)], segments.Select(s => (s.Text, s.PlaceholderType)));
        Assert.Equal(KeyNames.Chord("Escape"), segments[0].Key);
        Assert.Null(segments[1].Key);

        var command = Assert.Single(LocalizedText.Of(MessageArg.Command("file.copy")).ToSegments());
        Assert.Equal(("F5", "command", KeyNames.Chord("F5")), (command.Text, command.PlaceholderType, command.Key));

        // Keys that do the same are a list, and each is a part of its own.
        var keys = LocalizedText.Of(MessageArg.Keys(KeyNames.Chord("F10"), KeyNames.Chord("Ctrl+Q"))).ToSegments();
        Assert.Equal([("F10", KeyNames.Chord("F10")), (" or ", null), ("Ctrl+Q", (Core.Commands.KeyChord?)KeyNames.Chord("Ctrl+Q"))], keys.Select(s => (s.Text, s.Key)));
    }

    [Fact]
    public void Defer_names_the_width_step()
    {
        using (In("en")) Assert.Equal(["Esc Back to where it was", "Esc Back"], [Leave(0), Leave(1)]);

        // The translation has one text for all widths here, and what stands in the catalog for the second is the English one.
        using (In("qps-ploc")) Assert.Equal("[Esc Back]", Leave(0));
        Assert.Equal("Core.Sample.Leave", Leave(1).MessageId);
    }

    [Fact]
    public void Foreign_text_is_escaped_and_never_translated()
    {
        var text = LocalizedText.Foreign($"Server says:\r\n{(char)0x202E}no");

        using (In("qps-ploc")) Assert.Equal(@"Server says: \u202Eno", text);
        Assert.Equal(@"Server says: \u202Eno", text.ToEnglish());
        Assert.Null(text.MessageId);
    }

    [Fact]
    public void Value_text_renders_like_a_placeholder_of_its_type()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English, regional: RegionalFormat.ForTest("de-DE"));

        Assert.Equal("12,3 KB", LocalizedText.Of(MessageArg.Size(12_595)));
        Assert.Equal("1.234", LocalizedText.Of(1234));
        Assert.Equal("2 min 30 s", LocalizedText.Of(TimeSpan.FromSeconds(150)));
        Assert.Equal("F5", LocalizedText.Of(MessageArg.Command("file.copy")));
        Assert.Equal(new string('a', 19) + "…" + new string('a', 20), LocalizedText.Of(MessageArg.Name(new string('a', 100), 40)));
        Assert.Same(LocalizedText.Of(MessageArg.None), LocalizedText.Of(MessageArg.Enum("trash"))); // no text shows either

        var inner = Copied("a.txt", 5);
        Assert.Same(inner, LocalizedText.Of(inner));
    }

    [Fact]
    public void Rendered_text_is_inserted_as_it_is()
    {
        string shown = $"already shown{(char)0x202E}\nas it was";

        using (In("en")) Assert.Equal("It stopped: " + shown, Because(LocalizedText.Rendered(shown)));
        Assert.Equal(shown, LocalizedText.Rendered(shown).ToEnglish());
    }

    [Fact]
    public void Nested_msg_arguments_render_in_the_same_language()
    {
        var text = Because(Because(Moved(1, 1)));

        using (In("en")) Assert.Equal("It stopped: It stopped: Moved 1 item to the Trash", text);
        using (In("qps-ploc")) Assert.Equal("[[[1 bin]]]", text);
        Assert.Equal("It stopped: It stopped: Moved 1 item to the Trash", text.ToEnglish());
    }

    [Fact]
    public void MessageId_names_the_member_that_chose_the_text()
    {
        Assert.Equal("Core.Sample.Moved[trash]", Moved(1, 5).MessageId);
        Assert.Equal("Core.Sample.Moved[recycleBin]", Moved(0, 1).MessageId);
        Assert.Equal("Core.Sample.Copied", Copied("a", 1).MessageId);
        Assert.Null(Sample.Text("Plain").MessageId); // a message that is not deferred has none
        Assert.Null(LocalizedText.Of(5).MessageId);

        // The language that a list is shown in chooses the text of its last joint, and a record names the English one.
        using var scope = SeedLanguages.Use("he", "he-IL");
        Assert.Equal("Core.Lists.ListAndTwo[other]", Fmt.ListOfNames(["א", "ב"], ListKind.And).MessageId);
    }

    private static IDisposable In(string language) => Loc.UseForTest(language == "en" ? LanguageRegistry.English : Sample.Language(language), regional: RegionalFormat.Invariant);

    private static LocalizedText Copied(string name, long bytes) => Sample.Text("Copied", MessageArg.Name(name), MessageArg.Size(bytes));
    private static LocalizedText Moved(int bin, long count) => Sample.Text("Moved", bin, count, 0, MessageArg.None, MessageArg.Count(count));
    private static LocalizedText Because(LocalizedText reason) => Sample.Text("Because", reason);
    private static LocalizedText Leave(int step) => Sample.Text("Leave", 0, null, step, KeyNames.Chord("Escape"));
}
