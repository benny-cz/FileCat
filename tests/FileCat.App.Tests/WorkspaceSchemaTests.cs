using Avalonia.Headless.XUnit;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>
/// Release plan V11 and §19.1: state written by a newer FileCat opens read-only and is never saved over. Settings and
/// history did so; the window layout (workspace.json) did not, and it is saved every minute and on exit — two minutes
/// of an older FileCat left no copy of the newer layout anywhere, its backup included (release issue I71).
/// </summary>
public sealed class WorkspaceSchemaTests
{
    [AvaloniaFact]
    public void A_paused_workspace_claim_retries_once_due_and_saves_after_recovery()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-workspace-retry", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(dataRoot: root));
            long now = 0;
            var vm = new MainViewModel(services, () => now);
            try
            {
                vm.LoadSavedWorkspace();
                vm.ConfigureWorkspaceAutosave(null, requireSlot: true);
                vm.SaveWorkspace(null);
                now = 59_999;
                vm.SaveWorkspace(null);
                Assert.False(File.Exists(services.Paths.WorkspaceFile));

                now = 60_000;
                vm.SaveWorkspace(null);
                Assert.True(File.Exists(services.Paths.WorkspaceFile));
                Assert.Contains("Workspace autosave resumed", vm.CurrentNotification?.Message, StringComparison.Ordinal);
            }
            finally { vm.DisposeWorkspaceAutosaveSlot(); }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_nonprivate_linux_state_directory_stays_paused_until_it_is_repaired()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "The private Unix mode check is a Linux route.");
        string root = Path.Combine(Path.GetTempPath(), "filecat-workspace-repair", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(dataRoot: root));
            string directory = services.Paths.SettingsDirectory;
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.UserExecute | UnixFileMode.GroupRead);
            long now = 0;
            var vm = new MainViewModel(services, () => now);
            try
            {
                vm.LoadSavedWorkspace();
                vm.ConfigureWorkspaceAutosave(null, requireSlot: true);
                now = 60_000;
                vm.SaveWorkspace(null);
                Assert.False(File.Exists(services.Paths.WorkspaceFile));

                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                now = 60_001;
                vm.SaveWorkspace(null);
                Assert.False(File.Exists(services.Paths.WorkspaceFile));
                now = 120_000;
                vm.SaveWorkspace(null);
                Assert.True(File.Exists(services.Paths.WorkspaceFile));
            }
            finally
            {
                vm.DisposeWorkspaceAutosaveSlot();
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_recovered_workspace_slot_does_not_replace_state_written_while_it_was_paused()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-workspace-revision", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(dataRoot: root));
            long now = 0;
            var vm = new MainViewModel(services, () => now);
            try
            {
                vm.LoadSavedWorkspace();
                vm.ConfigureWorkspaceAutosave(null, requireSlot: true);
                JsonFileStore.Save(services.Paths.WorkspaceFile, new WorkspaceState(), StateJsonContext.Default.WorkspaceState);
                byte[] newer = File.ReadAllBytes(services.Paths.WorkspaceFile);

                now = 60_000;
                vm.SaveWorkspace(null);
                Assert.Equal(newer, File.ReadAllBytes(services.Paths.WorkspaceFile));
                Assert.DoesNotContain("Workspace autosave resumed", vm.CurrentNotification?.Message, StringComparison.Ordinal);
            }
            finally { vm.DisposeWorkspaceAutosaveSlot(); }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_failed_workspace_write_does_not_replace_state_written_before_its_retry()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-workspace-write-retry", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(dataRoot: root));
            using var slot = WorkspaceAutosaveSlot.Open(services.Paths);
            var vm = new MainViewModel(services);
            try
            {
                var failures = new List<string>();
                services.StateSaveFailed += text => failures.Add(text);
                vm.LoadSavedWorkspace();
                vm.ConfigureWorkspaceAutosave(slot, requireSlot: true);

                // A directory at the destination makes publication fail after the slot was claimed.
                Directory.CreateDirectory(services.Paths.WorkspaceFile);
                vm.SaveWorkspace(null);
                Assert.Single(failures);
                Assert.Contains("window layout", failures[0], StringComparison.Ordinal);
                Directory.Delete(services.Paths.WorkspaceFile);

                JsonFileStore.Save(services.Paths.WorkspaceFile, new WorkspaceState { Name = "Other session" },
                    StateJsonContext.Default.WorkspaceState);
                byte[] newer = File.ReadAllBytes(services.Paths.WorkspaceFile);
                vm.SaveWorkspace(null);

                Assert.Equal(newer, File.ReadAllBytes(services.Paths.WorkspaceFile));
                Assert.DoesNotContain("Workspace autosave resumed", vm.CurrentNotification?.Message, StringComparison.Ordinal);
            }
            finally { vm.DisposeWorkspaceAutosaveSlot(); }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_second_desktop_session_autosaves_to_a_named_workspace()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-workspace-slots-app", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(dataRoot: root));
            string canonical = services.Paths.WorkspaceFile;
            string original = "{\"SchemaVersion\":" + WorkspaceState.CurrentSchema + "}";
            File.WriteAllText(canonical, original);
            using var primary = WorkspaceAutosaveSlot.Open(services.Paths);
            using var second = WorkspaceAutosaveSlot.Open(services.Paths);
            Assert.False(second.IsPrimary);
            var vm = new MainViewModel(services);
            Assert.NotNull(vm.LoadSavedWorkspace());
            vm.ConfigureWorkspaceAutosave(second, requireSlot: true);
            vm.SaveWorkspace(null);
            Assert.Equal(original, File.ReadAllText(canonical));
            Assert.Contains("\"Name\"", File.ReadAllText(second.WorkspacePath), StringComparison.Ordinal);
            Assert.Contains(Path.GetFileNameWithoutExtension(second.WorkspacePath), vm.NamedWorkspaces());

            string settings = File.ReadAllText(services.Paths.SettingsFile);
            string history = File.ReadAllText(services.Paths.HistoryFile);
            services.Settings.Theme = "slot-lost";
            services.History.CommandLine.Add("slot-lost");
            second.Dispose();
            vm.SaveWorkspace(null);
            Assert.Equal(settings, File.ReadAllText(services.Paths.SettingsFile));
            Assert.Equal(history, File.ReadAllText(services.Paths.HistoryFile));

            vm.ConfigureWorkspaceAutosave(null, requireSlot: true);
            vm.SaveWorkspace(null);
            Assert.Equal(original, File.ReadAllText(canonical));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void A_layout_saved_by_a_newer_FileCat_is_not_saved_over()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-v11-workspace", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "data")));
            string file = services.Paths.WorkspaceFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // What a later FileCat could have written: a schema this one does not know, and a field it has never heard of.
            string newer = "{\"SchemaVersion\": " + (WorkspaceState.CurrentSchema + 1) + ", \"SomethingNewer\": {\"kept\": true}}";

            foreach (bool reset in new[] { false, true })
            {
                File.WriteAllText(file, newer);
                File.Delete(file + ".bak");
                var vm = new MainViewModel(services);
                Assert.Null(vm.LoadSavedWorkspace(reset));
                Assert.True(vm.WorkspaceReadOnly);
                // The minute's autosave, twice, and the save on exit.
                vm.SaveWorkspace(null);
                vm.SaveWorkspace(null);
                vm.SaveWorkspace(new WindowPlacement());
                Assert.Equal(newer, File.ReadAllText(file));
                Assert.False(File.Exists(file + ".bak"), "the newer layout was rotated into the backup: it was saved over");
            }

            // The control: a layout of this FileCat's own schema is saved as before.
            File.WriteAllText(file, "{\"SchemaVersion\": " + WorkspaceState.CurrentSchema + "}");
            var current = new MainViewModel(services);
            Assert.NotNull(current.LoadSavedWorkspace());
            Assert.False(current.WorkspaceReadOnly);
            current.SaveWorkspace(null);
            Assert.Contains("\"Name\"", File.ReadAllText(file), StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
