using Avalonia.Headless.XUnit;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Tests;

public sealed class AccountMutationDesktopTests
{
    [AvaloniaFact]
    public async Task Shared_state_saves_wait_for_the_account_mutation_owner()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-account-state-app", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Resolve(dataRoot: root);
            using var peer = new AccountMutationCoordinator(paths.SettingsDirectory);
            using var owner = new AccountMutationCoordinator(paths.SettingsDirectory);
            using var app = AppServices.CreateForPathsWithMutationOwner(paths, owner);
            await app.StartupSweep;
            app.SaveSettings();
            app.SaveHistory();
            byte[] settingsBefore = File.ReadAllBytes(paths.SettingsFile);
            byte[] historyBefore = File.ReadAllBytes(paths.HistoryFile);
            app.Settings.HistorySize += 1;
            app.History.Masks.Add("*.owned");
            app.WorkingSets.Create("Held references");
            string imported = Path.Join(paths.WorkspacesDirectory, "Imported.json");
            var importedState = new WorkspaceState { Name = "Imported" };

            using (var held = peer.TryAcquire())
            {
                Assert.NotNull(held);
                app.SaveSettings();
                app.SaveHistory();
                Assert.Throws<IOException>(app.WriteSettings);
                Assert.Throws<IOException>(app.WriteHistory);
                Assert.Throws<IOException>(() => app.WriteImportedWorkspace(imported, importedState));
                app.WorkingSets.Flush();
                Assert.Equal(settingsBefore, File.ReadAllBytes(paths.SettingsFile));
                Assert.Equal(historyBefore, File.ReadAllBytes(paths.HistoryFile));
                Assert.False(File.Exists(paths.WorkingSetsFile));
                Assert.False(File.Exists(imported));
            }

            app.SaveSettings();
            app.SaveHistory();
            app.WriteImportedWorkspace(imported, importedState);
            app.WorkingSets.Flush();
            Assert.NotEqual(settingsBefore, File.ReadAllBytes(paths.SettingsFile));
            Assert.NotEqual(historyBefore, File.ReadAllBytes(paths.HistoryFile));
            Assert.Contains("Held references", File.ReadAllText(paths.WorkingSetsFile));
            Assert.Contains("Imported", File.ReadAllText(imported));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Operation_report_export_refuses_a_peer_owner_before_creating_a_stage()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-account-report-app", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Resolve(dataRoot: root);
            using var peer = new AccountMutationCoordinator(paths.SettingsDirectory);
            using var owner = new AccountMutationCoordinator(paths.SettingsDirectory);
            using var app = AppServices.CreateForPathsWithMutationOwner(paths, owner);
            await app.StartupSweep;
            string report = Path.Join(root, "report.txt");
            File.WriteAllText(report, "previous report");
            string accepted = OperatingSystem.IsLinux() ? Path.Join(root, "new-report.txt") : report;
            var job = new Job(new JobRequest { Kind = JobKind.Copy }, LocalizedText.Rendered("Copy"), "local", [], []);
            var snapshot = OperationReport.Capture(job);

            using (var held = peer.TryAcquire())
            {
                Assert.NotNull(held);
                Assert.Throws<IOException>(() => OperationReport.SaveAtomic(accepted, snapshot,
                    TestContext.Current.CancellationToken, app.Jobs));
                Assert.Equal("previous report", File.ReadAllText(report));
                if (OperatingSystem.IsLinux()) Assert.False(File.Exists(accepted));
                Assert.Empty(Directory.EnumerateFiles(root, ".filecat-report-*.tmp"));
            }

            Assert.Null(OperationReport.SaveAtomic(accepted, snapshot,
                TestContext.Current.CancellationToken, app.Jobs));
            Assert.Contains("FileCat operation report", File.ReadAllText(accepted));
            if (OperatingSystem.IsLinux()) Assert.Equal("previous report", File.ReadAllText(report));
            Assert.Empty(Directory.EnumerateFiles(root, ".filecat-report-*.tmp"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void Separate_profiles_share_one_mutation_owner_in_the_desktop_adapter()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-account-mutation-app", Guid.NewGuid().ToString("N"));
        try
        {
            string coordination = AppPaths.Resolve(dataRoot: root).SettingsDirectory;
            using var firstOwner = new AccountMutationCoordinator(coordination);
            using var secondOwner = new AccountMutationCoordinator(coordination);
            using var first = AppServices.CreateForPathsWithMutationOwner(AppPaths.Resolve("First", dataRoot: root), firstOwner);
            using var second = AppServices.CreateForPathsWithMutationOwner(AppPaths.Resolve("Second", dataRoot: root), secondOwner);
            first.Jobs.MaxConcurrent = second.Jobs.MaxConcurrent = 0;
            string target = Path.Join(root, "output");
            Directory.CreateDirectory(target);

            var held = first.Jobs.Submit(Mkdir(target, "first"));
            Assert.Equal(JobState.Queued, held.State);
            Assert.Throws<IOException>(() => second.Jobs.Submit(Mkdir(target, "second")));
            Assert.False(Directory.Exists(Path.Join(target, "first")));
            held.Cancel();
            first.Jobs.Schedule();
            Assert.Equal(JobState.Canceled, held.State);
            var admitted = second.Jobs.Submit(Mkdir(target, "second"));
            admitted.Cancel();
            second.Jobs.Schedule();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static JobRequest Mkdir(string parent, string name) => new()
    {
        Kind = JobKind.CreateDirectory, Destination = Location.FileSystem(parent), NewName = name,
    };
}
