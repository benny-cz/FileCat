using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;

namespace FileCat.App.Tests;

public sealed class ExtractToContextTests
{
    [AvaloniaTheory]
    [InlineData("valid.zip")]
    [InlineData("valid.tar")]
    public async Task Archive_menu_defaults_to_its_own_panel_and_cancel_submits_nothing(string name)
    {
        using var f = new UnpackCatalogTests.Fixture(name);
        File.WriteAllText(Path.Join(Path.GetDirectoryName(f.Archive)!, "notes.txt"), "not an archive");
        Directory.CreateDirectory(Path.Join(Path.GetDirectoryName(f.Archive)!, "subdir"));
        await f.Load();
        var archiveMenu = ContextMenuFactory.Build(f.Vm);
        var extract = Assert.Single(archiveMenu.Items.OfType<MenuItem>(), i => i.Header as string == "Extract to…");
        Assert.StartsWith("Extract 1 archive. The destination starts at ", AutomationProperties.GetHelpText(extract));
        extract.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UnpackCatalogTests.Wait(() => f.Button("Extract") is not null);
        f.Window.UpdateLayout();
        var destination = DestinationField(f);
        Assert.Equal(Path.GetDirectoryName(f.Archive), destination.Text);
        Assert.NotEqual(f.TargetTab.Location!.Path, destination.Text);
        await UnpackCatalogTests.Wait(() => destination.SelectionStart == 0 && destination.SelectionEnd == destination.Text!.Length);
        f.Click("Cancel");
        await UnpackCatalogTests.Wait(() => f.Button("Extract") is null);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.False(Directory.Exists(f.Target));

        Assert.True(f.Source.Listing.FocusName("notes.txt"));
        Assert.DoesNotContain(ContextMenuFactory.Build(f.Vm).Items.OfType<MenuItem>(), i => i.Header as string == "Extract to…");
        Assert.True(f.Source.Listing.FocusName("subdir"));
        Assert.DoesNotContain(ContextMenuFactory.Build(f.Vm).Items.OfType<MenuItem>(), i => i.Header as string == "Extract to…");
    }

    [AvaloniaFact]
    public async Task Marked_archive_menu_names_exclusions_but_clicked_nonarchive_is_not_a_target()
    {
        using var f = new UnpackCatalogTests.Fixture("valid.zip");
        File.WriteAllText(Path.Join(Path.GetDirectoryName(f.Archive)!, "notes.txt"), "not an archive");
        await f.Load();
        var listing = f.Source.Listing;
        int archiveStore = listing.FocusedStoreIndex;
        listing.ToggleMark(listing.GetVisibleIndex(archiveStore));
        Assert.True(listing.FocusName("notes.txt"));
        int noteStore = listing.FocusedStoreIndex;
        listing.ToggleMark(listing.GetVisibleIndex(noteStore));
        var captured = f.Vm.CaptureExtractContextSelection(f.Source, archiveStore);
        Assert.NotNull(captured);
        Assert.Single(captured.Archives);
        Assert.Equal(1, captured.ExcludedCount);
        Assert.Null(f.Vm.CaptureExtractContextSelection(f.Source, noteStore));
        var run = f.Vm.ExtractToAsync(captured);
        await UnpackCatalogTests.Wait(() => f.Button("Extract") is not null);
        f.Window.UpdateLayout();
        Assert.Contains("1 marked nonarchive", AutomationProperties.GetName(DestinationField(f)));
        f.Click("Cancel");
        await run;
        Assert.Empty(f.Services.Jobs.Jobs);
    }

