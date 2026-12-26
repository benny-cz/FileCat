using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Permissions;

/// <summary>A basic combination of Windows file rights, as Explorer names it.</summary>
public enum WindowsAccessKind
{
    /// <summary>The mask is no basic combination.</summary>
    Special,
    FullControl,
    Modify,
    ReadAndExecute,
    ListFolderContents,
    Read,
}

public static class WindowsAccessKindText
{
    public static LocalizedText DisplayName(this WindowsAccessKind kind) => kind switch
    {
        WindowsAccessKind.FullControl => PermissionsMsg.FullControlText,
        WindowsAccessKind.Modify => PermissionsMsg.ModifyText,
        WindowsAccessKind.ReadAndExecute => PermissionsMsg.ReadExecuteText,
        WindowsAccessKind.ListFolderContents => PermissionsMsg.ListFolderContentsText,
        WindowsAccessKind.Read => PermissionsMsg.ReadText,
        _ => PermissionsMsg.SpecialText,
    };
}
