using System.Collections.Concurrent;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A private /tmp fixture with src and dst panels, a private Trash and a real terminal session driven on the test
/// thread. Owner-loop work queues until the next frame is rendered.
/// </summary>
internal sealed class TerminalSessionFixture : IDisposable
{
    private readonly ConcurrentQueue<Action> _pending = new();
    private OwnerDispatcher? _owner;

    internal TerminalSessionFixture(string name)
    {
        Root = Path.Join("/tmp", "filecat-terminal-" + name + "-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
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

    internal LocalTerminalSession Start(Func<IFileSystemOperations, ProviderRegistry, JobManager>? jobFactory = null,
        bool workingSets = true, bool elevatedReadOnly = false)
    {
        Paths = PrototypePaths.Open(Root);
        Paths.NoWorkingSets = !workingSets;
        Paths.SimulateElevatedReadOnly = elevatedReadOnly;
        var owner = _owner = new OwnerDispatcher(action => _pending.Enqueue(action));
        Session = new LocalTerminalSession(Paths, owner, new UnixFileOperations { TrashFor = _ => Trash }, jobFactory)
        {
            Clock = () => Now,
        };
        return Session;
    }

    /// <summary>
    /// The session's clock (milliseconds). Each rendered frame lets a second pass, after it is drawn, so a test that waits
    /// for a page before pressing keys is past the page's 250 ms guard (C-01); tests of the guard turn this off and set it.
    /// </summary>
    internal long Now { get; set; } = 1_000_000;

    internal bool FramesAdvanceClock { get; set; } = true;

    internal LocalTerminalSession Restart(Func<IFileSystemOperations, ProviderRegistry, JobManager>? jobFactory = null)
    {
        _owner?.Stop();
        Session?.Dispose();
        Paths?.Dispose();
        while (_pending.TryDequeue(out _)) { }
        return Start(jobFactory);
    }

    internal string Frame(int width = 80, int height = 24)
    {
        while (_pending.TryDequeue(out var action)) action();
        string frame = Session!.Render(width, height).AsMonospaceText();
        if (FramesAdvanceClock) Now += 1000;
        return frame;
    }

    internal bool WaitFor(Func<string, bool> condition) =>
        SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(10));

    /// <summary>
    /// Waits until the active panel's listing is complete and the frame shows every name. A name is visible while the rest
    /// still loads, and a command for the marked or focused items needs the complete listing.
    /// </summary>
    internal bool WaitListed(params string[] names) =>
        WaitFor(frame => Session!.ActiveListingReady && names.All(name => frame.Contains(name, StringComparison.Ordinal)));

    /// <summary>Wait until both panels' listings are complete, not only drawn, and each shows <paramref name="name"/>.</summary>
    internal bool WaitListedInBoth(string name) =>
        WaitFor(frame => Session!.ActiveListingReady && Session.TargetListingReady &&
            frame.Split(name, StringSplitOptions.None).Length >= 3);

    /// <summary>
    /// Wait until the working page, as it will show once the overlays above it close, satisfies <paramref name="condition"/>;
    /// every frame on screen meanwhile must satisfy <paramref name="shown"/> (an overlay stays shown while a result lands).
    /// </summary>
    internal bool WaitUnder(Func<string, bool> condition, Func<string, bool>? shown = null) =>
        SpinWait.SpinUntil(() =>
        {
            string visible = Frame();
            if (shown is not null && !shown(visible))
                throw new Xunit.Sdk.XunitException("The shown page changed while a result landed under it: " +
                    Environment.NewLine + visible);
            return condition(Session!.RenderWorkingPageForTests(80, 24));
        }, TimeSpan.FromSeconds(10));

    internal string Stack => Session!.PageStackForTests;

    /// <summary>Waits until owner-loop work is queued (a background result posted), without running it.</summary>
    internal bool WaitPending() => SpinWait.SpinUntil(() => !_pending.IsEmpty, TimeSpan.FromSeconds(10));

    internal bool WaitIdle(Func<bool> condition) =>
        SpinWait.SpinUntil(() => { Frame(); return condition() && !Session!.HasActiveWork; }, TimeSpan.FromSeconds(15));

    internal void Key(string name, KeyMods mods = KeyMods.None) => Session!.OnKey(new KeyChord(name, mods), null);

    /// <summary>
    /// Type text as a terminal's legacy key encoding delivers it: a letter as its key, a capital with Shift (H-06; a fixture
    /// that sent capitals without Shift hid prompts that dropped them).
    /// </summary>
    internal void Type(string text)
    {
        foreach (char c in text)
            Session!.OnKey(new KeyChord(char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString(),
                char.IsAsciiLetterUpper(c) ? KeyMods.Shift : KeyMods.None), c.ToString());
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
