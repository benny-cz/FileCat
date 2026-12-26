using System.Collections.Concurrent;
using System.IO.Compression;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FileCat.App.ViewModels;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// After an archive job the main window refreshes the tabs that show the archive, or the folder it is in, through a link
/// (macOS reaches its temporary folder through /var) without resolving any path on the UI thread: a hung network folder
/// held the window in realpath there (the verification of 50897eb03, finding 1). The places are compared on an I/O lane of
/// their own, one comparison per place at a time: on the one Unix device "/" a hung mount then held a worker of every local
/// listing, read and copy per finished job, until none was left (the review of the final candidate, findings 1 and 2).
/// Each test records every resolution (where it ran) and holds the ones it chooses through the window's resolver.
/// </summary>
public sealed class ArchiveLinkedTabRefreshTests
{
    private static readonly string LaneThread = "FileCat I/O " + MainViewModel.LinkComparisonLane;

    [AvaloniaFact]
    public async Task Tabs_shown_through_a_link_are_compared_on_their_own_lane_and_then_refreshed()
    {
        if (SkipOnWindows()) return;
        using var f = await Fixture.Open();
        var (link, archive, other) = Folders(f);
        var folderTab = f.Vm.Workspace.Panels[0].ActiveTab!;
        var archiveTab = f.Vm.Workspace.Panels[1].ActiveTab!;
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(link));
        await ListingNotesUiTests.Navigate(archiveTab, ZipProvider.ForFile(Path.Combine(link, "set.zip")));
        var otherTab = f.Vm.Workspace.Panels[0].OpenTab(Location.FileSystem(other), activate: false);
        await ListingNotesUiTests.Wait(() => otherTab.Listing.State == ListingState.Complete);
        using var o = Observe(f.Vm);
        var job = Job(archive);
        string held = job.Request.Archive!.ArchivePath;
        Assert.NotEqual(Path.Combine(link, "set.zip"), held);

        // Every resolution waits, as on a hung network folder.
        o.Hold(_ => true);
        f.Vm.RefreshAffected(job);
        Dispatcher.UIThread.RunJobs();
        // No tab was asked to refresh, and the tabs' own device goes on serving their listings and reads.
        Assert.Empty(o.LinkAsked);
        Assert.Empty(o.DirectAsked);
        Assert.False(f.Vm.LinkedRefreshes.IsCompleted);
        var device = f.Services.Providers.For(folderTab.Location!).GetDeviceKey(folderTab.Location!);
        Assert.Equal(1, await f.Services.Io.Run(device, IoPriority.Interactive, _ => 1)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        o.Release();
        await f.Vm.LinkedRefreshes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        // Each place was compared once (the other folder as well: any folder may show the archive's through a link), and
        // every path was resolved on a worker of the lane, never on the UI thread: each place and the archive once per place.
        Assert.Equal([link, Path.Combine(link, "set.zip"), other], o.Comparisons.Select(c => c.Path).Order(StringComparer.Ordinal));
        Assert.All(o.Comparisons, c => Assert.True(c.Thread == LaneThread && c.Worker, $"{c.Path} was compared on {c.Thread}."));
        Assert.Equal(new[] { link, Path.Combine(link, "set.zip"), other, held, held, held }.Order(StringComparer.Ordinal),
            o.Resolutions.Select(r => r.Path).Order(StringComparer.Ordinal));
        o.AssertResolvedOnTheLane();
        // The two tabs that show the archive or its folder were asked to refresh once each; the other folder's tab was not.
        Assert.Equal(1, o.LinkAsked.Count(t => t == folderTab));
        Assert.Equal(1, o.LinkAsked.Count(t => t == archiveTab));
        Assert.DoesNotContain(otherTab, o.LinkAsked);
        await ListingNotesUiTests.Wait(() => !folderTab.Listing.IsRefreshing && !archiveTab.Listing.IsRefreshing);
    }

