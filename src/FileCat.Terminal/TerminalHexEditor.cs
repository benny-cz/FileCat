using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>A bounded, fixed-length edit over the same protected file and journal as the desktop hex editor.</summary>
internal sealed class TerminalHexEditor : IDisposable
{
    private readonly ProtectedHexFile _file;
    private readonly HexPatchOverlay _overlay;
    private readonly PagedReader _reader;

    internal TerminalHexEditor(string path, long listedSize, long listedModified)
    {
        _file = new ProtectedHexFile(path);
        try
        {
            ContentRevision revision = _file.GetRevision() ?? throw new IOException("File revision is unavailable.");
            if (listedSize >= 0 && listedSize != revision.Length ||
                listedModified > 0 && listedModified != revision.ModifiedTicks)
                throw new IOException("The selected file changed since its panel was listed. Refresh it before editing.");
            _overlay = new HexPatchOverlay(_file);
            try { _reader = new PagedReader(_overlay, maxPages: 4); }
            catch { _overlay.Dispose(); throw; }
        }
        catch { _file.Dispose(); throw; }
    }

    internal string Path => _file.LocalPath!;
    internal long Length => _overlay.Length;
    internal int DirtyBytes => _overlay.DirtyBytes;
    internal int TouchedBytes => _overlay.TouchedBytes;
    internal bool CanUndo => _overlay.CanUndo;
    internal bool CanRedo => _overlay.CanRedo;
    internal bool ExcludesWriters => ProtectedHexFile.ExcludesWriters;
    internal string? ReadError => _reader.ReadError;
    internal event Action? PageLoaded
    {
        add => _reader.PageLoaded += value;
        remove => _reader.PageLoaded -= value;
    }

    internal bool TryRead(long offset, Span<byte> bytes, out int read) => _reader.TryRead(offset, bytes, out read);
    internal bool IsModified(long offset) => _overlay.IsModified(offset);

    /// <summary>The staged changes as runs of adjacent bytes, original and replacement, in offset order.</summary>
    internal IReadOnlyList<HexPatchRange> StagedRanges() => _overlay.SnapshotRanges();

    /// <summary>Recheck the reviewed bytes before staging them. This changes memory only.</summary>
    internal void Stage(long offset, ReadOnlySpan<byte> before, ReadOnlySpan<byte> replacement)
    {
        if (before.Length != replacement.Length || before.Length == 0 || before.Length > 8)
            throw new ArgumentException("Edit 1 to 8 existing bytes at once.");
        var current = new byte[before.Length];
        if (_overlay.Read(offset, current) != current.Length || !current.AsSpan().SequenceEqual(before))
            throw new IOException("These bytes changed after the edit review. Read them again before editing.");
        _overlay.Write(offset, replacement);
        _reader.Refresh();
    }

    internal bool Undo()
    {
        if (!_overlay.Undo()) return false;
        _reader.Refresh();
        return true;
    }

    internal bool Redo()
    {
        if (!_overlay.Redo()) return false;
        _reader.Refresh();
        return true;
    }

    internal string SaveInPlace(string journalDirectory)
    {
        string path = HexSaveJournal.Save(_file, _overlay, journalDirectory);
        _reader.Refresh();
        return path;
    }

    internal HexSaveAsResult SaveNew(string destination, DestinationPathReview? reviewedDestination = null,
        CancellationToken stop = default) =>
        HexSaveAs.CreateNew(_file, _overlay, destination, stop, reviewedDestination: reviewedDestination);

    internal HexRecoveryInspection Inspect(HexRecoveryRecord record) => HexSaveJournal.Inspect(record, _file);

    internal void Recover(HexRecoveryRecord record, bool rollback)
    {
        HexSaveJournal.Recover(record, rollback, _file);
        if (!rollback) _overlay.AcceptSave();
        // A rollback can restore baseline bytes while the overlay revision stays unchanged.
        _reader.Invalidate();
    }

    public void Dispose() => _reader.Dispose();
}
