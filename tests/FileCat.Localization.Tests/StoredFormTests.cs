using System.Globalization;
using System.Text;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>The form in which a record keeps a text (<c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.12.1).</summary>
public sealed class StoredFormTests
{
    private const int MostBytes = 16 << 10;

    private static readonly SampleMessages Sample = new("""
        "Copied": { "text": "Copied “{name}”, {size}", "args": { "name": "name", "size": "size" }, "deferred": true, "role": "status" },
        "Texts": { "text": "{name} {path} {text} {code} {msg} {chosen} {fixed} {command}",
                   "args": { "name": { "type": "name", "max": 40 }, "path": "path", "text": "text", "code": "code", "msg": "msg", "chosen": { "type": "key", "example": "Ctrl+C" },
                             "fixed": { "type": "key", "chords": ["F10", "Ctrl+Q"] }, "command": { "type": "command", "id": "file.copy" } },
                   "deferred": true, "role": "status", "note": "Values." },
        "Numbers": { "text": "{count} {decimal} {number} {ordinal} {size} {rate} {percent} {duration} {left} {date} {time} {moment}",
                     "args": { "count": "count", "decimal": { "type": "number", "style": "decimal1" }, "number": "number", "ordinal": "ordinal", "size": { "type": "size", "style": "exact" },
                               "rate": "rate", "percent": { "type": "percent", "style": "decimal1" }, "duration": { "type": "duration", "style": "padded" }, "left": "timeLeft", "date": "date", "time": "time",
                               "moment": { "type": "dateTime", "style": "regionalMinutes" } },
                     "deferred": true, "role": "status", "note": "Values." },
        "Moved": { "text": { "recycleBin": { "one": "Moved {count} item to the Recycle Bin", "other": "Moved {count} items to the Recycle Bin" },
                             "trash": { "one": "Moved {count} item to the Trash", "other": "Moved {count} items to the Trash" } },
                   "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] }, "count": "count" },
                   "select": "bin", "plural": "count", "deferred": true, "role": "status" },
        "Because": { "text": "It stopped: {reason}", "args": { "reason": "msg" }, "deferred": true, "role": "status" },
        "Leave": { "text": "{esc} Back to where it was", "args": { "esc": { "type": "key", "chord": "Escape" } }, "deferred": true, "role": "hint" },
        "Route": { "text": "From “{source}” to “{target}”", "args": { "source": "name", "target": "name" }, "deferred": true, "role": "status" },
        "Free": { "text": "{amount} of the disk is free", "args": { "amount": "size" }, "deferred": true, "role": "status" },
        "Gone": { "text": { "recycleBin": "Gone to the Recycle Bin now", "trash": "Gone to the Trash now" },
                  "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] } }, "select": "bin", "deferred": true, "role": "status" }
        """,
        ("cs", "Copied", "Zkopírováno „{name}“, {size}"), ("cs", "Moved[trash].one", "Přesunuta {count} položka do Koše"), ("cs", "Moved[trash].few", "Přesunuty {count} položky do Koše"),
        ("cs", "Moved[trash].other", "Přesunuto {count} položek do Koše"), ("cs", "Because", "Skončilo to: {reason}"), ("cs", "Leave", "{esc} Zpět"));

    /// <summary>The same messages as an older FileCat had them, with other values.</summary>
    private static readonly SampleMessages Older = new("""
        "Route": { "text": "To “{target}” from “{source}”", "args": { "target": "name", "source": "name" }, "deferred": true, "role": "status" },
        "Free": { "text": "{amount} files of the disk are free", "args": { "amount": "count" }, "deferred": true, "role": "status" },
        "Gone": { "text": { "trash": "Gone to the bin now", "recycleBin": "Gone to the recycler now" },
                  "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["trash", "recycleBin"] } }, "select": "bin", "deferred": true, "role": "status" },
        "Dropped": { "text": "A message that is gone: {name}", "args": { "name": "name" }, "deferred": true, "role": "status" }
        """);

    static StoredFormTests() => Loc.AddCatalogsForTest(Sample.Table, MessageIndex.Table);

