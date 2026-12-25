using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.State;
using FileCat.Platform.Windows;
using Microsoft.Win32;

namespace FileCat.App.Tests;

public sealed class WindowPlacementTests
{
    [Fact]
    public void Saved_secondary_monitor_rectangle_is_preserved_and_removed_monitor_is_recentred()
    {
        var displays = new[]
        {
            new DisplayWorkArea(0, 0, 1920, 1040, 1),
            new DisplayWorkArea(1920, 0, 1920, 1040, 1),
        };
        var saved = new WindowPlacement { X = 2130, Y = 85, Width = 1100, Height = 740, Maximized = true };
        var both = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.Restore(saved, displays));
        Assert.Equal((2130d, 85d, 1100d, 740d, true),
            (both.X, both.Y, both.Width, both.Height, both.Maximized));

        var removed = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.Restore(saved, displays[..1]));
        Assert.InRange(removed.X, 0, 1920 - removed.Width);
        Assert.InRange(removed.Y, 0, 1040 - removed.Height);
        Assert.Equal(1100, removed.Width);
        Assert.Equal(740, removed.Height);
        Assert.True(removed.Maximized);
    }

    [Fact]
    public void Invalid_or_scaled_geometry_cannot_restore_offscreen_or_oversized()
    {
        var display = new[] { new DisplayWorkArea(-1600, 0, 1600, 900, 1.5) };
        var saved = new WindowPlacement { X = -600, Y = -80, Width = 1280, Height = 800 };
        var result = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.Restore(saved, display));
        Assert.InRange(result.Width, 640, 1600 / 1.5);
        Assert.InRange(result.Height, 420, 900 / 1.5);
        Assert.InRange(result.X, -1600, -1600 + 1600 - result.Width * 1.5);
        Assert.InRange(result.Y, 0, 900 - result.Height * 1.5);

        var offscreen = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.Restore(
            new WindowPlacement { X = 99999, Y = -99999, Width = 800, Height = 600 }, display));
        Assert.InRange(offscreen.X, -1600, -800);
        Assert.InRange(offscreen.Y, 0, 300);
        Assert.Null(WindowPlacementPolicy.Restore(new WindowPlacement { Width = double.NaN }, display));
        Assert.Null(WindowPlacementPolicy.Restore(saved, []));
    }

    /// <summary>
    /// GUI audit 2026-12-17: a 1600 x 960 window saved at 100 % on a 1920 x 1040 work area was restored at 150 % with its
    /// own size clamped to the whole work area, so its title bar and borders ran under the taskbar.
    /// </summary>
    [Fact]
    public void A_restored_window_keeps_its_title_bar_and_borders_inside_the_work_area_after_a_scale_change()
    {
        var saved = new WindowPlacement { X = 160, Y = 40, Width = 1600, Height = 960 };
        foreach (double scaling in new[] { 1.25, 1.5, 2.0 })
        {
            var area = new DisplayWorkArea(0, 0, 1920, 1040, scaling);
            var result = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.Restore(saved, [area]));
            double frameRight = result.X + (result.Width + WindowPlacementPolicy.FrameAllowanceWidth) * scaling;
            double frameBottom = result.Y + (result.Height + WindowPlacementPolicy.FrameAllowanceHeight) * scaling;
            Assert.True(result.X >= 0 && result.Y >= 0, $"{scaling}: the frame starts at {result.X}, {result.Y}.");
            Assert.True(frameRight <= 1920 + 1 && frameBottom <= 1040 + 1,
                $"{scaling}: the frame reaches {frameRight:0}, {frameBottom:0} on a 1920 x 1040 work area.");
        }
        // Where the saved window fits with its frame, it is restored as it was.
        var fits = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.Restore(saved, [new DisplayWorkArea(0, 0, 1920, 1040, 1)]));
        Assert.Equal((160d, 40d, 1600d, 960d), (fits.X, fits.Y, fits.Width, fits.Height));
    }

    [Fact]
    public void First_start_default_is_fitted_and_centred_only_where_it_does_not_fit()
    {
        // A 1366 x 768 laptop at 100 %: 728 pixels above the taskbar. Centred unfitted, the 800-pixel window had its title
        // bar above the screen and its function keys behind the taskbar (seen on Windows 10). Its content gets what the
        // title bar and borders (40 + 16 pixels) leave, and the whole frame is centred.
        var laptop = new DisplayWorkArea(0, 0, 1366, 728, 1);
        var fitted = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.FitDefault(1280, 800, [laptop]));
        Assert.Equal((35d, 0d, 1280d, 688d, false), (fitted.X, fitted.Y, fitted.Width, fitted.Height, fitted.Maximized));

        // The primary display comes first; a larger second display does not keep the default.
        var withSecond = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.FitDefault(1280, 800,
            [laptop, new DisplayWorkArea(1366, 0, 2560, 1400, 1)]));
        Assert.Equal((35d, 0d, 1280d, 688d), (withSecond.X, withSecond.Y, withSecond.Width, withSecond.Height));

        // At 125 % the same work area is 1092.8 x 582.4 logical pixels, which the window and its frame fill exactly.
        var scaled = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.FitDefault(1280, 800,
            [new DisplayWorkArea(0, 0, 1366, 728, 1.25)]));
        Assert.Equal((0d, 0d), (scaled.X, scaled.Y));
        Assert.Equal(1076.8, scaled.Width, 6);
        Assert.Equal(582.4 - 40, scaled.Height, 6);

        // A 1920 x 1080 screen at 125 % (a 48-pixel taskbar): the content fits, the title bar would not; only the height
        // is fitted.
        var fullHd = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.FitDefault(1280, 800, [new DisplayWorkArea(0, 0, 1920, 1032, 1.25)]));
        Assert.Equal((150d, 0d, 1280d), (fullHd.X, fullHd.Y, fullHd.Width));
        Assert.Equal(785.6, fullHd.Height, 6);

        // Exactly the default's size leaves no room for its frame.
        var exact = Assert.IsType<WindowPlacement>(WindowPlacementPolicy.FitDefault(1280, 800, [new DisplayWorkArea(-1280, 0, 1280, 800, 1)]));
        Assert.Equal((-1280d, 0d, 1264d, 760d), (exact.X, exact.Y, exact.Width, exact.Height));

        // Where the default and its frame fit, or no display is known yet, the window keeps its default size and centring.
        Assert.Null(WindowPlacementPolicy.FitDefault(1280, 800, [new DisplayWorkArea(0, 0, 1920, 1040, 1)]));
        Assert.Null(WindowPlacementPolicy.FitDefault(1280, 800, [new DisplayWorkArea(0, 0, 1440, 860, 1)]));
        Assert.Null(WindowPlacementPolicy.FitDefault(1280, 800, []));
    }

    [AvaloniaFact]
    public async Task Closing_maximized_saves_the_previous_normal_rectangle_and_restores_it()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(width: 900, height: 620);
        MainWindow? reopened = null;
        try
        {
            var work = window.Screens.Primary?.WorkingArea;
            Assert.NotNull(work);
            var original = new PixelPoint(work.Value.X + 80, work.Value.Y + 70);
            const int normalWidth = 930;
            const int normalHeight = 640;
            bool MatchesNormalPlacement(double width, double height, double x, double y) =>
                Math.Abs(width - normalWidth) <= 5 && Math.Abs(height - normalHeight) <= 5 &&
                Math.Abs(x - original.X) <= 2 && Math.Abs(y - original.Y) <= 2;

            window.Position = original;
            window.Width = normalWidth;
            window.Height = normalHeight;
            window.UpdateLayout();
            // Layout can restart the placement timer. Wait for the resized rectangle to be recorded before maximizing.
            await WaitForPlacementAsync(() => window.LastNormalPlacement is { } normal &&
                MatchesNormalPlacement(normal.Width, normal.Height, normal.X, normal.Y),
                "The window did not record its resized normal placement.");
            window.WindowState = WindowState.Maximized;
            window.Close();
            var saved = Assert.IsType<WindowPlacement>(vm.LastPlacement);
            Assert.True(saved.Maximized);
            Assert.InRange(saved.Width, normalWidth - 5, normalWidth + 5);
            Assert.InRange(saved.Height, normalHeight - 5, normalHeight + 5);
            Assert.InRange(saved.X, original.X - 2, original.X + 2);
            Assert.InRange(saved.Y, original.Y - 2, original.Y + 2);

            reopened = new MainWindow(vm, saved);
            reopened.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowStartupLocation.Manual, reopened.WindowStartupLocation);
            Assert.Equal(WindowState.Maximized, reopened.WindowState);
            reopened.WindowState = WindowState.Normal;
            // A window manager may unmaximize a window that opened maximized to a place of its own (GNOME's mutter
            // put it in the work area's corner); it still comes back to its saved normal bounds.
            reopened.Position = new PixelPoint(work.Value.X, work.Value.Y);
            await WaitForPlacementAsync(() => MatchesNormalPlacement(
                reopened.Bounds.Width, reopened.Bounds.Height, reopened.Position.X, reopened.Position.Y),
                "The window did not return to its saved normal placement.");
        }
        finally { AccessibilityTests.Close(services, reopened ?? window, root); }
    }

    private static async Task WaitForPlacementAsync(Func<bool> matches, string failure)
    {
        var wait = Stopwatch.StartNew();
        while (!matches() && wait.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(matches(), failure);
    }

    [AvaloniaFact]
    public void Genuine_high_token_restores_resized_window_without_writing_normal_profile()
    {
        if (!OperatingSystem.IsWindows() || !WindowsTokenAuthority.IsHighIntegrity)
            Assert.Skip("Run in a high-integrity Windows test process.");

        string root = Path.Combine(Path.GetTempPath(), "filecat-administrator-window-" + Guid.NewGuid().ToString("N"));
        string keyName = @"SOFTWARE\FileCat.TransferTests." + Guid.NewGuid().ToString("N");
        var registry = new AdministratorTransferRegistry(keyName);
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        try
        {
            var paths = AppPaths.Resolve("Work", overrideRoot: root);
            var baseline = new Dictionary<string, string>
            {
                [paths.SettingsFile] = """{"SchemaVersion":1,"Theme":"ClassicDark"}""",
                [paths.SettingsFile + ".bak"] = """{"SchemaVersion":1,"Theme":"Light"}""",
                [paths.WorkspaceFile] = """{"SchemaVersion":1,"Window":{"Width":700,"Height":500}}""",
                [paths.WorkspaceFile + ".bak"] = """{"SchemaVersion":1,"Window":{"Width":740,"Height":540}}""",
            };
            foreach (var (path, contents) in baseline) File.WriteAllText(path, contents);

            var services = AppServices.CreateForPathsWithAdministratorRegistry(paths, registry);
            var vm = new MainViewModel(services);
            var state = vm.LoadSavedWorkspace();
            var placement = vm.LoadStartupWindowPlacement(state, reset: false);
            var window = new MainWindow(vm, placement);
            try
            {
                Assert.True(vm.WorkspaceReadOnly);
                Assert.Null(placement);
                vm.Initialize(state);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.Width = 930;
                window.Height = 640;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }
            finally { AccessibilityTests.Close(services, window, Path.Combine(root, "first-window")); }

            var reopened = AppServices.CreateForPathsWithAdministratorRegistry(paths, registry);
            var reopenedVm = new MainViewModel(reopened);
            var reopenedState = reopenedVm.LoadSavedWorkspace();
            var reopenedWindow = new MainWindow(reopenedVm, reopenedVm.LoadStartupWindowPlacement(reopenedState, reset: false));
            try
            {
                reopenedVm.Initialize(reopenedState);
                reopenedWindow.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(WindowStartupLocation.Manual, reopenedWindow.WindowStartupLocation);
                Assert.InRange(reopenedWindow.Bounds.Width, 925, 935);
                Assert.InRange(reopenedWindow.Bounds.Height, 635, 645);
                Assert.Null(reopenedVm.LoadStartupWindowPlacement(reopenedState, reset: true));
            }
            finally { AccessibilityTests.Close(reopened, reopenedWindow, Path.Combine(root, "second-window")); }

            using var other = AppServices.CreateForPathsWithAdministratorRegistry(AppPaths.Resolve("Other", overrideRoot: root), registry);
            var otherVm = new MainViewModel(other);
            Assert.Null(otherVm.LoadStartupWindowPlacement(otherVm.LoadSavedWorkspace(), reset: false));
            foreach (var (path, contents) in baseline) Assert.Equal(contents, File.ReadAllText(path));
        }
        finally
        {
            machine.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            FileCat.Tests.TestCleanup.DeleteTree(root);
        }
    }
}
