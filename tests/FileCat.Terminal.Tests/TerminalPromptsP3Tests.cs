using System.Collections.Concurrent;
using System.Formats.Tar;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Remote.Tests;
using FileCat.Transfers;
using Microsoft.Win32;

namespace FileCat.Terminal.Tests;

/// <summary>
/// P3 findings in prompts and long checks: Bulk Rename checks names on disk only after typing pauses, stopping a check the
/// next key makes stale (L-54); every rename prompt opens on the current name with its stem selected and refuses an empty
/// Registry name (L-60); after Quit's W a lasting notice names the way back (L-61); and Shift+F8 says how far its count of
/// a large folder is, and where (L-67).
/// </summary>
public sealed class TerminalPromptsP3Tests
{
    [Fact]
    public void Bulk_rename_checks_names_only_after_typing_pauses_and_stops_a_check_a_key_made_stale()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("bulk-rename-pause");
        for (int i = 0; i < 300; i++) File.WriteAllText(Path.Join(fixture.Source, $"file-{i:D3}.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("file-000.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("300 items will be renamed", StringComparison.Ordinal) ||
            frame.Contains("These rules change no name", StringComparison.Ordinal)), fixture.Frame());
        int opened = session.RenamePreviewChecksForTests;
        Assert.Equal(1, opened);

        // Six keys typed at once into the name mask: one check, for the last rules, not one per key.
        fixture.Type("abcdef");
        Assert.True(fixture.WaitFor(frame => frame.Contains("file-000abcdef.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(opened + 1, session.RenamePreviewChecksForTests);

        // A check under way stops when the next key changes the rules: only the latest rules are checked.
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int holds = 0;
        session.HoldRenamePreviewForTests = () =>
        {
            if (Interlocked.Increment(ref holds) != 1) return;
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        fixture.Type("g");
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        fixture.Type("h");
        release.Set();
        Assert.True(fixture.WaitFor(frame => frame.Contains("file-000abcdefgh.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(opened + 2, session.RenamePreviewChecksForTests);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Server_and_archive_rename_prompts_open_with_the_stem_selected()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/old.txt", "exact bytes");
        using var fixture = new TerminalSessionFixture("rename-stem");
        string tar = Path.Join(fixture.Destination, "notes.tar");
        using (var output = File.Create(tar))
        using (var writer = new TarWriter(output, TarEntryFormat.Ustar))
        using (var content = new MemoryStream("member"u8.ToArray()))
            writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "member.txt") { DataStream = content });
        var session = fixture.Start((files, providers) => new JobManager(files, providers, fixture.Paths!.Journals,
            new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-verify-v2"))]), new NoStorageTransforms(),
            mutationCoordinator: fixture.Paths.MutationOwner));
        session.RegisterRemoteForTests(new FakeConnector(server));
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());

        // An archive member: typing replaced nothing and appended to the whole name.
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("member.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RENAME ARCHIVE MEMBER", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("member.txt", session.FieldTextForTests);
        fixture.Type("renamed");
        Assert.Equal("renamed.txt", session.FieldTextForTests);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());

        // A server file: the whole name was selected, so typing dropped the extension.
        fixture.Key("Tab");
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("trust");
        fixture.Key("O");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal)), fixture.Frame());
        session.OnPaste("secret");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("old.txt", StringComparison.Ordinal) &&
            !frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F2");
        Assert.Contains("RENAME SERVER ITEM", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("old.txt", session.FieldTextForTests);
        fixture.Type("new");
        Assert.Equal("new.txt", session.FieldTextForTests);
        fixture.Key("Escape");
        Assert.NotNull(server.Lookup("/home/user/old.txt", true));
    }

