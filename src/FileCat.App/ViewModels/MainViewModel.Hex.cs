using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private void EditHex()
    {
        var tab = ActiveTab;
        if (tab is null || !tab.Listing.TryGetFocused(out var row) || row.IsContainer || row.Kind == EntryKind.Parent) return;
        string? path = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).FileSystemPath;
        if (path is null) return;
        if (HexEditorWindow.OpenOrActivate(Services, path) is { } error) Notify(error, true);
    }

    /// <summary>Unsaved hex editors hold exit and sign-out like running jobs do (plan §9.3).</summary>
    internal static IReadOnlyList<HexEditorWindow> UnsavedHexEditors() => HexEditorWindow.OpenWindows.Where(w => w.HasUnsavedWork).ToList();

    /// <summary>Asks about unsaved hex editors before exit. False keeps FileCat open.</summary>
    private async Task<bool> ConfirmCloseHexEditorsAsync()
    {
        var unsaved = UnsavedHexEditors();
        if (unsaved.Count == 0) return true;
        var list = DialogText.Bullets(unsaved.Select(w => HexMsg.UnsavedLineText(PathValue.Local(w.DisplayName), w.UnsavedSummary)));
        var answer = await Dialogs.ShowCustomAsync(HexMsg.UnsavedTitle,
            new Avalonia.Controls.TextBlock { Text = DialogText.Paragraphs(HexMsg.UnsavedIntroText, list), TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 620 },
            [new DialogButton(OperationsMsg.KeepFileCatOpen, "keep", IsCancel: true), new DialogButton(HexMsg.Review, "review", IsDefault: true),
             new DialogButton(HexMsg.DiscardAndExit, "discard", IsDanger: true)]);
        if (answer as string == "review")
        {
            unsaved[0].BringForward();
            return false;
        }
        if (answer as string != "discard") return false;
        if (unsaved.Any(w => w.IsSaving))
        {
            Notify(HexMsg.SaveStillRunningText, true);
            return false;
        }
        foreach (var w in HexEditorWindow.OpenWindows.ToList()) w.CloseNow();
        return true;
    }

    private async Task RecoverHexAsync()
    {
        var paths = HexSaveJournal.Pending(Services.Paths.HexRecoveryDirectory);
        if (paths.Count == 0) { Notify(HexMsg.NothingToRecoverText); return; }
        var loaded = await Task.Run(() => paths.Select(p =>
        {
            try
            {
                var record = HexSaveJournal.Read(p);
                HexRecoveryInspection? inspection;
                try { inspection = HexSaveJournal.Inspect(record); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { inspection = new HexRecoveryInspection(0, 0, 0, ErrorText.ForPeople(ex)); }
                return (Path: p, Record: (HexRecoveryRecord?)record, Inspection: (HexRecoveryInspection?)inspection, Error: (LocalizedText?)null);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return (Path: p, Record: (HexRecoveryRecord?)null, Inspection: (HexRecoveryInspection?)null, Error: (LocalizedText?)ErrorText.ForPeople(ex));
            }
        }).ToList());
        var items = loaded.Select(l => l.Record is { } r
            ? new ChoiceItem(DialogText.WholeName(Path.GetFileName(r.TargetPath)), Fmt.Parts(DialogText.WholePath(r.TargetPath), Describe(r, l.Inspection!),
                LocalizedText.Of(MessageArg.DateAndTime(r.CreatedUtc.ToLocalTime(), DateStyle.RegionalMinutes))))
            : new ChoiceItem(HexMsg.UnreadableJournal(Path.GetFileName(l.Path)), l.Error?.ToString())).ToList();
        var chosen = await Dialogs.ChooseAsync(new ChoiceOptions(HexMsg.InterruptedTitle, items) { Hint = HexMsg.InterruptedHint() });
        if (chosen.Index < 0) return;
        var (journal, record, inspection, error) = loaded[chosen.Index];
        if (record is null)
        {
            Notify(Fmt.Sentences(HexMsg.JournalUnverifiedText(PathValue.Local(journal), error!), HexMsg.JournalKeptText), true);
            return;
        }
        var editor = HexEditorWindow.OpenWindows.FirstOrDefault(w => string.Equals(w.DisplayName, record.TargetPath, StringComparison.OrdinalIgnoreCase));
        if (editor is not null)
        {
            editor.BringForward();
            Notify(HexMsg.OpenInEditorText);
            return;
        }
        var choices = new List<DialogButton> { new(DialogContractsMsg.Cancel, "cancel", IsCancel: true) };
        if (inspection!.Blocker is null)
        {
            choices.Add(new DialogButton(HexMsg.RestoreOriginal, "rollback"));
            choices.Add(new DialogButton(HexMsg.FinishSaving, "finish", IsDefault: true));
        }
        choices.Insert(1, new DialogButton(HexMsg.DiscardJournal, "discard", IsDanger: true));
        string body = DialogText.Paragraphs(
            Fmt.Lines(DialogText.WholePath(record.TargetPath), Fmt.Parts(LocalizedText.Of(MessageArg.Size(record.Length, SizeStyle.Exact)),
                HexMsg.ChangedRangesText(record.Ranges.Count), HexMsg.RecordedRangesText(record.WrittenRanges, record.Ranges.Count))),
            inspection.Blocker ?? HexMsg.StateNowText(Describe(record, inspection)),
            inspection.Blocker is null ? HexMsg.ChoicesMeanText : HexMsg.DiscardingMeansText);
        var answer = await Dialogs.ShowCustomAsync(HexMsg.RecoverTitle,
            new Avalonia.Controls.SelectableTextBlock { Text = body, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 640 }, choices);
        switch (answer as string)
        {
            case "discard":
                if (inspection.Blocker is null && !inspection.AlreadyFinished && !inspection.AlreadyRolledBack &&
                    !await Dialogs.ConfirmAsync(HexMsg.LeaveMixedTitle, HexMsg.LeaveMixedBody, HexMsg.DiscardJournal, danger: true))
                    return;
                if (TryDeleteJournal(record)) Notify(HexMsg.JournalDiscardedText);
                return;
            case "finish":
            case "rollback":
                bool rollback = answer as string == "rollback";
                try
                {
                    Notify(HexMsg.RecoveringText);
                    await Task.Run(() => { using var owner = Services.Jobs.BeginDirectMutation(); HexSaveJournal.Recover(record, rollback); });
                    Notify(rollback ? HexMsg.OriginalRestoredText : HexMsg.SaveFinishedText);
                    RefreshTabsShowing(Path.GetDirectoryName(record.TargetPath));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or System.ComponentModel.Win32Exception)
                {
                    await Dialogs.AlertAsync(HexMsg.RecoveryStoppedTitle, DialogText.Paragraphs(ErrorText.ForPeople(ex), HexMsg.JournalKeptForRetryText));
                }
                return;
        }
    }

    private static LocalizedText Describe(HexRecoveryRecord record, HexRecoveryInspection inspection)
    {
        if (inspection.Blocker is { } blocker) return HexMsg.BlockedText(blocker);
        if (inspection.AlreadyFinished) return HexMsg.AllNewText;
        if (inspection.AlreadyRolledBack) return HexMsg.AllOriginalText;
        var renewed = HexMsg.RangesNewText(inspection.ReplacedRanges, record.Ranges.Count);
        return inspection.MixedRanges > 0 ? Fmt.List([renewed, HexMsg.PartlyWrittenText(inspection.MixedRanges)], ListKind.Plain) : renewed;
    }

    private bool TryDeleteJournal(HexRecoveryRecord record)
    {
        try
        {
            using var owner = Services.Jobs.BeginDirectMutation();
            HexSaveJournal.Discard(record);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Notify(HexMsg.JournalNotDeletedText(ErrorText.ForPeople(ex)), true);
            return false;
        }
    }

    private void RefreshTabsShowing(string? directory)
    {
        if (directory is null) return;
        foreach (var panel in Workspace.Panels)
            foreach (var tab in panel.Tabs)
                if (tab.Location?.IsFileSystem == true && directory.Equals(tab.Location.Path, StringComparison.OrdinalIgnoreCase))
                    tab.Refresh();
    }
}
