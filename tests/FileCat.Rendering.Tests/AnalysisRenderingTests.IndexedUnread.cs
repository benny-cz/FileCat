using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

// M-05 in the private-index view: Coverage details names an unreadable folder with its reason, shows it in the results and
// reveals it in a panel.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task IndexedCoverageDetailsNamesAnUnreadableFolderAndRevealsIt()
    {
        OrdinaryPreparation();
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsLinux(), "Needs a listing-denied folder whose own metadata stays readable.");
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        string input = Path.Combine(profile.Root, "input");
        string locked = Directory.CreateDirectory(Path.Combine(input, "locked")).FullName;
        File.WriteAllText(Path.Combine(locked, "unseen.txt"), "inside the unreadable folder");
        File.WriteAllText(Path.Combine(input, "seen.txt"), "beside it");
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        var analysis = new DiskSpaceWindow { Width = 1180, Height = 780 };
        var token = TestContext.Current.CancellationToken;
        using (new DeniedListing(locked))
        {
            main.Show();
            analysis.Show();
            try
            {
                var result = await analysis.AddOwnedAcquisitionAsync(profile.Services, async cancellation =>
                {
                    var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, cancellation, indexedStorage: true);
                    try { await StartAcquiredAsync(owner, profile, input); return owner; }
                    catch { await owner.DisposeAsync(); throw; }
                }, cancellation: token);
                Assert.NotNull(result.Indexed); Assert.Null(result.Memory);
                Frame(analysis);

                // The details name the folder and why it was not read; Reveal waits for the scan's sources to close.
                string text = "";
                await Until(() =>
                {
                    if (!CoverageDetailsOpen(analysis)) { Click(analysis, "Coverage details"); Frame(analysis); }
                    text = ComparisonText(analysis);
                    if (UnreadAction(analysis, "Reveal locked in panel") is { IsEnabled: true }) return true;
                    if (CoverageDetailsOpen(analysis)) { Click(analysis, "Close"); Frame(analysis); }
                    return false;
                }, () => text, TimeSpan.FromSeconds(25));
                Assert.Contains(Path.DirectorySeparatorChar + "locked | Access denied · Your account cannot read it.", text);
                Assert.Contains(Path.Combine("input", "locked") + " |", text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("1 item couldn't be read", text);

                // Show in results opens its captured folder with it selected.
                UnreadAction(analysis, "Show locked in results")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => { Frame(analysis); return IndexedList(analysis).SelectedItem is AnalysisHierarchyRow { Path.Name: "locked" }; },
                    () => string.Join(",", IndexedList(analysis).Items.OfType<AnalysisHierarchyRow>().Select(row => row.Path.Name)) + " selected " + IndexedList(analysis).SelectedItem, TimeSpan.FromSeconds(25));

                // Reveal selects it in a panel.
                Click(analysis, "Coverage details"); await Until(() => { Frame(analysis); return UnreadAction(analysis, "Reveal locked in panel") is { IsEnabled: true }; });
                UnreadAction(analysis, "Reveal locked in panel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var panel = vm.Workspace.ActivePanel!;
                await Until(() => panel.ActiveTab?.Location == Location.FileSystem(input) && panel.ActiveTab?.Listing.State == ListingState.Complete,
                    () => ComparisonText(analysis), TimeSpan.FromSeconds(25));
                Assert.True(panel.ActiveTab!.Listing.TryGetFocused(out var focused));
                Assert.Equal("locked", focused.Name);
            }
            finally
            {
                analysis.ForceClose();
                await analysis.WaitForIndexedCloseAsync();
                await CloseDiskSpaceEntryAsync(profile.Services, vm, main);
            }
        }
    }

    // Review round 1, #7: Rescan of an unread item refreshes the folder that holds it, never an unrelated one.
    [Fact]
    public void AnUnreadRootFileHasNoFolderToRescanAndARequestForNoneNeverFallsBack()
    {
        static AnalysisDatasetUnreadItem Item(ulong id, ulong parent, AnalysisKind kind) =>
            new(new AnalysisNode(id, "r", parent, "entry", kind), [], new AnalysisIssue("read-failed", id));
        // A file scanned as a location of its own ("Choose files…"): no captured folder holds it.
        Assert.Null(DiskSpaceWindow.UnreadRescanFolder(Item(1, 0, AnalysisKind.File)));
        Assert.Equal(5UL, DiskSpaceWindow.UnreadRescanFolder(Item(9, 5, AnalysisKind.File)));
        Assert.Equal(9UL, DiskSpaceWindow.UnreadRescanFolder(Item(9, 5, AnalysisKind.Directory)));
        // A request for no folder refreshes nothing; before, it fell back to the folder selected in the table.
        Assert.Null(DiskSpaceWindow.BranchTarget(0, 7));
        Assert.Equal(7UL, DiskSpaceWindow.BranchTarget(null, 7));
        Assert.Equal(9UL, DiskSpaceWindow.BranchTarget(9, 7));
    }

    // Review round 2, nit c: an unread item's name shows as Disk usage shows names: a literal backslash doubled, so it cannot
    // pass for an escape, and a name that is not UTF-8 as its raw Unix bytes.
    [Fact]
    public void AnUnreadItemsNameShowsLiteralBackslashesAndRawBytesAsNamesDo()
    {
        static AnalysisUnreadItem Item(AnalysisNode node) => new(AnalysisTree.Key(node.Id), node, "/fixture/x", new AnalysisIssue("read-failed", node.Id));
        // A literal backslash followed by "u202E", which a plain escape would show exactly as it shows the character U+202E.
        string slash = new((char)92, 1);
        var literal = new AnalysisNode(5, "r", 3, "looks" + slash + "u202Elike-an-escape.bin", AnalysisKind.File);
        Assert.Equal(AnalysisNames.DisplayName(literal, 256), Item(literal).Name);
        Assert.Contains("looks" + slash + slash + "u202E", Item(literal).Name);
        var bytes = new AnalysisNode(6, "r", 3, "��.bin", AnalysisKind.File) { NameEncoding = "unix-bytes", RawName = [0xff, 0xfe, 0x2e, 0x62] };
        Assert.StartsWith("[unix bytes] ", Item(bytes).Name);
    }

    // Review round 2, nit a: the memory view says why an unread root file has no Rescan, as the private-index view does,
    // and asks for grouping by folders only when the results are grouped otherwise.
    [Fact]
    public void TheMemoryViewSaysWhyAnUnreadRootFileHasNoRescan()
    {
        Assert.Equal(DiskSpaceWindow.RootFileRescanRefusal,
            DiskSpaceWindow.MemoryUnreadRescanRefusal(false, true, AnalysisGroupingDimension.FolderHierarchy, hasFolder: false, null));
        Assert.Equal("Group the results by folders, or use Rescan all.",
            DiskSpaceWindow.MemoryUnreadRescanRefusal(false, true, AnalysisGroupingDimension.Extension, hasFolder: false, null));
        Assert.Null(DiskSpaceWindow.MemoryUnreadRescanRefusal(false, true, AnalysisGroupingDimension.FolderHierarchy, hasFolder: true, null));
        Assert.Equal("No room.", DiskSpaceWindow.MemoryUnreadRescanRefusal(false, true, AnalysisGroupingDimension.FolderHierarchy, hasFolder: true, LocalizedText.Rendered("No room.")));
    }
}
