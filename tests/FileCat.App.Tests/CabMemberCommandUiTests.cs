using System.IO.Compression;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// TESTS.md §5.6, <c>CabMemberCommandUiTests</c> (WP-W8): the member commands inside a listed cabinet, with the recording
/// backend composed for Cab (<see cref="CabRecordingBackend"/>), so that a cabinet is a write target here.
/// </summary>
public sealed class CabMemberCommandUiTests
{
    [AvaloniaFact]
    public async Task F7_inside_a_cabinet_is_unavailable_and_says_why()
    {
        var backend = new CabRecordingBackend(runJobs: false);
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var tab = f.Vm.ActiveTab!;
        await List(f, tab, CabFixtures.B1().Build(), "b1.cab", "s");
        Assert.True(tab.Listing.FocusName("one.txt"));
        await CabUi.Wait(() => tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).ArchiveRevision is not null);
        string reason = CabUiText.Text("CAB-OP-08");
        // The cabinet is a write target here: the other change commands are available.
        Assert.True(f.Vm.GetAvailability(CommandIds.Delete).Enabled);
        Assert.True(f.Vm.GetAvailability(CommandIds.Rename).Enabled);
        var availability = f.Vm.GetAvailability(CommandIds.MakeDirectory);
        Assert.False(availability.Enabled);
        Assert.Equal(reason, availability.Reason);

