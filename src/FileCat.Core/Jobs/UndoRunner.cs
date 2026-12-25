using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Operations;
using FileCat.Core.State;

namespace FileCat.Core.Jobs;

/// <summary>Runs exactly one captured inverse, keeping each inverse's own safety rules.</summary>
internal sealed class UndoRunner(UndoPlan plan, IFileSystemOperations fs, Action checkpoint, JobJournal? journal = null,
    Action<UndoOutcome>? finished = null, Action<string>? current = null)
{
    private readonly UndoOutcome?[] _outcomes = new UndoOutcome?[plan.Steps.Count];
    public UndoReport Report(LocalizedText unfinishedReason) => new(plan,
        plan.Steps.Select((s, i) => _outcomes[i] ?? new UndoOutcome(s.Kind, s.From, s.To, UndoOutcomeKind.NotAttempted, unfinishedReason)).ToArray(),
        journal?.NeedsRecovery == true, journal?.Path);

    private void Finish(int index, UndoOutcomeKind outcome, LocalizedText reason)
    {
        var step = plan.Steps[index];
        if (_outcomes[index] is not null) return;
        var result = _outcomes[index] = new UndoOutcome(step.Kind, step.From, step.To, outcome, reason);
        finished?.Invoke(result);
    }

    public void Run()
    {
        var batch = plan.Steps.Select((s, i) => (Step: s, Index: i)).Where(x => x.Step.Kind == UndoKind.RenameBatchBack).ToArray();
        if (batch.Length > 0)
        {
            var bySource = batch.ToDictionary(x => x.Step.From, x => x.Step, PathUtil.SafetyComparer);
            var pairs = batch.Select(x => new BulkRenameRunner.Pair(x.Step.From, x.Step.To)).ToArray();
            BulkRenameRunner.Run(pairs, fs, checkpoint, (pair, now) =>
            {
                current?.Invoke(pair.Source);
                var step = bySource[pair.Source];
                return !now.IsDirectory && (now.Size != step.Size || now.ModifiedUtc.Ticks != step.ModifiedTicks)
                    ? JobsMsg.ChangedSinceRenameText : null;
            }, journal, (index, outcome) => Finish(batch[index].Index,
                outcome.Done ? UndoOutcomeKind.Restored : outcome.NotAttempted ? UndoOutcomeKind.NotAttempted : outcome.Kept ? UndoOutcomeKind.Kept : UndoOutcomeKind.Failed,
                outcome.Error ?? JobsMsg.RenamedBackText));
        }
        for (int index = plan.Steps.Count - 1; index >= 0; index--)
        {
            var step = plan.Steps[index];
            if (step.Kind == UndoKind.RenameBatchBack) continue;
            checkpoint();
            string item = step.Kind == UndoKind.RestoreRecycled ? step.To : step.From;
            current?.Invoke(item);
            int intent = 0;
            void Intent() => intent = journal?.Intent("undo-" + step.Kind, item, step.To) ?? 0;
            try
            {
                var (outcome, reason) = Apply(step, Intent);
                Finish(index, outcome, reason);
                if (intent != 0) journal!.Done(intent, outcome is UndoOutcomeKind.Restored or UndoOutcomeKind.Removed ? StepOutcome.Committed : StepOutcome.Failed, reason.ToEnglish());
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Finish(index, UndoOutcomeKind.Failed, ErrorText.Describe(ex));
                if (intent != 0) journal!.Done(intent, StepOutcome.Failed, Fault.English(ex));
            }
            catch (Exception ex)
            {
                Finish(index, UndoOutcomeKind.Failed, Fmt.Sentences(JobsMsg.InverseStoppedUnexpectedlyText(ErrorText.Describe(ex)), JobsMsg.CheckBothPathsFirstText));
                throw;
            }
        }
    }

    /// <summary>Why a folder is not moved back by an administrator window (Windows) or by FileCat running as root.</summary>
    internal static LocalizedText ElevatedDirectoryUndoRefusal(bool windows) => JobsMsg.FolderUndoRefusedText(ProcessAuthority.AccountOn(windows));

    private (UndoOutcomeKind Outcome, LocalizedText Reason) Apply(UndoStep step, Action intent)
    {
        switch (step.Kind)
        {
            case UndoKind.MoveBack:
            {
                var now = fs.TryGetInfo(step.From);
                if (now is null) return (UndoOutcomeKind.Kept, JobsMsg.ItemNoLongerAtRecordedPathText);
                // The inverse has no child snapshot. At high integrity, or as root (I655), a directory exposed to an
                // ordinary writer could carry substituted children into a protected destination.
                if (now.IsDirectory && ProcessAuthority.IsElevatedOrRoot)
                    return (UndoOutcomeKind.Kept, ElevatedDirectoryUndoRefusal(OperatingSystem.IsWindows()));
                // A directory inverse moves the current directory; it never promises a recursive content snapshot.
                if (!now.IsDirectory && (now.Size != step.Size || now.ModifiedUtc.Ticks != step.ModifiedTicks))
                    return (UndoOutcomeKind.Kept, JobsMsg.ChangedSinceOperationText);
                if (fs.TryGetInfo(step.To) is not null && !string.Equals(step.From, step.To, StringComparison.OrdinalIgnoreCase))
                    return (UndoOutcomeKind.Kept, JobsMsg.ItemExistsAgainAtOriginalText);
                intent();
                Directory.CreateDirectory(Path.GetDirectoryName(step.To)!);
                fs.Move(step.From, step.To, false);
                return (UndoOutcomeKind.Restored, JobsMsg.MovedBackWithoutReplacingText);
            }
            case UndoKind.RestoreRecycled:
                if (step.RecycledId is null) return (UndoOutcomeKind.Kept, JobsMsg.NoRestorableBinIdentityText(RecycleText.Kind));
                intent();
                return fs.TryRestoreRecycled(step.RecycledId, step.To, out var error)
                    ? (UndoOutcomeKind.Restored, JobsMsg.RestoredFromBinText(RecycleText.Kind))
                    : (UndoOutcomeKind.Kept, error ?? JobsMsg.RecycledItemNotRestoredText);
            case UndoKind.RemoveEmptyDirectory:
            {
                var directory = fs.TryGetInfo(step.From);
                if (directory is not { IsDirectory: true, IsLink: false } || Directory.EnumerateFileSystemEntries(step.From).Any())
                    return (UndoOutcomeKind.Kept, JobsMsg.CreatedFolderMissingOrNotEmptyText);
                intent(); fs.DeleteDirectory(step.From);
                return (UndoOutcomeKind.Removed, JobsMsg.RemovedEmptyCreatedFolderText);
            }
            case UndoKind.RemoveCreatedFile:
            {
                var file = fs.TryGetInfo(step.From);
                if (file is not { IsDirectory: false, IsLink: false, Size: 0 } || file.ModifiedUtc.Ticks != step.ModifiedTicks)
                    return (UndoOutcomeKind.Kept, JobsMsg.CreatedFileMissingOrChangedText);
                intent(); fs.DeleteFile(step.From);
                return (UndoOutcomeKind.Removed, JobsMsg.RemovedUnchangedCreatedFileText);
            }
            case UndoKind.RemoveCreatedLink:
            {
                var link = fs.TryGetInfo(step.From);
                if (link is null) return (UndoOutcomeKind.Kept, JobsMsg.LinkNoLongerExistsText);
                if (!link.IsLink || link.LinkTarget is not { } target || !string.Equals(target.TrimEnd('\\', '/'), step.To.TrimEnd('\\', '/'), PathUtil.SafetyComparison))
                    return (UndoOutcomeKind.Kept, JobsMsg.NoLongerCreatedLinkText);
                intent();
                if (step.Size == 1) fs.DeleteDirectory(step.From); else fs.DeleteFile(step.From);
                return (UndoOutcomeKind.Removed, JobsMsg.RemovedOnlyCreatedLinkText);
            }
            case UndoKind.RemoveCreatedHardLink:
            {
                var link = fs.TryGetInfo(step.From);
                if (link is null) return (UndoOutcomeKind.Kept, JobsMsg.CreatedHardLinkNoLongerExistsText);
                // Shared bytes may legitimately have changed. Safety requires the same recorded identity at BOTH names.
                string? linkId = link is { IsDirectory: false, IsLink: false } ? fs.GetFileIdentity(step.From) : null;
                string? originalId = fs.TryGetInfo(step.To) is { IsDirectory: false, IsLink: false } ? fs.GetFileIdentity(step.To) : null;
                if (step.RecycledId is null || linkId != step.RecycledId || originalId != step.RecycledId)
                    return (UndoOutcomeKind.Kept, JobsMsg.OriginalNameLostIdentityText);
                intent(); fs.DeleteFile(step.From);
                return (UndoOutcomeKind.Removed, JobsMsg.OriginalNameRetainsDataText);
            }
            default:
                return (UndoOutcomeKind.Kept, JobsMsg.InverseKindNotSupportedText);
        }
    }
}

