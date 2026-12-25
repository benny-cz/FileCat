using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task ShowReviewedAclResetAsync(IDialogService dialogs, InspectedPermission item, LinuxPermissionService service, PermissionSelection? origin)
    {
        var snapshot = item.Snapshot;
        var source = item.Source!;
        var exact = new CheckBox { Content = PermissionTreeMsg.AllowExecute };
        var options = new StackPanel { Spacing = 8 };
        options.Children.Add(Wrapped(PermissionTreeMsg.UseDefaultAcl(PathValue.Shown(snapshot.Subject.DisplayPath))));
        options.Children.Add(Wrapped(PermissionTreeMsg.ResetEffect));
        options.Children.Add(exact);
        var behavior = new DialogBehavior { DismissOnBackdrop = false, ConfirmOnListItemEnter = false, PreferredSize = new Avalonia.Size(760, 665),
            SizeKey = "permissions.reset-tree" };
        if (await dialogs.ShowCustomAsync(PermissionTreeMsg.ResetTitle, options,
                [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(PermissionTreeMsg.CaptureResetReview, "review", IsDefault: true)],
                resizable: true, behavior: behavior) is not "review" || Services.Io.IsStopped) return;

        var subject = snapshot.Subject with { ExpectedIdentity = snapshot.Binding!.Identity };
        string device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
        bool exactExecute = exact.IsChecked == true;
        CancellationToken cancellation = Services.Io.StoppingToken;
        try
        {
            var prepared = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => service.PrepareAclResetTree(source, subject, exactExecute, acceptSetIdClear: true, ct, retainedInspections: 1), cancellation);
            using var operation = prepared.Operation;
            cancellation.ThrowIfCancellationRequested();
            var rows = prepared.Rows.Where(row => row.Changed).ToArray();
            var preview = new StackPanel { Spacing = 8 };
            foreach (var text in PermissionOperationReport.TreeScopeLines(operation.Tree!.Summary, operation.Scope, subject.DisplayPath))
                preview.Children.Add(Wrapped(text));
            preview.Children.Add(Wrapped(PermissionTreeMsg.AccessAclChanges(rows.Length, prepared.Rows.Length)));
            byte templateMask = PosixAccessDraft.Mask(prepared.Template);
            var template = new ListBox { MaxHeight = 108, ItemsSource = prepared.Template.Select(row =>
                Fmt.Parts(EntryLabel(row), EntryRights(row, templateMask)).ToString()).ToArray() };
            AutomationProperties.SetName(template, PermissionTreeMsg.CapturedTemplate);
            preview.Children.Add(template);
            preview.Children.Add(Wrapped(PermissionTreeMsg.RemovingNamedRule));
            if (rows.Any(row => row.Subject.Kind == PermissionObjectKind.File && row.LinkCount > 1))
                preview.Children.Add(Wrapped(PermissionTreeMsg.HardLinksAlsoChange));
            var targets = new ListBox { MaxHeight = 170, ItemsSource = rows,
                ItemTemplate = new FuncDataTemplate<PermissionTreeRow>((row, _) => Wrapped(Formatters.SafeName(row?.Subject.DisplayPath ?? string.Empty))) };
            var rights = new ListBox { MaxHeight = 170 };
            AutomationProperties.SetName(targets, PermissionTreeMsg.DescendantsThatChange);
            AutomationProperties.SetName(rights, PermissionTreeMsg.ChangesOfDescendant);
            targets.SelectionChanged += (_, _) => rights.ItemsSource = targets.SelectedItem is PermissionTreeRow row
                ? DescribePermissionDiff(row.Before, row.After, row.ResetBefore, row.ResetAfter).Select(line => line.ToString()).ToArray() : [];
            preview.Children.Add(targets);
            preview.Children.Add(rights);
            if (rows.Length > 0) targets.SelectedIndex = 0;

            var allowAccess = new CheckBox { Content = PermissionTreeMsg.ApproveReplacements, IsVisible = rows.Length > 0 };
            var acceptSetId = new CheckBox { Content = PermissionsMsg.AcceptSetIdClear,
                IsVisible = rows.Any(row => (row.Before & 0xc00 & ~row.After) != 0) };
            preview.Children.Add(allowAccess);
            preview.Children.Add(acceptSetId);
            var confirmed = await dialogs.ShowCustomAsync(PermissionTreeMsg.ReviewResetTitle, preview,
                [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(PermissionTreeMsg.ResetCaptured, "reset", IsDanger: true)
                    { IsAvailable = () => rows.Length > 0 && allowAccess.IsChecked == true && (!acceptSetId.IsVisible || acceptSetId.IsChecked == true) }],
                resizable: true, behavior: behavior with { SizeKey = "permissions.reset-tree-review" });
            if (confirmed is not "reset") return;
            cancellation.ThrowIfCancellationRequested();
            if (origin is not null && !origin.HasOriginalMarks)
                throw new PermissionBindingConflictException(PermissionTreeMsg.SelectionChangedCaptureText);
            Services.Jobs.SubmitPermissions(operation);
            Notify(PermissionTreeMsg.ResetQueuedText);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            if (!cancellation.IsCancellationRequested) await dialogs.AlertAsync(PermissionTreeMsg.ResetUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private bool CanReviewModeTree(PermissionSnapshot snapshot) => Services.Permissions switch
    {
        LinuxPermissionService linux => linux.CanEditModeTree(snapshot),
        DarwinPermissionService darwin => darwin.CanEditModeTree(snapshot),
        _ => false
    };

    private PermissionTreeReview PrepareLocalModeTree(IEnumerable<(ItemRef Item, PermissionSubject Subject)> roots,
        ChangePermissionMode change, bool exactExecute, CancellationToken ct, int retainedInspections) => Services.Permissions switch
    {
        LinuxPermissionService linux => linux.PrepareModeTree(roots, change, exactExecute, acceptSetIdClear: true, ct, retainedInspections),
        DarwinPermissionService darwin => darwin.PrepareModeTree(roots, change, exactExecute, acceptSetIdClear: true, ct, retainedInspections),
        _ => throw Fault.New<NotSupportedException>(PermissionTreeMsg.NoTreeWriterText)
    };

    private async Task ShowReviewedModeTreeAsync(IDialogService dialogs, InspectedPermission item, PermissionSelection? origin)
    {
        var snapshot = item.Snapshot;
        var source = item.Source!;
        var original = snapshot.Mode.Value!.Value;
        var editor = new UnixPermissionModeEditor(bit => (original & (ushort)bit) != 0,
            snapshot.Access.Value?.Acl is PosixAcl acl && acl.Entries.Any(row => row.Tag == PosixAclTag.Mask));
        var exact = new CheckBox { Content = PermissionsMsg.ExactExecute };
        var draft = new StackPanel { Spacing = 8 };
        draft.Children.Add(Wrapped(Formatters.SafeName(snapshot.Subject.DisplayPath)));
        draft.Children.Add(editor);
        draft.Children.Add(Wrapped(PermissionTreeMsg.ExecuteBitsReach));
        draft.Children.Add(exact);
        var behavior = new DialogBehavior { DismissOnBackdrop = false, ConfirmOnListItemEnter = false, PreferredSize = new Avalonia.Size(760, 640),
            SizeKey = "permissions.mode-tree" };
        var choice = await dialogs.ShowCustomAsync(PermissionTreeMsg.ModeTreeTitle, draft,
            [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(PermissionTreeMsg.CaptureReview, "review", IsDefault: true)
                { IsAvailable = () => editor.TryGetChange(out var candidate) && candidate.TouchedBits != 0 }],
            initialFocus: FirstField(draft), resizable: true, behavior: behavior);
        if (choice is not "review" || !editor.TryGetChange(out var change) || change.TouchedBits == 0 || Services.Io.IsStopped) return;

        var subject = snapshot.Subject with { ExpectedIdentity = snapshot.Binding!.Identity };
        string device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
        bool exactExecute = exact.IsChecked == true;
        CancellationToken cancellation = Services.Io.StoppingToken;
        try
        {
            var prepared = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => PrepareLocalModeTree([(source, subject)], change, exactExecute, ct, retainedInspections: 1), cancellation);
            using var operation = prepared.Operation;
            cancellation.ThrowIfCancellationRequested();
            if (!await ConfirmModeTreeAsync(dialogs, prepared)) return;
            cancellation.ThrowIfCancellationRequested();
            if (origin is not null && !origin.HasOriginalMarks)
                throw new PermissionBindingConflictException(PermissionTreeMsg.SelectionChangedCaptureText);
            Services.Jobs.SubmitPermissions(operation);
            Notify(PermissionTreeMsg.ModeQueuedText);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            if (!cancellation.IsCancellationRequested) await dialogs.AlertAsync(PermissionTreeMsg.TreeUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private async Task<ReviewedPermissionOperation?> CaptureAttributeModeTreeAsync(
        IReadOnlyList<AttributePermissionTarget> targets, ChangePermissionMode change, bool exactExecute, int retainedInspections,
        IDialogService dialogs, CancellationToken cancellation)
    {
        var roots = targets.Select(target =>
        {
            var snapshot = target.Inspection.Snapshot;
            // The original inode is still pinned. A separately applied timestamp may have changed the listing facts.
            return (target.Source, snapshot.Subject with
            {
                ExpectedIdentity = snapshot.Binding!.Identity, ListedSize = null, ListedModifiedUtcTicks = null
            });
        }).ToArray();
        var location = roots[0].Source.Parent;
        string device = Services.Providers.For(location).GetDeviceKey(location);
        var prepared = await Services.Io.RunOwned(device, IoPriority.Interactive,
            ct => PrepareLocalModeTree(roots, change, exactExecute, ct, retainedInspections), cancellation);
        bool accepted = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!await ConfirmModeTreeAsync(dialogs, prepared)) return null;
            cancellation.ThrowIfCancellationRequested();
            accepted = true;
            return prepared.Operation;
        }
        finally
        {
            if (!accepted) prepared.Operation.Dispose();
        }
    }

    private static async Task<bool> ConfirmModeTreeAsync(IDialogService dialogs, PermissionTreeReview prepared)
    {
        var operation = prepared.Operation;
        var rows = prepared.Rows.Select((row, index) => (Row: row, Item: operation.Targets[index].Source))
            .Where(entry => entry.Row.Changed).ToArray();
        var preview = new StackPanel { Spacing = 8 };
        foreach (var text in PermissionOperationReport.TreeScopeLines(operation.Tree!.Summary)) preview.Children.Add(Wrapped(text));
        if (operation.Targets.Any(target => target.Binding?.DarwinRoute == DarwinBindingRoute.ParentRelative))
            preview.Children.Add(Wrapped(DarwinPermissionService.ParentRelativeReviewNotice));
        if (operation.Targets.Any(target => target.Binding?.DarwinRoute == DarwinBindingRoute.Descriptor))
            preview.Children.Add(Wrapped(DarwinPermissionService.HeldDescriptorReviewNotice));
        preview.Children.Add(Wrapped(PermissionTreeMsg.ModeChangesCaptured(rows.Length, prepared.Rows.Length)));
        if (rows.Any(entry => !entry.Item.IsContainer && entry.Row.LinkCount > 1))
            preview.Children.Add(Wrapped(PermissionTreeMsg.HardLinkMode));

        var changes = new ListBox
        {
            MaxHeight = 280,
            ItemsSource = rows.Select(entry => new ModeChangePreview(entry.Item, entry.Row.Access, entry.Row.Before, entry.Row.After,
                DarwinBindingRoute.None) { DisplayPath = entry.Row.Subject.DisplayPath }).ToArray(),
            ItemTemplate = new FuncDataTemplate<ModeChangePreview>((row, _) => Wrapped(row?.ToString() ?? string.Empty))
        };
        AutomationProperties.SetName(changes, PermissionTreeMsg.CapturedModeChanges);
        var rights = new ListBox { MaxHeight = 125, IsVisible = false };
        AutomationProperties.SetName(rights, PermissionsMsg.AffectedEntries);
        changes.SelectionChanged += (_, _) =>
        {
            var affected = (changes.SelectedItem as ModeChangePreview)?.AffectedMaskEntries() ?? [];
            rights.ItemsSource = affected;
            rights.IsVisible = affected.Length > 0;
        };
        if (rows.Length > 0)
        {
            preview.Children.Add(changes);
            preview.Children.Add(rights);
            changes.SelectedIndex = 0;
        }
        var accept = new CheckBox { Content = PermissionsMsg.AcceptSetIdClear,
            IsVisible = rows.Any(entry => (entry.Row.Before & 0xc00 & ~entry.Row.After) != 0) };
        preview.Children.Add(accept);

        return await dialogs.ShowCustomAsync(PermissionTreeMsg.ReviewModeTitle, preview,
            [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(PermissionTreeMsg.ApplyToCaptured, "apply")
                { IsAvailable = () => rows.Length > 0 && (!accept.IsVisible || accept.IsChecked == true) }], resizable: true,
            behavior: new DialogBehavior { DismissOnBackdrop = false, ConfirmOnListItemEnter = false, PreferredSize = new Avalonia.Size(760, 640),
                SizeKey = "permissions.mode-tree-review" }) is "apply";
    }
}
