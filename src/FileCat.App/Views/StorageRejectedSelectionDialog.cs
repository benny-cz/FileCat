using System.Collections.Immutable;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Views;

/// <summary>A complete captured refusal, before any native review or pin allocation.</summary>
internal static class StorageRejectedSelectionDialog
{
    /// <param name="Scheme">What holds the item when it is not a file system: "sftp", "archive".</param>
    /// <param name="Reason">Why it cannot be used; null for an item that another one keeps from being looked at.</param>
    private sealed record Row(string Name, string DisplayLocation, string Locator, string[] Paths, [property: Technical] string? Scheme, bool Hidden, LocalizedText? Reason);

    internal static async Task<bool> ShowIfRejectedAsync(IDialogService dialogs, IReadOnlyList<ItemRef> sources,
        IReadOnlyList<bool> hidden, bool efs = false)
    {
        if (sources.Count is < 1 or > 64 || sources.Count != hidden.Count) throw Fault.New<ArgumentException>(OperationDialogsMsg.CapturedSelectionInvalidText);
        var feature = efs ? StorageFeature.EfsProtection : StorageFeature.NtfsCompression;
        var problems = sources.Select(item => StoragePaths.SourceProblem(item, feature)).ToArray();
        if (problems.All(problem => problem is null)) return false;
        var rows = ImmutableArray.CreateBuilder<Row>(sources.Count);
        long characters = 0;
        for (int i = 0; i < sources.Count; i++)
        {
            var item = sources[i];
            characters += item.Name.Length;
            int depth = 0;
            var paths = new List<string>();
            for (Location? location = item.Parent; location is not null; location = location.Container)
            {
                characters += (long)location.Path.Length + location.Scheme.Length + (location.Session?.Length ?? 0);
                if (++depth > 32 || characters > 2 * 1024 * 1024) throw TooLarge();
                paths.Add(location.Path);
            }
            string display = item.Parent.IsFileSystem ? item.Parent.Path.TrimEnd('\\') + "\\" + item.Name : item.Parent + "/" + item.Name;
            rows.Add(new(item.Name, display, item.Parent.Serialize(), paths.ToArray(), item.Parent.IsFileSystem ? null : item.Parent.Scheme, hidden[i], problems[i]?.Text));
        }
        var captured = rows.MoveToImmutable();
        // Refuse an oversized complete disclosure; never silently omit or truncate a captured root.
        using (var bound = new MetadataBound()) JsonSerializer.Serialize(bound, captured.Select(row => new { row.Name, row.DisplayLocation, row.Locator, row.Paths, row.Scheme, row.Hidden, Reason = row.Reason?.ToString() }));
        var search = new TextBox { PlaceholderText = OperationDialogsMsg.FindSelected };
        var items = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxHeight = 180 };
        AutomationProperties.SetName(search, OperationDialogsMsg.SearchSelectedName);
        AutomationProperties.SetName(items, OperationDialogsMsg.SelectedListName);
        void Render()
        {
            string filter = search.Text ?? string.Empty;
            var matches = captured.Where(row => row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                row.DisplayLocation.Contains(filter, StringComparison.OrdinalIgnoreCase) || row.Paths.Any(path => path.Contains(filter, StringComparison.OrdinalIgnoreCase)));
            items.Text = DialogText.Paragraphs(matches.Select(row => Fmt.Lines(
                Fmt.LabelValue(OperationDialogsMsg.FactNameText, Exact(row.Name)),
                Fmt.LabelValue(OperationDialogsMsg.FactOriginalLocationText, ReportQuotes.Path(row.DisplayLocation)),
                Fmt.LabelValue(OperationDialogsMsg.FactCapturedLocatorText, LocalizedText.Of(MessageArg.Text(row.Locator, ushort.MaxValue))),
                Fmt.LabelValue(OperationDialogsMsg.FactProviderText, row.Scheme is { } scheme ? Exact(scheme) : ReportQuotes.Text(OperationDialogsMsg.LocalFilesystemText)),
                Fmt.LabelValue(OperationDialogsMsg.FactHiddenMarkText, row.Hidden ? OperationDialogsMsg.YesText : OperationDialogsMsg.NoText),
                Fmt.LabelValue(OperationDialogsMsg.FactFeatureText(feature), OperationDialogsMsg.NotInspectedText),
                Fmt.LabelValue(OperationDialogsMsg.FactEligibilityText, ReportQuotes.Text(row.Reason ?? OperationDialogsMsg.NotInspectedOtherIneligibleText)))).ToArray());
            if (items.Text.Length == 0) items.Text = OperationDialogsMsg.NoSelectedMatch;
        }
        search.TextChanged += (_, _) => Render(); Render();
        var disclosure = new Expander { Header = OperationDialogsMsg.SelectedItemsHeader(captured.Length), IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch, Content = new StackPanel { Spacing = 6, Children = { search, items } } };
        AutomationProperties.SetName(disclosure, OperationDialogsMsg.AllSelectedName(captured.Length));
        var body = new StackPanel { Spacing = 10, Children =
        {
            new TextBlock { Text = Fmt.Sentences(OperationDialogsMsg.SelectedItemsCountText(captured.Length),
                OperationDialogsMsg.HiddenItemsIncludedText(captured.Count(row => row.Hidden))), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new TextBlock { Text = OperationDialogsMsg.SelectionCannotUse(feature), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            disclosure,
        } };
        await dialogs.ShowCustomAsync(OperationDialogsMsg.StorageChangeTitle(feature), body, [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true, IsDefault: true)],
            search, resizable: true, behavior: new DialogBehavior { KeepOperationsUsable = true, SizeKey = "storage.rejected-selection" });
        return true;
    }

    /// <summary>A value as it is, between quotation marks and with the escapes of JSON.</summary>
    internal static LocalizedText Exact([Technical] string value) => LocalizedText.Of(MessageArg.Code(ReportQuotes.Code(value)));

    private static ArgumentException TooLarge() => Fault.New<ArgumentException>(OperationDialogsMsg.SelectionReviewTooLargeText(2 * 1024 * 1024));
    private sealed class MetadataBound : Stream
    {
        private long _bytes;
        public override void Write(ReadOnlySpan<byte> buffer) { if (buffer.Length > 2 * 1024 * 1024 - _bytes) throw TooLarge(); _bytes += buffer.Length; }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _bytes;
        public override long Position { get => _bytes; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
