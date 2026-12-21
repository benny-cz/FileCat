using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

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
        private string _folderBoundaryBound = "";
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
            string count = CountBound.ToString("N0", CultureInfo.CurrentCulture);
            Reserve(_summary, Widest(_summary, metric == AnalysisMetric.Files
                ? [count + " files"]
                : WidestBytes().Select(bytes => KeepMeasurementUnits(bytes + " " + DiskSpaceViewModel.MeasureNoun(metric)))));
            bool percent = _scanProgressBar.IsVisible;
            Reserve(_scanProgress, (percent ? _scanProgressBar.Width + _scanProgress.Spacing : 0) + Widest(_scanProgressText,
                WidestBytes().Select(bytes => (percent ? "100% · " : "") + count + " files · " + bytes + " · 99:59:59")));
            Reserve(_summaryDetails, Widest(_summaryDetails, [LeadingCount().Replace(_summaryDetails.Text ?? "", count, 1)]));
            Reserve(_coverageStatus, StatusBound(compact));
            Reserve(_folderBoundaryCounts, Widest(_folderBoundaryCounts, [_folderBoundaryBound]));
            Reserve(_panelFilterStatus, Widest(_panelFilterStatus, ["Panel filter active", "Panel filter will apply after the scan", "Preparing panel filter"]));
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
        private double StatusBound(bool compact) => new[]
        {
            StatusWidth("Scanning · results so far", false), StatusWidth("Refreshing · results so far", false),
            StatusWidth("Paused · results so far", false), StatusWidth("Complete", false),
            StatusWidth(compact ? "Stopped · partial" : "Stopped · partial results", true),
            StatusWidth(compact ? "Failed · partial" : "Scan failed · partial results", true),
        }.Max();

        /// <summary>The status chip's width for <paramref name="text"/>: a warning reads semibold, with its rule and padding.</summary>
        private double StatusWidth(string? text, bool warning) =>
            TextWidth(_coverageHeadline, text, warning ? FontWeight.SemiBold : FontWeight.Normal) + (warning ? 2 + 5 + 4 : 0);

        /// <summary>The widest amount of each unit, as <see cref="DiskSpaceViewModel.Bytes"/> writes it ("1,024.0 MiB").</summary>
        private static IEnumerable<string> WidestBytes()
        {
            // One byte short of each next unit: "1,023 B", "1,024.0 KiB" (rounded up), … "1,024.0 PiB".
            for (int unit = 1; unit <= 6; unit++) yield return DiskSpaceViewModel.Bytes((UInt128.One << (10 * unit)) - 1);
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

        /// <summary>The count that leads the summary's details ("2,335" in "2,335 files · …").</summary>
        [GeneratedRegex(@"^\d[\d\p{Zs},.'’]*(?=\p{Zs}files?\b)", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingCount();
    }
}