    [Fact]
    public void Round_trip_of_every_argument_kind()
    {
        var moment = new DateTime(2026, 7, 21, 14, 5, 9, DateTimeKind.Local);
        string utc = moment.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        var texts = Sample.Text("Texts", MessageArg.Name("a.txt", 40), MessageArg.Path(new PathValue(@"C:\Work", PathSyntax.Windows)), MessageArg.Text("reply"), MessageArg.Code("0x1F"),
            Copied("b", 5), KeyNames.Chord("Ctrl+Shift+PageUp"), MessageArg.Keys(KeyNames.Chord("F10"), KeyNames.Chord("Ctrl+Q")), MessageArg.Command("file.copy"));
        var numbers = Sample.Text("Numbers", 1234, MessageArg.Number(2.5, NumberStyle.Decimal1), MessageArg.Number(7), MessageArg.Ordinal(3), MessageArg.Size(long.MaxValue, SizeStyle.Exact), MessageArg.Rate(1536.25),
            MessageArg.Percent(0.425, decimal1: true), MessageArg.Duration(TimeSpan.FromSeconds(150.5), DurationStyle.Padded), MessageArg.TimeLeft(new TimeEstimate(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(2))),
            MessageArg.Date(moment), MessageArg.Time(moment), MessageArg.DateAndTime(moment, DateStyle.RegionalMinutes));

        Assert.Equal(["a.txt", """{"text":"C:\\Work","syntax":"windows"}""", "reply", "0x1F", Copied("b", 5).ToStored(), "Ctrl+Shift+PageUp"], Arguments(texts)); // what the catalog fixes is not there
        Assert.Equal(["1234", "2.5", "7", "3", "9223372036854775807", "1536.25", "0.425", "1505000000", "[10000000,1200000000]", utc, utc, utc], Arguments(numbers));

        foreach (var text in new[] { texts, numbers, Moved(1, 5), Moved(0, 1), Because(Copied("a.txt", 5)), Because(LocalizedText.Of(MessageArg.Size(5))), Sample.Text("Leave", KeyNames.Chord("Escape")), Fmt.ListOfNames(["a", "b", "c"], ListKind.And) })
        {
            var read = LocalizedText.FromStored(text.ToStored());
            Assert.Equal(text, read);
            Assert.Equal(text.MessageId, read.MessageId);
            Assert.Equal(text.ToStored(), read.ToStored());
            foreach (string language in new[] { "en", "cs" })
                using (In(language)) Assert.Equal(text.ToString(), read);
        }

        static IEnumerable<string> Arguments(LocalizedText text)
        {
            using var json = JsonDocument.Parse(text.ToStored());
            return [.. json.RootElement.GetProperty("a").EnumerateArray().Select(a => a.ToString())];
        }
    }

    [Fact]
    public void Stored_form_is_compact_JSON_with_the_English_and_the_reference()
    {
        using var scope = In("cs");
        string signature = Sample.Table.Describe("Core.Sample.Moved")!.Signature;

        Assert.Equal($$"""{"en":"Moved 5 items to the Trash","m":"Core.Sample.Moved[trash]","sig":"{{signature}}","a":["trash",5]}""", Moved(1, 5).ToStored());
        Assert.Matches("^[0-9a-f]{64}\\z", signature);
        Assert.Equal($$"""{"en":"Esc Back to where it was","m":"Core.Sample.Leave","sig":"{{Sample.Table.Describe("Core.Sample.Leave")!.Signature}}"}""", Sample.Text("Leave", KeyNames.Chord("Escape")).ToStored());
        Assert.Equal("""{"en":"shown before"}""", LocalizedText.Rendered("shown before").ToStored());
        Assert.EndsWith(""","lang":"cs","ui":"Přesunuto 5 položek do Koše"}""", Moved(1, 5).ToStored(withRendering: true), StringComparison.Ordinal);
    }

