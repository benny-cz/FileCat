using System.Security.AccessControl;
using System.Security.Principal;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Listing;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

// M-05: Coverage details names what the scan could not read, why (I-01), and offers Reveal, Show in results and Rescan.
public sealed partial class AnalysisRenderingTests
{
    private static Button? UnreadAction(Window window, string name) => window.GetVisualDescendants().OfType<Button>()
        .SingleOrDefault(button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == name);

    private static bool CoverageDetailsOpen(Window window) => FindAnalysisButton(window, "Close") is not null;

    [AvaloniaFact]
    public async Task CoverageDetailsNamesEachUnreadItemWithItsReasonAndShowsItInTheResults()
    {
        using var styles = new ProductStyles();
        var s = Fixture();
        s = s with
        {
            Coverage = NamespaceCoverage.Partial,
            Nodes = s.Nodes.SetItem(4, s.Nodes[4] with { MetadataState = MeasurementState.Failed }),
            Issues = [new AnalysisIssue("entry-metadata-unavailable", 5), new AnalysisIssue("enumeration-access-denied", 3),
                // A boundary is not an unread item; Coverage details counts it separately.
                new AnalysisIssue("source-mount-boundary", 2, MeasurementState.Excluded)]
        };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            // The unread items are gathered off the UI thread (review round 1, #9); the details open once they are.
            Click(window, "Coverage details"); await Until(() => { Frame(window); return CoverageDetailsOpen(window); });
            string text = ComparisonText(window);
            Assert.Contains("2 items couldn't be read", text);
            // Each item shows its path and why, the folder first.
            int folder = text.IndexOf("/fixture/Photos | Access denied · Your account cannot read it.", StringComparison.Ordinal);
            int file = text.IndexOf("/fixture/Photos/picture.png | Details unavailable · Its size and dates could not be read.", StringComparison.Ordinal);
            Assert.True(folder >= 0 && file > folder, text);
            Assert.DoesNotContain("/fixture/Projects |", text);

            // Without the main workspace or a live result, Reveal and Rescan say why they are unavailable.
            var reveal = UnreadAction(window, "Reveal Photos in panel")!;
            Assert.False(reveal.IsEnabled);
            Assert.Equal("The main FileCat workspace is unavailable.", AutomationProperties.GetHelpText(reveal));
            var rescan = UnreadAction(window, "Rescan Photos")!;
            Assert.False(rescan.IsEnabled);
            Assert.Equal("Available from a finished live result after its sources finish closing.", AutomationProperties.GetHelpText(rescan));

            // Show in results focuses the folder in the folder that holds it, and closes the details.
            UnreadAction(window, "Show Photos in results")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !CoverageDetailsOpen(window) && model.Selection.Focus == "n:3"); Frame(window);
            Assert.Equal("n:1", model.Selection.Scope);

