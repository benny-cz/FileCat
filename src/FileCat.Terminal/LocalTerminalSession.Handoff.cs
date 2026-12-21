using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// F4 hands a focused local file or retained private server edit to the configured terminal editor; Ctrl+O opens a shell in the
/// active folder. The host closes FileCat's screen, runs the child in the foreground and reopens the same session;
/// jobs keep running meanwhile and their decisions wait in Operations. An editor holds the account mutation lease
/// until it exits; a shell is an external writer, so FileCat only rechecks the panels when it returns.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private TerminalHandoff? _handoff;

    /// <summary>The host closes its screen and calls <see cref="TakeHandoff"/>.</summary>
    internal event Action? HandoffRequested;

    /// <summary>The active panel's local folder for --choosedir (I-06): inside an archive, the archive's own folder.</summary>
    internal string? ChosenDirectory => Active.Location is { IsFileSystem: true } here ? here.Path
        : InArchive(Active) && Active.Location is { } inside && OuterPath(inside) is { } archive ? Path.GetDirectoryName(archive) : null;

    /// <summary>The terminal title FILECAT_TITLE asks for (I-06): the active local folder; null when it is off.</summary>
    internal string? WindowTitle => TerminalShellIntegration.TitleEnabled
        ? TerminalShellIntegration.Title(Active.Location is { IsFileSystem: true } here ? here.Path : null) : null;

    internal TerminalHandoff? TakeHandoff()
    {
        var handoff = _handoff;
        _handoff = null;
        return handoff;
    }

    private bool CanHandOff(out string refusal)
    {
        refusal = _exitWhenIdle ? "FileCat is exiting when idle; no program can be started." :
            _foregroundLost ? "The terminal is gone." :
            _handoff is not null ? "A program is already starting." : "";
        return refusal.Length == 0;
    }

    private void OpenEditor()
    {
        if (InArchive(Active)) { OpenArchiveEdit(); return; }
        if (IsRemote(Active))
        { OpenRemoteEdit(); return; }
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        if (!Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File || entry.Has(EntryFlags.Link) ||
            Active.Location is not { IsFileSystem: true } location)
        { _status = "Focus an ordinary file to edit it."; return; }
        string path = Path.Join(location.Path, entry.Name);
        // The path's refusal and the file's kind stat it: read off the loop, and the editor starts when they pass (review
        // round 3, pages #3).
        WhenPanelPathAllowed(path, () => EditLocalFile(path, location), also: () => TerminalLocalFacts.IsOrdinaryFile(path) ? null
            : "The focused item is no longer an ordinary file. Ctrl+R refreshes the panel.");
    }

    private void EditLocalFile(string path, Location location)
    {
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        if (TerminalHandoff.EditorCommand(out string problem) is not { } editor) { _status = problem; return; }
        var lease = _paths.MutationOwner.TryAcquire();
        if (lease is null)
        { _status = "Another FileCat session owns file changes now; the editor was not started."; return; }
        _handoff = new TerminalHandoff(editor.Executable, [.. editor.Arguments, path], location.Path,
            "filecat-tui: editing " + TerminalText.PathEvidence(path) + " with " + editor.Executable +
            ". FileCat returns when the editor exits.", path, lease);
        HandoffRequested?.Invoke();
    }

    private void OpenShell()
    {
        if (RefuseInArchive()) return;
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        const string Refused = "Open an ordinary local folder before starting a shell there.";
        if (Active.Location is not { IsFileSystem: true } location) { _status = Refused; return; }
        // The folder's refusal and kind stat it: read off the loop, and the shell starts when they pass (review round 3,
        // pages #3).
        WhenPanelPathAllowed(location.Path, () => StartShell(location), Refused,
            also: () => TerminalLocalFacts.IsOrdinaryDirectory(location.Path) ? null : Refused);
    }

    private void StartShell(Location location)
    {
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        if (TerminalHandoff.ShellCommand(out string problem) is not { } shell) { _status = problem; return; }
        _handoff = new TerminalHandoff(shell, [], location.Path,
            "filecat-tui: shell in " + TerminalText.PathEvidence(location.Path) +
            ". FileCat does not review what you change here. Type exit to return.", null, null)
        { FollowsDirectory = true };
        HandoffRequested?.Invoke();
    }

    /// <summary>Back from the child: release its ownership and recheck what it may have changed.</summary>
    internal void HandoffFinished(TerminalHandoff handoff, int exitCode, string? failure = null)
    {
        handoff.Dispose();
        if (_disposed) return;
        if (FinishCommand(handoff, failure))
        {
            Changed?.Invoke();
            return;
        }
        // A child run for the session's own sake (the root census, terminal gate 1) reports to the flow that asked for it.
        if (handoff.Completed is { } completed)
        {
            completed(exitCode, handoff.CapturedOutput, failure);
            Changed?.Invoke();
            return;
        }
        string program = Path.GetFileName(handoff.Executable);
        StatusEvidence(failure is not null ? TerminalText.Evidence(program) + " could not run: " + TerminalText.Evidence(failure) :
            exitCode == 0 ? (handoff.IsCommand ? "Command finished; panels rechecked." : handoff.EditedPath is null
                ? "Back from the shell; panels rechecked." : "Back from " + TerminalText.Evidence(program) + "; panels rechecked.")
            : $"{TerminalText.Evidence(program)} exited with code {exitCode}; panels rechecked.");
        foreach (var listing in _panels)
            if (listing.State is ListingState.Complete or ListingState.Failed) listing.Refresh();
        AfterRemoteEditor(handoff);
        AfterArchiveEditor(handoff);
        // The active panel follows the folder the shell was last in (I-06), when that is an ordinary local folder. It is
        // checked off the loop: a shell that ended in a mount that stopped answering cannot keep the screen from coming
        // back (review round 2, #3; core review #10). The panel follows only if it still shows what it showed.
        if (failure is null && handoff.LastDirectory is { } last && Active.Location is { IsFileSystem: true } here &&
            !string.Equals(Path.TrimEndingDirectorySeparator(last), Path.TrimEndingDirectorySeparator(here.Path), StringComparison.Ordinal))
        {
            var paths = _paths;
            // Bound to the panel and tab as they show now (review round 5, nit 12): a tab switch to the same folder moved it.
            var asNow = PanelAsNow();
            CheckOffLoop(last, () => TerminalLocalFacts.IsOrdinaryDirectory(last) && paths.Refusal(last) is null,
                asNow,
                ordinary =>
                {
                    if (!ordinary) return;
                    NavigateActive(Location.FileSystem(last));
                    StatusEvidence("Back from the shell; the panel follows its last folder, " + TerminalText.PathEvidence(last) + ".");
                },
                late: _ => StatusEvidence("Back from the shell; its last folder " + TerminalText.PathEvidence(last) +
                    " did not answer, so the panel stays."));
        }
        Changed?.Invoke();
    }
}
