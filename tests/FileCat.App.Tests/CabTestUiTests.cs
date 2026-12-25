using System.IO.Compression;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.HiddenData;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class CabTestUiTests
{
    [AvaloniaFact]
    public async Task A_mixed_selection_submits_one_job_per_format()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string cabinet = Path.Combine(f.Files, "Mszip.cab");
        string zip = Path.Combine(f.Files, "sample.zip");
        _ = ListingNotesUiTests.CopyFixture(f, "Mszip");
        WriteZip(zip, "text.txt", "sample text"u8.ToArray());
        var tab = f.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FindStoreIndex("Mszip.cab") >= 0 && tab.Listing.FindStoreIndex("sample.zip") >= 0);
        tab.Listing.MarkNames(["Mszip.cab", "sample.zip"], true);
        await f.Vm.ExecuteAsync(CommandIds.TestArchive);
        await ListingNotesUiTests.Wait(() => f.Services.Jobs.Jobs.Count == 2 && f.Services.Jobs.Jobs.All(job => job.State.IsFinished()));
        var jobs = f.Services.Jobs.Jobs;
        var cabinetJob = Assert.Single(jobs, job => job.Request.ArchiveTestProviderScheme == Schemes.Archive);
        var zipJob = Assert.Single(jobs, job => job.Request.ArchiveTestProviderScheme is null);
        Assert.Equal(cabinet, Assert.Single(cabinetJob.Request.Sources).FileSystemPath);
        Assert.Equal(zip, Assert.Single(zipJob.Request.Sources).FileSystemPath);
        Assert.Equal(JobState.Completed, cabinetJob.State);
        Assert.Equal(JobState.Completed, zipJob.State);
        Assert.Equal("1 member intact", zipJob.Summary);
    }

    [AvaloniaFact]
    public async Task An_open_cabinet_with_a_different_suffix_keeps_its_tester()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var named = ListingNotesUiTests.CopyFixture(f, "Mszip");
        string renamed = Path.Combine(f.Files, "cabinet.bin");
        File.Move(named.Container!.Path, renamed);
        await ListingNotesUiTests.Navigate(f.Vm.ActiveTab!, ArchiveProvider.ForFile(renamed, ArchiveKind.Cab));
        await f.Vm.ExecuteAsync(CommandIds.TestArchive);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await ListingNotesUiTests.Wait(() => job.State.IsFinished());
        Assert.Equal(Schemes.Archive, job.Request.ArchiveTestProviderScheme);
        Assert.Equal(renamed, Assert.Single(job.Request.Sources).FileSystemPath);
        Assert.Equal(JobState.Completed, job.State);
        await ListingNotesUiTests.Wait(() => f.Vm.Notification?.Contains(job.Summary, StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task A_nested_cabinet_receives_the_copy_first_notice()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = Path.Combine(f.Files, "outer.zip");
        byte[] cabinet = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Build();
        WriteZip(path, "nested.cab", cabinet);
        var zip = ZipProvider.ForFile(path);
        await ListingNotesUiTests.Navigate(f.Vm.ActiveTab!, new(Schemes.Archive, "", zip.WithPath("nested.cab"), nameof(ArchiveKind.Cab)));
        await f.Vm.ExecuteAsync(CommandIds.TestArchive);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Equal(CabUiText.Text("CAB-T-14"), f.Vm.Notification);
    }

    [AvaloniaFact]
    public async Task Testing_selected_cabinets_submits_one_job_and_shows_its_result()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string cabinet = Path.Combine(f.Files, "Mszip.cab");
        _ = ListingNotesUiTests.CopyFixture(f, "Mszip");
        var tab = f.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FindStoreIndex("Mszip.cab") >= 0);
        tab.Listing.MarkNames(["Mszip.cab"], true);
        await f.Vm.ExecuteAsync(CommandIds.TestArchive);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await ListingNotesUiTests.Wait(() => job.State.IsFinished());
        Assert.Equal(JobKind.ArchiveTest, job.Kind);
        Assert.Equal(Schemes.Archive, job.Request.ArchiveTestProviderScheme);
        Assert.Equal(cabinet, Assert.Single(job.Request.Sources).FileSystemPath);
        Assert.Equal(JobState.Completed, job.State);
        // CAB-T-20 for the nine files of M:Mszip: its first portion only, as no other is above zero.
        string summary = CabUiText.Text("CAB-T-20").Split(", ")[0].Replace("{n}", "9", StringComparison.Ordinal);
        Assert.Equal("9 files passed", summary);
        Assert.Equal(summary, job.Summary);
        await ListingNotesUiTests.Wait(() => f.Vm.Notification?.Contains(summary, StringComparison.Ordinal) == true);
        Assert.Equal($"{job.Title}: {summary}.", f.Vm.Notification);
    }

    [AvaloniaFact]
    public async Task A_control_character_in_a_report_line_is_shown_as_an_escape()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        // B:unsafe-names, its file with the byte 01 in its name alone in a CAB folder whose block has a wrong checksum.
        string control = "ctl" + (char)1 + ".txt", escaped = "ctl" + (char)92 + "u0001.txt";
        var builder = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([7]))
            .AddFolder(0, CabTestBuilder.Block.Stored([8]).Checksum(1));
        foreach (string name in new[] { @"\abs.txt", @"..\escape.txt", @"C:\abs.txt", "a.txt:stream", "CON", "dot.", "space ", "safe.txt" })
            builder.AddFile(name, 0, 0, 1);
        File.WriteAllBytes(Path.Combine(f.Files, "control.cab"), builder.AddFile(control, 1, 0, 1).Build());
        var tab = f.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FindStoreIndex("control.cab") >= 0);
        tab.Listing.MarkNames(["control.cab"], true);
        await f.Vm.ExecuteAsync(CommandIds.TestArchive);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await ListingNotesUiTests.Wait(() => job.State.IsFinished());

        // Core composed CAB-T-03 with the escape (UI_TEXT.md §1); the member keeps its raw name.
        string detail = CabUiText.Fill("CAB-E-DATA", [new("block", 1), new("folder", 2)]);
        string line = CabUiText.Fill("CAB-T-03", [new("name", escaped), new("detail", detail)]);
        var issue = Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Error);
        Assert.Equal(line, issue.Message);
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // The issue list draws and speaks the same complete escape, and never the control character.
        var center = f.Vm.Operations;
        center.IsOpen = true;
        await ListingNotesUiTests.Wait(() => center.Jobs.Count == 1);
        center.Selected = center.Jobs[0];
        await ListingNotesUiTests.Wait(() => center.SelectedIssues.Count == job.IssueCount);
        var shown = Assert.Single(center.SelectedIssues, item => item.Severity == IssueSeverity.Error);
        f.Window.UpdateLayout();
        var list = f.Window.GetVisualDescendants().OfType<ListBox>().Single(box => ReferenceEquals(box.ItemsSource, center.SelectedIssues));
        list.ScrollIntoView(shown);
        f.Window.UpdateLayout();
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().Single(item => ReferenceEquals(item.DataContext, shown));
        string drawn = string.Join("\n", row.GetVisualDescendants().OfType<TextBlock>().Select(DrawnText));
        string spoken = AutomationProperties.GetName(row) ?? "";
        Assert.Contains(line, drawn, StringComparison.Ordinal);
        Assert.Contains(line, spoken, StringComparison.Ordinal);
        Assert.DoesNotContain((char)1, drawn);
        Assert.DoesNotContain((char)1, spoken);
    }

    [AvaloniaFact]
    public async Task A_mixed_selection_gives_one_job_for_ZIPs_and_one_for_cabinets()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string[] cabinets = [ListingNotesUiTests.CopyFixture(f, "Mszip").Container!.Path, Path.Combine(f.Files, "copy.cab")];
        File.Copy(cabinets[0], cabinets[1]);
        string[] zips = [Path.Combine(f.Files, "one.zip"), Path.Combine(f.Files, "two.zip")];
        WriteZip(zips[0], "one.txt", "one"u8.ToArray());
        WriteZip(zips[1], "two.txt", "two"u8.ToArray());
        // Two cabinets, two ZIPs and a file that is neither, all marked.
        string[] marked = [.. cabinets.Concat(zips).Select(path => Path.GetFileName(path)), "a.txt"];
        var tab = f.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => marked.All(name => tab.Listing.FindStoreIndex(name) >= 0));
        tab.Listing.MarkNames(marked, true);
        await f.Vm.ExecuteAsync(CommandIds.TestArchive);
        Assert.Equal(2, f.Services.Jobs.Jobs.Count);
        await CabUi.Wait(() => f.Services.Jobs.Jobs.All(job => job.State.IsFinished()),
            () => string.Join(" | ", f.Services.Jobs.Jobs.Select(CabUi.Describe)));
        var jobs = f.Services.Jobs.Jobs;
        Assert.All(jobs, job => Assert.Equal(JobKind.ArchiveTest, job.Kind));
        var cabinetJob = Assert.Single(jobs, job => job.Request.ArchiveTestProviderScheme == Schemes.Archive);
        var zipJob = Assert.Single(jobs, job => job.Request.ArchiveTestProviderScheme is null);
        string[] cabinetSources = cabinetJob.Request.Sources.Select(item => item.FileSystemPath!).ToArray();
        string[] zipSources = zipJob.Request.Sources.Select(item => item.FileSystemPath!).ToArray();
        // Each job has the sources of its format, and no source is in both.
        Assert.Equal(cabinets.Order(StringComparer.Ordinal), cabinetSources.Order(StringComparer.Ordinal));
        Assert.Equal(zips.Order(StringComparer.Ordinal), zipSources.Order(StringComparer.Ordinal));
        Assert.Empty(cabinetSources.Intersect(zipSources, StringComparer.Ordinal));
        Assert.Equal(JobState.Completed, cabinetJob.State);
        Assert.Equal(JobState.Completed, zipJob.State);
        // CAB-T-20 for the 18 files of the two cabinets: its first portion only, as no other is above zero.
        Assert.Equal(CabUiText.Text("CAB-T-20").Split(", ")[0].Replace("{n}", "18", StringComparison.Ordinal), cabinetJob.Summary);
    }

    [AvaloniaFact]
    public async Task Inside_a_cabinet_the_command_tests_that_cabinet()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var cabinet = ListingNotesUiTests.CopyFixture(f, "Mszip");
        var tab = f.Vm.ActiveTab!;
        // Inside a folder of the cabinet, with a member under the cursor and another marked.
        await ListingNotesUiTests.Navigate(tab, cabinet.WithPath("bin"));
        tab.Listing.MarkNames(["random.bin"], true);
        Assert.True(tab.Listing.FocusName("code.bin"));
        Assert.Equal(cabinet.Container!.Path, Assert.Single((await TestHere()).Request.Sources).FileSystemPath);

        // The same cabinet under the name "x.bin", opened by its signature (Ctrl+PgDn).
        string renamed = Path.Combine(f.Files, "x.bin");
        File.Copy(cabinet.Container.Path, renamed);
        await ListingNotesUiTests.Navigate(tab, Location.FileSystem(f.Files));
        var opened = await CabBrowsingUiTests.OpenBySignature(f, tab, "x.bin");
        Assert.Equal(nameof(ArchiveKind.Cab), opened.Session);
        Assert.Equal(renamed, Assert.Single((await TestHere()).Request.Sources).FileSystemPath);

        async Task<Job> TestHere()
        {
            int before = f.Services.Jobs.Jobs.Count;
            await f.Vm.ExecuteAsync(CommandIds.TestArchive);
            Assert.Equal(before + 1, f.Services.Jobs.Jobs.Count);
            var job = f.Services.Jobs.Jobs.Last();
            await CabUi.Wait(() => job.State.IsFinished(), () => CabUi.Describe(job));
            Assert.Equal(JobKind.ArchiveTest, job.Kind);
            Assert.Equal(Schemes.Archive, job.Request.ArchiveTestProviderScheme);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(CabUiText.Text("CAB-T-20").Split(", ")[0].Replace("{n}", "9", StringComparison.Ordinal), job.Summary);
            return job;
        }
    }

    [AvaloniaFact]
    public async Task Inside_a_nested_cabinet_the_notice_is_CAB_T_14()
    {
        // A nested archive is read through a private spool, which an ordinary FileCat has.
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string zip = Path.Combine(f.Files, "outer.zip");
        WriteZip(zip, "Mszip.cab", File.ReadAllBytes(Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests",
            "TestData", "Archives", "FileCat.Cab.Mszip.cab")));
        var tab = f.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, ZipProvider.ForFile(zip));
        Assert.True(tab.Listing.FocusName("Mszip.cab"));
        await f.Vm.ExecuteAsync(CommandIds.Enter);
        var member = ZipProvider.ForFile(zip).WithPath("Mszip.cab");
        await CabUi.Wait(() => tab.Location is { Scheme: Schemes.Archive, Path.Length: 0 } inside && inside.Container == member &&
            tab.Listing.State == FileCat.Core.Listing.ListingState.Complete, () => $"{tab.Location} {tab.Listing.State} {tab.Banner}");
        var nested = tab.Location!;
        // At the cabinet's root and inside one of its folders, whatever is under the cursor.
        foreach (string folder in new[] { "", "bin" })
        {
            if (folder.Length > 0) await ListingNotesUiTests.Navigate(tab, nested.WithPath(folder));
            Assert.True(tab.Listing.FocusName(folder.Length == 0 ? "small.txt" : "code.bin"));
            f.Vm.ClearNotification();
            await f.Vm.ExecuteAsync(CommandIds.TestArchive);
            Assert.Empty(f.Services.Jobs.Jobs);
            Assert.Equal(CabUiText.Text("CAB-T-14"), f.Vm.Notification);
        }
    }

    [AvaloniaFact]
    public async Task With_nothing_testable_selected_the_notice_is_CAB_T_10()
    {
        using var f = await Fixture.Open();
        await f.Vm.ExecuteAsync(CommandIds.TestArchive);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Equal(CabUiText.Text("CAB-T-10"), f.Vm.Notification);
    }

    private static string DrawnText(TextBlock block) => block.Inlines is { Count: > 0 } inlines
        ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";

    private static void WriteZip(string path, string name, byte[] bytes)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(bytes);
    }

    [Fact]
    public void Only_a_cabinet_in_an_archive_or_a_host_listing_counts_as_nested()
    {
        // CAB-T-14 is for a cabinet inside an archive or a program's host listing; a cabinet on a remote panel, a
        // device or in the Recycle Bin is in no other file and gets CAB-T-10 (CABE EF-02).
        var tester = new CabinetsByName();
        var host = new Location(Schemes.Archive, "", Location.FileSystem(Path.Combine(Path.GetTempPath(), "host.exe")),
            nameof(ArchiveKind.EmbeddedCabinets));
        var zip = new Location(Schemes.Zip, "dir", Location.FileSystem(Path.Combine(Path.GetTempPath(), "outer.zip")));
        Assert.True(MainViewModel.IsNestedCabinet(new ItemRef(host, "RCDATA-CABINET-1033.cab", EntryKind.File), tester));
        Assert.True(MainViewModel.IsNestedCabinet(new ItemRef(zip, "inner.cab", EntryKind.File), tester));
        foreach (string scheme in new[] { Schemes.Sftp, Schemes.Ftp, Schemes.Mtp, Schemes.RecycleBin, Schemes.Recovery })
            Assert.False(MainViewModel.IsNestedCabinet(new ItemRef(new Location(scheme, "/x"), "driver.cab", EntryKind.File), tester), scheme);
        Assert.False(MainViewModel.IsNestedCabinet(new ItemRef(zip, "notes.txt", EntryKind.File), tester));
        Assert.False(MainViewModel.IsNestedCabinet(new ItemRef(zip, "folder.cab", EntryKind.Directory), tester));
        Assert.False(MainViewModel.IsNestedCabinet(new ItemRef(Location.FileSystem(Path.GetTempPath()), "a.cab", EntryKind.File), tester));
        Assert.False(MainViewModel.IsNestedCabinet(new ItemRef(zip, "inner.cab", EntryKind.File), null));
        // A stream named x.cab is in a file's hidden data: inside another file (CABS question 5).
        var stream = new ItemRef(HiddenDataProvider.Of(Path.Combine(Path.GetTempPath(), "notes.txt")), "x.cab", EntryKind.File);
        Assert.True(MainViewModel.IsNestedCabinet(stream, tester));
    }

    [Fact]
    public void Test_sorts_a_selection_by_where_its_cabinets_are()
    {
        // CABS V-04: the classification TestArchives runs on a selection. A cabinet without a file-system path that is in
        // no other file (a remote panel) leaves nothing to test and no nested cabinet: CAB-T-10. One in a file's hidden
        // data, or in an archive, makes the empty result CAB-T-14. A cabinet with a file-system path is tested, a folder
        // never is.
        var tester = new CabinetsByName();
        var remote = new ItemRef(new Location(Schemes.Sftp, "/x"), "driver.cab", EntryKind.File);
        var (zips, cabinets, nested) = MainViewModel.TestSelection([remote], tester, null);
        Assert.Empty(zips);
        Assert.Empty(cabinets);
        Assert.False(nested);
        var stream = new ItemRef(HiddenDataProvider.Of(Path.Combine(Path.GetTempPath(), "notes.txt")), "x.cab", EntryKind.File);
        (_, cabinets, nested) = MainViewModel.TestSelection([remote, stream], tester, null);
        Assert.Empty(cabinets);
        Assert.True(nested);
        var local = ItemRef.ForFileSystemPath(Path.Combine(Path.GetTempPath(), "a.cab"), EntryKind.File);
        var folder = ItemRef.ForFileSystemPath(Path.Combine(Path.GetTempPath(), "b.cab"), EntryKind.Directory);
        (_, cabinets, nested) = MainViewModel.TestSelection([local, folder, remote], tester, null);
        Assert.Equal([local.Name], cabinets.Select(item => item.Name));
        Assert.False(nested);
    }

    private sealed class CabinetsByName : IArchiveTester
    {
        public bool CanTest(string path) => path.EndsWith(".cab", StringComparison.OrdinalIgnoreCase);
        public ArchiveTestReport Test(string path, IProgress<long>? progress, CancellationToken ct) =>
            throw new NotSupportedException("Only the classification is tested.");
    }
}