    [Fact]
    public void Value_text_round_trip()
    {
        (MessageArg Value, string Stored)[] values =
        [
            (MessageArg.Name("a.txt"), """{"en":"a.txt","v":{"t":"name","a":"a.txt"}}"""),
            (MessageArg.Name("a.txt", 40), """{"en":"a.txt","v":{"t":"name","a":"a.txt","x":40}}"""),
            (MessageArg.Path(new PathValue("/a", PathSyntax.Slash), quoted: true), """{"en":"\"/a\"","v":{"t":"path","a":{"text":"/a","syntax":"slash"},"s":"quoted"}}"""),
            (MessageArg.Size(1536), """{"en":"1.5 KB","v":{"t":"size","a":1536}}"""),
            (MessageArg.Size(1536, SizeStyle.Exact), """{"en":"1,536 bytes","v":{"t":"size","a":1536,"s":"exact"}}"""),
            (MessageArg.Percent(0.5), """{"en":"50 %","v":{"t":"percent","a":0.5}}"""),
            (MessageArg.Keys(KeyNames.Chord("F8"), KeyNames.Chord("Delete")), """{"en":"F8 or Del","v":{"t":"key","a":["F8","Delete"]}}"""),
            (MessageArg.Key(KeyNames.Chord("F8")), """{"en":"F8","v":{"t":"key","a":"F8"}}"""),
            (MessageArg.Command("file.copy"), """{"en":"F5","v":{"t":"command","a":"file.copy"}}"""),
            (MessageArg.Name(null), """{"en":"","v":{"t":"name","a":null}}"""),
            (MessageArg.Number(double.NaN, NumberStyle.Decimal1), """{"en":"?"}"""), // JSON has no such number
        ];
        foreach (var (value, stored) in values)
        {
            var text = LocalizedText.Of(value);
            Assert.Equal(stored, text.ToStored());
            var read = LocalizedText.FromStored(stored);
            if (stored.Contains("\"v\"", StringComparison.Ordinal)) Assert.Equal(text, read);
            Assert.Equal(text.ToString(), read);
            Assert.Equal(stored, read.ToStored());
        }
    }

    [Fact]
    public void Nested_forms()
    {
        var text = Because(Because(Moved(1, 2)));
        var read = LocalizedText.FromStored(text.ToStored());

        Assert.Equal(text, read);
        using (In("cs")) Assert.Equal("Skončilo to: Skončilo to: Přesunuty 2 položky do Koše", read);
        Assert.Equal("It stopped: It stopped: Moved 2 items to the Trash", read.ToEnglish());

        // Each text inside follows the same rules: one whose message is gone does not take the outer one with it.
        var mixed = LocalizedText.FromStored(Because(Older.Text("Dropped", MessageArg.Name("x"))).ToStored());
        using (In("cs")) Assert.Equal("Skončilo to: A message that is gone: x", mixed);
    }

    [Fact]
    public void Resolution_1_is_the_message()
    {
        string stored = Copied("a.txt", 1536).ToStored(withRendering: true).Replace("\"en\":\"Copied", "\"en\":\"Once: Copied", StringComparison.Ordinal);
        var read = LocalizedText.FromStored(stored, "argument");

        using (In("cs")) Assert.Equal("Zkopírováno „a.txt“, 1.5{00A0}KB", TestRows.Cell(read));
        using (In("en")) Assert.Equal("Copied “a.txt”, 1.5 KB", read);
        Assert.Equal("Once: Copied “a.txt”, 1.5 KB", read.ToEnglish()); // a record keeps the English that it had
    }

    [Fact]
    public void Resolution_2_is_the_value()
    {
        var read = LocalizedText.FromStored("""{"en":"old","m":"Core.Sample.NoSuch","sig":"00","v":{"t":"size","a":1536},"lang":"cs","ui":"starý"}""", "argument");

        using (In("cs")) Assert.Equal("1.5{00A0}KB", TestRows.Cell(read));
        Assert.Equal("old", read.ToEnglish());

        // A value that its type does not have is none.
        foreach (string value in new[] { """{"t":"size","a":"1536"}""", """{"t":"size","a":1.5}""", """{"t":"size","a":1,"s":"wide"}""", """{"t":"size","a":1,"x":5}""", """{"t":"name","a":"n","x":0}""", """{"t":"name","a":"n","x":70000}""",
            """{"t":"sizes","a":1}""", """{"t":"msg","a":{"en":"x"}}""", """{"t":"enum","a":"trash"}""", """{"t":"key","a":"Ctrl+PgUp"}""", """{"t":"key","a":[1]}""", """{"t":"path","a":"/a"}""", """{"t":"path","a":{"text":"/a","syntax":"url"}}""",
            """{"t":"timeLeft","a":[1]}""", """{"t":"date","a":"2026-12-21"}""", """{"t":"command"}""", "5", "null" })
            using (In("cs")) Assert.Equal("starý", LocalizedText.FromStored($$"""{"en":"old","v":{{value}},"lang":"cs","ui":"starý"}"""));
    }

