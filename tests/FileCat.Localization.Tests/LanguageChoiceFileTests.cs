using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Localization.Tests;

/// <summary>The stored choice of a language (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.7.4).</summary>
public sealed class LanguageChoiceFileTests : IDisposable
{
    private const int MostBytes = 4 * 1024;

    // The state files of a person: the folder is private, as FileCat makes it.
    private readonly string _folder = Directory.CreateTempSubdirectory("filecat-l10n-choice-").FullName;
    private readonly IDisposable _authority = ProcessAuthority.Assume(false);
    private readonly IDisposable _lines = Loc.UseForTest(LanguageRegistry.English); // The diagnostic lines of one test.

    private string FilePath => Path.Combine(_folder, LanguageChoiceFile.FileName);

    public void Dispose()
    {
        _lines.Dispose();
        _authority.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Missing_file_is_System()
    {
        Assert.Same(LanguageChoice.Default, LanguageChoiceFile.Read(_folder));
        Assert.Same(LanguageChoice.Default, LanguageChoiceFile.Read(Path.Combine(_folder, "none")));
        Assert.Equal((LanguageChoice.FollowsSystem, false), (LanguageChoice.Default.Language, LanguageChoice.Default.ReadOnly));
        Assert.Empty(Loc.PendingDiagnostics); // Nobody has chosen yet, which is no problem.
    }

    // The first exception of a process costs milliseconds, and nearly every start of FileCat finds no such file.
    [Fact]
    public void Missing_file_throws_no_exception_inside()
    {
        int thrown = 0, thread = Environment.CurrentManagedThreadId;
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try { LanguageChoiceFile.Read(_folder); }
        finally { AppDomain.CurrentDomain.FirstChanceException -= Count; }
        Assert.Equal(0, thrown);

        void Count(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == thread) thrown++;
        }
    }

    [Fact]
    public void Oversized_file_is_ignored()
    {
        const string start = """{ "language": "de" }""";
        Write(start + new string(' ', MostBytes - start.Length));
        Assert.Equal("de", LanguageChoiceFile.Read(_folder).Language);

        Write(start + new string(' ', MostBytes - start.Length + 1));
        AssertUnusable();
    }

