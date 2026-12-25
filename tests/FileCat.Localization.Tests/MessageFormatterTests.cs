extern alias tool;

using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;
using CompiledState = tool::FileCat.Core.Localization.SlotState;

namespace FileCat.Localization.Tests;

public sealed class MessageFormatterTests : IDisposable
{
    private readonly FixtureRepository _repository = new();
    private readonly FixtureCatalogs _catalogs;
    private readonly MessageTable _table;

    private const string TypeMessages = """
        "Name": { "text": "<{value}>", "args": { "value": "name" }, "role": "status", "note": "A value." },
        "Path": { "text": "<{value}>", "args": { "value": "path" }, "role": "status", "note": "A value." },
        "QuotedPath": { "text": "<{value}>", "args": { "value": { "type": "path", "style": "quoted" } }, "role": "report", "note": "A value." },
        "Text": { "text": "<{value}>", "args": { "value": "text" }, "role": "status", "note": "A value." },
        "Code": { "text": "<{value}>", "args": { "value": "code" }, "role": "status", "note": "A value." },
        "Msg": { "text": "<{value}>", "args": { "value": "msg" }, "role": "status", "note": "A value." },
        "Count": { "text": "<{value}>", "args": { "value": "count" }, "role": "status", "note": "A value." },
        "Number": { "text": "<{value}>", "args": { "value": { "type": "number", "style": "decimal1" } }, "role": "status", "note": "A value." },
        "Ordinal": { "text": "<{value}>", "args": { "value": "ordinal" }, "role": "status", "note": "A value." },
        "Size": { "text": "<{value}>", "args": { "value": "size" }, "role": "status", "note": "A value." },
        "Rate": { "text": "<{value}>", "args": { "value": "rate" }, "role": "status", "note": "A value." },
        "Percent": { "text": "<{value}>", "args": { "value": "percent" }, "role": "status", "note": "A value." },
        "Duration": { "text": "<{value}>", "args": { "value": "duration" }, "role": "status", "note": "A value." },
        "TimeLeft": { "text": "<{value}>", "args": { "value": "timeLeft" }, "role": "status", "note": "A value." },
        "Date": { "text": "<{value}>", "args": { "value": "date" }, "role": "status", "note": "A value." },
        "Time": { "text": "<{value}>", "args": { "value": "time" }, "role": "status", "note": "A value." },
        "DateTime": { "text": "<{value}>", "args": { "value": { "type": "dateTime", "style": "regionalMinutes" } }, "role": "status", "note": "A value." },
        "Key": { "text": "<{value}>", "args": { "value": { "type": "key", "chord": "Ctrl+C" } }, "role": "status", "note": "A value." },
        "Keys": { "text": "<{value}>", "args": { "value": { "type": "key", "chords": ["F10", "Ctrl+Q"] } }, "role": "status", "note": "A value." },
        "Command": { "text": "<{value}>", "args": { "value": { "type": "command", "id": "file.copy" } }, "role": "status", "note": "A value." },
        "UnboundCommand": { "text": "<{value}>", "args": { "value": { "type": "command", "id": "file.testarchive" } }, "role": "status", "note": "A value." },
        "Repeated": { "text": "{b}, {a} and {b} again", "args": { "a": "name", "b": "name" }, "role": "status" },
        "Braces": { "text": "{{name}} stands for {name}", "args": { "name": "name" }, "role": "status" }
        """;

    private static readonly SampleMessages Types = new(TypeMessages, ("cs", "Repeated", "{a} {a} {b}"));

