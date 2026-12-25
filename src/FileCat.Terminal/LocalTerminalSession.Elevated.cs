using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private static LocalizedText ElevatedBanner(bool narrow) => narrow
        ? SessionMsg.ElevatedBannerShortText(ProcessAuthority.Account) : SessionMsg.ElevatedBannerText(ProcessAuthority.Account);

    /// <summary>
    /// An elevated terminal has no ordinary requester or durable recovery journal. Dispatch only this closed set of
    /// inspection gestures; never enter a page that can submit work, launch a program or load a profile rule.
    /// </summary>
    private void ElevatedReadOnlyKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("F10", KeyMods.None)) { StopRequested?.Invoke(); return; }
        if (key == new KeyChord("F1", KeyMods.None) || VisiblePage == Page.Panels && text == "?")
        {
            if (VisiblePage == Page.Help) CloseHelp(); else ShowHelpOverlay();
            return;
        }
        if (VisiblePage == Page.Help)
        {
            if (_helpSearching || key.Mods == KeyMods.None && key.Key is
                ("Escape" or "Enter" or "Up" or "Down" or "PageUp" or "PageDown" or "Left" or "Right" or
                 "Home" or "End" or "/" or "?" or "N" or "n" or "1" or "2" or "3" or "4" or "5"))
                HelpKey(key, text);
            return;
        }
        if (VisiblePage == Page.ViewerSearch) { ViewerSearchKey(key, text); return; }
        if (VisiblePage == Page.ViewerGoTo) { ViewerGoToKey(key, text); return; }
        if (VisiblePage == Page.Viewer)
        {
            if (key.Mods == KeyMods.None && key.Key is
                ("Escape" or "Q" or "q" or "Up" or "Down" or "Left" or "Right" or "PageUp" or "PageDown" or
                 "Home" or "End" or "Tab" or "F8" or "C" or "S" or "R" or "G" or "g" or "J" or "j" or
                 "K" or "k" or "E" or "e" or "Y" or "y" or "D" or "d" or "U" or "u" or "F" or "f" or
                 "B" or "b" or "N" or "n" or "P" or "p" or "Space" or "/" or "?" or ":"))
                ViewerKey(key, text);
            return;
        }
        if (VisiblePage != Page.Panels) return;
        if (key == new KeyChord("R", KeyMods.Ctrl)) { Active.Refresh(); return; }
        if (key.Mods == KeyMods.None && key.Key is
            ("Up" or "Down" or "PageUp" or "PageDown" or "Home" or "End" or "Tab" or "Backspace" or "F3") ||
            key == new KeyChord("F3", KeyMods.Alt) || key == new KeyChord("PageUp", KeyMods.Ctrl))
        { PanelKey(key, text); return; }
        if (key == new KeyChord("Enter", KeyMods.None) && Active.Location is { IsFileSystem: true } &&
            Active.TryGetFocused(out var entry) && entry.Kind is EntryKind.Directory or EntryKind.Parent &&
            !entry.Has(EntryFlags.Link))
        { PanelKey(key, text); return; }
        _status = SessionMsg.ElevatedInspectionReadOnlyBrowseLocalText();
    }
}