    [AvaloniaFact]
    public async Task Extract_to_uses_the_same_reviewed_job_and_refuses_a_replaced_archive()
    {
        using var f = new UnpackCatalogTests.Fixture("valid.zip");
        await f.Load();
        var selection = f.Vm.CaptureExtractContextSelection(f.Source);
        Assert.NotNull(selection);
        var run = f.Vm.ExtractToAsync(selection);
        await UnpackCatalogTests.Wait(() => f.Button("Extract") is not null);
        f.Window.UpdateLayout();
        DestinationField(f).Text = f.Target;
        await UnpackCatalogTests.Wait(() => f.Window.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.Text?.StartsWith("Result:", StringComparison.Ordinal) == true && t.Text.Contains(f.Target, StringComparison.Ordinal)));
        f.Click("Extract");
        await run;
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await UnpackCatalogTests.Wait(() => job.State.IsFinished());
        Assert.Equal(JobKind.Extract, job.Kind);
        Assert.Equal(f.Target, job.Request.Destination!.Path);
        Assert.Equal("owned member bytes", File.ReadAllText(Path.Join(f.Target, "kept.txt")));

        var stale = f.Vm.CaptureExtractContextSelection(f.Source);
        Assert.NotNull(stale);
        var second = f.Vm.ExtractToAsync(stale);
        await UnpackCatalogTests.Wait(() => f.Button("Extract") is not null);
        f.Window.UpdateLayout();
        File.WriteAllText(f.Archive, "changed after the menu opened");
        f.Click("Extract");
        await second;
        Assert.Single(f.Services.Jobs.Jobs);
        Assert.Contains("changed", f.Vm.Notification, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Clicked_archive_is_captured_independently_of_focus_and_a_replaced_destination_is_refused()
    {
        using var f = new UnpackCatalogTests.Fixture("valid.zip");
        File.Copy(f.Archive, Path.Join(Path.GetDirectoryName(f.Archive)!, "other.zip"));
        await f.Load();
        int clickedStore = f.Source.Listing.FocusedStoreIndex;
        Assert.True(f.Source.Listing.FocusName("other.zip"));
        var selection = f.Vm.CaptureExtractContextSelection(f.Source, clickedStore);
        Assert.NotNull(selection);
        Assert.Equal(f.Archive, Assert.Single(selection.Archives).Path);

        Directory.CreateDirectory(f.Target);
        var run = f.Vm.ExtractToAsync(selection);
        await UnpackCatalogTests.Wait(() => f.Button("Extract") is not null);
        f.Window.UpdateLayout();
        DestinationField(f).Text = f.Target;
        await UnpackCatalogTests.Wait(() => f.Window.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.Text?.StartsWith("Result:", StringComparison.Ordinal) == true && t.Text.Contains(f.Target, StringComparison.Ordinal)));
        var review = DestinationPathReview.Capture(f.Target, f.Services.Platform.FileOperations, () => { });
        Assert.Equal(f.Target, review.ExistingAncestor);
        string? before = f.Services.Platform.FileOperations.GetFileIdentity(f.Target);
        Directory.Move(f.Target, f.Target + "-old");
        Directory.CreateDirectory(f.Target);
        string? after = f.Services.Platform.FileOperations.GetFileIdentity(f.Target);
        Assert.NotNull(before);
        Assert.NotEqual(before, after);
        Assert.False(review.Matches(f.Services.Platform.FileOperations, () => { }));
        f.Click("Extract");
        await run;
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Contains("destination changed", f.Vm.Notification, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Immediate_path_edit_and_confirmation_never_use_an_older_destination_review()
    {
        using var f = new UnpackCatalogTests.Fixture("valid.zip");
        await f.Load();
        Directory.CreateDirectory(f.Target);
        var selection = f.Vm.CaptureExtractContextSelection(f.Source);
        Assert.NotNull(selection);
        var run = f.Vm.ExtractToAsync(selection);
        await UnpackCatalogTests.Wait(() => f.Button("Extract") is not null);
        f.Window.UpdateLayout();
        DestinationField(f).Text = f.Target;
        Directory.Move(f.Target, f.Target + "-old");
        Directory.CreateDirectory(f.Target);
        f.Click("Extract");
        await run;
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Contains("destination changed", f.Vm.Notification, StringComparison.OrdinalIgnoreCase);
    }

    private static TextBox DestinationField(UnpackCatalogTests.Fixture f) =>
        f.Window.GetVisualDescendants().OfType<TextBox>().Single(t =>
            (AutomationProperties.GetName(t) ?? string.Empty).StartsWith("Extract ", StringComparison.Ordinal));
}
