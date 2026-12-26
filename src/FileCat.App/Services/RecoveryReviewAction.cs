using System.Text.Json;
using System.Text.Json.Serialization;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>What a person did with an interrupted operation. A record keeps the name.</summary>
public enum RecoveryReviewAction
{
    StoppedCleanupEffectsRetained,
    StoppedBeforeChanges,
    ReviewedNewTransfer,
    ContinuedRecordedTransfer,
    CleanupAttemptedRecoveryOpen,
    ReviewedCleanup,
    MarkedReviewedNoChanges,
    ArchiveCleanupCompleted,
    ArchiveCleanupStoppedReviewOpen,
}

/// <summary>
/// Reads and writes the name. One that this FileCat does not know, because a later version wrote the record, reads as null: the
/// record stays in the list, and its English phrase says what was done.
/// </summary>
internal sealed class RecoveryReviewActionConverter : JsonConverter<RecoveryReviewAction?>
{
    public override RecoveryReviewAction? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return Enum.TryParse<RecoveryReviewAction>(reader.GetString(), out var action) && Enum.IsDefined(action) ? action : null;
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, RecoveryReviewAction? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value?.ToString());
}

public static class RecoveryReviewActionText
{
    /// <summary>The phrase that every version of FileCat has written into the record.</summary>
    [return: Technical]
    public static string Phrase(this RecoveryReviewAction action) => action switch
    {
        RecoveryReviewAction.StoppedCleanupEffectsRetained => "Stopped cleanup; committed effects retained",
        RecoveryReviewAction.StoppedBeforeChanges => "Stopped before changes",
        RecoveryReviewAction.ReviewedNewTransfer => "Reviewed new transfer",
        RecoveryReviewAction.ContinuedRecordedTransfer => "Continued recorded transfer",
        RecoveryReviewAction.CleanupAttemptedRecoveryOpen => "Cleanup attempted; recovery remains open",
        RecoveryReviewAction.ReviewedCleanup => "Reviewed cleanup",
        RecoveryReviewAction.MarkedReviewedNoChanges => "Marked reviewed without file changes",
        RecoveryReviewAction.ArchiveCleanupCompleted => "Archive cleanup completed",
        RecoveryReviewAction.ArchiveCleanupStoppedReviewOpen => "Archive cleanup stopped; review remains open",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}
