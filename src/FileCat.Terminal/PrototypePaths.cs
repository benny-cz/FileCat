// l10n-file: technical (the folders of the private test fixture, which only FileCat's own test host opens)
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>Private fixture paths for the package 0 experiment.</summary>
internal sealed class PrototypePaths : ITerminalSessionPaths
{
    private readonly FileStream _sessionLock;
    private readonly AccountMutationCoordinator _mutationOwner;
    private readonly LocalFileSystemProvider? _scaleProvider;

    private PrototypePaths(string root, FileStream sessionLock, int scaleCount)
    {
        Left = Path.Join(root, "src");
        Right = Path.Join(root, "dst");
        Journals = Path.Join(root, "journals");
        Scratch = Path.Join(root, "scratch", Guid.NewGuid().ToString("N"));
        _sessionLock = sessionLock;
        _mutationOwner = new AccountMutationCoordinator(root);
        if (scaleCount > 0) _scaleProvider = new ScaleListingProvider(Left, Right, scaleCount);
    }

    internal string Left { get; }
    internal string Right { get; }
    internal string Journals { get; }
    internal string HexRecoveryDirectory => Path.Join(CoordinationRoot, "hex-recovery");
    internal string Scratch { get; }
    internal string CoordinationRoot => Path.GetDirectoryName(Left)!;
    public AccountMutationCoordinator MutationOwner => _mutationOwner;
    string ITerminalSessionPaths.Left => Left;
    string ITerminalSessionPaths.Right => Right;
    string ITerminalSessionPaths.Journals => Journals;
    LinuxHeldJournalDirectory? ITerminalSessionPaths.HeldJournals => null;
    string ITerminalSessionPaths.Scratch => Scratch;
    string ITerminalSessionPaths.ListingScratch => Scratch;
    string ITerminalSessionPaths.HexRecoveryDirectory => HexRecoveryDirectory;
    string? ITerminalSessionPaths.WorkingSetsFile => NoWorkingSets ? null : Path.Join(CoordinationRoot, "working-sets.json");

    /// <summary>For tests: a session with no working-sets file, so no result-set panel provider either.</summary>
    internal bool NoWorkingSets { get; set; }
    internal bool SimulateElevatedReadOnly { get; set; }
    bool ITerminalSessionPaths.ElevatedReadOnly => SimulateElevatedReadOnly;
    string? ITerminalSessionPaths.PromptHistoryPath => Path.Join(CoordinationRoot, TerminalPromptHistory.FileName);
    /// <summary>The fixture's settings folder is its root, beside the history and the working sets: tests put a key file there.</summary>
    string? ITerminalSessionPaths.KeyOverridesPath => Path.Join(CoordinationRoot, TerminalKeyOverrides.FileName);
    LocalFileSystemProvider? ITerminalSessionPaths.LocalProvider => _scaleProvider;
    long? ITerminalSessionPaths.ListingMemoryBudgetBytes => _scaleProvider is null ? null : 16L * 1024 * 1024;
    long? ITerminalSessionPaths.ListingIndexBudgetBytes => _scaleProvider is null ? null : 1L * 1024 * 1024;

