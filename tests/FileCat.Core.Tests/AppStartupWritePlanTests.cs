using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class AppStartupWritePlanTests
{
    [Fact]
    public void Data_root_plan_lists_state_and_runtime_candidates_without_creating_any_folder()
    {
        using var root = new TempDir();
        string data = Path.Combine(root.Path, "not-created");
        string scratch = Path.Combine(data, "scratch-parent");
        var plan = AppPaths.PlanStartup("terminal", dataRoot: data, analysisScratchParent: scratch);
        Assert.False(Directory.Exists(data));
        Assert.Single(plan.Candidates);
        var selected = plan.Candidates[0];
        Assert.Equal(Path.Join(data, "profiles", "terminal"), selected.SettingsDirectory);
        Assert.Equal(Path.Join(data, "profiles", "terminal", "local", "journal"), selected.JournalDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == selected.InstancesDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == selected.JournalDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == selected.LogDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == selected.AnalysisScratchDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == selected.EditSessionsDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == plan.RuntimeTemporaryDirectory);
        if (OperatingSystem.IsLinux())
            Assert.Contains(plan.WriteFolders, entry => entry.Folder == AccountMutationCoordinator.InstalledLinuxRoot);
        Assert.False(Directory.Exists(data));

        var resolved = AppPaths.Resolve("terminal", dataRoot: data, analysisScratchParent: scratch);
        Assert.Equal(selected.SettingsDirectory, resolved.SettingsDirectory);
        Assert.Equal(selected.LocalDirectory, resolved.LocalDirectory);
        Assert.Equal(selected.AnalysisScratchDirectory, resolved.AnalysisScratchDirectory);
    }

    [Fact]
    public void Portable_plan_includes_both_the_probe_and_fallback_without_running_the_probe()
    {
        using var root = new TempDir();
        string install = root.Dir("install");
        File.WriteAllText(Path.Join(install, AppPaths.PortableMarker), string.Empty);
        var plan = AppPaths.PlanStartup("alternate", baseDirectory: install);
        string portable = Path.Join(install, "Data", "profiles", "alternate");
        Assert.Equal(2, plan.Candidates.Count);
        Assert.Equal(portable, plan.Candidates[0].SettingsDirectory);
        Assert.Equal(portable, plan.PortableWriteProbeDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == portable && entry.What == "portable data write probe");
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == plan.Candidates[1].LocalDirectory);
        Assert.False(Directory.Exists(Path.Join(install, "Data")));

        var resolved = AppPaths.Resolve("alternate", baseDirectory: install);
        Assert.Equal(plan.Candidates[0].SettingsDirectory, resolved.SettingsDirectory);
        Assert.Equal(plan.Candidates[0].ListingScratchDirectory, resolved.ListingScratchDirectory);
    }

    [Fact]
    public void Override_plan_includes_private_scratch_and_selected_root_without_startup_writes()
    {
        using var root = new TempDir();
        string data = Path.Combine(root.Path, "override-not-created");
        var plan = AppPaths.PlanStartup("alternate", overrideRoot: data);
        Assert.Single(plan.Candidates);
        Assert.False(Directory.Exists(data));
        Assert.Equal(Path.Join(data, "profiles", "alternate"), plan.Candidates[0].SettingsDirectory);
        Assert.Contains(plan.WriteFolders, entry => entry.Folder == plan.Candidates[0].HexRecoveryDirectory);
        if (AppPaths.UsesRootSession)
        {
            Assert.NotNull(plan.RootSessionParent);
            Assert.True(Path.GetRelativePath(plan.RootSessionParent!, plan.Candidates[0].ListingScratchDirectory)
                is var relative && !relative.StartsWith("..", StringComparison.Ordinal));
        }
        else
        {
            var resolved = AppPaths.Resolve("alternate", overrideRoot: data);
            Assert.Equal(plan.Candidates[0].SettingsDirectory, resolved.SettingsDirectory);
            Assert.Equal(plan.Candidates[0].ListingScratchDirectory, resolved.ListingScratchDirectory);
        }
    }
}
