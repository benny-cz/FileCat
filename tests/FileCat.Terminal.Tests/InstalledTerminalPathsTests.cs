using System.Collections.Concurrent;
using System.Runtime.Versioning;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

[SupportedOSPlatform("linux")]
public sealed class InstalledTerminalPathsTests
{
    [Fact]
    public void Guarded_default_home_F5_uses_isolated_state_and_commits_matching_bytes()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        string? isolatedHome = Environment.GetEnvironmentVariable("FILECAT_TEST_GUARDED_DEFAULT_ROOT");
        if (isolatedHome is null)
        { Assert.Skip("Run with a disposable HOME and FILECAT_TEST_GUARDED_DEFAULT_ROOT."); return; }
        using var fixture = new Fixture();
        byte[] sourceBytes = "A\0a"u8.ToArray();
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), sourceBytes);
        using var paths = InstalledTerminalPaths.Open(
            LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
            null, fixture.Source, fixture.Destination, "guarded-default-test");
        Assert.StartsWith(isolatedHome + '/', paths.Journals, StringComparison.Ordinal);
        Assert.StartsWith(isolatedHome + '/', paths.Scratch, StringComparison.Ordinal);
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using (var session = new LocalTerminalSession(paths, owner))
        {
            paths.CompleteStartup();
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);
            Assert.True(WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
            Key("End");
            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Assert.True(WaitFor(_ => File.Exists(Path.Join(fixture.Destination, "a.bin")) && !session.HasActiveWork));
            owner.Stop();
        }
        Assert.Equal(sourceBytes, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Guarded_local_panels_share_the_installed_owner_and_complete_a_reviewed_F5()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        byte[] sourceBytes = "A\0a"u8.ToArray();
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), sourceBytes);
        using var paths = InstalledTerminalPaths.Open(
            LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
            fixture.Data, fixture.Source, fixture.Destination, "terminal-test");
        using var peerGuard = fixture.OpenGuard();
        using var peer = AccountMutationCoordinator.OpenAfterPermit(peerGuard, fixture.AccountRoot);
        Assert.Null(peer.TryAcquire()); // startup still owns the account before the UI is ready

        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using (var session = new LocalTerminalSession(paths, owner))
        {
            paths.CompleteStartup();
            // The first panel's initial listing may briefly hold the account after startup.
            // A cooperating launch waits for that in-flight operation to release its claim.
            using (var secondLaunch = LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false,
                fixture.AccountRoot, ownerWait: TimeSpan.FromSeconds(2)))
            {
                secondLaunch.VerifyStartupClaim();
                secondLaunch.ReleaseStartupClaim();
            }
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);

            Assert.True(WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
            using (var browsingPeer = peer.TryAcquire())
            {
                Assert.NotNull(browsingPeer);
                Assert.False(peerGuard.TryEnterScan());
                using (var listing = new EntryStore(paths.ListingScratch, 1))
                {
                    listing.Append(new EntryData("private.bin", EntryKind.File, 1));
                    Assert.True(listing.IsSpilled);
                    Assert.Equal("private.bin", listing[0].Name);
                }
                Key("End");
                Key("F5");
                Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
                    frame.Contains("a.bin", StringComparison.Ordinal)));
                Key("F8");
                Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Destination));
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            }
            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Assert.True(WaitFor(_ => File.Exists(Path.Join(fixture.Destination, "a.bin")) && !session.HasActiveWork));
            Assert.Equal(sourceBytes, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
            string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
            using (var afterJob = peer.TryAcquire()) Assert.NotNull(afterJob);
            owner.Stop();
        }
        using (var afterSession = peer.TryAcquire()) Assert.NotNull(afterSession);
        string scratch = paths.Scratch;
        paths.Dispose();
        Assert.False(Directory.Exists(scratch));
    }

    [Fact]
    public void A_starting_folder_named_through_a_link_opens_its_real_folder_and_says_so()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        string link = fixture.Source + "-link";
        File.CreateSymbolicLink(link, fixture.Source);
        try
        {
            using var paths = InstalledTerminalPaths.Open(
                LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
                fixture.Data, link, fixture.Destination, "terminal-test");
            // The third review: --left through a link refused the start (macOS /tmp is one). The real folder opens.
            Assert.Equal(fixture.Source, paths.Left);
            Assert.Contains("--left", paths.StartupNotice, StringComparison.Ordinal);
            Assert.Contains("leads through a link", paths.StartupNotice, StringComparison.Ordinal);
        }
        finally { File.Delete(link); }
    }

    [Fact]
    public void Unowned_data_root_refuses_before_creating_profile_or_scratch()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        File.SetUnixFileMode(fixture.Data, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        Assert.Throws<IOException>(() => InstalledTerminalPaths.Open(
            LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
            fixture.Data, fixture.Source, fixture.Destination, "terminal-test"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Data));
    }

    [Fact]
    public void Linked_profile_parent_refuses_before_writing_outside_the_private_data_root()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        string outside = Path.Join(fixture.Root, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Join(fixture.Data, "profiles"), outside);
        Assert.Throws<IOException>(() => InstalledTerminalPaths.Open(
            LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
            fixture.Data, fixture.Source, fixture.Destination, "terminal-test"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Fact]
    public void Replaced_journal_directory_refuses_F5_before_destination_or_outside_writes()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), "A\0a"u8.ToArray());
        using var paths = InstalledTerminalPaths.Open(
            LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
            fixture.Data, fixture.Source, fixture.Destination, "terminal-test");
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        paths.CompleteStartup();
        void Drain() { while (pending.TryDequeue(out var action)) action(); }
        string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
        bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
        void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);
        Assert.True(WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
        string moved = Path.Join(fixture.Root, "moved-journals");
        string outside = Path.Join(fixture.Root, "outside");
        Directory.CreateDirectory(outside);
        Directory.Move(paths.Journals, moved);
        Directory.CreateSymbolicLink(paths.Journals, outside);
        try
        {
            Key("End");
            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Assert.True(WaitFor(frame => frame.Contains("Failed", StringComparison.Ordinal)));
            Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Destination));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
            Assert.Empty(Directory.EnumerateFileSystemEntries(moved));
            Key("F12");
            Key("I");
            Assert.True(WaitFor(frame => frame.Contains("Scan failed:", StringComparison.Ordinal) && !frame.Contains("No interrupted jobs found", StringComparison.Ordinal)));
        }
        finally
        {
            owner.Stop();
            File.Delete(paths.Journals);
            Directory.Move(moved, paths.Journals);
        }
    }

    [Fact]
    public void Large_guarded_F5_has_a_durable_visible_journal_and_no_finished_manifest()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        for (int i = 0; i < 140; i++)
            File.WriteAllText(Path.Join(fixture.Source, $"item-{i:D3}.bin"), i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var paths = InstalledTerminalPaths.Open(
            LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
            fixture.Data, fixture.Source, fixture.Destination, "terminal-test");
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using (var session = new LocalTerminalSession(paths, owner))
        {
            paths.CompleteStartup();
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(20));
            void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);
            Assert.True(WaitFor(frame => frame.Contains("item-000.bin", StringComparison.Ordinal)));
            Key("A", KeyMods.Ctrl);
            Assert.Contains("140 marked", Frame(), StringComparison.Ordinal);
            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Assert.True(WaitFor(_ => File.Exists(Path.Join(fixture.Destination, "item-139.bin")) && !session.HasActiveWork));
            Assert.Equal("139", File.ReadAllText(Path.Join(fixture.Destination, "item-139.bin")));
            Assert.Equal("139", File.ReadAllText(Path.Join(fixture.Source, "item-139.bin")));
            owner.Stop();
        }
        string journal = Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(journal), StringComparison.Ordinal);
        Assert.False(File.Exists(JobJournal.ManifestPathOf(journal)));
        Assert.Equal(0x180u, UnixFiles.Stat(journal)?.Mode);
        paths.HeldJournals.VerifyNamed();
    }

    [Fact]
    public void A_start_waits_while_another_session_holds_the_account_owner_and_refuses_only_after_the_wait()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        using var holderGuard = fixture.OpenGuard();
        using var holder = AccountMutationCoordinator.OpenAfterPermit(holderGuard, fixture.AccountRoot);
        var held = holder.TryAcquire();
        Assert.NotNull(held);

        int announced = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var refusal = Assert.Throws<IOException>(() => LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false,
            fixture.AccountRoot, TimeSpan.FromMilliseconds(600), () => announced++));
        Assert.True(clock.ElapsedMilliseconds >= 600, clock.ElapsedMilliseconds + " ms");
        Assert.Equal(1, announced);
        Assert.Contains("still changing files for this account", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Data));

        // The other session finishes its startup (or short job) while this start waits: this start proceeds.
        var release = new Thread(() => { Thread.Sleep(400); held!.Dispose(); });
        release.Start();
        try
        {
            using var admitted = LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false,
                fixture.AccountRoot, TimeSpan.FromSeconds(10));
            admitted.VerifyStartupClaim();
            Assert.Null(holder.TryAcquire());
        }
        finally { release.Join(); }
        using (var afterwards = holder.TryAcquire()) Assert.NotNull(afterwards);
    }

    [Fact]
    public void A_census_that_finds_a_starting_peer_looks_again_and_refuses_a_lasting_one_after_the_grace()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary Linux account and kernel guard are required."); return; }
        using var fixture = new Fixture();
        // An uncoordinated FileCat that stays refuses once the grace has passed, before any account write.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var refusal = Assert.Throws<IOException>(() => LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => true,
            fixture.AccountRoot, censusGrace: TimeSpan.FromMilliseconds(500)));
        Assert.True(clock.ElapsedMilliseconds >= 500, clock.ElapsedMilliseconds + " ms");
        Assert.Contains("Another FileCat process is running", refusal.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(fixture.AccountRoot));

        // A peer started at the same moment is seen without the guard twice, then holding it.
        int censuses = 0;
        using (var admitted = LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => ++censuses <= 2 ? true : false,
            fixture.AccountRoot, censusGrace: TimeSpan.FromSeconds(5)))
            admitted.VerifyStartupClaim();
        Assert.Equal(3, censuses);

        // A first census that takes longer than the grace refuses nobody by itself.
        censuses = 0;
        using (var admitted = LaunchAdmission.OpenFixture(fixture.OpenGuard(),
            () =>
            {
                if (++censuses > 1) return false;
                Thread.Sleep(300);
                return true;
            }, fixture.AccountRoot, censusGrace: TimeSpan.FromMilliseconds(200)))
            admitted.VerifyStartupClaim();
        Assert.Equal(2, censuses);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-installed-terminal-").FullName;
        internal string Root => _root;
        internal string Source => Path.Join(_root, "src");
        internal string Destination => Path.Join(_root, "dst");
        internal string Data => Path.Join(_root, "data");
        internal string AccountRoot => Path.Join(_root, "account", "filecat-mutation-v1");

        internal Fixture()
        {
            foreach (string leaf in new[] { "filecat-launch-v1.admission", "filecat-launch-v1.active" })
            {
                string path = Path.Join(_root, leaf);
                File.WriteAllBytes(path, []);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }
            foreach (string folder in new[] { Source, Destination, Data, Path.GetDirectoryName(AccountRoot)! })
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        internal MachineLaunchGuard OpenGuard() => MachineLaunchGuard.OpenFixture(_root, UnixPermissions.CurrentUserId);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
