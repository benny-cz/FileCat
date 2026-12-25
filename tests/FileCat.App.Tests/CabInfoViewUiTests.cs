using System.IO.Compression;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;

namespace FileCat.App.Tests;

public sealed class CabInfoViewUiTests
{
    [AvaloniaTheory]
    [InlineData("x.cab", true)]
    [InlineData("x.bin", true)]
    [InlineData("x.txt", false)]
    public async Task F3_on_a_cabinet_file_opens_the_Info_view_by_itself(string name, bool cabinet)
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string archives = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        string path = Path.Combine(f.Files, name);
        if (cabinet) File.Copy(Path.Combine(archives, "FileCat.Cab.Mszip.cab"), path);
        else File.WriteAllText(path, "plain text");
        var tab = f.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FindStoreIndex(name) >= 0);
        await View(f, name, viewer =>
        {
            Assert.Equal(cabinet, Assert.Single(viewer.GetVisualDescendants().OfType<ToggleButton>(), b => b.Content as string == "Info").IsChecked);
            if (cabinet)
            {
                Assert.StartsWith("Microsoft cabinet (CAB), version 1.3", viewer.InfoText);
                Assert.Contains("CAB folders", viewer.InfoText);
                Assert.Contains("Signature", viewer.InfoText);
                // A local Windows verifier may report a catalog result or an unavailable check.
                if (OperatingSystem.IsWindows())
                    Assert.Contains("no signature", viewer.InfoText, StringComparison.OrdinalIgnoreCase);
            }
        });
    }

    [AvaloniaFact]
    public async Task The_Info_view_of_a_nested_cabinet_has_the_signature_section()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = Path.Combine(f.Files, "outer.zip");
        byte[] bytes = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Sign(CabSignedFixture.Build).Build();
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var data = zip.CreateEntry("nested.cab").Open())
            data.Write(bytes);
        await ListingNotesUiTests.Navigate(f.Vm.ActiveTab!, ZipProvider.ForFile(path));
        await View(f, "nested.cab", viewer =>
        {
            Assert.Contains("Signature", viewer.InfoText);
            Assert.Contains(CabUiText.Text(OperatingSystem.IsWindows() ? "CAB-S-33" : "CAB-S-30"), viewer.InfoText);
            Assert.Contains(CabUiText.Text("CAB-S-20"), viewer.InfoText);
        });
    }

    [AvaloniaFact]
    public async Task The_member_details_are_read_out_with_the_row()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var tab = f.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, ListingNotesUiTests.CopyFixture(f, "Mszip")); // M:Mszip
        var list = ListingNotesUiTests.ListOf(f, tab);
        // CAB-D-10 with the method of text.txt's CAB folder, its number of the two, and its attribute.
        string details = CabUiText.Text("CAB-D-10").Replace("{method}", "MSZIP", StringComparison.Ordinal)
            .Replace("{n}", "1", StringComparison.Ordinal).Replace("{count}", "2", StringComparison.Ordinal)
            .Replace("{attributes}", "archive", StringComparison.Ordinal);
        int index = tab.Listing.FindStoreIndex("text.txt");
        Assert.True(index >= 0);
        Assert.Equal(details, tab.GetDetailsText(tab.Listing.Store[index]));
        string spoken = list.DescribeItem(index);
        Assert.StartsWith("text.txt, ", spoken, StringComparison.Ordinal);
        Assert.Contains(", " + details + ", ", spoken, StringComparison.Ordinal);
        // The row's own description, which follows its accessible name, carries it too.
        Assert.Contains(", " + details + ", ", list.DescribeItem(index, includeName: false), StringComparison.Ordinal);
    }

    private static async Task View(Fixture f, string name, Action<ViewerWindow> check)
    {
        Assert.True(f.Vm.ActiveTab!.Listing.FocusName(name));
        var before = ViewerWindow.OpenWindows.ToHashSet();
        try
        {
            await f.Vm.ExecuteAsync(CommandIds.View);
            await ListingNotesUiTests.Wait(() => ViewerWindow.OpenWindows.Any(w => !before.Contains(w) && w.ReadyForRefresh));
            check(Assert.Single(ViewerWindow.OpenWindows, w => !before.Contains(w)));
        }
        finally
        {
            foreach (var viewer in ViewerWindow.OpenWindows.Where(w => !before.Contains(w)).ToArray()) viewer.Close();
        }
    }
}