    [Fact]
    public void Link_is_not_followed()
    {
        string target = Path.Combine(_folder, "elsewhere.json");
        File.WriteAllText(target, """{ "language": "de" }""");
        try
        {
            File.CreateSymbolicLink(FilePath, target);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account of Windows may not make a symbolic link: " + ex.Message);
        }

        Assert.Same(LanguageChoice.Default, LanguageChoiceFile.Read(_folder));
        Assert.Single(Loc.PendingDiagnostics);
        Assert.False(LanguageChoiceFile.Update(_folder, e => e.Language = "fr"));
        Assert.Equal(target, new FileInfo(FilePath).LinkTarget);
        Assert.Contains("\"de\"", File.ReadAllText(target), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("de")]
    [InlineData("\"de\"")]
    [InlineData("null")]
    [InlineData("[\"de\"]")]
    [InlineData("{ \"language\": \"de\"")]
    [InlineData("{ \"language\": \"de\", \"language\": \"fr\" }")]
    public void Unparsable_file_is_ignored(string text)
    {
        Write(text);
        AssertUnusable();
    }

    [Fact]
    public void A_member_of_another_type_counts_as_missing()
    {
        Write("""
            { "schemaVersion": "1", "language": 5, "disabledNoticeShown": "sk", "fontNoticeShown": ["he", 7, null, "zh-Hans"],
              "previewOffered": { "desktop": { "de": true }, "terminal": ["fr"] }, }  // as in every settings file
            """);
        var choice = LanguageChoiceFile.Read(_folder);
        Assert.Equal((LanguageChoice.FollowsSystem, false), (choice.Language, choice.ReadOnly));
        Assert.Empty(choice.DisabledNoticeShown);
        Assert.Equal(["he", "zh-Hans"], choice.FontNoticeShown);
        Assert.Empty(choice.OfferedDesktop);
        Assert.Equal(["fr"], choice.OfferedTerminal);
        Assert.Empty(Loc.PendingDiagnostics);
    }

    [Fact]
    public void Unknown_ID_is_returned_as_stored()
    {
        Write("""{ "schemaVersion": 1, "language": "tlh-Piqd" }""");
        Assert.Equal("tlh-Piqd", LanguageChoiceFile.Read(_folder).Language);
    }

    [Fact]
    public void Newer_schema_version_reads_as_read_only()
    {
        Write("""{ "schemaVersion": 2, "language": "de", "previewOffered": { "desktop": ["cs"] }, "more": 1 }""");
        var choice = LanguageChoiceFile.Read(_folder);
        Assert.Equal(("de", true), (choice.Language, choice.ReadOnly));
        Assert.Equal(["cs"], choice.OfferedDesktop);
    }

    [Fact]
    public void Update_refuses_a_newer_schema_version()
    {
        const string newer = """{ "schemaVersion": 2, "language": "de" }""";
        Write(newer);
        Assert.False(LanguageChoiceFile.Update(_folder, e => e.Language = "fr"));
        Assert.Equal(newer, File.ReadAllText(FilePath));
        Assert.Contains("newer", Assert.Single(Loc.PendingDiagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void Update_replaces_atomically_and_keeps_a_bak_file()
    {
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.Language = "de"));
        byte[] first = File.ReadAllBytes(FilePath);
        Assert.Equal("de", LanguageChoiceFile.Read(_folder).Language);
        Assert.Equal(["disabledNoticeShown", "fontNoticeShown", "language", "previewOffered", "schemaVersion"], Json().Select(m => m.Key).Order(StringComparer.Ordinal));

        Assert.True(LanguageChoiceFile.Update(_folder, e => e.Language = "fr"));
        Assert.Equal("fr", LanguageChoiceFile.Read(_folder).Language);
        Assert.Equal(first, File.ReadAllBytes(FilePath + ".bak"));

        // The same again changes nothing, so the version before the last change stays the backup.
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.Language = "fr"));
        Assert.Equal(first, File.ReadAllBytes(FilePath + ".bak"));

        Assert.DoesNotContain(Directory.EnumerateFiles(_folder).Select(Path.GetFileName), f => f!.Contains(".tmp", StringComparison.Ordinal));
        Assert.Empty(Loc.PendingDiagnostics);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
    }

    [Fact]
    public void Update_keeps_unknown_members_and_an_unknown_language_value()
    {
        Write("""{ "language": "tlh", "previewOffered": { "tablet": ["fr"], "desktop": ["xx"] }, "theme": { "dark": [1, 2.50] } }""");
        Assert.True(LanguageChoiceFile.Update(_folder, e =>
        {
            e.AddOffered(FrontEnd.Desktop, "cs");
            e.AddFontNotice("he");
        }));

        Assert.Equal("tlh", LanguageChoiceFile.Read(_folder).Language);
        Assert.Equal("""{"tablet":["fr"],"desktop":["xx","cs"]}""", Json()["previewOffered"]!.ToJsonString());
        Assert.Equal("""{"dark":[1,2.50]}""", Json()["theme"]!.ToJsonString());
        Assert.Equal("""["he"]""", Json()["fontNoticeShown"]!.ToJsonString());
        Assert.False(Json().ContainsKey("disabledNoticeShown")); // Nothing was said about it.
    }

