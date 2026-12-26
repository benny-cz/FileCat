using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using FileCat.Core.Analysis;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows;
using FileCat.Terminal.Messages;
using FileCat.Platform.Windows.Analysis;

namespace FileCat.Terminal.Tests;

/// <summary>One captured frame: its rows of cells and the texts that the page handed to it.</summary>
internal sealed record TerminalScenarioFrame(int Width, int Height, string Page, IReadOnlyList<string> Rows, IReadOnlyList<TerminalPutRecord> Texts);

/// <summary>
/// A terminal session of its own over two sample folders, driven by keys on the thread that made it. Each session has a
/// folder of its own under the temporary folder, so several can run at the same time.
/// </summary>
internal sealed class TerminalScenarioSession : IDisposable
{
    /// <summary>How long nothing may change on the page before it counts as loaded: pages read their content on other threads.</summary>
    private const int Quiet = 120;

    /// <summary>The same while a job runs, for one that waits for a decision and so never ends by itself.</summary>
    private const int QuietAtWork = 800;

    private readonly ConcurrentQueue<Action> _pending = new();
    private readonly OwnerDispatcher _owner;
    private readonly ScenarioPaths _paths;
    private readonly LocalTerminalSession _session;
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _skipped = 1_000_000;
    private long? _held;

    /// <param name="number">The scenario's own number: it gives the sample's folder the same name in each run.</param>
    /// <param name="keys">What the session's key file says, or null for a session without one.</param>
    /// <param name="commands">What its command file says, or null for a session without one.</param>
    /// <param name="interruptedCopy">The session finds the record of a copy that was interrupted in the middle of a file.</param>
    /// <param name="prepare">Writes what the page needs beyond the two sample folders.</param>
    /// <param name="archiveWorker">Linux: members of a ZIP archive can be changed, by the tests' own worker process.</param>
    internal TerminalScenarioSession(int number, string? keys = null, string? commands = null, bool interruptedCopy = false,
        Action<TerminalScenarioPlaces>? prepare = null, bool archiveWorker = false)
    {
        _paths = new ScenarioPaths(number);
        WriteSample(_paths.Left, _paths.Right);
        if (keys is not null) File.WriteAllText(_paths.KeyOverridesPath, keys);
        if (commands is not null) File.WriteAllText(TerminalCommandSettings.PathBeside(_paths.KeyOverridesPath)!, commands);
        if (interruptedCopy) WriteInterruptedCopy(_paths);
        prepare?.Invoke(_paths.Places);
        _owner = new OwnerDispatcher(_pending.Enqueue);
        _session = new LocalTerminalSession(_paths, _owner, jobFactory: archiveWorker ? JobsWithArchiveWorker : null)
            { Clock = () => _held ?? _skipped + (long)Stopwatch.GetElapsedTime(_started).TotalMilliseconds };
    }

