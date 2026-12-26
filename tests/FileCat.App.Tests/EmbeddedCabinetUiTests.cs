using Avalonia.Headless.XUnit;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using FileCat.Archives;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;

namespace FileCat.App.Tests;

public sealed class EmbeddedCabinetUiTests
{
    private sealed class RecordingShell : PortableShellServices
    {
        public List<string> Opened { get; } = [];
        public override void Open(string path) => Opened.Add(path);
    }

    [AvaloniaFact]
    public async Task Ctrl_PgDn_on_a_program_file_with_a_cabinet_opens_the_host_listing()
    {
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        byte[] cabinet = new CabTestBuilder().AddFolder(0).AddFile("a.txt", 0, 0, 0).Build();
        File.WriteAllBytes(Path.Combine(fixture.Files, "host.exe"), PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        var tab = fixture.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FocusName("host.exe"));
        await fixture.Vm.ExecuteAsync(CommandIds.Enter);
        Location expected = ArchiveProvider.ForFile(Path.Combine(fixture.Files, "host.exe"), ArchiveKind.EmbeddedCabinets);
        await ListingNotesUiTests.Wait(() => tab.Location == expected && tab.Listing.State == FileCat.Core.Listing.ListingState.Complete);
        Assert.Equal("EmbeddedCabinets", tab.Location!.Session);
        Assert.True(tab.Listing.FocusName("RCDATA-CABINET-1033.cab"));
    }

