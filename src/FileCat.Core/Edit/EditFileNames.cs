using FileCat.Core.Localization;

namespace FileCat.Core.Edit;

/// <summary>What the folder of an edit and the folder of a retained copy hold, by the names that their records expect.</summary>
[Tokens]
internal static class EditFileNames
{
    /// <summary>The folder with the working copy, and the one with a retained copy's file.</summary>
    internal const string Files = "files";

    /// <summary>What a retained copy recorded before it read the working copy.</summary>
    internal const string Capture = "capture.json";

    /// <summary>What a retained copy recorded once it held the whole working copy.</summary>
    internal const string Captured = "captured.json";
}
