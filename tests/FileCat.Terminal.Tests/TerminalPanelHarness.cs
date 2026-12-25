using System.Collections.Concurrent;
using FileCat.Core.Analysis;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A private session with src and dst panels on Windows, Linux or macOS, driven on the test's thread, with the settings
/// files a test puts in <see cref="Settings"/>. Owner-loop work queues until the next frame is drawn, and the clock moves a
/// second after each frame unless <see cref="FramesAdvanceClock"/> is off.
/// </summary>
internal sealed class TerminalPanelHarness : IDisposable
{
    private readonly ConcurrentQueue<Action> _pending = new();
    private readonly WindowsPermissionTerminalTests.WindowsTestPaths? _windows;
    private readonly string? _unixRoot;
    private OwnerDispatcher? _owner;
    private PrototypePaths? _unixPaths;
    private LocalTerminalSession? _session;

    internal TerminalPanelHarness()
    {
        if (OperatingSystem.IsWindows())
        {
            _windows = new WindowsPermissionTerminalTests.WindowsTestPaths();
            Source = _windows.Left;
            Destination = _windows.Right;
        }
        else
        {
            _unixRoot = Path.Join("/tmp", "filecat-terminal-panel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_unixRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Source = Path.Join(_unixRoot, "src");
            Destination = Path.Join(_unixRoot, "dst");
            Directory.CreateDirectory(Source);
            Directory.CreateDirectory(Destination);
        }
        Settings = Path.GetDirectoryName(Source)!;
    }

    /// <summary>The session's settings folder: terminal-keys.json, terminal-commands.json and the other files beside them.</summary>
    internal string Settings { get; }
    internal string Source { get; }
    internal string Destination { get; }
    internal LocalTerminalSession Session => _session!;
    internal ITerminalSessionPaths Paths { get; private set; } = null!;
    internal long Now { get; set; } = 1_000_000;
    internal bool FramesAdvanceClock { get; set; } = true;
    internal string Stack => Session.PageStackForTests;

    internal void Start()
    {
        var owner = _owner = new OwnerDispatcher(_pending.Enqueue);
        if (_windows is { } windows)
        {
            Paths = new WindowsPaths(windows);
            _session = new LocalTerminalSession(Paths, owner, jobFactory: (files, providers) =>
                new JobManager(files, providers, windows.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                    mutationCoordinator: windows.MutationOwner)) { Clock = () => Now };
        }
        else
        {
            // The fixture refuses root. A test that only assumes an elevated session gets one all the same.
            using (Environment.IsPrivilegedProcess ? null : ProcessAuthority.Assume(false)) Paths = _unixPaths = PrototypePaths.Open(_unixRoot!);
            _session = new LocalTerminalSession(_unixPaths, owner) { Clock = () => Now };
        }
    }

    /// <summary>The session closed and another one started over the same folders and settings.</summary>
    internal void Restart()
    {
        Close();
        while (_pending.TryDequeue(out _)) { }
        Start();
    }

    internal string Frame(int width = 80, int height = 24) => Draw(width, height).AsMonospaceText();

    internal TerminalFrame Draw(int width = 80, int height = 24)
    {
        while (_pending.TryDequeue(out var callback)) callback();
        var frame = Session.Render(width, height);
        if (FramesAdvanceClock) Now += 1000;
        return frame;
    }

    internal bool Wait(Func<string, bool> condition, int width = 80, int height = 24) =>
        SpinWait.SpinUntil(() => condition(Frame(width, height)), TimeSpan.FromSeconds(15));

    internal void Key(string key, KeyMods mods = KeyMods.None) => Session.OnKey(new KeyChord(key, mods), null);

    /// <summary>Text as a terminal delivers it: a letter as its key, a capital with Shift, each with the character it types.</summary>
    internal void Type(string text)
    {
        foreach (char c in text)
            Session.OnKey(new KeyChord(char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : c == ' ' ? "Space" : c.ToString(),
                char.IsAsciiLetterUpper(c) ? KeyMods.Shift : KeyMods.None), c.ToString());
    }

    /// <summary>Opens the list of actions and runs the one with this title.</summary>
    internal void OpenAction(string title)
    {
        Key("G", KeyMods.Ctrl);
        int row = Session.ActionsForTests.ToList().FindIndex(action => action.Title == title);
        Assert.True(row >= 0, "No action " + title);
        Key("Home");
        for (int i = 0; i < row; i++) Key("Down");
        Key("Enter");
    }

    /// <summary>Moves the focus of the active panel down from its first row until <paramref name="name"/> has it.</summary>
    internal void Focus(string name)
    {
        Assert.True(Wait(frame => frame.Contains(name, StringComparison.Ordinal) && Session.ActiveListingReady), Frame());
        Key("Home");
        for (int i = 0; i < 40; i++)
        {
            if (Session.FocusedNameForTests == name) return;
            Key("Down");
        }
        Assert.Fail("No row " + name + " in the active panel:" + Environment.NewLine + Frame());
    }

    private void Close()
    {
        _owner?.Stop();
        _session?.Dispose();
        _unixPaths?.Dispose();
    }

    public void Dispose()
    {
        Close();
        _windows?.Dispose();
        if (_unixRoot is not null) Directory.Delete(_unixRoot, recursive: true);
    }

    /// <summary>The Windows test paths with settings files, a working-set store and src and dst themselves as places to go.</summary>
    private sealed class WindowsPaths(WindowsPermissionTerminalTests.WindowsTestPaths inner) : ITerminalSessionPaths
    {
        private ITerminalSessionPaths Inner => inner;
        public string? KeyOverridesPath { get; } = Path.Join(Path.GetDirectoryName(inner.Left), TerminalKeyOverrides.FileName);
        public string? WorkingSetsFile => inner.WorkingSetsFile;
        public string Left => Inner.Left;
        public string Right => Inner.Right;
        public string Journals => Inner.Journals;
        public LinuxHeldJournalDirectory? HeldJournals => Inner.HeldJournals;
        public string Scratch => Inner.Scratch;
        public string ListingScratch => Inner.ListingScratch;
        public string HexRecoveryDirectory => Inner.HexRecoveryDirectory;
        public AccountMutationCoordinator MutationOwner => Inner.MutationOwner;
        public IFileSystemOperations? FileOperations => Inner.FileOperations;
        public LocalFileSystemProvider? LocalProvider => Inner.LocalProvider;
        public Func<string, IAnalysisBackend>? AnalysisBackend => Inner.AnalysisBackend;
        public LocalizedText? Refusal(string path) => path == Left || path == Right ? null : Inner.Refusal(path);
        public void CompleteStartup() => Inner.CompleteStartup();
        public void Dispose() { }
    }
}
