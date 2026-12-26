using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

/// <summary>A bounded-session notification group. Repeated equivalent messages share a review row.</summary>
public sealed record UserNotification(long Id, [DisplayText] string Message, bool IsError, string? ActionCommandId,
    DateTimeOffset FirstAt, DateTimeOffset LastAt, int Occurrences = 1)
{
    public string OccurrenceLabel => Occurrences > 1 ? UserNotificationMsg.Repeated(Occurrences) : string.Empty;
}
