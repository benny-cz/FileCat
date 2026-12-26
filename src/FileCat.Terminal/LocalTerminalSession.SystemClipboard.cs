using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal;

/// <summary>
/// Copy path, Copy name and Copy hash (M-50): text the person asked for, put on the system clipboard through
/// <see cref="TerminalClipboard"/>, write-only. FileCat's file buffer (Ctrl+C, Ctrl+X, B) is another thing and stays
/// inside the session.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>Raw output for the terminal FileCat runs in, which the host writes through the toolkit's driver (OSC 52).</summary>
    internal event Action<string>? TerminalWriteRequested;

    /// <summary>
    /// What a new session writes a local route with. The test assembly replaces it before any session exists, so no test
    /// touches the real clipboard unless it sets <see cref="SystemClipboardWriter"/> itself.
    /// </summary>
    internal static Func<TerminalClipboard.Route, string?, string, LocalizedText?> DefaultSystemClipboardWriter { get; set; } =
        TerminalClipboard.Write;

    /// <summary>Writes a local route: null when the text is on the clipboard, else why not.</summary>
    internal Func<TerminalClipboard.Route, string?, string, LocalizedText?> SystemClipboardWriter { get; set; } = DefaultSystemClipboardWriter;

    private int _systemCopyGeneration;

    /// <summary>
    /// The focused item's full path or name; with nothing focused, or on "..", the folder's own. A path is a local one,
    /// or the server's own path in an SFTP panel; inside an archive or on a device there is no path another program could
    /// open, so only the name is copied there.
    /// </summary>
    private void CopyFocused(bool path)
    {
        void Say(LocalizedText text) => _status = text;
        if (Active.Location is not { } location) { _status = SessionMsg.ThisPanelHasNothingToCopyText; return; }
        bool item = Active.TryGetFocused(out var entry) && entry.Kind != EntryKind.Parent;
        // The item's own folder: in a panel of search results each item has its own.
        Location folder = item && entry.Tag is ResultTag result ? result.Parent : location;
        if (!path)
        {
            string? name = item ? entry.Name : FolderName(location);
            if (string.IsNullOrEmpty(name)) { _status = SessionMsg.ThisFolderHasNoNameToText; return; }
            CopyToSystemClipboard(CopiedText.Name, name, TerminalText.Evidence, Say);
            return;
        }
        if (folder.IsFileSystem)
        {
            string full = item ? Path.Join(folder.Path, entry.Name) : folder.Path;
            CopyToSystemClipboard(CopiedText.Path, full, TerminalText.BarePathEvidence, Say);
            return;
        }
        if (_remote is { } remote && remote.Owns(folder))
        {
            string server = remote.Provider.Resolve(folder);
            CopyToSystemClipboard(CopiedText.Path, item ? RemotePath.Combine(server, entry.Name) : server, TerminalText.Evidence, Say);
            return;
        }
        _status = SessionMsg.CopyPathCoversLocalItemsSftpText;
    }

    /// <summary>The folder's own name: the last part of a local or server path.</summary>
    private string? FolderName(Location location)
    {
        if (location.IsFileSystem) return Path.GetFileName(Path.TrimEndingDirectorySeparator(location.Path));
        if (_remote is { } remote && remote.Owns(location))
        {
            string server = remote.Provider.Resolve(location).TrimEnd('/');
            return server.Length == 0 ? null : server[(server.LastIndexOf('/') + 1)..];
        }
        return null;
    }

    /// <summary>
    /// Puts the text on the clipboard by this session's route and reports the outcome through <paramref name="report"/>,
    /// as evidence: a route's refusal and a failure, outside text, are escaped once here (H-17).
    /// Text that holds a line break, control or bidi character is copied as <paramref name="escape"/> writes it, and the
    /// report says so. A local program or the Win32 clipboard is written off the owner loop, so a stuck clipboard program
    /// never freezes the screen; OSC 52 goes to the host at once.
    /// </summary>
    /// <param name="hash">The name of the checksum's method, for a hash.</param>
    private void CopyToSystemClipboard(CopiedText what, string text, Func<string, string> escape, Action<LocalizedText> report,
        [Technical] string hash = "")
    {
        var (route, program, problem) = TerminalClipboard.Choose();
        if (problem is not null) { report(TerminalText.Evidence(problem)); return; }
        bool escaped = TerminalClipboard.NeedsEscape(text);
        string copied = escaped ? escape(text) : text;
        int generation = ++_systemCopyGeneration;
        if (route == TerminalClipboard.Route.Osc52)
        {
            if (TerminalWriteRequested is not { } write) { report(SessionMsg.NothingCopiedNoTerminalAttachedOscText); return; }
            write(TerminalClipboard.Osc52(copied));
            report(escaped ? SessionMsg.SentToTerminalClipboardEscapedText(what, hash) : SessionMsg.SentToTerminalClipboardText(what, hash));
            return;
        }
        var writer = SystemClipboardWriter;
        report(SessionMsg.CopyingToClipboardText(what, hash));
        _ = Task.Factory.StartNew(() =>
        {
            LocalizedText? failure;
            try { failure = writer(route, program, copied); }
            catch (Exception error) when (error is not OutOfMemoryException) { failure = ErrorText.ForPeople(error); }
            _owner.TryPost(() =>
            {
                if (_disposed || generation != _systemCopyGeneration) return;
                report(failure is not null ? SessionMsg.NotCopiedToClipboardText(what, hash, TerminalText.Evidence(failure))
                    : escaped ? SessionMsg.CopiedToClipboardEscapedText(what, hash, TerminalClipboard.Name(route))
                    : SessionMsg.CopiedToClipboardText(what, hash, TerminalClipboard.Name(route)));
                Changed?.Invoke();
            });
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
}
