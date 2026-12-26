using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalMoveTests
{
    [Fact]
    public void F6_reviews_an_ordinary_file_before_moving_it_and_escape_leaves_both_panels_unchanged()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-terminal-move-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src"), destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            byte[] content = "A\0a"u8.ToArray();
            string from = Path.Join(source, "a.bin"), to = Path.Join(destination, "a.bin");
            File.WriteAllBytes(from, content);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);

            Assert.True(WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
            Key("End");
            Key("F6");
            Assert.True(WaitFor(frame => frame.Contains("Move 1 item", StringComparison.Ordinal) &&
                frame.Contains("F8 Start", StringComparison.Ordinal) && frame.Contains("a.bin", StringComparison.Ordinal)));
            Assert.Equal(content, File.ReadAllBytes(from));
            Assert.False(File.Exists(to));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            Key("Escape");
            Assert.Equal(content, File.ReadAllBytes(from));
            Assert.False(File.Exists(to));

            Key("F6");
            Assert.True(WaitFor(frame => frame.Contains("Move 1 item", StringComparison.Ordinal) &&
                frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Assert.True(WaitFor(_ => File.Exists(to) && !session.HasActiveWork));
            Assert.False(File.Exists(from));
            Assert.Equal(content, File.ReadAllBytes(to));
            string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
            Assert.Contains("\"kind\":\"Move\"", journal, StringComparison.Ordinal);
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
