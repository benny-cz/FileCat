extern alias tool;

using System.Text;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>The verb <c>generate</c> and the accessor files it writes (<c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.2).</summary>
public sealed class GeneratorTests : IDisposable
{
    private const string Accessors = "src/FileCat.Core/Messages/Sample.g.cs";
    private readonly FixtureRepository _repository = new();

    public void Dispose() => _repository.Dispose();

    /// <summary>The catalog of the plan's example gives the file that the plan shows.</summary>
    [Fact]
    public void Message_of_each_kind_gives_the_file_of_the_plan()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        _repository.Write("src/FileCat.Core/Messages/Jobs.messages.json", File.ReadAllText(Path.Combine(fixtures, "Jobs.messages.json")));

        Assert.Equal(0, Generate().ExitCode);

        Assert.Equal(File.ReadAllText(Path.Combine(fixtures, "Jobs.g.cs.txt")).ReplaceLineEndings("\n"), File.ReadAllText(_repository.Full("src/FileCat.Core/Messages/Jobs.g.cs")));
    }

    [Fact]
    public void Property_for_a_message_without_placeholders() => HasMembers("""
            /// <summary>Nothing to show</summary>
            public static string Plain => Loc.Text(MessageIndex.Table, MessageIndex.Sample_Plain);

        """, """
            "Plain": { "text": "Nothing to show", "role": "status", "note": "In an empty list." }
            """);

    [Fact]
    public void Method_parameters_follow_args()
    {
        Assert.Equal(0, Generate().ExitCode);

        Assert.Contains("EveryValue(string name, string text, [Technical] string code, LocalizedText msg, double number, long ordinal, long size, double rate, "
            + "double percent, TimeEstimate timeLeft, DateTime date, DateTime time, DateTime dateTime, KeyChord phrase) =>\n", Every(), StringComparison.Ordinal);
        Assert.Contains("ReplacingMoves(BinKind bin, long count, TimeSpan delay) =>\n", Every(), StringComparison.Ordinal);
        Assert.Contains("ComparedSources(PathValue left, PathValue right) =>\n", Every(), StringComparison.Ordinal);
    }

    [Fact]
    public void Fixed_key_and_command_are_not_parameters() => HasMembers("""
            /// <summary>{back} goes back, {keys} copy, {typed} is what {command} has</summary>
            public static string Keys(KeyChord typed) =>
                Loc.Format(MessageIndex.Table, MessageIndex.Sample_Keys, 0, 0, false,
                    MessageArg.Key(Key0), MessageArg.Keys(Key1, Key0), MessageArg.Key(typed), MessageArg.Command("file.copy"));

            private static readonly KeyChord Key0 = KeyNames.Chord("Ctrl+F7");
            private static readonly KeyChord Key1 = KeyNames.Chord("F5");

        """, """
            "Keys": { "text": "{back} goes back, {keys} copy, {typed} is what {command} has", "role": "label", "note": "A chord that occurs twice has one field.",
                      "args": { "back": { "type": "key", "chord": "Ctrl+F7" }, "keys": { "type": "key", "chords": ["F5", "Ctrl+F7"] }, "typed": { "type": "key", "example": "F1" },
                                "command": { "type": "command", "id": "file.copy" } } }
            """);

    [Fact]
    public void Text_accessor_for_error_notification_and_deferred()
    {
        string members = Members("""
            "Status": { "text": "The folder is open", "role": "status" },
            "Error": { "text": "The folder is gone.", "role": "error" },
            "Notification": { "text": "The file “{name}” is ready.", "args": { "name": "name" }, "role": "notification" },
            "Deferred": { "text": "The folder is new", "role": "status", "deferred": true }
            """);

        Assert.Equal(["Status", "Error", "ErrorText", "Notification(string name)", "NotificationText(string name)", "Deferred", "DeferredText"],
            members.Split('\n').Where(l => l.Contains(" public static ")).Select(l => l.Trim().Split(' ', 4)[3].Split(" =>")[0]));
        Assert.Contains("public static LocalizedText ErrorText => Loc.Defer(MessageIndex.Table, MessageIndex.Sample_Error, 0, 0, false, 0);\n", members, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_terminal_message_is_deferred()
    {
        Assert.Equal(0, Generate().ExitCode);
        string session = File.ReadAllText(_repository.Full("src/FileCat.Terminal/Messages/Session.g.cs"));

        Assert.Contains("namespace FileCat.Terminal.Messages;\n\ninternal static partial class SessionMsg\n", session, StringComparison.Ordinal);
        foreach (string message in new[] { "TypedWordDelete", "TypedWordMoveAndReplace", "TypedWordPlain" })
        {
            Assert.Contains($"public static string {message} => ", session, StringComparison.Ordinal);
            Assert.Contains($"public static LocalizedText {message}Text => ", session, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Fit_accessor_returns_a_list_of_LocalizedText() => HasMembers("""
            /// <summary>{count} items in the folder</summary>
            public static IReadOnlyList<LocalizedText> Items(long count) =>
            [
                Loc.Defer(MessageIndex.Table, MessageIndex.Sample_Items, 0, count, true, 0, MessageArg.Count(count)),
                Loc.Defer(MessageIndex.Table, MessageIndex.Sample_Items, 0, count, true, 1, MessageArg.Count(count)),
            ];

            /// <summary>Stay here</summary>
            public static IReadOnlyList<LocalizedText> Stay() =>
            [
                Loc.Defer(MessageIndex.Table, MessageIndex.Sample_Stay, 0, 0, false, 0),
                Loc.Defer(MessageIndex.Table, MessageIndex.Sample_Stay, 0, 0, false, 1),
            ];

        """, """
            "Items": { "fit": { "one": ["{count} item in the folder", "{count} item"], "other": ["{count} items in the folder", "{count} items"] },
                       "args": { "count": "count" }, "plural": "count", "role": "status" },
            "Stay": { "fit": ["Stay here", "Stay"], "role": "status", "note": "In a row of keys." }
            """);

    [Fact]
    public void Index_holds_a_descriptor_for_every_deferred_message()
    {
        _repository.WriteMessages("""
            "Status": { "text": "The folder is open", "role": "status" },
            "Error": { "text": "The folder is gone.", "role": "error" }
            """);
        byte[] descriptors = new FixtureCatalogs(_repository).Index.Descriptors;

        Assert.Equal(3, descriptors[0]);
        string text = Encoding.Latin1.GetString(descriptors);
        foreach (string id in new[] { "Core.Every.ReplacingMoves", "Core.Every.StayOrGoBack", "Core.Sample.Error" })
            Assert.Contains((char)id.Length + "\0" + id, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Core.Sample.Status", text, StringComparison.Ordinal);
        Assert.Contains("\n    private static ReadOnlySpan<byte> Descriptors =>\n    [\n        3, 0, 0, 0, 25, 0, 67, 111, 114, 101, ",
            Encoding.UTF8.GetString(new FixtureCatalogs(_repository).File("MessageIndex.g.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void Selector_maps_enum_to_variant() => HasMembers("""
            /// <summary>In the Recycle Bin</summary>
            public static string Bin(BinKind bin) =>
                Loc.Format(MessageIndex.Table, MessageIndex.Sample_Bin,
                    bin switch { BinKind.RecycleBin => 0, BinKind.Trash => 1, _ => Loc.MissingVariant(MessageIndex.Table, MessageIndex.Sample_Bin) }, 0, false, MessageArg.None);

        """, """
            "Bin": { "text": { "recycleBin": "In the Recycle Bin", "trash": "In the Trash" }, "select": "bin", "role": "status",
                     "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] } } }
            """);

    [Fact]
    public void Summary_holds_the_English_text()
    {
        string members = Members("""
            "Marks": { "text": "<{name}> & more\nin a second line", "args": { "name": "name" }, "role": "dialogBody", "note": "Every character that XML reserves." },
            "Items": { "text": { "one": "{count} item", "other": "{count} items" }, "args": { "count": "count" }, "plural": "count", "role": "status", "note": "Files." },
            "Close": { "text": "_Close", "role": "button", "mnemonics": ["dialog.Sample"], "note": "The dialog." }
            """);

        Assert.Equal(["&lt;{name}&gt; &amp; more in a second line", "{count} items", "_Close"],
            members.Split('\n').Where(l => l.Contains("<summary>")).Select(l => l.Trim()["/// <summary>".Length..^"</summary>".Length]));
    }

    [Fact]
    public void Options_are_written_into_the_factory_call()
    {
        string members = Members("""
            "First": { "text": "{name} {text} {number} {size} {rate} {percent} {length}", "role": "label", "note": "Each type that has an option.",
                       "args": { "name": { "type": "name", "max": 40 }, "text": { "type": "text", "max": 100 }, "number": { "type": "number", "style": "fixed2" },
                                 "size": { "type": "size", "style": "exact" }, "rate": { "type": "rate", "style": "average" },
                                 "percent": { "type": "percent", "style": "decimal1" }, "length": { "type": "duration", "style": "padded" } } },
            "InReport": { "text": "{path} {count}", "role": "report", "note": "The options that a report alone has.",
                          "args": { "path": { "type": "path", "style": "quoted", "max": 60 }, "count": { "type": "count", "style": "invariant" } } },
            "Second": { "text": "{number} {date} {time} {both}", "role": "label", "note": "The styles of dates.",
                        "args": { "number": { "type": "number", "style": "plain" }, "date": { "type": "date", "style": "column" }, "time": { "type": "time", "style": "regionalMinutes" },
                                  "both": { "type": "dateTime", "style": "columnSeconds" } } }
            """);

        Assert.Contains("MessageArg.Name(name, 40), MessageArg.Text(text, 100), MessageArg.Number(number, NumberStyle.Fixed2), MessageArg.Size(size, SizeStyle.Exact), "
            + "MessageArg.Rate(rate, average: true), MessageArg.Percent(percent, decimal1: true), MessageArg.Duration(length, DurationStyle.Padded));\n", members, StringComparison.Ordinal);
        Assert.Contains("MessageArg.Path(path, 60, quoted: true), MessageArg.Count(count, invariant: true));\n", members, StringComparison.Ordinal);
        Assert.Contains("MessageArg.Number(number, NumberStyle.Plain), MessageArg.Date(date, DateStyle.Column), MessageArg.Time(time, DateStyle.RegionalMinutes), "
            + "MessageArg.DateAndTime(both, DateStyle.ColumnSeconds));\n", members, StringComparison.Ordinal);
    }

    [Fact]
    public void Selector_entry_is_passed_as_None()
    {
        Assert.Equal(0, Generate().ExitCode);

        Assert.Contains(", count, true,\n            MessageArg.None, MessageArg.Count(count), MessageArg.Duration(delay));\n", Every(), StringComparison.Ordinal);
    }

    /// <summary>A name that C# reserves can be a placeholder's.</summary>
    [Fact]
    public void Reserved_word_is_escaped() => HasMembers("""
            /// <summary>{new} replaces {base}</summary>
            public static string Changed(string @new, string @base) =>
                Loc.Format(MessageIndex.Table, MessageIndex.Sample_Changed, 0, 0, false,
                    MessageArg.Name(@new), MessageArg.Name(@base));

        """, """
            "Changed": { "text": "{new} replaces {base}", "args": { "new": "name", "base": "name" }, "role": "label", "note": "Two files." }
            """);

    [Fact]
    public void Area_without_messages_gives_an_empty_class()
    {
        _repository.WriteMessages("");
        Assert.Equal(0, Generate().ExitCode);

        Assert.Equal("""
            // <auto-generated/> filecat-l10n 1. Do not edit: change the catalog and run "filecat-l10n generate".
            #nullable enable
            using FileCat.Core.Localization;
            namespace FileCat.Core.Messages;

            internal static partial class SampleMsg
            {
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(_repository.Full(Accessors)));
    }

    [Fact]
    public void Check_mode_fails_on_stale_output()
    {
        const string every = "src/FileCat.Core/Messages/Every.g.cs", session = "src/FileCat.Terminal/Messages/Session.g.cs";
        var run = Generate("--check");
        Assert.Equal(1, run.ExitCode);
        Assert.Equal([(every, "L10N-GEN"), (session, "L10N-GEN")], run.Findings.Select(f => (f.File, f.Rule)));
        Assert.False(File.Exists(_repository.Full(every)));

        Assert.Equal([$"written: {every}", $"written: {session}", "0 errors, 0 warnings, 0 notes"], Generate().Output);
        Assert.Equal(["0 errors, 0 warnings, 0 notes"], Generate("--check").Output);

        _repository.Change(every, "Finished: ", "Ready: ");
        Assert.Equal([(every, "the file is not what its catalog gives; run filecat-l10n generate")], Generate("--check").Findings.Select(f => (f.File, f.Message)));

        // The file of a catalog that is gone goes too; one that a person wrote stays.
        File.Delete(_repository.Full(FixtureRepository.Every));
        _repository.Write("src/FileCat.Core/Messages/Partial.g.cs", "namespace FileCat.Core.Messages;\n");
        Assert.Equal([(every, "the file has no catalog any more; run filecat-l10n generate")], Generate("--check").Findings.Select(f => (f.File, f.Message)));
        Assert.Equal([$"removed: {every}", "0 errors, 0 warnings, 0 notes"], Generate().Output);
        Assert.True(File.Exists(_repository.Full("src/FileCat.Core/Messages/Partial.g.cs")));
    }

    [Fact]
    public void Check_ignores_CR_at_line_ends()
    {
        const string every = "src/FileCat.Core/Messages/Every.g.cs";
        Generate();
        string text = Every();
        Assert.DoesNotContain('\r', text);

        _repository.Write(every, Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n", StringComparison.Ordinal)));
        Assert.Equal(0, Generate("--check").ExitCode);
        Assert.Equal(["0 errors, 0 warnings, 0 notes"], Generate().Output); // and it is not written again

        _repository.Write(every, Encoding.UTF8.GetBytes(text.Replace("{\n", "{ \n", StringComparison.Ordinal)));
        Assert.Equal(1, Generate("--check").ExitCode);
    }

    [Fact]
    public void Broken_catalog_writes_no_file()
    {
        _repository.WriteMessages("""
            "Doubled": { "text": "The folder  is gone and stays gone.", "role": "status" }
            """);

        var run = Generate();

        Assert.Equal((1, "V-08"), (run.ExitCode, Assert.Single(run.Findings).Rule));
        Assert.False(File.Exists(_repository.Full("src/FileCat.Core/Messages/Every.g.cs")));
    }

    /// <summary>
    /// <c>FileCat.Archives.Writing</c> compiles sources of <c>FileCat.Archives</c> and has the messages of the area <c>Writing</c>
    /// alone. What it leaves out can use every area.
    /// </summary>
    [Fact]
    public void Linked_file_that_uses_another_area_is_refused()
    {
        const string component = "FileCat.Archives", folder = $"src/{component}/Messages", linked = $"src/{component}/Rar/RarData.cs";
        _repository.WriteMessages("""
            "Damaged": { "text": "The list is damaged.", "role": "error" }
            """, component, folder, "Rar");
        _repository.WriteMessages("""
            "Refused": { "text": "The archive is full.", "role": "error" }
            """, component, folder, "Writing");
        _repository.Write("src/FileCat.Archives.Writing/FileCat.Archives.Writing.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <FileCatComponent>FileCat.Archives</FileCatComponent>
                <FileCatMessagesArea>Writing</FileCatMessagesArea>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="../FileCat.Archives/Writing/*.cs" Exclude="../FileCat.Archives/Writing/ArchiveEditHost.cs" Link="Writing/%(Filename)%(Extension)" />
                <Compile Include="..\FileCat.Archives\Rar\RarData.cs" Link="Rar/RarData.cs" />
              </ItemGroup>
            </Project>
            """);
        _repository.Write($"src/{component}/Writing/ArchiveEditHost.cs", "class ArchiveEditHost { string Text => RarMsg.Damaged; }\n");
        _repository.Write($"src/{component}/Writing/Writer.cs", "class Writer { string Text => WritingMsg.Refused; }\n");
        _repository.Write($"src/{component}/Rar/RarReader.cs", "class RarReader { string Text => RarMsg.Damaged; }\n");
        _repository.Write(linked, "class RarData\n{\n    string Text => RarMsg.Damaged;\n}\n");

        var run = Generate();

        Assert.Equal((1, new ReportedFinding(linked, 3, 20, "error", "L10N-GEN",
            "FileCat.Archives.Writing compiles this file too and has the messages of the area Writing alone, so the file cannot use one of the area Rar")),
            (run.ExitCode, Assert.Single(run.Findings)));
        Assert.True(File.Exists(_repository.Full($"{folder}/Rar.g.cs")));

        _repository.Write(linked, "class RarData { string Text => WritingMsg.Refused; }\n");
        Assert.Equal(0, Generate("--check").ExitCode);
    }

    [Fact]
    public void Output_is_deterministic()
    {
        using var other = new FixtureRepository();
        Generate();
        FixtureRepository.Run("generate", "--root", other.Root);

        foreach (string file in new[] { "src/FileCat.Core/Messages/Every.g.cs", "src/FileCat.Terminal/Messages/Session.g.cs" })
            Assert.Equal(File.ReadAllBytes(_repository.Full(file)), File.ReadAllBytes(other.Full(file)));
    }

    private ToolRun Generate(params string[] options) => FixtureRepository.Run(["generate", "--root", _repository.Root, .. options]);

    private string Every() => File.ReadAllText(_repository.Full("src/FileCat.Core/Messages/Every.g.cs"));

    private void HasMembers(string expected, string messages) => Assert.Equal(expected.ReplaceLineEndings("\n"), Members(messages));

    /// <summary>The members of the accessor class for these messages.</summary>
    private string Members(string messages)
    {
        _repository.WriteMessages(messages);
        var run = Generate();
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output));
        string file = File.ReadAllText(_repository.Full(Accessors));
        const string start = "internal static partial class SampleMsg\n{\n";
        return file[(file.IndexOf(start, StringComparison.Ordinal) + start.Length)..^"}\n".Length];
    }
}
