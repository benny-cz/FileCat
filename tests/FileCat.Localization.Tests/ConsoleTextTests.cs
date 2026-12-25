using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>The language and the encoding of a text on the console, by the table of <c>UI_AND_PLATFORMS.md</c> §5.7.</summary>
public sealed class ConsoleTextTests
{
    private const string Czech = "Příkaz nelze spustit: žádný řádek", Russian = "Команду нельзя запустить", English = "The command cannot run";

    private static readonly ConsoleState s_console = new(Windows: true, IsConsole: true, ConsoleOutputCodePage: 437, UnixUtf8: false, RightToLeft: false);
    private static readonly ConsoleState s_unix = new(Windows: false, IsConsole: false, ConsoleOutputCodePage: null, UnixUtf8: true, RightToLeft: false);

    private static ConsoleState Redirected(int? codePage) => s_console with { IsConsole = false, ConsoleOutputCodePage = codePage };

    private static LocalizedText Text(string shown, string english = English) => LocalizedText.Renamed(shown, LocalizedText.Rendered(english));

    private static byte[] Narrow(LocalizedText text, ConsoleState state)
    {
        byte[] bytes = ConsoleText.Encode(text, state, out bool wide);
        Assert.False(wide);
        return bytes;
    }

    private static string Read(byte[] bytes, int codePage) => CodePagesEncodingProvider.Instance.GetEncoding(codePage)!.GetString(bytes);

    [Theory]
    [InlineData(437)]
    [InlineData(852)]
    [InlineData(65001)]
    public void Console_target_is_wide(int codePage)
    {
        byte[] bytes = ConsoleText.Encode(Text(Russian), s_console with { ConsoleOutputCodePage = codePage }, out bool wide);
        Assert.True(wide);
        Assert.Equal(Russian, Encoding.Unicode.GetString(bytes));
    }

    [Fact]
    public void Redirected_output_without_a_console_is_UTF8_without_BOM() => Assert.Equal(new UTF8Encoding(false).GetBytes(Russian), Narrow(Text(Russian), Redirected(null)));

    [Theory]
    [InlineData(852, Czech)]
    [InlineData(1250, Czech)]
    [InlineData(1251, Russian)]
    [InlineData(866, Russian)]
    [InlineData(437, "Größe unbekannt")]
    public void Redirected_output_with_a_console_uses_its_code_page_when_the_text_survives(int codePage, string text) =>
        Assert.Equal(text, Read(Narrow(Text(text), Redirected(codePage)), codePage));

    [Theory]
    [InlineData(437, Russian, English, English)]
    [InlineData(1252, Czech, English, English)]
    [InlineData(852, "Čtu „a“…", "Reading “a”…", "Reading \"a\"...")] // One character is enough: 852 has no such quotation marks.
    [InlineData(437, Russian, "“Café” – it’s 文…", "\"Café\" - it's ?...")] // It has é.
    [InlineData(1252, Russian, "“Café” – it’s…", "“Café” – it’s…")]
    [InlineData(4711, "Größe", "Size…", "Size...")] // no code page
    public void Redirected_output_with_a_console_is_English_when_it_does_not(int codePage, string shown, string english, string expected) =>
        Assert.Equal(expected, Read(Narrow(Text(shown, english), Redirected(codePage)), codePage == 4711 ? 437 : codePage));

    [Fact]
    public void Code_page_65001_gets_UTF8() => Assert.Equal(Encoding.UTF8.GetBytes(Russian), Narrow(Text(Russian), Redirected(65001)));

    [Fact]
    public void Right_to_left_language_prints_English()
    {
        var text = Text("הפקודה לא רצה", "The command “a” cannot run…");
        Assert.Equal("The command “a” cannot run…", Encoding.Unicode.GetString(ConsoleText.Encode(text, s_console with { RightToLeft = true }, out bool wide)));
        Assert.True(wide);
        foreach (var state in new[] { Redirected(null), Redirected(65001), s_unix })
            Assert.Equal("The command “a” cannot run…", Encoding.UTF8.GetString(Narrow(text, state with { RightToLeft = true })));
        // The Hebrew code page has the letters, but a console would show them in the wrong order.
        Assert.Equal("The command \"a\" cannot run...", Read(Narrow(text, Redirected(862) with { RightToLeft = true }), 862));
    }

    [Fact]
    public void UTF8_Unix_locale_prints_the_language_of_the_interface() => Assert.Equal(Encoding.UTF8.GetBytes(Russian), Narrow(Text(Russian), s_unix));

    [Theory]
    [InlineData("Reading “a”, it’s 5 – 6…", "Reading \"a\", it's 5 - 6...")]
    [InlineData("Café · 文", "Caf? ? ?")]
    public void Non_UTF8_Unix_locale_prints_English_in_ASCII(string english, string expected) =>
        Assert.Equal(expected, Encoding.ASCII.GetString(Narrow(Text("Größe", english), s_unix with { UnixUtf8 = false })));

