using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    /// <summary>
    /// The screen waits before handing the terminal to the shell, an editor or the parent shell while a reply to one of its
    /// questions may still be on its way (M-66, spec §3.9): keys typed meanwhile are dropped, and the status line says so.
    /// </summary>
    internal void WaitForTerminalReplies()
    {
        if (_disposed) return;
        _status = SessionMsg.WaitingForTerminalRepliesText;
        Changed?.Invoke();
    }
}
