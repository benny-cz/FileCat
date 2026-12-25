using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalSortTests
{
    [Fact]
    public void Shared_sort_chords_and_plain_key_menu_reorder_only_the_active_panel()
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
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(Path.Join(root, "dst"));
            File.WriteAllText(Path.Join(source, "a.txt"), "a");
            File.WriteAllText(Path.Join(source, "z.txt"), "zzzz");
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));

            Assert.True(WaitFor(frame => frame.Contains("a.txt") && frame.Contains("z.txt")));
            session.OnKey(new KeyChord("F6", KeyMods.Ctrl), null);
            Assert.True(WaitFor(frame => frame.Contains("[size↓]") && frame.IndexOf("z.txt", StringComparison.Ordinal) <
                frame.IndexOf("a.txt", StringComparison.Ordinal)));
            session.OnKey(new KeyChord("O", KeyMods.None), "o");
            Assert.Contains("ORDER / ACTIVE PANEL", Frame());
            session.OnKey(new KeyChord("R", KeyMods.None), "r");
            Assert.True(WaitFor(frame => frame.Contains("[size↑]") && frame.IndexOf("a.txt", StringComparison.Ordinal) <
                frame.IndexOf("z.txt", StringComparison.Ordinal)));
            session.OnKey(new KeyChord("O", KeyMods.None), "o");
            session.OnKey(new KeyChord("T", KeyMods.None), "t");
            Assert.Contains("[time↓]", Frame());
            Assert.Contains("[name↑]", Frame()); // The target panel keeps its own sort.
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
