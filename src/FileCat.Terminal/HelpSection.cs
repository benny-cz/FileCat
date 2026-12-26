using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>A section of the key atlas (Help).</summary>
internal enum HelpSection
{
    Panels,
    ViKeys,
    Prompts,
    InspectAndAct,
    FindFiles,
    Archives,
    DiskImageRecovery,
    RemoteFolders,
    BulkRename,
    QuickViewAndLinks,
    CompareDirectories,
    CompareFiles,
    Checksums,
    DiskUsage,
    ReviewedTransfers,
    Delete,
    CreateItems,
    Undo,
    OperationsAndRecovery,
    EditorAndShell,
    Viewer,
    TerminalNotes,

    /// <summary>The keys of the terminal that FileCat runs in.</summary>
    ThisTerminal,
}

internal static class HelpSectionText
{
    /// <summary>The section's heading.</summary>
    public static LocalizedText DisplayName(this HelpSection section) => section == HelpSection.Delete
        ? TerminalMsg.HelpHeadingDeleteText(RecycleText.Kind) : TerminalMsg.HelpHeadingText(section);
}

/// <summary>One paragraph of the key atlas; a heading also names the section that it starts, and a row of a key table its keys.</summary>
internal readonly record struct HelpParagraph(LocalizedText Text, FrameTone Tone, HelpSection? Section = null, TextSegments? Keys = null)
{
    public static implicit operator HelpParagraph((LocalizedText Text, FrameTone Tone) paragraph) => new(paragraph.Text, paragraph.Tone);

    public static implicit operator HelpParagraph(HelpSection section) => new(section.DisplayName(), FrameTone.Accent, section);
}
