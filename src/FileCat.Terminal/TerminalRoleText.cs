using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>What the roles that a painted theme resolves are called where a fallback is reported.</summary>
internal static class TerminalRoleText
{
    public static LocalizedText DisplayName(this TerminalRole role) => role is TerminalRole.CursorBar or TerminalRole.Secondary or
        TerminalRole.Path or TerminalRole.Marked or TerminalRole.Warning or TerminalRole.Error or TerminalRole.Success or
        TerminalRole.Folder or TerminalRole.Link or TerminalRole.Archive or TerminalRole.Program or TerminalRole.Compressed or
        TerminalRole.Encrypted or TerminalRole.TitleTarget or TerminalRole.InactiveCursor or TerminalRole.SearchHit or
        TerminalRole.ChangedByte or TerminalRole.Separator or TerminalRole.WarningCursor or TerminalRole.ErrorCursor
        ? TerminalMsg.RoleNameText(role)
        : throw new ArgumentOutOfRangeException(nameof(role), role, null);
}
