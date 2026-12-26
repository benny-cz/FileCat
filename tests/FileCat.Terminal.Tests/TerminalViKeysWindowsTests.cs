using System.Collections.Concurrent;
using System.Text;
using FileCat.Core.Analysis;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Vi keys (M-47) and the Actions palette (I-08) in a Windows session: the same translation on the Windows file system and
/// provider, from a key file in the session's settings folder.
/// </summary>
public sealed class TerminalViKeysWindowsTests
{
    /// <summary>The Windows test paths, with a key file in the fixture's root.</summary>
    private sealed class ViPaths(WindowsPermissionTerminalTests.WindowsTestPaths inner) : ITerminalSessionPaths
    {
        private ITerminalSessionPaths Inner => inner;
        internal WindowsPermissionTerminalTests.WindowsTestPaths Windows => inner;
        public string? KeyOverridesPath { get; } = Path.Join(Path.GetDirectoryName(inner.Left), TerminalKeyOverrides.FileName);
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
        public LocalizedText? Refusal(string path) => Inner.Refusal(path);
        public void CompleteStartup() => Inner.CompleteStartup();
        public void Dispose() => Inner.Dispose();
    }

    private sealed class Harness : IDisposable
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private readonly OwnerDispatcher _owner;
        private readonly ViPaths _paths;

        internal Harness(Action<string> populate)
        {
            _paths = new ViPaths(new WindowsPermissionTerminalTests.WindowsTestPaths());
            File.WriteAllText(_paths.KeyOverridesPath!, "{ \"navigation\": \"vi\" }");
            populate(_paths.Left);
            _owner = new OwnerDispatcher(_pending.Enqueue);
            var paths = _paths.Windows;
            Session = new LocalTerminalSession(_paths, _owner, jobFactory: (files, providers) =>
                new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                    mutationCoordinator: paths.MutationOwner));
        }

        internal LocalTerminalSession Session { get; }

        internal string Frame()
        {
            while (_pending.TryDequeue(out var callback)) callback();
            return Session.Render(80, 24).AsMonospaceText();
        }

        internal bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));

        internal void Key(string key, KeyMods mods = KeyMods.None) => Session.OnKey(new KeyChord(key, mods), null);

        internal void Type(string text)
        {
            foreach (char c in text)
                Session.OnKey(new KeyChord(char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString(),
                    char.IsAsciiLetterUpper(c) ? KeyMods.Shift : KeyMods.None), c.ToString());
        }

        internal string Stack => Session.PageStackForTests;

        public void Dispose()
        {
            _owner.Stop();
            Session.Dispose();
            _paths.Dispose();
        }
    }

    private static string FocusedRow(string frame) =>
        frame.Split('\n').FirstOrDefault(line => line.StartsWith('>')) ?? "";

    [Fact]
    public void Vi_keys_browse_view_and_search_in_a_windows_session()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("The Windows session paths need Windows."); return; }
        // The Windows test paths refuse src itself as a place to go to, so the folders are one level down: sub\deeper.
        using var harness = new Harness(source =>
        {
            Directory.CreateDirectory(Path.Join(source, "sub", "deeper"));
            File.WriteAllText(Path.Join(source, "sub", "deeper", "inner.txt"), "inner");
            var lines = new StringBuilder();
            for (int i = 1; i <= 300; i++) lines.Append($"line {i:000}: ").Append(i % 50 == 0 ? "mark" : "words").Append('\n');
            File.WriteAllText(Path.Join(source, "sub", "numbers.txt"), lines.ToString());
        });
        Assert.True(harness.Wait(frame => frame.Contains("sub", StringComparison.Ordinal)), harness.Frame());
        // gg to the top, j to sub\ and l into it; j to deeper\, l opens it and h goes back up to it; G is the end.
        harness.Type("gg");
        harness.Type("j");
        Assert.Contains("sub", FocusedRow(harness.Frame()), StringComparison.Ordinal);
        harness.Type("l");
        Assert.True(harness.Wait(frame => frame.Contains("numbers.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Type("j");
        Assert.Contains("deeper", FocusedRow(harness.Frame()), StringComparison.Ordinal);
        harness.Type("l");
        Assert.True(harness.Wait(frame => frame.Contains("inner.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Type("h");
        Assert.True(harness.Wait(frame => FocusedRow(frame).Contains("deeper", StringComparison.Ordinal)), harness.Frame());
        harness.Type("G");
        Assert.Contains("numbers.txt", FocusedRow(harness.Frame()), StringComparison.Ordinal);
        // The viewer: G, then :120 in its palette.
        harness.Key("F3");
        Assert.True(harness.Wait(frame => frame.Contains("line 001:", StringComparison.Ordinal)), harness.Frame());
        harness.Type("G");
        Assert.True(harness.Wait(frame => frame.Contains("line 300:", StringComparison.Ordinal)), harness.Frame());
        harness.Type(":");
        Assert.Contains("VIEWER / COMMANDS", harness.Frame(), StringComparison.Ordinal);
        harness.Type("120");
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Split('\n')[4].Contains("line 120:", StringComparison.Ordinal)), harness.Frame());
        harness.Type("q");
        Assert.Equal("Panels", harness.Stack);
        // ? opens Help on the panels, and there ? searches backward; q closes it.
        harness.Type("?");
        Assert.Equal("Panels > Help", harness.Stack);
        harness.Frame();
        harness.Type("G?");
        Assert.Contains("Find backward in Help >", harness.Frame(), StringComparison.Ordinal);
        harness.Type("stop");
        harness.Key("Enter");
        Assert.Contains("Found stop.  n previous  N next", harness.Frame(), StringComparison.Ordinal);
        harness.Type("q");
        Assert.Equal("Panels", harness.Stack);
        // : is the Actions palette: "prop" finds the properties entry, which Enter runs.
        harness.Type(":");
        harness.Type("prop");
        Assert.Contains("properties", FocusedRow(harness.Frame()), StringComparison.Ordinal);
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Contains("PROPERTIES", StringComparison.Ordinal)), harness.Frame());
        harness.Type("q");
        Assert.Equal("Panels", harness.Stack);
    }
}
