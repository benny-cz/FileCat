using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Elevation;

/// <summary>
/// Runs a <see cref="JobKind.Elevated"/> job: writes the plan, starts the broker through UAC, waits while the user
/// reviews and the broker runs it, and turns the broker's per-step report into ordinary job outcomes. Canceling asks
/// the broker to stop at its next safe boundary; an elevated process cannot be killed from here.
/// </summary>
internal sealed class ElevatedJobExecutor(Job job, JobJournal journal) : IJobExecutor
{
    public void Execute()
    {
        var plan = job.Request.Elevation ?? throw Fault.New<InvalidOperationException>(ElevationMsg.PlanMissingText);
        job.AddTotals(plan.Steps.Count, 0);
        string broker = ElevationBroker.Locate(portable: false, out var reason) ?? throw Fault.New<NotSupportedException>(reason!);
        using var exchange = ElevationExchange.Create(Path.Combine(Path.GetDirectoryName(journal.Path)!, "elevation"), plan);
        int step = journal.Intent("elevated-plan", exchange.VolumePlanPath, exchange.Hash);
        job.SetCurrentStep(ElevationMsg.WaitingForApprovalText);
        ElevatedProcess process;
        try { process = ElevationBroker.Launch(broker, exchange.VolumePlanPath, exchange.Hash, WindowsFileOperations.OwnerWindow); }
        catch (OperationCanceledException ex)
        {
            journal.Done(step, StepOutcome.CanceledBeforeChange, Fault.English(ex));
            job.AddIssue(new JobIssue(IssueSeverity.Info, "", ErrorText.ForPeople(ex), StepOutcome.CanceledBeforeChange));
            throw;
        }
        using (process)
        {
            job.SetCurrentStep(ElevationMsg.ReviewInHelperWindowText);
            bool stopSent = false;
            while (!process.WaitForExit(200))
            {
                if (job.IsCancellationRequested && !stopSent)
                {
                    exchange.RequestStop();
                    stopSent = true;
                    job.SetCurrentStep(ElevationMsg.StoppingAtSafeStepText);
                }
            }
        }
        ElevationResult? result;
        try { result = exchange.ReadResult(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { result = null; }
        ApplyResult(plan, result, step);
    }

    /// <summary>Applies the latest broker report after its process has exited; no operation is retried here.</summary>
    internal void ApplyResult(ElevationPlan plan, ElevationResult? result, int step)
    {
        if (result is null || !ElevationPlanCodec.IsValidResult(result, plan))
        {
            journal.Done(step, StepOutcome.Uncertain, "no valid report");
            throw Fault.New<IOException>(ElevationMsg.HelperEndedWithoutReportText);
        }
        if (!result.Consented)
        {
            journal.Done(step, StepOutcome.CanceledBeforeChange, result.Refused ?? "declined");
            if (result.Refusal is { } refusal)
                throw Fault.New<IOException>(ElevationMsg.HelperRefusedPlanText(refusal));
            job.AddIssue(new JobIssue(IssueSeverity.Info, "", ElevationMsg.PlanDeclinedText, StepOutcome.CanceledBeforeChange));
            throw new OperationCanceledException();
        }
        int done = 0;
        foreach (var r in result.Steps)
        {
            string what = ElevationPlanCodec.Describe(plan.Steps[r.Index], plan.UserSid).ToString();
            switch (r.Outcome)
            {
                case ElevatedOutcome.Committed:
                    job.ItemDone();
                    job.RootCompleted(r.Index);
                    done++;
                    break;
                case ElevatedOutcome.PartiallyApplied:
                    job.ItemFailed();
                    job.RootFailed(r.Index);
                    job.AddIssue(new JobIssue(IssueSeverity.Warning, what, r.Text, StepOutcome.PartiallyApplied));
                    break;
                case ElevatedOutcome.NotRun:
                    job.ItemSkipped();
                    job.RootFailed(r.Index);
                    job.AddIssue(new JobIssue(IssueSeverity.Warning, what, r.Text, StepOutcome.CanceledBeforeChange));
                    break;
                case ElevatedOutcome.Skipped:
                    job.ItemSkipped();
                    job.RootFailed(r.Index);
                    job.AddIssue(new JobIssue(IssueSeverity.Info, what, r.Text, StepOutcome.Skipped));
                    break;
                default:
                    job.ItemFailed();
                    job.RootFailed(r.Index);
                    job.AddIssue(new JobIssue(IssueSeverity.Error, what, r.Text, StepOutcome.Failed));
                    break;
            }
        }
        bool unreported = result.Steps.Count < plan.Steps.Count;
        if (unreported)
            job.AddIssue(new JobIssue(IssueSeverity.Error, "",
                ElevationMsg.HelperStoppedEarlyText(result.Steps.Count, plan.Steps.Count),
                StepOutcome.Uncertain));
        journal.Done(step, unreported ? StepOutcome.Uncertain : done == plan.Steps.Count ? StepOutcome.Committed : done > 0 ? StepOutcome.PartiallyApplied : StepOutcome.Failed);
        if (result.Stopped && job.IsCancellationRequested) throw new OperationCanceledException();
    }
}
