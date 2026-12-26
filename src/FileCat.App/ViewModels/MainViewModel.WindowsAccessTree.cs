using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task ShowWindowsAccessTreeAsync(IDialogService dialogs, InspectedPermission item, WindowsPermissionService service,
        PermissionObjectKind targetKind, PermissionSelection? origin)
    {
        bool folders = targetKind == PermissionObjectKind.Directory;
        string title = WindowsAccessTreeMsg.AddRuleTitle(targetKind);
        var source = item.Source!;
        var subject = item.Snapshot.Subject;
        var editor = new WindowsAccessEditor(null, subject.Authority.Id, copy: null, directory: folders, allowInheritance: false);
        var problem = PermissionNotice();
        void Changed()
        {
            string? error = editor.ReadChange().Error;
            problem.Text = error;
            problem.IsVisible = error is not null;
        }
        editor.Changed += Changed;
        Changed();
        var behavior = new DialogBehavior { DismissOnBackdrop = false, ConfirmOnListItemEnter = false, PreferredSize = new Avalonia.Size(760, 660),
            SizeKey = "permissions.windows-access-tree" };
        var options = new StackPanel { Spacing = 8, Children =
        {
            Wrapped(Formatters.SafeName(subject.DisplayPath)),
            Wrapped(WindowsAccessTreeMsg.ChooseRule(targetKind)),
            editor, problem
        } };
        if (await dialogs.ShowCustomAsync(title, options,
                [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(WindowsAccessTreeMsg.CaptureReview(targetKind), "review", IsDefault: true)
                    { IsAvailable = () => editor.ReadChange().Change is AddWindowsAce }], resizable: true, behavior: behavior) is not "review" ||
            editor.ReadChange().Change is not AddWindowsAce change || Services.Io.IsStopped) return;

        string device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
        var cancellation = Services.Io.StoppingToken;
        try
        {
            var prepared = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => service.PrepareAccessTree(item.Snapshot, source, change, targetKind, ct), cancellation);
            using var operation = prepared.Operation;
            cancellation.ThrowIfCancellationRequested();
            int changes = prepared.Rows.Count(row => !row.AlreadyPresent);
            var targets = new ListBox { MaxHeight = 290, ItemsSource = prepared.Rows,
                ItemTemplate = new FuncDataTemplate<WindowsPermissionService.AccessTreeRow>((row, _) => row is null ? Wrapped(string.Empty) :
                    Wrapped(Fmt.Parts(DialogText.WholePath(row.Path), row.AlreadyPresent ? WindowsAccessTreeMsg.AlreadyPresentText : WindowsAccessTreeMsg.InsertAtRuleText(row.RulePosition)))) };
            AutomationProperties.SetName(targets, WindowsAccessTreeMsg.CapturedTargets(targetKind));
            var scope = folders ? WindowsAccessTreeMsg.AppliesToListedFoldersText : WindowsAccessTreeMsg.FoldersVisitedText(prepared.Directories);
            var preview = new StackPanel { Spacing = 8, Children =
            {
                Wrapped(Formatters.SafeName(subject.DisplayPath)),
                Wrapped(WindowsAccessEditor.Describe(change.Entry)),
                Wrapped(Fmt.Sentences(WindowsAccessTreeMsg.RuleAdditionsText(changes), WindowsAccessTreeMsg.CapturedObjectsText(targetKind, prepared.Rows.Length),
                    scope, WindowsAccessTreeMsg.LaterArrivalsText)),
                targets
            } };
            if (await dialogs.ShowCustomAsync(title, preview,
                    [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(WindowsAccessTreeMsg.ApplyToCaptured(targetKind), "apply")
                        { IsAvailable = () => changes > 0 }], resizable: true,
                    behavior: behavior with { SizeKey = "permissions.windows-access-tree-review" }) is not "apply") return;
            cancellation.ThrowIfCancellationRequested();
            if (origin is not null && !origin.HasOriginalMarks)
                throw new PermissionBindingConflictException(PermissionTreeMsg.SelectionChangedCaptureText);
            Services.Jobs.SubmitPermissions(operation);
            Notify(WindowsAccessTreeMsg.ChangesQueuedText(targetKind));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            if (!cancellation.IsCancellationRequested) await dialogs.AlertAsync(WindowsAccessTreeMsg.ReviewUnavailableTitle, ErrorText.ForPeople(error));
        }
    }
}