/// <summary>The actual effects shown before approval and while a tracked inverse runs.</summary>
public static class UndoActions
{
    public static LocalizedText Describe(UndoStep step)
    {
        PathValue from = PathValue.Local(step.From), to = PathValue.Local(step.To);
        return step.Kind switch
        {
            UndoKind.MoveBack => JobsMsg.UndoMoveBackText(from, to),
            UndoKind.RenameBatchBack => JobsMsg.UndoRenameBackText(from, to),
            UndoKind.RestoreRecycled => JobsMsg.UndoRestoreFromBinText(RecycleText.Kind, to),
            UndoKind.RemoveEmptyDirectory => JobsMsg.UndoRemoveFolderText(from),
            UndoKind.RemoveCreatedFile => JobsMsg.UndoRemoveFileText(from),
            UndoKind.RemoveCreatedLink => JobsMsg.UndoRemoveLinkText(from, to),
            UndoKind.RemoveCreatedHardLink => JobsMsg.UndoRemoveHardLinkText(from, to),
            _ => JobsMsg.UndoReviewStepText(from, to),
        };
    }
}

internal sealed class UndoExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    public override void Execute()
    {
        var plan = Job.Request.UndoPlan ?? throw Fault.New<InvalidOperationException>(JobsMsg.ApprovedInversePlanRequiredText);
        Job.AddTotals(plan.Steps.Count, 0); Job.TotalsFinal = true;
        void Outcome(UndoOutcome outcome)
        {
            if (outcome.Outcome is UndoOutcomeKind.Restored or UndoOutcomeKind.Removed) Job.ItemDone();
            else if (outcome.Outcome == UndoOutcomeKind.Failed) Job.ItemFailed();
            else Job.ItemSkipped();
            if (outcome.Outcome is UndoOutcomeKind.Failed or UndoOutcomeKind.Kept)
                Issue(outcome.Outcome == UndoOutcomeKind.Failed ? IssueSeverity.Error : IssueSeverity.Warning,
                    outcome.Kind == UndoKind.RestoreRecycled ? outcome.To : outcome.From, outcome.Reason,
                    outcome.Outcome == UndoOutcomeKind.Failed ? StepOutcome.Failed : StepOutcome.Skipped);
        }
        var runner = new UndoRunner(plan, Fs, Job.Checkpoint, Journal, Outcome, item => Job.SetCurrent(item));
        var unfinished = JobsMsg.InverseStoppedBeforeStepText;
        try { runner.Run(); unfinished = JobsMsg.InverseStepDidNotRunText; }
        catch (OperationCanceledException) { unfinished = JobsMsg.CanceledBeforeInverseStepText; throw; }
        finally { Job.SetUndoReport(runner.Report(unfinished)); }
    }
}
