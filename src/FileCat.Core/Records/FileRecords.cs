using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>
/// What the file system itself records about a file or folder (D-56): its identifiers, every time at the precision
/// kept, links, layout on disk, and, where the system has them, journal entries and raw records. The details methods
/// request metadata, not content or mutation; provider and OS activity may still occur. Legacy Read can acquire payload.
/// </summary>
public interface IFileRecords
{
    bool IsSupported { get; }

    /// <summary>
    /// The record as a report. Throws <see cref="FileNotFoundException"/>, <see cref="UnauthorizedAccessException"/>,
    /// or <see cref="IOException"/> when the item cannot be opened; parts that cannot be read are said in the report.
    /// </summary>
    InspectionReport Read(string path, CancellationToken ct);
    FileDetailsSnapshot ReadSummary(string path, CancellationToken ct);
    FileDetailsReport ReadFull(string path, FileDetailsPolicy policy, CancellationToken ct);
}

/// <summary>A system whose file-system records FileCat does not read.</summary>
public sealed class NoFileRecords : IFileRecords
{
    public bool IsSupported => false;
    public InspectionReport Read(string path, CancellationToken ct) => throw Fault.New<NotSupportedException>(RecordsMsg.RecordsNotReadOnThisSystemText);
    public FileDetailsSnapshot ReadSummary(string path, CancellationToken ct) => throw Fault.New<NotSupportedException>(RecordsMsg.DetailsUnsupportedOnThisSystemText);
    public FileDetailsReport ReadFull(string path, FileDetailsPolicy policy, CancellationToken ct) => throw Fault.New<NotSupportedException>(RecordsMsg.DetailsUnsupportedOnThisSystemText);
}
