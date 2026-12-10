using FileCat.Core.Jobs;

namespace FileCat.Transfers;

/// <summary>Answers only the displayed conflict, while it still belongs to this job.</summary>
public static class LocalCopyConflict
{
    public const DecisionAction DefaultAction = DecisionAction.Skip;

    public static bool TryAnswer(PendingDecision pending, Decision decision)
    {
        if (pending.Request is not ConflictRequest conflict) return false;
        bool available = decision.Action switch
        {
            DecisionAction.Skip or DecisionAction.CancelJob => true,
            DecisionAction.Replace or DecisionAction.ReplaceIfNewer => conflict.CanReplace && !conflict.SameItem && !conflict.TypeMismatch,
            DecisionAction.KeepBothRenameIncoming => conflict.SuggestedIncomingName is not null,
            DecisionAction.KeepBothRenameExisting => conflict.SuggestedExistingName is not null,
            _ => false,
        };
        return available && pending.TryResolve(decision with
        {
            ApplyToAll = decision.ApplyToAll && decision.Action is not DecisionAction.CancelJob,
        });
    }
}
