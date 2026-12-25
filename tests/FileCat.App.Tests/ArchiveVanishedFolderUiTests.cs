using System.IO.Compression;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// TESTS.md §2.27 (WP-W8), plan §5.8.4: a tab whose archive folder vanished goes to the nearest folder the archive's complete
/// index still has, with CAB-N-09; every other failure keeps its tab where it is.
/// </summary>
public sealed class ArchiveVanishedFolderUiTests
{
    private static string Vanished(string name) => CabUiText.Fill("CAB-N-09", [new("name", name)]);

    [AvaloniaFact]
    public async Task A_tab_in_a_folder_that_vanished_goes_to_the_nearest_one_with_CAB_N_09()
    {
        var backend = new RebuildingBackend();
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var first = f.Vm.Workspace.Panels[0].ActiveTab!;
        var second = f.Vm.Workspace.Panels[1].ActiveTab!;
        TabViewModel[] tabs = [first, second];
        string path = Path.Combine(f.Files, "b1.cab");
        File.WriteAllBytes(path, CabFixtures.B1().Build());
        backend.Members.AddRange(B1Members);
        var cabinet = ArchiveProvider.ForFile(path, ArchiveKind.Cab);

        // B1: the second tab shows s/. F8 of s/one.txt in the first tab leaves s/ in place: the second tab stays.
        await ListingNotesUiTests.Navigate(second, cabinet.WithPath("s"));
        await ListingNotesUiTests.Navigate(first, cabinet.WithPath("s"));
        await Remove(f, first, "one.txt", "Remove", tabs);
        Assert.Equal(cabinet.WithPath("s"), second.Location);
        Assert.Equal(["two.txt"], Names(second));
        Assert.Null(second.Banner);
        // F8 of the last file of s/: the second tab shows the root, and says why.
        await Remove(f, first, "two.txt", "Remove", tabs);
        await Moved(second, cabinet, "s");
        Assert.Equal(["l", "m"], Names(second));

        // A renamed folder gets the same wording, which is accurate for it too: "m" is no longer in this archive.
        await ListingNotesUiTests.Navigate(second, cabinet.WithPath("m"));
        await ListingNotesUiTests.Navigate(first, cabinet);
        await RenameFolder(f, first, "m", "renamed", tabs);
        await Moved(second, cabinet, "m");
        Assert.Equal(["l", "renamed"], Names(second));

        // A tab taken elsewhere while the nearest folder is looked up stays where it was taken.
        await ListingNotesUiTests.Navigate(second, cabinet.WithPath("l"));
        var elsewhere = Location.FileSystem(f.Files);
        var listed = new List<Location?>();
        bool? lookingUp = null;
        void TakeAway(object? sender, ListingChange change)
        {
            listed.Add(second.Listing.Location);
            if (lookingUp is not null || second.Listing.LastRefreshError is not DirectoryNotFoundException) return;
            lookingUp = Leaving(second);
            // Ahead of the lookup's answer, which the tab handles on the window's thread after this.
            Dispatcher.UIThread.Post(() => second.Navigate(elsewhere), DispatcherPriority.Send);
        }
        second.Listing.Changed += TakeAway;
        try
        {
            File.WriteAllBytes(path, RebuildingBackend.Cabinet(["renamed/one.txt"]));
            second.Listing.Refresh();
            await CabUi.Wait(() => lookingUp is not null && second.Location == elsewhere &&
                second.Listing.State == ListingState.Complete && !Leaving(second), () => Describe(second));
        }
        finally { second.Listing.Changed -= TakeAway; }
        // The lookup ran and answered, and the tab never went to the cabinet's root.
        Assert.True(lookingUp);
        Assert.Equal(elsewhere, second.Location);
        Assert.DoesNotContain(cabinet, listed);
        Assert.NotEqual(Vanished("l"), second.Banner);

        // A replacement whose listing is incomplete (B:table-cut, without l/) names no folder: the normal refresh failure.
        File.WriteAllBytes(path, RebuildingBackend.Cabinet(["l/one.bin", "keep.txt"]));
        await ListingNotesUiTests.Navigate(second, cabinet.WithPath("l"));
        lookingUp = null;
        void Observe(object? sender, ListingChange change)
        {
            if (lookingUp is null && second.Listing.LastRefreshError is DirectoryNotFoundException) lookingUp = Leaving(second);
        }
        second.Listing.Changed += Observe;
        try
        {
            File.WriteAllBytes(path, CabFixtures.TableCut());
            second.Listing.Refresh();
            await CabUi.Wait(() => lookingUp is not null && !Leaving(second), () => Describe(second));
        }
        finally { second.Listing.Changed -= Observe; }
        Assert.True(lookingUp);
        KeptWithFailure(second, cabinet.WithPath("l"), typeof(DirectoryNotFoundException));

        // An archive that disappeared: the normal refresh failure.
        File.WriteAllBytes(path, RebuildingBackend.Cabinet(["l/one.bin", "keep.txt"]));
        await ListingNotesUiTests.Navigate(second, elsewhere);
        await ListingNotesUiTests.Navigate(second, cabinet.WithPath("l"));
        Assert.Null(second.Listing.LastRefreshError);
        f.Services.Archives.Release(path);
        File.Delete(path);
        second.Listing.Refresh();
        await CabUi.Wait(() => second.Listing.State == ListingState.Complete && !second.Listing.IsRefreshing &&
            second.Listing.LastRefreshError is not null, () => Describe(second));
        Assert.False(Leaving(second));
        KeptWithFailure(second, cabinet.WithPath("l"), typeof(FileNotFoundException));

        // The same through the separate ZIP provider.
        string zip = Path.Combine(f.Files, "folders.zip");
        WriteZip(zip, "s/one.txt", "s/two.txt", "keep.txt");
        var root = ZipProvider.ForFile(zip);
        await ListingNotesUiTests.Navigate(second, root.WithPath("s"));
        await ListingNotesUiTests.Navigate(first, root.WithPath("s"));
        await Remove(f, first, "one.txt", "Delete", tabs);
        Assert.Equal(root.WithPath("s"), second.Location);
        Assert.Equal(["two.txt"], Names(second));
        Assert.Null(second.Banner);
        await Remove(f, first, "two.txt", "Delete", tabs);
        await Moved(second, root, "s");
        Assert.Equal(["keep.txt"], Names(second));

        // A folder on disk is handled as before, with its own wording.
        string deeper = Directory.CreateDirectory(Path.Combine(f.Files, "gone", "deeper")).FullName;
        await ListingNotesUiTests.Navigate(second, Location.FileSystem(deeper));
        Directory.Delete(Path.Combine(f.Files, "gone"), recursive: true);
        second.Listing.Refresh();
        await CabUi.Wait(() => second.Location is { IsFileSystem: true } at &&
            string.Equals(Path.TrimEndingDirectorySeparator(at.Path), Path.TrimEndingDirectorySeparator(f.Files), StringComparison.OrdinalIgnoreCase) &&
            second.Listing.State == ListingState.Complete, () => Describe(second));
        Assert.Equal("“deeper” is no longer there: another program deleted or moved it. This is the nearest folder that still exists.",
            second.Banner);
    }

