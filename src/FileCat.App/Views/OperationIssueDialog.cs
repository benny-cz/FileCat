using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>Full, selectable detail for one retained ordinary-job outcome.</summary>
internal static class OperationIssueDialog
{
    internal static Task ShowAsync(MainViewModel main, Job job, JobIssue issue)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock
        {
            Text = Fmt.Parts(issue.Severity.DisplayName(), issue.Outcome.DisplayName()), FontWeight = Avalonia.Media.FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        AddFact(OperationDialogsMsg.RequestedActionText, issue.RequestedAction ?? job.Kind.DisplayName());
        AddFact(OperationDialogsMsg.CommittedEffectText, issue.CommittedEffect ?? OperationDialogsMsg.EffectNotEstablishedText);
        AddFact(OperationDialogsMsg.SourceDispositionText, issue.SourceDisposition ?? OperationDialogsMsg.NotEstablishedText);
        AddFact(OperationDialogsMsg.TargetDispositionText, issue.TargetDisposition ?? OperationDialogsMsg.NotEstablishedText);
        AddFact(OperationDialogsMsg.CertaintyText, issue.Certainty ?? OperationDialogsMsg.NoFurtherCertaintyText);

        if (issue.SourcePath is { } source)
        {
            AddFact(OperationDialogsMsg.SourceLocationText, LocationKind(issue.SourceIsLocal));
            AddCopyField(OperationDialogsMsg.SourcePathEscaped, OperationDialogsMsg.CopySourcePath, OperationDialogsMsg.SourcePathCopiedText,
                OperationDialogsMsg.SourcePathBox, source, Formatters.SafeName(source), issue.SourceIsLocal);
        }
        if (issue.TargetPath is { } target)
        {
            AddFact(OperationDialogsMsg.TargetLocationText, LocationKind(issue.TargetIsLocal));
            AddCopyField(OperationDialogsMsg.TargetPathEscaped, OperationDialogsMsg.CopyTargetPath, OperationDialogsMsg.TargetPathCopiedText,
                OperationDialogsMsg.TargetPathBox, target, Formatters.SafeName(target), issue.TargetIsLocal);
        }
        if (issue.Path.Length > 0 && issue.Path != issue.SourcePath && issue.Path != issue.TargetPath)
            AddCopyField(OperationDialogsMsg.IssuePathEscaped, OperationDialogsMsg.CopyIssuePath, OperationDialogsMsg.IssuePathCopiedText,
                OperationDialogsMsg.IssuePathBox, issue.Path, Formatters.SafeName(issue.Path), false);
        AddCopyField(OperationDialogsMsg.ReasonEscaped, OperationDialogsMsg.CopyReason, OperationDialogsMsg.ReasonCopiedText,
            OperationDialogsMsg.ReasonBox, issue.Message, issue.Message, false, height: 160);
        if (issue.Cause is { } cause) AddFact(OperationDialogsMsg.ErrorClassText, LocalizedText.Of(MessageArg.Code(cause)));

        return main.Dialogs.ShowCustomAsync(OperationDialogsMsg.IssueDetailsTitle, body,
            [new DialogButton(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true)], resizable: true,
            behavior: new DialogBehavior { SizeKey = "operations.issue-details" });

        void AddFact(LocalizedText label, LocalizedText value)
        {
            body.Children.Add(OverlayDialogService.ReviewLine(Fmt.LabelValue(label, value)));
        }

        void AddCopyField([DisplayText] string label, [DisplayText] string copyText, LocalizedText copied, [DisplayText] string boxName,
            string raw, [DisplayText] string shown, bool? local, double height = 100)
        {
            var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 4 };
            row.Children.Add(new TextBlock { Text = label,
                FontWeight = FontWeight.SemiBold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            var copy = new Button { Content = copyText };
            copy.Click += async (_, _) =>
            {
                try
                {
                    if (main.View.Clipboard is not { } clipboard)
                    {
                        main.Notify(OperationDialogsMsg.ClipboardNotAvailableText, true);
                        return;
                    }
                    await TextClipboard.SetExactAsync(clipboard, raw);
                    main.Notify(copied);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    main.Notify(OperationDialogsMsg.TextNotCopiedText(ErrorText.ForPeople(ex)), true);
                }
            };
            row.Children.Add(copy);
            if (local is true)
            {
                var reveal = new Button { Content = OperationDialogsMsg.RevealLocally };
                reveal.Click += async (_, _) =>
                {
                    try
                    {
                        bool exists = await Task.Run(() => Path.IsPathFullyQualified(raw) && (File.Exists(raw) || Directory.Exists(raw)));
                        if (!exists)
                        {
                            main.Notify(OperationDialogsMsg.LocalItemGoneText, true);
                            return;
                        }
                        main.Services.Shell.Reveal(raw);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        main.Notify(OperationDialogsMsg.LocalItemNotRevealedText(ErrorText.ForPeople(ex)), true);
                    }
                };
                row.Children.Add(reveal);
            }
            body.Children.Add(row);
            var field = new TextBox
            {
                Text = shown, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true, MinWidth = 300, MaxHeight = height,
            };
            AutomationProperties.SetName(field, boxName);
            body.Children.Add(field);
        }
    }

    private static LocalizedText LocationKind(bool? local) => local switch
    {
        true => OperationDialogsMsg.LocalFilesystemText,
        false => OperationDialogsMsg.OtherProviderText,
        null => OperationDialogsMsg.NotEstablishedHereText,
    };
}
