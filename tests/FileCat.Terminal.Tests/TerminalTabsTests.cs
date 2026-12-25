using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalTabsTests
{
    [Fact]
    public void Tab_with_a_waiting_copy_keeps_its_origin_until_the_job_retires()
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
            File.WriteAllText(Path.Join(source, "a.txt"), "NEW");
            File.WriteAllText(Path.Join(destination, "a.txt"), "OLD");
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);

            Assert.True(WaitFor(frame => frame.Contains("a.txt")));
            Key("End");
            Key("F5");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start")));
            Key("F8");
            Assert.True(WaitFor(frame => frame.Contains("decision pending")));
            Key("T", KeyMods.Ctrl);
            Assert.True(WaitFor(frame => frame.Contains("[2:src]")));
            Key("Tab", KeyMods.Ctrl);
            Key("W", KeyMods.Ctrl);
            Assert.Contains("This tab owns a transfer", Frame());
            Assert.Contains("[1:src]", Frame());
            Key("F12");
            Key("Enter");
            Assert.Contains("Skip", Frame());
            Key("Enter"); // The conflict's default is Skip.
            Assert.True(SpinWait.SpinUntil(() => { Drain(); return !session.HasActiveWork; }, TimeSpan.FromSeconds(10)));
            Key("Escape");
            Assert.True(WaitFor(frame => frame.Contains("skipped", StringComparison.OrdinalIgnoreCase)));
            Key("W", KeyMods.Ctrl);
            Assert.Contains("Closed tab", Frame());
            Assert.Equal("OLD", File.ReadAllText(Path.Join(destination, "a.txt")));
            Assert.Equal("NEW", File.ReadAllText(Path.Join(source, "a.txt")));
            Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Tabs_keep_independent_location_marks_order_and_history_without_writing_files()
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
            string child = Path.Join(source, "one");
            Directory.CreateDirectory(child);
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Join(source, "root.txt"), "root");
            File.WriteAllText(Path.Join(child, "inside.txt"), "inside");
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);

            Assert.True(WaitFor(frame => frame.Contains("root.txt") && frame.Contains("[1:src]")));
            Key("A", KeyMods.Ctrl);
            Key("F6", KeyMods.Ctrl); // Size order in the original tab.
            Assert.Contains("Left 2 marked", Frame());
            Assert.Contains("[size↓]", Frame());

            Key("T", KeyMods.Ctrl);
            Assert.True(WaitFor(frame => frame.Contains("[2:src]") && frame.Contains("root.txt")));
            Assert.Contains("Left 0 marked", Frame());
            Key("F5", KeyMods.Ctrl); // Time order in the new tab.
            Assert.Contains("[time↓]", Frame());
            Key("L", KeyMods.Ctrl);
            Key("U", KeyMods.Ctrl);
            session.OnPaste(child);
            Key("Enter");
            Assert.True(WaitFor(frame => frame.Contains("inside.txt") && frame.Contains("Back 1")));

            Key("Tab", KeyMods.Ctrl);
            Assert.True(WaitFor(frame => frame.Contains("[1:src]") && frame.Contains("root.txt")));
            Assert.Contains("Left 2 marked", Frame());
            Assert.Contains("[size↓]", Frame());
            Assert.DoesNotContain("Back ", Frame());
            Key("Tab", KeyMods.Ctrl | KeyMods.Shift);
            Assert.True(WaitFor(frame => frame.Contains("[2:one]") && frame.Contains("inside.txt")));
            Assert.Contains("[time↓]", Frame());
            Assert.Contains("Back 1", Frame());
            session.OnKey(new KeyChord("Comma", KeyMods.None), ",");
            Assert.True(WaitFor(frame => frame.Contains("[1:src]") && frame.Contains("root.txt")));
            session.OnKey(new KeyChord("OemPeriod", KeyMods.None), ".");
            Assert.True(WaitFor(frame => frame.Contains("[2:one]") && frame.Contains("inside.txt")));
            Key("W", KeyMods.Ctrl);
            Assert.True(WaitFor(frame => frame.Contains("[1:src]") && frame.Contains("root.txt")));
            Assert.Contains("Left 2 marked", Frame());
            Key("W", KeyMods.Ctrl);
            Assert.Contains("Each panel keeps one tab open", Frame());
            // Closing a tab refreshes the panel it reveals; a find that overlaps that refresh says the listing changed,
            // and the user presses S again.
            bool found = false;
            for (int attempt = 0; attempt < 3 && !found; attempt++)
            {
                Key("S");
                session.OnPaste("one");
                Key("Enter");
                Assert.True(WaitFor(frame => frame.Contains("Found \"one\"") || frame.Contains("The listing changed")));
                found = Frame().Contains("Found \"one\"");
            }
            Assert.True(found, Frame());
            Key("Up", KeyMods.Ctrl);
            Assert.True(WaitFor(frame => frame.Contains("[2:one]") && frame.Contains("inside.txt")));
            Assert.Contains("Left 0 marked", Frame());
            Assert.Equal("root", File.ReadAllText(Path.Join(source, "root.txt")));
            Assert.Equal("inside", File.ReadAllText(Path.Join(child, "inside.txt")));
            Assert.Empty(Directory.EnumerateFiles(destination));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