    [Fact]
    public void Resolution_3_is_the_rendering_in_the_same_language()
    {
        string stored = """{"en":"old","m":"Core.Sample.NoSuch","sig":"00","a":[],"lang":"cs","ui":"starý"}""";

        using (In("cs")) Assert.Equal("starý", LocalizedText.FromStored(stored));
        using (In("de")) Assert.Equal("old", LocalizedText.FromStored(stored));
        Assert.Equal("old", LocalizedText.FromStored(stored).ToEnglish());
        Assert.Equal(stored, LocalizedText.FromStored(stored).ToStored()); // another version of FileCat may know the message
    }

    [Fact]
    public void Resolution_4_is_the_English()
    {
        using var scope = In("cs");

        Assert.Equal("old", LocalizedText.FromStored("""{"en":"old"}""", "argument"));
        Assert.Equal("", LocalizedText.FromStored("""{"en":""}""", "argument"));
        Assert.Equal("old", LocalizedText.FromStored("""{"en":"old","later":{"a":1}}""", "argument"));
    }

    [Fact]
    public void Resolution_5_is_the_argument()
    {
        foreach (string? stored in new[] { null, "", " ", "text", "5", "[]", "{}", """{"en":5}""", """{"m":"Core.Sample.Leave"}""", """{"en":"a"} x""", """{"en":"a",}""", "{\"en\":\"\\uD800\"}" })
        {
            Assert.Equal("argument", LocalizedText.FromStored(stored, "argument"));
            Assert.Equal("argument", LocalizedText.FromStored(stored, "argument").ToEnglish());
            Assert.Equal("", LocalizedText.FromStored(stored));
        }
        Assert.Equal("""{"en":"argument"}""", LocalizedText.FromStored(null, "argument").ToStored());
        Assert.Equal(LocalizedText.FromStored(null, "argument"), LocalizedText.FromStored("text", "argument"));
    }

    /// <summary>
    /// JSON alone does not tell that two names have changed their places, or that a number counts bytes now. The signature
    /// does.
    /// </summary>
    [Fact]
    public void Same_JSON_kind_with_incompatible_signature_uses_saved_fallback()
    {
        using var scope = In("en");

        Assert.Equal("To “b” from “a”", LocalizedText.FromStored(Older.Text("Route", MessageArg.Name("b"), MessageArg.Name("a")).ToStored()));
        Assert.Equal("5 files of the disk are free", LocalizedText.FromStored(Older.Text("Free", 5).ToStored()));
        Assert.Equal("Gone to the bin now", LocalizedText.FromStored(Older.Text("Gone", MessageArg.None).ToStored(withRendering: true)));

        string stored = Copied("a", 5).ToStored(), signature = Sample.Table.Describe("Core.Sample.Copied")!.Signature;
        foreach (string changed in new[] { stored.Replace($",\"sig\":\"{signature}\"", "", StringComparison.Ordinal), stored.Replace(signature, signature[1..], StringComparison.Ordinal), stored.Replace($"\"{signature}\"", "null", StringComparison.Ordinal) })
        {
            Assert.NotEqual(stored, changed);
            var read = LocalizedText.FromStored(changed);
            Assert.Null(read.MessageId);
            Assert.Equal("Copied “a”, 5 bytes", read);
        }
    }