    [AvaloniaFact]
    public async Task Ctrl_PgDn_stops_its_cabinet_search_when_the_tab_moves_on()
    {
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        byte[] cabinet = new CabTestBuilder().AddFolder(0).AddFile("a.txt", 0, 0, 0).Build();
        File.WriteAllBytes(Path.Combine(fixture.Files, "host.exe"), PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        string elsewhere = Directory.CreateDirectory(Path.Combine(fixture.Files, "elsewhere")).FullName;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Vm.ContainsCabinetsProbe = (_, ct) =>
        {
            // A hostile host file keeps the search busy; it must see the preparation's cancellation (review E-04).
            started.TrySetResult();
            observed.TrySetResult(ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)));
            ct.ThrowIfCancellationRequested();
            return false;
        };
        var tab = fixture.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FocusName("host.exe"));
        Task enter = fixture.Vm.ExecuteAsync(CommandIds.Enter);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        tab.Navigate(Location.FileSystem(elsewhere));
        Assert.True(await observed.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        await enter;
        Assert.Equal(Location.FileSystem(elsewhere), tab.Location);
        Assert.Null(fixture.Vm.Notification);
    }

    [AvaloniaFact]
    public async Task Ctrl_PgDn_on_a_file_without_a_cabinet_shows_the_reason_and_stays()
    {
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        File.WriteAllBytes(Path.Combine(fixture.Files, "empty.exe"), PeTestBuilder.Build().Bytes);
        File.WriteAllBytes(Path.Combine(fixture.Files, "compound.msi"),
            new CompoundFileTestWriter().Build(rootClass: Guid.Empty));
        var tab = fixture.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FocusName("empty.exe") && tab.Listing.FindStoreIndex("compound.msi") >= 0);
        Location original = tab.Location!;
        await fixture.Vm.ExecuteAsync(CommandIds.Enter);
        Assert.Equal(original, tab.Location);
        Assert.Equal("FileCat found no cabinet (CAB archive) inside “empty.exe”.", fixture.Vm.Notification);
        Assert.True(tab.Listing.FocusName("compound.msi"));
        await fixture.Vm.ExecuteAsync(CommandIds.Enter);
        Assert.Equal(original, tab.Location);
        Assert.Equal("“compound.msi” is a compound file, but not a Windows Installer package (.msi). FileCat looks for cabinets only in Windows programs and .msi packages.",
            fixture.Vm.Notification);
    }

    [AvaloniaFact]
    public async Task Enter_on_exe_and_msi_keeps_its_meaning()
    {
        using var fixture = await Fixture.Open();
        var cabinet = new CabTestBuilder().AddFolder(0).AddFile("inner.txt", 0, 0, 0).Build();
        string exe = Path.Combine(fixture.Files, "host.exe");
        string msi = Path.Combine(fixture.Files, "host.msi");
        File.WriteAllBytes(exe, PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        File.WriteAllBytes(msi, new CompoundFileTestWriter().AddStream("Data1.cab", cabinet).Build());
        var shell = new RecordingShell();
        fixture.Services.Shell = shell;
        fixture.Services.Settings.Associations.Clear();
        var tab = fixture.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FocusName("host.exe") && tab.Listing.FindStoreIndex("host.msi") >= 0);
        Location original = tab.Location!;
        foreach (string name in new[] { "host.exe", "host.msi" })
        {
            Assert.True(tab.Listing.FocusName(name));
            await fixture.Vm.ExecuteAsync(CommandIds.Open);
            Assert.Equal(original, tab.Location);
        }
        Assert.Equal([exe, msi], shell.Opened);
    }

    [AvaloniaFact]
    public async Task Unpack_and_Find_do_not_look_inside_program_files()
    {
        using var fixture = await Fixture.Open();
        var cabinet = new CabTestBuilder().AddFolder(0).AddFile("inner.txt", 0, 0, 0).Build();
        File.WriteAllBytes(Path.Combine(fixture.Files, "host.exe"), PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        var tab = fixture.Vm.ActiveTab!;
        tab.Listing.Refresh();
        await ListingNotesUiTests.Wait(() => tab.Listing.FocusName("host.exe"));
        Assert.False(fixture.Vm.GetAvailability(CommandIds.Unpack).Enabled);
        await fixture.Vm.ExecuteAsync(CommandIds.Unpack);
        Assert.Equal("Focus or mark archives to unpack.", fixture.Vm.Notification);
        Assert.False(fixture.Vm.Dialogs.IsOpen);
        Assert.Empty(fixture.Services.Jobs.Jobs);

        var find = FindWindow.Open(fixture.Vm, fixture.Files, null);
        try
        {
            find.Apply(new SearchCriteria { LookIn = fixture.Files, Names = "*.cab", InsideArchives = true });
            find.StartSearch(RefineMode.Replace);
            await ListingNotesUiTests.Wait(() => find.IsIdle && find.EmptyResultHeadline == "No matches");
            Assert.Empty(find.Found);
        }
        finally { find.Close(); }
    }

    [AvaloniaFact]
    public async Task Testing_inside_an_embedded_cabinet_shows_CAB_T_14()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        byte[] cabinet = new CabTestBuilder().AddFolder(0).AddFile("a.txt", 0, 0, 0).Build();
        string path = Path.Combine(fixture.Files, "host.exe");
        File.WriteAllBytes(path, PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        Location host = ArchiveProvider.ForFile(path, ArchiveKind.EmbeddedCabinets);
        await ListingNotesUiTests.Navigate(fixture.Vm.ActiveTab!, host);
        var tab = fixture.Vm.ActiveTab!;
        Assert.True(tab.Listing.FocusName("RCDATA-CABINET-1033.cab"));
        // In the host listing itself the focused cabinet has no file of its own: CAB-T-14, not CAB-T-10.
        await fixture.Vm.ExecuteAsync(CommandIds.TestArchive);
        Assert.Empty(fixture.Services.Jobs.Jobs);
        Assert.Equal(CabUiText.Text("CAB-T-14"), fixture.Vm.Notification);
        fixture.Vm.ClearNotification();
        await fixture.Vm.ExecuteAsync(CommandIds.Enter);
        await ListingNotesUiTests.Wait(() => tab.Location?.Container == host.WithPath("RCDATA-CABINET-1033.cab"));
        await fixture.Vm.ExecuteAsync(CommandIds.TestArchive);
        Assert.Empty(fixture.Services.Jobs.Jobs);
        Assert.Equal(CabUiText.Text("CAB-T-14"), fixture.Vm.Notification);
    }

    [AvaloniaFact]
    public async Task Change_commands_are_unavailable_with_the_host_and_nested_read_only_reasons()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        byte[] cabinet = new CabTestBuilder().AddFolder(0).AddFile("a.txt", 0, 0, 0).Build();
        string path = Path.Combine(fixture.Files, "host.exe");
        File.WriteAllBytes(path, PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        Location host = ArchiveProvider.ForFile(path, ArchiveKind.EmbeddedCabinets);
        var tab = fixture.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, host);
        Assert.True(tab.Listing.FocusName("RCDATA-CABINET-1033.cab"));
        await Refused(CabUiText.Text("CAB-H-08"));

        await fixture.Vm.ExecuteAsync(CommandIds.Enter);
        await ListingNotesUiTests.Wait(() => tab.Location?.Container == host.WithPath("RCDATA-CABINET-1033.cab") &&
            tab.Listing.State == FileCat.Core.Listing.ListingState.Complete);
        Assert.True(tab.Listing.FocusName("a.txt"));
        // F7 inside any cabinet, the embedded one included, explains CAB-OP-08 (plan §3.1, §5.2.5).
        await Refused("Archives inside other archives are read-only.", CabUiText.Text("CAB-OP-08"));
        Assert.Empty(fixture.Services.Jobs.Jobs);

        async Task Refused(string reason, string? makeDirectoryReason = null)
        {
            var source = ItemRef.ForFileSystemPath(Path.Combine(fixture.Files, "a.txt"), EntryKind.File);
            var destination = await fixture.Vm.ResolveTransferDestinationAsync("unchanged target", [source],
                Location.FileSystem(fixture.Files), tab.Location, "unchanged target");
            Assert.False(destination.Valid);
            Assert.StartsWith(reason, destination.Error, StringComparison.Ordinal);
            foreach (string command in new[] { CommandIds.Move, CommandIds.MakeDirectory, CommandIds.Delete,
                         CommandIds.DeletePermanent, CommandIds.Rename, CommandIds.Edit })
            {
                var availability = fixture.Vm.GetAvailability(command);
                Assert.False(availability.Enabled);
                Assert.StartsWith(command == CommandIds.MakeDirectory ? makeDirectoryReason ?? reason : reason,
                    availability.Reason, StringComparison.Ordinal);
                await fixture.Vm.ExecuteAsync(command);
                Assert.Equal(availability.Reason, fixture.Vm.Notification);
                Assert.False(fixture.Vm.Dialogs.IsOpen);
            }
        }
    }

    [AvaloniaFact]
    public async Task A_restored_tab_reopens_the_host_listing_and_a_member()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        byte[] cabinet = new CabTestBuilder().AddFolder(0).AddFile("a.txt", 0, 0, 0).Build();
        string path = Path.Combine(fixture.Files, "host.exe");
        File.WriteAllBytes(path, PeTestBuilder.Build(resourceCabinet: cabinet).Bytes);
        Location host = ArchiveProvider.ForFile(path, ArchiveKind.EmbeddedCabinets);
        await ListingNotesUiTests.Navigate(fixture.Vm.ActiveTab!, host);
        var savedHost = fixture.Vm.Workspace.ToState(null);
        fixture.Vm.Workspace.LoadState(savedHost);
        var tab = fixture.Vm.ActiveTab!;
        await ListingNotesUiTests.Wait(() => tab.Location == host &&
            tab.Listing.State == FileCat.Core.Listing.ListingState.Complete);
        Assert.True(tab.Listing.FocusName("RCDATA-CABINET-1033.cab"));

        await fixture.Vm.ExecuteAsync(CommandIds.Enter);
        Location member = host.WithPath("RCDATA-CABINET-1033.cab");
        await ListingNotesUiTests.Wait(() => tab.Location?.Container == member &&
            tab.Listing.State == FileCat.Core.Listing.ListingState.Complete);
        var savedMember = fixture.Vm.Workspace.ToState(null);
        fixture.Vm.Workspace.LoadState(savedMember);
        tab = fixture.Vm.ActiveTab!;
        await ListingNotesUiTests.Wait(() => tab.Location?.Container == member &&
            tab.Listing.State == FileCat.Core.Listing.ListingState.Complete);
        Assert.True(tab.Listing.FocusName("a.txt"));
    }

    [AvaloniaFact]
    public async Task Change_commands_are_unavailable_with_CAB_H_08_in_the_host_listing_and_the_nested_reason_inside()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        byte[] program = PeTestBuilder.Build(resourceCabinet: CabFixtures.B1().Build()).Bytes; // H:pe-rcdata
        string path = Path.Combine(fixture.Files, "host.exe");
        File.WriteAllBytes(path, program);
        Location host = ArchiveProvider.ForFile(path, ArchiveKind.EmbeddedCabinets);
        var tab = fixture.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, host);
        Assert.True(tab.Listing.FocusName("RCDATA-CABINET-1033.cab"));
        // The existing advice that follows every read-only reason of an archive.
        const string copyAdvice = " Copy (extract) members with F5 to work with them in a folder.";
        // In the host listing: F5 into it, F6, F7, F8 (and Shift+F8), F2 and F4 give CAB-H-08.
        await Refused(CabUiText.Text("CAB-H-08") + copyAdvice, CabUiText.Text("CAB-H-08") + copyAdvice);

        await fixture.Vm.ExecuteAsync(CommandIds.Enter);
        Location member = host.WithPath("RCDATA-CABINET-1033.cab");
        await ListingNotesUiTests.Wait(() => tab.Location?.Container == member &&
            tab.Listing.State == FileCat.Core.Listing.ListingState.Complete);
        await ListingNotesUiTests.Navigate(tab, tab.Location!.WithPath("m"));
        Assert.True(tab.Listing.FocusName("one.txt"));
        // Inside the member: the existing reason of an archive inside another archive; F7 explains CAB-OP-08, as in
        // every cabinet (plan section 3.1 and 5.2.5).
        await Refused("Archives inside other archives are read-only." + copyAdvice, CabUiText.Text("CAB-OP-08"));
        Assert.Empty(fixture.Services.Jobs.Jobs);
        Assert.Equal(program, File.ReadAllBytes(path));

        async Task Refused(string reason, string makeDirectoryReason)
        {
            var source = ItemRef.ForFileSystemPath(Path.Combine(fixture.Files, "a.txt"), EntryKind.File);
            var destination = await fixture.Vm.ResolveTransferDestinationAsync("unchanged target", [source],
                Location.FileSystem(fixture.Files), tab.Location, "unchanged target");
            Assert.False(destination.Valid);
            Assert.Equal(reason, destination.Error);
            foreach (string command in new[] { CommandIds.Move, CommandIds.MakeDirectory, CommandIds.Delete,
                         CommandIds.DeletePermanent, CommandIds.Rename, CommandIds.Edit })
            {
                var availability = fixture.Vm.GetAvailability(command);
                Assert.False(availability.Enabled);
                // F6 adds the existing advice of a move that cannot take its source (MainViewModel.Commands).
                string expected = command == CommandIds.MakeDirectory ? makeDirectoryReason
                    : command == CommandIds.Move ? reason + " Use F5 to copy instead." : reason;
                Assert.Equal(expected, availability.Reason);
                await fixture.Vm.ExecuteAsync(command);
                Assert.Equal(availability.Reason, fixture.Vm.Notification);
                Assert.False(fixture.Vm.Dialogs.IsOpen);
            }
        }
    }

    [AvaloniaFact]
    public async Task F3_on_a_member_shows_the_cabinet_s_Info_view_without_a_Windows_state()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        // H:pe-overlay: after the section B0; 100 bytes holding an MSCF of version 1.2 and a cabinet cut after 40
        // bytes; S:structural.
        byte[] unsigned = CabFixtures.B0().Build(), signed = CabFixtures.Signed();
        byte[] noise = new byte[100];
        "MSCF"u8.CopyTo(noise);
        noise[24] = 2;
        noise[25] = 1;
        unsigned.AsSpan(0, 40).CopyTo(noise.AsSpan(30));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(noise.AsSpan(30 + 8), 40);
        var image = PeTestBuilder.Build(overlay: [.. unsigned, .. noise, .. signed]);
        string path = Path.Combine(fixture.Files, "host.exe");
        File.WriteAllBytes(path, image.Bytes);
        Location host = ArchiveProvider.ForFile(path, ArchiveKind.EmbeddedCabinets);
        var tab = fixture.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, host);
        string unsignedName = $"overlay-{image.OverlayAt:X8}.cab";
        string signedName = $"overlay-{image.OverlayAt + unsigned.Length + noise.Length:X8}.cab";
        Assert.Equal([unsignedName, signedName], Enumerable.Range(0, tab.Listing.VisibleCount)
            .Select(index => tab.Listing.GetVisible(index)).Where(row => row.Kind != EntryKind.Parent)
            .Select(row => row.Name).Order(StringComparer.Ordinal));

        // The member's content is no local file: no Windows check and no state after one.
        await Check(signedName, CabUiText.Text(OperatingSystem.IsWindows() ? "CAB-S-33" : "CAB-S-30"));
        await Check(unsignedName, CabUiText.Text("CAB-S-34"));

        async Task Check(string name, string status)
        {
            Assert.True(tab.Listing.FocusName(name));
            var before = ViewerWindow.OpenWindows.ToHashSet();
            try
            {
                await fixture.Vm.ExecuteAsync(CommandIds.View);
                await ListingNotesUiTests.Wait(() => ViewerWindow.OpenWindows.Any(window =>
                    !before.Contains(window) && window.ReadyForRefresh));
                var viewer = Assert.Single(ViewerWindow.OpenWindows, window => !before.Contains(window));
                // The Info view opens by itself.
                Assert.True(Assert.Single(viewer.GetVisualDescendants().OfType<ToggleButton>(),
                    button => button.Content as string == "Info").IsChecked);
                Assert.StartsWith(CabUiText.Fill("CAB-D-01", [new("major", 1), new("minor", 3)]), viewer.InfoText);
                // Its one field "Status" is exactly the state of the table without a Windows result.
                var lines = System.Text.RegularExpressions.Regex.Matches(viewer.InfoText, "^ +Status +(.+)$",
                    System.Text.RegularExpressions.RegexOptions.Multiline);
                Assert.Equal(status, Assert.Single(lines).Groups[1].Value.TrimEnd((char)13));
            }
            finally
            {
                foreach (var viewer in ViewerWindow.OpenWindows.Where(window => !before.Contains(window)).ToArray())
                    viewer.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task F3_on_a_member_shows_the_cabinets_Info_view_without_a_Windows_state()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var fixture = await Fixture.Open(nativeWindowsOriginMarks: true);
        byte[] unsigned = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Build();
        byte[] signed = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0)
            .Sign(CabSignedFixture.Build).Build();
        string path = Path.Combine(fixture.Files, "host.exe");
        File.WriteAllBytes(path, PeTestBuilder.Build(resourceCabinet: unsigned, overlay: signed).Bytes);
        Location host = ArchiveProvider.ForFile(path, ArchiveKind.EmbeddedCabinets);
        var tab = fixture.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, host);
        string overlay = Assert.Single(Enumerable.Range(0, tab.Listing.VisibleCount)
                .Select(index => tab.Listing.GetVisible(index).Name),
            name => name.StartsWith("overlay-", StringComparison.Ordinal));

        await Check(overlay, OperatingSystem.IsWindows() ? "CAB-S-33" : "CAB-S-30");
        await Check("RCDATA-CABINET-1033.cab", "CAB-S-34");

        async Task Check(string name, string status)
        {
            Assert.True(tab.Listing.FocusName(name));
            var before = ViewerWindow.OpenWindows.ToHashSet();
            try
            {
                await fixture.Vm.ExecuteAsync(CommandIds.View);
                await ListingNotesUiTests.Wait(() => ViewerWindow.OpenWindows.Any(window =>
                    !before.Contains(window) && window.ReadyForRefresh));
                var viewer = Assert.Single(ViewerWindow.OpenWindows, window => !before.Contains(window));
                Assert.True(Assert.Single(viewer.GetVisualDescendants().OfType<ToggleButton>(),
                    button => button.Content as string == "Info").IsChecked);
                Assert.Contains(CabUiText.Text(status), viewer.InfoText);
            }
            finally
            {
                foreach (var viewer in ViewerWindow.OpenWindows.Where(window => !before.Contains(window)).ToArray())
                    viewer.Close();
            }
        }
    }
}