    public MessageFormatterTests()
    {
        _repository.WriteMessages("""
            "Values": { "text": "“{name}”: {text}, {count}", "args": { "count": "count", "name": "name", "text": "text" }, "role": "status" },
            "Two": { "text": "From “{source}” to “{target}”", "args": { "source": "name", "target": "name" }, "role": "status" },
            "Bin": { "text": { "recycleBin": { "one": "{count} item in the Recycle Bin", "other": "{count} items in the Recycle Bin" },
                               "trash": { "one": "{count} item in the Trash", "other": "{count} items in the Trash" } },
                     "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] }, "count": "count" },
                     "select": "bin", "plural": "count", "role": "status" }
            """);
        _catalogs = new FixtureCatalogs(_repository, translations: _ => Czech);
        _table = _catalogs.Table();
    }

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Substitutes_text_name_count_and_enum()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English, regional: RegionalFormat.Invariant);

        Assert.Equal("“report.txt”: ready, 1,234,567", Loc.Format(_table, _catalogs.Message("Values"), 0, 0, false,
            MessageArg.Count(1_234_567), MessageArg.Name("report.txt"), MessageArg.Text("ready")));

        // The value of a selector, which no text shows, an empty value and one that the caller forgot leave nothing behind.
        Assert.Equal("“”: , ", Loc.Format(_table, _catalogs.Message("Values"), 0, 0, false, MessageArg.None, MessageArg.Name(null), MessageArg.Enum("trash")));
        Assert.Equal("“”: , -5", Loc.Format(_table, _catalogs.Message("Values"), 0, 0, false, MessageArg.Count(-5)));
    }

    [Fact]
    public void Marker_is_the_entrys_position()
    {
        using (Loc.UseForTest(LanguageRegistry.English)) Assert.Equal("From “a” to “b”", Two());
        using (Loc.UseForTest(_catalogs.Language("cs"))) Assert.Equal("Do „b“ z „a“", Two()); // the translation has them in another order

        string Two() => Loc.Format(_table, _catalogs.Message("Two"), 0, 0, false, MessageArg.Name("a"), MessageArg.Name("b"));
    }

    [Fact]
    public void Selector_picks_the_variant()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English);

        Assert.Equal("1 item in the Recycle Bin", Bin(0, 1));
        Assert.Equal("1 item in the Trash", Bin(1, 1));
        Assert.Equal("1 item in the Recycle Bin", Bin(2, 1)); // a member that the message does not have
    }

    [Fact]
    public void Plural_slot_follows_the_count()
    {
        using (Loc.UseForTest(LanguageRegistry.English))
            Assert.Equal(["0 items in the Trash", "1 item in the Trash", "2 items in the Trash", "-1 item in the Trash"], new long[] { 0, 1, 2, -1 }.Select(n => Bin(1, n)));
        using (Loc.UseForTest(_catalogs.Language("cs")))
            Assert.Equal(["V Koši: 1 položka", "V Koši: 2 položky", "V Koši: 5 položek", "V Koši: 21 položek"], new long[] { 1, 2, 5, 21 }.Select(n => Bin(1, n)));
    }

    /// <summary>What a file's name or a server's reply holds cannot reorder or break the text around it.</summary>
    [Fact]
    public void Values_are_escaped()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English);
        string name = $"a{(char)0x202E}b\nc{CompiledText.Placeholder}{CompiledText.FirstPosition}";

        string text = Loc.Format(_table, _catalogs.Message("Two"), 0, 0, false, MessageArg.Name(name), MessageArg.Name("b"));

        Assert.StartsWith("From “a", text, StringComparison.Ordinal);
        Assert.EndsWith("” to “b”", text, StringComparison.Ordinal);
        Assert.DoesNotContain((char)0x202E, text);
        Assert.DoesNotContain('\n', text);
    }

    /// <summary>The types of <c>CATALOG_FORMAT.md</c> §5.2, each in a text of its own.</summary>
    [Theory]
    [InlineData("Name", "<report.pdf>")]
    [InlineData("Path", @"<C:\Work\report.pdf>")]
    [InlineData("QuotedPath", @"<""C:\\Work\\report.pdf"">")]
    [InlineData("Text", "<Backup>")]
    [InlineData("Code", "<0x80070005>")]
    [InlineData("Msg", "<3 files>")]
    [InlineData("Count", "<1,234>")]
    [InlineData("Number", "<2.5>")]
    [InlineData("Ordinal", "<1,234>")]
    [InlineData("Size", "<1.5 KB>")]
    [InlineData("Rate", "<1.5 MB/s>")]
    [InlineData("Percent", "<45%>")]
    [InlineData("Duration", "<2 min 30 s>")]
    [InlineData("TimeLeft", "<2–4 min>")]
    [InlineData("Date", "<14/03/2026>")]
    [InlineData("Time", "<14:05:09>")]
    [InlineData("DateTime", "<14/03/2026 14:05>")]
    [InlineData("Key", "<Ctrl+C>")]
    [InlineData("Keys", "<F10 or Ctrl+Q>")]
    [InlineData("Command", "<F5>")]
    [InlineData("UnboundCommand", "<Test archive integrity>")]
    public void Every_placeholder_type_formats(string message, string expected)
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English, regional: RegionalFormat.ForTest("en-GB"));

        Assert.Equal(expected, Types.Text(message, ValueOf(message)));
    }

    [Fact]
    public void Repeated_and_reordered_placeholders()
    {
        using (Loc.UseForTest(LanguageRegistry.English)) Assert.Equal("b, a and b again", Repeated());
        using (Loc.UseForTest(Types.Language("cs"))) Assert.Equal("a a b", Repeated()); // the translation repeats another one

        static string Repeated() => Types.Text("Repeated", MessageArg.Name("a"), MessageArg.Name("b"));
    }

    [Fact]
    public void Literal_braces()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English);

        Assert.Equal("{name} stands for report.pdf", Types.Text("Braces", MessageArg.Name("report.pdf")));
        Assert.Equal("{} stands for {name}", Types.Text("Braces", MessageArg.Name("{name}")).ToString().Replace("{name} stands", "{} stands", StringComparison.Ordinal));
    }

    [Fact]
    public void Unformattable_value_gives_the_fallback()
    {
        var hebrew = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
        hebrew.DateTimeFormat.Calendar = new HebrewCalendar(); // it begins in 1583
        using var scope = Loc.UseForTest(LanguageRegistry.English, regional: RegionalFormat.Of(hebrew));
        var types = new SampleMessages(TypeMessages); // of its own, because Never_throws uses up the diagnostic lines of the other

        Assert.Equal("<?>", types.Text("Number", MessageArg.Number(double.NaN, NumberStyle.Decimal1)));
        Assert.Equal("<?>", types.Text("Percent", MessageArg.Percent(double.NegativeInfinity)));
        Assert.Equal("<0 bytes/s>", types.Text("Rate", MessageArg.Rate(double.NaN)));
        Assert.Equal("<0001-01-01 00:00>", types.Text("DateTime", MessageArg.DateAndTime(DateTime.MinValue, DateStyle.RegionalMinutes)));
        Assert.Equal("<>", types.Text("Name", MessageArg.Name(null)));
        Assert.Equal("<>", types.Text("Path", MessageArg.Path(new PathValue(null, PathSyntax.Slash))));
        Assert.Equal("<>", types.Text("Text", MessageArg.Text(null)));
        Assert.Equal("<>", types.Text("Code", MessageArg.Code(null)));
        Assert.Equal("<>", types.Text("Msg", MessageArg.Msg(null)));
        Assert.Equal("<>", types.Text("Command", MessageArg.Command("no.such.command")));

        // One line for the first such value of each message, however often it is shown.
        Assert.Equal("<?>", types.Text("Number", MessageArg.Number(double.NaN, NumberStyle.Decimal1)));
        Assert.Equal(4, Loc.PendingDiagnostics.Count);
        Assert.All(Loc.PendingDiagnostics, line => Assert.Matches("^Localization: l10n-fallback Core, message [0-9]+\\z", line));
        Assert.Equal(4, Loc.PendingDiagnostics.Distinct().Count());
    }

    [Fact]
    public void Never_throws()
    {
        var random = new Random(20261222);
        string[] messages = [.. TypeNames, "Repeated", "Braces"];
        foreach (string language in new[] { "en", "he", "zh-Hans", "ru" })
            using (SeedLanguages.Use(language, "de-DE", isolation: true))
                for (int i = 0; i < 5_000; i++)
                {
                    var args = new MessageArg[random.Next(4)];
                    for (int a = 0; a < args.Length; a++) args[a] = AnyValue(random);
                    var text = Types.Text(messages[random.Next(messages.Length)], args);
                    Assert.NotNull(text.ToString());
                    Assert.NotNull(text.ToEnglish());
                    Assert.NotNull(LocalizedText.FromStored(text.ToStored(withRendering: true)).ToString());
                    Assert.Equal(TextDirection.StripIsolates(text), text.ToSegments().ToString());
                }
    }

    /// <summary>
    /// A text block that was damaged behind an intact header: a marker beyond the arguments and one without its number are
    /// written as nothing.
    /// </summary>
    [Fact]
    public void Mutated_templates_never_throw()
    {
        string marker = CompiledText.Placeholder.ToString(), first = CompiledText.FirstPosition.ToString();
        var english = new Rendering(LanguageRegistry.English, RegionalFormat.Invariant, isolates: true, KeyNameUse.Display);
        Assert.Equal("a  b", Format($"a {marker}{(char)(CompiledText.FirstPosition + 5)} b", english));
        Assert.Equal("a b", Format($"a{marker} b", english));
        Assert.Equal("a ", Format($"a {marker}", english));

        var random = new Random(20261222);
        var hebrew = new Rendering(SeedLanguages.Of("he"), RegionalFormat.Invariant, isolates: true, KeyNameUse.Display);
        string[] pieces = ["a", " ", marker, marker + first, marker + (char)(CompiledText.FirstPosition + 1), marker + (char)0xE1FF, CompiledText.LeftToRight.ToString(), CompiledText.RightToLeft.ToString(),
            CompiledText.EndOfIsolate.ToString(), CompiledText.Key.ToString(), CompiledText.EndOfKey.ToString(), ((char)0xD800).ToString(), "字", "ק"];
        for (int i = 0; i < 10_000; i++)
        {
            string text = string.Concat(Enumerable.Range(0, random.Next(12)).Select(_ => pieces[random.Next(pieces.Length)]));
            foreach (var rendering in new[] { english, hebrew })
                Assert.DoesNotContain(CompiledText.Placeholder, Format(text, rendering));
        }

        static string Format(string compiled, Rendering rendering) =>
            MessageFormatter.Format(rendering, new MessageTemplate(compiled), [MessageArg.Name("n"), MessageArg.Count(2)], out _);
    }

    private static string[] TypeNames =>
        ["Name", "Path", "QuotedPath", "Text", "Code", "Msg", "Count", "Number", "Ordinal", "Size", "Rate", "Percent", "Duration", "TimeLeft", "Date", "Time", "DateTime", "Key", "Keys", "Command", "UnboundCommand"];

    private static MessageArg ValueOf(string message) => message switch
    {
        "Name" => MessageArg.Name("report.pdf"),
        "Path" => MessageArg.Path(new PathValue(@"C:\Work\report.pdf", PathSyntax.Windows)),
        "QuotedPath" => MessageArg.Path(new PathValue(@"C:\Work\report.pdf", PathSyntax.Windows), quoted: true),
        "Text" => MessageArg.Text("Backup"),
        "Code" => MessageArg.Code("0x80070005"),
        "Msg" => MessageArg.Msg(LocalizedText.Rendered("3 files")),
        "Count" => MessageArg.Count(1234),
        "Number" => MessageArg.Number(2.5, NumberStyle.Decimal1),
        "Ordinal" => MessageArg.Ordinal(1234),
        "Size" => MessageArg.Size(1536),
        "Rate" => MessageArg.Rate(1_572_864),
        "Percent" => MessageArg.Percent(0.45),
        "Duration" => MessageArg.Duration(TimeSpan.FromSeconds(150)),
        "TimeLeft" => MessageArg.TimeLeft(new TimeEstimate(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(4))),
        "Date" => MessageArg.Date(new DateTime(2026, 3, 14, 14, 5, 9)),
        "Time" => MessageArg.Time(new DateTime(2026, 3, 14, 14, 5, 9)),
        "DateTime" => MessageArg.DateAndTime(new DateTime(2026, 3, 14, 14, 5, 9), DateStyle.RegionalMinutes),
        "Key" => MessageArg.Key(KeyNames.Chord("Ctrl+C")),
        "Keys" => MessageArg.Keys(KeyNames.Chord("F10"), KeyNames.Chord("Ctrl+Q")),
        "Command" => MessageArg.Command("file.copy"),
        _ => MessageArg.Command("file.testarchive"),
    };

    private static MessageArg AnyValue(Random random)
    {
        long number = random.Next(4) switch { 0 => 0, 1 => long.MinValue, 2 => long.MaxValue, _ => random.NextInt64(long.MinValue, long.MaxValue) };
        double fraction = random.Next(5) switch { 0 => double.NaN, 1 => double.PositiveInfinity, 2 => double.MinValue, 3 => double.Epsilon, _ => (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(40)) };
        var moment = new DateTime(random.NextInt64(DateTime.MaxValue.Ticks), random.Next(2) == 0 ? DateTimeKind.Utc : DateTimeKind.Local);
        string text = string.Concat(Enumerable.Range(0, random.Next(random.Next(5) == 0 ? 400 : 12)).Select(_ => (char)(random.Next(4) == 0 ? random.Next(char.MaxValue + 1) : random.Next(' ', 0x600))));
        return random.Next(18) switch
        {
            0 => MessageArg.Name(text, random.Next(1, 100)),
            1 => MessageArg.Path(new PathValue(text.Replace('a', '\\').Replace('b', '/'), (PathSyntax)random.Next(2)), random.Next(1, 200), random.Next(4) == 0),
            2 => MessageArg.Text(text, random.Next(1, 300)),
            3 => MessageArg.Code(text),
            4 => MessageArg.Msg(random.Next(3) switch { 0 => null, 1 => LocalizedText.Rendered(text), _ => LocalizedText.Of(MessageArg.Name(text)) }),
            5 => MessageArg.Count(number, random.Next(2) == 0),
            6 => MessageArg.Number(number, (NumberStyle)random.Next(9)),
            7 => MessageArg.Number(fraction, (NumberStyle)random.Next(9)),
            8 => MessageArg.Ordinal(number),
            9 => MessageArg.Size(number, (SizeStyle)random.Next(5)),
            10 => MessageArg.Rate(fraction, random.Next(2) == 0),
            11 => MessageArg.Percent(fraction, random.Next(2) == 0),
            12 => MessageArg.Duration(new TimeSpan(number), (DurationStyle)random.Next(3)),
            13 => MessageArg.TimeLeft(new TimeEstimate(new TimeSpan(number), new TimeSpan(random.NextInt64()))),
            14 => MessageArg.DateAndTime(moment, (DateStyle)random.Next(5)),
            15 => MessageArg.Keys([.. Enumerable.Range(0, random.Next(4)).Select(_ => new KeyChord(text, (KeyMods)random.Next(16)))]),
            16 => MessageArg.Command(text),
            _ => MessageArg.None,
        };
    }

    private string Bin(int variant, long count) => Loc.Format(_table, _catalogs.Message("Bin"), variant, count, true, MessageArg.None, MessageArg.Count(count));

    private static (MessageText, CompiledState)? Czech(SourceMessage message, string? member, string? category, int? step) => (message.Name, category) switch
    {
        ("Two", _) => (MessageText.Parse("Do „{target}“ z „{source}“"), CompiledState.Reviewed),
        ("Bin", "one") => (MessageText.Parse("V Koši: {count} položka"), CompiledState.Reviewed),
        ("Bin", "few") => (MessageText.Parse("V Koši: {count} položky"), CompiledState.Reviewed),
        ("Bin", _) => (MessageText.Parse("V Koši: {count} položek"), CompiledState.Reviewed),
        _ => null,
    };
}