    internal static PrototypePaths Open(string argument)
    {
        if (OperatingSystem.IsWindows())
            throw new NotSupportedException("The private copy prototype requires Linux or macOS.");
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new NotSupportedException("The private copy prototype requires Linux or macOS.");
        if (ProcessAuthority.IsElevatedOrRoot)
            throw new UnauthorizedAccessException("Run the private copy prototype as an ordinary user.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(argument));
        if (Path.GetDirectoryName(root) != "/tmp" || !Path.GetFileName(root).StartsWith("filecat-terminal-", StringComparison.Ordinal) ||
            !Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) ||
            (File.GetUnixFileMode(root) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new IOException("Use a private /tmp/filecat-terminal-* fixture with src and dst directories.");

        int scaleCount = 0;
        if (Environment.GetEnvironmentVariable("FILECAT_PRIVATE_SCALE_COUNT") is { } countText &&
            (!int.TryParse(countText, out scaleCount) || scaleCount is < 1 or > 1_000_000))
            throw new IOException("The private listing scale count must be between 1 and 1,000,000.");
        string lockPath = Path.Join(root, ".session-lock");
        if (IsLink(lockPath)) throw new IOException("The fixture lock must be an ordinary file.");
        var sessionLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var paths = new PrototypePaths(root, sessionLock, scaleCount);
        try
        {
            if (!Directory.Exists(paths.Left) || !Directory.Exists(paths.Right) ||
                IsLink(paths.Left) || IsLink(paths.Right) || IsLink(paths.Journals) ||
                IsLink(Path.GetDirectoryName(paths.Scratch)!))
                throw new IOException("The fixture needs ordinary src, dst and state directories.");
            Directory.CreateDirectory(paths.Journals, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(paths.HexRecoveryDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(paths.Scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return paths;
        }
        catch
        {
            paths.Dispose();
            throw;
        }
    }

    /// <summary>For tests: runs before a refusal is read, on the thread that reads it; it can hold the read, as a mount that
    /// stopped answering holds a stat.</summary>
    internal Action<string>? BeforeRefusal { get; set; }

    /// <summary>The fixture's own words, in English only, because no installed FileCat shows them.</summary>
    private static LocalizedText Say([DisplayText] string words) => LocalizedText.Rendered(words);

    internal LocalizedText? Refusal(string path)
    {
        BeforeRefusal?.Invoke(path);
        return FirstLink(path, out _) is { } found
            ? Say(found.Length == 0 ? "Choose a location within the fixture's src or dst directory."
                : "Links are unavailable in the private copy fixture.")
            : null;
    }

    LocalizedText? ITerminalSessionPaths.Refusal(string path) => Refusal(path);

    /// <summary>On the screen the refusal names the link, as the platforms' paths do (review round 3, pages #10).</summary>
    LocalizedText? ITerminalSessionPaths.RefusalShown(string path)
    {
        if (Refusal(path) is not { } words) return null;
        return FirstLink(path, out _) is { Length: > 0 } link
            ? Say(TerminalText.PathEvidence(link) + " is a link; links are unavailable in the private copy fixture.")
            : words;
    }

    void ITerminalSessionPaths.CompleteStartup() { }

    /// <summary>
    /// The first link from src or dst towards <paramref name="path"/>, looked at from the top down so no look resolves a
    /// link (review round 4, #4); "" for a path outside src and dst; null for none.
    /// </summary>
    private string? FirstLink(string path, out string? root)
    {
        root = null;
        var parts = new List<string>();
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
        {
            parts.Add(part);
            if (part == Left || part == Right) { root = part; break; }
        }
        if (root is null) return "";
        for (int i = parts.Count - 1; i >= 0; i--)
            if (IsLink(parts[i])) return parts[i];
        return null;
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public void Dispose()
    {
        // The listing store owns each scratch file. Remove the empty session folder after its workers retire.
        try { Directory.Delete(Scratch); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _mutationOwner.Dispose();
        _sessionLock.Dispose();
    }

    /// <summary>Private model stress only: the names are not real files, so mutation review must refuse them.</summary>
    private sealed class ScaleListingProvider(string left, string right, int count) : LocalFileSystemProvider
    {
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
        {
            if (location.Path != left && location.Path != right)
                return base.EnumerateAsync(location, sink, ct);
            var batch = new EntryData[512];
            for (int from = 0; from < count; from += batch.Length)
            {
                ct.ThrowIfCancellationRequested();
                int length = Math.Min(batch.Length, count - from);
                for (int i = 0; i < length; i++)
                {
                    int sequence = count - from - i - 1;
                    string name = $"file-{sequence:0000000}-{(sequence % 2 == 0 ? "even" : "odd")}-long-αβγ.txt";
                    batch[i] = new EntryData(name, EntryKind.File, sequence);
                }
                sink.AddBatch(batch.AsSpan(0, length));
            }
            return Task.CompletedTask;
        }
    }
}
