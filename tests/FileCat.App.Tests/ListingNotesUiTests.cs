using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;
using ResourceProvider = FileCat.Core.Resources.ResourceProvider;

namespace FileCat.App.Tests;

public sealed class ListingNotesUiTests
{
    [AvaloniaFact]
    public async Task The_banner_shows_the_last_issue_when_there_is_one_and_the_notes_otherwise()
    {
        using var f = await Fixture.Open();
        var provider = new NotesProvider();
        f.Services.Providers.Register(provider);
        var tab = f.Vm.ActiveTab!;
        await Navigate(tab, new(provider.Scheme, "notes"));
        Assert.Equal("first second", tab.Banner);
        await Navigate(tab, new(provider.Scheme, "issue"));
        Assert.Equal("last issue", tab.Banner);
        await Navigate(tab, new(provider.Scheme, "none"));
        Assert.Null(tab.Banner);
        await Navigate(tab, new(provider.Scheme, "notes"));
        await Navigate(tab, new(provider.Scheme, "none"));
        Assert.Null(tab.Banner);
    }

    [AvaloniaFact]
    public async Task Completed_listings_expose_bounded_notes_on_the_list_automation_peer()
    {
        using var f = await Fixture.Open();
        var provider = new NotesProvider();
        f.Services.Providers.Register(provider);
        var tab = f.Vm.ActiveTab!;
        foreach (string path in new[] { "short", "empty" })
        {
            await Navigate(tab, new(provider.Scheme, path));
            var list = ListOf(f, tab);
            var peer = Assert.IsType<FileListAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(list));
            foreach (string text in new[] { peer.GetItemStatus()!, peer.GetHelpText()! })
            {
                Assert.Contains(path == "empty" ? "Empty location." : "1 item.", text);
                Assert.Contains("Note one. Note two. Note three. Note four.", text);
                Assert.DoesNotContain("Note five.", text);
                Assert.Contains("There are 2 more listing notes.", text);
            }
            if (path != "empty") Assert.DoesNotContain("Note one.", list.DescribeItem(0));
        }
        await Navigate(tab, new(provider.Scheme, "long"));
        var bounded = ListOf(f, tab).DescribeListingState();
        const string status = "1 visible row, 1 item.";
        Assert.StartsWith(status, bounded);
        Assert.InRange(bounded.Length - status.Length, 1, 1024);
        Assert.Contains(CabUiText.Text("CAB-N-10", 1), bounded);
        Assert.DoesNotContain("second long note", bounded);
        Assert.Contains("second long note", tab.Banner);
        // The banner keeps the full text but escapes each note like a name (E-07): no raw bidi override or line feed.
        await Navigate(tab, new(provider.Scheme, "hidden"));
        Assert.Equal("Note x\\u202Eyz. Line break.", tab.Banner);
        await Navigate(tab, new(provider.Scheme, "none"));
        Assert.DoesNotContain("listing notes", ListOf(f, tab).DescribeListingState());
        Assert.Null(tab.Banner);
    }

    [AvaloniaFact]
    public async Task The_Details_column_can_be_chosen_for_any_panel_and_is_in_no_default_set()
    {
        var choices = ColumnProfileSet.Choices;
        int at = choices.ToList().FindIndex(c => c.Key == "attr");
        Assert.Equal(new ColumnChoice("details", choices[at + 1].TitleText, false, 180), choices[at + 1]);
        Assert.Equal("Details", choices[at + 1].Title);
        var details = Assert.IsType<ColumnSpec>(ColumnProfileSet.Create("details", 180));
        Assert.Equal(ColumnField.Details, details.Field);
        Assert.Equal("details", ColumnProfileSet.KeyOf(details));
        Assert.All(new ColumnProfileSet(null).Profiles, profile => Assert.DoesNotContain(profile.Columns, col => col.Field == ColumnField.Details));
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var tab = f.Vm.ActiveTab!;
        var cabinet = CopyFixture(f, "Mszip");
        await Navigate(tab, cabinet);
        int index = tab.Listing.FindStoreIndex("text.txt");
        Assert.True(index >= 0);
        Assert.Equal("MSZIP · CAB folder 1 of 2 · archive", tab.GetDetailsText(tab.Listing.Store[index]));
    }

    internal static FileListControl ListOf(Fixture f, TabViewModel tab) =>
        Assert.Single(f.Window.GetVisualDescendants().OfType<FileListControl>(), control => control.Tab == tab);

    internal static async Task Navigate(TabViewModel tab, Location destination)
    {
        tab.Navigate(destination);
        try { await Wait(() => tab.Location == destination && tab.Listing.State == ListingState.Complete); }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Listing state {tab.Listing.State}. {tab.Listing.Error} {tab.Banner}");
        }
    }

    internal static async Task Wait(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    internal static Location CopyFixture(Fixture f, string name)
    {
        string source = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives",
            $"FileCat.Cab.{name}.cab");
        string target = Path.Combine(f.Files, name + ".cab");
        File.Copy(source, target);
        return ArchiveProvider.ForFile(target);
    }

    private sealed class NotesProvider : ResourceProvider
    {
        public override string Scheme => "test-listing-notes";
        public override string GetDisplayPath(Location location) => location.Path;
        public override Location? GetParent(Location location) => null;
        public override Location? GetChildLocation(Location parent, in EntryData entry) => null;
        public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;

        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
        {
            if (location.Path != "empty") sink.AddBatch([new EntryData("member.txt", EntryKind.File, 1)]);
            if (location.Path is "notes" or "issue")
            {
                sink.ReportNote(LocalizedText.Rendered("first"));
                sink.ReportNote(LocalizedText.Rendered("second"));
            }
            if (location.Path is "short" or "empty")
                foreach (string word in new[] { "one", "two", "three", "four", "five", "six" }) sink.ReportNote(LocalizedText.Rendered($"Note {word}."));
            if (location.Path == "issue")
            {
                sink.ReportIssue(LocalizedText.Rendered("first issue"));
                sink.ReportIssue(LocalizedText.Rendered("last issue"));
            }
            if (location.Path == "hidden")
            {
                sink.ReportNote(LocalizedText.Foreign("Note x\u202Eyz."));
                sink.ReportNote(LocalizedText.Foreign("Line\nbreak."));
            }
            if (location.Path == "long")
            {
                sink.ReportNote(LocalizedText.Rendered(new string('a', 900)));
                sink.ReportNote(LocalizedText.Rendered("second long note " + new string('b', 150)));
            }
            return Task.CompletedTask;
        }
    }
}

