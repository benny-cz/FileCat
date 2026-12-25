using System.Collections.Concurrent;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;

namespace FileCat.Terminal.Tests;

/// <summary>Reviewed Trash and permanent deletion through the real terminal session, job engine and journal.</summary>
public sealed class TerminalDeleteTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private OwnerDispatcher? _owner;

        internal Fixture()
        {
            Root = Path.Join("/tmp", "filecat-terminal-delete-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsLinux()) Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(Source);
            Directory.CreateDirectory(Destination);
            string trash = Path.Join(Root, "trash");
            Trash = new UnixTrash.Location(trash, Path.Join(trash, "files"), Path.Join(trash, "info"), null);
        }

        internal string Root { get; }
        internal string Source => Path.Join(Root, "src");
        internal string Destination => Path.Join(Root, "dst");
        internal UnixTrash.Location Trash { get; }
        internal PrototypePaths? Paths { get; private set; }
        internal LocalTerminalSession? Session { get; private set; }

        internal LocalTerminalSession Start()
        {
            Paths = PrototypePaths.Open(Root);
            var owner = _owner = new OwnerDispatcher(action => _pending.Enqueue(action));
            Session = new LocalTerminalSession(Paths, owner, new UnixFileOperations { TrashFor = _ => Trash });
            return Session;
        }

        internal string Frame(int width = 80, int height = 24)
        {
            while (_pending.TryDequeue(out var action)) action();
            return Session!.Render(width, height).AsMonospaceText();
        }

        internal bool WaitFor(Func<string, bool> condition) =>
            SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));

        internal void Key(string name, KeyMods mods = KeyMods.None) => Session!.OnKey(new KeyChord(name, mods), null);

        internal void Type(string text)
        {
            foreach (char c in text)
                Session!.OnKey(new KeyChord(char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString(), KeyMods.None),
                    c.ToString());
        }

        internal string[] Journals() => Directory.EnumerateFiles(Paths!.Journals, "job-*.fcj").ToArray();

        public void Dispose()
        {
            _owner?.Stop();
            Session?.Dispose();
            Paths?.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    [Fact]
    public void F8_reviews_the_focused_file_and_moves_only_it_to_the_trash_after_enter()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new Fixture();
        byte[] content = "A\0a"u8.ToArray();
        string item = Path.Join(fixture.Source, "a.bin");
        File.WriteAllBytes(item, content);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO TRASH", StringComparison.Ordinal) &&
            frame.Contains("file    \"a.bin\"   3 B", StringComparison.Ordinal) &&
            frame.Contains("It goes to the Trash on its own file system. Nothing is deleted.", StringComparison.Ordinal)));
        // At 60x18 every sentence is whole: "Nothing is deleted." was cut to "Nothing i..." (the twelfth review's first look).
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("It goes to the Trash; nothing is deleted.", narrow, StringComparison.Ordinal);
        Assert.Contains("Trash keeps items restorable; items changed since stay put.", narrow, StringComparison.Ordinal);
        Assert.Contains("Enter Trash  F4 Hidden  Up/Down PgUp/PgDn Scroll  Esc Cancel", narrow, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Nothing was deleted.", StringComparison.Ordinal)));
        Assert.Equal(content, File.ReadAllBytes(item));
        Assert.Empty(fixture.Journals());

        // A permanent review of a lone file says only what goes: "0 files ... inside, 3 B in files" contradicted itself.
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE PERMANENTLY", StringComparison.Ordinal) &&
            frame.Contains("Only the listed items; 3 B in files.", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("inside", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Nothing was deleted.", StringComparison.Ordinal)));
        Assert.Equal(content, File.ReadAllBytes(item));

        fixture.Key("Delete");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Move to Trash", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => !File.Exists(item) && !fixture.Session!.HasActiveWork));
        Assert.Equal(content, File.ReadAllBytes(Path.Join(fixture.Trash.Files, "a.bin")));
        Assert.Contains("Path=" + UnixTrash.Escape(item), File.ReadAllText(Path.Join(fixture.Trash.Info!, "a.bin.trashinfo")),
            StringComparison.Ordinal);
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"kind\":\"Recycle\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_that_another_program_keeps_writing_to_does_not_expire_open_reviews()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new Fixture();
        string item = Path.Join(fixture.Source, "a.bin"), other = Path.Join(fixture.Source, "b.bin");
        string log = Path.Join(fixture.Source, "app.log");
        File.WriteAllBytes(item, "A"u8.ToArray());
        File.WriteAllBytes(other, "B"u8.ToArray());
        File.WriteAllText(log, "start\n");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("app.log", StringComparison.Ordinal)));
        using var stop = new ManualResetEventSlim();
        // Another program appends to an unrelated log in the same folder every 100 ms (the third review's N3). Its own
        // thread, not the pool: a busy test host must not delay the writer the test depends on.
        var writer = new Thread(() =>
        {
            do File.AppendAllText(log, "tick\n");
            while (!stop.Wait(100));
        }) { IsBackground = true, Name = "busy-folder writer" };
        writer.Start();
        try
        {
            fixture.Key("Home");
            fixture.Key("Down");
            Assert.True(fixture.WaitFor(frame => frame.Contains(">  a.bin", StringComparison.Ordinal)));
            fixture.Key("F8");
            Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO TRASH", StringComparison.Ordinal) &&
                frame.Contains("Ready.", StringComparison.Ordinal)));
            Thread.Sleep(1_000);
            Assert.Contains("Ready.", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(_ => !File.Exists(item) && !fixture.Session!.HasActiveWork));
            Assert.True(File.Exists(Path.Join(fixture.Trash.Files, "a.bin")));

            // A copy review of the other file stays startable while the log grows, and its job copies the bytes.
            Assert.True(fixture.WaitFor(frame => frame.Contains("b.bin", StringComparison.Ordinal) &&
                !frame.Contains("a.bin", StringComparison.Ordinal)));
            fixture.Key("End");
            Assert.True(fixture.WaitFor(frame => frame.Contains(">  b.bin", StringComparison.Ordinal)));
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Enter/F8 Start", StringComparison.Ordinal)));
            Thread.Sleep(1_000);
            Assert.Contains("Enter/F8 Start", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(_ => File.Exists(Path.Join(fixture.Destination, "b.bin")) && !fixture.Session!.HasActiveWork));
            Assert.Equal("B"u8.ToArray(), File.ReadAllBytes(Path.Join(fixture.Destination, "b.bin")));
        }
        finally
        {
            stop.Set();
            writer.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void Hidden_marks_stay_out_of_the_trash_unless_F4_includes_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new Fixture();
        string a = Path.Join(fixture.Source, "a.bin"), b = Path.Join(fixture.Source, "b.bin");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.bin", StringComparison.Ordinal)));
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Session!.OnKey(new KeyChord("/", KeyMods.None), "/");
        fixture.Type("a.bin");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin 1/2", StringComparison.Ordinal) &&
            !frame.Contains("b.bin", StringComparison.Ordinal)));
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 hidden mark left out (F4 includes them)", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal) && !frame.Contains("b.bin", StringComparison.Ordinal)));
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 hidden mark included", StringComparison.Ordinal) &&
            frame.Contains("b.bin", StringComparison.Ordinal) && frame.Contains("Ready.", StringComparison.Ordinal)));
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("left out", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => !File.Exists(a) && !fixture.Session.HasActiveWork));
        Assert.Equal("b", File.ReadAllText(b));
        Assert.Equal(["a.bin"], Directory.GetFileSystemEntries(fixture.Trash.Files).Select(entry => Path.GetFileName(entry)).ToArray());
    }

    [Fact]
    public void Shift_F8_counts_the_folder_and_deletes_it_only_after_the_typed_confirmation()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new Fixture();
        string folder = Path.Join(fixture.Source, "build");
        Directory.CreateDirectory(Path.Join(folder, "obj"));
        File.WriteAllText(Path.Join(folder, "a.o"), "1234");
        File.WriteAllText(Path.Join(folder, "obj", "b.o"), "56");
        string outside = Path.Join(fixture.Destination, "outside.txt");
        File.WriteAllText(outside, "keep");
        File.CreateSymbolicLink(Path.Join(folder, "to-outside"), outside);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("build/", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE PERMANENTLY", StringComparison.Ordinal) &&
            frame.Contains("In folders: 2 files, 1 folder, 1 link; 6 B in all files.", StringComparison.Ordinal) &&
            frame.Contains("Waiting for the typed confirmation.", StringComparison.Ordinal)));
        // At 60x18 the warning and the instruction are whole; both were cut mid-word. The rule and the field say it in the
        // words of every other review (M-44).
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("No copy is kept. Links go as links, never followed.", narrow, StringComparison.Ordinal);
        Assert.Contains("This cannot be undone: type delete, then press Enter.", narrow, StringComparison.Ordinal);
        Assert.Contains("Type delete >", narrow, StringComparison.Ordinal);
        Assert.Contains("Deletes exactly what was reviewed; no copy is kept.", fixture.Frame(100, 24), StringComparison.Ordinal);
        Assert.Contains("In folders: 2 files, 1 folder, 1 link; 6 B in all files.", narrow, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE PERMANENTLY", StringComparison.Ordinal)));
        Assert.True(Directory.Exists(folder));
        Assert.Empty(fixture.Journals());
        Assert.Equal("Type delete, then press Enter, to delete permanently.", fixture.Session!.StatusForTests);
        fixture.Session.OnPaste("delete");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Type delete > delete", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => !Directory.Exists(folder) && !fixture.Session.HasActiveWork));
        Assert.Equal("keep", File.ReadAllText(outside));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"kind\":\"Delete\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        Assert.False(Directory.Exists(fixture.Trash.Root));
    }
}
