using System.Text.Json;
using System.Text.Json.Serialization;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>The hotlist's saved folders (I-07), in the order they were added.</summary>
internal sealed class TerminalBookmarksState : IVersionedState
{
    public int SchemaVersion { get; set; } = TerminalBookmarks.Schema;
    public List<string> Folders { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(TerminalBookmarksState))]
internal sealed partial class TerminalBookmarksJsonContext : JsonSerializerContext;

/// <summary>
/// The hotlist (I-07): local folders the person bookmarked, in the order added, at most <see cref="Limit"/>. They are kept in
/// terminal-bookmarks.json in the terminal settings folder, beside the prompt history. Each change is applied to what is
/// saved, under the shared writer claim, so two sessions do not undo each other's bookmarks. An elevated or root session,
/// or one without a settings folder, keeps its hotlist in memory, and a file written by a newer FileCat is read but never
/// replaced. A folder that is not an absolute path, holds a control character or is longer than <see cref="MaxPath"/> is
/// never kept.
/// </summary>
internal sealed class TerminalBookmarks
{
    internal const int Schema = 1, Limit = 100, MaxPath = 4096;
    [Technical]
    internal const string FileName = "terminal-bookmarks.json";

    private readonly string? _path;
    private readonly List<string> _folders = [];

    internal TerminalBookmarks(string? path)
    {
        if (path is null || ProcessAuthority.IsElevatedOrRoot) return;
        var saved = JsonFileStore.Load(path, TerminalBookmarksJsonContext.Default.TerminalBookmarksState, Schema, () => new(),
            out var status);
        if (status is not (StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or
            StateLoadStatus.UnavailableReadOnly))
            _path = path;
        Merge(_folders, saved.Folders);
    }

    /// <summary>The folders, in the order they were added.</summary>
    internal IReadOnlyList<string> Folders => _folders;

    /// <summary>Whether changes are saved: false in memory only (elevated, no settings folder, or a newer file).</summary>
    internal bool Persists => _path is not null;

    /// <summary>A folder the hotlist may keep: an absolute path with no control character, within the length limit.</summary>
    internal static bool MayKeep(string? folder) =>
        folder is { Length: > 0 and <= MaxPath } && Path.IsPathFullyQualified(folder) && !folder.Any(TerminalFrame.IsUnsafe);

    private static void Merge(List<string> into, IEnumerable<string?>? folders)
    {
        foreach (string? folder in folders ?? [])
            if (MayKeep(folder) && !into.Contains(folder!, StringComparer.Ordinal) && into.Count < Limit) into.Add(folder!);
    }

    /// <summary>Adds a folder at the end. Null when it is kept (and saved where the hotlist persists), else why not.</summary>
    internal LocalizedText? Add(string folder)
    {
        if (!MayKeep(folder)) return TerminalMsg.OnlyOrdinaryLocalFolderCanBookmarkedText;
        if (_folders.Contains(folder, StringComparer.Ordinal)) return TerminalMsg.FolderAlreadyInHotlistText;
        if (_folders.Count >= Limit) return TerminalMsg.HotlistHoldsAtMostFoldersText(Limit);
        return Change(folders => { if (!folders.Contains(folder, StringComparer.Ordinal) && folders.Count < Limit) folders.Add(folder); });
    }

    /// <summary>Removes a folder. Null when it is gone (and saved where the hotlist persists), else why not.</summary>
    internal LocalizedText? Remove(string folder) => Change(folders => folders.Remove(folder));

    private LocalizedText? Change(Action<List<string>> change)
    {
        change(_folders);
        if (_path is not { } path) return null;
        try
        {
            WorkspaceAutosaveSlot.WithShortWriterLock(path, verify =>
            {
                // What another session saved meanwhile stays; this change is applied to it.
                var saved = JsonFileStore.Load(path, TerminalBookmarksJsonContext.Default.TerminalBookmarksState, Schema, () => new(),
                    out var status);
                if (status is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or
                    StateLoadStatus.UnavailableReadOnly)
                    throw Fault.New<IOException>(TerminalMsg.SavedHotlistReadOnlyText);
                var merged = new List<string>();
                Merge(merged, saved.Folders);
                change(merged);
                verify();
                JsonFileStore.Save(path, new TerminalBookmarksState { Folders = merged },
                    TerminalBookmarksJsonContext.Default.TerminalBookmarksState);
                _folders.Clear();
                _folders.AddRange(merged);
            });
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return TerminalMsg.HotlistChangedThisSessionOnlyText(ErrorText.ForPeople(ex));
        }
    }
}
