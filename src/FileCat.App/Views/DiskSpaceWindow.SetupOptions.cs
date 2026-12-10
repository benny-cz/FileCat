using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private const string AlwaysShowOptionsLabel = "Always show options before scanning";
        private readonly CheckBox _alwaysShowOptions = new() { Content = new TextBlock { Text = AlwaysShowOptionsLabel, TextWrapping = TextWrapping.Wrap } };

        /// <summary>
        /// M-09: the setup form's choices fold under Options. A user who always wants them gets the form with Options open
        /// whenever "Disk usage…" is given on a panel folder; otherwise that command scans at once.
        /// </summary>
        private void AddAlwaysShowOptions()
        {
            _setupOptions.Content = _setupOptionsPanel;
            AutomationProperties.SetName(_setupOptions, "Options");
            if (Model.HistoryServices is not { } services) return;
            bool always = services.Settings.AnalysisPreferences?.AlwaysShowOptions == true;
            _setupOptions.IsExpanded = always;
            _alwaysShowOptions.IsChecked = always;
            AutomationProperties.SetName(_alwaysShowOptions, AlwaysShowOptionsLabel);
            ToolTip.SetTip(_alwaysShowOptions, new RichTip(AlwaysShowOptionsLabel, detail:
                "When off, Disk usage… on a panel folder scans it at once with these defaults. When on, it shows this form first, with Options open."));
            _alwaysShowOptions.IsCheckedChanged += (_, _) =>
            {
                bool value = _alwaysShowOptions.IsChecked == true;
                if ((services.Settings.AnalysisPreferences?.AlwaysShowOptions == true) == value) return;
                services.Settings.AnalysisPreferences = (services.Settings.AnalysisPreferences ?? new()) with { AlwaysShowOptions = value };
                services.SaveSettings();
            };
            _setupOptionsPanel.Children.Add(_alwaysShowOptions);
        }

        /// <summary>Starts the scan the form describes, as the Start button does.</summary>
        private async Task StartFromSetupAsync()
        {
            if (_window._dialogs.IsOpen) return;
            // L-12: a blank row is no location: the filled rows are scanned, each with its own folder exclusions.
            int[] filled = [.. Enumerable.Range(0, _rootEditors.Count).Where(row => !string.IsNullOrWhiteSpace(_rootEditors[row].Text))];
            await Model.StartAsync(filled.Select(row => _rootEditors[row].Text!).ToArray(), CaptureFolderExclusions(filled),
                _usePanelFilter.IsChecked == true, _usePrivateIndex.IsChecked == true);
        }

        /// <summary>
        /// M-09: a panel's Disk usage command scans its folder at once, as if Start had been pressed with the form's
        /// defaults. The form stays the place to change them (New analysis, or "Always show options").
        /// </summary>
        internal void StartAtOnce() => Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || Model.Phase != AnalysisPhase.Ready || Model.Tree is not null || Model.IsPreparing) return;
            _ = StartFromSetupAsync();
        });
    }
}
