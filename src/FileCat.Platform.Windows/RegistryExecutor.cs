using System.ComponentModel;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

/// <summary>Registers the existing Registry job executor for Windows hosts that do not construct WindowsPlatform.</summary>
public static class WindowsRegistryJobs
{
    public static void Register()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        JobExecutors.ExtraExecutors[JobKind.Registry] = (job, _, _, journal) => new RegistryExecutor(job, journal);
    }
}

/// <summary>
/// One narrow, captured Registry plan per job. Every step records intent before mutating; each committed change
/// leaves a guarded inverse for undo. A plan stops at its first failed change unless its steps are independent (undo).
/// </summary>
internal sealed class RegistryExecutor(Job job, JobJournal journal) : IJobExecutor, IRegistryStepLog
{
    public void Execute()
    {
        var changes = job.Request.RegistryChanges.Count > 0 ? job.Request.RegistryChanges :
            job.Request.Registry is { } single ? [single] : throw Fault.New<InvalidOperationException>(WindowsMsg.MissingRegistryPlanText);
        job.AddTotals(changes.Count, changes.Sum(c => (long)(c.Desired?.Data.Length ?? 0)));
        bool independent = job.Request.IndependentSteps;
        for (int i = 0; i < changes.Count; i++)
        {
            job.Checkpoint();
            var change = changes[i];
            job.SetCurrentStep(RegistryChangeRunner.Describe(change));
            try
            {
                var inverse = RegistryChangeRunner.Apply(change, this, job.Checkpoint, job.Token);
                if (inverse is not null)
                    job.AddUndo(new UndoStep(UndoKind.RegistryInverse, change.Key.ToString(), change.Key.ToString(), 0, 0, Registry: inverse));
                job.ItemDone();
                job.RootCompleted(i);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException
                                           or NotSupportedException or InvalidOperationException or System.Security.SecurityException)
            {
                job.ItemFailed();
                job.RootFailed(i);
                var message = RegistryChangeRunner.IsAccessDenied(ex) ? WindowsMsg.RegistryAccessDeniedRetryText : ErrorText.ForPeople(ex);
                job.AddIssue(new JobIssue(IssueSeverity.Error, RegistryChangeRunner.Describe(change), message, StepOutcome.Failed)
                    { Cause = (RegistryChangeRunner.IsAccessDenied(ex) ? ErrorClass.Access : ErrorText.Classify(ex)).Token() });
                if (independent || i + 1 == changes.Count) continue;
                job.AddIssue(new JobIssue(IssueSeverity.Warning, "",
                    WindowsMsg.RegistryPlanStoppedText(i, changes.Count, changes.Count - i - 1),
                    StepOutcome.CanceledBeforeChange));
                for (int rest = i + 1; rest < changes.Count; rest++) job.RootFailed(rest);
                return;
            }
        }
    }

    int IRegistryStepLog.Intent(string op, string path, string? target) => journal.Intent(op, path, target);
    void IRegistryStepLog.Done(int step, StepOutcome outcome, [Technical] string? message) => journal.Done(step, outcome, message);
    void IRegistryStepLog.Issue(JobIssue issue) => job.AddIssue(issue);
}

public sealed class RegistryConflictException(string message) : IOException(message);
