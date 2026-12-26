using System.Buffers.Binary;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

public sealed class PictureGridRenderingTests
{
    [AvaloniaFact]
    public async Task Offline_picture_is_listed_without_starting_an_automatic_content_read()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows offline file attributes are required.");
        string root = Path.Combine(Path.GetTempPath(), "filecat-picture-offline", Guid.NewGuid().ToString("N"));
        string folder = Directory.CreateDirectory(Path.Combine(root, "files")).FullName;
        string picture = Path.Combine(folder, "online-only.bmp");
        File.WriteAllBytes(picture, Bmp(35));
        File.SetAttributes(picture, File.GetAttributes(picture) | FileAttributes.Offline);
        var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "state")));
        Window? window = null;
        TabViewModel? tab = null;
        try
        {
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            tab = panel.OpenTab(Location.FileSystem(folder));
            var list = new FileListControl { Tab = tab, PictureMode = true, Width = 640, Height = 420 };
            window = new Window { Width = 640, Height = 420, Content = list };
            window.Show();
            for (int i = 0; i < 100 && tab.Listing.State != ListingState.Complete; i++)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
            }
            using var frame = new RenderTargetBitmap(new PixelSize(640, 420));
            frame.Render(list);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.True(tab.Listing.FindStoreIndex("online-only.bmp") >= 0);
            Assert.Equal(0, list.PictureThumbnailLoadCount);
            Assert.Equal(0, list.PendingPictureThumbnailCount);
        }
        finally
        {
            window?.Close();
            tab?.Dispose();
            services.Dispose();
            try { File.SetAttributes(picture, FileAttributes.Normal); } catch (IOException) { }
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Grid_renders_mixed_items_and_decoded_thumbnails_in_a_bounded_viewport()
    {
        string previous = ThemeManager.RequestedName;
        string root = Path.Combine(Path.GetTempPath(), "filecat-picture-render", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string folder = Directory.CreateDirectory(Path.Combine(root, "files")).FullName;
        var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "state")));
        Window? window = null;
        TabViewModel? tab = null;
        try
        {
            ThemeManager.Apply("ClassicDark");
            File.WriteAllBytes(Path.Combine(folder, "picture-a.bmp"), Bmp(35));
            File.WriteAllBytes(Path.Combine(folder, "picture-b.bmp"), Bmp(180));
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "kept in the grid");
            Directory.CreateDirectory(Path.Combine(folder, "folder"));
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            tab = panel.OpenTab(Location.FileSystem(folder));
            var list = new FileListControl { Tab = tab, PictureMode = true, Width = 640, Height = 420 };
            window = new Window { Width = 640, Height = 420, Content = list };
            window.Show();
            // The first thumbnails wait for the decoding workers to start. Cold, on a busy windows-11-arm runner, that took
            // 2.2, 2.9 and 8.7 s in green runs, and more than the old budget of 300 rounds (9.5 s) once (I676): the wait now
            // allows what the product allows one decode, and a failure says whether decodes failed or were still waiting.
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (waited.Elapsed < PictureDecoder.Timeout + TimeSpan.FromSeconds(10)
                && (tab.Listing.State != ListingState.Complete || list.CachedPictureThumbnailCount < 2))
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                using var warm = new RenderTargetBitmap(new PixelSize(640, 420));
                warm.Render(list);
            }
            Assert.True(list.CachedPictureThumbnailCount == 2,
                $"{list.CachedPictureThumbnailCount} of 2 thumbnails after {waited.Elapsed.TotalSeconds:0.0} s: " +
                $"{list.IconPictureThumbnailCount} kept as icons (failed), {list.PendingPictureThumbnailCount} pending, " +
                $"{list.PictureThumbnailLoadCount} loads started; listing {tab.Listing.State}.");
            Assert.Contains(Enumerable.Range(0, tab.Listing.VisibleCount),
                row => tab.Listing.GetVisible(row).Name == "notes.txt");
            Assert.Contains(Enumerable.Range(0, tab.Listing.VisibleCount),
                row => tab.Listing.GetVisible(row).Name == "folder");
            Assert.InRange(list.VisibleRowCapacity, 1, 24);
            using var target = new RenderTargetBitmap(new PixelSize(640, 420));
            target.Render(list);
            if (Environment.GetEnvironmentVariable("FILECAT_PICTURE_GRID_SHOT") is { Length: > 0 } shot)
                target.Save(shot, PngBitmapEncoderOptions.Default);

            int picture = Enumerable.Range(0, tab.Listing.VisibleCount)
                .Single(row => tab.Listing.GetVisible(row).Name == "picture-a.bmp");
            tab.Listing.SetFocus(picture);
            tab.Listing.SetMark(picture, true);
            long loads = list.PictureThumbnailLoadCount;
            foreach (string theme in new[] { "ClassicDark", "Terminal", "HighContrast", "ClassicDark" })
            foreach (int size in new[] { 9, 24 })
            {
                ThemeManager.Apply(theme);
                list.FontSize = size;
                window.UpdateLayout();
                var pixels = Frames.Render(list, scaling: 1, units: 640);
                var tile = list.VisibleRowBounds(picture);
                Assert.True(tile.Height >= 90);
                int thumbnailPixel = ((int)(tile.Top + 35) * 640 + (int)tile.Center.X) * 4;
                Assert.Equal(new byte[] { 35, 0, 0, 255 }, pixels[thumbnailPixel..(thumbnailPixel + 4)]);
                Assert.Equal(2, list.CachedPictureThumbnailCount);
                Assert.Equal(loads, list.PictureThumbnailLoadCount);
                Assert.Equal(picture, tab.Listing.FocusedIndex);
                Assert.True(tab.Listing.IsVisibleMarked(picture));
            }
        }
        finally
        {
            window?.Close();
            tab?.Dispose();
            services.Dispose();
            ThemeManager.Apply(previous);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Large_picture_grid_keeps_visible_thumbnails_across_redraw_and_unchanged_refresh()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-picture-stable", Guid.NewGuid().ToString("N"));
        string folder = Directory.CreateDirectory(Path.Combine(root, "files")).FullName;
        for (int i = 0; i < 65; i++)
            File.WriteAllBytes(Path.Combine(folder, $"picture-{i:00}.bmp"), Bmp((byte)(20 + i)));
        var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "state")));
        Window? window = null;
        TabViewModel? tab = null;
        try
        {
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            tab = panel.OpenTab(Location.FileSystem(folder));
            var list = new FileListControl { Tab = tab, PictureMode = true, Width = 1900, Height = 950 };
            window = new Window { Width = 1900, Height = 950, Content = list };
            window.Show();
            using var frame = new RenderTargetBitmap(new PixelSize(1900, 950));

            async Task WaitForPictures(long loads, int cached)
            {
                for (int i = 0; i < 2000; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    if (i % 5 == 0) frame.Render(list);
                    if (list.PictureThumbnailLoadCount >= loads && list.CachedPictureThumbnailCount == cached
                        && list.PendingPictureThumbnailCount == 0) return;
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                }
                Assert.Fail($"Only {list.CachedPictureThumbnailCount}/{cached} thumbnails settled; " +
                    $"loads={list.PictureThumbnailLoadCount}, pending={list.PendingPictureThumbnailCount}.");
            }

            await WaitForPictures(65, 65);
            Assert.Equal(65, list.PictureThumbnailLoadCount);
            for (int i = 0; i < 10; i++)
            {
                frame.Render(list);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(65, list.CachedPictureThumbnailCount);
            Assert.Equal(65, list.PictureThumbnailLoadCount);

            async Task RefreshListing()
            {
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnChanged(object? sender, ListingChange change)
                {
                    if ((change & ListingChange.RefreshComplete) != 0) completed.TrySetResult();
                }
                tab.Listing.Changed += OnChanged;
                try
                {
                    tab.Refresh();
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                }
                finally { tab.Listing.Changed -= OnChanged; }
                frame.Render(list);
                Dispatcher.UIThread.RunJobs();
            }

            await RefreshListing();
            Assert.Equal(65, list.CachedPictureThumbnailCount);
            Assert.Equal(65, list.PictureThumbnailLoadCount);

            // New pictures below the viewport should not evict the first screen.
            // Returning to it must not start another decoder for unchanged files.
            for (int i = 65; i < 85; i++)
                File.WriteAllBytes(Path.Combine(folder, $"picture-{i:00}.bmp"), Bmp((byte)(20 + i)));
            await RefreshListing();
            list.ScrollToTopRow(int.MaxValue);
            frame.Render(list);
            await WaitForPictures(85, 85);
            list.ScrollToTopRow(0);
            frame.Render(list);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.Equal(85, list.CachedPictureThumbnailCount);
            Assert.Equal(85, list.PictureThumbnailLoadCount);

            string changed = Path.Combine(folder, "picture-00.bmp");
            File.WriteAllBytes(changed, Bmp(230));
            File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(1));
            await RefreshListing();
            for (int i = 0; i < 200 && (list.PictureThumbnailLoadCount < 86 || list.PendingPictureThumbnailCount > 0); i++)
            {
                frame.Render(list);
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            Assert.Equal(86, list.PictureThumbnailLoadCount);
        }
        finally
        {
            window?.Close();
            tab?.Dispose();
            services.Dispose();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static byte[] Bmp(byte blue)
    {
        var bytes = new byte[58];
        bytes[0] = (byte)'B'; bytes[1] = (byte)'M';
        foreach (var (at, value) in new[] { (2, bytes.Length), (10, 54), (14, 40), (18, 1), (22, -1) })
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), value);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(28), 32);
        bytes[54] = blue; bytes[57] = 255;
        return bytes;
    }
}
