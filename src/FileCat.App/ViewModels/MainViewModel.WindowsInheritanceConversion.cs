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
    // A legacy Windows DACL stored in automatic-inheritance form exactly as Windows tools read it (WindowsInheritedReading):
    // the review lists the stored entries and the converted ones, and nothing else changes.
    private async Task ShowWindowsInheritanceConversionAsync(IDialogService dialogs, InspectedPermission item, WindowsPermissionService service,
        PermissionSelection? origin)
    {
        string title = WindowsInheritanceConversionMsg.ConvertTitle;
        var source = item.Source!;
        string device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
        var cancellation = Services.Io.StoppingToken;
        try
        {
            var prepared = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => service.PrepareInheritanceConversion(item.Inspection, source, ct), cancellation);
            using var operation = prepared.Review;
            cancellation.ThrowIfCancellationRequested();
            var preview = new StackPanel { Spacing = 8 };
            preview.Children.Add(Wrapped(Formatters.SafeName(item.Snapshot.Subject.DisplayPath)));
            bool folder = item.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory;
            bool protect = prepared.Expected.Inheritance.Value?.IsProtected == true;
            preview.Children.Add(Wrapped(Fmt.Sentences(
                protect ? WindowsInheritanceConversionMsg.ExplanationProtectedText : WindowsInheritanceConversionMsg.ExplanationText,
                folder ? WindowsInheritanceConversionMsg.AfterwardsPropagationText : null)));
            var rows = DescribeWindowsConversion(item.Snapshot, prepared.Expected).Select(line => line.ToString()).ToArray();
            var list = new ListBox { MaxHeight = 300, ItemsSource = rows, ItemTemplate = new FuncDataTemplate<string>((row, _) => Wrapped(row ?? string.Empty)) };
            AutomationProperties.SetName(list, WindowsInheritanceConversionMsg.StoredAndConverted);
            preview.Children.Add(list);
            var approve = new CheckBox { Content = WindowsInheritanceConversionMsg.ApproveConversion };
            preview.Children.Add(approve);
            if (await dialogs.ShowCustomAsync(title, preview,
                    [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(WindowsInheritanceConversionMsg.Convert, "apply") { IsAvailable = () => approve.IsChecked == true }], resizable: true,
                    behavior: new DialogBehavior { DismissOnBackdrop = false, ConfirmOnListItemEnter = false, PreferredSize = new Avalonia.Size(760, 600),
                        SizeKey = "permissions.windows-convert" })
                is not "apply") return;
            cancellation.ThrowIfCancellationRequested();
            if (origin is not null && !origin.HasOriginalMarks)
                throw new PermissionBindingConflictException(WindowsInheritanceConversionMsg.SelectionChangedInspectText);
            Services.Jobs.SubmitPermissions(operation);
            Notify(WindowsInheritanceConversionMsg.ConversionQueuedText);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            if (!cancellation.IsCancellationRequested) await dialogs.AlertAsync(WindowsInheritanceConversionMsg.ConversionUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private static IEnumerable<LocalizedText> DescribeWindowsConversion(PermissionSnapshot original, PermissionSnapshot expected)
    {
        if (original.Access.Value?.Acl is WindowsDacl stored)
            for (int index = 0; index < stored.Entries.Length; index++)
                yield return Fmt.Parts(WindowsInheritanceConversionMsg.StoredNowText, ReportValues.Count(index + 1), InspectedRule(stored.Entries[index]));
        if (expected.Access.Value?.Acl is WindowsDacl converted)
            for (int index = 0; index < converted.Entries.Length; index++)
                yield return Fmt.Parts(WindowsInheritanceConversionMsg.AfterConversionText, ReportValues.Count(index + 1), InspectedRule(converted.Entries[index]));
        if (expected.Inheritance.Value?.IsProtected == true) yield return Fmt.Parts(WindowsInheritanceConversionMsg.AfterConversionText, WindowsInheritanceConversionMsg.InheritanceProtectedText);
    }
}
