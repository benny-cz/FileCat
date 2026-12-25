using System.Text.Json.Nodes;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// The title of an operation in its journal: the English that every FileCat reads, and beside it the message with its values,
/// from which a later start words the title in its own language (rule R1 of the plan's §4.12.2).
/// </summary>
public sealed class JournalTitleTextTests : IDisposable
{
    private const string Pseudo = "qps-ploc", Mirrored = "qps-plocm";

    private readonly TempDir _root = new();
    private readonly string _journals, _destination, _english;
    private readonly JobRequest _copy;

    static JournalTitleTextTests() => Loc.AddCatalogsForTest(CoreCatalog.Table);

    public JournalTitleTextTests()
    {
        _journals = _root.Dir("journals");
        _destination = _root.Dir("destination");
        _english = "Copy 2 items to " + _destination;
        _copy = Copy(onlyAsCompared: false);
    }

    private JobRequest Copy(bool onlyAsCompared) => new()
    {
        Kind = JobKind.Copy, Destination = Location.FileSystem(_destination), OnlyAsCompared = onlyAsCompared,
        Sources = [.. new[] { "a.txt", "b.txt" }.Select(name => ItemRef.ForFileSystemPath(_root.File("source/" + name, name), EntryKind.File))],
    };

    public void Dispose() => _root.Dispose();

    private LocalizedText Title(JobRequest request) =>
        new JobManager(new PortableFileOperations(), new ProviderRegistry(), _journals).Describe(request).Title;

    /// <summary>The journal of an operation that ended without a word, written while FileCat spoke <paramref name="language"/>.</summary>
    private string Interrupted(string language, JobRequest request, out string shown)
    {
        using var scope = Loc.UseForTest(language);
        var title = Title(request);
        shown = title.ToString();
        using var journal = JobJournal.Create(_journals, new Job(request, title, "test", [], []));
        return journal.Path;
    }

    /// <summary>The one interrupted operation, found by a FileCat that speaks <paramref name="language"/>.</summary>
    private InterruptedJob Scan(string language, out string shown)
    {
        using var scope = Loc.UseForTest(language);
        using var ordinary = ProcessAuthorityScopes.Ordinary();
        var job = Assert.Single(JournalRecovery.Scan(_journals));
        shown = job.TitleText.ToString();
        return job;
    }

    private static bool IsPseudo(string text) => text.StartsWith('[') && text.EndsWith(']');

    [Fact]
    public void Title_is_stored_in_English_and_as_a_reference()
    {
        var begin = JournalLines.Begin(Interrupted(Pseudo, _copy, out string shown));

        Assert.True(IsPseudo(shown), shown);
        Assert.Equal(_english, begin.Get("title"));
        var stored = JsonNode.Parse(begin.Get("titleText")!)!;
        Assert.Equal(_english, (string?)stored["en"]);
        Assert.Equal("Core.JobTitles.CopyItems", (string?)stored["m"]);
    }

    [Fact]
    public void Title_renders_in_the_current_language_later()
    {
        Interrupted(Pseudo, _copy, out string first);

        Assert.Equal(_english, Scan("en", out string english).Title);
        Assert.Equal(_english, english);
        Assert.Equal(_english, Scan(Pseudo, out string again).Title);
        Assert.Equal(first, again);
        Assert.Equal(_english, Scan(Mirrored, out string mirrored).Title);
        Assert.NotEqual(first, mirrored);
        Assert.NotEqual(_english, mirrored);
    }

    /// <summary>
    /// The title is one of the fields by which a cleanup, a continuation and a reviewed cleanup know the journal again. They
    /// compare what the journal holds, so an operation started in another language can still be cleaned up.
    /// </summary>
    [Fact]
    public void Claim_comparisons_hold_after_a_language_change()
    {
        string journal = Interrupted(Pseudo, _copy, out _);
        var job = Scan(Mirrored, out _);
        using var scope = Loc.UseForTest(Mirrored);
        using var ordinary = ProcessAuthorityScopes.Ordinary();

        using (var cleanup = JournalRecovery.TryClaimCleanup(job)) Assert.NotNull(cleanup);
        using (var continuation = JournalRecovery.TryClaimContinuation(job, Guid.NewGuid())) Assert.NotNull(continuation);
        if (OperatingSystem.IsMacOS()) return; // no reviewed copies there
        JournalLines.ChangeBegin(journal, begin => begin["copyReviewVersion"] = 1);
        job = Scan(Mirrored, out _);
        Assert.True(job.IsReviewedLocalCopy);
        using (var reviewed = JournalRecovery.TryClaimReviewedCopyCleanup(job, windowsRetirement: OperatingSystem.IsWindows() ? new NoRetirement() : null))
            Assert.NotNull(reviewed);
    }

