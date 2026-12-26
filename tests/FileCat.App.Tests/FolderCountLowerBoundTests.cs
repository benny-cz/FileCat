using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class FolderCountLowerBoundTests
{
    [AvaloniaTheory]
    [InlineData(false, false, 1000)]
    [InlineData(false, true, 1000)]
    [InlineData(true, false, 1000)]
    [InlineData(true, true, 1000)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 0)]
    [InlineData(false, true, 0)]
    public async Task An_inaccessible_subtree_keeps_the_count_labeled_as_a_lower_bound(bool deny, bool refresh, int visibleBytes)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Owned directory-enumeration denial uses Windows ACLs.");
            return;
        }
        string fixtureParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        string root = Path.GetFullPath(Path.Combine(fixtureParent, "filecat-count-lower-bound-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(fixtureParent, Path.GetDirectoryName(root));
        string files = Directory.CreateDirectory(Path.Combine(root, "files")).FullName;
        string counted = Directory.CreateDirectory(Path.Combine(files, "counted")).FullName;
        var blocked = Directory.CreateDirectory(Path.Combine(counted, "blocked"));
        string visibleFile = Path.Combine(counted, "visible.bin");
        string hiddenFile = Path.Combine(blocked.FullName, "hidden.bin");
        File.WriteAllBytes(visibleFile, Enumerable.Repeat((byte)0x41, visibleBytes).ToArray());
        File.WriteAllBytes(hiddenFile, Enumerable.Repeat((byte)0x42, 234).ToArray());
        string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        var beforeHashes = new[] { Hash(visibleFile), Hash(hiddenFile) };
        var acl = blocked.GetAccessControl(AccessControlSections.Access);
        string originalAcl = acl.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        AppServices? services = null;
        MainWindow? window = null;
        MainViewModel? vm = null;
        var pane = new QuickViewPane();
        bool denied = false, restored = false;
        SizeProgress result = default;
        var problems = new List<string>();
        try
        {
            if (deny)
            {
                var deniedAcl = blocked.GetAccessControl(AccessControlSections.Access);
                deniedAcl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
                blocked.SetAccessControl(deniedAcl);
                try { _ = blocked.EnumerateFileSystemInfos().ToArray(); }
                catch (UnauthorizedAccessException) { denied = true; }
                Assert.True(denied, "The owned directory was not denied: this fixture cannot prove a lower bound.");
            }
            result = DirectorySizer.Compute(counted, null, TestContext.Current.CancellationToken);
            Assert.Equal(deny ? visibleBytes : visibleBytes + 234, result.Bytes);
            Assert.Equal(deny ? 1 : 0, result.Inaccessible);
            Assert.True(result.Complete);
            services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root));
            vm = new MainViewModel(services);
            window = new MainWindow(vm, null) { Width = 1200, Height = 800 };
            vm.Initialize(null);
            foreach (var panel in vm.Workspace.Panels) panel.ActiveTab?.Navigate(Location.FileSystem(files));
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var tab = vm.ActiveTab!;
            var listing = tab.Listing;
            await Wait(() => listing.State == ListingState.Complete && listing.FocusName("counted"));
            listing.MarkNames(["counted"], true);
            pane.Attach(tab);
            vm.CountFolderSizes(tab);
            await Wait(() => tab.SizingFolders == 0 && listing.GetItemRef(listing.FindStoreIndex("counted")) is not null);
            await Task.Delay(100, TestContext.Current.CancellationToken);

            async Task Snapshot(string stage)
            {
                listing.FocusName("counted");
                var e = listing.Store[listing.FindStoreIndex("counted")];
                var stats = listing.GetMarkStats();
                string Caption() => ((TextBlock)typeof(QuickViewPane).GetField("_info", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!).Text ?? "";
                // The pane was attached before counting: its real debounce/event route must update the caption.
                await Wait(() => deny ? Caption().Contains("lower bound", StringComparison.Ordinal) : Caption() == $"Folder · {Fmt.Size(visibleBytes + 234)}",
                    () => State(stage, tab, listing, pane, Caption(), counted, files));
                string info = ((TextBlock)typeof(QuickViewPane).GetField("_info", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!).Text ?? "";
                string column = Formatters.SizeCell(e);
                if (deny)
                {
                    if (!column.StartsWith("≥", StringComparison.Ordinal)) problems.Add(stage + ": row looks exact: " + column);
                    if (!tab.StatusMarked.Contains("lower bound", StringComparison.Ordinal)) problems.Add(stage + ": marked total lacks lower-bound wording: " + tab.StatusMarked);
                    if (!tab.CanCountMarked) problems.Add(stage + ": cannot retry Count");
                    if (!stats.SizesIncomplete) problems.Add(stage + ": stats claim complete");
                    if (!info.Contains("lower bound", StringComparison.Ordinal)) problems.Add(stage + ": quick view looks exact: " + info);
                }
                else
                {
                    Assert.Equal(visibleBytes + 234, e.Size);
                    Assert.Equal(visibleBytes + 234, stats.Bytes);
                    Assert.False(stats.SizesIncomplete);
                    Assert.False(tab.CanCountMarked);
                    Assert.DoesNotContain("lower bound", tab.StatusMarked);
                    Assert.DoesNotContain("lower bound", info);
                }
            }
            await Snapshot("counted");
            if (refresh)
            {
                listing.Refresh();
                await Wait(() => !listing.IsRefreshing && listing.State == ListingState.Complete);
                await Snapshot("refreshed");
            }
            var restoredAcl = new DirectorySecurity();
            restoredAcl.SetSecurityDescriptorSddlForm(originalAcl, AccessControlSections.Access);
            blocked.SetAccessControl(restoredAcl);
            string actualAcl = blocked.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            restored = PermissionAcl(actualAcl) == PermissionAcl(originalAcl);
            Assert.True(restored, $"Owned ACL differs after restore. Expected: {originalAcl}; actual: {actualAcl}");
            vm.CountFolderSizes(tab);
            await Wait(() => tab.SizingFolders == 0);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            var final = listing.Store[listing.FindStoreIndex("counted")];
            if (final.Size != visibleBytes + 234) problems.Add("Restored access: retry did not count all bytes");
            if (tab.StatusMarked.Contains("lower bound", StringComparison.Ordinal)) problems.Add("Restored access: complete retry retains lower-bound label");
            await Wait(() => ((TextBlock)typeof(QuickViewPane).GetField("_info", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!).Text == $"Folder · {Fmt.Size(visibleBytes + 234)}");
        }
        finally
        {
            pane.Attach(null);
            var restoredAcl = new DirectorySecurity();
            restoredAcl.SetSecurityDescriptorSddlForm(originalAcl, AccessControlSections.Access);
            blocked.SetAccessControl(restoredAcl);
            string actualAcl = blocked.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            restored = PermissionAcl(actualAcl) == PermissionAcl(originalAcl);
            if (vm is not null) foreach (var job in vm.Services.Jobs.Jobs) job.Cancel();
            window?.Close();
            if (vm is not null) foreach (var tab in vm.Workspace.Panels.SelectMany(p => p.Tabs).ToList()) tab.Dispose();
            services?.Dispose();
            var afterHashes = new[] { Hash(visibleFile), Hash(hiddenFile) };

            // The real-file/ACL probe retains observations separately; this regression owns only its verified temp root.
            Assert.Equal(beforeHashes, afterHashes);
            Assert.True(restored, $"Owned ACL differs during cleanup. Expected: {originalAcl}; actual: {actualAcl}");
            // A just-retired native folder watcher can release its handle after the tab closes.
            var cleanup = System.Diagnostics.Stopwatch.StartNew();
            while (Directory.Exists(root))
            {
                try { Directory.Delete(root, recursive: true); }
                catch (IOException) when (cleanup.Elapsed < TimeSpan.FromSeconds(5))
                { await Task.Delay(50); }
            }
        }
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    private static string PermissionAcl(string sddl)
    {
        // Windows may mark an unchanged inherited DACL auto-inherited when writing it back.
        // Every access rule and all other flags must still match the owned fixture's original permissions.
        var descriptor = new RawSecurityDescriptor(sddl);
        descriptor.SetFlags(descriptor.ControlFlags & ~ControlFlags.DiscretionaryAclAutoInherited);
        return descriptor.GetSddlForm(AccessControlSections.Access);
    }

    private static async Task Wait(Func<bool> ready, Func<string>? describe = null)
    {
        // Thirty seconds on the test's own clock; a case settles in about half a second. The zero-byte refreshed variants
        // have stuck instead, for the whole wait, on CI and guest VMs only (1.0.0, 1.1.0, release issue R4-1 in 1.2.0)
        // while the cases around them took half a second: a lost state rather than a slow one. The caption wait then
        // names the state it stuck in.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(ready(), $"Owned folder count did not settle within {clock.Elapsed.TotalSeconds:0.0} seconds.{(describe is null ? "" : " " + describe())}");
    }

    // The counted row, the sizes the listing keeps for a refresh, the folder's own time and its time in the parent's
    // listing (a refresh keeps a size only while they match the time the count began with), the quick view's keys and
    // the tab's watching: what decides the caption after a refresh.
    private static string State(string stage, TabViewModel tab, ListingModel listing, QuickViewPane pane, string caption,
        string counted, string files)
    {
        static object? Field(object owner, string name) =>
            owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(owner);
        static string Sizes(object? map) => map is IDictionary<string, (long Size, long Modified, bool LowerBound)> sizes
            ? "{" + string.Join(", ", sizes.Select(s => $"{s.Key}: {s.Value.Size} B at {s.Value.Modified}{(s.Value.LowerBound ? " lower bound" : "")}")) + "}"
            : "none";
        try
        {
            int si = listing.FindStoreIndex("counted");
            string row = si >= 0 && listing.Store[si] is var e ? $"{e.Size} B, {e.Flags}, time {e.Modified}" : "absent";
            string focus = listing.TryGetFocused(out var focused) ? focused.Name : "none";
            long own = Directory.GetLastWriteTimeUtc(counted).Ticks;
            long listed = new DirectoryInfo(files).EnumerateDirectories("counted").Select(d => d.LastWriteTimeUtc.Ticks).FirstOrDefault();
            return $"State at {stage}: listing {listing.State}, refreshing {listing.IsRefreshing}; row {row}; focus {focus}; " +
                $"caption \"{caption}\"; kept {Sizes(Field(listing, "_computedSizes"))}, pending {Sizes(Field(listing, "_pendingSizes"))}; " +
                $"folder time own {own}, listed {listed}; quick view shown {Field(pane, "_shownKey") ?? "none"}, " +
                $"demand {Field(pane, "_folderDemandKey") ?? "none"}; watcher {(Field(tab, "_monitor") is null ? "none" : "active")}, " +
                $"pending {(Field(tab, "_pendingMonitor") is null ? "no" : "yes")}, dirty {Field(tab, "_folderDirty")}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"State at {stage} unreadable: {ex.Message}";
        }
    }
}
