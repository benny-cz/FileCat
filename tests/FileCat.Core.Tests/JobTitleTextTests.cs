using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Operations;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// The titles of operations: every kind has one, and English says what it said before they became messages.
/// <c>Baseline/job-titles.tsv</c> was written on each system by the code before that change; since then only its quotation
/// marks around names and "the Trash" were changed by hand (rules E-01 and E-04 of
/// <c>docs/design/localization/CONVERSION_RULES.md</c>).
/// </summary>
public sealed class JobTitleTextTests : IDisposable
{
    private static readonly BaselineFile s_baseline = new("FileCat.Core.Tests", "job-titles.tsv");
    private static readonly Location s_source = Location.FileSystem("/fixture/source"), s_destination = Location.FileSystem("/fixture/destination");
    private static readonly ItemRef[] s_one = Items("report.txt"), s_many = Items("a.txt", "b.txt", "c.txt");

    private readonly TempDir _dir = new();
    private readonly JobManager _jobs;

    public JobTitleTextTests() => _jobs = new JobManager(new PortableFileOperations(), new ProviderRegistry(), Path.Combine(_dir.Path, "journal"));

    public void Dispose() => _dir.Dispose();

    private static ItemRef[] Items(params string[] names) => [.. names.Select(name => new ItemRef(s_source, name, EntryKind.File))];

    private string Title(JobRequest request) => _jobs.Describe(request).Title;

    /// <summary>
    /// The requests whose titles are compared: for every kind one item and several, and one more for every further branch of
    /// <c>JobManager.Describe</c> that words the title in another way.
    /// </summary>
    private static IEnumerable<(string Key, JobRequest Request)> JobTitleCases()
    {
        foreach (var kind in Enum.GetValues<JobKind>())
        {
            yield return ($"{kind}-one", Request(kind, s_one));
            yield return ($"{kind}-many", Request(kind, s_many));
        }
        foreach (var action in Enum.GetValues<StorageAction>())
            foreach (var scope in Enum.GetValues<StorageScope>())
                yield return ($"StorageTransform-{action}-{scope}", Request(JobKind.StorageTransform, s_one, storage: new(action, scope, Guid.Empty)));
        foreach (var link in Enum.GetValues<LinkKind>())
        {
            yield return ($"CreateLink-{link}-one", Request(JobKind.CreateLink, s_one, link: new LinkOptions(link)));
            yield return ($"CreateLink-{link}-many", Request(JobKind.CreateLink, s_many, link: new LinkOptions(link)));
        }
        var time = new DateTime(2026, 7, 14, 12, 0, 0, DateTimeKind.Utc);
        (string Name, AttributeChangeSet Change)[] changes =
        [
            ("attributes", new(FileAttributes.Hidden, 0, null, null, false)), ("attributesAndTimes", new(FileAttributes.Hidden, 0, time, null, false)),
            ("fileTimes", new(0, 0, time, time, false)), ("modifiedTime", new(0, 0, time, null, false)), ("creationTime", new(0, 0, null, time, false)),
        ];
        foreach (var (name, change) in changes)
        {
            yield return ($"Attributes-{name}-one", Request(JobKind.Attributes, s_one, attributes: change));
            yield return ($"Attributes-{name}-many", Request(JobKind.Attributes, s_many, attributes: change));
        }
        yield return ("Rename-newNames", Request(JobKind.Rename, s_one, newNames: ["new.txt"]));
        yield return ("Elevated-plan", Request(JobKind.Elevated, s_one, elevation: new ElevationPlan { Title = "Copy as administrator" }));
        yield return ("Copy-description", Request(JobKind.Copy, s_many, description: "Synchronize: copy new items"));
    }

    private static JobRequest Request(JobKind kind, ItemRef[] sources, StorageTransformRequest? storage = null, LinkOptions? link = null,
        AttributeChangeSet? attributes = null, string[]? newNames = null, ElevationPlan? elevation = null, string? description = null) => new()
    {
        Kind = kind,
        Sources = sources,
        Destination = s_destination,
        NewName = "new.txt",
        NewNames = newNames ?? (kind == JobKind.Rename && sources.Length > 1 ? [.. sources.Select(item => "new " + item.Name)] : null),
        Description = description is null ? null : LocalizedText.Rendered(description),
        StorageTransform = kind == JobKind.StorageTransform ? storage ?? new(StorageAction.Compress, StorageScope.SelectedItems, Guid.Empty) : null,
        Link = link,
        Attributes = attributes,
        Elevation = elevation,
        UndoPlan = kind == JobKind.Undo
            ? new UndoPlan(Guid.Empty, LocalizedText.Rendered("Copy 3 items"), [new UndoStep(UndoKind.RemoveCreatedFile, "/fixture/destination/a.txt", "", 0, 0)], [], 0)
            : null,
        Archive = kind == JobKind.ArchiveUpdate ? new ArchivePlan("/fixture/source/archive.zip", null, []) : null,
        Registry = kind == JobKind.Registry ? new RegistryChange(RegistryAction.DeleteValue, new Location(Schemes.Registry, "HKCU"), "Value") : null,
    };

    public static TheoryData<JobKind> Kinds => [.. Enum.GetValues<JobKind>()];

    [Theory, MemberData(nameof(Kinds))]
    public void Each_job_kind_has_a_title_for_one_item_and_for_several(JobKind kind)
    {
        Assert.False(string.IsNullOrWhiteSpace(Title(Request(kind, s_one))));
        Assert.False(string.IsNullOrWhiteSpace(Title(Request(kind, s_many))));
    }

    /// <summary>A title calls the bin what its system calls it, whichever system this test runs on.</summary>
    [Theory]
    [InlineData(BinKind.RecycleBin, "Move “report.txt” to the Recycle Bin", "Move 3 items to the Recycle Bin")]
    [InlineData(BinKind.MacTrash, "Move “report.txt” to the Trash", "Move 3 items to the Trash")]
    [InlineData(BinKind.Trash, "Move “report.txt” to the Trash", "Move 3 items to the Trash")]
    public void Bin_wording_follows_BinKind(BinKind bin, string one, string several)
    {
        Assert.Equal((one, several), (JobTitlesMsg.RecycleItem(bin, "report.txt"), JobTitlesMsg.RecycleItems(bin, 3)));
        if (bin == RecycleText.Kind) Assert.Equal((one, several), (Title(Request(JobKind.Recycle, s_one)), Title(Request(JobKind.Recycle, s_many))));
    }

    [Fact]
    public void English_titles_equal_the_baseline_but_for_the_listed_changes()
    {
        if (BaselineFile.IsWritten)
        {
            s_baseline.Write(JobTitleCases().Select(one => new[] { one.Key, BaselineFile.ThisSystem, Title(one.Request) }), systemColumn: 1);
            return;
        }

        var before = s_baseline.Read().Where(cells => cells[1] == BaselineFile.ThisSystem).ToDictionary(cells => cells[0], cells => cells[2], StringComparer.Ordinal);
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), JobTitleCases().Select(one => one.Key).Order(StringComparer.Ordinal));
        foreach (var (key, request) in JobTitleCases()) Assert.Equal((key, before[key]), (key, Title(request)));
    }
}
