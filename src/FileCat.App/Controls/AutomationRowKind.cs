using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Controls;

/// <summary>What a row of the file list is, as a screen reader names it.</summary>
internal enum AutomationRowKind
{
    ParentNavigation,
    /// <summary>The item's provider words the kind itself (an entry's <see cref="Core.FileSystem.IDisplayDetails"/>).</summary>
    ProviderItem,
    Folder,
    Drive,
    Server,
    Share,
    RegistryKey,
    RegistryValue,
    File,
}

/// <summary>What the panel of a file list is for the commands, as a screen reader names it.</summary>
internal enum PanelRole { Source, Target, None }

internal static class AutomationRowKindText
{
    /// <summary>The kind in words. <see cref="AutomationRowKind.ProviderItem"/> has none: its provider's words are shown.</summary>
    [DisplayText]
    public static string DisplayName(this AutomationRowKind kind) => ControlsMsg.RowKindName(kind);
}
