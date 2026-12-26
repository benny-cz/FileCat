// Frozen copy of src/FileCat.App/Services/RecoveryReviewStore.cs at 52f172d05. Do not edit.
// l10n-file: technical (frozen baseline copy)
using System.Text.Json;
using FileCat.Core.Jobs;

namespace FileCat.Tests.Baseline;

/// <summary>
/// The report of a reviewed recovery as FileCat 1.2.0 keeps it, and the deserialization of <c>RecoveryReviewStore.Load</c>
/// with the checks it makes. The acknowledgment of a storage review, which that method refuses, is not copied: it is read
/// as any JSON value. The members that only word a row are left out.
/// </summary>
internal sealed record RecoveryReviewRecord(string JournalPath, string Title, string Kind, DateTime CapturedUtc,
    string Action, string Report, bool ClosureConfirmed)
{
    private const int MaxReportCharacters = 4 * 1024 * 1024;

    public JsonElement? StorageAcknowledgment { get; init; }
    public string? StorageRetainedLeaf { get; init; }
    public bool StorageVerified { get; init; }
    public bool StorageEffectUncertain { get; init; }
    public bool IsStorage => Kind == nameof(JobKind.StorageTransform);

    internal static RecoveryReviewRecord? Load(Stream stream)
    {
        var record = JsonSerializer.Deserialize<RecoveryReviewRecord>(stream);
        if (record is null || string.IsNullOrWhiteSpace(record.Title) ||
            record.Kind == nameof(JobKind.StorageTransform) || record.StorageAcknowledgment is not null ||
            record.Report is null || record.Report.Length > MaxReportCharacters ||
            record.JournalPath is null || record.Action is null) return null;
        return record;
    }
}
