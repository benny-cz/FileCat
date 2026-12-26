using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using System.Text.Json.Serialization;

namespace FileCat.App.Services;

/// <summary>A bounded, read-only diagnostic snapshot. It never grants recovery or file-mutation authority.</summary>
/// <param name="Title">The operation's title in English. A window shows <see cref="ShownTitle"/>.</param>
/// <param name="Action">What was done, as an English phrase for a FileCat that does not know <see cref="ActionKind"/>.</param>
/// <param name="Report">The report as it was captured, in English.</param>
public sealed record RecoveryReviewRecord(string JournalPath, [Technical] string Title, string Kind, DateTime CapturedUtc,
    [Technical] string Action, [Technical] string Report, bool ClosureConfirmed)
{
    /// <summary>The stored form of the title, or null in the record of an earlier FileCat.</summary>
    public string? TitleText { get; init; }
    [JsonConverter(typeof(RecoveryReviewActionConverter))]
    public RecoveryReviewAction? ActionKind { get; init; }
    public StorageReviewAcknowledgment? StorageAcknowledgment { get; init; }
    public string? StorageRetainedLeaf { get; init; }
    public bool StorageVerified { get; init; }
    public bool StorageEffectUncertain { get; init; }
    internal long StorageOrder { get; init; }
    /// <summary>When the file of a saved record was last written.</summary>
    internal DateTime FileWrittenUtc { get; init; }
    public bool IsStorage => Kind == nameof(JobKind.StorageTransform);

    /// <summary>The title for people, in the language of the window.</summary>
    [JsonIgnore]
    public LocalizedText ShownTitle => LocalizedText.FromStored(TitleText, Title);

    /// <summary>When the report was captured. A record that does not say has the time of its file.</summary>
    internal DateTime RecordedUtc => CapturedUtc == DateTime.MinValue ? FileWrittenUtc : CapturedUtc;

    [JsonIgnore]
    public LocalizedText Display => Fmt.Parts(ShownTitle,
        CapturedUtc == DateTime.MinValue ? null : LocalizedText.Of(MessageArg.DateAndTime(CapturedUtc.ToLocalTime(), DateStyle.RegionalMinutes)), ShownState);

    private LocalizedText ShownState =>
        StorageRetainedLeaf is not null && !StorageVerified ? ServicesMsg.StorageHistoryVerificationRequiredText
        : StorageRetainedLeaf is not null ? StorageReviewed(StorageEffectUncertain)
        : StorageAcknowledgment is { } storage ? StorageReviewed(storage.Reviewed.EffectUncertain || storage.Reviewed.Damaged || storage.Reviewed.LimitReached)
        : ClosureConfirmed ? ServicesMsg.RecoveryTrackingClosedText : ServicesMsg.ClosureNotConfirmedText;

    private static LocalizedText StorageReviewed(bool uncertain) =>
        uncertain ? ServicesMsg.ReviewedEffectRemainsUncertainText : ServicesMsg.StorageHistoryAcknowledgedText;

    [JsonIgnore]
    public LocalizedText OpenLabel => IsStorage ? ServicesMsg.OpenRetainedStorageHistoryText(ShownTitle) : ServicesMsg.OpenReviewedRecoveryReportText(ShownTitle);

    /// <summary>The record of what a person did with an interrupted operation. Its tracking is not closed yet.</summary>
    internal static RecoveryReviewRecord Of(InterruptedJob job, RecoveryReviewAction action, string report) =>
        new(job.JournalPath, job.Title, job.Kind, DateTime.UtcNow, action.Phrase(), report, ClosureConfirmed: false)
        { TitleText = job.TitleText.ToStored(), ActionKind = action };

    /// <summary>The row of a storage history. It is never saved: the storage journal keeps its own review.</summary>
    internal static RecoveryReviewRecord OfStorage(string journalPath, LocalizedText title, DateTime capturedUtc, [Technical] string action, bool confirmed) =>
        new(journalPath, title.ToEnglish(), nameof(JobKind.StorageTransform), capturedUtc, action, string.Empty, confirmed) { TitleText = title.ToStored() };

    /// <summary>A report as a record keeps it: in English, whatever language the window has.</summary>
    internal static string Capture(Func<string> report)
    {
        using var english = Loc.EnglishScope();
        return report();
    }
}

