using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly HashSet<Guid> _undoReviews = [];

    private async Task UndoLastAsync()
    {
        var jobs = Services.Jobs.Jobs;
        if (_undoReviews.Count > 0 || jobs.Any(j => j.Request.UndoPlan is not null && !j.State.IsFinished()))
        {
            Notify(UndoMsg.UndoRunningText());
            return;
        }
        var job = jobs.Where(j => j.CanUndo).OrderByDescending(j => j.FinishedUtc).FirstOrDefault();
        var latest = jobs.Where(j => j.State.IsFinished()).OrderByDescending(j => j.FinishedUtc).FirstOrDefault();
        if (latest is { UndoTruncated: true } && !ReferenceEquals(latest, job))
        {
            Notify(Fmt.Sentences(UndoMsg.NoStepsRecordedText(latest.TitleText, Job.UndoLimit), UndoMsg.RestoreFromBinText(RecycleText.Kind)), true);
            return;
        }
        if (job is null)
        {
            Notify(UndoMsg.NothingToUndoText);
            return;
        }
        await UndoJobAsync(job, mostRecentUndoable: true, newerOperationsExist: latest is not null && !ReferenceEquals(latest, job));
    }

    /// <summary>A claim owns the immutable review before the first await; an admitted job owns all later mutation.</summary>
    public async Task UndoJobAsync(Job job, bool mostRecentUndoable = false, bool newerOperationsExist = false)
    {
        if (!EditSessionsActive) return;
        using var reservation = job.TryReserveUndo();
        if (reservation is null) return;
        _undoReviews.Add(job.Id);
        try
        {
            var plan = reservation.Plan;
            bool registry = plan.Steps.All(s => s.Kind == UndoKind.RegistryInverse);
            bool approved;
            if (registry)
            {
                var inverses = plan.Steps.Reverse().Select(s => s.Registry!).ToList();
                var lines = inverses.Select(Platform.Windows.RegistryChangeRunner.Describe);
                int irreversible = job.Request.RegistryChanges.Count(c => c.Action == RegistryAction.DeleteKey) +
                                   (job.Request.Registry is { Action: RegistryAction.DeleteKey } ? 1 : 0);
                approved = await Dialogs.ConfirmAsync(mostRecentUndoable ? UndoMsg.RecentRegistryTitle : UndoMsg.RegistryTitle,
                    DialogText.Paragraphs(newerOperationsExist ? UndoMsg.NewerNotCoveredText : null,
                        Fmt.Lines([UndoMsg.RegistryQuestionText(job.TitleText), .. lines]),
                        irreversible > 0 ? UndoMsg.SubtreesNotRestoredText(irreversible) : null),
                    UndoMsg.Undo, danger: true);
            }
            else approved = await UndoReviewDialog.ShowAsync(this, plan, mostRecentUndoable, newerOperationsExist);
            if (!approved || !EditSessionsActive) return;
            // This transfer consumes only the approved snapshot, and only after JobManager owns the inverse.
            var undo = Services.Jobs.SubmitUndo(reservation);
            if (ActiveTab is { } tab) Track(undo, tab);
            Operations.IsOpen = true;
            Notify(UndoMsg.StartedText(undo.TitleText, UndoMsg.StateWordText(undo.State)));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Notify(Fmt.Sentences(UndoMsg.NotStartedText(ErrorText.ForPeople(ex)), UndoMsg.StepsRemainText), true);
        }
        finally { _undoReviews.Remove(job.Id); }
    }

    internal ReportWindow? ShowUndoResults(Job job)
    {
        if (!EditSessionsActive) return null;
        if (job.UndoReport is not { } report)
        {
            Notify(UndoMsg.ReportLaterText);
            return null;
        }
        // The user explicitly opens this retained report. Background completion never takes keyboard focus.
        var window = new ReportWindow(UndoMsg.ReportTitleText, report.Plan.OriginalTitle,
            _ => Task.FromResult(report.ToText()), Services.Jobs);
        window.Show();
        return window;
    }

    internal async Task ShowUndoAffectedAsync(Job job)
    {
        if (job.UndoReport is not { } report) return;
        var files = await Task.Run(() =>
        {
            var result = new List<ItemRef>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var step in report.Plan.Steps)
            {
                IEnumerable<string> paths = step.Kind == UndoKind.RestoreRecycled ? [step.To]
                    : step.Kind is UndoKind.MoveBack or UndoKind.RenameBatchBack or UndoKind.RemoveCreatedHardLink ? [step.From, step.To] : [step.From];
                foreach (string path in paths)
                {
                    if (!Path.IsPathFullyQualified(path) || !seen.Add(path)) continue;
                    try
                    {
                        if (Services.Platform.FileOperations.TryGetInfo(path) is { } info)
                            result.Add(ItemRef.ForFileSystemPath(path, info.IsDirectory ? EntryKind.Directory : EntryKind.File));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
                }
            }
            return result;
        });
        if (!EditSessionsActive) return;
        if (files.Count == 0)
        {
            Notify(UndoMsg.AffectedGoneText);
            return;
        }
        var set = Services.ResultSets.Create(UndoMsg.AffectedTitle, UndoMsg.AffectedFrom(report.Plan.OriginalTitle));
        set.FullFolders = true;
        foreach (var file in files) set.Add(file, file.Parent.Path);
        set.IsComplete = true;
        OpenResultSet(set, null);
    }
}