public sealed class CabCommandTextTests
{
    [Fact]
    public void Enter_describes_embedded_cabinets_and_has_its_search_words()
    {
        var enter = CommandRegistry.CreateDefault().Get(CommandIds.Enter)!;
        Assert.Equal(CabUiText.Text("CAB-C-03"), enter.Description);
        Assert.Equal(new[] { "open as archive", "look inside", "cabinet", "installer", "msi", "exe" },
            Loc.Keywords(enter.Keywords));
    }

    [Fact]
    public void Enter_is_described_and_found_by_its_keywords()
    {
        var registry = CommandRegistry.CreateDefault();
        var enter = registry.Get(CommandIds.Enter)!;
        Assert.Equal(CabUiText.Text("CAB-C-03"), enter.Description);
        string[] keywords = CabUiText.Text("CAB-C-06").Split(';');
        Assert.Equal(6, keywords.Length);
        Assert.Equal(keywords, Loc.Keywords(enter.Keywords));
        // Each keyword finds the command in the command search.
        var entries = registry.All.Select(command =>
            new CommandSearch.Entry(command.Id, command.Title, command.Category.DisplayName(), "", null, Loc.Keywords(command.Keywords))).ToArray();
        foreach (string keyword in keywords)
            Assert.Contains(CommandSearch.Rank(keyword, entries, []), match => match.Id == enter.Id);
    }

