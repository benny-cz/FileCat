using System.Text.Json;
using System.Text.Json.Serialization;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>The saved prompt histories (M-36): per prompt, oldest first.</summary>
internal sealed class TerminalPromptHistoryState : IVersionedState
{
    public int SchemaVersion { get; set; } = TerminalPromptHistory.Schema;
    public Dictionary<string, List<string>> Prompts { get; set; } = new(StringComparer.Ordinal);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(TerminalPromptHistoryState))]
internal sealed partial class TerminalStateJsonContext : JsonSerializerContext;

/// <summary>
/// What the terminal's prompts were given (M-36), per prompt and newest last: Location, the copy and move destination, the
/// filter, the mark masks and the Find form's two fields. At most <see cref="Limit"/> entries a prompt. Each new entry is
/// saved in the terminal settings folder off the caller's thread, merged under the shared writer claim with what another
/// session saved meanwhile. An elevated or root session, or one without a settings folder, keeps its history in memory, and
/// a file written by a newer FileCat is read but never replaced. An entry that names a password (a URL's user:password@),
/// holds a control character or is longer than <see cref="MaxEntry"/> is never kept.
/// </summary>
internal sealed class TerminalPromptHistory
{
    internal const int Schema = 1, Limit = 100, MaxEntry = 4096;
    internal const string FileName = "terminal-history.json";
    internal const string Location = "location", Destination = "destination", Filter = "filter", Mask = "mask",
        FindNames = "find-names", FindText = "find-text";

    private readonly string? _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<string>> _entries = new(StringComparer.Ordinal);
    // This session's entries not saved yet, oldest first.
    private readonly List<(string Prompt, string Entry)> _unsaved = [];
    private Task _saving = Task.CompletedTask;
    private bool _failureReported;

    internal TerminalPromptHistory(string? path)
    {
        if (path is null || ProcessAuthority.IsElevatedOrRoot) return;
        var saved = JsonFileStore.Load(path, TerminalStateJsonContext.Default.TerminalPromptHistoryState, Schema, () => new(),
            out var status);
        if (status is not (StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or
            StateLoadStatus.UnavailableReadOnly))
            _path = path;
        lock (_gate) AddAll(_entries, saved);
    }

    /// <summary>Why saving failed, said once; the history stays in memory.</summary>
    internal event Action<string>? SaveFailed;

    /// <summary>Whether saving is possible: false in memory only (elevated, no settings folder, or a newer file).</summary>
    internal bool Persists => _path is not null;

    /// <summary>A prompt's entries, oldest first.</summary>
    internal IReadOnlyList<string> Entries(string prompt)
    {
        lock (_gate) return _entries.TryGetValue(prompt, out var list) ? [.. list] : [];
    }

    /// <summary>Whether an entry may be kept: one line, not too long, and no password in a URL's user information.</summary>
    internal static bool MayRemember(string entry)
    {
        if (entry.Length == 0 || entry.Length > MaxEntry || entry.Any(char.IsControl)) return false;
        int scheme = entry.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0) return true;
        int start = scheme + 3;
        int end = entry.IndexOfAny(['/', '?', '#'], start);
        string authority = end < 0 ? entry[start..] : entry[start..end];
        int at = authority.LastIndexOf('@');
        return at < 0 || !authority[..at].Contains(':');
    }

    /// <summary>Keeps an entry as the prompt's newest (an equal older one moves up) and saves it off the caller's thread.</summary>
    internal void Remember(string prompt, string entry)
    {
        if (!MayRemember(entry)) return;
        lock (_gate)
        {
            Add(_entries, prompt, entry);
            if (_path is null) return;
            _unsaved.Add((prompt, entry));
            _saving = _saving.ContinueWith(_ => Save(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Waits a bounded time for the saves under way (at exit).</summary>
    internal void Flush(TimeSpan timeout)
    {
        Task saving;
        lock (_gate) saving = _saving;
        try { saving.Wait(timeout); }
        catch (AggregateException) { }
    }

    private static void Add(Dictionary<string, List<string>> entries, string prompt, string entry)
    {
        if (!entries.TryGetValue(prompt, out var list)) entries[prompt] = list = [];
        list.Remove(entry);
        list.Add(entry);
        if (list.Count > Limit) list.RemoveRange(0, list.Count - Limit);
    }

    private static void AddAll(Dictionary<string, List<string>> entries, TerminalPromptHistoryState state)
    {
        foreach (var (prompt, list) in state.Prompts)
            foreach (string entry in list ?? [])
                if (entry is not null && MayRemember(entry)) Add(entries, prompt, entry);
    }

    private void Save()
    {
        (string Prompt, string Entry)[] pending;
        lock (_gate) pending = [.. _unsaved];
        if (pending.Length == 0 || _path is not { } path) return;
        try
        {
            WorkspaceAutosaveSlot.WithShortWriterLock(path, verify =>
            {
                // What another session saved meanwhile stays; this session's new entries go after it.
                var saved = JsonFileStore.Load(path, TerminalStateJsonContext.Default.TerminalPromptHistoryState, Schema,
                    () => new(), out var status);
                if (status is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or
                    StateLoadStatus.UnavailableReadOnly)
                    throw new IOException("The saved prompt history is read-only here.");
                var merged = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                AddAll(merged, saved);
                foreach (var (prompt, entry) in pending) Add(merged, prompt, entry);
                verify();
                JsonFileStore.Save(path, new TerminalPromptHistoryState { Prompts = merged },
                    TerminalStateJsonContext.Default.TerminalPromptHistoryState);
            });
            lock (_gate) _unsaved.RemoveRange(0, pending.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            bool report;
            lock (_gate) { report = !_failureReported; _failureReported = true; }
            if (report) SaveFailed?.Invoke(ex.Message);
        }
    }
}
