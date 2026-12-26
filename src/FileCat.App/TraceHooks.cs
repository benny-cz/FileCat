#if FILECAT_TEST_HOOKS
using Avalonia.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Diagnostics;
using FileCat.Core.Listing;
using FileCat.Recovery.Unix;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App;

/// <summary>
/// Release-test-only driver for terminal gate 1's launch-order traces; it exists only in a FILECAT_TEST_HOOKS build. With
/// FILECAT_TRACE_DIR set, every alert and question goes to the trace's events.log instead of a window, and a scan's question
/// is answered at the before-consent checkpoint from before-consent.answer. With FILECAT_TRACE_DEVICE also set, the window
/// asks for the scan of that Linux device as soon as it opens, as choosing it under Recover deleted files does, and records
/// the scan tab's outcome.
/// </summary>
internal static class TraceHooks
{
    internal static void Attach(MainViewModel vm, Window window)
    {
        if (TraceCheckpoints.Folder() is null) return;
        vm.Dialogs = new TraceDialogs(vm.Dialogs);
        if (Environment.GetEnvironmentVariable("FILECAT_TRACE_DEVICE") is not { Length: > 0 } traced) return;
        window.Opened += async (_, _) =>
        {
            try
            {
                var device = (await Task.Run(UnixDisks.List)).FirstOrDefault(d => d.Device == traced);
                if (device is null)
                {
                    TraceCheckpoints.Record("scan device-missing " + traced);
                    return;
                }
                var panel = vm.Workspace.ActivePanel ?? vm.Workspace.Panels[0];
                var before = panel.ActiveTab;
                TraceCheckpoints.Record("scan requested " + traced);
                await vm.FindDeletedOnUnixDeviceAsync(panel, device, null);
                if (ReferenceEquals(before, panel.ActiveTab))
                {
                    TraceCheckpoints.Record("scan outcome no-tab");
                    return;
                }
                var listing = panel.ActiveTab!.Listing;
                for (int i = 0; i < 6000 && listing.State is ListingState.Loading or ListingState.Empty; i++) await Task.Delay(50);
                TraceCheckpoints.Record($"scan outcome {listing.State} items={listing.TotalCount} error={listing.Error}");
            }
            catch (Exception ex)
            {
                TraceCheckpoints.Record("scan exception " + ex.GetType().Name + ": " + ex.Message);
            }
        };
    }

    private sealed class TraceDialogs(IDialogService inner) : IDialogService
    {
        public Task<PromptResult?> PromptAsync(PromptOptions options) => inner.PromptAsync(options);

        public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, bool danger = false, string? cancelText = null)
        {
            TraceCheckpoints.Record($"confirm [{title}] {message} ({confirmText ?? DialogContractsMsg.Ok}/{cancelText ?? DialogContractsMsg.Cancel}): declined");
            return Task.FromResult(false);
        }

        public async Task<bool> ConfirmReviewAsync(string title, LocalizedText message, IReadOnlyList<OverlayLine> keyPoints,
            string? confirmText = null, bool danger = false, string? cancelText = null)
        {
            TraceCheckpoints.Record($"question [{title}] {message} | {string.Join(" | ", keyPoints.Select(line => line.Text.ToString()))} ({confirmText ?? DialogContractsMsg.Ok})");
            string? answer = await Task.Run(() => TraceCheckpoints.Answer("before-consent"));
            return answer == "scan";
        }

        public Task AlertAsync(string title, string message)
        {
            TraceCheckpoints.Record($"alert [{title}] {message}");
            return Task.CompletedTask;
        }

        public Task<ChoiceResult> ChooseAsync(ChoiceOptions options) => inner.ChooseAsync(options);

        public Task<KeyboardReferenceChoice?> KeyboardReferenceAsync(IReadOnlyList<KeyboardHelpEntry> commands, string? selectedId = null,
            bool remapOnly = false) => inner.KeyboardReferenceAsync(commands, selectedId, remapOnly);

        public Task<object?> ShowCustomAsync(string title, Control content, IReadOnlyList<DialogButton> buttons, Control? initialFocus = null,
            Func<bool>? canConfirm = null, DialogCloser? closer = null, bool resizable = false,
            Control? pinnedReview = null, DialogBehavior? behavior = null) =>
            inner.ShowCustomAsync(title, content, buttons, initialFocus, canConfirm, closer, resizable, pinnedReview, behavior);

        public bool IsOpen => inner.IsOpen;
    }
}
#endif
