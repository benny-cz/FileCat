using System.Text.Json.Nodes;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// The record of a reviewed recovery: the English title, action and report that every FileCat reads, and beside them the title
/// as a message and the action as a name (rules R1 and R8 of the plan's §4.12.2; <c>CONVERSION_RULES.md</c> §5, T-58).
/// </summary>
public sealed class RecoveryReviewRecordTextTests : IDisposable
{
    private const string Pseudo = "qps-ploc";

    private readonly string _folder = Directory.CreateTempSubdirectory("filecat-review-record-").FullName;
    private readonly IDisposable _ordinary = ProcessAuthorityScopes.Ordinary();

    static RecoveryReviewRecordTextTests() => Loc.AddCatalogsForTest(ProcessCatalogs.All);

    public void Dispose()
    {
        _ordinary.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    public static TheoryData<RecoveryReviewAction> Actions => [.. Enum.GetValues<RecoveryReviewAction>()];

    private static InterruptedJob Job(LocalizedText title) =>
        new InterruptedJob("/state/job-20261223200000-1a2b3c4d.fcj", nameof(JobKind.Copy), "", DateTime.UtcNow, ["/source"], null, [], [], 0, 1).Titled(title);

    private JsonObject Saved(RecoveryReviewRecord record)
    {
        RecoveryReviewStore.Save(_folder, record);
        return JsonNode.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(RecoveryReviewStore.DirectoryOf(_folder)))))!.AsObject();
    }

    /// <summary>Reads a file with this content, the only one of its folder.</summary>
    private RecoveryReviewRecord Loaded(JsonNode file)
    {
        string directory = RecoveryReviewStore.DirectoryOf(_folder);
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "review-1.json"), file.ToJsonString());
        return Assert.Single(RecoveryReviewStore.Load(_folder));
    }

    [Theory, MemberData(nameof(Actions))]
    public void Action_is_stored_as_kind_and_English_phrase(RecoveryReviewAction action)
    {
        using var scope = Loc.UseForTest(Pseudo);
        var file = Saved(RecoveryReviewRecord.Of(Job(JobState.Stopping.Describe()), action, "the report"));

        Assert.Equal(action.ToString(), (string?)file["ActionKind"]);
        Assert.Equal(action.Phrase(), (string?)file["Action"]);
        Assert.DoesNotContain(action.Phrase(), char.IsControl);
        Assert.True(action.Phrase().All(char.IsAscii), action.Phrase());
        Assert.Equal(action, Assert.Single(RecoveryReviewStore.Load(_folder)).ActionKind);
        // The words of a row are made when the row is shown.
        Assert.DoesNotContain(file, field => field.Key is "Display" or "OpenLabel" or "ShownTitle");
    }

    [Fact]
    public void Title_is_stored_in_English_and_shown_in_the_language_of_the_window()
    {
        JsonObject file;
        using (Loc.UseForTest(Pseudo))
            file = Saved(RecoveryReviewRecord.Of(Job(JobState.Stopping.Describe()), RecoveryReviewAction.ReviewedCleanup, "the report"));

        Assert.Equal("Stopping", (string?)file["Title"]);
        var record = Assert.Single(RecoveryReviewStore.Load(_folder));
        using (Loc.UseForTest("en")) Assert.Equal("Stopping", record.ShownTitle.ToString());
        using (Loc.UseForTest("qps-plocm")) Assert.Equal(JobState.Stopping.Describe().ToString(), record.ShownTitle.ToString());
    }

    [Fact]
    public void Title_text_is_optional()
    {
        var file = Saved(RecoveryReviewRecord.Of(Job(LocalizedText.Rendered("Copy a file")), RecoveryReviewAction.ReviewedCleanup, "the report"));
        file.Remove("TitleText");

        using var scope = Loc.UseForTest(Pseudo);
        var record = Loaded(file);
        Assert.Equal("Copy a file", record.ShownTitle.ToString());
        Assert.Contains("Copy a file", record.Display, StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_record_shows_its_stored_action()
    {
        var record = Loaded(JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Baseline", "records", "recovery-review.json")))!);

        Assert.Null(record.ActionKind);
        Assert.Equal("Marked reviewed without file changes", record.Action);
        Assert.Equal(RecoveryReviewAction.MarkedReviewedNoChanges.Phrase(), record.Action);
    }

    /// <summary>A later FileCat may know more actions. Its record stays in the list, with the phrase that it wrote.</summary>
    [Fact]
    public void Record_with_an_action_of_a_later_version_loads()
    {
        var file = Saved(RecoveryReviewRecord.Of(Job(LocalizedText.Rendered("Copy a file")), RecoveryReviewAction.ReviewedCleanup, "the report"));
        file["ActionKind"] = "PostponedReview";
        file["Action"] = "Postponed the review";

        var record = Loaded(file);
        Assert.Null(record.ActionKind);
        Assert.Equal("Postponed the review", record.Action);
        Assert.Equal("the report", record.Report);
    }

    /// <summary>A record that does not say when its report was made has the time of its file.</summary>
    [Fact]
    public void Record_without_a_time_has_the_time_of_its_file()
    {
        var file = Saved(RecoveryReviewRecord.Of(Job(LocalizedText.Rendered("Copy a file")), RecoveryReviewAction.ReviewedCleanup, "the report"));
        Assert.Equal((DateTime)file["CapturedUtc"]!, Assert.Single(RecoveryReviewStore.Load(_folder)).RecordedUtc);

        file["CapturedUtc"] = DateTime.MinValue;
        var record = Loaded(file);
        Assert.Equal(new FileInfo(Assert.Single(Directory.GetFiles(RecoveryReviewStore.DirectoryOf(_folder)))).LastWriteTimeUtc, record.RecordedUtc);
    }
}
