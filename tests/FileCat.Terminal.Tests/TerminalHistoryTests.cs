using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalHistoryTests
{
    [Fact]
    public void Plain_key_history_and_parent_keep_the_panel_in_its_fixture()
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
            string one = Path.Join(source, "one"), two = Path.Join(one, "two");
            Directory.CreateDirectory(two);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Join(source, "root.txt"), "root");
            File.WriteAllText(Path.Join(one, "one.txt"), "one");
            File.WriteAllText(Path.Join(two, "two.txt"), "two");
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(string value) => SpinWait.SpinUntil(() => Frame().Contains(value), TimeSpan.FromSeconds(10));
            static KeyChord Key(string name) => new(name, KeyMods.None);
            void Open(string path)
            {
                session.OnKey(new KeyChord("L", KeyMods.Ctrl), null);
                session.OnKey(new KeyChord("U", KeyMods.Ctrl), null);
                session.OnPaste(path);
                session.OnKey(Key("Enter"), null);
            }

            Assert.True(WaitFor("root.txt"));
            Open(one);
            Assert.True(WaitFor("one.txt"));
            Open(two);
            Assert.True(WaitFor("two.txt"));
            session.OnKey(Key("OpenBracket"), "[");
            Assert.True(WaitFor("one.txt"));
            Assert.Contains("Back 1  Forward 1", Frame());
            session.OnKey(Key("Tab"), null);
            // The other panel has no history: its counts are not shown (L-36).
            Assert.DoesNotContain("Back ", Frame());
            Assert.DoesNotContain("Forward ", Frame());
            session.OnKey(Key("Tab"), null);
            session.OnKey(Key("CloseBracket"), "]");
            Assert.True(WaitFor("two.txt"));
            session.OnKey(Key("Back"), null);
            Assert.True(WaitFor("one.txt"));
            Directory.Delete(two, recursive: true);
            session.OnKey(Key("OpenBracket"), "[");
            Assert.Contains("History location unavailable", Frame());
            Assert.Contains("one.txt", Frame());
            Assert.Empty(Directory.EnumerateFiles(destination));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