    [Fact]
    public void Test_archive_integrity_is_described_and_found_by_its_keywords()
    {
        var registry = CommandRegistry.CreateDefault();
        var test = registry.Get(CommandIds.TestArchive)!;
        Assert.Equal(CabUiText.Text("CAB-C-01"), test.Description);
        Assert.Equal(new[] { "verify archive", "integrity", "check archive", "test cab", "test zip" }, Loc.Keywords(test.Keywords));
        var entries = registry.All.Select(command => new CommandSearch.Entry(command.Id, command.Title, command.Category.DisplayName(), "", null, Loc.Keywords(command.Keywords))).ToArray();
        Assert.Contains(CommandSearch.Rank("test cab", entries, []), match => match.Id == test.Id);
    }

    [Fact]
    public void Unpack_is_found_by_cab()
    {
        var unpack = CommandRegistry.CreateDefault().Get(CommandIds.Unpack)!;
        Assert.Equal(new[] { "extract", "unzip", "decompress", "unpack archive", "cab" }, Loc.Keywords(unpack.Keywords));
    }

    [Fact]
    public void Pack_is_described_for_every_format_and_found_by_cab()
    {
        var registry = CommandRegistry.CreateDefault();
        var pack = registry.Get(CommandIds.Pack)!;
        Assert.Equal(CabUiText.Text("CAB-C-07"), pack.Description);
        string[] keywords = CabUiText.Text("CAB-C-04").Split(';');
        Assert.Equal(4, keywords.Length);
        Assert.Equal(keywords, Loc.Keywords(pack.Keywords));
        var entries = registry.All.Select(command => new CommandSearch.Entry(command.Id, command.Title, command.Category.DisplayName(), "", null, Loc.Keywords(command.Keywords))).ToArray();
        Assert.Contains(CommandSearch.Rank("cab", entries, []), match => match.Id == pack.Id);
    }
}
