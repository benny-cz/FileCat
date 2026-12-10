namespace FileCat.Terminal;

/// <summary>Hooks that let tests put a page into a state its own work reaches only by timing.</summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>
    /// For tests: a failure the private server edit's creation meets instead of copying, as the edit store raises it when it
    /// could not remove what it made (M-74).
    /// </summary>
    internal Func<Exception?>? RemoteEditCreationFailureForTests { get; set; }

    /// <summary>For tests: puts the open archive page into a stage by its name, as its own work would (L-50).</summary>
    internal void SetArchiveStageForTests(string stage)
    {
        if (_archiveDelete is { } delete) delete.Stage = Enum.Parse<ArchiveDeleteStage>(stage);
        if (_archiveAdd is { } add) add.Stage = Enum.Parse<ArchiveAddStage>(stage);
        if (_archiveFolder is { } folder) folder.Stage = Enum.Parse<ArchiveFolderStage>(stage);
    }
}