public sealed partial class CabBrowsingUiTests
{
    [AvaloniaFact]
    public async Task Notes_show_in_the_banner_and_leave_the_listing_complete()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var cabinet = ListingNotesUiTests.CopyFixture(f, "Names1252");
        var tab = f.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, cabinet);
        string note = CabUiText.Text("CAB-N-03");
        Assert.Empty(tab.Listing.Issues);
        Assert.False(tab.Listing.IsPartial);
        Assert.Equal(note, tab.Banner);
        var list = ListingNotesUiTests.ListOf(f, tab);
        Assert.Contains(note, list.DescribeListingState());
        Assert.True(tab.Listing.FocusName("café.txt"));
        Assert.DoesNotContain(note, list.DescribeItem(tab.Listing.FocusedStoreIndex));
        await ListingNotesUiTests.Navigate(tab, Location.FileSystem(f.Files));
        Assert.DoesNotContain(note, list.DescribeListingState());
        Assert.Null(tab.Banner);
    }

    [AvaloniaFact]
    public async Task F3_on_a_member_shows_its_text()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var cabinet = ListingNotesUiTests.CopyFixture(f, "Lzx18");
        var tab = f.Vm.ActiveTab!;
        var existing = ViewerWindow.OpenWindows.ToHashSet();
        try
        {
            await ListingNotesUiTests.Navigate(tab, cabinet);
            Assert.True(tab.Listing.FocusName("text.txt"));
            await f.Vm.ExecuteAsync(CommandIds.View);
            await ListingNotesUiTests.Wait(() => ViewerWindow.OpenWindows.Any(view => !existing.Contains(view) && view.ReadyForRefresh));
            Assert.Contains("text.txt", Assert.Single(ViewerWindow.OpenWindows, view => !existing.Contains(view)).Title);
        }
        finally
        {
            foreach (var view in ViewerWindow.OpenWindows.Where(view => !existing.Contains(view)).ToArray()) view.Close();
        }
    }
}

public sealed class FindTooltipTests
{
    [AvaloniaFact]
    public async Task The_inside_archives_tooltip_names_CAB()
    {
        using var f = await Fixture.Open();
        var find = FindWindow.Open(f.Vm, f.Files, null);
        try
        {
            var box = Assert.Single(find.GetVisualDescendants().OfType<CheckBox>(), control => control.Content as string == "Inside archives");
            Assert.Equal(CabUiText.Text("CAB-F-01"), ToolTip.GetTip(box));
        }
        finally { find.Close(); }
    }
}