    /// <summary>The members of <c>B1</c> (TESTS.md §3.2).</summary>
    private static readonly string[] B1Members =
        ["m/one.txt", "m/two.txt", "m/three.txt", "l/one.bin", "l/two.bin", "s/one.txt", "s/two.txt"];

    /// <summary>The tab shows <paramref name="root"/>: the nearest folder that still exists, with CAB-N-09 for <paramref name="name"/>.</summary>
    private static async Task Moved(TabViewModel tab, Location root, string name)
    {
        await CabUi.Wait(() => tab.Location == root && tab.Listing.State == ListingState.Complete && tab.Banner == Vanished(name),
            () => Describe(tab));
        Assert.Empty(tab.Listing.Issues);
    }

    /// <summary>The tab stays at <paramref name="location"/> with the listing's own refresh failure, and no CAB-N-09.</summary>
    private static void KeptWithFailure(TabViewModel tab, Location location, Type error)
    {
        Assert.Equal(location, tab.Location);
        Assert.IsType(error, tab.Listing.LastRefreshError);
        Assert.Equal("Refresh failed: " + tab.Listing.LastRefreshError!.Message, tab.Banner);
        Assert.DoesNotContain("is no longer in this archive", tab.Banner, StringComparison.Ordinal);
    }

    /// <summary>Whether the tab is looking up the nearest folder that still exists (its lookup has not answered yet).</summary>
    private static bool Leaving(TabViewModel tab) =>
        (bool)typeof(TabViewModel).GetField("_leaving", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tab)!;

    private static string Describe(TabViewModel tab) =>
        $"{tab.Location} {tab.Listing.State} refreshing={tab.Listing.IsRefreshing} error={tab.Listing.LastRefreshError?.Message} " +
        $"leaving={Leaving(tab)} banner={tab.Banner}";

