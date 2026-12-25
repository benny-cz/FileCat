using System.Globalization;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.HiddenData;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Names and sizes of supplementary data, acquired separately from Properties without reading values.</summary>
internal sealed partial class LocalTerminalSession
{
    private enum HiddenView { List, Scope, Item }

    private string? _hiddenPath;
    private HiddenInventory? _hiddenInventory;
    private LocalizedText? _hiddenProblem;
    private CancellationTokenSource? _hiddenStop;
    private int _hiddenGeneration;
    private int _hiddenFocus;
    private HiddenView _hiddenView;

    private void OpenHiddenData()
    {
        if (_propertiesPath is not { } path) return;
        _hiddenPath = path;
        _page = Page.HiddenData;
        RefreshHiddenData();
    }

    private void RefreshHiddenData()
    {
        if (_hiddenPath is not { } path) return;
        CancelHiddenData();
        _hiddenInventory = null;
        _hiddenProblem = null;
        _hiddenFocus = _detailOffset = 0;
        _hiddenView = HiddenView.List;
        int generation = _hiddenGeneration;
        var stop = _hiddenStop = new CancellationTokenSource();
        _ = ReadHiddenDataAsync(path, generation, stop);
    }

    private async Task ReadHiddenDataAsync(string path, int generation, CancellationTokenSource stop)
    {
        HiddenInventory? inventory = null;
        LocalizedText? problem = null;
        try
        {
            inventory = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, ct =>
            {
                IHiddenData reader = OperatingSystem.IsWindows() ? new WindowsHiddenData() : new UnixHiddenData();
                // Windows EA names arrive only with their values. Keep that separate consent out of this names-only view.
                return reader.ReadInventory(path, new HiddenInventoryRequest(IncludeEaValues: false,
                    ShowCompressionBacking: false), ct);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        if (!_owner.TryPost(() =>
        {
            try
            {
                if (_disposed || !IsLive(Page.HiddenData) || generation != _hiddenGeneration || _hiddenPath != path)
                    return;
                _hiddenInventory = inventory;
                _hiddenProblem = problem;
                if (ReferenceEquals(_hiddenStop, stop)) _hiddenStop = null;
                Changed?.Invoke();
            }
            finally { stop.Dispose(); }
        }, stop.Dispose)) stop.Dispose();
    }

    private void CancelHiddenData()
    {
        ++_hiddenGeneration;
        var stop = _hiddenStop;
        _hiddenStop = null;
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void HiddenDataKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape")
        {
            if (_hiddenView != HiddenView.List) { _hiddenView = HiddenView.List; _detailOffset = 0; }
            else { CancelHiddenData(); _page = Page.Properties; }
            return;
        }
        if (key.Key == "R") { RefreshHiddenData(); return; }
        if (key.Key == "I" && _hiddenInventory is not null)
        {
            _hiddenView = _hiddenView == HiddenView.Scope ? HiddenView.List : HiddenView.Scope;
            _detailOffset = 0;
            return;
        }
        if (_hiddenInventory is not { } inventory) return;
        if (_hiddenView != HiddenView.List)
        {
            int page = DetailStep(_height - 6);
            switch (key.Key)
            {
                case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); break;
                case "Down": _detailOffset++; break;
                case "PageUp": _detailOffset = Math.Max(0, _detailOffset - page); break;
                case "PageDown": _detailOffset += page; break;
                case "Home": _detailOffset = 0; break;
                case "End": _detailOffset = int.MaxValue; break;
            }
            return;
        }
        if (key.Key == "Enter" && inventory.Items.Length > 0)
        { _hiddenView = HiddenView.Item; _detailOffset = 0; return; }
        int max = Math.Max(0, inventory.Items.Length - 1);
        int rows = Math.Max(1, _height - 8);
        _hiddenFocus = key.Key switch
        {
            "Up" => Math.Max(0, _hiddenFocus - 1),
            "Down" => Math.Min(max, _hiddenFocus + 1),
            "PageUp" => Math.Max(0, _hiddenFocus - rows),
            "PageDown" => Math.Min(max, _hiddenFocus + rows),
            "Home" => 0,
            "End" => max,
            _ => _hiddenFocus,
        };
    }

    private void DrawHiddenData(TerminalFrame frame)
    {
        frame.PutTitle(SessionMsg.ExtraDataTitleText);
        frame.Put(1, 0, TerminalText.TailCell(TerminalText.PathEvidence(_hiddenPath ?? ""), _width),
            limit: _width, tone: FrameTone.Target);
        if (_hiddenInventory is not { } inventory)
        {
            frame.Put(3, 0, _hiddenProblem is { } problem ? TerminalText.Evidence(problem)
                : SessionMsg.ReadingNamesSizesFromLocalObjectText, limit: _width,
                tone: _hiddenProblem is null ? FrameTone.Muted : FrameTone.Warning);
            frame.Put(_height - 1, 0, SessionMsg.ExtraDataFailedKeysText(), tone: FrameTone.Accent);
            return;
        }
        frame.Put(2, 0, Fmt.Parts(HiddenCount(inventory),
            inventory.BoundToObject ? SessionMsg.HeldCurrentItemText : SessionMsg.PathOnlyViewText), limit: _width,
            tone: inventory.IsComplete ? FrameTone.Success : FrameTone.Warning);
        if (_hiddenView == HiddenView.Scope)
        {
            var lines = new List<(LocalizedText, FrameTone)>
            {
                (Fmt.Gap(SessionMsg.AcquiredLabelText, PropertyTime(inventory.ObservedAt)), FrameTone.Muted),
                (Fmt.Gap(SessionMsg.SourceLabelText, TerminalText.Evidence(inventory.Source)), FrameTone.Muted),
                (SessionMsg.NoSupplementaryValuesText, FrameTone.Target),
            };
            lines.AddRange(inventory.DescriptionLines.Select(line => (TerminalText.Evidence(line), FrameTone.Default)));
            if (inventory.Notice is { } notice) lines.Add((TerminalText.Evidence(notice), FrameTone.Warning));
            DrawDetails(frame, lines, 4, _height - 2);
        }
        else if (_hiddenView == HiddenView.Item && inventory.Items.Length > 0)
        {
            var item = inventory.Items[Math.Clamp(_hiddenFocus, 0, inventory.Items.Length - 1)];
            var lines = new List<(LocalizedText, FrameTone)>
            {
                (Fmt.Gap(SessionMsg.ExactNameLabelText, TerminalEvidence.Name(item.Name)), FrameTone.Target),
                (Fmt.Gap(SessionMsg.KindLabelText, item.KindText), FrameTone.Default),
                (Fmt.Gap(SessionMsg.SizeLabelText, item.Size < 0 ? SessionMsg.UnknownSizeValueText
                    : LocalizedText.Of(MessageArg.Size(item.Size, SizeStyle.Exact))), FrameTone.Default),
            };
            if (item.Namespace is { } space) lines.Add((Fmt.Gap(SessionMsg.NamespaceLabelText, TerminalEvidence.OutsideText(space)), FrameTone.Default));
            if (item.Role != HiddenMetadataRole.Ordinary)
                lines.Add((Fmt.Gap(SessionMsg.RoleLabelText, SessionMsg.ExtraDataRoleText(item.Role)), FrameTone.Warning));
            lines.Add((SessionMsg.NamesSizesOnlyNoValueReadText, FrameTone.Muted));
            DrawDetails(frame, lines, 4, _height - 2);
        }
        else
        {
            // Two cells for the cursor's sign, then the columns; the size ends where its column does.
            int nameAt = 2 + ExtraDataSizeCells + 2 + ExtraDataKindCells + 1;
            frame.Put(4, 0, TerminalText.Row(new("", 2), new(SessionMsg.ExtraDataSizeColumnText, ExtraDataSizeCells, AtEnd: true), new("", 2),
                new(SessionMsg.ExtraDataKindColumnText, ExtraDataKindCells), new("", 1),
                new(SessionMsg.ExtraDataNameColumnText, Math.Max(0, _width - nameAt))), tone: FrameTone.Muted);
            int rows = Math.Max(1, _height - 8);
            if (inventory.Items.Length == 0)
                frame.Put(6, 0, inventory.IsComplete ? SessionMsg.NoExtraDataVisibleToThisText :
                    SessionMsg.NoNamesThisViewIExplainsText(), tone: FrameTone.Muted);
            int first = Math.Clamp(_hiddenFocus - rows / 2, 0, Math.Max(0, inventory.Items.Length - rows));
            for (int i = first; i < Math.Min(inventory.Items.Length, first + rows); i++)
            {
                var item = inventory.Items[i];
                var size = item.Size < 0 ? LocalizedText.Of(MessageArg.Code("?")) : LocalizedText.Of(MessageArg.Size(item.Size, SizeStyle.Binary));
                string itemName = TerminalText.Evidence(item.Name);
                frame.Put(5 + i - first, 0, TerminalText.Row(new(i == _hiddenFocus ? ">" : "", 2), new(size, ExtraDataSizeCells, AtEnd: true), new("", 2),
                    new(SessionMsg.ExtraDataKindShortText(item.Kind), ExtraDataKindCells), new("", 1),
                    new(itemName, Math.Min(TerminalText.Width(itemName), Math.Max(0, _width - nameAt)))), i == _hiddenFocus,
                    limit: _width, tone: item.Role is HiddenMetadataRole.SecurityMetadata or HiddenMetadataRole.RequiredMetadata
                        ? FrameTone.Warning : FrameTone.Default);
            }
            frame.Put(_height - 2, 0, Fmt.Parts(SessionMsg.NoValuesReadText, SessionMsg.EnterShowsExactNameText()), limit: _width, tone: FrameTone.Muted);
        }
        frame.Put(_height - 1, 0, _hiddenView == HiddenView.List
            ? FitKeys(_width, SessionMsg.ExtraDataListKeys())
            : FitKeys(_width, SessionMsg.ExtraDataTextKeys()), tone: FrameTone.Accent);
    }

    private const int ExtraDataSizeCells = 10, ExtraDataKindCells = 6;

    private static LocalizedText HiddenCount(HiddenInventory inventory)
    {
        if (inventory.ExactCount is { } exact) return exact == 0 ? SessionMsg.NoExtraItemsText : SessionMsg.CountedExtraItemsText(exact);
        if (inventory.LowerBound > 0) return SessionMsg.AtLeastExtraItemsText(inventory.LowerBound);
        if (inventory.Categories.Any(category => category.State == HiddenInventoryState.Denied))
            return SessionMsg.NoAccessToExtraDataText;
        if (inventory.Categories.Any(category => category.State == HiddenInventoryState.Failed))
            return SessionMsg.ExtraDataReadFailedText;
        if (inventory.Categories.Any(category => category.State == HiddenInventoryState.Changed))
            return SessionMsg.ExtraDataChangedDuringReadText;
        if (inventory.Categories.Length > 0 && inventory.Categories.All(category =>
            category.State is HiddenInventoryState.Complete or HiddenInventoryState.Unsupported))
            return SessionMsg.ExtraDataUnavailableText;
        return SessionMsg.ExtraDataNotFullyInspectedText;
    }
}