    [AvaloniaFact]
    public async Task One_hung_place_holds_neither_the_other_places_nor_the_device()
    {
        if (SkipOnWindows()) return;
        using var f = await Fixture.Open();
        var (link, archive, other) = Folders(f);
        var folderTab = f.Vm.Workspace.Panels[0].ActiveTab!;
        var archiveTab = f.Vm.Workspace.Panels[1].ActiveTab!;
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(link));
        await ListingNotesUiTests.Navigate(archiveTab, ZipProvider.ForFile(Path.Combine(link, "set.zip")));
        var otherTab = f.Vm.Workspace.Panels[0].OpenTab(Location.FileSystem(other), activate: false);
        await ListingNotesUiTests.Wait(() => otherTab.Listing.State == ListingState.Complete);
        using var o = Observe(f.Vm);

        // Only the other folder hangs.
        o.Hold(path => path == other);
        f.Vm.RefreshAffected(Job(archive));
        // The places shown through the link are compared and their tabs refreshed while it hangs.
        await ListingNotesUiTests.Wait(() => o.LinkAsked.Contains(folderTab) && o.LinkAsked.Contains(archiveTab));
        Assert.False(f.Vm.LinkedRefreshes.IsCompleted);
        Assert.DoesNotContain(otherTab, o.LinkAsked);
        var device = f.Services.Providers.For(folderTab.Location!).GetDeviceKey(folderTab.Location!);
        Assert.Equal(1, await f.Services.Io.Run(device, IoPriority.Interactive, _ => 1)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        o.Release();
        await f.Vm.LinkedRefreshes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, o.Comparisons.Count);
        Assert.DoesNotContain(otherTab, o.LinkAsked);
        o.AssertResolvedOnTheLane();
        await ListingNotesUiTests.Wait(() => !folderTab.Listing.IsRefreshing && !archiveTab.Listing.IsRefreshing);
    }

    [AvaloniaFact]
    public async Task A_place_is_compared_once_at_a_time_however_many_jobs_finish_meanwhile()
    {
        if (SkipOnWindows()) return;
        using var f = await Fixture.Open();
        var (link, archive, other) = Folders(f);
        string second = Path.Combine(Path.GetDirectoryName(archive)!, "second.zip"), elsewhere = Path.Combine(other, "elsewhere.zip");
        File.Copy(archive, second);
        File.Copy(archive, elsewhere);
        var folderTab = f.Vm.Workspace.Panels[0].ActiveTab!;
        var archiveTab = f.Vm.Workspace.Panels[1].ActiveTab!;
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(link));
        await ListingNotesUiTests.Navigate(archiveTab, ZipProvider.ForFile(Path.Combine(link, "set.zip")));
        // A second tab on the same folder shares its place's comparison.
        var twinTab = f.Vm.Workspace.Panels[1].OpenTab(Location.FileSystem(link), activate: false);
        await ListingNotesUiTests.Wait(() => twinTab.Listing.State == ListingState.Complete);
        using var o = Observe(f.Vm);

        // While the first comparisons hang: a job on an archive in another folder, three on the archive and one on another
        // archive beside it finish.
        o.Hold(_ => true);
        f.Vm.RefreshAffected(Job(elsewhere));
        for (int i = 0; i < 3; i++) f.Vm.RefreshAffected(Job(archive));
        f.Vm.RefreshAffected(Job(second));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(o.LinkAsked);
        o.Release();
        await f.Vm.LinkedRefreshes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        // The folder was compared with the first archive, which it does not show, then once with the two archives that waited
        // for it; the archive tab only with the archive of its own name, once. Each place that showed an archive asked its
        // tabs to refresh once. One comparison per tab and job, as before, made 15 here.
        Assert.Equal(2, o.Comparisons.Count(c => c.Path == link));
        Assert.Equal(1, o.Comparisons.Count(c => c.Path == Path.Combine(link, "set.zip")));
        Assert.Equal(3, o.Comparisons.Count);
        Assert.All(o.Comparisons, c => Assert.True(c.Thread == LaneThread && c.Worker, $"{c.Path} was compared on {c.Thread}."));
        o.AssertResolvedOnTheLane();
        Assert.Equal(1, o.LinkAsked.Count(t => t == folderTab));
        Assert.Equal(1, o.LinkAsked.Count(t => t == twinTab));
        Assert.Equal(1, o.LinkAsked.Count(t => t == archiveTab));
        await ListingNotesUiTests.Wait(() => !folderTab.Listing.IsRefreshing && !twinTab.Listing.IsRefreshing && !archiveTab.Listing.IsRefreshing);
    }

    [AvaloniaFact]
    public async Task A_place_that_shows_an_archive_ends_its_comparisons_and_an_archive_it_compares_never_waits()
    {
        if (SkipOnWindows()) return;
        using var f = await Fixture.Open();
        var (link, archive, other) = Folders(f);
        string second = Path.Combine(Path.GetDirectoryName(archive)!, "second.zip");
        File.Copy(archive, second);
        var folderTab = f.Vm.Workspace.Panels[0].ActiveTab!;
        var otherTab = f.Vm.Workspace.Panels[1].ActiveTab!;
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(link));
        await ListingNotesUiTests.Navigate(otherTab, Location.FileSystem(other));
        using var o = Observe(f.Vm);
        var first = Job(archive);
        var next = Job(second);
        string held = first.Request.Archive!.ArchivePath, waiting = next.Request.Archive!.ArchivePath;

        // While the first comparisons hang, a job on another archive and a second one on the first archive finish.
        o.Hold(_ => true);
        f.Vm.RefreshAffected(first);
        f.Vm.RefreshAffected(next);
        f.Vm.RefreshAffected(Job(archive));
        Dispatcher.UIThread.RunJobs();
        o.Release();
        await f.Vm.LinkedRefreshes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        // The folder shown through the link showed the first archive: its tab was refreshed once, after every one of those
        // jobs, and the archive that waited was not compared there. The other folder, which shows neither, compared the first
        // archive once (a job on an archive it compares adds nothing) and then the one that waited.
        Assert.Equal(1, o.Comparisons.Count(c => c.Path == link));
        Assert.Equal(2, o.Comparisons.Count(c => c.Path == other));
        Assert.Equal(2, o.Resolutions.Count(r => r.Path == held));
        Assert.Equal(1, o.Resolutions.Count(r => r.Path == waiting));
        o.AssertResolvedOnTheLane();
        Assert.Equal(1, o.LinkAsked.Count(t => t == folderTab));
        Assert.DoesNotContain(otherTab, o.LinkAsked);
        await ListingNotesUiTests.Wait(() => !folderTab.Listing.IsRefreshing);
    }

    [AvaloniaFact]
    public async Task A_tab_closed_or_shown_elsewhere_while_its_place_is_compared_is_not_refreshed_and_its_place_not_compared_again()
    {
        if (SkipOnWindows()) return;
        using var f = await Fixture.Open();
        var (link, archive, other) = Folders(f);
        string elsewhere = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Files, "third")).FullName, "elsewhere.zip");
        File.Copy(archive, elsewhere);
        var folderTab = f.Vm.Workspace.Panels[0].ActiveTab!;
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(link));
        // The second panel's first tab shows the other folder, and a tab opened beside it the archive.
        await ListingNotesUiTests.Navigate(f.Vm.Workspace.Panels[1].ActiveTab!, Location.FileSystem(other));
        var archiveTab = f.Vm.Workspace.Panels[1].OpenTab(ZipProvider.ForFile(Path.Combine(link, "set.zip")));
        await ListingNotesUiTests.Wait(() => archiveTab.Listing.State == ListingState.Complete);
        using var o = Observe(f.Vm);

        o.Hold(_ => true);
        // A job on an archive in a folder no tab shows, then one on the archive: the folders' comparisons of the first archive
        // hang and the second archive waits for them.
        f.Vm.RefreshAffected(Job(elsewhere));
        f.Vm.RefreshAffected(Job(archive));
        Dispatcher.UIThread.RunJobs();
        // Meanwhile the folder's tab moves to the other folder and the archive's tab is closed.
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(other));
        f.Vm.Workspace.Panels[1].CloseTab(archiveTab);
        Assert.DoesNotContain(archiveTab, f.Vm.Workspace.Panels[1].Tabs);
        o.Release();
        await f.Vm.LinkedRefreshes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        // The archive's place showed it, and the folder shown through the link would have, but no tab shows either any more:
        // nothing was asked to refresh, and the folder was not compared again for the archive that waited. The other folder,
        // which tabs still show, was.
        Assert.Equal(1, o.Comparisons.Count(c => c.Path == link));
        Assert.Equal(1, o.Comparisons.Count(c => c.Path == Path.Combine(link, "set.zip")));
        Assert.Equal(2, o.Comparisons.Count(c => c.Path == other));
        Assert.Empty(o.LinkAsked);
        Assert.Equal(Location.FileSystem(other), folderTab.Location);
    }

    [AvaloniaFact]
    public async Task A_tab_shown_elsewhere_while_its_place_is_found_to_show_the_archive_is_not_refreshed()
    {
        if (SkipOnWindows()) return;
        using var f = await Fixture.Open();
        var (link, archive, other) = Folders(f);
        var folderTab = f.Vm.Workspace.Panels[0].ActiveTab!;
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(link));
        await ListingNotesUiTests.Navigate(f.Vm.Workspace.Panels[1].ActiveTab!, Location.FileSystem(other));
        using var o = Observe(f.Vm);

        // While the comparison that finds the folder shown through the link to show the archive's folder hangs, the tab
        // that showed it moves to the other folder.
        o.Hold(_ => true);
        f.Vm.RefreshAffected(Job(archive));
        Dispatcher.UIThread.RunJobs();
        await ListingNotesUiTests.Navigate(folderTab, Location.FileSystem(other));
        o.Release();
        await f.Vm.LinkedRefreshes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        // The folder was compared once and showed the archive, but no tab shows it any more: none was asked to refresh, the
        // moved tab, which a refresh of the tabs as they were when the job finished would have reached, included.
        Assert.Equal(1, o.Comparisons.Count(c => c.Path == link));
        Assert.Empty(o.LinkAsked);
        Assert.Equal(Location.FileSystem(other), folderTab.Location);
    }

    [AvaloniaFact]
    public async Task A_tab_inside_an_archive_in_an_archive_is_refreshed_after_a_job_on_the_outer_archive()
    {
        using var f = await Fixture.Open();
        string folder = Directory.CreateDirectory(Path.Combine(f.Files, "nest")).FullName;
        string outer = Path.Combine(folder, "outer.zip"), unrelated = Path.Combine(folder, "unrelated.zip");
        using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create))
        {
            using var inner = new MemoryStream();
            using (var innerZip = new ZipArchive(inner, ZipArchiveMode.Create, leaveOpen: true))
                using (var writer = new StreamWriter(innerZip.CreateEntry("member.txt").Open())) writer.Write("member");
            using var entry = zip.CreateEntry("inner.zip").Open();
            entry.Write(inner.ToArray());
        }
        File.Copy(outer, unrelated);
        var nestedTab = f.Vm.Workspace.Panels[0].ActiveTab!;
        var otherNestedTab = f.Vm.Workspace.Panels[1].ActiveTab!;
        await ListingNotesUiTests.Navigate(nestedTab, new Location(Schemes.Zip, string.Empty, ZipProvider.ForFile(outer).WithPath("inner.zip")));
        await ListingNotesUiTests.Navigate(otherNestedTab, new Location(Schemes.Zip, string.Empty, ZipProvider.ForFile(unrelated).WithPath("inner.zip")));
        using var o = Observe(f.Vm);

        f.Vm.RefreshAffected(Job(outer));
        Dispatcher.UIThread.RunJobs();
        await f.Vm.LinkedRefreshes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        // The tab inside the rebuilt archive's inner archive was asked to refresh once, as spelled or, where the job holds the
        // archive's folder resolved and the tab does not (macOS through /var), through the comparison; the tab inside an
        // archive of another name was not.
        Assert.Equal(1, o.DirectAsked.Count(t => t == nestedTab) + o.LinkAsked.Count(t => t == nestedTab));
        Assert.DoesNotContain(otherNestedTab, o.DirectAsked);
        Assert.DoesNotContain(otherNestedTab, o.LinkAsked);
        o.AssertResolvedOnTheLane();
        await ListingNotesUiTests.Wait(() => !nestedTab.Listing.IsRefreshing);
    }

    [Fact]
    public void The_comparisons_lane_is_no_drive_the_window_reports()
    {
        Assert.Null(MainViewModel.DeviceHealthText(MainViewModel.LinkComparisonLane, DeviceHealth.NotResponding));
        Assert.Null(MainViewModel.DeviceHealthText(MainViewModel.LinkComparisonLane, DeviceHealth.Responsive));
        Assert.Equal("/ is not responding. Other drives keep working; its operations continue when it responds again.",
            MainViewModel.DeviceHealthText("/", DeviceHealth.NotResponding));
        Assert.Equal("/ responds again.", MainViewModel.DeviceHealthText("/", DeviceHealth.Responsive));
    }

    private static bool SkipOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return false;
        Assert.Skip("Windows compares the paths as given and resolves no link.");
        return true;
    }

    // A folder shown through a link to the real folder that holds set.zip, and another folder.
    private static (string Link, string Archive, string Other) Folders(Fixture f)
    {
        string real = Directory.CreateDirectory(Path.Combine(f.Files, "real")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(f.Files, "other")).FullName;
        string link = Path.Combine(f.Files, "link");
        Directory.CreateSymbolicLink(link, real);
        string archive = Path.Combine(real, "set.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("member.txt").Open())) writer.Write("member");
        return (link, archive, other);
    }

    // The job holds the archive with its folder resolved, as JobManager records a native archive job on Unix.
    private static Job Job(string archive) => new(new JobRequest
    {
        Kind = JobKind.ArchiveUpdate,
        Archive = new ArchivePlan(ArchiveLocalPath.ResolveParent(archive), null, [], Profile: ZipProvider.WorkerProfile),
    }, LocalizedText.Rendered($"Update \"{Path.GetFileName(archive)}\""), "local", [], []);

    // What the window's comparisons did: the comparisons started (where, and on which thread), every resolution (where it
    // ran), and the tabs asked to refresh through a comparison or as spelled. Resolutions the test holds wait for Release.
    private static Observed Observe(MainViewModel vm)
    {
        var o = new Observed();
        vm.LinkComparisonStarted += path => o.Comparisons.Enqueue((path, Thread.CurrentThread.Name, DeviceIoScheduler.IsDeviceWorker));
        vm.LinkRefreshAsked += o.LinkAsked.Add;
        vm.DirectRefreshAsked += o.DirectAsked.Add;
        var resolve = vm.LinkResolver;
        vm.LinkResolver = (path, folder) =>
        {
            o.Resolutions.Enqueue((path, Thread.CurrentThread.Name, DeviceIoScheduler.IsDeviceWorker, Dispatcher.UIThread.CheckAccess()));
            if (o.Holds(path)) o.Gate.Wait(TimeSpan.FromSeconds(60));
            return resolve(path, folder);
        };
        return o;
    }

    private sealed class Observed : IDisposable
    {
        public readonly ConcurrentQueue<(string Path, string? Thread, bool Worker)> Comparisons = new();
        public readonly ConcurrentQueue<(string Path, string? Thread, bool Worker, bool Ui)> Resolutions = new();
        public readonly List<TabViewModel> LinkAsked = [], DirectAsked = [];
        public readonly ManualResetEventSlim Gate = new(initialState: true);
        public volatile Func<string, bool> Holds = _ => false;

        // Holds the resolutions of the paths chosen until Release. A held lane worker is quarantined after the scheduler's
        // hang threshold and replaced, and its replacement holds at the same gate, so no comparison ends early however
        // long the test takes.
        public void Hold(Func<string, bool> holds) { Gate.Reset(); Holds = holds; }
        public void Release() => Gate.Set();

        public void AssertResolvedOnTheLane() => Assert.All(Resolutions, r =>
            Assert.True(r.Thread == LaneThread && r.Worker && !r.Ui, $"{r.Path} was resolved on {r.Thread ?? "an unnamed thread"}."));

        // The lane's workers are never left waiting.
        public void Dispose() => Gate.Set();
    }
}
