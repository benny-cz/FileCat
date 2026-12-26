using System.Collections.Concurrent;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalRenameTests
{
    [Fact]
    public void F2_reviews_a_same_folder_rename_and_refuses_a_different_parent()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-terminal-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src"), other = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(other);
            byte[] content = "A\0a"u8.ToArray();
            string from = Path.Join(source, "a.bin"), to = Path.Join(source, "new.bin");
            File.WriteAllBytes(from, content);
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) =>
                SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);

            Assert.True(WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
            Key("End");
            Key("F2");
            // The current name is proposed with its name part selected; typing replaces it and keeps the extension.
            Assert.True(WaitFor(frame => frame.Contains("Rename one item", StringComparison.Ordinal) &&
                frame.Contains("> " + from, StringComparison.Ordinal)));
            session.OnKey(new KeyChord("B", KeyMods.None), "b");
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
                frame.Contains("> " + Path.Join(source, "b.bin"), StringComparison.Ordinal)));
            Assert.Equal(content, File.ReadAllBytes(from));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));
            Key("Escape");
            Assert.Equal(content, File.ReadAllBytes(from));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));

            Key("F2");
            Key("U", KeyMods.Ctrl);
            session.OnPaste(Path.Join(other, "escaped.bin"));
            Assert.True(WaitFor(frame => frame.Contains("Rename keeps the item in its original directory", StringComparison.Ordinal) &&
                !frame.Contains("F8 Start", StringComparison.Ordinal)));
            Key("F8");
            Assert.Equal(content, File.ReadAllBytes(from));
            Assert.Empty(Directory.EnumerateFileSystemEntries(other));
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"));

            Key("U", KeyMods.Ctrl);
            session.OnPaste(to);
            Assert.True(WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
                frame.Contains("new.bin", StringComparison.Ordinal)));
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

    [Fact]
    public void F2_existing_name_waits_for_a_bound_skip_decision_and_preserves_both_files()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-terminal-r-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string source = Path.Join(root, "src"), destination = Path.Join(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string from = Path.Join(source, "a.bin"), target = Path.Join(source, "a.bin.renamed");
            File.WriteAllBytes(from, "A\0a"u8.ToArray());
            File.WriteAllBytes(target, "OLD"u8.ToArray());
            using var paths = PrototypePaths.Open(root);
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            void Drain() { while (pending.TryDequeue(out var action)) action(); }
            string Frame() { Drain(); return session.Render(80, 24).AsMonospaceText(); }
            bool WaitFor(Func<string, bool> condition) =>
                SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));
            void Key(string name) => session.OnKey(new KeyChord(name, KeyMods.None), null);

            Assert.True(WaitFor(_ => session.ActiveListingReady), Frame());
            Key("Home");
            Key("Down");
            Assert.Equal("a.bin", session.FocusedNameForTests);
            Key("F2");
            Assert.True(WaitFor(frame => frame.Contains("Rename one item", StringComparison.Ordinal) &&
                session.FieldTextForTests == from), Frame());
            session.OnKey(new KeyChord("U", KeyMods.Ctrl), null);
            session.OnPaste(target);
            Assert.Equal(target, session.FieldTextForTests);
            Assert.True(WaitFor(frame => frame.Contains("Rename one item", StringComparison.Ordinal) &&
                frame.Contains("F8 Start", StringComparison.Ordinal) && frame.Contains("Target exists", StringComparison.Ordinal)), Frame());
            Key("F8");
            Key("F12");
            Assert.True(WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)));
            Key("Enter");
            Assert.True(WaitFor(frame => frame.Contains("Skip", StringComparison.Ordinal)));
            Key("Enter"); // The default conflict action is Skip for this exact pending job.
            Assert.True(WaitFor(_ => !session.HasActiveWork));
            Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(from));
            Assert.Equal("OLD"u8.ToArray(), File.ReadAllBytes(target));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
            Assert.Contains("\"state\":\"CompletedWithIssues\"", journal, StringComparison.Ordinal);
            Assert.DoesNotContain("\"outcome\":\"Committed\"", journal, StringComparison.Ordinal);
            owner.Stop();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
