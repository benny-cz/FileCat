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

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task ShowReviewedDarwinAclTreeAsync(IDialogService dialogs, InspectedPermission item,
        DarwinPermissionService service, bool reset, PermissionSelection? origin)
    {
        var snapshot = item.Snapshot;
        var source = item.Source!;
        var subject = snapshot.Subject with { ExpectedIdentity = snapshot.Binding!.Identity };
        var behavior = new DialogBehavior { DismissOnBackdrop = false, ConfirmOnListItemEnter = false, PreferredSize = new Avalonia.Size(760, 665),
            SizeKey = "permissions.darwin-acl-tree" };
        string title = reset ? PermissionTreeMsg.ResetTitle : DarwinAclTreeMsg.RefreshTitle;
        var options = new StackPanel { Spacing = 8, Children =
        {
            Wrapped(Fmt.Parts(ReportTextMsg.AclSourceText, DialogText.WholePath(subject.DisplayPath))),
            Wrapped(reset ? DarwinAclTreeMsg.ResetEffect
                : DarwinAclTreeMsg.RefreshEffect)
        } };
        if (await dialogs.ShowCustomAsync(title, options,
                [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(DarwinAclTreeMsg.CaptureAclReview, "review", IsDefault: true)],
                resizable: true, behavior: behavior) is not "review" || Services.Io.IsStopped) return;

        string device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
        CancellationToken cancellation = Services.Io.StoppingToken;
        try
        {
            var prepared = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => service.PrepareAclTree(source, subject, reset, ct, retainedInspections: 1), cancellation);
            using var operation = prepared.Operation;
            cancellation.ThrowIfCancellationRequested();
            var rows = prepared.Rows.Where(row => row.Changed).ToArray();
            var preview = new StackPanel { Spacing = 8 };
            foreach (var text in PermissionOperationReport.TreeScopeLines(operation.Tree!.Summary, operation.Scope, subject.DisplayPath))
                preview.Children.Add(Wrapped(text));
            preview.Children.Add(Wrapped(DarwinAclTreeMsg.AclChanges(rows.Length, prepared.Rows.Length)));
            var template = new ListBox { MaxHeight = 105, ItemsSource = DescribeDarwinTreeAcl(prepared.DarwinTemplate, directory: true, DarwinAclTreeMsg.SourceText).Select(row => row.ToString()).ToArray(),
                ItemTemplate = new FuncDataTemplate<string>((row, _) => Wrapped(row ?? string.Empty)) };
            AutomationProperties.SetName(template, DarwinAclTreeMsg.CapturedSource);
            preview.Children.Add(template);
            if (rows.Any(row => row.Subject.Kind == PermissionObjectKind.File && row.LinkCount > 1))
                preview.Children.Add(Wrapped(DarwinAclTreeMsg.HardLinksAlsoChange));

            var targets = new ListBox { MaxHeight = 155, ItemsSource = rows,
                ItemTemplate = new FuncDataTemplate<PermissionTreeRow>((row, _) => Wrapped(Formatters.SafeName(row?.Subject.DisplayPath ?? string.Empty))) };
            var rules = new ListBox { MaxHeight = 185, ItemTemplate = new FuncDataTemplate<string>((row, _) => Wrapped(row ?? string.Empty)) };
            AutomationProperties.SetName(targets, DarwinAclTreeMsg.DescendantsThatChange);
            AutomationProperties.SetName(rules, DarwinAclTreeMsg.ChangesOfDescendant);
            targets.SelectionChanged += (_, _) =>
            {
                if (targets.SelectedItem is not PermissionTreeRow row) { rules.ItemsSource = Array.Empty<string>(); return; }
                bool directory = row.Subject.Kind == PermissionObjectKind.Directory;
                rules.ItemsSource = DescribeDarwinTreeAcl(row.DarwinBefore, directory, DarwinAclTreeMsg.BeforeText, reset)
                    .Concat(DescribeDarwinTreeAcl(row.DarwinAfter, directory, DarwinAclTreeMsg.AfterText)).Select(line => line.ToString()).ToArray();
            };
            preview.Children.Add(targets);
            preview.Children.Add(rules);
            if (rows.Length > 0) targets.SelectedIndex = 0;

            var accept = new CheckBox { Content = DarwinAclTreeMsg.ApproveChanges, IsVisible = rows.Length > 0 };
            preview.Children.Add(accept);
            string applyLabel = reset ? PermissionTreeMsg.ResetCaptured : DarwinAclTreeMsg.RefreshCaptured;
            if (await dialogs.ShowCustomAsync(title, preview,
                    [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(applyLabel, "apply", IsDanger: reset)
                        { IsAvailable = () => rows.Length > 0 && accept.IsChecked == true }],
                    resizable: true, behavior: behavior with { SizeKey = "permissions.darwin-acl-tree-review" }) is not "apply") return;
            cancellation.ThrowIfCancellationRequested();
            if (origin is not null && !origin.HasOriginalMarks)
                throw new PermissionBindingConflictException(PermissionTreeMsg.SelectionChangedCaptureText);
            Services.Jobs.SubmitPermissions(operation);
            Notify(DarwinAclTreeMsg.ChangesQueuedText);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            if (!cancellation.IsCancellationRequested) await dialogs.AlertAsync(DarwinAclTreeMsg.TreeUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private static IEnumerable<LocalizedText> DescribeDarwinTreeAcl(DarwinAcl? acl, bool directory, LocalizedText stage, bool reset = false)
    {
        if (acl is null) { yield return Fmt.Parts(stage, DarwinAclTreeMsg.NoExtendedAclText); yield break; }
        yield return Fmt.Parts(stage, DarwinAclTreeMsg.EntriesText(acl.Entries.Length), DarwinAclTreeMsg.AclFlagsText($"0x{acl.Flags:X8}"));
        for (int index = 0; index < acl.Entries.Length; index++)
        {
            var entry = acl.Entries[index];
            bool removesExplicit = reset && (entry.Flags & DarwinPermissionAcl.Inherited) == 0;
            yield return Fmt.Parts(removesExplicit ? DarwinAclTreeMsg.RemoveExplicitText : stage, ReportValues.Count(index + 1), InspectedRule(entry, directory));
        }
    }
}
