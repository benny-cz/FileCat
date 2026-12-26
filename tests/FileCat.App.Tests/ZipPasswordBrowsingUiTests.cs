using Avalonia.Headless.XUnit;
using FileCat.Core.Archives;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// A password-protected ZIP in the app (7-Zip's ZipCrypto archive with data descriptors, as in the Core tests): its names
/// list without the password, under a note; Reread asks, a wrong password asks again, the right one opens the protected
/// members, Cancel keeps the names, and leaving the archive forgets the password.
/// </summary>
public sealed class ZipPasswordBrowsingUiTests
{
    private const string Password = "filecat-test";
    private static readonly byte[] Hello = "Hello from a password-protected ZIP.\n"u8.ToArray();

    [AvaloniaFact]
    public async Task Reread_unlocks_a_protected_zip_and_leaving_it_forgets_the_password()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var root = Copy(f);
        var tab = f.Vm.ActiveTab!;
        tab.Navigate(root);
        await Wait(() => tab.Location == root && tab.Listing.State == ListingState.Complete);
        // Entering asks nothing: the names are listed, and the note says how to open the protected members.
        Assert.Null(f.Button("Unlock"));
        Assert.Equal(ZipProvider.PasswordNote, tab.Banner);
        Assert.True(f.Services.Zip.NeedsPassword(root));

        tab.Refresh();
        await Wait(() => f.Button("Unlock") is not null);
        Assert.Contains("protected members", f.Text());
        var wrong = f.Input("Existing archive password");
        Assert.Equal('•', wrong.PasswordChar);
        wrong.Text = "filecat-wrong";
        f.Click("Unlock");
        await Wait(() => f.Button("Unlock") is not null && f.FindInput("Existing archive password") is { } next && !ReferenceEquals(wrong, next));
        Assert.Contains("Try again", f.Text());
        f.Input("Existing archive password").Text = Password;
        f.Click("Unlock");
        // The unlocked listing replaces the one under the note, and the note goes (the earlier listing stays complete until then).
        await Wait(() => !f.Vm.Dialogs.IsOpen && !f.Services.Zip.NeedsPassword(root) && tab.Listing.State == ListingState.Complete && tab.Banner is null);
        Assert.Equal(root, tab.Location);
        var entry = Enumerable.Range(0, tab.Listing.Store.Count).Select(i => tab.Listing.Store[i]).Single(e => e.Name == "hello.txt");
        Assert.True(entry.Has(EntryFlags.Protected));
        using (var content = f.Services.Zip.OpenContent(f.Services.Zip.GetItemRef(tab.Location!, entry))!)
        {
            byte[] actual = new byte[Hello.Length];
            Assert.Equal(actual.Length, content.Read(0, actual));
            Assert.Equal(Hello, actual);
        }

        // Leaving the archive lets go of the password; coming back lists the names again, and Cancel keeps them.
        tab.Navigate(Location.FileSystem(f.Files));
        await Wait(() => tab.Location == Location.FileSystem(f.Files) && tab.Listing.State == ListingState.Complete);
        Assert.True(f.Services.Zip.NeedsPassword(root));
        tab.Navigate(root);
        await Wait(() => tab.Location == root && tab.Listing.State == ListingState.Complete);
        tab.Refresh();
        await Wait(() => f.Button("Unlock") is not null);
        f.Click("Cancel");
        await Wait(() => !f.Vm.Dialogs.IsOpen && tab.Banner?.StartsWith("Opening", StringComparison.Ordinal) != true);
        Assert.Equal(root, tab.Location);
        Assert.True(f.Services.Zip.NeedsPassword(root));
    }

    [AvaloniaFact]
    public async Task A_restored_tab_rereads_a_protected_zip_without_asking()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var root = Copy(f);
        var tab = f.Vm.ActiveTab!;
        tab.Navigate(root);
        await Wait(() => tab.Location == root && tab.Listing.State == ListingState.Complete);
        f.Vm.QuietConnect = true;
        tab.Refresh();
        await Wait(() => tab.Banner?.StartsWith("Opening", StringComparison.Ordinal) != true && tab.Listing.State == ListingState.Complete);
        Assert.Null(f.Button("Unlock"));
        Assert.True(f.Services.Zip.NeedsPassword(root));
        f.Vm.QuietConnect = false;
        tab.Refresh();
        await Wait(() => f.Button("Unlock") is not null);
        f.Click("Cancel");
        await Wait(() => !f.Vm.Dialogs.IsOpen);
    }

    private static async Task Wait(Func<bool> ready)
    {
        for (int i = 0; i < 500 && !ready(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(ready());
    }

    private static Location Copy(Fixture f)
    {
        string path = Path.Combine(f.Root, "protected.zip");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "FileCat.ZipPassword.ZipCrypto.Stream.zip"), path);
        return ZipProvider.ForFile(path);
    }
}
