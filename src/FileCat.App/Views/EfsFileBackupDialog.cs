using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal static class EfsFileBackupDialog
{
    internal static async Task<string?> ChooseKeyAsync(IDialogService dialogs, StorageEfsFileBackupReview review,
        IReadOnlyList<bool> hidden, IReadOnlyDictionary<string, StorageEfsFileBackupResult> results, string? lastKey, bool hasOwner)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Text(Fmt.Sentences(OperationDialogsMsg.SelectedItemsCountText(review.Items.Length),
            OperationDialogsMsg.HiddenMarksIncludedText(hidden.Count(value => value)))));
        body.Children.Add(Text(OperationDialogsMsg.WindowsAccountId(review.InvokerSid)));
        body.Children.Add(Text(OperationDialogsMsg.KeepEachBackupReachable));
        if (!hasOwner) body.Children.Add(Text(OperationDialogsMsg.OpenWizardFromVisibleWindow));

        var status = Text("");
        AutomationProperties.SetAutomationId(status, "EFS key status");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var files = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180 };
        AutomationProperties.SetName(files, OperationDialogsMsg.EfsFilesName);
        int previous = -1;
        for (int i = 0; i < review.Keys.Length; i++)
            if (review.Keys[i].CertificateSha1 == lastKey) { previous = i; break; }
        var choose = new ComboBox
        {
            ItemsSource = review.Keys.Select(key => Fmt.Parts(
                key.Subject is { Length: > 0 } subject ? DialogText.WholeName(subject) : null, LocalizedText.Of(MessageArg.Code(key.CertificateSha1)),
                results.TryGetValue(key.CertificateSha1, out var result) && result.WindowsReportedExport ? OperationDialogsMsg.ExportCompletedText : null).ToString()).ToArray(),
            PlaceholderText = OperationDialogsMsg.ChooseCertificate,
            SelectedIndex = previous,
        };
        AutomationProperties.SetName(choose, OperationDialogsMsg.FileCertificateName);
        if (!review.Keys.IsEmpty) body.Children.Add(choose);
        body.Children.Add(status);
        body.Children.Add(new Expander { Header = OperationDialogsMsg.SelectedItemsHeader(review.Items.Length), Content = files, IsExpanded = true });

        var backupLabel = new DialogButtonPresentation(new(OperationDialogsMsg.BackUpSelectedKey));
        StorageEfsFileBackupKey? Selected() => (uint)choose.SelectedIndex < (uint)review.Keys.Length ? review.Keys[choose.SelectedIndex] : null;
        bool CanBackUp() => hasOwner && Selected() is { CanBackUp: true };
        void Render()
        {
            var selected = Selected();
            StorageEfsFileBackupResult? result = null;
            if (selected is not null) results.TryGetValue(selected.CertificateSha1, out result);
            var state = review.Keys.IsEmpty ? OperationDialogsMsg.NoFileCertificateText
                : selected is null ? OperationDialogsMsg.ChooseKeyToExportText
                : result?.WindowsReportedExport == true ? OperationDialogsMsg.KeyExportCompletedText(result.CoveredItems.Length, review.Items.Length)
                : result?.Canceled == true ? OperationDialogsMsg.KeyExportCanceledText
                : result?.Problem?.Text ?? selected.BackupProblem?.Text ?? (selected.RequiresProviderAccess && hasOwner
                    ? OperationDialogsMsg.WindowsMayAskBeforeWizardText : selected.Problem?.Text ?? OperationDialogsMsg.WindowsWillAskWhereText);
            status.Text = Fmt.Sentences(state, result is { WindowsReportedExport: true } ? result.Problem?.Text : null);
            // The wizard closes before the review is reopened. Keep its outcome with the first
            // focused control even when Windows misses the initial live-region announcement.
            AutomationProperties.SetHelpText(choose, result is null && selected?.BackupProblem is null ? string.Empty : status.Text);
            files.Text = DialogText.Paragraphs(review.Items.Select((item, index) => Fmt.Lines(
                Fmt.Parts(ReportQuotes.Path(item.Target.Path), hidden[index] ? OperationDialogsMsg.FactHiddenMarkText : null),
                item.Problem?.Text ?? (selected is null ? OperationDialogsMsg.AssociatedKeysText(item.Certificates.Length)
                    : result?.CoveredItems.Contains(index) == true ? OperationDialogsMsg.KeyMatchedText
                    : item.Certificates.Contains(selected.CertificateSha1, StringComparer.Ordinal) ? OperationDialogsMsg.KeyAssociatedText
                    : OperationDialogsMsg.KeyDiffersText))).ToArray());
            backupLabel.Update(selected is { RequiresProviderAccess: true }
                ? new(OperationDialogsMsg.AccessAndBackUpKey, OperationDialogsMsg.AccessAndBackUpKeyName)
                : new(OperationDialogsMsg.BackUpSelectedKey, OperationDialogsMsg.BackUpSelectedKeyName));
        }

        choose.SelectionChanged += (_, _) => Render();
        Render();
        var answer = await dialogs.ShowCustomAsync(OperationDialogsMsg.BackUpEfsKeyTitle, body,
            [new DialogButton(OperationDialogsMsg.BackUpSelectedKey, true) { IsAvailable = CanBackUp, Validate = CanBackUp, Presentation = backupLabel },
             new DialogButton(OperationDialogsMsg.Done, false, IsDefault: true, IsCancel: true)],
            initialFocus: review.Keys.IsEmpty ? files : choose, resizable: true,
            behavior: new DialogBehavior { KeepOperationsUsable = true, SizeKey = "storage.efs-key-backup" });
        return answer is true && CanBackUp() ? Selected()!.CertificateSha1 : null;
    }

    private static TextBlock Text([DisplayText] string content) => new() { Text = content, TextWrapping = TextWrapping.Wrap };
}
