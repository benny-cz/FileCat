using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        // M-13: while this tab shows its own scan, the summary line breaks its lines by the widest each of its growing readings
        // can become: an amount of at most "1,024.0" of a unit, counts of up to ten digits, up to 99:59:59 of reading, and the
        // status it reads while the scan runs and when it ends. A reading then grows within its reservation and nothing
        // above the chart moves, neither while the scan runs nor when it ends. A reservation only grows, until this tab's
        // next scan or another window width; a reading wider than every bound (a long query error) still takes its room.
        // After the scan the reservations stay until the view first changes (scope, measure, grouping, location or query):
        // the line then takes its own widths again, in answer to that change rather than on its own.
        private readonly Dictionary<Control, double> _readingReservations = [];
        private double _readingReservationWidth = -1;
        private bool _readingsReserved, _readingsReleased, _readingsRunning;
        private object? _readingsFinishedView;
        private string _folderBoundaryBound = "", _summaryDetailsBound = "";
        private const ulong CountBound = 9_999_999_999;

        private void ReserveScanReadings()
        {
            if (!_scanProgress.IsVisible || Model.Tree is not { } tree)
            {
                _readingsReleased = false; _readingsFinishedView = null; _readingsRunning = false;
                ReleaseReadings();
                return;
            }
            if (Model.Running)
            {
                // A scan that starts again in this tab (a branch refresh) reserves afresh.
                if (!_readingsRunning) { _readingsReleased = false; _readingsFinishedView = null; ReleaseReadings(); }
                _readingsRunning = true;
            }
            else
            {
                _readingsRunning = false;
                object view = (Model.Selection.Scope, tree.Projection.Metric, Model.Grouping, Model.RootFilter, Model.Query);
                if (_readingsFinishedView is null) _readingsFinishedView = view;
                else if (!_readingsFinishedView.Equals(view)) _readingsReleased = true;
                if (_readingsReleased) { ReleaseReadings(); return; }
            }
            if (!_readingsReserved || Bounds.Width != _readingReservationWidth)
            {
                _readingReservations.Clear();
                _readingReservationWidth = Bounds.Width;
            }
            _readingsReserved = true;
            bool compact = Bounds.Width > 0 && Bounds.Width < 640;
            var metric = tree.Projection.Metric;
            Reserve(_summary, Widest(_summary, metric == AnalysisMetric.Files
                ? [DiskSpaceViewModel.MeasuredAmount(CountBound, metric)]
                : WidestSizes().Select(size => KeepMeasurementUnits(DiskSpaceViewModel.MeasuredAmount(size, metric)))));
            bool percent = _scanProgressBar.IsVisible;
            Reserve(_scanProgress, (percent ? _scanProgressBar.Width + _scanProgress.Spacing : 0) + Widest(_scanProgressText,
                WidestSizes().Select(size => Fmt.Parts(percent ? LocalizedText.Of(MessageArg.Percent(1)) : null, DialogContractsMsg.FilesText((long)CountBound),
                    DiskSpaceViewModel.Bytes(size), LocalizedText.Of(MessageArg.Code("99:59:59"))).ToString())));
            Reserve(_summaryDetails, Widest(_summaryDetails, [_summaryDetailsBound]));
            Reserve(_coverageStatus, StatusBound(compact));
            Reserve(_folderBoundaryCounts, Widest(_folderBoundaryCounts, [_folderBoundaryBound]));
            Reserve(_panelFilterStatus, Widest(_panelFilterStatus, 
                [DiskUsageWindow2Msg.PanelFilterActive, DiskUsageWindow2Msg.PanelFilterWillApplyAfterScan, DiskUsageWindow2Msg.PreparingPanelFilter]));
        }

        private void ReleaseReadings()
        {
            if (!_readingsReserved) return;
            foreach (var control in _readingReservations.Keys) ReservedWrapPanel.SetReservedWidth(control, 0);
            _readingReservations.Clear(); _readingsReserved = false;
        }

        /// <summary>The control's reservation: the widest of its bound, its current width and what it reserved before.</summary>
        private void Reserve(Control control, double bound)
        {
            double current = control switch
            {
                TextBlock text => TextWidth(text, text.Text),
                StackPanel when ReferenceEquals(control, _scanProgress) => (_scanProgressBar.IsVisible ? _scanProgressBar.Width + _scanProgress.Spacing : 0) +
                    TextWidth(_scanProgressText, _scanProgressText.Text),
                ReadingStatus => StatusWidth(_coverageHeadline.Text, _coverageHeadline.FontWeight == FontWeight.SemiBold),
                _ => 0,
            };
            double width = Math.Ceiling(Math.Max(Math.Max(bound, current), _readingReservations.GetValueOrDefault(control)));
            _readingReservations[control] = width;
            if (ReservedWrapPanel.GetReservedWidth(control) != width) ReservedWrapPanel.SetReservedWidth(control, width);
        }

        /// <summary>The widest status the scan reads while it runs (plainly) and when it ends (a partial one as a warning).</summary>
        private double StatusBound(bool compact) => new[] { AnalysisPhase.Scanning, AnalysisPhase.Refreshing, AnalysisPhase.Paused }
            .Select(phase => StatusWidth(DiskUsageWindowMsg.ReadingSoFar(phase), false))
            .Append(StatusWidth(DiskUsageWindowMsg.CoverageComplete, false))
            .Concat(new[] { AnalysisPartialCapture.Stopped, AnalysisPartialCapture.Failed }.Select(capture =>
                StatusWidth(compact ? DiskUsageWindowMsg.PartialCaptureShort(capture) : DiskUsageWindowMsg.PartialCaptureLong(capture), true)))
            .Max();

        /// <summary>The status chip's width for <paramref name="text"/>: a warning reads semibold, with its rule and padding.</summary>
        private double StatusWidth(string? text, bool warning) =>
            TextWidth(_coverageHeadline, text, warning ? FontWeight.SemiBold : FontWeight.Normal) + (warning ? 2 + 5 + 4 : 0);

        /// <summary>The widest amount of each unit, as <see cref="DiskSpaceViewModel.Bytes"/> writes it ("1,024 MiB").</summary>
        private static IEnumerable<UInt128> WidestSizes()
        {
            // One byte short of each next unit: "1,023 B", "1,024 KiB" (rounded up), … "1,024 PiB".
            for (int unit = 1; unit <= 6; unit++) yield return (UInt128.One << (10 * unit)) - 1;
        }

        private static double Widest(TextBlock like, IEnumerable<string> texts) => texts.Select(text => TextWidth(like, text)).DefaultIfEmpty(0).Max();

        /// <summary>The width <paramref name="like"/> would take for <paramref name="text"/>, in its own font.</summary>
        private static double TextWidth(TextBlock like, string? text, FontWeight? weight = null)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var probe = new TextBlock
            {
                Text = text, FontFamily = like.FontFamily, FontSize = like.FontSize, FontWeight = weight ?? like.FontWeight, FontStyle = like.FontStyle,
                FontStretch = like.FontStretch, FontFeatures = like.FontFeatures, LetterSpacing = like.LetterSpacing, Padding = like.Padding,
                TextWrapping = TextWrapping.NoWrap,
            };
            probe.Measure(Size.Infinity);
            return probe.DesiredSize.Width;
        }
    }
}
