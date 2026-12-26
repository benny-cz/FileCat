using System.Diagnostics;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class AccountMutationCoordinatorTests
{
    [Fact]
    public async Task Installed_account_claim_survives_host_disposal_and_releases_after_peer_process_death()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux machine and account admission."); return; }
        using var root = new TempDir();
        string guardRoot = root.Dir("guard");
        foreach (string name in new[] { "filecat-launch-v1.admission", "filecat-launch-v1.active" })
        {
            string file = Path.Join(guardRoot, name);
            File.WriteAllBytes(file, []);
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        string parent = root.Dir("account-parent");
        File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string accountRoot = Path.Join(parent, "filecat-mutation-v1");
        string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness");
        Assert.True(File.Exists(harness), "The published Linux crash harness is required.");
        var start = new ProcessStartInfo(harness)
        { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--account-owner-hold");
        start.ArgumentList.Add(guardRoot);
        start.ArgumentList.Add(accountRoot);
        using var child = Process.Start(start) ?? throw new IOException("The account owner holder did not start.");
        try
        {
            string? ready = await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)
                .AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal("ACCOUNT_HELD", ready);
            using var permit = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId);
            using var peer = AccountMutationCoordinator.OpenAfterPermit(permit, accountRoot);
            Assert.Null(peer.TryAcquire());
            child.Kill(entireProcessTree: true);
            Assert.True(child.WaitForExit(10_000));
            using var recovered = Assert.IsType<AccountMutationCoordinator.Lease>(peer.TryAcquire());
            recovered.Verify();
            permit.Dispose();
            using var scanner = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId);
            Assert.False(scanner.TryEnterScan());
            recovered.Dispose();
            Assert.True(scanner.TryEnterScan());
        }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(10_000); }
        }
    }

    [Fact]
    public void Direct_mutation_blocks_a_peer_profile_until_its_owned_call_finishes()
    {
        using var root = new TempDir();
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        using var firstOwner = new AccountMutationCoordinator(coordination);
        using var secondOwner = new AccountMutationCoordinator(coordination);
        var first = Manager(AppPaths.Resolve("First", dataRoot: root.Path), firstOwner);
        var second = Manager(AppPaths.Resolve("Second", dataRoot: root.Path), secondOwner);
        using (var direct = first.BeginDirectMutation())
        {
            Assert.NotNull(direct);
            Assert.Throws<IOException>(() => second.BeginDirectMutation());
            direct.Verify();
        }
        using var later = second.BeginDirectMutation();
        Assert.NotNull(later);
    }

    [Fact]
    public void Queued_job_owns_mutation_admission_across_profiles_until_canceled()
    {
        using var root = new TempDir();
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        var firstPaths = AppPaths.Resolve("First", dataRoot: root.Path);
        var secondPaths = AppPaths.Resolve("Second", dataRoot: root.Path);
        using var firstOwner = new AccountMutationCoordinator(coordination);
        using var secondOwner = new AccountMutationCoordinator(coordination);
        var first = Manager(firstPaths, firstOwner);
        var second = Manager(secondPaths, secondOwner);
        first.MaxConcurrent = second.MaxConcurrent = 0;
        string target = root.Dir("output");
        var job = first.Submit(Mkdir(target, "first"));
        Assert.Equal(JobState.Queued, job.State);
        Assert.Throws<IOException>(() => second.Submit(Mkdir(target, "second")));
        Assert.Empty(second.Jobs);
        Assert.False(Directory.Exists(Path.Join(target, "first")));

        job.Cancel();
        first.Schedule();
        Assert.Equal(JobState.Canceled, job.State);
        var later = second.Submit(Mkdir(target, "second"));
        Assert.Equal(JobState.Queued, later.State);
        later.Cancel();
        second.Schedule();
    }

    [Fact]
    public async Task A_worker_handoff_keeps_the_account_owner_until_journal_and_job_retire()
    {
        using var root = new TempDir();
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        var firstPaths = AppPaths.Resolve("First", dataRoot: root.Path);
        var secondPaths = AppPaths.Resolve("Second", dataRoot: root.Path);
        using var firstOwner = new AccountMutationCoordinator(coordination);
        using var secondOwner = new AccountMutationCoordinator(coordination);
        var first = Manager(firstPaths, firstOwner);
        var second = Manager(secondPaths, secondOwner);
        second.MaxConcurrent = 0;
        string target = root.Dir("output");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var finished = new TaskCompletionSource<JobState>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.JobFinished += job => finished.TrySetResult(job.State);
        first.StartWorker = thread =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken))
                throw new TimeoutException("The handoff fixture was not released.");
            thread.Start();
        };
        try
        {
            Task<Job> submit = Task.Run(() => first.Submit(Mkdir(target, "first")));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Throws<IOException>(() => second.Submit(Mkdir(target, "second")));
            release.Set();
            var job = await submit.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(JobState.Completed, await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(Directory.Exists(Path.Join(target, "first")));
            var later = second.Submit(Mkdir(target, "second"));
            later.Cancel();
            second.Schedule();
        }
        finally { release.Set(); }
    }

    [Fact]
    public void A_sync_group_keeps_one_account_owner_for_every_unfinished_child()
    {
        using var root = new TempDir();
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        var firstPaths = AppPaths.Resolve("First", dataRoot: root.Path);
        var secondPaths = AppPaths.Resolve("Second", dataRoot: root.Path);
        using var firstOwner = new AccountMutationCoordinator(coordination);
        using var secondOwner = new AccountMutationCoordinator(coordination);
        var first = Manager(firstPaths, firstOwner);
        var second = Manager(secondPaths, secondOwner);
        first.MaxConcurrent = second.MaxConcurrent = 0;
        string source = root.File("source/item.txt", "keep");
        string target = root.Dir("output");
        string stale = root.File("output/stale.txt", "still here");
        var group = first.SubmitSyncGroup([
            new JobRequest
            {
                Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(target), Mode = QueueMode.Queue,
            },
            new JobRequest
            {
                Kind = JobKind.Delete, Sources = [ItemRef.ForFileSystemPath(stale, EntryKind.File)],
                Mode = QueueMode.Queue,
            },
        ], Path.GetDirectoryName(source)!, target, LocalizedText.Foreign("copy then remove"));
        Assert.All(group.Steps, job => Assert.Equal(JobState.Queued, job.State));
        Assert.Throws<IOException>(() => second.Submit(Mkdir(target, "peer")));
        group.Stop();
        Assert.All(group.Steps, job => Assert.Equal(JobState.Canceled, job.State));
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(stale));
        var peer = second.Submit(Mkdir(target, "peer"));
        peer.Cancel();
        second.Schedule();
    }

    [Fact]
    public void One_process_can_hold_multiple_jobs_while_a_peer_is_refused_until_the_last_retires()
    {
        using var root = new TempDir();
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        using var first = new AccountMutationCoordinator(coordination);
        using var peer = new AccountMutationCoordinator(coordination);
        var job = Assert.IsType<AccountMutationCoordinator.Lease>(first.TryAcquire());
        var pendingDecision = Assert.IsType<AccountMutationCoordinator.Lease>(first.TryAcquire());
        job.Verify();
        Assert.Null(peer.TryAcquire());
        job.Dispose();
        Assert.Null(peer.TryAcquire());
        pendingDecision.Verify();
        pendingDecision.Dispose();
        using var next = Assert.IsType<AccountMutationCoordinator.Lease>(peer.TryAcquire());
        next.Verify();
    }

    [Fact]
    public void Closing_a_process_owner_keeps_its_live_operation_claim()
    {
        using var root = new TempDir();
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        using var first = new AccountMutationCoordinator(coordination);
        using var peer = new AccountMutationCoordinator(coordination);
        var job = Assert.IsType<AccountMutationCoordinator.Lease>(first.TryAcquire());
        first.Dispose();
        Assert.Null(peer.TryAcquire());
        job.Verify();
        Assert.Throws<ObjectDisposedException>(() => first.TryAcquire());
        job.Dispose();
        // A concurrent process spawn may briefly delay observable lock release. The released owner's
        // kernel claim must become available promptly, without trusting a fixed scheduling interval.
        AccountMutationCoordinator.Lease? next = null;
        Assert.True(SpinWait.SpinUntil(() => (next = peer.TryAcquire()) is not null, TimeSpan.FromSeconds(2)));
        using (next) next!.Verify();
    }

    [Fact]
    public void An_unavailable_or_nonlocal_root_cannot_grant_mutation_authority()
    {
        using var root = new TempDir();
        using var missing = new AccountMutationCoordinator(Path.Join(root.Path, "missing"));
        Assert.ThrowsAny<IOException>(() => missing.TryAcquire());
    }

    [Fact]
    public void Linux_account_root_is_created_only_under_a_valid_machine_permit()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux machine and account admission."); return; }
        using var root = new TempDir();
        string guardRoot = root.Dir("guard");
        foreach (string name in new[] { "filecat-launch-v1.admission", "filecat-launch-v1.active" })
        {
            string file = Path.Join(guardRoot, name);
            File.WriteAllBytes(file, []);
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        string parent = root.Dir("account-parent");
        File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string candidate = Path.Join(parent, "filecat-mutation-v1");
        using (var expired = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId))
        {
            expired.Dispose();
            Assert.Throws<ObjectDisposedException>(() => AccountMutationCoordinator.OpenAfterPermit(expired, candidate));
            Assert.False(Directory.Exists(candidate));
        }
        using (var scanning = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId))
        {
            Assert.True(scanning.TryEnterScan());
            Assert.Throws<IOException>(() => AccountMutationCoordinator.OpenAfterPermit(scanning, candidate));
            Assert.False(Directory.Exists(candidate));
        }
        using var permit = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId);
        using (var heldParent = LinuxCopyArtifact.OpenAbsoluteDirectory(parent))
        {
            if (!MachineLaunchGuard.IsTmpfs(heldParent))
            {
                string wrongVolume = Path.Join(parent, "requires-tmpfs");
                Assert.Throws<IOException>(() => AccountMutationCoordinator.OpenAfterPermit(permit, wrongVolume, requireTmpfs: true));
                Assert.False(Directory.Exists(wrongVolume));
            }
        }
        using var owner = AccountMutationCoordinator.OpenAfterPermit(permit, candidate);
        Assert.True(Directory.Exists(candidate));
        Assert.Equal(UnixPermissions.CurrentUserId, UnixFiles.Stat(candidate)?.Owner);
        Assert.Equal(0x1c0u, UnixFiles.Stat(candidate)?.Mode);
        using var lease = Assert.IsType<AccountMutationCoordinator.Lease>(owner.TryAcquire());
        lease.Verify();

        string replacedCandidate = Path.Join(parent, "replaced-mutation-v1");
        using var replaced = AccountMutationCoordinator.OpenAfterPermit(permit, replacedCandidate);
        Directory.Move(replacedCandidate, replacedCandidate + ".old");
        Directory.CreateDirectory(replacedCandidate, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Throws<IOException>(() => replaced.TryAcquire());

        string damagedCandidate = Path.Join(parent, "damaged-mutation-v1");
        string active = Path.Join(guardRoot, "filecat-launch-v1.active");
        File.Move(active, active + ".old");
        File.WriteAllBytes(active, []);
        File.SetUnixFileMode(active, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.Throws<IOException>(() => AccountMutationCoordinator.OpenAfterPermit(permit, damagedCandidate));
        Assert.False(Directory.Exists(damagedCandidate));
        File.Delete(active);
        File.Move(active + ".old", active);
        permit.Dispose();
        lease.Verify(); // A live job still retains the machine lease after the UI host closes.
        Assert.Throws<ObjectDisposedException>(() => owner.TryAcquire());
        lease.Dispose();
        using var next = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId);
        Assert.True(next.TryEnterScan());
    }

    [Fact]
    public void Replacing_a_unix_lock_name_invalidates_its_owner()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows pins the lock name with non-delete sharing.");
        using var root = new TempDir();
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        using var first = new AccountMutationCoordinator(coordination);
        using var job = Assert.IsType<AccountMutationCoordinator.Lease>(first.TryAcquire());
        string named = Path.Join(coordination, ".filecat-mutation-owner-v1.lock");
        File.Move(named, named + ".retired");
        File.WriteAllText(named, "replacement");
        Assert.Throws<IOException>(job.Verify);
        Assert.Throws<IOException>(() => first.TryAcquire());
    }

    private static JobManager Manager(AppPaths paths, AccountMutationCoordinator owner)
    {
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        return new JobManager(new PortableFileOperations(), providers, paths.JournalDirectory,
            ArchiveJobBackends.Empty, new NoStorageTransforms(), mutationCoordinator: owner);
    }

    private static JobRequest Mkdir(string parent, string name) => new()
    {
        Kind = JobKind.CreateDirectory, Destination = Location.FileSystem(parent), NewName = name,
    };
}
