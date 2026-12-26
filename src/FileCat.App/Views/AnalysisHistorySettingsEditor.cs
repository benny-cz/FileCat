using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>Finite Settings draft only; the separate preserving review commits policy changes.</summary>
internal sealed class AnalysisHistorySettingsEditor
{
    private readonly CheckBox _enabled = new() { Content = DiskUsageDialogsMsg.KeepRollingHistory };
    private readonly NumericUpDown _count = Number(1, AnalysisRollingHistoryPolicy.EntryHardLimit, 1);
    private readonly NumericUpDown _age = Number(1, AnalysisRollingHistoryPolicy.AgeHardLimitDays, 1);
    private readonly NumericUpDown _bytes = Number(1, AnalysisRollingHistoryPolicy.ByteHardLimit, 1L << 20);
    internal Control View { get; }
    internal AnalysisHistorySettingsEditor(AnalysisRollingHistoryPolicy current, string directory, Func<Task>? browseHistory = null)
    {
        current.Validate(); _enabled.IsChecked = current.Enabled;
        _count.Value = current.MaximumEntries; _age.Value = current.MaximumAgeDays; _bytes.Value = current.MaximumBytes;
        View = new DialogForm([
            ("", _enabled), (DiskUsageDialogsMsg.MaximumAnalyses, _count), (DiskUsageDialogsMsg.MaximumAge, _age), (DiskUsageDialogsMsg.MaximumTotalBytes, _bytes),
            ("", Note(LimitsExplanation())),
            (DiskUsageDialogsMsg.PrivateHistoryFolder, new SelectableTextBlock { Text = AnalysisNames.Display(directory, 4096), TextWrapping = TextWrapping.Wrap }),
            ("", Note(DiskUsageDialogsMsg.HistoryCaptureExplanation)),
            ("", Note(DiskUsageDialogsMsg.HistoryPruningExplanation))
        ]);
        if (browseHistory is not null && View is DialogForm form)
        {
            var browse = new Button { Content = DiskUsageDialogsMsg.BrowseHistory };
            browse.Click += async (_, _) => await browseHistory();
            View = new StackPanel { Spacing = 8, Children = { form, browse, Note(DiskUsageDialogsMsg.HistoryUsesLastPolicy) } };
        }
    }
    internal bool TryGet(out AnalysisRollingHistoryPolicy policy, out LocalizedText? error, out Control invalid)
    {
        policy = AnalysisRollingHistoryPolicy.Default; error = null; invalid = _count;
        foreach (var field in new[] { _count, _age, _bytes })
            if (field.Value is not { } value || value != decimal.Truncate(value) || value < field.Minimum || value > field.Maximum)
            { error = DiskUsageDialogsMsg.HistoryLimitsWholeText; invalid = field; return false; }
        policy = new(_enabled.IsChecked == true, (int)_count.Value!.Value, (int)_age.Value!.Value, (long)_bytes.Value!.Value);
        policy.Validate(); return true;
    }
    private static string LimitsExplanation()
    {
        var defaults = AnalysisRollingHistoryPolicy.Default;
        return DiskUsageDialogsMsg.HistoryLimitsExplanation(DiskUsageDialogsMsg.AnalysesCountText(defaults.MaximumEntries), DiskUsageDialogsMsg.DaysCountText(defaults.MaximumAgeDays),
            defaults.MaximumBytes, defaults.MaximumBytes);
    }
    private static NumericUpDown Number(long minimum, long maximum, long increment) => new()
    { Minimum = minimum, Maximum = maximum, Increment = increment, FormatString = "N0", Width = 210, HorizontalAlignment = HorizontalAlignment.Left };
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
