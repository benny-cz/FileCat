using System.ComponentModel;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

/// <summary>Post-publication source accounting over the captured native graph. No pathname grants deletion.</summary>
internal static class ArchiveNativeMoveSources
{
    /// <returns>The job's summary after the removal.</returns>
    internal static LocalizedText Remove(Job job, JobJournal journal, ArchivePlan request, ArchiveCapturedSelection selection,
        Action<bool, CancellationToken> reviewPublished, IReadOnlySet<int>? committedInputs = null,
        IReadOnlySet<int>? keptByDesign = null)
    {
        if (!request.MoveSources || !selection.CanRemoveSources || selection.SourceSpecification is not { } specification ||
            request.Changes.Count != job.Request.Sources.Count) throw Fault.New<ArgumentException>(ArchivesMsg.NativeMoveRequiresItsFrozenSourceText);
        var selectors = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < specification.Count; i++) selectors.Add(specification[i].Path, i + 1);
        var roots = new Dictionary<int, int>();
        foreach (var member in selection.Members)
            if (selection.CapturedNode(member.Id).Parent is null) roots.Add(member.RootSelector, member.Id);
        var removed = new HashSet<int>(); var blocked = new HashSet<ArchiveSelectionNode>();
        var intentionallyKept = new HashSet<ArchiveSelectionNode>();
        int files = 0, directories = 0, settled = 0, omitted = 0;
        LocalizedText summary;
        job.AddTotals(selection.Members.Count, 0);
        job.RecordUndoRemainder(request.ArchivePath, ArchivesMsg.MovesHaveNoAutomaticInverseText);
        try
        {
            job.SetSummary(ArchivesMsg.RemovingOriginalsText);
            job.Checkpoint(); reviewPublished(true, job.Token);
            foreach (var member in selection.Members.Where(member => member.Type == ArchiveMemberType.File)) RemoveOne(member);
            foreach (var member in selection.Members.Where(member => member.Type == ArchiveMemberType.Directory)
                .OrderByDescending(member => selection.CapturedNode(member.Id).Depth)) RemoveOne(member);
        }
        catch (OperationCanceledException)
        { Warn(request.ArchivePath, ArchivesMsg.MoveCanceledAfterSavingText); }
        catch (Exception error) when (Expected(error))
        { Warn(request.ArchivePath, ArchivesMsg.SourceRemovalStoppedText(ErrorText.ForPeople(error))); }
        finally
        {
            // Cancellation or a lost publication pin may stop traversal before every item is visited.
            for (; settled < selection.Members.Count; settled++) job.ItemSkipped();
            for (int i = 0; i < request.Changes.Count; i++)
            {
                string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Changes[i].SourcePath!));
                if (selectors.TryGetValue(path, out int selector) && roots.TryGetValue(selector, out int id) &&
                    (removed.Contains(id) || intentionallyKept.Contains(selection.CapturedNode(id)) &&
                     !blocked.Contains(selection.CapturedNode(id)) && !selection.HasExcludedDescendants(id))) job.RootCompleted(i);
                else job.RootFailed(i);
            }
            // A folder kept for an omitted child and also for an excluded descendant keeps the existing outcome: it is
            // counted as kept, as its root already is not completed (plan §5.8.1, a node with both reasons).
            int cleanIntentional = selection.Members.Count(member =>
                intentionallyKept.Contains(selection.CapturedNode(member.Id)) &&
                !blocked.Contains(selection.CapturedNode(member.Id)) && !selection.HasExcludedDescendants(member.Id));
            int kept = checked(selection.Members.Count - removed.Count - cleanIntentional + selection.ExcludedCount);
            var movedFiles = ArchivesMsg.OriginalFilesText(files);
            var movedFolders = ArchivesMsg.MovedFoldersText(directories);
            var items = Fmt.List([movedFiles, movedFolders], ListKind.And);
            summary = kept == 0 && omitted > 0 ? CabMsg.FoldersLeftInPlaceText(movedFiles, movedFolders, omitted) // CAB-RV-15
                : kept == 0 ? ArchivesMsg.MovedToArchiveText(items)
                : job.IsCancellationRequested ? ArchivesMsg.OriginalsNotRemovedMoveCanceledText(items, kept)
                : ArchivesMsg.OriginalsNotRemovedText(items, kept);
            job.SetSummary(summary);
        }
        return summary;

        void RemoveOne(ArchiveCapturedMember member)
        {
            job.Checkpoint(); reviewPublished(false, job.Token);
            var node = selection.CapturedNode(member.Id);
            string parent = Path.GetDirectoryName(specification[node.RootSelector - 1].Path)!;
            string path = Path.Combine(parent, node.NativeRelativePath.Replace('/', Path.DirectorySeparatorChar));
            job.SetCurrent(path, JobItemPhase.RemovingOriginal);
            if (keptByDesign?.Contains(member.Id) == true)
            {
                if (blocked.Contains(node) || selection.HasExcludedDescendants(member.Id))
                {
                    BlockParents(node); job.ItemSkipped(); settled++;
                    Warn(path, ArchivesMsg.FolderHoldsUnmovedItemsText);
                    return;
                }
                omitted++; KeepWithParents(node); job.ItemSkipped(); settled++;
                job.AddIssue(new(IssueSeverity.Info, path, CabMsg.FolderNotStoredLeftInPlaceText, StepOutcome.Committed)); // CAB-RV-12
                return;
            }
            if (committedInputs is not null && !committedInputs.Contains(member.Id))
            {
                BlockParents(node); job.ItemSkipped(); settled++;
                return;
            }
            if (blocked.Contains(node) || selection.HasExcludedDescendants(member.Id))
            {
                BlockParents(node); job.ItemSkipped(); settled++;
                Warn(path, ArchivesMsg.FolderHoldsUnmovedItemsText); return;
            }
            if (intentionallyKept.Contains(node)) { job.ItemSkipped(); settled++; return; }
            // Where the platform renames a file aside before removing it, that exact name is journaled first, so an
            // interrupted move's report says where the original is (plan §11.6.1: never lose an original).
            // l10n: technical (a private file name)
            string? aside = member.Type == ArchiveMemberType.File && selection.RemovesThroughAsideName
                ? ".filecat-move-" + Guid.NewGuid().ToString("N") : null;
            int step = journal.Intent("archive-native-move-delete", path, request.ArchivePath,
                aside is null ? null : Path.Combine(Path.GetDirectoryName(path)!, aside));
            try
            {
                selection.RemoveCaptured(member.Id, job.Token, aside);
            }
            catch (OperationCanceledException) { journal.Done(step, StepOutcome.CanceledBeforeChange); throw; }
            catch (Exception error) when (Expected(error))
            {
                journal.Done(step, StepOutcome.PartiallyApplied, "Archive saved; source removal not confirmed. " + Fault.English(error));
                BlockParents(node); job.ItemSkipped(); settled++; Warn(path, ErrorText.ForPeople(error)); return;
            }
            // The native mutation succeeded. A later journal failure must not authorize a second deletion attempt.
            removed.Add(member.Id); if (member.Type == ArchiveMemberType.File) files++; else directories++;
            job.ItemDone(); settled++; journal.Done(step, StepOutcome.Committed);
        }
        void BlockParents(ArchiveSelectionNode node)
        { for (var parent = node.Parent; parent is not null; parent = parent.Parent) blocked.Add(parent); }
        void KeepWithParents(ArchiveSelectionNode node)
        { for (var current = node; current is not null; current = current.Parent) intentionallyKept.Add(current); }
        void Warn(string path, LocalizedText reason) => job.AddIssue(new(IssueSeverity.Warning, path,
            ArchivesMsg.ArchiveSavedButText(reason), StepOutcome.Committed));
    }
    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or NotSupportedException or Win32Exception;
}
