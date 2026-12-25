using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class WorkspaceAutosaveSlotTests
{
    [Fact]
    public void Concurrent_sessions_save_to_distinct_recoverable_slots()
    {
        using var fixture = new Fixture();
        using var primary = WorkspaceAutosaveSlot.Open(fixture.Paths);
        using var other = WorkspaceAutosaveSlot.Open(fixture.Paths);
        Assert.True(primary.IsPrimary);
        Assert.False(other.IsPrimary);
        Assert.Equal(fixture.Paths.WorkspaceFile, primary.WorkspacePath);
        Assert.StartsWith(fixture.Paths.WorkspacesDirectory, other.WorkspacePath, StringComparison.Ordinal);
        Assert.StartsWith("Session ", Path.GetFileName(other.WorkspacePath), StringComparison.Ordinal);
        primary.Verify();
        other.Verify();

        File.WriteAllText(primary.WorkspacePath, "primary state");
        File.WriteAllText(other.WorkspacePath, "other session state");
        Assert.Equal("primary state", File.ReadAllText(primary.WorkspacePath));
        Assert.Equal("other session state", File.ReadAllText(other.WorkspacePath));

        primary.Dispose();
        using var next = OpenReleasedPrimary(fixture.Paths);
        Assert.True(next.IsPrimary);
        Assert.Equal("other session state", File.ReadAllText(other.WorkspacePath));
    }

    [Fact]
    public void A_replaced_unix_lock_cannot_authorize_an_autosave()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix lock names can be replaced while their descriptors remain held.");
        using var fixture = new Fixture();
        using var slot = WorkspaceAutosaveSlot.Open(fixture.Paths);
        string path = Path.Join(fixture.Paths.SettingsDirectory, ".workspace-autosave.lock");
        File.Move(path, path + ".retired");
        File.WriteAllText(path, "replacement");
        Assert.Throws<IOException>(slot.Verify);
    }

    [Fact]
    public void Native_ecryptfs_state_refuses_a_rebound_lower_source()
    {
        string? root = Environment.GetEnvironmentVariable("FILECAT_ECRYPTFS_ACCEPTANCE_ROOT");
        Assert.SkipWhen(!OperatingSystem.IsLinux() || string.IsNullOrEmpty(root),
            "A disposable native ecryptfs mount and root-controlled lower-source rebind are required.");
        var paths = AppPaths.Resolve(dataRoot: root);
        using var primary = WorkspaceAutosaveSlot.Open(paths);
        using var second = WorkspaceAutosaveSlot.Open(paths);
        Assert.True(primary.IsPrimary);
        Assert.False(second.IsPrimary);
        primary.Verify();
        second.Verify();
        WorkspaceAutosaveSlot.WithShortWriterLock(paths.SettingsFile, verify =>
        {
            verify();
            File.WriteAllText(paths.SettingsFile, "encrypted state test");
            verify();
        });

        string ready = Path.Combine(root, "ready");
        string recreated = Path.Combine(root, "recreated");
        string recreatedSeen = Path.Combine(root, "recreated-seen");
        string rebound = Path.Combine(root, "rebound");
        File.WriteAllText(ready, string.Empty);
        WaitFor(recreated);
        Assert.Throws<IOException>(primary.Verify);
        Assert.Throws<IOException>(second.Verify);
        Assert.Throws<IOException>(() => WorkspaceAutosaveSlot.WithShortWriterLock(paths.HistoryFile, _ =>
            File.WriteAllText(paths.HistoryFile, "must refuse")));
        Assert.False(File.Exists(paths.HistoryFile));
        File.WriteAllText(recreatedSeen, string.Empty);
        WaitFor(rebound);
        Assert.Throws<IOException>(primary.Verify);
        Assert.Throws<IOException>(second.Verify);
        Assert.False(File.Exists(paths.HistoryFile));

        static void WaitFor(string marker)
        {
            long deadline = Environment.TickCount64 + 20_000;
            while (!File.Exists(marker) && Environment.TickCount64 < deadline) Thread.Sleep(20);
            Assert.True(File.Exists(marker), "The lower-source rebind control did not resume the test.");
        }
    }

    [Fact]
    public void Native_ecryptfs_state_requires_explicit_qualification()
    {
        string? root = Environment.GetEnvironmentVariable("FILECAT_ECRYPTFS_ACCEPTANCE_ROOT");
        Assert.SkipWhen(!OperatingSystem.IsLinux() || string.IsNullOrEmpty(root),
            "A disposable native ecryptfs mount is required.");
        Assert.Null(Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_ECRYPTFS_STATE"));
        var paths = AppPaths.Resolve(dataRoot: root);
        Assert.Throws<IOException>(() => WorkspaceAutosaveSlot.Open(paths));
        Assert.False(File.Exists(paths.WorkspaceFile));
    }

    [Fact]
    public void Native_ecryptfs_state_refuses_detach_and_reopens_after_remount()
    {
        string? root = Environment.GetEnvironmentVariable("FILECAT_ECRYPTFS_ACCEPTANCE_ROOT");
        string? control = Environment.GetEnvironmentVariable("FILECAT_ECRYPTFS_REMOUNT_CONTROL_ROOT");
        Assert.SkipWhen(!OperatingSystem.IsLinux() || string.IsNullOrEmpty(root) || string.IsNullOrEmpty(control),
            "A disposable native ecryptfs mount and root-controlled remount are required.");
        var paths = AppPaths.Resolve(dataRoot: root);
        var settings = new SharedStateFile<AppSettings>(paths.SettingsFile, StateJsonContext.Default.AppSettings,
            AppSettings.CurrentSchema, () => new AppSettings(), StateFileKind.Settings);
        var before = settings.Load(out _);
        before.Theme = "EcryptfsBeforeRemount";
        settings.Save(before);
        using var original = WorkspaceAutosaveSlot.Open(paths);
        original.Verify();
        string alias = Path.Combine(Path.GetDirectoryName(root)!, "state-alias");
        Directory.CreateSymbolicLink(alias, root);
        string aliasedFile = Path.Combine(alias, "workspaces", "link-probe.json");
        Assert.Throws<IOException>(() => WorkspaceAutosaveSlot.WithShortWriterLock(aliasedFile, _ =>
            File.WriteAllText(aliasedFile, "must refuse")));
        Assert.False(File.Exists(Path.Combine(paths.WorkspacesDirectory, "link-probe.json")));
        File.WriteAllText(Path.Combine(control, "ready"), string.Empty);

        WaitFor("remounted");
        Assert.Throws<IOException>(original.Verify);
        var reopened = new SharedStateFile<AppSettings>(paths.SettingsFile, StateJsonContext.Default.AppSettings,
            AppSettings.CurrentSchema, () => new AppSettings(), StateFileKind.Settings);
        var after = reopened.Load(out StateLoadStatus status);
        Assert.Equal(StateLoadStatus.Loaded, status);
        Assert.Equal("EcryptfsBeforeRemount", after.Theme);
        after.Theme = "EcryptfsAfterRemount";
        reopened.Save(after);
        using var fresh = WorkspaceAutosaveSlot.Open(paths);
        fresh.Verify();
        var persisted = JsonFileStore.Load(paths.SettingsFile, StateJsonContext.Default.AppSettings,
            AppSettings.CurrentSchema, () => new AppSettings(), out status);
        Assert.Equal(StateLoadStatus.Loaded, status);
        Assert.Equal("EcryptfsAfterRemount", persisted.Theme);
        File.WriteAllText(Path.Combine(control, "reopened"), string.Empty);

        WaitFor("detached");
        Assert.Throws<IOException>(original.Verify);
        Assert.Throws<IOException>(fresh.Verify);

        void WaitFor(string marker)
        {
            string path = Path.Combine(control, marker);
            long deadline = Environment.TickCount64 + 20_000;
            while (!File.Exists(path) && Environment.TickCount64 < deadline) Thread.Sleep(20);
            Assert.True(File.Exists(path), $"The ecryptfs {marker} control did not resume the test.");
        }
    }

    /// <summary>
    /// The next session's claim once the primary slot's session has ended. On Unix a process that another test of this run
    /// starts holds a copy of the released lock until its exec closes it (fork copies the open file), so the slot can
    /// still be taken for a moment: macOS CI found it taken once (GitLab pipeline 3168931315). This test asks that the
    /// slot is free again, not that no process of the test run starts in between.
    /// </summary>
    private static WorkspaceAutosaveSlot OpenReleasedPrimary(AppPaths paths)
    {
        long deadline = Environment.TickCount64 + 5_000;
        while (true)
        {
            var slot = WorkspaceAutosaveSlot.Open(paths);
            if (slot.IsPrimary || Environment.TickCount64 >= deadline) return slot;
            slot.Dispose();
            Thread.Sleep(10);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateDirectory(Path.Join(Path.GetTempPath(),
            "filecat-workspace-slots", Guid.NewGuid().ToString("N"))).FullName;
        public AppPaths Paths => _paths ??= AppPaths.Resolve(dataRoot: _root);
        private AppPaths? _paths;
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
