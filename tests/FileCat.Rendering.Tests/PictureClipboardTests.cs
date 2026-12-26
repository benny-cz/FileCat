using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Tests;
using SkiaSharp;

namespace FileCat.Rendering.Tests;

public sealed class PictureClipboardTests
{
    [AvaloniaFact]
    public async Task Control_C_copies_the_whole_image_with_alpha_and_it_can_be_pasted_after_the_viewer_closes()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = Path.Combine(Path.GetTempPath(), "filecat-picture-clipboard-" + Guid.NewGuid().ToString("N"));
        using var bitmap = new SKBitmap(320, 180);
        var translucent = new SKColor(255, 0, 0, 128);
        bitmap.Erase(translucent);
        bitmap.SetPixel(319, 179, SKColors.Blue);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root));
            using var source = new MemoryContentSource("photo.png", png.ToArray());
            var viewer = new ViewerWindow(services, source, "photo.png", hex: false);
            viewer.Show();
            var clipboard = Assert.IsAssignableFrom<IClipboard>(viewer.Clipboard);
            try
            {
                for (int attempt = 0; attempt < 250 && viewer.PictureLoad is null; attempt++) await Task.Delay(20, ct);
                await Assert.IsAssignableFrom<Task>(viewer.PictureLoad).WaitAsync(TimeSpan.FromSeconds(15), ct);
                Assert.NotNull(viewer.Picture);
                var view = viewer.GetVisualDescendants().OfType<PictureView>().Single();
                view.SetZoom(8);
                view.Focus();
                await clipboard.SetTextAsync("Previous clipboard contents");
                viewer.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                Assert.Equal("Image copied to the clipboard.", viewer.StatusLine);
                viewer.Close();

                var clipboardImage = Assert.IsAssignableFrom<Bitmap>(await clipboard.TryGetBitmapAsync());
                Assert.Equal(new PixelSize(320, 180), clipboardImage.PixelSize);
                using var output = new MemoryStream();
                clipboardImage.Save(output, PngBitmapEncoderOptions.Default);
                output.Position = 0;
                using var pasted = SKBitmap.Decode(output);
                Assert.Equal(translucent, pasted.GetPixel(0, 0));
                Assert.Equal(SKColors.Blue, pasted.GetPixel(319, 179));
            }
            finally
            {
                if (viewer.IsVisible) viewer.Close();
                await clipboard.ClearAsync();
            }
        }
        finally { TestCleanup.DeleteTree(root); }
    }
}
