using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

/// <summary>How the list of edits shows what a stopped or failed creation had to keep.</summary>
public enum RetainedCreationKind
{
    /// <summary>In the list, if its folder was made at all.</summary>
    MaybeListed,
    Listed,
    /// <summary>An edit or its folder, which the list reviews and removes.</summary>
    Review,
    /// <summary>A whole copy that the list cannot tell from an edit: it is kept, and only the person can delete it.</summary>
    Copy,
}

/// <summary>What a stopped or failed creation of an edit had to keep. Each app adds its own way to the list of edits.</summary>
/// <param name="Folder">The folder that was kept.</param>
/// <param name="Note">What was kept there and why, without the way to it.</param>
public sealed record RetainedEditCreation(string Folder, LocalizedText Note, RetainedCreationKind Kind)
{
    [Technical]
    private const string Key = "FileCat.Edit.RetainedCreation";

    /// <summary>What a creation that ended with this error had to keep; null when everything it made was removed.</summary>
    public static RetainedEditCreation? Of(Exception error) => error.Data[Key] as RetainedEditCreation;

    internal static void Attach(Exception error, RetainedEditCreation kept)
    {
        try { error.Data[Key] = kept; }
        catch (Exception refused) when (refused is ArgumentException or NotSupportedException) { }
    }

    /// <summary>The whole message with the desktop app's way to the list of edits.</summary>
    public LocalizedText DesktopText => Fmt.Sentences(Note, EditMsg.KeptCopyWayText(Kind));
}