    private static string[] Names(TabViewModel tab) => Enumerable.Range(0, tab.Listing.VisibleCount).Select(tab.Listing.GetVisible)
        .Where(row => row.Kind != EntryKind.Parent).Select(row => row.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>F8 of <paramref name="name"/> in <paramref name="tab"/>, confirmed with <paramref name="confirm"/>; the job completes.</summary>
    private static async Task Remove(Fixture f, TabViewModel tab, string name, string confirm, TabViewModel[] tabs)
    {
        f.Vm.Workspace.Activate(tab.Panel);
        Assert.True(tab.Listing.FocusName(name));
        if (tab.Location!.Scheme == Schemes.Archive)
            await CabUi.Wait(() => tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).ArchiveRevision is not null);
        int jobs = f.Services.Jobs.Jobs.Count;
        var delete = f.Vm.ExecuteAsync(CommandIds.Delete);
        await CabUi.Wait(() => f.Button(confirm) is not null, () => CabUi.Screen(f));
        f.Click(confirm);
        await f.Complete(delete);
        Assert.Equal(jobs + 1, f.Services.Jobs.Jobs.Count);
        var job = f.Services.Jobs.Jobs.Last();
        await CabUi.Handled(f, job, tabs);
        Assert.Equal(JobState.Completed, job.State);
    }

    /// <summary>F2 of the folder <paramref name="name"/> at the cabinet's root, renamed to <paramref name="to"/>.</summary>
    private static async Task RenameFolder(Fixture f, TabViewModel tab, string name, string to, TabViewModel[] tabs)
    {
        f.Vm.Workspace.Activate(tab.Panel);
        Assert.True(tab.Listing.FocusName(name));
        await CabUi.Wait(() => tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).ArchiveRevision is not null);
        int jobs = f.Services.Jobs.Jobs.Count;
        var rename = f.Vm.ExecuteAsync(CommandIds.Rename);
        TextBox? Editor() => f.Window.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(box => AutomationProperties.GetName(box) == "Rename selected item" && box.IsEffectivelyVisible);
        await CabUi.Wait(() => Editor() is not null, () => CabUi.Screen(f));
        Editor()!.Text = to;
        Editor()!.Focus();
        CabUi.Press(f, Key.Enter, PhysicalKey.Enter);
        // A folder is renamed only after its own question.
        await CabUi.Wait(() => f.Button("Rename") is not null, () => CabUi.Screen(f));
        f.Click("Rename");
        await f.Complete(rename);
        Assert.Equal(jobs + 1, f.Services.Jobs.Jobs.Count);
        var job = f.Services.Jobs.Jobs.Last();
        await CabUi.Handled(f, job, tabs);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(ArchiveChangeKind.Rename, Assert.Single(job.Request.Archive!.Changes).Kind);
    }

    private static void WriteZip(string path, params string[] members)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (string member in members)
            {
                using var content = zip.CreateEntry(member).Open();
                content.WriteByte(1);
            }
        // Written in place: a listed archive is held open for reading, not against writing.
        File.WriteAllBytes(path, bytes.ToArray());
    }

    /// <summary>
    /// The cabinet route of this test: the review, plan and job of <see cref="CabRecordingBackend"/>, after which the job
    /// writes the cabinet its change leaves (each remaining member stored with one byte), in place of the rebuild that §5.6
    /// tests. What this test observes is the tab, after a completed change of its archive.
    /// </summary>
    private sealed class RebuildingBackend : IArchiveJobBackend
    {
        private readonly CabRecordingBackend inner = new(runJobs: false);
        internal List<string> Members { get; } = [];
        public ArchiveWriteFormat Format => inner.Format;
        public ArchiveTargetReviewer? TargetReviewer => inner.TargetReviewer;
        public ArchiveJobAvailability Availability(ArchivePlan plan) => inner.Availability(plan);

        public void Execute(ArchiveJobExecution execution)
        {
            inner.Execute(execution);
            foreach (var change in execution.Plan.Changes)
            {
                string from = change.MemberPath.TrimEnd('/');
                bool Below(string member) => member == from || member.StartsWith(from + "/", StringComparison.Ordinal);
                switch (change.Kind)
                {
                    case ArchiveChangeKind.Delete:
                        Assert.Equal(1, Members.RemoveAll(Below));
                        break;
                    case ArchiveChangeKind.Rename:
                        string to = change.NewMemberPath!.TrimEnd('/');
                        for (int i = 0; i < Members.Count; i++)
                            if (Below(Members[i])) Members[i] = to + Members[i][from.Length..];
                        break;
                    default:
                        throw new NotSupportedException("This test makes no " + change.Kind + " change.");
                }
            }
            File.WriteAllBytes(execution.Plan.ArchivePath, Cabinet(Members));
        }

        internal static byte[] Cabinet(IReadOnlyList<string> members)
        {
            var builder = new CabTestBuilder().AddFolder(0, Block.Stored(members.Select((_, i) => (byte)(i + 1)).ToArray()));
            for (int i = 0; i < members.Count; i++) builder.AddFile(members[i].Replace('/', '\\'), 0, (uint)i, 1);
            return builder.Build();
        }
    }
}
