using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalDuplicateTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shift_F5_reviews_a_same_folder_copy_and_keeps_escape_write_free(bool folder)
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
            byte[] content = "A\0a"u8.ToArray();
            string name = folder ? "box" : "a.bin";
            // The proposal uses Keep both's form: "a (2).bin", "box (2)".
            string copyName = folder ? "box (2)" : "a (2).bin";
            string original = Path.Join(source, name), copy = Path.Join(source, copyName);
            if (folder)
            {
                Directory.CreateDirectory(original);
                File.WriteAllBytes(Path.Join(original, "inside.bin"), content);
            }
            else File.WriteAllBytes(original, content);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);

            Assert.True(WaitFor(frame => frame.Contains(name)));
            Key("End");
            Key("F5", KeyMods.Shift);
            Assert.True(WaitFor(frame => frame.Contains("Duplicate one item") && frame.Contains("F8 Start") &&
                frame.Contains(copyName)));
            Assert.False(File.Exists(copy) || Directory.Exists(copy));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            Key("Escape");
            Assert.False(File.Exists(copy) || Directory.Exists(copy));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));

            Key("F5", KeyMods.Shift);
            Assert.True(WaitFor(frame => frame.Contains("Duplicate one item") && frame.Contains("F8 Start")));
            Key("F8");
            Assert.True(WaitFor(_ => (folder ? Directory.Exists(copy) : File.Exists(copy)) && !session.HasActiveWork));
            Assert.Equal(content, File.ReadAllBytes(folder ? Path.Join(original, "inside.bin") : original));
            Assert.Equal(content, File.ReadAllBytes(folder ? Path.Join(copy, "inside.bin") : copy));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