internal static class RecoveryReviewStore
{
    internal const int KeepRecords = 200;
    internal const int MaxReportCharacters = 4 * 1024 * 1024;
    private const long MaxStoredBytes = 12L * 1024 * 1024;

    internal static string DirectoryOf(string journalDirectory) => Path.Combine(journalDirectory, "reviewed");

    internal static IReadOnlyList<RecoveryReviewRecord> Load(string journalDirectory)
    {
        // An elevated or root FileCat reads none of the profile's records, which the ordinary account can change, as it
        // lists no journal (JournalRecovery.Scan): it shows no reviewed report either (I655).
        if (ProcessAuthority.IsElevatedOrRoot) return [];
        string directory = DirectoryOf(journalDirectory);
        if (!Directory.Exists(directory)) return [];
        var records = new List<RecoveryReviewRecord>();
        foreach (var file in Newest(directory))
        {
            try
            {
                if (file.Length > MaxStoredBytes) continue;
                using var stream = file.OpenRead();
                var record = JsonSerializer.Deserialize<RecoveryReviewRecord>(stream);
                if (record is null || string.IsNullOrWhiteSpace(record.Title) ||
                    record.Kind == nameof(JobKind.StorageTransform) || record.StorageAcknowledgment is not null ||
                    record.Report is null || record.Report.Length > MaxReportCharacters ||
                    record.JournalPath is null || record.Action is null) continue;
                records.Add(record.CapturedUtc == DateTime.MinValue ? record with { FileWrittenUtc = file.LastWriteTimeUtc } : record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return records;
    }

    internal static void Save(string journalDirectory, RecoveryReviewRecord record)
    {
        // Saving also prunes old records in a folder the ordinary account can replace with a link (I645's pattern). Only
        // the recovery of a listed journal saves, and an elevated or root FileCat lists none; refuse outright all the same.
        if (ProcessAuthority.IsElevatedOrRoot)
            throw Fault.New<IOException>(ServicesMsg.RecoveryReportsNotKeptText(ProcessAuthority.Account));
        if (record.Kind == nameof(JobKind.StorageTransform) || record.StorageAcknowledgment is not null)
            throw Fault.New<InvalidOperationException>(ServicesMsg.StorageReviewNeedsAcknowledgmentPathText);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.JournalPath);
        if (record.Report.Length > MaxReportCharacters)
            throw Fault.New<InvalidDataException>(ServicesMsg.RecoveryReportExceedsBudgetText);
        string directory = DirectoryOf(journalDirectory);
        Directory.CreateDirectory(directory);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(record.JournalPath))));
        string destination = Path.Combine(directory, "review-" + digest + ".json");
        string temp = Path.Combine(directory, ".review-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
            {
                JsonSerializer.Serialize(stream, record);
                stream.Flush(flushToDisk: true);
                if (stream.Length > MaxStoredBytes) throw Fault.New<InvalidDataException>(ServicesMsg.RecoveryReportTooLargeText);
            }
            File.Move(temp, destination, overwrite: true);
            Prune(directory, destination);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Prune(string directory, string newestRecord)
    {
        var keep = Newest(directory, newestRecord).Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Fixed name pattern and FileInfo.FullName keep deletion within the private review directory.
        foreach (var old in new DirectoryInfo(directory).EnumerateFiles("review-*.json"))
        {
            if (keep.Contains(old.FullName)) continue;
            try { old.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static IReadOnlyList<FileInfo> Newest(string directory, string? preserve = null)
    {
        var latest = new PriorityQueue<FileInfo, DateTime>();
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("review-*.json"))
        {
            DateTime written = string.Equals(file.FullName, preserve, StringComparison.OrdinalIgnoreCase)
                ? DateTime.MaxValue : file.LastWriteTimeUtc;
            if (latest.Count < KeepRecords) latest.Enqueue(file, written);
            else if (latest.TryPeek(out _, out var oldest) && written > oldest)
            {
                latest.Dequeue();
                latest.Enqueue(file, written);
            }
        }
        return latest.UnorderedItems.OrderByDescending(i => i.Priority).Select(i => i.Element).ToArray();
    }
}
