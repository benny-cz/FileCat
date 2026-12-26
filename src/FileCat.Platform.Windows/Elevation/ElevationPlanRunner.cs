using System.ComponentModel;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Elevation;

/// <summary>
/// Runs the steps of a validated plan, in order, through the same guarded code paths FileCat uses unelevated
/// (Registry) or the link-refusing file operations. Each step's outcome is reported as soon as it is known.
/// A stop request is honored between steps and inside trees; completed work is never rolled back (AI-11).
/// </summary>
public static class ElevationPlanRunner
{
    public static IReadOnlyList<ElevatedStepResult> Run(ElevationPlan plan, Func<bool> stopRequested,
        Action<IReadOnlyList<ElevatedStepResult>> progress)
    {
        if (ElevationPlanCodec.IsFileSecurityPlan(plan))
            throw Fault.New<InvalidDataException>(ElevationMsg.SecurityStepsElsewhereText);
        var results = new List<ElevatedStepResult>();
        void Checkpoint()
        {
            if (stopRequested()) throw Fault.New<OperationCanceledException>(ElevationMsg.StoppedByFileCatText);
        }
        for (int i = 0; i < plan.Steps.Count; i++)
        {
            if (stopRequested())
            {
                for (int rest = i; rest < plan.Steps.Count; rest++)
                    results.Add(ElevatedStepResult.Of(rest, ElevatedOutcome.NotRun, ElevationMsg.StepNotStartedText));
                break;
            }
            results.Add(RunStep(i, plan.Steps[i], Checkpoint));
            progress(results);
        }
        progress(results);
        return results;
    }

    private static ElevatedStepResult RunStep(int index, ElevatedStep step, Action checkpoint)
    {
        var ops = new SecureFileOps(checkpoint, ElevationPaths.ToDisplayPath);
        try
        {
            switch (step.Verb)
            {
                case ElevatedVerb.Registry:
                    var log = new Log();
                    RegistryChangeRunner.Apply(ElevationPlanCodec.ToChange(step.Registry!), log, checkpoint, CancellationToken.None);
                    return log.Issues.Count == 0
                        ? ElevatedStepResult.Of(index, ElevatedOutcome.Committed, ElevationMsg.StepDoneText, 1)
                        : ElevatedStepResult.Of(index, ElevatedOutcome.PartiallyApplied, Fmt.Sentences([.. log.Issues]), 1);
                case ElevatedVerb.DeleteTree:
                    return FromReport(index, ops.DeleteTree(step.Path!), ElevationMsg.ItemsDeletedText);
                case ElevatedVerb.CopyTree:
                    return FromReport(index, ops.CopyTree(step.Path!, step.Destination!, step.Name!, step.ReplaceExisting), ElevationMsg.ItemsCopiedText);
                case ElevatedVerb.MoveItem:
                    ops.MoveItem(step.Path!, step.Destination!, step.Name!);
                    return ElevatedStepResult.Of(index, ElevatedOutcome.Committed, ElevationMsg.StepMovedText, 1);
                case ElevatedVerb.Rename:
                    ops.Rename(step.Path!, step.Name!);
                    return ElevatedStepResult.Of(index, ElevatedOutcome.Committed, ElevationMsg.StepRenamedText, 1);
                case ElevatedVerb.CreateDirectory:
                    ops.CreateDirectory(step.Destination!, step.Name!);
                    return ElevatedStepResult.Of(index, ElevatedOutcome.Committed, ElevationMsg.StepCreatedText, 1);
                case ElevatedVerb.SetAttributes:
                    ops.SetAttributes(step.Path!, step.SetAttributes, step.ClearAttributes);
                    return ElevatedStepResult.Of(index, ElevatedOutcome.Committed, ElevationMsg.StepAttributesChangedText, 1);
                default:
                    return ElevatedStepResult.Of(index, ElevatedOutcome.Failed, ElevationMsg.StepOfUnknownKindText);
            }
        }
        catch (OperationCanceledException)
        {
            return ElevatedStepResult.Of(index, ElevatedOutcome.PartiallyApplied, ElevationMsg.StepStoppedText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException
                                       or NotSupportedException or InvalidOperationException or System.Security.SecurityException or FormatException)
        {
            return ElevatedStepResult.Of(index, ElevatedOutcome.Failed, ErrorText.ForPeople(ex), 0, 1);
        }
    }

    private static ElevatedStepResult FromReport(int index, TreeReport report, Func<long, LocalizedText> done)
    {
        LocalizedText?[] notes = [
            report.Kept > 0 ? ElevationMsg.FilesKeptText(report.Kept) : null,
            report.LinksSkipped > 0 ? ElevationMsg.LinksNotCopiedText(report.LinksSkipped) : null,
            report.StreamsNotCopied > 0 ? ElevationMsg.StreamsNotCopiedText(report.StreamsNotCopied) : null,
            report.MarksLost > 0 ? ElevationMsg.MarksLostText(report.MarksLost) : null];
        var counts = Fmt.Clauses(
            Fmt.List(report.Failed > 0 ? [done(report.Done), ElevationMsg.ItemsFailedText(report.Failed)] : [done(report.Done)], ListKind.Plain),
            notes.OfType<LocalizedText>().ToArray() is { Length: > 0 } some ? Fmt.List(some, ListKind.Plain) : null);
        var summary = Fmt.Sentences([ElevationMsg.StepCountsText(counts), .. report.Problems.Take(5)]);
        var outcome = report.Failed == 0 ? (report.MarksLost > 0 || report.LinksSkipped > 0 ? ElevatedOutcome.PartiallyApplied : ElevatedOutcome.Committed)
            : report.Done > 0 ? ElevatedOutcome.PartiallyApplied : ElevatedOutcome.Failed;
        return ElevatedStepResult.Of(index, outcome, summary, report.Done, report.Failed);
    }

    private sealed class Log : IRegistryStepLog
    {
        public readonly List<LocalizedText> Issues = [];
        public int Intent(string op, string path, string? target = null) => 0;
        public void Done(int step, StepOutcome outcome, [Technical] string? message = null) { }
        public void Issue(JobIssue issue) => Issues.Add(issue.Message);
    }
}
