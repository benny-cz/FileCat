using FileCat.App.Services;
using FileCat.Core.State;

namespace FileCat.App.ViewModels;

internal sealed record ImportSelection(IReadOnlyList<WorkspaceState> Workspaces, IReadOnlyList<BookmarkEntry> Bookmarks,
    IReadOnlyDictionary<ImportedPreference, bool> Preferences);

internal sealed class ImportSaveResult
{
    internal List<string> Workspaces { get; } = [];
    internal List<string> Errors { get; } = [];
    internal int Bookmarks { get; set; }
    internal int Preferences { get; set; }
    internal int DuplicateBookmarks { get; set; }
    internal int UnnumberedBookmarks { get; set; }
}

internal sealed record ImportBookmarkMerge(List<BookmarkEntry> Additions, int Duplicates, int Unnumbered);

public sealed partial class MainViewModel
{
    internal async Task RenameTabAsync(TabViewModel tab)
    {
        var answer = await Dialogs.PromptAsync(new PromptOptions("Rename tab", "Tab name")
        {
            Text = tab.CustomName ?? tab.Title,
            Hint = "Clear the name to use the current folder’s name automatically.",
            ConfirmText = "Save",
            Validate = name => name.Trim().Length > TabViewModel.MaxCustomNameLength
                ? $"Use at most {TabViewModel.MaxCustomNameLength} characters."
                : name.Any(char.IsControl) ? "Use a single line of text." : null,
        });
        if (answer is not null && Workspace.Panels.Any(panel => panel.Tabs.Contains(tab)))
            tab.CustomName = answer.Text;
    }

    internal IReadOnlyList<string> SuggestedImportNames(IEnumerable<ImportedWorkspace> workspaces, string sourceLabel)
    {
        var taken = NamedWorkspaces().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return workspaces.Select(workspace =>
        {
            string stem = new string(workspace.State.Name.Trim().Take(80).Select(c =>
                char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '-' : c).ToArray()).TrimEnd(' ', '.');
            if (WorkspaceNameProblem(stem) is not null || !WellFormedName(stem)) stem = sourceLabel;
            string name = stem;
            for (int suffix = 2; !taken.Add(name); suffix++) name = $"{stem} ({suffix})";
            return name;
        }).ToList();
    }

    private static bool WellFormedName(string text)
    {
        try { _ = new System.Text.UTF8Encoding(false, true).GetByteCount(text); return true; }
        catch (System.Text.EncoderFallbackException) { return false; }
    }

    internal bool ImportReadOnly => Services.SettingsReadOnly || ProcessAuthority.IsElevatedOrRoot;

    internal static ImportBookmarkMerge MergeImportedBookmarks(IEnumerable<BookmarkEntry> existing, IEnumerable<BookmarkEntry> imported)
    {
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var slots = new HashSet<int>();
        foreach (var item in existing)
        {
            if (item.Slot is int slot) slots.Add(slot);
            Remember(item);
        }
        int duplicates = 0, unnumbered = 0;
        var additions = new List<BookmarkEntry>();
        foreach (var item in imported)
        {
            if (!Remember(item))
            {
                duplicates++;
                continue;
            }
            int? slot = item.Slot;
            if (slot.HasValue && !slots.Add(slot.Value))
            {
                unnumbered++;
                slot = null;
            }
            additions.Add(new BookmarkEntry { Name = item.Name, Location = item.Location, Slot = slot });
        }
        return new ImportBookmarkMerge(additions, duplicates, unnumbered);

        bool Remember(BookmarkEntry item)
        {
            if (item.Location is not { IsFileSystem: true } location) return false;
            if (!names.TryGetValue(item.Name, out var paths)) names.Add(item.Name, paths = new(pathComparer));
            return paths.Add(SettingsImport.Folder(location.Path)?.Path ?? location.Path);
        }
    }

    internal async Task<ImportSaveResult> SaveSettingsImportAsync(ImportSelection selection)
    {
        var result = new ImportSaveResult();
        if (ImportReadOnly)
        {
            result.Errors.Add("FileCat settings are read-only.");
            return result;
        }

        if (selection.Workspaces.Count > 0)
        {
            await Task.Run(() =>
            {
                var names = NamedWorkspaces().ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var state in selection.Workspaces)
                {
                    if (WorkspaceNameProblem(state.Name) is { } problem)
                    {
                        result.Errors.Add($"Workspace “{Formatters.SafeName(state.Name)}” was skipped. {problem}");
                        continue;
                    }
                    if (TabCount(state) > MaxSwitchTabs)
                    {
                        result.Errors.Add($"Workspace “{Formatters.SafeName(state.Name)}” exceeds the {MaxSwitchTabs}-tab limit.");
                        continue;
                    }
                    if (!names.Add(state.Name))
                    {
                        result.Errors.Add($"Workspace name “{Formatters.SafeName(state.Name)}” is already in use.");
                        continue;
                    }
                    try
                    {
                        Services.WriteImportedWorkspace(WorkspacePath(state.Name), state);
                        result.Workspaces.Add(state.Name);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        result.Errors.Add($"Could not save workspace “{Formatters.SafeName(state.Name)}”. {Formatters.SafeName(ex.Message)}");
                    }
                }
            });
        }

        if (selection.Bookmarks.Count > 0)
        {
            var old = Services.History.Bookmarks;
            var merge = MergeImportedBookmarks(old, selection.Bookmarks);
            result.DuplicateBookmarks = merge.Duplicates;
            if (merge.Additions.Count > 0)
            {
                Services.History.Bookmarks = [.. old, .. merge.Additions];
                try
                {
                    Services.WriteHistory();
                    result.Bookmarks = merge.Additions.Count;
                    result.UnnumberedBookmarks = merge.Unnumbered;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Services.History.Bookmarks = old;
                    result.Errors.Add("Could not save bookmarks. " + Formatters.SafeName(ex.Message));
                }
            }
        }

        var settings = Services.Settings;
        var before = selection.Preferences.Keys.ToDictionary(key => key, key => SettingsImport.CurrentPreference(settings, key));
        var changes = selection.Preferences.Where(pair => before[pair.Key] != pair.Value).ToList();
        if (changes.Count > 0)
        {
            foreach (var (key, value) in changes) SettingsImport.SetPreference(settings, key, value);
            try
            {
                Services.WriteSettings();
                result.Preferences = changes.Count;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                foreach (var (key, value) in before) SettingsImport.SetPreference(settings, key, value);
                result.Errors.Add("Could not save preferences. " + Formatters.SafeName(ex.Message));
            }
            if (result.Preferences > 0) ApplySettingsToView();
        }
        if (result.Bookmarks > 0 || result.Preferences > 0) Services.AnnounceStateSaved();
        return result;
    }
}