    [Fact]
    public void Offers_are_recorded_per_front_end()
    {
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.AddOffered(FrontEnd.Desktop, "cs")));
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.AddOffered(FrontEnd.Terminal, "he")));
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.AddOffered(FrontEnd.Desktop, "cs")));
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.AddDisabledNotice("sk")));

        var choice = LanguageChoiceFile.Read(_folder);
        Assert.Equal((LanguageChoice.FollowsSystem, false), (choice.Language, choice.ReadOnly));
        Assert.Equal(["cs"], choice.OfferedDesktop);
        Assert.Equal(["he"], choice.OfferedTerminal);
        Assert.Equal(["sk"], choice.DisabledNoticeShown);
        Assert.Empty(choice.FontNoticeShown);
    }

    [Fact]
    public async Task Concurrent_edit_preserves_both_frontend_notices()
    {
        // Two programs with the same settings, each with its own answers.
        string[] ids = [.. Enumerable.Range(1, 12).Select(i => $"x{i}")];
        await Task.WhenAll(Edit(FrontEnd.Desktop, "d-"), Edit(FrontEnd.Terminal, "t-"));

        var choice = LanguageChoiceFile.Read(_folder);
        Assert.Equal(ids.Select(i => "d-" + i), choice.OfferedDesktop);
        Assert.Equal(ids.Select(i => "t-" + i), choice.OfferedTerminal);

        Task Edit(FrontEnd frontEnd, string prefix) => Task.Factory.StartNew(() =>
        {
            foreach (string id in ids)
                while (!LanguageChoiceFile.Update(_folder, e => e.AddOffered(frontEnd, prefix + id))) Thread.Sleep(5); // The other one held the claim for too long.
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [Fact]
    public async Task Second_writer_rereads_schema_under_the_claim()
    {
        const string newer = """{ "schemaVersion": 2, "language": "de" }""";
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.Language = "cs"));
        using var isAsked = new ManualResetEventSlim();
        Task<bool> second = Task.FromResult(true);
        WorkspaceAutosaveSlot.WithShortWriterLock(FilePath, _ =>
        {
            second = Task.Factory.StartNew(() => LanguageChoiceFile.Update(_folder, e =>
            {
                e.Language = "fr";
                isAsked.Set();
            }), TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            isAsked.Wait(TestContext.Current.CancellationToken);
            Write(newer); // A newer FileCat finishes its change while the other one waits.
        });

        Assert.False(await second);
        Assert.Equal(newer, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Oversize_result_is_refused()
    {
        string full = $$"""{ "language": "de", "comment": "{{new string('x', MostBytes - 60)}}" }""";
        Write(full);
        Assert.False(LanguageChoiceFile.Update(_folder, e => e.AddDisabledNotice("sk")));
        Assert.Equal(full, File.ReadAllText(FilePath));
        Assert.Contains("4096", Assert.Single(Loc.PendingDiagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void Elevated_process_neither_reads_nor_writes()
    {
        Assert.True(LanguageChoiceFile.Update(_folder, e => e.Language = "de"));
        byte[] before = File.ReadAllBytes(FilePath);
        string empty = Path.Combine(_folder, "other");
        Directory.CreateDirectory(empty);
        using (ProcessAuthority.Assume(true))
        {
            Assert.Same(LanguageChoice.Default, LanguageChoiceFile.Read(_folder));
            Assert.False(LanguageChoiceFile.Update(_folder, e => e.Language = "fr"));
            Assert.False(LanguageChoiceFile.Update(empty, e => e.Language = "fr"));
        }
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
    }

    private void AssertUnusable()
    {
        byte[] before = File.ReadAllBytes(FilePath);
        Assert.Same(LanguageChoice.Default, LanguageChoiceFile.Read(_folder));
        Assert.StartsWith("Localization: language.json was not read: ", Assert.Single(Loc.PendingDiagnostics), StringComparison.Ordinal);
        // What a person has written there is theirs, also when it does not work.
        Assert.False(LanguageChoiceFile.Update(_folder, e => e.Language = "fr"));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    private void Write(string text) => File.WriteAllText(FilePath, text, new UTF8Encoding(false));

    private JsonObject Json() => JsonNode.Parse(File.ReadAllBytes(FilePath))!.AsObject();
}