        // The key bar: F7's tip, which is also its button's tooltip and help text.
        string title = f.Services.Commands.Get(CommandIds.MakeDirectory)!.Title;
        string tip = "F7: " + title + "\n" + "Unavailable here: " + reason;
        await CabUi.Wait(() => f.Vm.KeyBar[6].Tip == tip, () => "Key bar tip: " + f.Vm.KeyBar[6].Tip);
        Assert.False(f.Vm.KeyBar[6].IsEnabled);
        f.Window.UpdateLayout();
        var key = f.Window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Classes.Contains("fkey") && button.Tag as string == CommandIds.MakeDirectory);
        Assert.False(key.IsEnabled);
        Assert.Equal(tip, ToolTip.GetTip(key));
        Assert.Equal(tip, AutomationProperties.GetHelpText(key));

        // The menu item: its tooltip, shown while it is disabled, and its help text.
        var menu = f.Window.FindControl<Menu>("MainMenu")!;
        var item = menu.Items.OfType<MenuItem>().Select(top =>
        {
            top.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            var found = Commands(top).FirstOrDefault(value => value.Tag as string == CommandIds.MakeDirectory);
            if (found is null) { top.IsSubMenuOpen = false; Dispatcher.UIThread.RunJobs(); }
            return found;
        }).First(value => value is not null)!;
        Assert.False(item.IsEnabled);
        Assert.Equal(reason, ToolTip.GetTip(item));
        Assert.True(ToolTip.GetShowOnDisabled(item));
        Assert.Equal(reason, AutomationProperties.GetHelpText(item));

        // F7 itself says why and asks nothing.
        await f.Vm.ExecuteAsync(CommandIds.MakeDirectory);
        Assert.Equal(reason, f.Vm.Notification);
        Assert.False(f.Vm.Dialogs.IsOpen);
        Assert.Empty(f.Services.Jobs.Jobs);

        static IEnumerable<MenuItem> Commands(MenuItem parent) => parent.Items.OfType<MenuItem>()
            .Where(value => value.Tag is string).Concat(parent.Items.OfType<MenuItem>().SelectMany(Commands));
    }

    [AvaloniaFact]
    public async Task F5_F6_F2_F8_inside_a_cabinet_reach_the_backend_with_the_Preserve_profile()
    {
        var backend = new CabRecordingBackend(runJobs: false);
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var source = f.Vm.Workspace.Panels[0].ActiveTab!;
        var target = f.Vm.Workspace.Panels[1].ActiveTab!;
        byte[] original = CabFixtures.B1().Build();
        var cabinet = await List(f, target, original, "b1.cab");
        File.WriteAllText(Path.Combine(f.Files, "copied.txt"), "copied");
        File.WriteAllText(Path.Combine(f.Files, "moved.txt"), "moved");

        // F5 and F6 of a file into the cabinet listed in the other panel.
        foreach (var (command, verb, name) in new[] { (CommandIds.Copy, "Copy", "copied.txt"), (CommandIds.Move, "Move", "moved.txt") })
        {
            await Focus(f, source, name);
            var transfer = f.Vm.ExecuteAsync(command);
            await CabUi.Wait(() => f.Button(verb)?.IsEffectivelyEnabled == true, () => CabUi.Screen(f));
            f.Click(verb);
            await f.Complete(transfer);
            await Finished(f);
        }

        // F2 of a member (one file: no question of its own) and F8 of another, inside the cabinet.
        f.Vm.Workspace.Activate(target.Panel);
        await ListingNotesUiTests.Navigate(target, cabinet.WithPath("s"));
        await Member(target, "one.txt");
        var rename = f.Vm.ExecuteAsync(CommandIds.Rename);
        TextBox? Editor() => f.Window.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(box => AutomationProperties.GetName(box) == "Rename selected item" && box.IsEffectivelyVisible);
        await CabUi.Wait(() => Editor() is not null, () => CabUi.Screen(f));
        Editor()!.Text = "renamed.txt";
        Editor()!.Focus();
        CabUi.Press(f, Key.Enter, PhysicalKey.Enter);
        await f.Complete(rename);
        await Finished(f);
        await Member(target, "two.txt");
        var delete = f.Vm.ExecuteAsync(CommandIds.Delete);
        await CabUi.Wait(() => f.Button("Remove") is not null, () => CabUi.Screen(f));
        f.Click("Remove");
        await f.Complete(delete);
        await Finished(f);

        var plans = backend.Plans;
        Assert.Equal(new[] { ArchiveChangeKind.AddFile, ArchiveChangeKind.AddFile, ArchiveChangeKind.Rename, ArchiveChangeKind.Delete },
            plans.Select(plan => Assert.Single(plan.Changes).Kind));
        Assert.Equal(new[] { false, true, false, false }, plans.Select(plan => plan.MoveSources));
        Assert.All(plans, plan => Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), plan.Profile));
        Assert.All(f.Services.Jobs.Jobs, job => Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), job.Request.Archive!.Profile));
        Assert.Equal(4, f.Services.Jobs.Jobs.Count);
        Assert.Equal(original, File.ReadAllBytes(cabinet.Container!.Path)); // The recording backend changes nothing.
    }

    [AvaloniaFact]
    public async Task A_read_only_cabinet_gives_its_reason_on_every_change_command()
    {
        var backend = new CabRecordingBackend(runJobs: false);
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var source = f.Vm.Workspace.Panels[0].ActiveTab!;
        var target = f.Vm.Workspace.Panels[1].ActiveTab!;
        File.WriteAllText(Path.Combine(f.Files, "new.txt"), "new content");

        // M:SetMszip, listed through its first cabinet: CAB-RO-01.
        string archives = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        string[] set = Directory.GetFiles(archives, "FileCat.CabSet.Mszip.*.cab").Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(set);
        foreach (string part in set) File.Copy(part, Path.Combine(f.Files, Path.GetFileName(part)));
        await Refused(Path.Combine(f.Files, Path.GetFileName(set[0])), "CAB-RO-01");

        // A cabinet with only Quantum data, which FileCat does not read: CAB-RO-18 with the same CAB-RO-NEXT ("any files
        // FileCat can read").
        byte[] quantum = new CabTestBuilder().AddFolder(0x0a72, CabTestBuilder.Block.Raw([0], 1))
            .AddFile("q.bin", 0, 0, 1).Build();
        string quantumPath = Path.Combine(f.Files, "quantum.cab");
        File.WriteAllBytes(quantumPath, quantum);
        await Refused(quantumPath, "CAB-RO-18");
        Assert.Equal(0, backend.Assessments);
        Assert.Empty(f.Services.Jobs.Jobs);

        async Task Refused(string path, string id)
        {
            string reason = CabUiText.Refusal(id);
            byte[] before = File.ReadAllBytes(path);
            var cabinet = ArchiveProvider.ForFile(path, ArchiveKind.Cab);
            await ListingNotesUiTests.Navigate(target, cabinet);
            // F5 into it: the destination is refused with the reason.
            await Focus(f, source, "new.txt");
            var transfer = f.Vm.ExecuteAsync(CommandIds.Copy);
            TextBlock? Error() => f.Window.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(value => AutomationProperties.GetAutomationId(value) == "Destination validation error" && value.IsEffectivelyVisible);
            await CabUi.Wait(() => Error() is not null, () => CabUi.Screen(f));
            Assert.Equal("Destination: " + reason, Error()!.Text);
            Assert.False(f.Button("Copy")?.IsEffectivelyEnabled == true);
            f.Click("Cancel");
            await f.Complete(transfer);
            // F8 and F2 on one of its files.
            f.Vm.Workspace.Activate(target.Panel);
            await CabUi.Wait(() => target.Listing.State == ListingState.Complete && !target.Listing.IsRefreshing);
            string file = Enumerable.Range(0, target.Listing.VisibleCount).Select(target.Listing.GetVisible)
                .First(row => row.Kind == EntryKind.File).Name;
            Assert.True(target.Listing.FocusName(file));
            foreach (string command in new[] { CommandIds.Delete, CommandIds.Rename })
            {
                var availability = f.Vm.GetAvailability(command);
                Assert.False(availability.Enabled);
                Assert.Equal(reason, availability.Reason);
                await f.Vm.ExecuteAsync(command);
                Assert.Equal(reason, f.Vm.Notification);
                Assert.False(f.Vm.Dialogs.IsOpen);
            }
            Assert.Equal(before, File.ReadAllBytes(path));
        }
    }

    [AvaloniaFact]
    public async Task A_refused_command_shows_the_attached_text()
    {
        // A cabinet whose header is sound but whose CAB folder holds 10 bytes that belong to no file (R:ro16b, a finding
        // of the block walk): listed and offered as a target, it is refused by the review, which attaches CAB-RO-16.
        byte[] plain = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8, .. new byte[10]];
        byte[] unowned = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(plain[..32768]), CabTestBuilder.Block.Stored(plain[32768..]))
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5).Build();
        using (var f = await Fixture.Open(customBackends: new([new CabRecordingBackend(runJobs: false)]), nativeWindowsOriginMarks: true))
        {
            string shown = await Refused(f, await List(f, f.Vm.Workspace.Panels[1].ActiveTab!, unowned, "unowned.cab"));
            Assert.Equal("Cannot update this archive: " + CabUiText.Refusal("CAB-RO-16"), shown);
        }

        // A refusal without an attached text: the existing wording of ArchiveWriteMessages.ForUser.
        using (var f = await Fixture.Open(customBackends: new([new CabRecordingBackend(runJobs: false, refusal: ArchiveWriteReason.BudgetExceeded)]),
            nativeWindowsOriginMarks: true))
        {
            string shown = await Refused(f, await List(f, f.Vm.Workspace.Panels[1].ActiveTab!, CabFixtures.B1().Build(), "b1.cab"));
            string expected = ArchiveWriteMessages.ForUser(new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, "Refused."),
                ArchiveWriteFormat.Cab, null);
            Assert.Equal("Cannot update this archive: " + expected, shown);
        }

        // A ZIP with another hard link, where a ZIP route is composed: the text that ArchiveWriteMessages.HardLinked attaches.
        using (var f = await Fixture.Open(customBackends: new([new CabRecordingBackend(ArchiveWriteFormat.Zip, runJobs: false)]),
            nativeWindowsOriginMarks: true))
        {
            string zip = Path.Combine(f.Files, "linked.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("kept.txt").Open())) writer.Write("kept");
            Assert.True(CabSignedChangeUiTests.HardLink(zip, Path.Combine(f.Files, "alias.zip")));
            var location = ZipProvider.ForFile(zip);
            await ListingNotesUiTests.Navigate(f.Vm.Workspace.Panels[1].ActiveTab!, location);
            string shown = await Refused(f, location);
            var hardLinked = ArchiveWriteMessages.HardLinked(zip);
            Assert.Equal("Cannot update this archive: " + ArchiveWriteMessages.Attached(hardLinked), shown);
            Assert.Equal("Cannot update this archive: " + ArchiveWriteMessages.HardLinkedText(zip), shown);
        }

        // F5 of a file into the archive listed in the other panel: the notice that the command's review was refused.
        static async Task<string> Refused(Fixture f, Location archive)
        {
            var source = f.Vm.Workspace.Panels[0].ActiveTab!;
            File.WriteAllText(Path.Combine(f.Files, "new.txt"), "new content");
            string path = archive.Container!.Path;
            byte[] before = File.ReadAllBytes(path);
            await Focus(f, source, "new.txt");
            var transfer = f.Vm.ExecuteAsync(CommandIds.Copy);
            await CabUi.Wait(() => f.Button("Copy")?.IsEffectivelyEnabled == true, () => CabUi.Screen(f));
            f.Click("Copy");
            await f.Complete(transfer);
            Assert.Empty(f.Services.Jobs.Jobs);
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.True(f.Vm.NotificationIsError);
            return f.Vm.Notification!;
        }
    }

    private static async Task<Location> List(Fixture f, TabViewModel tab, byte[] bytes, string name, string? folder = null)
    {
        string path = Path.Combine(f.Files, name);
        File.WriteAllBytes(path, bytes);
        var cabinet = ArchiveProvider.ForFile(path, ArchiveKind.Cab);
        await ListingNotesUiTests.Navigate(tab, folder is null ? cabinet : cabinet.WithPath(folder));
        return cabinet;
    }

    private static async Task Focus(Fixture f, TabViewModel tab, string name)
    {
        f.Vm.Workspace.Activate(tab.Panel);
        tab.Listing.Refresh();
        await CabUi.Wait(() => tab.Listing.State == ListingState.Complete && !tab.Listing.IsRefreshing && tab.Listing.FindStoreIndex(name) >= 0);
        Assert.True(tab.Listing.FocusName(name));
    }

    private static async Task Member(TabViewModel tab, string name)
    {
        Assert.True(tab.Listing.FocusName(name));
        await CabUi.Wait(() => tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).ArchiveRevision is not null);
    }

    /// <summary>The last job completed as the recording backend completes it, and the application has handled it.</summary>
    private static async Task Finished(Fixture f)
    {
        var job = f.Services.Jobs.Jobs.Last();
        await CabUi.Handled(f, job, [.. f.Vm.Workspace.Panels.Select(panel => panel.ActiveTab!)]);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(CabRecordingBackend.Recorded, job.Summary);
    }
}
