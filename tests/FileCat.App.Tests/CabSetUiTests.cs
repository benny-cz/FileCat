using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class CabSetUiTests
{
    private static string Part(int part) => $"FileCat.CabSet.Mszip.{part}.cab";

    [AvaloniaFact]
    public async Task Unpack_of_a_selection_that_holds_a_whole_set_extracts_each_file_once()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var selection = Enumerable.Range(1, 4).Select(Part).ToArray();
        await CopyAndSelect(f, selection);
        string output = await Unpack(f);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        Assert.Equal(JobKind.Extract, job.Kind);
        Assert.Equal(Path.Combine(f.Files, Part(1)), job.Request.Sources[0].Parent.Container?.Path);
        await ListingNotesUiTests.Wait(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(10, Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Count());
        Assert.Equal(10, job.Request.Sources.Count);
        Assert.All(f.Vm.RecentNotifications.Where(n => n.Message == LaterNote()), notice => Assert.False(notice.IsError));
        Assert.Contains(f.Vm.RecentNotifications, notice => notice.Message == LaterNote());
    }

    [AvaloniaFact]
    public async Task Unpack_of_a_later_cabinet_shows_its_note_and_extracts_nothing()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        await CopyAndSelect(f, [Part(3)]);
        string output = await Unpack(f);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.False(Directory.Exists(output));
        Assert.Equal(LaterNote(), f.Vm.Notification);
        Assert.True(f.Vm.NotificationIsInfo);
    }

    private static string LaterNote() => CabUiText.Text("CAB-N-08").Replace("{name}", Part(1), StringComparison.Ordinal);

    private static async Task CopyAndSelect(Fixture f, string[] selection)
    {
        string archives = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        foreach (int part in Enumerable.Range(1, 4))
            File.Copy(Path.Combine(archives, Part(part)), Path.Combine(f.Files, Part(part)));
        var tab = f.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => selection.All(name => tab.Listing.FindStoreIndex(name) >= 0));
        Assert.Equal(Location.FileSystem(f.Files), tab.Location);
        tab.Listing.MarkNames(selection, true);
    }

    private static async Task<string> Unpack(Fixture f)
    {
        string output = Path.Combine(f.Root, "cab-output");
        var run = f.Vm.ExecuteAsync(CommandIds.Unpack);
        await ListingNotesUiTests.Wait(() => f.Button("Unpack") is not null);
        f.Window.UpdateLayout();
        Assert.Single(f.Window.GetVisualDescendants().OfType<TextBox>(),
            control => AutomationProperties.GetName(control)?.StartsWith("Unpack ", StringComparison.Ordinal) == true).Text = output;
        Assert.Single(f.Window.GetVisualDescendants().OfType<CheckBox>(),
            control => (control.Content as string)?.StartsWith("Separate folder", StringComparison.Ordinal) == true).IsChecked = false;
        f.Click("Unpack");
        await f.Complete(run);
        return output;
    }
}
