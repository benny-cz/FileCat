using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Listing;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

// L-06: the desktop's Disk usage command has a default chord, Alt+Shift+D, as the terminal has D.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task AltShiftDOpensDiskUsageForTheActivePanelFolder()
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        string source = Directory.CreateDirectory(Path.Combine(profile.Root, "source")).FullName;
        // The setup form, so the chord's effect is read from its location rather than from a scan.
        AlwaysShowAnalysisOptions(profile.Services);
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        main.Show();
        try
        {
            var tab = vm.ActiveTab!;
            tab.Navigate(Location.FileSystem(source));
            await Until(() => tab.Listing.State == ListingState.Complete);
            Frame(main);
            Assert.Null(profile.Services.DiskSpace.Window);
            main.KeyPress(Key.D, RawInputModifiers.Alt | RawInputModifiers.Shift, PhysicalKey.D, "D");
            main.KeyRelease(Key.D, RawInputModifiers.Alt | RawInputModifiers.Shift, PhysicalKey.D, "D");
            await Until(() => profile.Services.DiskSpace.Window is { IsVisible: true });
            Assert.Equal(new[] { source }, DiskSpaceEntryRoots(profile.Services.DiskSpace.Window!));
        }
        finally { await CloseDiskSpaceEntryAsync(profile.Services, vm, main); }
    }
}
