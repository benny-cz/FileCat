using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        /// <summary>I-02: the volumes and recent folders, under the form's options; shown until an analysis starts.</summary>
        private readonly StackPanel _startLists = new() { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        private readonly StackPanel _volumes = new() { Spacing = 4 };
        private readonly StackPanel _recentFolders = new() { Spacing = 4 };
        private readonly TextBlock _volumesHeading = SectionLabel("Volumes"), _recentHeading = SectionLabel("Recent folders");
        private Button? _scanPanelFolder;
        private CancellationTokenSource? _startViewLoad;
        /// <summary>Whether a load of the lists finished: then they stay as they are (review round 3, L6).</summary>
        private bool _startListsLoaded;
        private Task _startListsLoading = Task.CompletedTask;

        /// <summary>
        /// I-02: one large primary button scans the active panel's folder at once, with the options below (M-09: it sits
        /// first, beside the locations it stands for).
        /// </summary>
        private void AddScanPanelFolder()
        {
            if (Model.PanelFolder is not { } folder) return;
            // Review round 1, #10: every caption, tooltip and accessible name shows the path escaped.
            string shown = AnalysisNames.Display(DiskSpaceViewModel.WithoutLongPathPrefix(folder), 240);
            _scanPanelFolder = new Button
            {
                Content = new TextBlock { Text = "Scan " + shown, TextTrimming = TextTrimming.CharacterEllipsis },
                // Larger than the form's buttons on every platform's fonts: a 32-pixel floor would make them all one height.
                Classes = { "primary" }, Padding = new Thickness(16, 7), MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 640
            };
            _scanPanelFolder.Bind(FontSizeProperty, ReadingFont(2));
            AutomationProperties.SetName(_scanPanelFolder, "Scan " + shown);
            ToolTip.SetTip(_scanPanelFolder, new RichTip("Scan " + shown, detail: "Scan this folder now, with the options below. The locations further down are for other scans."));
            _scanPanelFolder.Click += (_, _) => _ = ScanLocationAsync(folder, "Scan " + shown, _scanPanelFolder);
            _setup.Children.Add(_scanPanelFolder);
        }

        /// <summary>I-02: the volumes the panels list and the folders they visited last, each a button that scans it.</summary>
        private void AddStartLists()
        {
            _volumesHeading.IsVisible = _recentHeading.IsVisible = false;
            AutomationProperties.SetName(_volumes, "Volumes"); AutomationProperties.SetName(_recentFolders, "Recent folders");
            _startLists.Children.Add(_volumesHeading); _startLists.Children.Add(_volumes);
            _startLists.Children.Add(_recentHeading); _startLists.Children.Add(_recentFolders);
            _setup.Children.Add(_startLists);
            AttachedToVisualTree += (_, _) => LoadStartListsAgain();
        }

        /// <summary>
        /// Loads the lists while the tab is its setup form and they are neither loaded nor loading. Review round 2, L6: a
        /// scan started from the start view cuts their load short; when it stops for review or fails, the form shows again,
        /// and so do they. Review round 3, L6: lists that had loaded stay as they are, with the button just pressed.
        /// </summary>
        private Task LoadStartListsAgain()
        {
            if (_disposed || _startListsLoaded || Model.Phase != AnalysisPhase.Ready || Model.Tree is not null) return Task.CompletedTask;
            if (_startViewLoad is { IsCancellationRequested: false }) return _startListsLoading;
            return _startListsLoading = LoadStartListsAsync();
        }

        private async Task LoadStartListsAsync()
        {
            var load = _startViewLoad = new CancellationTokenSource();
            try
            {
                var volumes = await Model.StartVolumesAsync(load.Token);
                if (_disposed || load.IsCancellationRequested) return;
                _volumes.Children.Clear();
                foreach (var volume in volumes) _volumes.Children.Add(VolumeButton(volume));
                _volumesHeading.IsVisible = volumes.Count > 0;
                var recent = await Model.RecentFoldersAsync(load.Token);
                if (_disposed || load.IsCancellationRequested) return;
                _recentFolders.Children.Clear();
                foreach (string folder in recent) _recentFolders.Children.Add(RecentFolderButton(folder));
                _recentHeading.IsVisible = recent.Count > 0;
                _startListsLoaded = true;
            }
            catch (OperationCanceledException) { }
        }

        /// <summary>A volume: its root and name, a bar of its used and free space, and both in figures. A click scans it.</summary>
        private Control VolumeButton(AnalysisStartVolume volume)
        {
            var palette = ThemeManager.Current;
            var accent = Color.Parse(palette.ActiveAccent);
            string used = DiskSpaceViewModel.Bytes((UInt128)volume.UsedBytes), free = DiskSpaceViewModel.Bytes((UInt128)volume.FreeBytes),
                total = DiskSpaceViewModel.Bytes((UInt128)volume.TotalBytes);
            string figures = $"{used} used · {free} free of {total}";
            var name = new TextBlock { Text = volume.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold };
            var numbers = new TextBlock { Text = KeepMeasurementUnits(figures), Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(numbers, 1);
            // The bar: used space in the accent color, free space as the track.
            var bar = new Grid
            {
                Height = 7, Margin = new Thickness(0, 4, 0, 0), Background = new SolidColorBrush(Color.FromArgb(48, accent.R, accent.G, accent.B)),
                ColumnDefinitions = new ColumnDefinitions { new(Math.Max(volume.UsedBytes, 0), GridUnitType.Star), new(Math.Max(volume.FreeBytes, 0), GridUnitType.Star) }
            };
            bar.Children.Add(new Border { Background = new SolidColorBrush(accent), CornerRadius = new CornerRadius(3) });
            AutomationProperties.SetName(bar, $"{used} used, {free} free");
            Grid.SetRow(bar, 1); Grid.SetColumnSpan(bar, 2);
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), Children = { name, numbers, bar } };
            var button = new Button
            {
                Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 5), MaxWidth = 640, Tag = volume.Root
            };
            string root = AnalysisNames.Display(DiskSpaceViewModel.WithoutLongPathPrefix(volume.Root), 240);
            AutomationProperties.SetName(button, $"Scan {volume.Name}: {used} used, {free} free of {total}");
            ToolTip.SetTip(button, new RichTip("Scan " + root, detail: figures + ". Scans the whole volume with the options above."));
            button.Click += (_, _) => _ = ScanLocationAsync(volume.Root, "the " + root + " volume", button);
            return button;
        }

        /// <summary>A folder the panels visited: its path; a click scans it.</summary>
        private Control RecentFolderButton(string folder)
        {
            string shown = AnalysisNames.Display(DiskSpaceViewModel.WithoutLongPathPrefix(folder), 240);
            var button = new Button
            {
                Content = new TextBlock { Text = shown, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4), MaxWidth = 640,
                Tag = folder
            };
            AutomationProperties.SetName(button, "Scan " + shown);
            ToolTip.SetTip(button, new RichTip("Scan " + shown, detail: "A folder the panels visited lately. Scans it with the options above."));
            // Review round 3, n3: the status names this button by its visible caption, the path.
            button.Click += (_, _) => _ = ScanLocationAsync(folder, shown, button);
            return button;
        }

        /// <summary>
        /// I-02: scans exactly one location, through the same checks as a location typed or chosen in the form and started
        /// there, with the form's options. Folder exclusions belong to the locations typed in the form.
        /// </summary>
        private async Task ScanLocationAsync(string location, string button, Button pressed)
        {
            if (_disposed || _window._dialogs.IsOpen) return;
            _startViewLoad?.Cancel();
            await Model.StartAsync([location], [], _usePanelFilter.IsChecked == true, _usePrivateIndex.IsChecked == true);
            // Review round 1, #3 and round 2, L3: a location that resolves elsewhere stops for review. Choosing the same
            // button again scans it with the reviewed binding; the form's locations and their exclusions are the user's own
            // typed work and stay as they are, so the status names the button rather than Start, which scans the form.
            if (!_disposed && Model.LocationsUnderReview is [var reviewed] && reviewed == location)
                Model.SetStatus("Review the resolved location shown above, then choose " + button + " again to scan it. The locations in the form are unchanged.");
            await LoadStartListsAgain();
            // Review round 3, L6: a scan that did not start gives the keyboard back to the button it was started from, or to
            // the button a reload of the lists put in its place, so choosing it again is one key away.
            if (_disposed || Model.Phase != AnalysisPhase.Ready || Model.Tree is not null) return;
            var target = TopLevel.GetTopLevel(pressed) is not null ? pressed
                : _volumes.Children.Concat(_recentFolders.Children).OfType<Button>().FirstOrDefault(other => Equals(other.Tag, location));
            target?.Focus(NavigationMethod.Tab);
        }
    }
}