    [Fact]
    public void Registry_value_rename_opens_on_the_name_and_refuses_an_empty_one()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryRenameEmpty-" + Guid.NewGuid().ToString("N");
        using (var key = Registry.CurrentUser.CreateSubKey(fixture)!) key.SetValue("data", "kept");
        try
        {
            using var paths = new WindowsPermissionTerminalTests.WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame()
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(80, 24).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; }, TimeSpan.FromSeconds(15)), Frame());
                Key("S"); session.OnPaste("data"); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("Found \"data\"", StringComparison.Ordinal) ||
                    frame.Contains("Only \"data\"", StringComparison.Ordinal)), Frame());
                Key("F2");
                Assert.True(Wait(frame => frame.Contains("REGISTRY / RENAME VALUE", StringComparison.Ordinal) &&
                    frame.Contains("REG_SZ", StringComparison.Ordinal)), Frame());
                // The current name, selected: typing replaces it.
                Assert.Equal("data", session.FieldTextForTests);
                // Cleared, Enter is refused: an empty name is the (Default) value.
                Key("U", KeyMods.Ctrl);
                Key("Enter");
                string refused = Frame();
                Assert.Contains("REGISTRY / RENAME VALUE", refused, StringComparison.Ordinal);
                Assert.Contains("(Default)", refused, StringComparison.Ordinal);
                Assert.DoesNotContain("REVIEW VALUE RENAME", refused, StringComparison.Ordinal);
                Key("Escape");
                Assert.Empty(session.Jobs);
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void After_quit_when_idle_a_lasting_notice_names_the_way_back_and_new_work_says_why_it_waits()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("quit-when-idle");
        File.WriteAllBytes(Path.Join(fixture.Source, "large.bin"), new byte[8 << 20]);
        File.WriteAllText(Path.Join(fixture.Source, "small.txt"), "small");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("large.bin", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("Home");
        for (int i = 0; i < 4 && !fixture.Frame().Contains("\"large.bin\"", StringComparison.Ordinal); i++) fixture.Key("Down");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 MiB/s", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.Jobs.Any(job => job.State == JobState.Running); },
            TimeSpan.FromSeconds(10)), fixture.Frame());
        fixture.Key("F10");
        fixture.Key("W");
        Assert.Contains("[quits when idle: F10]", fixture.Frame().Split('\n')[0], StringComparison.Ordinal);
        fixture.Key("Escape");
        // On the panels the notice stays on the marks row, whatever the message line says.
        Assert.Contains("[quits when idle: F10]", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Down");
        fixture.Key("F5");
        Assert.Contains("nothing new starts", session.StatusForTests, StringComparison.Ordinal);
        Assert.DoesNotContain("F8 Start", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F8");
        Assert.Contains("nothing new starts", session.StatusForTests, StringComparison.Ordinal);
        fixture.Key("Up");
        Assert.Contains("[quits when idle: F10]", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("[quits when idle: F10]", fixture.Frame(60, 18), StringComparison.Ordinal);
        // F10 shows Quit as it now stands; Enter keeps FileCat open, and new work starts again.
        fixture.Key("F10");
        string quit = fixture.Frame();
        Assert.Contains("Enter keeps it open", quit, StringComparison.Ordinal);
        Assert.Contains("Enter Stay open", quit, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.DoesNotContain("quits when idle", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        session.Jobs.First(job => job.State == JobState.Running).Cancel();
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
    }

    [Fact]
    public void A_permanent_deletion_says_how_far_its_count_of_a_large_folder_is_and_where()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("delete-count-progress");
        string big = Path.Join(fixture.Source, "big");
        foreach (string folder in new[] { "a", "b", "c" })
        {
            Directory.CreateDirectory(Path.Join(big, folder));
            for (int i = 0; i < 40; i++) File.WriteAllText(Path.Join(big, folder, $"f{i:D2}.txt"), "x");
        }
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        string held = Path.Join(big, "b");
        LocalDeleteDraft.ScanFolderForTests = folder =>
        {
            if (folder != held) return;
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        try
        {
            var session = fixture.Start();
            Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("big/", StringComparison.Ordinal)),
                fixture.Frame());
            fixture.Key("Home");
            for (int i = 0; i < 4 && !fixture.Frame().Contains("\"big\"", StringComparison.Ordinal); i++) fixture.Key("Down");
            fixture.Key("F8", KeyMods.Shift);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), fixture.Frame());
            string counting = fixture.Frame();
            Assert.Contains("Checking each item's identity", counting, StringComparison.Ordinal);
            Assert.Contains("inside so far; reading", counting, StringComparison.Ordinal);
            Assert.Contains("big/b", counting, StringComparison.Ordinal);
            release.Set();
            Assert.True(fixture.WaitFor(frame => frame.Contains("In folders:", StringComparison.Ordinal)), fixture.Frame());
            Assert.DoesNotContain("so far; reading", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Escape");
            Assert.True(Directory.Exists(big));
        }
        finally
        {
            release.Set();
            LocalDeleteDraft.ScanFolderForTests = null;
        }
    }
}
