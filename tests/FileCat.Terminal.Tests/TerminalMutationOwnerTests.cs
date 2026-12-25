using System.Collections.Concurrent;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

public sealed class TerminalMutationOwnerTests
{
    [Fact]
    public void Interrupted_copy_cleanup_keeps_owner_during_prompt_and_releases_it_on_escape()
    {
        LinuxX64Lanes.Require("Reviewed cleanup of an interrupted copy");
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
        {
            Assert.Skip("The private cleanup fixture requires an ordinary Linux account.");
            return;
        }
        string root = Path.Join("/tmp", "filecat-terminal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            Directory.CreateDirectory(Path.Join(root, "src"));
            Directory.CreateDirectory(Path.Join(root, "dst"));
            string source = Path.Join(root, "src", "a.bin");
            string artifact = Path.Join(root, "dst", "a.bin");
            File.WriteAllBytes(source, "A\0a"u8.ToArray());
            File.WriteAllBytes(artifact, "A"u8.ToArray());
            using var paths = PrototypePaths.Open(root);
            using (var opened = File.OpenHandle(artifact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                string? birth = UnixFiles.LinuxBirthStamp(opened);
                if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); return; }
                string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(opened)).Identity.ToString();
                var request = new JobRequest
                {
                    Kind = JobKind.Copy,
                    Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                    Destination = Location.FileSystem(paths.Right),
                };
                using var journal = JobJournal.Create(paths.Journals,
                    new Job(request, LocalizedText.Rendered("Incomplete direct copy"), "device", [source], [artifact]));
                journal.CopyArtifactCreated(source, artifact, artifact, identity, birth, 3);
            }
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            using var peer = new AccountMutationCoordinator(paths.CoordinationRoot);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            bool WaitFor(string value) => SpinWait.SpinUntil(() =>
            {
                Drain();
                return session.Render(80, 24).AsMonospaceText().Contains(value, StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(10));
            static KeyChord Key(string name) => new(name, KeyMods.None);

            session.OnKey(Key("F12"), null);
            session.OnKey(Key("I"), null);
            Assert.True(WaitFor("Named artifacts 1"));
            session.OnKey(Key("C"), null);
            Assert.True(WaitFor("Delete incomplete copy artifact?"));
            Assert.Null(peer.TryAcquire());
            Assert.True(File.Exists(artifact));

            session.OnKey(Key("Escape"), null);
            using (var peerLease = peer.TryAcquire()) Assert.NotNull(peerLease);
            session.OnKey(Key("C"), null);
            Assert.True(WaitFor("Delete incomplete copy artifact?"));
            // The one rule (M-44): delete typed, in any case, then Enter; D alone types a letter.
            foreach (char c in "Delete")
                session.OnKey(new KeyChord(char.ToUpperInvariant(c).ToString(), char.IsUpper(c) ? KeyMods.Shift : KeyMods.None), c.ToString());
            session.OnKey(Key("Enter"), null);
            Assert.True(WaitFor("The reviewed incomplete artifact was removed"));
            Assert.False(File.Exists(artifact));
            Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(source));
            using (var peerLease = peer.TryAcquire()) Assert.NotNull(peerLease);
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void F5_refuses_a_peer_claim_before_creating_a_destination_or_journal_then_succeeds_after_release()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The private terminal fixture requires Linux.");
            return;
        }
        string root = Path.Join("/tmp", "filecat-terminal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src");
            string target = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(target);
            byte[] bytes = "held source bytes"u8.ToArray();
            File.WriteAllBytes(Path.Join(source, "a.txt"), bytes);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            bool WaitFor(string text) => SpinWait.SpinUntil(() =>
            {
                Drain();
                return session.Render(80, 24).AsMonospaceText().Contains(text, StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(10));
            static KeyChord Key(string name) => new(name, KeyMods.None);

            Assert.True(WaitFor("a.txt"));
            session.OnKey(Key("End"), null);
            using (var competing = new AccountMutationCoordinator(paths.CoordinationRoot))
            using (var lease = competing.TryAcquire())
            {
                Assert.NotNull(lease);
                session.OnKey(Key("F5"), null);
                Assert.True(WaitFor("F8 Start"));
                session.OnKey(Key("F8"), null);
                Assert.True(WaitFor("Another FileCat session is changing files"));
                Assert.False(File.Exists(Path.Join(target, "a.txt")));
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            }

            session.OnKey(Key("F5"), null);
            Assert.True(WaitFor("F8 Start"));
            session.OnKey(Key("F8"), null);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Drain();
                return !session.HasActiveWork && File.Exists(Path.Join(target, "a.txt"));
            }, TimeSpan.FromSeconds(10)));
            Assert.Equal(bytes, File.ReadAllBytes(Path.Join(target, "a.txt")));
            Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
