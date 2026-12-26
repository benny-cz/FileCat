using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalCreateItemTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void F7_or_T_creates_one_reviewed_literal_item_or_refuses_a_changed_parent_or_name(
        bool file, bool replaceParent, bool collide)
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
            string source = Path.Join(root, "src"), destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(string value) => SpinWait.SpinUntil(() => Frame().Contains(value), TimeSpan.FromSeconds(10));
            bool JournalEnded(string state) => SpinWait.SpinUntil(() =>
            {
                Drain();
                try { return Directory.EnumerateFiles(paths.Journals, "job-*.fcj")
                    .Any(file => File.ReadAllText(file).Contains("\"state\":\"" + state + "\"", StringComparison.Ordinal)); }
                catch (IOException) { return false; }
            }, TimeSpan.FromSeconds(10));

            Assert.True(WaitFor("ACTIVE"));
            session.OnKey(new KeyChord(file ? "T" : "F7", KeyMods.None), null);
            const string name = "nerd\\ stash ";
            session.OnPaste(name);
            Assert.True(WaitFor("Ready."));
            Assert.False(File.Exists(Path.Join(source, name)));
            Assert.False(Directory.Exists(Path.Join(source, name)));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));

            if (file)
            {
                session.OnKey(new KeyChord("Escape", KeyMods.None), null);
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
                session.OnKey(new KeyChord("T", KeyMods.None), null);
                session.OnPaste(name);
                Assert.True(WaitFor("Ready."));
            }

            if (replaceParent)
            {
                Directory.Move(source, Path.Join(root, "old-src"));
                Directory.CreateDirectory(source);
                File.WriteAllText(Path.Join(source, "sentinel"), "keep");
            }
            if (collide) File.WriteAllText(Path.Join(source, name), "existing");
            session.OnKey(new KeyChord("Enter", KeyMods.None), null);
            Assert.True(JournalEnded(replaceParent || collide ? "Failed" : "Completed"));
            Assert.Equal(!replaceParent, file ? File.Exists(Path.Join(source, name)) : Directory.Exists(Path.Join(source, name)));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            if (replaceParent)
            {
                Assert.Equal("keep", File.ReadAllText(Path.Join(source, "sentinel")));
                Assert.False(File.Exists(Path.Join(root, "old-src", name)));
                Assert.False(Directory.Exists(Path.Join(root, "old-src", name)));
            }
            else
            {
                if (collide) Assert.Equal("existing", File.ReadAllText(Path.Join(source, name)));
                else if (file) Assert.Equal(0, new FileInfo(Path.Join(source, name)).Length);
                Assert.True(WaitFor(TerminalText.Evidence(name)));
            }
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