    [Fact]
    public void Several_lines_get_one_decision_and_the_systems_line_end()
    {
        var text = Fmt.Lines(Text("První řádek", "First line"), Text("Третья", "Second line"));
        Assert.Equal("First line\r\nSecond line", Read(Narrow(text, Redirected(852)), 852));
        Assert.Equal("První řádek\r\nТретья", Encoding.UTF8.GetString(Narrow(text, Redirected(null))));
        Assert.Equal("První řádek\nТретья", Encoding.UTF8.GetString(Narrow(text, s_unix)));
        Assert.Equal("První řádek\r\nТретья", Encoding.Unicode.GetString(ConsoleText.Encode(text, s_console, out _)));
    }

    [Fact]
    public void What_only_a_window_needs_does_not_reach_the_console()
    {
        using var language = Loc.UseForTest("qps-plocm", isolation: true);
        var names = Fmt.ListOfNames(["a", "b"], ListKind.Plain);
        string plain = TextDirection.StripIsolates(names);
        Assert.NotEqual(plain, names.ToString());
        Assert.Equal(plain, Encoding.UTF8.GetString(Narrow(names, s_unix)));
        // A number's space that keeps it on one line: code page 852 has it, 437 has another, and a console breaks lines anyway.
        Assert.Equal("1 234", Encoding.UTF8.GetString(Narrow(Text("1" + (char)0x202F + "234"), Redirected(852))));
        Assert.Equal("1 234", Encoding.UTF8.GetString(Narrow(Text("1" + (char)0x00A0 + "234"), Redirected(437))));
    }

    [Fact]
    public void Stream_is_flushed_before_the_write()
    {
        var log = new List<string>();
        ConsoleText.Write(new Earlier(() => log.Add("flushed")), () => log.Add("written"));
        Assert.Equal(["flushed", "written"], log);
    }

    [Fact]
    public void Closed_stream_is_ignored()
    {
        foreach (var problem in new Exception[] { new IOException("The pipe is being closed."), new ObjectDisposedException("stream"), new UnauthorizedAccessException() })
        {
            ConsoleText.Write(new Earlier(() => throw problem), () => Assert.Fail("The stream is closed."));
            ConsoleText.Write(TextWriter.Null, () => throw problem);
        }
        Assert.Throws<InvalidOperationException>(() => ConsoleText.Write(TextWriter.Null, () => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData(null, null, "cs_CZ.UTF-8", true)]
    [InlineData(null, null, "C", false)]
    [InlineData("", "", "en_US.utf8", true)]
    [InlineData("C", "cs_CZ.UTF-8", "cs_CZ.UTF-8", false)] // The first that is set decides.
    [InlineData(null, "ru_RU.KOI8-R", "cs_CZ.UTF-8", false)]
    [InlineData("C.UTF-8", "C", "C", true)]
    public void Unix_locale_is_the_first_that_is_set(string? all, string? characters, string? language, bool isUtf8) =>
        Assert.Equal(isUtf8, ConsoleText.UnixLocaleIsUtf8(name => name switch { "LC_ALL" => all, "LC_CTYPE" => characters, "LANG" => language, _ => throw new ArgumentException(name) }));

    [Fact]
    public void Piped_child_output_is_UTF8_without_BOM()
    {
        string end = Environment.NewLine;
        byte[] bytes = ProbeProcess.OutputOf(OperatingSystem.IsWindows() ? ["console", "qps-ploc", "detached"] : ["console", "qps-ploc"], ("LC_ALL", "C.UTF-8"));
        string shown, english = UnitsMsg.UnknownSizeText.ToEnglish();
        using (Loc.UseForTest("qps-ploc")) shown = UnitsMsg.UnknownSizeText.ToString();
        Assert.NotEqual(english, shown);
        Assert.Equal(new UTF8Encoding(false).GetBytes(shown + end), bytes);

        // Its letters are in no code page of a console, and not in a locale of another kind.
        bytes = ProbeProcess.OutputOf(OperatingSystem.IsWindows() ? ["console", "qps-ploc", "437"] : ["console", "qps-ploc"], ("LC_ALL", "C"));
        Assert.Equal(Encoding.ASCII.GetBytes(english + end), bytes);
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(new UTF8Encoding(false).GetBytes(shown + end), ProbeProcess.OutputOf(["console", "qps-ploc", "65001"]));
    }

    /// <summary>What was written before and may still wait in its buffer.</summary>
    private sealed class Earlier(Action flushed) : StringWriter
    {
        public override void Flush() => flushed();
    }
}
