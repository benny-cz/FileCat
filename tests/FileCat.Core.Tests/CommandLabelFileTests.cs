using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.Commands;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>A person's own titles of commands and labels of the key bar, in <c>lang/&lt;culture&gt;.json</c> of the settings folder.</summary>
public sealed class CommandLabelFileTests : IDisposable
{
    private static readonly CultureInfo Czech = new("cs-CZ"), German = new("de-DE");

    private readonly TempDir _settings = new();
    private readonly IDisposable _authority = ProcessAuthority.Assume(false);

    public void Dispose()
    {
        _authority.Dispose();
        _settings.Dispose();
    }

    /// <summary>The file has the form that FileCat 1.2 read beside its executable, so a person only has to copy it.</summary>
    [Fact]
    public void A_file_of_an_older_version_works_in_the_settings_folder()
    {
        Write("cs.json", """
            // Czech sample
            { "file.copy": "Kopírovat", "file.copy#bar": "Kopie", "unknown.command": "x", }
            """);
        var registry = Labelled(Czech);
        Assert.Equal("Kopírovat", registry.Get(CommandIds.Copy)!.ShownTitle);
        Assert.Equal("Kopie", registry.Get(CommandIds.Copy)!.ShownKeyBarLabel);
        Assert.Null(registry.Get("unknown.command"));
        var builtIn = CommandRegistry.CreateDefault();
        Assert.Equal(builtIn.Get(CommandIds.Move), registry.Get(CommandIds.Move)! with
        {
            DefaultGestures = builtIn.Get(CommandIds.Move)!.DefaultGestures,
        });
        Assert.Equal(builtIn.All.Select(c => c.Id), registry.All.Select(c => c.Id));
    }

    [Fact]
    public void A_label_changes_what_is_shown_and_neither_the_ID_nor_the_keys_nor_the_search_words()
    {
        Write("cs.json", """{ "file.copy": "Kopírovat" }""");
        var registry = Labelled(Czech);
        CommandDefinition own = registry.Get(CommandIds.Copy)!, builtIn = CommandRegistry.CreateDefault().Get(CommandIds.Copy)!;
        Assert.Equal("Kopírovat", own.ShownTitle);
        Assert.Equal((builtIn.Id, builtIn.Category, builtIn.ShownKeyBarLabel, builtIn.Description), (own.Id, own.Category, own.ShownKeyBarLabel, own.Description));
        Assert.Equal(builtIn.DefaultGestures, own.DefaultGestures);
        Assert.Equal(builtIn.Keywords, own.Keywords);
        // FileCat's own title stays for the search, and a log or a record that names the command has it in English.
        Assert.Equal(builtIn.Title, own.Title);
        Assert.Equal(builtIn.EnglishTitle, own.ShownTitle.ToEnglish());
        Assert.Same(own, registry.All.Single(c => c.Id == CommandIds.Copy));
        Assert.Equal(CommandIds.Copy, new Keymap(registry).Resolve(KeyChord.Parse("F5"), CommandContext.Panel));
    }

    [Fact]
    public void The_closest_file_is_read_and_no_other()
    {
        Write("cs.json", """{ "file.copy": "Kopírovat", "file.move": "Přesunout" }""");
        Write("cs-CZ.json", """{ "file.copy": "Zkopírovat" }""");
        Assert.Equal(["file.copy"], Read(Czech).Keys);
        Assert.Equal("Zkopírovat", Read(Czech)["file.copy"]);
        Assert.Equal(2, Read(new CultureInfo("cs")).Count);
        Assert.Empty(Read(German));
        Assert.Empty(Read(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[ \"file.copy\" ]")]
    [InlineData("")]
    public void A_file_that_cannot_be_read_changes_nothing(string text)
    {
        Write("de.json", text);
        Assert.Empty(Read(German));
        Assert.Equal(CommandRegistry.CreateDefault().Get(CommandIds.Copy)!.Title, Labelled(German).Get(CommandIds.Copy)!.Title);
    }

    [Fact]
    public void A_file_with_a_byte_order_mark_is_read()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "de.json"), """{ "file.copy": "Kopieren" }""", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal("Kopieren", Read(German)["file.copy"]);
    }

    /// <summary>A label stands in one line between other texts: nothing in it may break the line or turn the direction.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a\\nb")]
    [InlineData("a\\tb")]
    [InlineData("a\\u2028b")]
    [InlineData("a\\u202Eb")]
    [InlineData("a\\u2067b")]
    [InlineData("a\\u200Eb")]
    [InlineData("\\u001Bb")]
    public void A_text_that_is_no_label_is_left_out(string text)
    {
        Write("de.json", $$"""{ "file.copy": "{{text}}", "file.move": "Verschieben", "file.delete": 7, "file.view": null }""");
        Assert.Equal(["file.move"], Read(German).Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_above_the_limit_is_not_read(bool isLink)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, "de.json"), target = isLink ? Path.Combine(Folder, "large.json") : path;
        File.WriteAllText(target, $$"""{ "file.copy": "{{new string('x', 1024 * 1024)}}" }""");
        if (isLink) Link(path, target);
        Assert.Empty(Read(German));
    }

    [Fact]
    public void A_link_is_not_read()
    {
        Write("real.json", """{ "file.copy": "Kopieren" }""");
        Link(Path.Combine(Folder, "de.json"), Path.Combine(Folder, "real.json"));
        Assert.Empty(Read(German));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pipe_is_left_alone_and_nothing_waits_for_its_writer(bool isLink)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A pipe has a place in a folder on Linux and macOS only.");
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, "de.json"), pipe = isLink ? Path.Combine(Folder, "pipe") : path;
        Assert.Equal(0, MakeFifo(pipe, 384));
        if (isLink) File.CreateSymbolicLink(path, pipe);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(Read(German));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Reading the labels took {clock.Elapsed}.");
    }

    /// <summary>What an ordinary account can write does not word the commands of an administrator's window.</summary>
    [Fact]
    public void An_elevated_process_reads_no_labels()
    {
        Write("de.json", """{ "file.copy": "Kopieren" }""");
        Assert.Single(Read(German));
        using (ProcessAuthority.Assume(true))
            Assert.Empty(Read(German));
    }

    private string Folder => Path.Combine(_settings.Path, CommandLabelFile.FolderName);

    private void Write(string name, string text)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, name), text);
    }

    private IReadOnlyDictionary<string, string> Read(CultureInfo culture) => CommandLabelFile.Read(_settings.Path, culture);

    private CommandRegistry Labelled(CultureInfo culture)
    {
        var registry = CommandRegistry.CreateDefault();
        registry.ShowLabels(Read(culture));
        return registry;
    }

    private static void Link(string path, string target)
    {
        try { File.CreateSymbolicLink(path, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Assert.Skip("This account cannot make a link: " + ex.Message); }
    }

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
