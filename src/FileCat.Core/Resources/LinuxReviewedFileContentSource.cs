using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Resources;

/// <summary>
/// One local file opened through a held Linux descriptor for a mixed provider copy. The path must still
/// name the reviewed inode each time bytes are read and when the executor is ready to publish.
/// </summary>
internal sealed class LinuxReviewedFileContentSource : IContentSource
{
    private readonly string _path;
    private readonly SafeFileHandle _file;
    private readonly UnixStat _opened;
    private readonly ulong _mount;
    private readonly ContentRevision _revision;

    internal LinuxReviewedFileContentSource(string path, SourcePathReview review, IFileSystemOperations files,
        Action? checkpoint = null)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(path) ||
            review.Info.IsDirectory || review.Info.IsLink || review.Identity is null || review.MountId is null)
            throw new IOException("The selected local file has no usable reviewed Linux identity.");
        _path = path;
        checkpoint?.Invoke();
        if (!review.Matches(path, files, checkpoint))
            throw new IOException("The selected local file changed after review.");
        _file = UnixFiles.OpenRegularFileForRead(path, noFollow: true);
        try
        {
            checkpoint?.Invoke();
            if (UnixFiles.Stat(_file) is not { IsRegular: true } opened ||
                opened.Identity.ToString() != review.Identity || opened.Size != review.Info.Size ||
                UnixFiles.LinuxMountId(_file) != review.MountId ||
                File.GetLastWriteTimeUtc(_file) != review.Info.ModifiedUtc)
                throw new IOException("The opened local file does not match the reviewed source.");
            _opened = opened;
            _mount = review.MountId.Value;
            _revision = new(opened.Size, review.Info.ModifiedUtc.Ticks, review.Identity);
            CheckStillReviewed();
        }
        catch { _file.Dispose(); throw; }
    }

    public string DisplayName => _path;
    public string? LocalPath => _path;
    public bool CanSeek => true;
    public long Length { get { CheckStillReviewed(); return _opened.Size; } }

    public int Read(long offset, Span<byte> buffer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        CheckStillReviewed();
        int read = RandomAccess.Read(_file, buffer, offset);
        CheckStillReviewed();
        return read;
    }

    public ContentRevision? GetRevision()
    {
        CheckStillReviewed();
        return _revision;
    }

    internal string? ReadOriginMark()
    {
        CheckStillReviewed();
        string? mark = UnixFileOperations.ReadLinuxOriginMark(_file);
        CheckStillReviewed();
        return mark;
    }

    internal void CheckStillReviewed()
    {
        if (UnixFiles.Stat(_file) != _opened || UnixFiles.LinuxMountId(_file) != _mount ||
            File.GetLastWriteTimeUtc(_file).Ticks != _revision.ModifiedTicks ||
            UnixFiles.Stat(_path, followLinks: false) is not { IsRegular: true } named ||
            named.Identity != _opened.Identity || UnixFiles.LinuxMountId(_path) != _mount)
            throw new IOException("The held local source or its reviewed path changed; the copy was not published.");
    }

    public void Dispose() => _file.Dispose();
}