    [Theory]
    [InlineData("Core.Sample.Copied", """["a.txt"]""")]
    [InlineData("Core.Sample.Copied", """["a.txt",5,5]""")]
    [InlineData("Core.Sample.Copied", """["a.txt","5"]""")]
    [InlineData("Core.Sample.Copied", """["a.txt",1e400]""")]
    [InlineData("Core.Sample.Copied", """[5,5]""")]
    [InlineData("Core.Sample.Copied", """{"name":"a.txt"}""")]
    [InlineData("Core.Sample.Copied[trash]", """["a.txt",5]""")]
    [InlineData("Core.Sample.Moved", """["trash",5]""")]
    [InlineData("Core.Sample.Moved[trash]", """["recycleBin",5]""")]
    [InlineData("Core.Sample.Moved[bin]", """["bin",5]""")]
    [InlineData("Core.Sample.Moved[trash", """["trash",5]""")]
    [InlineData("Core.Sample.Moved[]", """["",5]""")]
    public void Arguments_that_do_not_fit_the_message_use_the_saved_English(string message, string arguments)
    {
        string signature = Sample.Table.Describe(message.Split('[')[0])!.Signature;

        var read = LocalizedText.FromStored($$"""{"en":"old","m":"{{message}}","sig":"{{signature}}","a":{{arguments}}}""");

        Assert.Equal("old", read);
        Assert.Null(read.MessageId);
    }

    [Fact]
    public void Unknown_message_falls_back()
    {
        var text = Older.Text("Dropped", MessageArg.Name("a.txt"));

        Assert.Equal("Core.Sample.Dropped", text.MessageId);
        var read = LocalizedText.FromStored(text.ToStored());
        Assert.Null(read.MessageId);
        Assert.Equal("A message that is gone: a.txt", read);

        // A message that is not deferred is stored in English alone, and one that came with wrong values too.
        Assert.Equal("""{"en":"Copied “”, 5 bytes"}""", Sample.Text("Copied", MessageArg.None, MessageArg.Size(5)).ToStored());
        Assert.Equal("""{"en":"Copied “a”, 5"}""", Sample.Text("Copied", MessageArg.Name("a"), MessageArg.Count(5)).ToStored());
    }

    [Fact]
    public void Encoded_envelope_stays_within_16_KiB()
    {
        foreach (string piece in new[] { "a", "\"", "\\", "\n", "é", "字", "😀", ((char)0x202E).ToString(), "a😀" })
        {
            string text = string.Concat(Enumerable.Repeat(piece, 20_000));
            string stored = LocalizedText.Rendered(text).ToStored();

            int bytes = Encoding.UTF8.GetByteCount(stored);
            Assert.InRange(bytes, MostBytes - 12, MostBytes);
            string kept = LocalizedText.FromStored(stored);
            Assert.StartsWith(kept, text, StringComparison.Ordinal);
            Assert.False(char.IsHighSurrogate(kept[^1]));
            Assert.DoesNotContain("\"m\"", stored, StringComparison.Ordinal);
        }

        // A message whose values are too long loses them, not its end alone.
        string[] names = [.. Enumerable.Range(1, 2_000).Select(n => $"{n}.txt")];
        string list = Fmt.ListOfNames(names, ListKind.And).ToStored();
        Assert.True(Encoding.UTF8.GetByteCount(list) <= MostBytes);
        Assert.StartsWith("""{"en":"1.txt, 2.txt, """, list, StringComparison.Ordinal);

        // What is longer than any that FileCat writes is not read.
        Assert.Equal("argument", LocalizedText.FromStored("{\"en\":\"" + new string('a', MostBytes) + "\"}", "argument"));
    }

    [Fact]
    public void Fourth_level_with_a_child_is_written_as_English_alone()
    {
        var three = Because(Because(Copied("a", 5)));

        Assert.Equal(4, Levels(Because(three).ToStored()));
        string stored = Because(Because(three)).ToStored();
        Assert.Equal(4, Levels(stored));
        Assert.Contains("""[{"en":"It stopped: Copied “a”, 5 bytes"}]""", stored, StringComparison.Ordinal);
        using (In("cs")) Assert.Equal("Skončilo to: Skončilo to: Skončilo to: It stopped: Copied “a”, 5 bytes", LocalizedText.FromStored(stored));

        static int Levels(string stored) => stored.Split("\"en\"").Length - 1;
    }

