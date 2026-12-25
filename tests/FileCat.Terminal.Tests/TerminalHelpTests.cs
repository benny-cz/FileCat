using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalHelpTests
{
    [Fact]
    public void F1_from_a_copy_review_returns_to_a_fresh_review_without_admitting_a_job()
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
            File.WriteAllText(Path.Join(source, "a.txt"), "cat");
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            bool WaitFor(string value) => SpinWait.SpinUntil(() =>
            {
                Drain();
                return session.Render(80, 24).AsMonospaceText().Contains(value, StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(10));
            static KeyChord Key(string name) => new(name, KeyMods.None);

            Assert.True(WaitFor("a.txt"));
            session.OnKey(Key("End"), null);
            session.OnKey(Key("F5"), null);
            Assert.True(WaitFor("F8 Start"));
            session.OnKey(Key("F1"), null);
            Assert.Contains("KEY ATLAS", session.Render(80, 24).AsMonospaceText());
            // Help opens at the section about the page it covers (M-49).
            Assert.Contains("[REVIEWED TRANSFERS]", session.Render(80, 24).AsMonospaceText());
            session.OnKey(Key("Right"), null);
            Assert.Contains(OperatingSystem.IsWindows() ? "[RECYCLE BIN / DELETE]" : "[TRASH / DELETE]",
                session.Render(80, 24).AsMonospaceText());
            session.OnKey(Key("Left"), null);
            Assert.Contains("[REVIEWED TRANSFERS]", session.Render(80, 24).AsMonospaceText());
            session.OnKey(Key("PageDown"), null);
            Assert.Contains("Key atlas", session.Render(80, 24).AsMonospaceText());
            session.OnKey(Key("Escape"), null);
            Assert.True(WaitFor("F8 Start"));
            Assert.False(File.Exists(Path.Join(target, "a.txt")));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(60, 18, false)]
    [InlineData(80, 24, true)]
    public void Viewer_help_with_a_reserved_f1_keeps_the_view_and_both_search_keys(int columns, int rows, bool zellij)
    {
        if (!OperatingSystem.IsLinux() || !LocalTerminalSession.HelpReadabilityEnabled)
        {
            Assert.Skip("The revised Help layout uses the private Linux fixture and an enabled build.");
            return;
        }
        string root = Path.Join("/tmp", "filecat-terminal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Directory.CreateDirectory(Path.Join(root, "src")).FullName;
            Directory.CreateDirectory(Path.Join(root, "dst"));
            File.WriteAllLines(Path.Join(source, "manual.txt"), Enumerable.Range(1, 200).Select(i => $"Chapter line {i:D3}"));
            if (zellij) File.WriteAllText(Path.Join(root, "terminal-keys.json"), """{"navigation":"vi"}""");
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            session.Host = TerminalHost.Detect(name => name == "GNOME_TERMINAL_SCREEN" || zellij && name == "ZELLIJ"
                ? "test" : null, kittyKeyboard: false, macOS: false);
            string Frame()
            {
                while (pending.TryDequeue(out var action)) action();
                return session.Render(columns, rows).AsMonospaceText();
            }
            void Expect(string value) => Assert.True(SpinWait.SpinUntil(() => Frame().Contains(value, StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)), Frame());
            void Key(string name, KeyMods mods = KeyMods.None, string? text = null) => session.OnKey(new(name, mods), text);

            Expect("manual.txt");
            Key("?", text: "?");
            Expect("1 Panels");
            Key("2", text: "2");
            Expect("Copy to the other panel");
            Key("Escape");
            Key("End");
            Key("F3");
            Expect("Chapter line 001");
            Key("Down");
            Expect("Chapter line 002");
            string viewer = Frame();
            if (!zellij)
            {
                Key("G", KeyMods.Ctrl);
                Expect("Read viewer Help");
                Key("Enter");
            }
            else Key("H", KeyMods.Shift, "H");
            Expect("[VIEWER]");
            Expect("search forward and backward");
            Key("Escape");
            Assert.Equal(viewer, Frame());
            Key("/", text: "/");
            Expect("Find forward");
            Key("Escape");
            Key("?", text: "?");
            Expect("backward");
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
