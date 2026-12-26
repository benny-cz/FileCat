using Microsoft.Win32.SafeHandles;
using FileCat.Core.Archives;
using FileCat.Core.Localization;

namespace FileCat.Core.Edit;

internal interface IEditCopyPublisher
{
    // Keep a clear source's protection stable while its content contributes to an edit artifact.
    IDisposable? HoldClearEditInput(SafeFileHandle source, LocalizedText refusal);
    ISealedEditSnapshot? SealSnapshot(EditDirectoryLease directory, string leaf, FileStream writer, CancellationToken ct);
    LocalizedText? PublishEditCopy(SafeFileHandle capture, string sha256, long length, string destination, Action checkpoint, bool replaceExisting);
}

/// <summary>A same-directory publication that fails if the platform lacks an atomic no-replace rename.</summary>
internal interface IStrictNoReplaceFileOperations
{
    void MoveStrictNoReplace(string source, string destination);
}

internal interface ISealedEditSnapshot : IDisposable
{
    FileStream Payload { get; }
    void Retire(ArchiveFileObservation expected, CancellationToken ct);
}
