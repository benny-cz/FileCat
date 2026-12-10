using System.Globalization;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.HiddenData;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Names and sizes of supplementary data, acquired separately from Properties without reading values.</summary>
internal sealed partial class LocalTerminalSession
{
    private enum HiddenView { List, Scope, Item }

    private string? _hiddenPath;
    private HiddenInventory? _hiddenInventory;
    private string? _hiddenProblem;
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
        string? problem = null;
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
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = TerminalText.Reason(ex); }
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
            int page = Math.Max(1, _height - 6);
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
        frame.Put(0, 0, "=^.^=  EXTRA DATA / NAMES + SIZES", true, tone: FrameTone.Accent);
        frame.Put(1, 0, TerminalText.TailCell(TerminalText.PathEvidence(_hiddenPath ?? ""), _width),
            limit: _width, tone: FrameTone.Target);
        if (_hiddenInventory is not { } inventory)
        {
            frame.Put(3, 0, _hiddenProblem is { } problem ? TerminalText.Evidence(problem) :
                "Reading names and sizes from the local object…", limit: _width,
                tone: _hiddenProblem is null ? FrameTone.Muted : FrameTone.Warning);
            frame.Put(_height - 1, 0, "R Retry   Esc Properties", tone: FrameTone.Accent);
            return;
        }
        string count = HiddenCount(inventory) + "  ·  " +
            (inventory.BoundToObject ? "held current item" : "path-only view");
        frame.Put(2, 0, count, limit: _width,
            tone: inventory.IsComplete ? FrameTone.Success : FrameTone.Warning);
        if (_hiddenView == HiddenView.Scope)
        {
            var lines = new List<(string, FrameTone)>
            {
                ("Acquired  " + inventory.ObservedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture), FrameTone.Muted),
                ("Source  " + TerminalText.Evidence(inventory.Source), FrameTone.Muted),
                ("No supplementary values were read for this view.", FrameTone.Target),
            };
            lines.AddRange(inventory.DescriptionLines.Select(line => (TerminalText.Evidence(line), FrameTone.Default)));
            if (inventory.Notice is { } notice) lines.Add((TerminalText.Evidence(notice), FrameTone.Warning));
            DrawDetails(frame, lines, 4, _height - 2);
        }
        else if (_hiddenView == HiddenView.Item && inventory.Items.Length > 0)
        {
            var item = inventory.Items[Math.Clamp(_hiddenFocus, 0, inventory.Items.Length - 1)];
            var lines = new List<(string, FrameTone)>
            {
                ("Exact name  " + TerminalText.NameEvidence(item.Name), FrameTone.Target),
                ("Kind  " + item.KindText, FrameTone.Default),
                ("Size  " + (item.Size < 0 ? "unknown" : $"{UiCount(item.Size)} bytes"), FrameTone.Default),
            };
            if (item.Namespace is { } space) lines.Add(("Namespace  " + TerminalText.Evidence(space), FrameTone.Default));
            if (item.Role != HiddenMetadataRole.Ordinary)
                lines.Add(("Role  " + TerminalText.Evidence(item.Role.ToString()), FrameTone.Warning));
            lines.Add(("Names and sizes only. No value was read, copied or changed.", FrameTone.Muted));
            DrawDetails(frame, lines, 4, _height - 2);
        }
        else
        {
            frame.Put(4, 0, "       Bytes  Kind  Name", tone: FrameTone.Muted);
            int rows = Math.Max(1, _height - 8);
            if (inventory.Items.Length == 0)
                frame.Put(6, 0, inventory.IsComplete ? "No extra data visible to this account." :
                    "No names in this view; I explains the scope.", tone: FrameTone.Muted);
            int first = Math.Clamp(_hiddenFocus - rows / 2, 0, Math.Max(0, inventory.Items.Length - rows));
            for (int i = first; i < Math.Min(inventory.Items.Length, first + rows); i++)
            {
                var item = inventory.Items[i];
                string size = item.Size < 0 ? "?" : TerminalText.Bytes(item.Size);
                string kind = item.Kind switch
                {
                    HiddenKind.Stream => "stream",
                    HiddenKind.ResourceFork => "fork",
                    _ => "xattr",
                };
                frame.Put(5 + i - first, 0, (i == _hiddenFocus ? "> " : "  ") +
                    $"{size,10}  {kind,-6} " + TerminalText.Evidence(item.Name), i == _hiddenFocus,
                    limit: _width, tone: item.Role is HiddenMetadataRole.SecurityMetadata or HiddenMetadataRole.RequiredMetadata
                        ? FrameTone.Warning : FrameTone.Default);
            }
            frame.Put(_height - 2, 0, "No values read  ·  Enter shows the exact focused name", limit: _width, tone: FrameTone.Muted);
        }
        frame.Put(_height - 1, 0, _hiddenView == HiddenView.List
            ? FitKeys(_width, "Up/Down PgUp/PgDn Focus  Enter Exact name  I Scope  R Read again  Esc Properties",
                "Up/Down Focus  Enter Name  I Scope  R Again  Esc Properties")
            : FitKeys(_width, "Up/Down PgUp/PgDn Scroll  I Scope/List  R Read again  Esc List",
                "Up/Down PgUp/PgDn Scroll  I Scope/List  R Again  Esc List",
                "Up/Down Scroll  I Scope/List  R Again  Esc List"), tone: FrameTone.Accent);
    }

    private static string HiddenCount(HiddenInventory inventory)
    {
        if (inventory.ExactCount is { } exact)
            return exact switch { 0 => "No extra items", 1 => "1 extra item", _ => $"{UiCount(exact)} extra items" };
        if (inventory.LowerBound > 0) return $"{UiCount(inventory.LowerBound)}+ extra items";
        if (inventory.Categories.Any(category => category.State == HiddenInventoryState.Denied))
            return "No access to extra data";
        if (inventory.Categories.Any(category => category.State == HiddenInventoryState.Failed))
            return "Extra-data read failed";
        if (inventory.Categories.Any(category => category.State == HiddenInventoryState.Changed))
            return "Extra data changed during read";
        if (inventory.Categories.Length > 0 && inventory.Categories.All(category =>
            category.State is HiddenInventoryState.Complete or HiddenInventoryState.Unsupported))
            return "Extra data unavailable";
        return "Extra data not fully inspected";
    }
}
