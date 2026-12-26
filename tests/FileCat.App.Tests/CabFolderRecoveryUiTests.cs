using System.IO.Compression;
using Avalonia.Headless.XUnit;
using FileCat.Core.Archives;
using FileCat.Core.Listing;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;

namespace FileCat.App.Tests;

public sealed class CabFolderRecoveryUiTests
{
    [AvaloniaFact]
    public async Task Refresh_of_a_vanished_cabinet_folder_opens_the_nearest_confirmed_parent()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = Path.Combine(f.Files, "folders.cab");
        File.WriteAllBytes(path, new CabTestBuilder().AddFolder(0)
            .AddFile("parent/gone/deeper/old.txt", 0, 0, 0).Build());
        var root = FileCat.Archives.ArchiveProvider.ForFile(path, FileCat.Archives.ArchiveKind.Cab);
        var tab = f.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, root.WithPath("parent/gone/deeper"));
        f.Services.Archives.Release(path);
        File.WriteAllBytes(path, new CabTestBuilder().AddFolder(0).AddFile("parent/new.txt", 0, 0, 0).Build());
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Location == root.WithPath("parent") &&
            tab.Listing.State == ListingState.Complete);
        Assert.Contains("no longer in this archive", tab.Banner, StringComparison.Ordinal);
        Assert.True(tab.Listing.FindStoreIndex("new.txt") >= 0);
    }

    [AvaloniaFact]
    public async Task Refresh_of_a_vanished_zip_folder_opens_the_nearest_confirmed_parent()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = Path.Combine(f.Files, "folders.zip");
        WriteZip(path, "parent/gone/deeper/old.txt");
        var root = ZipProvider.ForFile(path);
        var tab = f.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, root.WithPath("parent/gone/deeper"));
        f.Services.Zip.Release(path);
        WriteZip(path, "parent/new.txt");
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Location == root.WithPath("parent") &&
            tab.Listing.State == ListingState.Complete);
        Assert.Contains("no longer in this archive", tab.Banner, StringComparison.Ordinal);
        Assert.True(tab.Listing.FindStoreIndex("new.txt") >= 0);
    }

    private static void WriteZip(string path, string member)
    {
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        using var content = zip.CreateEntry(member).Open();
        content.WriteByte(1);
    }
}
