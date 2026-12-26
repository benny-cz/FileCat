using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalWatchTests
{
    [Fact]
    public void Active_panel_reconciles_external_changes_and_inactive_panel_catches_up_on_return()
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
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));

            Assert.True(WaitFor(frame => frame.Contains("ACTIVE") && frame.Contains("TARGET")));
            File.WriteAllText(Path.Join(source, "watched.txt"), "first");
            Assert.True(WaitFor(frame => frame.Contains("watched.txt")));

            session.OnKey(new KeyChord("Tab", KeyMods.None), null);
            File.WriteAllText(Path.Join(source, "on-return.txt"), "second");
            Assert.DoesNotContain("on-return.txt", Frame());
            session.OnKey(new KeyChord("Tab", KeyMods.None), null);
            Assert.True(WaitFor(frame => frame.Contains("on-return.txt")));
            Assert.Empty(Directory.EnumerateFiles(destination));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