    [Fact]
    public void Missing_title_shows_the_untitled_message()
    {
        string journal = Interrupted(Pseudo, _copy, out _);
        JournalLines.ChangeBegin(journal, begin => { begin.Remove("title"); begin.Remove("titleText"); });

        Assert.Equal("Operation", Scan("en", out string english).Title);
        Assert.Equal("Operation", english);
        Assert.Equal("Operation", Scan(Pseudo, out string shown).Title);
        Assert.True(IsPseudo(shown), shown);
    }

    /// <summary>A title in English alone, as FileCat 1.2.0 wrote it, stays what it is in every language.</summary>
    [Fact]
    public void Title_without_a_reference_shows_its_English()
    {
        string journal = Interrupted("en", _copy, out _);
        JournalLines.ChangeBegin(journal, begin => begin.Remove("titleText"));

        Assert.Equal(_english, Scan(Pseudo, out string shown).Title);
        Assert.Equal(_english, shown);
    }

    [Fact]
    public void Nested_undo_title()
    {
        LocalizedText original = Title(_copy);
        var undo = new JobRequest { Kind = JobKind.Undo, Sources = [],
            UndoPlan = new UndoPlan(Guid.NewGuid(), original, [new UndoStep(UndoKind.RemoveCreatedFile, Path.Combine(_destination, "a.txt"), "", 0, 0)], [], 0) };
        var begin = JournalLines.Begin(Interrupted(Pseudo, undo, out string first));

        Assert.Equal("Undo: " + _english, begin.Get("title"));
        Assert.Equal("Undo: " + _english, Scan("en", out string english).Title);
        Assert.Equal("Undo: " + _english, english);
        Scan(Pseudo, out string again);
        Assert.Equal(first, again);
        // The title inside follows the language as well.
        Scan(Mirrored, out string mirrored);
        using var scope = Loc.UseForTest(Mirrored);
        Assert.Contains(Title(_copy).ToString().Trim('[', ']'), mirrored, StringComparison.Ordinal);
    }

    /// <summary>A permissions journal always has the one title, so its reader words it and the file keeps the English.</summary>
    [Fact]
    public void Permissions_journal_title_is_a_reference()
    {
        var created = new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc);
        var id = Guid.Parse("6f1c2a52-6a3f-4f53-9a53-5e0b1f4f7f10");
        string line = JournalLines.Of(new JsonObject
        {
            ["t"] = "begin", ["kind"] = nameof(JobKind.Permissions), ["title"] = "Permissions and ownership", ["id"] = id.ToString("N"),
            ["created"] = created.ToString("O"), ["version"] = JobJournal.PermissionJournalVersion, ["scope"] = "Objects",
            ["sourceCount"] = 1, ["sources"] = new JsonArray(Path.Combine(_root.Path, "source", "a.txt")),
        });
        using var scope = Loc.UseForTest(Pseudo);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(line));
        var job = Assert.IsType<InterruptedJob>(PermissionJournalRecovery.Read(stream, Path.Combine(_journals, PermissionJournalNames.Name(created, id))));

        Assert.Equal("Permissions and ownership", job.Title);
        Assert.Equal(PermissionsMsg.JournalTitle, job.TitleText.ToString());
        Assert.True(IsPseudo(job.TitleText.ToString()), job.TitleText);
    }

    /// <summary>Whoever reads the problem adds what to do about it, in one sentence of the same language.</summary>
    [Fact]
    public void Intent_problem_is_stored_in_English_and_shown_in_the_UI_language()
    {
        const string English = "The original operation has comparison or edit-commit conditions that must be reviewed again.";
        var begin = JournalLines.Begin(Interrupted(Pseudo, Copy(onlyAsCompared: true), out _));

        Assert.Equal(English, begin.Get("transferIntentProblem"));
        Assert.Equal(English, (string?)JsonNode.Parse(begin.Get("transferIntentProblemText")!)!["en"]);
        var job = Scan(Mirrored, out _);
        Assert.NotNull(job.TransferIntentProblem);
        Assert.StartsWith(English + " ", job.TransferIntentProblem.ToEnglish(), StringComparison.Ordinal);
        using (Loc.UseForTest("en")) Assert.Equal(job.TransferIntentProblem.ToEnglish(), job.TransferIntentProblem.ToString());
        using (Loc.UseForTest(Pseudo))
        {
            Assert.True(IsPseudo(job.TransferIntentProblem.ToString()), job.TransferIntentProblem);
            Assert.DoesNotContain("comparison", job.TransferIntentProblem.ToString(), StringComparison.Ordinal);
        }
    }

    private sealed class NoRetirement : IWindowsCopyArtifactRetirement
    {
        public DirectCopyCleanupResult RetireIncomplete(CopyArtifactReceipt receipt, long observedLength, Action recordDurableIntent, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
