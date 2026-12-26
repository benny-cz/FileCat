using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// TESTS.md §5.6, <c>CabSignedChangeUiTests</c> (WP-W8): <c>S:structural</c> listed in a panel with the recording backend
/// composed for Cab (<see cref="CabRecordingBackend"/>). Each surface shows CAB-RV-08 before the job, and the job then asks
/// CAB-RV-01 itself (<see cref="CabUi.CancelAtTheSignatureQuestion"/>).
/// </summary>
public sealed class CabSignedChangeUiTests
{
    private static string Hint => CabUiText.Text("CAB-RV-08");

    [AvaloniaFact]
    public async Task Transfer_dialog_shows_the_signed_cabinet_warning_from_its_listed_reader()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = Path.Combine(f.Files, "signed.cab");
        File.WriteAllBytes(path, new CabTestBuilder().AddFolder(0).AddFile("a.txt", 0, 0, 0)
            .Sign(CabSignedFixture.Build).Build());
        var cabinet = FileCat.Archives.ArchiveProvider.ForFile(path, FileCat.Archives.ArchiveKind.Cab);
        await ListingNotesUiTests.Navigate(f.Vm.ActiveTab!, cabinet);
        Assert.True(f.Services.Archives.CarriesSignature(cabinet));
        f.Services.Archives.MutationAvailability = _ => FileCat.Core.Archives.ArchiveJobAvailability.Ready;
        string source = Path.Combine(f.Files, "b.txt"); File.WriteAllText(source, "new content");
        var item = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var resolved = await f.Vm.ResolveTransferDestinationAsync(path, [item], Location.FileSystem(f.Files), cabinet, path);
        Assert.True(resolved.Valid, resolved.Error);
        var pending = OperationDialogs.ShowTransferAsync(f.Vm, new TransferDialogInput(JobKind.Copy,
            [item], LocalizedText.Foreign("1 file"), path, null, 0, false)
        {
            BaseLocation = Location.FileSystem(f.Files), InitialLocation = cabinet,
        });
        try
        {
            await ListingNotesUiTests.Wait(() => f.Vm.Dialogs.IsOpen);
            await ListingNotesUiTests.Wait(() => f.Window.GetVisualDescendants().OfType<TextBlock>()
                .Any(value => AutomationProperties.GetAutomationId(value) == "Signed CAB change warning"));
            var warning = f.Window.GetVisualDescendants().OfType<TextBlock>()
                .Single(value => AutomationProperties.GetAutomationId(value) == "Signed CAB change warning");
            await ListingNotesUiTests.Wait(() => warning.IsVisible);
            Assert.Contains("digitally signed", warning.Text, StringComparison.Ordinal);
            var destination = f.Window.GetVisualDescendants().OfType<TextBox>()
                .Single(value => AutomationProperties.GetName(value) == "Destination");
            destination.Text = f.Files + Path.DirectorySeparatorChar;
            await ListingNotesUiTests.Wait(() => !warning.IsVisible);
        }
        finally
        {
            ((OverlayDialogService)f.Vm.Dialogs).CancelAll();
            Assert.Null(await pending);
        }
    }

    [AvaloniaFact]
    public Task F5_into_on_a_signed_cabinet_warns_first_and_asks_in_the_job() => Into(JobKind.Copy);

    [AvaloniaFact]
    public Task F6_into_on_a_signed_cabinet_warns_first_and_asks_in_the_job() => Into(JobKind.Move);

    // F5 or F6 of a file in one panel into the signed cabinet listed in the other: CAB-RV-08 in the destination dialog, as a
    // warning text block of its own, then CAB-RV-01 in the job. The moved file stays where it was.
    private static async Task Into(JobKind kind)
    {
        var backend = new CabRecordingBackend();
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var source = f.Vm.Workspace.Panels[0].ActiveTab!;
        var cabinet = await List(f, f.Vm.Workspace.Panels[1].ActiveTab!);
        string incoming = Path.Combine(f.Files, "new.txt");
        File.WriteAllText(incoming, "new content");
        await Focus(f, source, "new.txt");
        string verb = kind == JobKind.Move ? "Move" : "Copy";
        var command = f.Vm.ExecuteAsync(kind == JobKind.Move ? CommandIds.Move : CommandIds.Copy);
        await CabUi.Wait(() => Warning(f) is { IsEffectivelyVisible: true } && f.Button(verb)?.IsEffectivelyEnabled == true,
            () => CabUi.Screen(f));
        var warning = Warning(f)!;
        Assert.Equal(Hint, warning.Text);
        Assert.Contains("warning", warning.Classes);
        Assert.Single(CabUi.Lines(f), line => line.Contains(Hint, StringComparison.Ordinal));
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click(verb);
        await f.Complete(command);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        Assert.Equal(kind == JobKind.Move, job.Request.Archive!.MoveSources);
        Assert.Equal("new.txt", Assert.Single(job.Request.Archive.Changes).MemberPath);
        await CabUi.CancelAtTheSignatureQuestion(f, backend, job, cabinet.Path, cabinet.Bytes);
        Assert.Equal("new content", File.ReadAllText(incoming));
    }

    [AvaloniaFact]
    public async Task F8_on_a_signed_cabinet_warns_first_and_asks_in_the_job()
    {
        var backend = new CabRecordingBackend();
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var tab = f.Vm.ActiveTab!;
        var cabinet = await List(f, tab);
        await Member(tab, "b.txt");
        var command = f.Vm.ExecuteAsync(CommandIds.Delete);
        await CabUi.Wait(() => f.Button("Remove") is not null, () => CabUi.Screen(f));
        Assert.Equal("Remove from archive", CabUi.Title(f));
        var lines = CabUi.Lines(f);
        Assert.StartsWith("Remove 1 stored entry from signed.cab?", lines[0], StringComparison.Ordinal);
        Assert.Equal(Hint, lines[^1]); // Appended to the question, on a line of its own.
        Assert.Single(lines, line => line.Contains(Hint, StringComparison.Ordinal));
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Remove");
        await f.Complete(command);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        var change = Assert.Single(job.Request.Archive!.Changes);
        Assert.Equal((ArchiveChangeKind.Delete, "b.txt"), (change.Kind, change.MemberPath));
        await CabUi.CancelAtTheSignatureQuestion(f, backend, job, cabinet.Path, cabinet.Bytes);
    }

    [AvaloniaFact]
    public async Task F2_on_a_signed_cabinet_warns_first_and_asks_in_the_job()
    {
        var backend = new CabRecordingBackend();
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var tab = f.Vm.ActiveTab!;
        var cabinet = await List(f, tab);
        await Member(tab, "b.txt");
        var command = f.Vm.ExecuteAsync(CommandIds.Rename);
        await RenameInline(f, "renamed.txt");
        // The confirmation is asked for a single file too, because the cabinet is signed.
        await CabUi.Wait(() => f.Button("Rename") is not null || command.IsCompleted, () => CabUi.Screen(f));
        Assert.Equal("Rename in archive", CabUi.Title(f));
        Assert.Equal("Rename “b.txt” to “renamed.txt”? The whole archive will be rebuilt and checked. " + Hint,
            Assert.Single(CabUi.Lines(f)));
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Rename");
        await f.Complete(command);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        var change = Assert.Single(job.Request.Archive!.Changes);
        Assert.Equal((ArchiveChangeKind.Rename, "b.txt", "renamed.txt"), (change.Kind, change.MemberPath, change.NewMemberPath));
        await CabUi.CancelAtTheSignatureQuestion(f, backend, job, cabinet.Path, cabinet.Bytes);
    }

    [AvaloniaFact]
    public async Task Pack_onto_on_a_signed_cabinet_warns_first_and_asks_in_the_job()
    {
        var backend = new CabRecordingBackend();
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        byte[] original = CabFixtures.Signed();
        string path = Path.Combine(f.Files, "signed.cab");
        File.WriteAllBytes(path, original);
        File.WriteAllText(Path.Combine(f.Files, "new.txt"), "new content");
        await Focus(f, f.Vm.ActiveTab!, "new.txt");
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Cab);
        f.Input("Archive path").Text = path;
        string submit = DesktopReleaseFeatures.DestinationPanelReview ? "Continue" : "Pack";
        await CabUi.Wait(() => f.Button(submit)?.IsEffectivelyEnabled == true, () => CabUi.Screen(f));
        f.Click(submit);
        await CabUi.Wait(() => f.Button("Add") is not null || operation.IsCompleted, () => CabUi.Screen(f));
        Assert.Equal("Add to this archive", CabUi.Title(f));
        // {name} is the dialog's summary of the one selected file of 11 bytes.
        Assert.Equal(CabUiText.Fill("CAB-P-07", [new("name", "1 file (11 bytes)"), new("archive", "signed.cab")]) + " " + Hint,
            Assert.Single(CabUi.Lines(f)));
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Add");
        await f.Complete(operation);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), job.Request.Archive!.Profile);
        await CabUi.CancelAtTheSignatureQuestion(f, backend, job, path, original);
    }

    [AvaloniaFact]
    public async Task F4_commit_on_a_signed_cabinet_warns_first_and_asks_in_the_job()
    {
        if (Environment.IsPrivilegedProcess) Assert.Skip("Edit sessions refuse an elevated token; run unelevated.");
        var backend = new CabRecordingBackend();
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        NoEditor(f);
        var tab = f.Vm.ActiveTab!;
        var cabinet = await List(f, tab);
        var session = await Edit(f, tab, "b.txt");
        Assert.Equal("bravo", File.ReadAllText(session.WorkingPath));
        File.WriteAllText(session.WorkingPath, "edited bravo");

        // The confirmation is asked first; Cancel there submits no job.
        var declined = await CommitFromTheSession(f, tab, "b.txt");
        Assert.Equal(CabUiText.Text("CAB-RV-16"), CabUi.Title(f));
        Assert.Equal(Hint, Assert.Single(CabUi.Lines(f)));
        Assert.NotNull(f.Button(CabUiText.Text("CAB-RV-17")));
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Cancel");
        await f.Complete(declined);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Empty(backend.Plans);

        var confirmed = await CommitFromTheSession(f, tab, "b.txt");
        Assert.Equal(CabUiText.Text("CAB-RV-16"), CabUi.Title(f));
        f.Click(CabUiText.Text("CAB-RV-17"));
        await f.Complete(confirmed);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        var change = Assert.Single(job.Request.Archive!.Changes);
        Assert.Equal((ArchiveChangeKind.Replace, "b.txt"), (change.Kind, change.MemberPath));
        await CabUi.CancelAtTheSignatureQuestion(f, backend, job, cabinet.Path, cabinet.Bytes);
        Assert.Equal("edited bravo", File.ReadAllText(session.WorkingPath));
        Assert.Single(f.Services.EditSessions.LoadAll());
    }

    [AvaloniaFact]
    public async Task Starting_an_edit_of_a_member_of_a_signed_cabinet_shows_CAB_RV_08e()
    {
        if (Environment.IsPrivilegedProcess) Assert.Skip("Edit sessions refuse an elevated token; run unelevated.");
        var backend = new CabRecordingBackend(runJobs: false);
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        NoEditor(f);
        var tab = f.Vm.ActiveTab!;
        string notice = CabUiText.Text("CAB-RV-08e");

        await List(f, tab);
        await Edit(f, tab, "b.txt");
        var signed = Opening(f, "b.txt");
        Assert.EndsWith(". Nothing is written to the source until you commit. " + notice, signed, StringComparison.Ordinal);

        // A member of B1, which is not signed: the same opening notice, without CAB-RV-08e.
        var unsigned = await List(f, tab, signed: false);
        await ListingNotesUiTests.Navigate(tab, unsigned.Location.WithPath("s"));
        await Edit(f, tab, "one.txt");
        string opening = Opening(f, "one.txt");
        Assert.EndsWith(". Nothing is written to the source until you commit.", opening, StringComparison.Ordinal);
        Assert.DoesNotContain(notice, opening, StringComparison.Ordinal);
        Assert.Equal(2, f.Services.EditSessions.LoadAll().Count);
        Assert.Empty(f.Services.Jobs.Jobs);
    }

    [AvaloniaFact]
    public async Task The_hint_is_absent_for_an_unsigned_cabinet()
    {
        if (Environment.IsPrivilegedProcess) Assert.Skip("Edit sessions refuse an elevated token; run unelevated.");
        var backend = new CabRecordingBackend(runJobs: false);
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        NoEditor(f);
        var source = f.Vm.Workspace.Panels[0].ActiveTab!;
        var target = f.Vm.Workspace.Panels[1].ActiveTab!;
        var cabinet = await List(f, target, signed: false);
        File.WriteAllText(Path.Combine(f.Files, "new.txt"), "new content");
        await Focus(f, source, "new.txt");

        // F5 and F6: the destination dialog has no warning.
        foreach (var (command, verb) in new[] { (CommandIds.Copy, "Copy"), (CommandIds.Move, "Move") })
        {
            var transfer = f.Vm.ExecuteAsync(command);
            // The button is enabled once the destination, the cabinet in the other panel, was checked.
            await CabUi.Wait(() => f.Button(verb)?.IsEffectivelyEnabled == true, () => CabUi.Screen(f));
            Assert.False(Warning(f)!.IsEffectivelyVisible);
            Assert.DoesNotContain(CabUi.Lines(f), line => line.Contains(Hint, StringComparison.Ordinal));
            f.Click("Cancel");
            await f.Complete(transfer);
        }

        // Pack onto the cabinet: CAB-P-07 alone.
        var pack = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Cab);
        f.Input("Archive path").Text = cabinet.Path;
        string submit = DesktopReleaseFeatures.DestinationPanelReview ? "Continue" : "Pack";
        await CabUi.Wait(() => f.Button(submit)?.IsEffectivelyEnabled == true, () => CabUi.Screen(f));
        f.Click(submit);
        await CabUi.Wait(() => f.Button("Add") is not null || pack.IsCompleted, () => CabUi.Screen(f));
        Assert.Equal(CabUiText.Fill("CAB-P-07", [new("name", "1 file (11 bytes)"), new("archive", "b1.cab")]),
            Assert.Single(CabUi.Lines(f)));
        f.Click("Cancel");
        await f.Complete(pack);
        Assert.Empty(f.Services.Jobs.Jobs);

        // F8 inside the cabinet: the delete confirmation without the hint.
        f.Vm.Workspace.Activate(target.Panel);
        await ListingNotesUiTests.Navigate(target, cabinet.Location.WithPath("s"));
        await Member(target, "one.txt");
        var delete = f.Vm.ExecuteAsync(CommandIds.Delete);
        await CabUi.Wait(() => f.Button("Remove") is not null, () => CabUi.Screen(f));
        Assert.Equal("Remove from archive", CabUi.Title(f));
        Assert.DoesNotContain(CabUi.Lines(f), line => line.Contains(Hint, StringComparison.Ordinal));
        f.Click("Cancel");
        await f.Complete(delete);
        Assert.Empty(f.Services.Jobs.Jobs);

        // F2 of a single file: no confirmation of its own, the job is submitted at once.
        var rename = f.Vm.ExecuteAsync(CommandIds.Rename);
        await RenameInline(f, "renamed.txt");
        await CabUi.Wait(() => f.Services.Jobs.Jobs.Count == 1 || CabUi.Title(f) == "Rename in archive", () => CabUi.Screen(f));
        Assert.NotEqual("Rename in archive", CabUi.Title(f));
        await f.Complete(rename);
        var renamed = Assert.Single(f.Services.Jobs.Jobs);
        Assert.Equal(ArchiveChangeKind.Rename, Assert.Single(renamed.Request.Archive!.Changes).Kind);
        await CabUi.Handled(f, renamed, target);

        // An edit commit: no confirmation of its own either.
        var session = await Edit(f, target, "one.txt");
        File.WriteAllText(session.WorkingPath, "edited one");
        var commit = await OpenTheSession(f, target, "one.txt");
        f.Click("Commit");
        await CabUi.Wait(() => f.Services.Jobs.Jobs.Count == 2 || CabUi.Title(f) == CabUiText.Text("CAB-RV-16"), () => CabUi.Screen(f));
        Assert.NotEqual(CabUiText.Text("CAB-RV-16"), CabUi.Title(f));
        await f.Complete(commit);
        var committed = f.Services.Jobs.Jobs.Last();
        Assert.Equal(ArchiveChangeKind.Replace, Assert.Single(committed.Request.Archive!.Changes).Kind);
        Assert.Equal(cabinet.Bytes, File.ReadAllBytes(cabinet.Path));
    }

    [AvaloniaFact]
    public async Task Save_copy_of_an_edit_session_of_a_cabinet_adds_CAB_RV_09_and_asks_nothing()
    {
        if (Environment.IsPrivilegedProcess) Assert.Skip("Edit sessions refuse an elevated token; run unelevated.");
        var backend = new CabRecordingBackend(runJobs: false);
        // The platform's own file operations publish the copy: Windows' on Windows, the Unix ones on Linux and macOS.
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        NoEditor(f);
        var tab = f.Vm.ActiveTab!;
        var cabinet = await List(f, tab);
        var session = await Edit(f, tab, "b.txt");
        File.WriteAllText(session.WorkingPath, "edited bravo");
        var picker = SavePicker.Install(f.Window);

        // A fresh name receives the edited member; the notice ends with CAB-RV-09; nothing else is asked.
        string fresh = Path.Combine(f.Root, "fresh-copy.txt");
        var saved = await SaveCopy(f, picker, fresh);
        Assert.Equal("edited bravo", File.ReadAllText(fresh));
        Assert.Equal($"Saved a copy to {fresh}. The edit session stays open. " + CabUiText.Text("CAB-RV-09"), saved.Message);
        Assert.False(saved.IsError);
        Assert.Empty(f.Services.Jobs.Jobs);

        // Destinations that are taken: the originating cabinet, a case alias of it where names ignore case, a hard-link
        // alias, a second signed cabinet and an unrelated file. Each is kept as it was, with CAB-RV-18 and no success notice.
        string alias = Path.Combine(f.Files, "SIGNED.CAB");
        string link = Path.Combine(f.Files, "signed-link.cab");
        Assert.True(HardLink(cabinet.Path, link), "Hard link: " + Marshal.GetLastPInvokeError());
        string second = Path.Combine(f.Files, "second.cab");
        byte[] secondBytes = CabFixtures.Signed();
        File.WriteAllBytes(second, secondBytes);
        string unrelated = Path.Combine(f.Files, "unrelated.txt");
        File.WriteAllText(unrelated, "keep me");
        List<string> taken = [cabinet.Path, link, second, unrelated];
        if (File.Exists(alias)) taken.Insert(1, alias);
        foreach (string destination in taken) await Refused(destination);

        // A destination created after the picker returned (when the application reads the chosen path).
        string late = Path.Combine(f.Files, "late.txt");
        picker.PathRead = () => { if (!File.Exists(late)) File.WriteAllText(late, "created later"); };
        await Refused(late);
        picker.PathRead = null;
        Assert.Equal("created later", File.ReadAllText(late));

        // Strict no-replace publication unavailable: CAB-RV-19, the working copy is kept, and the generic check-then-replace
        // fallback is never used. First a platform without a strict rename, then one whose strict rename reports that it
        // is unsupported, both for a name nothing has.
        foreach (bool strict in new[] { false, true })
        {
            string unused = Path.Combine(f.Root, strict ? "unused-strict.txt" : "unused.txt");
            var operations = strict ? new UnsupportedStrictRename(f.Services.Platform.FileOperations)
                : new NoStrictRename(f.Services.Platform.FileOperations);
            var platform = typeof(AppServices).GetField("<Platform>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var original = platform.GetValue(f.Services);
            platform.SetValue(f.Services, new OperationsPlatform(operations));
            UserNotification refused;
            try { refused = await SaveCopy(f, picker, unused); }
            finally { platform.SetValue(f.Services, original); }
            Assert.Equal(CabUiText.Text("CAB-RV-19"), refused.Message);
            Assert.True(refused.IsError);
            Assert.False(File.Exists(unused));
            Assert.Equal(0, operations.Replacements);
            Assert.Equal(strict ? 1 : 0, operations.StrictRenames);
            Assert.Equal(strict ? 1 : 0, operations.Stages);
            Assert.Empty(Directory.GetFiles(f.Root, ".filecat-edit-copy-*"));
            Assert.Equal("edited bravo", File.ReadAllText(session.WorkingPath));
        }
        Assert.Equal(cabinet.Bytes, File.ReadAllBytes(cabinet.Path));
        Assert.Empty(f.Services.Jobs.Jobs);

        // A ZIP member's edit still saves over an existing file, without CAB-RV-09.
        string zip = Path.Combine(f.Files, "notes.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("notes.txt").Open())) writer.Write("zip base");
        await ListingNotesUiTests.Navigate(tab, ZipProvider.ForFile(zip));
        // The ZIP route of the archive's own provider: its rows carry no native revision.
        var zipSession = await Edit(f, tab, "notes.txt", revision: false);
        File.WriteAllText(zipSession.WorkingPath, "zip edited");
        string existing = Path.Combine(f.Root, "existing.txt");
        File.WriteAllText(existing, "previous");
        var zipSaved = await SaveCopy(f, picker, existing, "notes.txt");
        Assert.Equal("zip edited", File.ReadAllText(existing));
        Assert.Equal($"Saved a copy to {existing}. The edit session stays open.", zipSaved.Message);

        async Task Refused(string destination)
        {
            bool existed = File.Exists(destination);
            byte[]? before = existed ? File.ReadAllBytes(destination) : null;
            string? identity = existed ? f.Services.Platform.FileOperations.GetFileIdentity(destination) : null;
            string? cabinetIdentity = f.Services.Platform.FileOperations.GetFileIdentity(cabinet.Path);
            // CAB-RV-18, and no success notice.
            var refused = await SaveCopy(f, picker, destination);
            Assert.Equal(CabUiText.Text("CAB-RV-18"), refused.Message);
            Assert.True(refused.IsError);
            if (before is not null)
            {
                Assert.Equal(before, File.ReadAllBytes(destination));
                Assert.Equal(identity, f.Services.Platform.FileOperations.GetFileIdentity(destination));
            }
            // The signed areas stay with the cabinets' unchanged bytes.
            Assert.Equal(cabinet.Bytes, File.ReadAllBytes(cabinet.Path));
            Assert.Equal(cabinetIdentity, f.Services.Platform.FileOperations.GetFileIdentity(cabinet.Path));
            Assert.Equal(secondBytes, File.ReadAllBytes(second));
            Assert.Equal("edited bravo", File.ReadAllText(session.WorkingPath));
            Assert.Contains(f.Services.EditSessions.LoadAll(), kept => kept.Id == session.Id);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destination)!, ".filecat-edit-copy-*"));
        }
    }

    /// <summary>
    /// File → Edit sessions, the session of <paramref name="session"/>, Save copy… there, and the picker answers
    /// <paramref name="destination"/>. The session is opened from the list, which does not review the archive again: after
    /// its hard-link alias exists, the cabinet itself is no longer one FileCat changes or reviews.
    /// </summary>
    private static async Task<UserNotification> SaveCopy(Fixture f, SavePicker picker, string destination, string session = "b.txt")
    {
        picker.Destination = new Uri(destination);
        int calls = picker.Calls;
        await CabUi.Wait(() => !f.Vm.Dialogs.IsOpen, () => CabUi.Screen(f));
        var started = DateTimeOffset.UtcNow;
        var command = f.Vm.ExecuteAsync(CommandIds.EditSessions);
        await CabUi.Wait(() => CabUi.Title(f) == "Edit sessions" || command.IsCompleted, () => CabUi.Screen(f));
        var filter = f.Input("Filter Edit sessions");
        filter.Text = session;
        filter.Focus();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        CabUi.Press(f, Key.Enter, PhysicalKey.Enter);
        await CabUi.Wait(() => CabUi.Title(f) == "Archive edit" && f.Button("Save copy…") is not null || command.IsCompleted,
            () => CabUi.Screen(f));
        f.Click("Save copy…");
        // Nothing else is asked: the command ends with the picker's answer.
        await f.Complete(command);
        Assert.Equal(calls + 1, picker.Calls);
        Assert.False(f.Vm.Dialogs.IsOpen, CabUi.Screen(f));
        // What Save copy said; the edit's own "changed in the editor" notice can arrive at any time and is not its answer.
        return Assert.Single(f.Vm.RecentNotifications, notice => notice.LastAt >= started &&
            !notice.Message.Contains("changed in the editor", StringComparison.Ordinal));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkWindows(string link, string existing, nint securityAttributes);
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int CreateHardLinkUnix(string existing, string link);
    internal static bool HardLink(string existing, string link) =>
        OperatingSystem.IsWindows() ? CreateHardLinkWindows(link, existing, 0) : CreateHardLinkUnix(existing, link) == 0;

    /// <summary>The save picker as the application uses it: one call, and the chosen file's path.</summary>
    public class SavePicker : DispatchProxy
    {
        internal Uri? Destination;
        internal int Calls;
        internal Action? PathRead;

        internal static SavePicker Install(TopLevel top)
        {
            var picker = DispatchProxy.Create<IStorageProvider, SavePicker>();
            typeof(TopLevel).GetField("_storageProvider", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(top, picker);
            return (SavePicker)(object)picker;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "SaveFilePickerAsync" => Pick(),
            "get_CanSave" => true,
            _ => throw new NotSupportedException("Unobserved picker API: " + method?.Name),
        };

        private Task<IStorageFile?> Pick()
        {
            Calls++;
            var file = DispatchProxy.Create<IStorageFile, PickedFile>();
            ((PickedFile)(object)file).Owner = this;
            return Task.FromResult<IStorageFile?>(file);
        }
    }

    public class PickedFile : DispatchProxy
    {
        internal SavePicker? Owner;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Path" => Read(),
            "get_Name" => System.IO.Path.GetFileName(Owner!.Destination!.LocalPath),
            "Dispose" => null,
            _ => throw new NotSupportedException("Unobserved picked file API: " + method?.Name),
        };

        private Uri Read()
        {
            Owner!.PathRead?.Invoke();
            return Owner.Destination!;
        }
    }

    private sealed class OperationsPlatform : PortablePlatform
    {
        public OperationsPlatform(IFileSystemOperations operations) => FileOperations = operations;
    }

    /// <summary>
    /// File operations without an atomic no-replace rename. Identities and the removal of FileCat's own stage are the
    /// platform's, as in production; every replacing move is counted, so the generic fallback cannot pass unseen.
    /// </summary>
    private class NoStrictRename(IFileSystemOperations real) : PortableFileOperations
    {
        internal int Replacements, StrictRenames, Stages;
        public override string? GetFileIdentity(string path) => real.GetFileIdentity(path);
        public override BoundDeletion? DeleteOwnedFile(string path, string expectedIdentity) => real.DeleteOwnedFile(path, expectedIdentity);
        public override void CopyFile(string source, string destination, FileCopyOptions options, CopyProgressCallback? progress, CancellationToken ct)
        {
            Stages++;
            base.CopyFile(source, destination, options, progress, ct);
        }
        public override void Move(string source, string destination, bool replaceExisting, bool writeThrough = false)
        {
            Replacements++;
            throw new InvalidOperationException("The generic check-then-replace fallback was used.");
        }
        public override void MoveToFreeName(string source, string destination)
        {
            Replacements++;
            throw new InvalidOperationException("The generic fallback was used.");
        }
    }

    /// <summary>A strict no-replace rename that reports that this location does not support it, as a file system can.</summary>
    private sealed class UnsupportedStrictRename(IFileSystemOperations real) : NoStrictRename(real), IStrictNoReplaceFileOperations
    {
        void IStrictNoReplaceFileOperations.MoveStrictNoReplace(string source, string destination)
        {
            StrictRenames++;
            throw EditSaveRefusal.OtherLocationNeeded();
        }
    }

    private sealed record Cabinet(string Path, byte[] Bytes, Location Location);

    /// <summary><c>S:structural</c> (or <c>B1</c>) beside the panels' files, listed in <paramref name="tab"/>.</summary>
    private static async Task<Cabinet> List(Fixture f, TabViewModel tab, bool signed = true)
    {
        byte[] bytes = signed ? CabFixtures.Signed() : CabFixtures.B1().Build();
        string path = Path.Combine(f.Files, signed ? "signed.cab" : "b1.cab");
        File.WriteAllBytes(path, bytes);
        var location = ArchiveProvider.ForFile(path, ArchiveKind.Cab);
        await ListingNotesUiTests.Navigate(tab, location);
        Assert.Equal(signed, f.Services.Archives.CarriesSignature(location));
        return new(path, bytes, location);
    }

    private static async Task Focus(Fixture f, TabViewModel tab, string name)
    {
        f.Vm.Workspace.Activate(tab.Panel);
        tab.Listing.Refresh();
        await CabUi.Wait(() => tab.Listing.State == ListingState.Complete && !tab.Listing.IsRefreshing && tab.Listing.FindStoreIndex(name) >= 0);
        Assert.True(tab.Listing.FocusName(name));
    }

    /// <summary>Focuses a member of a listed archive, once its row carries the listing's revision where it has one.</summary>
    private static async Task Member(TabViewModel tab, string name, bool revision = true)
    {
        Assert.True(tab.Listing.FocusName(name));
        if (revision) await CabUi.Wait(() => tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).ArchiveRevision is not null);
    }

    private static TextBlock? Warning(Fixture f) => f.Window.GetVisualDescendants().OfType<TextBlock>()
        .SingleOrDefault(value => AutomationProperties.GetAutomationId(value) == "Signed CAB change warning");

    private static async Task RenameInline(Fixture f, string name)
    {
        TextBox? Editor() => f.Window.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(box => AutomationProperties.GetName(box) == "Rename selected item" && box.IsEffectivelyVisible);
        await CabUi.Wait(() => Editor() is not null, () => CabUi.Screen(f));
        var editor = Editor()!;
        editor.Text = name;
        editor.Focus();
        CabUi.Press(f, Key.Enter, PhysicalKey.Enter);
    }

    private static void NoEditor(Fixture f) => f.Services.Settings.Editor = new ToolDefinition
    { Executable = Path.Combine(f.Root, "owned-missing-editor" + (OperatingSystem.IsWindows() ? ".exe" : "")) };

    /// <summary>F4 on a member: the edit session it opens.</summary>
    private static async Task<EditSessionRecord> Edit(Fixture f, TabViewModel tab, string name, bool revision = true)
    {
        int before = f.Services.EditSessions.LoadAll().Count;
        await CabUi.Wait(() => !f.Vm.Dialogs.IsOpen && tab.Listing.State == ListingState.Complete && !tab.Listing.IsRefreshing);
        await Member(tab, name, revision);
        await f.Complete(f.Vm.ExecuteAsync(CommandIds.Edit));
        var sessions = f.Services.EditSessions.LoadAll();
        Assert.True(sessions.Count == before + 1, $"F4 left {sessions.Count} edit sessions. {CabUi.Screen(f)}");
        return sessions.Single(session => session.MemberPath.EndsWith(name, StringComparison.Ordinal));
    }

    /// <summary>The notification with which F4 opened <paramref name="name"/>.</summary>
    private static string Opening(Fixture f, string name) => Assert.Single(f.Vm.RecentNotifications,
        notice => notice.Message.StartsWith($"Editing a copy of “{name}”", StringComparison.Ordinal)).Message;

    /// <summary>
    /// F4 on the modified member shows its session; Commit there, then wait for the confirmation of a signed cabinet's
    /// commit (CAB-RV-16). Returns the command, still waiting for that answer.
    /// </summary>
    private static async Task<Task> CommitFromTheSession(Fixture f, TabViewModel tab, string name)
    {
        var command = await OpenTheSession(f, tab, name);
        f.Click("Commit");
        await CabUi.Wait(() => CabUi.Title(f) == CabUiText.Text("CAB-RV-16") || command.IsCompleted, () => CabUi.Screen(f));
        Assert.False(command.IsCompleted, "The commit asked nothing: " + CabUi.Screen(f));
        return command;
    }

    /// <summary>F4 on a modified member: its session's dialog ("Archive edit") with its Commit button.</summary>
    private static async Task<Task> OpenTheSession(Fixture f, TabViewModel tab, string name, bool revision = true)
    {
        await CabUi.Wait(() => !f.Vm.Dialogs.IsOpen && tab.Listing.State == ListingState.Complete && !tab.Listing.IsRefreshing);
        await Member(tab, name, revision);
        var command = f.Vm.ExecuteAsync(CommandIds.Edit);
        await CabUi.Wait(() => f.Button("Commit") is not null && CabUi.Title(f) == "Archive edit" || command.IsCompleted,
            () => CabUi.Screen(f));
        Assert.False(command.IsCompleted, "F4 showed no session: " + CabUi.Screen(f));
        return command;
    }
}