    private JobManager JobsWithArchiveWorker(IFileSystemOperations files, ProviderRegistry providers) => new(files, providers, _paths.Journals,
        new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Zip, Worker("archive-assess-v2"), Worker("archive-transform-v2"), Worker("archive-verify-v2"))]),
        new NoStorageTransforms(), mutationCoordinator: _paths.MutationOwner);

    private static Func<Guid, TimeSpan, IArchiveWorkerProcess> Worker(string role) => (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, role);

    /// <summary>The page on the screen: a member of the session's enumeration of page kinds.</summary>
    internal string Page => Stack.Split(" > ")[^1];

    /// <summary>The page and what it lies over, from the bottom.</summary>
    internal string Stack => _session.PageStackForTests;

    /// <summary>What the program gives to texts that name a command's key.</summary>
    internal ICommandKeySource CommandKeys => _session.CommandKeys;

    internal LocalTerminalSession Session => _session;

    /// <summary>Puts the cursor where the scenario says and presses its keys, each when the page before it has loaded.</summary>
    internal void Run(TerminalScenario scenario)
    {
        Settle();
        if (scenario.Cursor.Length > 0) PutCursorOn(scenario.Cursor);
        foreach (string key in scenario.Keys.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (After(key, "type:") is { } typed) Type(typed);
            else if (After(key, "paste:") is { } pasted)
                Press(() => _session.OnPaste(pasted.Replace("{registry}", @"reg:HKCU\" + _paths.Places.Registry, StringComparison.Ordinal)));
            else if (After(key, "action:") is { } action) OpenAction(action);
            else if (key == "wait") Settle(untilWorkEnds: true);
            else if (key == "wait:recovery") WaitForRecoveryPanel();
            else if (key is [>= 'A' and <= 'Z']) Type(key.ToLowerInvariant());
            else Press(() => _session.OnKey(KeyChord.Parse(key), null));
        }

        static string? After(string key, string prefix) => key.StartsWith(prefix, StringComparison.Ordinal) ? key[prefix.Length..] : null;
    }

    /// <summary>Runs an action of the open list, whatever the language of the frames is.</summary>
    /// <param name="messageId">The ID of its title.</param>
    private void OpenAction(string messageId)
    {
        string title = messageId switch
        {
            "Terminal.Language.Language" => LanguageMsg.Language,
            _ => throw new ArgumentOutOfRangeException(nameof(messageId), messageId, null),
        };
        int row = _session.ActionsForTests.ToList().FindIndex(action => action.Title == title);
        Press(() => _session.OnKey(KeyChord.Parse("Home"), null));
        for (int i = 0; i < row; i++) Press(() => _session.OnKey(KeyChord.Parse("Down"), null));
        Press(() => _session.OnKey(KeyChord.Parse("Enter"), null));
    }

    /// <summary>The page at one size of the terminal, when everything on it has loaded.</summary>
    internal TerminalScenarioFrame Capture(int width, int height)
    {
        Settle(width, height);
        // A message that goes away after a while stays while the page is captured at every size.
        _held ??= _session.Clock();
        var texts = new List<TerminalPutRecord>();
        TerminalFrame frame;
        TerminalFrame.PutObserver = texts.Add;
        try { frame = _session.Render(width, height); }
        finally { TerminalFrame.PutObserver = null; }
        var composed = frame.Compose(TerminalLook.Current);
        return new TerminalScenarioFrame(width, height, Page, [.. Enumerable.Range(0, composed.Height).Select(composed.RowText)], texts);
    }

    /// <summary>A text as a terminal's keyboard delivers it: a letter as its key, a capital with Shift.</summary>
    private void Type(string text)
    {
        foreach (char c in text)
        {
            var chord = new KeyChord(char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString(), char.IsAsciiLetterUpper(c) ? KeyMods.Shift : KeyMods.None);
            Press(() => _session.OnKey(chord, c.ToString()));
        }
    }

    /// <summary>A second passes before each key, because a page takes no answer in its first moments.</summary>
    private void Press(Action key)
    {
        _skipped += 1000;
        key();
        Settle();
    }

    private void PutCursorOn(string name)
    {
        Press(() => _session.OnKey(new KeyChord("Home", KeyMods.None), null));
        for (int i = 0; i < 40; i++)
        {
            // The left panel's half of the row: the other half may show the same name.
            string? row = Frame(80, 24).Split('\n').FirstOrDefault(line => line.StartsWith('>'));
            if (row is not null && row[..Math.Min(row.Length, 39)].Contains(name, StringComparison.Ordinal)) return;
            _session.OnKey(new KeyChord("Down", KeyMods.None), null);
        }
        throw new InvalidOperationException($"The left panel has no row \"{name}\".");
    }

    private string Frame(int width, int height)
    {
        while (_pending.TryDequeue(out var action)) action();
        return _session.Render(width, height).AsMonospaceText();
    }

    private void WaitForRecoveryPanel()
    {
        string frame = "";
        bool ready = SpinWait.SpinUntil(() =>
        {
            frame = Frame(80, 24);
            return _session.PanelLocationForTests(0)?.Scheme == Schemes.Recovery && _session.ActiveListingReady;
        }, TimeSpan.FromSeconds(15));
        Assert.True(ready, frame);
    }

    /// <summary>
    /// Whether both panels have their listing: one with notes about what it could not read counts, and so does an archive
    /// that waits for its password.
    /// </summary>
    private bool Listed => Page == "ArchivePassword" || _session.ActiveListingEndedForTests && _session.TargetListingReady;

    /// <summary>
    /// Renders until the panels are listed, the page waits for nothing and has been the same for a while. A job that waits for a
    /// decision does not end by itself, so its end is only waited for where a scenario says so.
    /// </summary>
    private void Settle(int width = 80, int height = 24, bool untilWorkEnds = false)
    {
        var clock = Stopwatch.StartNew();
        string last = Frame(width, height);
        long since = 0;
        while (clock.ElapsedMilliseconds < 10_000)
        {
            Thread.Sleep(10);
            string now = Frame(width, height);
            if (now != last || !_pending.IsEmpty || !Listed || _session.PageWaitsForTests || untilWorkEnds && _session.HasActiveWork)
            {
                last = now;
                since = clock.ElapsedMilliseconds;
            }
            else if (clock.ElapsedMilliseconds - since >= (_session.HasActiveWork ? QuietAtWork : Quiet)) return;
        }
    }

    public void Dispose()
    {
        _owner.Stop();
        _session.Dispose();
        _paths.Dispose();
    }

    /// <summary>
    /// The left folder holds the sample, the right one changed copies of two of its files, so that they can be compared.
    /// What the files hold is digits and marks only, so that content on the screen is never taken for FileCat's words.
    /// </summary>
    private static void WriteSample(string left, string right)
    {
        static string Lines(int count, int seed) => string.Concat(Enumerable.Range(1, count).Select(i =>
            string.Create(CultureInfo.InvariantCulture, $"{i:0000} {seed * 1111 + i * 7:000000} 1111 2222 3333 4444 5555 6666 7777 8888\r\n")));

        Directory.CreateDirectory(Path.Join(left, "dir01"));
        Directory.CreateDirectory(Path.Join(left, "dir02"));
        Directory.CreateDirectory(Path.Join(right, "dir01"));
        foreach (var (name, count, seed) in new[]
        {
            ("alpha01.txt", 60, 1), ("bravo02.md", 8, 2), ("charlie03.log", 200, 3), ("notes07.txt", 3, 7),
            ("a-very-long-file-name-that-must-be-cut-in-the-middle-of-its-row-0006.txt", 2, 6),
            ("dir01/inner01.txt", 4, 11), ("dir01/inner02.txt", 5, 12), ("dir02/inner03.txt", 6, 13),
        })
            File.WriteAllText(Path.Join(left, name), Lines(count, seed));
        byte[] bytes = [.. Enumerable.Range(0, 768).Select(i => (byte)((i % 3) switch { 0 => 0x30 + i % 10, 1 => 0x10 + i % 10, _ => i % 10 }))];
        File.WriteAllBytes(Path.Join(left, "data04.bin"), bytes);
        File.WriteAllText(Path.Join(right, "alpha01.txt"),
            Lines(60, 1).Replace("0007 ", "0007 9 ", StringComparison.Ordinal).Replace("0030 ", "0030 99 ", StringComparison.Ordinal));
        File.WriteAllText(Path.Join(right, "other08.txt"), Lines(9, 8));
        File.WriteAllText(Path.Join(right, "dir01/inner01.txt"), Lines(4, 11));
        (bytes[5], bytes[300]) = (0x37, 0x38);
        File.WriteAllBytes(Path.Join(right, "data04.bin"), bytes);
        var stamp = new DateTime(2026, 11, 5, 10, 20, 0, DateTimeKind.Local);
        using (var zip = ZipFile.Open(Path.Join(left, "echo05.zip"), ZipArchiveMode.Create))
            foreach (string name in new[] { "a01.txt", "b02.txt", "sub03/c04.txt" })
            {
                var entry = zip.CreateEntry(name);
                entry.LastWriteTime = stamp;
                using var stream = entry.Open();
                stream.Write(Encoding.ASCII.GetBytes(Lines(5, name.Length)));
            }
        foreach (string side in new[] { left, right })
        {
            foreach (string file in Directory.EnumerateFiles(side, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(file, stamp);
            foreach (string inner in Directory.EnumerateDirectories(side)) Directory.SetLastWriteTime(inner, stamp);
        }
    }

    /// <summary>The journal of a copy of notes07.txt whose process ended after the first bytes, as the copy itself writes it.</summary>
    private static void WriteInterruptedCopy(ScenarioPaths paths)
    {
        const string name = "notes07.txt";
        string source = Path.Join(paths.Left, name), artifact = Path.Join(paths.Right, name);
        byte[] whole = File.ReadAllBytes(source);
        File.WriteAllBytes(artifact, whole[..(whole.Length / 2)]);
        var request = new JobRequest
        {
            Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)], Destination = Location.FileSystem(paths.Right),
        };
        using var journal = JobJournal.Create(paths.Journals, new Job(request, LocalizedText.Rendered("1111 2222"), "device", [source], [artifact]));
        if (OperatingSystem.IsWindows())
            journal.WindowsCopyArtifactCreated(source, artifact, artifact, paths.FileOperations.GetFileIdentity(artifact)!,
                unchecked((ulong)File.GetCreationTimeUtc(artifact).ToFileTimeUtc()).ToString("X16", CultureInfo.InvariantCulture), whole.Length);
        else
        {
            using var opened = File.OpenHandle(artifact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            journal.CopyArtifactCreated(source, artifact, artifact, paths.FileOperations.GetFileIdentity(artifact)!,
                OperatingSystem.IsLinux() ? UnixFiles.LinuxBirthStamp(opened) : null, whole.Length);
        }
    }

    /// <summary>The two folders and the session's own state, together in one folder that goes away with the session.</summary>
    private sealed class ScenarioPaths : ITerminalSessionPaths
    {
        private readonly string _root;

        // Two runs may choose the same name at the same moment: the one whose file this is has it.
        private readonly FileStream _name;

        internal ScenarioPaths(int number)
        {
            // The path is shown, so two runs can be compared only when it stays the same. While another run uses the name, a
            // number of the same length replaces it: the length decides where rows are cut. On macOS the temporary folder lies
            // behind a link, which the session's file operations refuse.
            string temporary = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.TrimEndingDirectorySeparator(Path.GetTempPath());
            for (number += 10_000_000; ; number = Random.Shared.Next(20_000_000, 100_000_000))
            {
                _root = Path.Join(temporary, "filecat-frames-" + number.ToString(CultureInfo.InvariantCulture));
                if (Path.Exists(_root)) continue;
                try { _name = new FileStream(_root + ".name", FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); }
                catch (IOException) { continue; }
                // Another run may have had the name between the two looks, and be gone.
                if (!Path.Exists(_root)) break;
                _name.Dispose();
            }
            foreach (string folder in new[] { _root, Left, Right, Journals, Scratch })
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
                else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            MutationOwner = new AccountMutationCoordinator(_root);
            Places = new(Left, Right, Journals, HexRecoveryDirectory, @"Software\FileCatTerminalTests\" + Path.GetFileName(_root));
        }

        /// <summary>What a scenario may add to: the Registry key has the name of the session's folder.</summary>
        internal TerminalScenarioPlaces Places { get; }

        public string Left => Path.Join(_root, "src");
        public string Right => Path.Join(_root, "dst");
        public string Journals => Path.Join(_root, "journals");
        public LinuxHeldJournalDirectory? HeldJournals => null;
        public string Scratch => Path.Join(_root, "scratch");
        public string ListingScratch => Scratch;
        public string HexRecoveryDirectory => Path.Join(_root, "hex-recovery");
        public string KeyOverridesPath => Path.Join(_root, TerminalKeyOverrides.FileName);
        public string WorkingSetsFile => Path.Join(_root, "working-sets.json");
        public AccountMutationCoordinator MutationOwner { get; }

        public IFileSystemOperations FileOperations => OperatingSystem.IsWindows()
            ? new WindowsFileOperations()
            : new UnixFileOperations { TrashFor = _ => new UnixTrash.Location(Path.Join(_root, "trash"), Path.Join(_root, "trash", "files"), Path.Join(_root, "trash", "info"), null) };

        public LocalFileSystemProvider? LocalProvider => OperatingSystem.IsWindows() ? new WindowsFileSystemProvider() : null;
        public Func<string, IAnalysisBackend>? AnalysisBackend => OperatingSystem.IsWindows() ? path => new WindowsAnalysisBackend(path) : null;

        public LocalizedText? Refusal(string path) =>
            new[] { Left, Right }.Any(side => path == side || path.StartsWith(side + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                ? null
                : LocalizedText.Rendered("Outside the sample folders.");

        public void CompleteStartup() { }

        public void Dispose()
        {
            using var name = _name;
            MutationOwner.Dispose();
            TerminalScenarioSamples.RemoveRegistryKeys(Places);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Delete(_root, recursive: true);
                    return;
                }
                // A page that was still reading when its session ended lets go of its file a moment later.
                catch (Exception problem) when (problem is IOException or UnauthorizedAccessException && attempt < 50) { Thread.Sleep(100); }
            }
        }
    }
}