            // A file opens its folder.
            Click(window, "Coverage details"); await Until(() => { Frame(window); return CoverageDetailsOpen(window); });
            UnreadAction(window, "Show picture.png in results")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !CoverageDetailsOpen(window) && model.Selection.Scope == "n:3" && model.Selection.Focus == "n:5"); Frame(window);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // Review round 1, #9: a grouped table's Coverage details names the unread items with their paths, gathered off the UI
    // thread from the items' own ancestor chains.
    [AvaloniaFact]
    public async Task AGroupedTablesCoverageDetailsNamesItsUnreadItemsGatheredOffTheUiThread()
    {
        using var styles = new ProductStyles();
        var s = Fixture();
        s = s with
        {
            Coverage = NamespaceCoverage.Partial,
            Nodes = s.Nodes.SetItem(4, s.Nodes[4] with { MetadataState = MeasurementState.Failed }),
            Issues = [new AnalysisIssue("entry-metadata-unavailable", 5), new AnalysisIssue("enumeration-access-denied", 3)]
        };
        using var model = new DiskSpaceViewModel(s) { Grouping = AnalysisGroupingDimension.FileType };
        int gathered = 0, onUiThread = 0;
        model.UnreadItemsProbe = () => { Interlocked.Increment(ref gathered); if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref onUiThread); };
        await model.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Tree?.GroupingDimension == AnalysisGroupingDimension.FileType); Frame(window);
            Click(window, "Coverage details"); await Until(() => { Frame(window); return CoverageDetailsOpen(window); });
            string text = ComparisonText(window);
            Assert.Contains("2 items couldn't be read", text);
            Assert.Contains("/fixture/Photos | Access denied · Your account cannot read it.", text);
            Assert.Contains("/fixture/Photos/picture.png | Details unavailable · Its size and dates could not be read.", text);
            Assert.Equal(1, gathered); Assert.Equal(0, onUiThread);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // Review round 1, #14: the recorded code one hover away is escaped; an imported inventory may record any code.
    [AvaloniaFact]
    public async Task AnUnreadItemsRecordedCodeShowsEscaped()
    {
        using var styles = new ProductStyles();
        string code = "custom" + (char)0x202E + "edoc" + (char)10 + "next";
        var s = Fixture() with { Coverage = NamespaceCoverage.Partial, Issues = [new AnalysisIssue(code, 3)] };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            Click(window, "Coverage details"); await Until(() => { Frame(window); return CoverageDetailsOpen(window); });
            var why = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => AutomationLabel(text)?.StartsWith("Why Photos couldn't be read", StringComparison.Ordinal) == true);
            string tip = Assert.IsType<string>(ToolTip.GetTip(why));
            Assert.DoesNotContain((char)0x202E, tip); Assert.DoesNotContain((char)10, tip);
            Assert.Contains(new string((char)92, 1) + "u202E", tip);
            Assert.StartsWith("Recorded as custom", tip);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task CoverageDetailsRevealSelectsAnUnreadableFolderInAPanel()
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
                    var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, cancellation, indexedStorage: false);
                    try { await StartAcquiredAsync(owner, profile, input); return owner; }
                    catch { await owner.DisposeAsync(); throw; }
                }, cancellation: token);
                var model = Assert.IsType<DiskSpaceViewModel>(result.Memory);
                await Until(() => model.Phase == AnalysisPhase.Finished && model.Tree is not null, () => model.Status, TimeSpan.FromSeconds(25));
                Frame(analysis);
                // I-01: the issue records why the folder was not read.
                var node = Assert.Single(model.Tree!.Snapshot.Nodes, item => item.Name == "locked");
                Assert.Contains(model.Tree.Snapshot.Issues, issue => issue.NodeId == node.Id && issue.Code == "enumeration-access-denied");
                Assert.DoesNotContain(model.Tree.Snapshot.Nodes, item => item.Name == "unseen.txt");

                // Reveal is ready once the result's sources have closed; until then the details say why not.
                string text = "";
                await Until(() =>
                {
                    if (!CoverageDetailsOpen(analysis)) { Click(analysis, "Coverage details"); Frame(analysis); }
                    text = ComparisonText(analysis);
                    if (UnreadAction(analysis, "Reveal locked in panel") is { IsEnabled: true }) return true;
                    // The details open once their unread items are gathered, off the UI thread (review #9): close them only when open.
                    if (CoverageDetailsOpen(analysis)) { Click(analysis, "Close"); Frame(analysis); }
                    return false;
                }, () => text, TimeSpan.FromSeconds(25));
                Assert.Contains(Path.DirectorySeparatorChar + "locked | Access denied · Your account cannot read it.", text);
                Assert.Contains(Path.Combine("input", "locked") + " |", text, StringComparison.OrdinalIgnoreCase);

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

    /// <summary>Denies listing a folder to this account (Windows: a deny ACE; Unix: mode 000) until disposed.</summary>
    private sealed class DeniedListing : IDisposable
    {
        private readonly string _path;
        private readonly byte[]? _descriptor;
        private readonly UnixFileMode _mode;

        public DeniedListing(string path)
        {
            _path = path;
            if (OperatingSystem.IsWindows())
            {
                var folder = new DirectoryInfo(path); var security = folder.GetAccessControl();
                _descriptor = security.GetSecurityDescriptorBinaryForm();
                using var identity = WindowsIdentity.GetCurrent();
                security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
                folder.SetAccessControl(security);
                Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(path));
            }
            else
            {
                _mode = File.GetUnixFileMode(path);
                File.SetUnixFileMode(path, UnixFileMode.None);
            }
        }

        public void Dispose()
        {
            if (OperatingSystem.IsWindows())
            {
                var security = new DirectorySecurity(); security.SetSecurityDescriptorBinaryForm(_descriptor!, AccessControlSections.Access);
                new DirectoryInfo(_path).SetAccessControl(security);
            }
            else File.SetUnixFileMode(_path, _mode);
        }
    }
}