    [Fact]
    public void Deeper_form_read_back_gives_the_english_argument()
    {
        string signature = Sample.Table.Describe("Core.Sample.Because")!.Signature, form = """{"en":"end"}""";
        for (int level = 2; level <= 4; level++) form = $$"""{"en":"level","m":"Core.Sample.Because","sig":"{{signature}}","a":[{{form}}]}""";
        Assert.Equal("It stopped: It stopped: It stopped: end", LocalizedText.FromStored(form, "argument"));

        string deeper = $$"""{"en":"level","m":"Core.Sample.Because","sig":"{{signature}}","a":[{{form}}]}""";
        Assert.Equal("argument", LocalizedText.FromStored(deeper, "argument"));
        for (int level = 6; level <= 200; level++) deeper = $$"""{"en":"level","a":[{{deeper}}]}""";
        Assert.Equal("argument", LocalizedText.FromStored(deeper, "argument"));
    }

    [Fact]
    public void Malformed_JSON_never_throws()
    {
        var random = new Random(20261222);
        string[] forms = [Copied("a.txt", 5).ToStored(withRendering: true), Because(Moved(1, 5)).ToStored(), LocalizedText.Of(MessageArg.TimeLeft(new TimeEstimate(default, TimeSpan.MaxValue))).ToStored(),
            LocalizedText.Of(MessageArg.DateAndTime(DateTime.Now)).ToStored(), LocalizedText.Of(MessageArg.Keys(KeyNames.Chord("F8"), KeyNames.Chord("Delete"))).ToStored()];
        string[] pieces = ["{", "}", "[", "]", ",", ":", "\"", "\\", "null", "true", "-1", "1e999", "9223372036854775808", "\\uD800", "\"en\"", "\"a\"", "\"v\"", ((char)0xD800).ToString(), ((char)0).ToString()];
        for (int i = 0; i < 20_000; i++)
        {
            string form = forms[random.Next(forms.Length)];
            for (int changes = random.Next(1, 4); changes > 0; changes--)
            {
                int at = random.Next(form.Length), length = random.Next(Math.Min(12, form.Length - at));
                form = string.Concat(form.AsSpan(0, at), pieces[random.Next(pieces.Length)], form.AsSpan(at + length));
            }
            var read = LocalizedText.FromStored(form, "argument");
            Assert.NotNull(read.ToString());
            Assert.NotNull(read.ToEnglish());
            Assert.NotNull(LocalizedText.FromStored(read.ToStored(withRendering: true)).ToString());
        }
    }

    /// <summary>Another program can have changed a record, or a server have named a file so.</summary>
    [Fact]
    public void Untrusted_arguments_are_escaped_when_rendered()
    {
        string hostile = $"a{(char)0x202E}b{(char)0x2069}c\nd";
        var read = LocalizedText.FromStored(Copied(hostile, 5).ToStored());

        using (In("en")) Assert.Equal(@"Copied “a\u202Eb\u2069c\u000Ad”, 5 bytes", read);
        Assert.Equal(Copied(hostile, 5), read);
        Assert.DoesNotContain((char)0x202E, read.ToEnglish());
    }

    /// <summary>A name on Windows can hold half of a surrogate pair, which JSON cannot.</summary>
    [Fact]
    public void Half_a_surrogate_pair_is_kept_as_its_escape()
    {
        string half = ((char)0xD83D).ToString();

        foreach (var text in new[] { Copied($"a{half}b", 5), LocalizedText.Of(MessageArg.Path(new PathValue($"/a{half}/b", PathSyntax.Slash))), LocalizedText.Foreign(half) })
        {
            var read = LocalizedText.FromStored(text.ToStored());
            Assert.Equal(text.ToString(), read);
            Assert.Contains(@"\uD83D", read, StringComparison.Ordinal);
        }
        Assert.NotNull(LocalizedText.Rendered($"a{half}b").ToStored());
        Assert.StartsWith("a", LocalizedText.FromStored(LocalizedText.Rendered($"a{half}b").ToStored()), StringComparison.Ordinal);
    }

    private static IDisposable In(string language) => Loc.UseForTest(language == "en" ? LanguageRegistry.English : Sample.Language(language), regional: RegionalFormat.Invariant);

    private static LocalizedText Copied(string name, long bytes) => Sample.Text("Copied", MessageArg.Name(name), MessageArg.Size(bytes));
    private static LocalizedText Moved(int bin, long count) => Sample.Text("Moved", bin, count, 0, MessageArg.None, MessageArg.Count(count));
    private static LocalizedText Because(LocalizedText reason) => Sample.Text("Because", reason);
}
