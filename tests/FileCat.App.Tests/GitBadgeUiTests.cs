using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class GitBadgeUiTests
{
    [AvaloniaFact]
    public async Task Completed_folder_reread_updates_git_badge_description_and_icon_tip()
    {
        if (GitStatusReader.FindAutomaticGit() is not { } git)
        {
            Assert.Skip("Automatic Git is unavailable on this platform.");
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), "filecat-git-ui-tests", Guid.NewGuid().ToString("N"));
        string settings = Path.Combine(Path.GetTempPath(), "filecat-git-ui-settings", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            void Git(params string[] arguments)
            {
                var start = new ProcessStartInfo(git)
                {
                    WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                foreach (string argument in new[] { "-c", "user.name=FileCat", "-c", "user.email=filecat@example.com", "-c", "core.autocrlf=false" }.Concat(arguments))
                    start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, error);
            }

            Git("init", "-q");
            string tracked = Path.Combine(root, "tracked.txt");
            File.WriteAllText(tracked, "first\n");
            Git("add", "tracked.txt");
            Git("commit", "-q", "-m", "first");

            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: settings));
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            var tab = panel.OpenTab(Location.FileSystem(root));
            var list = new FileListControl { Tab = tab };
            var window = new Window { Width = 640, Height = 420, Content = list };
            window.Show();
            try
            {
                var ct = TestContext.Current.CancellationToken;
                await Wait(() => tab.Listing.State == ListingState.Complete, ct);
                int storeIndex = -1;
                await Wait(() => (storeIndex = Enumerable.Range(0, tab.Listing.Store.Count)
                    .FirstOrDefault(i => tab.Listing.Store[i].Name == "tracked.txt", -1)) >= 0, ct);
                await Wait(() => list.DescribeItem(storeIndex).Contains("Git clean", StringComparison.Ordinal), ct);
                int row = tab.Listing.GetVisibleIndex(storeIndex);
                var iconPoint = list.TranslatePoint(new Point(12, list.GetRowBounds(row).Center.Y), window)!.Value;
                window.MouseMove(iconPoint);
                Assert.Equal("Git clean", ToolTip.GetTip(list));

                File.AppendAllText(tracked, "second\n");
                int completed = 0;
                tab.Listing.Changed += (_, change) => { if ((change & ListingChange.RefreshComplete) != 0) completed++; };
                tab.Refresh();
                await Wait(() => completed > 0, ct);
                await Wait(() => list.DescribeItem(storeIndex).Contains("Git changed", StringComparison.Ordinal), ct);
                window.MouseMove(new Point(120, 10));
                window.MouseMove(iconPoint);
                Assert.Equal("Git changed", ToolTip.GetTip(list));
            }
            finally
            {
                window.Close();
                tab.Dispose();
            }
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            try { Directory.Delete(settings, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Ignored_junction_still_shows_tracked_file_and_folder_badges_in_the_list()
    {
        if (!OperatingSystem.IsWindows() || GitStatusReader.FindAutomaticGit() is not { } git)
        {
            Assert.Skip("Windows with automatic Git is required.");
            return;
        }
        string parent = Path.Combine(Path.GetTempPath(), "filecat-git-ui-tests", Guid.NewGuid().ToString("N"));
        string root = Directory.CreateDirectory(Path.Join(parent, "repo")).FullName;
        string target = Directory.CreateDirectory(Path.Join(parent, "target")).FullName;
        string junction = Path.Join(root, "ignored-link");
        string settings = Path.Combine(Path.GetTempPath(), "filecat-git-ui-settings", Guid.NewGuid().ToString("N"));
        try
        {
            void Git(params string[] arguments)
            {
                var start = new ProcessStartInfo(git)
                {
                    WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                foreach (string argument in new[] { "-c", "user.name=FileCat", "-c", "user.email=filecat@example.com",
                    "-c", "core.autocrlf=false" }.Concat(arguments)) start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, error);
            }

            Git("init", "-q");
            File.WriteAllText(Path.Join(root, ".gitignore"), "ignored-link/\n");
            File.WriteAllText(Path.Join(root, "tracked.txt"), "committed\n");
            string trackedFolder = Directory.CreateDirectory(Path.Join(root, "tracked-folder")).FullName;
            File.WriteAllText(Path.Join(trackedFolder, "child.txt"), "committed\n");
            Git("add", ".gitignore", "tracked.txt", "tracked-folder/child.txt");
            Git("commit", "-q", "-m", "owned fixture");
            File.WriteAllText(Path.Join(root, "untracked.txt"), "untracked\n");
            Directory.CreateDirectory(Path.Join(root, "untracked-folder"));
            var link = new ProcessStartInfo(Path.Join(Environment.SystemDirectory, "cmd.exe"))
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (string argument in new[] { "/d", "/c", "mklink", "/J", junction, target }) link.ArgumentList.Add(argument);
            using (var process = Process.Start(link)!)
            {
                process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, error);
            }

            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: settings));
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            var tab = panel.OpenTab(Location.FileSystem(root));
            var list = new FileListControl { Tab = tab };
            var window = new Window { Width = 640, Height = 420, Content = list };
            window.Show();
            try
            {
                var ct = TestContext.Current.CancellationToken;
                await Wait(() => tab.Listing.State == ListingState.Complete, ct);
                int tracked = -1, trackedDir = -1, untracked = -1, untrackedDir = -1, ignored = -1;
                await Wait(() =>
                {
                    tracked = Enumerable.Range(0, tab.Listing.Store.Count).FirstOrDefault(i => tab.Listing.Store[i].Name == "tracked.txt", -1);
                    trackedDir = Enumerable.Range(0, tab.Listing.Store.Count).FirstOrDefault(i => tab.Listing.Store[i].Name == "tracked-folder", -1);
                    untracked = Enumerable.Range(0, tab.Listing.Store.Count).FirstOrDefault(i => tab.Listing.Store[i].Name == "untracked.txt", -1);
                    untrackedDir = Enumerable.Range(0, tab.Listing.Store.Count).FirstOrDefault(i => tab.Listing.Store[i].Name == "untracked-folder", -1);
                    ignored = Enumerable.Range(0, tab.Listing.Store.Count).FirstOrDefault(i => tab.Listing.Store[i].Name == "ignored-link", -1);
                    return tracked >= 0 && trackedDir >= 0 && untracked >= 0 && untrackedDir >= 0 && ignored >= 0;
                }, ct);
                await Wait(() => list.DescribeItem(tracked).Contains("Git clean", StringComparison.Ordinal), ct);
                await Wait(() => list.DescribeItem(trackedDir).Contains("Git tracked files clean", StringComparison.Ordinal), ct);
                Assert.DoesNotContain("Git ", list.DescribeItem(untracked));
                Assert.DoesNotContain("Git ", list.DescribeItem(untrackedDir));
                Assert.DoesNotContain("Git ", list.DescribeItem(ignored));
                int row = tab.Listing.GetVisibleIndex(tracked);
                var iconPoint = list.TranslatePoint(new Point(12, list.GetRowBounds(row).Center.Y), window)!.Value;
                window.MouseMove(iconPoint);
                Assert.Equal("Git clean", ToolTip.GetTip(list));
                window.MouseMove(new Point(120, 10));
                int folderRow = tab.Listing.GetVisibleIndex(trackedDir);
                var folderIcon = list.TranslatePoint(new Point(12, list.GetRowBounds(folderRow).Center.Y), window)!.Value;
                window.MouseMove(folderIcon);
                Assert.Equal("Git tracked files clean", ToolTip.GetTip(list));
            }
            finally { window.Close(); tab.Dispose(); }
        }
        finally
        {
            if (Directory.Exists(junction))
            {
                Assert.True((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0);
                Directory.Delete(junction, recursive: false);
            }
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(parent));
            foreach (string file in Directory.EnumerateFiles(parent, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(parent, recursive: true);
            try { Directory.Delete(settings, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Badges_update_while_the_folder_keeps_being_reread_and_an_unchanged_one_keeps_the_tip()
    {
        // A Low of the review of 47f09505: every completed reread canceled the Git read under way, so in a busy repository
        // the badges never updated; and each snapshot closed every tip, also where nothing had changed.
        if (GitStatusReader.FindAutomaticGit() is not { } git)
        {
            Assert.Skip("Automatic Git is unavailable on this platform.");
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), "filecat-git-ui-tests", Guid.NewGuid().ToString("N"));
        string settings = Path.Combine(Path.GetTempPath(), "filecat-git-ui-settings", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            void Git(params string[] arguments)
            {
                var start = new ProcessStartInfo(git)
                {
                    WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                foreach (string argument in new[] { "-c", "user.name=FileCat", "-c", "user.email=filecat@example.com", "-c", "core.autocrlf=false" }.Concat(arguments))
                    start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, error);
            }

            Git("init", "-q");
            string tracked = Path.Combine(root, "tracked.txt");
            File.WriteAllText(tracked, "first\n");
            Git("add", "tracked.txt");
            Git("commit", "-q", "-m", "first");

            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: settings));
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            var tab = panel.OpenTab(Location.FileSystem(root));
            var list = new FileListControl { Tab = tab };
            var window = new Window { Width = 640, Height = 420, Content = list };
            window.Show();
            try
            {
                var ct = TestContext.Current.CancellationToken;
                await Wait(() => tab.Listing.State == ListingState.Complete, ct);
                int storeIndex = -1;
                await Wait(() => (storeIndex = Enumerable.Range(0, tab.Listing.Store.Count)
                    .FirstOrDefault(i => tab.Listing.Store[i].Name == "tracked.txt", -1)) >= 0, ct);
                await Wait(() => list.DescribeItem(storeIndex).Contains("Git clean", StringComparison.Ordinal), ct);
                int row = tab.Listing.GetVisibleIndex(storeIndex);
                var iconPoint = list.TranslatePoint(new Point(12, list.GetRowBounds(row).Center.Y), window)!.Value;
                window.MouseMove(iconPoint);
                Assert.Equal("Git clean", ToolTip.GetTip(list));

                int taken = list.GitSnapshotsTaken;
                list.RefreshGitStatuses();
                await Wait(() => list.GitSnapshotsTaken > taken, ct);
                Assert.Equal("Git clean", ToolTip.GetTip(list));

                // Rereads every 50 ms, faster than a read can finish: the change still shows.
                File.AppendAllText(tracked, "second\n");
                var watch = Stopwatch.StartNew();
                while (!list.DescribeItem(storeIndex).Contains("Git changed", StringComparison.Ordinal) && watch.Elapsed < TimeSpan.FromSeconds(15))
                {
                    list.RefreshGitStatuses();
                    await Task.Delay(50, ct);
                }
                Assert.Contains("Git changed", list.DescribeItem(storeIndex));
            }
            finally
            {
                window.Close();
                tab.Dispose();
            }
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            try { Directory.Delete(settings, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task Wait(Func<bool> condition, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 500 && !condition(); attempt++)
            await Task.Delay(20, cancellationToken);
        Assert.True(condition());
    }

}
