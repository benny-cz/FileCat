using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task ShowWindowsAclResetAsync(IDialogService dialogs, InspectedPermission item, WindowsPermissionService service,
        PermissionSelection? origin)
    {
        string title = WindowsAclResetMsg.ResetTitle;
        var source = item.Source!;
        string device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
        var cancellation = Services.Io.StoppingToken;
        try
        {
            var prepared = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => service.PrepareAclReset(item.Inspection, source, ct), cancellation);
            using var operation = prepared.Operation;
            cancellation.ThrowIfCancellationRequested();
            int changed = prepared.Rows.Count(row => row.Changed);
            var preview = new StackPanel { Spacing = 8 };
            foreach (var line in PermissionOperationReport.TreeScopeLines(operation.Tree!.Summary, operation.Scope,
                         item.Snapshot.Subject.DisplayPath)) preview.Children.Add(Wrapped(line));
            preview.Children.Add(Wrapped(WindowsAclResetMsg.AclChanges(changed, prepared.Rows.Length)));
            var targets = new ListBox { MaxHeight = 160, ItemsSource = prepared.Rows,
                ItemTemplate = new FuncDataTemplate<WindowsPermissionService.AclResetRow>((row, _) => row is null ? Wrapped(string.Empty) :
                    Wrapped(Fmt.Parts(DialogText.WholePath(row.Path), row.Changed ? WindowsAclResetMsg.ResetAclText : WindowsAclResetMsg.AlreadyMatchesText))) };
            var rules = new ListBox { MaxHeight = 230, ItemTemplate = new FuncDataTemplate<string>((rule, _) => Wrapped(rule ?? string.Empty)) };
            AutomationProperties.SetName(targets, WindowsAclResetMsg.CapturedTargets);
            AutomationProperties.SetName(rules, WindowsAclResetMsg.RemovedAndReplacement);
            targets.SelectionChanged += (_, _) =>
                rules.ItemsSource = targets.SelectedItem is WindowsPermissionService.AclResetRow row ? DescribeWindowsReset(row).Select(line => line.ToString()).ToArray() : [];
            preview.Children.Add(targets);
            preview.Children.Add(rules);
            targets.SelectedIndex = 0;
            var approve = new CheckBox { Content = WindowsAclResetMsg.ApproveRemovals, IsVisible = changed > 0 };
            preview.Children.Add(approve);
            if (await dialogs.ShowCustomAsync(title, preview,
                    [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(WindowsAclResetMsg.ResetCaptured, "apply", IsDanger: true)
                        { IsAvailable = () => changed > 0 && approve.IsChecked == true }], resizable: true,
                    behavior: new DialogBehavior { DismissOnBackdrop = false, ConfirmOnListItemEnter = false, PreferredSize = new Avalonia.Size(760, 665),
                        SizeKey = "permissions.windows-reset-tree" }) is not "apply") return;
            cancellation.ThrowIfCancellationRequested();
            if (origin is not null && !origin.HasOriginalMarks)
                throw new PermissionBindingConflictException(PermissionTreeMsg.SelectionChangedCaptureText);
            Services.Jobs.SubmitPermissions(operation);
            Notify(PermissionTreeMsg.ResetQueuedText);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            if (!cancellation.IsCancellationRequested) await dialogs.AlertAsync(WindowsAclResetMsg.ResetUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private static IEnumerable<LocalizedText> DescribeWindowsReset(WindowsPermissionService.AclResetRow row)
    {
        for (int index = 0; index < row.Before.Length; index++)
        {
            var rule = row.Before[index];
            yield return Fmt.Parts((rule.Flags & 0x10) == 0 ? DarwinAclTreeMsg.RemoveExplicitText : WindowsAclResetMsg.PreviousInheritedText,
                ReportValues.Count(index + 1), InspectedRule(rule));
        }
        for (int index = 0; index < row.After.Length; index++)
            yield return Fmt.Parts(WindowsAclResetMsg.ReplacementInheritedText, ReportValues.Count(index + 1), InspectedRule(row.After[index]));
        if (row.After.IsEmpty) yield return PermissionEditorMsg.EmptyAclText;
    }
}
