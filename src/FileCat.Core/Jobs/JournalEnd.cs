using System.Globalization;
using FileCat.Core.Localization;

namespace FileCat.Core.Jobs;

/// <summary>How a journal says that its job ended.</summary>
/// <param name="State">The state that the job ended in, or null for a name that this FileCat does not know.</param>
/// <param name="StoredState">That state's name as the journal holds it.</param>
/// <param name="Summary">What the job did, for people. It is empty when the journal does not say.</param>
/// <param name="SummaryState">The state whose name the summary is, when the job had nothing else to say.</param>
/// <param name="EndedUtc">When the job ended, or null when the journal does not say.</param>
public sealed record JournalEnd(JobState? State, [Technical] string? StoredState, LocalizedText Summary, JobState? SummaryState, DateTime? EndedUtc)
{
    /// <summary>What the journal's last end record says, or null when the job has not ended.</summary>
    public static JournalEnd? Of(IReadOnlyList<JournalRecord> records)
    {
        if (records.LastOrDefault(record => record.Type == "end") is not { } end) return null;
        string? summary = end.Get("summary"), state = end.Get("state");
        return new(Named(state), state, LocalizedText.FromStored(end.Get("summaryText"), summary),
            // FileCat 1.2.0 and earlier wrote the English name of the state alone.
            Named(end.Get("summaryState")) ?? (summary == "Stopping" ? JobState.Stopping : null),
            DateTime.TryParse(end.Get("time"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null);
    }

    private static JobState? Named([Technical] string? name) =>
        Enum.TryParse<JobState>(name, out var state) && Enum.IsDefined(state) && state.ToString() == name ? state : null;
}
