using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// The records of the desktop app in two versions: FileCat 1.2.0 finds the English that it knows in a record of this program,
/// whatever language this program spoke, and this program reads the records of FileCat 1.2.0. The old readers are frozen copies
/// (<c>Baseline/*.cs</c>), the old files were written by the old program (<c>Baseline/records</c>).
/// </summary>
public sealed class StoredRecordCompatibilityTests : IDisposable
{
    private const string Pseudo = "qps-ploc";
    private static readonly string s_records = Path.Combine(AppContext.BaseDirectory, "Baseline", "records");

    private readonly string _folder = Directory.CreateTempSubdirectory("filecat-stored-record-").FullName;
    private readonly IDisposable _ordinary = ProcessAuthorityScopes.Ordinary();

    static StoredRecordCompatibilityTests() => Loc.AddCatalogsForTest(ProcessCatalogs.All);

    public void Dispose()
    {
        _ordinary.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static bool IsPseudo(string text) => text.StartsWith('[') && text.EndsWith(']');

    [Fact]
    public void Baseline_reader_reads_new_recovery_review_record()
    {
        using (Loc.UseForTest(Pseudo))
        {
            var title = JobState.Stopping.Describe();
            Assert.True(IsPseudo(title), title);
            var job = new InterruptedJob("/state/job-20261223200000-1a2b3c4d.fcj", nameof(JobKind.Copy), "", DateTime.UtcNow, ["/source"], null, [], [], 0, 1).Titled(title);
            RecoveryReviewStore.Save(_folder, RecoveryReviewRecord.Of(job, RecoveryReviewAction.MarkedReviewedNoChanges, "the report") with { ClosureConfirmed = true });
        }

        using var file = File.OpenRead(Assert.Single(Directory.GetFiles(RecoveryReviewStore.DirectoryOf(_folder))));
        var record = FileCat.Tests.Baseline.RecoveryReviewRecord.Load(file);
        Assert.NotNull(record);
        Assert.Equal("Stopping", record.Title);
        Assert.Equal("Marked reviewed without file changes", record.Action);
        Assert.Equal("the report", record.Report);
        Assert.Equal("/state/job-20261223200000-1a2b3c4d.fcj", record.JournalPath);
        Assert.Equal(nameof(JobKind.Copy), record.Kind);
        Assert.True(record.ClosureConfirmed);
        Assert.False(record.IsStorage);
    }

    [Fact]
    public void New_reader_reads_baseline_recovery_review_record()
    {
        string directory = Directory.CreateDirectory(RecoveryReviewStore.DirectoryOf(_folder)).FullName;
        File.Copy(Path.Combine(s_records, "recovery-review.json"), Path.Combine(directory, "review-1.json"));

        using var scope = Loc.UseForTest(Pseudo);
        var record = Assert.Single(RecoveryReviewStore.Load(_folder));
        Assert.Equal(@"Copy 2 items to D:\Archive", record.Title);
        Assert.Equal(@"Copy 2 items to D:\Archive", record.ShownTitle.ToString());
        Assert.StartsWith("FileCat interrupted-operation review", record.Report, StringComparison.Ordinal);
        Assert.Equal(new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc), record.RecordedUtc);
        Assert.True(record.ClosureConfirmed);
    }

    [Fact]
    public void Baseline_reader_reads_new_workspace()
    {
        byte[] written;
        using (Loc.UseForTest(Pseudo))
        {
            var workspace = new WorkspaceState
            {
                Panels = [new PanelState { Id = "left", Tabs = [new TabState { Location = Location.FileSystem("/work"), CustomName = "Notes",
                    SortField = SortField.Modified, SortDescending = true, Filter = "*.txt", ColumnProfile = 1 }] }],
                ActivePanelId = "left",
                Tree = new PanelLayoutNode { PanelId = "left" },
                Window = new WindowPlacement { Width = 1000, Height = 700 },
            };
            written = JsonSerializer.SerializeToUtf8Bytes(workspace, StateJsonContext.Default.WorkspaceState);
        }

        using var file = new MemoryStream(written);
        var read = FileCat.Tests.Baseline.WorkspaceState.Load(file);
        Assert.NotNull(read);
        // The name of the one workspace is a token: both versions look for this word.
        Assert.Equal("Default", read.Name);
        Assert.Equal("left", read.ActivePanelId);
        Assert.Equal("left", read.Tree?.PanelId);
        Assert.Equal(1000, read.Window?.Width);
        var tab = Assert.Single(Assert.Single(read.Panels).Tabs);
        Assert.Equal(("Notes", "*.txt", 1), (tab.CustomName, tab.Filter, tab.ColumnProfile));
        Assert.Equal(FileCat.Tests.Baseline.SortField.Modified, tab.SortField);
        Assert.Equal("/work", tab.Location?.Path);
        Assert.DoesNotContain(Texts(JsonNode.Parse(written)), IsPseudo);
    }

    [Fact]
    public void New_reader_reads_baseline_workspace()
    {
        using var scope = Loc.UseForTest(Pseudo);
        var read = JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(s_records, "workspace.json")), StateJsonContext.Default.WorkspaceState);

        Assert.NotNull(read);
        Assert.Equal("Default", read.Name);
        Assert.Equal(["left", "right"], read.Panels.Select(panel => panel.Id));
        var tab = Assert.Single(read.Panels[0].Tabs);
        Assert.Equal(("Notes", "*.txt", SortField.Modified, true), (tab.CustomName, tab.Filter, tab.SortField, tab.SortDescending));
        Assert.Equal(@"C:\Work", tab.Location?.Path);
        Assert.True(Assert.Single(read.Panels[1].Tabs).ReturnToRoot);
    }

    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonObject fields => fields.SelectMany(field => Texts(field.Value)),
        JsonArray items => items.SelectMany(Texts),
        JsonValue value when value.TryGetValue<string>(out var text) => [text],
        _ => [],
    };
}
