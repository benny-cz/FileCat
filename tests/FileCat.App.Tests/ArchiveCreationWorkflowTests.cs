using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Shell;
using FileCat.Tests;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed partial class ArchiveCreationWorkflowTests
{
    private const string Secret = "  Public creation é e\u0301 🔐  ";

    [AvaloniaFact]
    public async Task Pack_panel_choices_keep_the_captured_locations_and_the_edited_filename()
    {
        Assert.SkipUnless(DesktopReleaseFeatures.DestinationPanelReview, "Use an H staging build.");
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string target = Directory.CreateDirectory(Path.Combine(f.Root, "pack-target")).FullName;
        string nextTab = Directory.CreateDirectory(Path.Combine(f.Root, "next-target")).FullName;
        var targetTab = f.Vm.Workspace.ActiveTarget!.ActiveTab!;
        targetTab.Navigate(Location.FileSystem(target));
        await Wait(() => targetTab.Listing.State == ListingState.Complete);
        var pending = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        var path = f.Input("Archive path");
        path.Text = Path.Join(target, "chosen.zip");
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        targetTab.Navigate(Location.FileSystem(nextTab));
        Button Choice(string role, string folder) => f.Window.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) is { } name && name.StartsWith(role, StringComparison.Ordinal) && name.Contains(folder, StringComparison.Ordinal));
        Choice("Source panel", f.Files).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(() => path.Text == Path.Join(f.Files, "chosen.zip") && f.Button("Pack")?.IsEffectivelyEnabled == true);
        Assert.Same(path, f.Window.FocusManager!.GetFocusedElement());
        Choice("Target panel", target).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(() => path.Text == Path.Join(target, "chosen.zip") && f.Button("Pack")?.IsEffectivelyEnabled == true);
        f.Click("Pack");
        await f.Complete(pending);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await Wait(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State);
        using var zip = ZipFile.OpenRead(Path.Join(target, "chosen.zip"));
        Assert.NotNull(zip.GetEntry("a.txt"));
        Assert.Empty(Directory.GetFileSystemEntries(nextTab));
    }

    [AvaloniaFact]
    public async Task Pack_requires_a_fresh_confirmation_if_the_destination_folder_is_replaced()
    {
        Assert.SkipUnless(DesktopReleaseFeatures.DestinationPanelReview, "Use an H staging build.");
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string target = Directory.CreateDirectory(Path.Combine(f.Root, "pack-target")).FullName;
        var pending = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.Input("Archive path").Text = Path.Join(target, "new.zip");
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        string retired = target + "-retained";
        Directory.Move(target, retired);
        Directory.CreateDirectory(target);
        f.Click("Pack");
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true &&
            f.Text().Contains("The archive path or writer changed", StringComparison.Ordinal));
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Empty(Directory.GetFileSystemEntries(retired));
        Assert.Empty(Directory.GetFileSystemEntries(target));
        f.Click("Cancel");
        await f.Complete(pending);
    }

    [AvaloniaFact]
    public async Task Pack_explains_the_current_linked_destination_and_refuses_a_late_junction()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && DesktopReleaseFeatures.LinkedArchiveReview, "Use a Windows G staging build.");
        using var links = new TemporaryLinkFixture();
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string direct = links.Dir("direct");
        string junction = links.FolderLink(Path.Combine(links.Root, "junction"), direct);
        string unrelated = links.Dir("unrelated");
        var pending = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.SevenZip);
        var path = f.Input("Archive path");
        path.Text = Path.Combine(junction, "capture.7z");
        await Wait(() => Refused(junction));
        Assert.False(f.Button("Pack")!.IsEffectivelyEnabled);
        Assert.Equal(ArchiveWriteFormat.SevenZip, Assert.IsType<ArchiveCreationFormat>(f.Combo("Archive format").SelectedItem).Format);

        path.Text = Path.Combine(direct, "capture.7z");
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        Assert.False(Refused(junction));
        f.Combo("Password protection").SelectedIndex = 2;
        f.Input("Archive password").Text = f.Input("Confirm archive password").Text = Secret;
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        string retained = Path.Combine(links.Root, "retained");
        Directory.Move(direct, retained);
        links.FolderLink(direct, unrelated);
        f.Click("Pack");
        await Wait(() => Refused(direct));
        Assert.False(f.Button("Pack")!.IsEffectivelyEnabled);
        Assert.Empty(f.Input("Archive password").Text!);
        Assert.Empty(f.Input("Confirm archive password").Text!);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Empty(Directory.GetFileSystemEntries(retained));
        Assert.Empty(Directory.GetFileSystemEntries(unrelated));
        f.Click("Cancel");
        await f.Complete(pending);

        bool Refused(string folder) => f.Text().Contains($"Destination {folder} is reached through a link", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Pack_estimate_retains_the_largest_relative_name_and_counted_sizes()
    {
        string root = Directory.CreateTempSubdirectory("filecat-cab-estimate-").FullName;
        try
        {
            string selected = Directory.CreateDirectory(Path.Combine(root, "selected")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(selected, "nested")).FullName;
            File.WriteAllBytes(Path.Combine(selected, "small.bin"), new byte[2]);
            File.WriteAllBytes(Path.Combine(nested, "large.bin"), new byte[9]);
            var result = PackEstimate.Measure([(selected, true)], root, TestContext.Current.CancellationToken);
            Assert.Equal(2, result.Files);
            Assert.Equal(11, result.Bytes);
            Assert.Equal(9, result.LargestFile);
            Assert.Equal(Path.Combine("nested", "large.bin"), result.LargestFileName);
            Assert.False(result.Partial);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    public static IEnumerable<object[]> Profiles()
    {
        foreach (var format in ArchiveCreationFormat.All)
            for (int mode = 0; mode < (format.Format is ArchiveWriteFormat.Rar5 or ArchiveWriteFormat.SevenZip ? 3 : 1); mode++)
                yield return [format.Format, mode];
    }

    [AvaloniaTheory, MemberData(nameof(Profiles))]
    public async Task Create_dialog_dispatches_explicit_formats_and_job_owned_passwords(ArchiveWriteFormat format, int mode)
    {
        using var f = await Fixture.Open(); var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready(); f.SelectFormat(format);
        if (mode != 0)
        { f.Combo("Password protection").SelectedIndex = mode; f.Input("Archive password").Text = Secret; f.Input("Confirm archive password").Text = Secret; }
        var passwordBox = f.Input("Archive password"); var repeatBox = f.Input("Confirm archive password");
        Assert.Equal('•', passwordBox.PasswordChar);
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true); f.Click("Pack"); await f.Complete(operation);
        var job = Assert.Single(f.Services.Jobs.Jobs); await Wait(() => job.State.IsFinished()); Dispatcher.UIThread.RunJobs();
        Assert.Equal(JobState.Completed, job.State); Assert.Equal("", passwordBox.Text); Assert.Equal("", repeatBox.Text);
        var definition = ArchiveCreationFormat.All.Single(value => value.Format == format);
        // A compressed single file keeps the whole file name (a.txt.gz); an archive uses the stem (a.tar.gz).
        string output = Path.Combine(f.Files, (definition.IsStandalone ? "a.txt" : "a") + definition.Extension);
        // Native jobs record the archive in its actual folder: a linked folder such as macOS /var is resolved.
        Assert.Equal(format == ArchiveWriteFormat.Zip ? output : ArchiveLocalPath.ResolveParent(output), job.Request.Archive!.ArchivePath);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(f.Files, "a.txt")));
        if (format == ArchiveWriteFormat.Zip)
        { Assert.Null(job.Request.Archive.Profile); using var zip = ZipFile.OpenRead(output); Assert.NotNull(zip.GetEntry("a.txt")); }
        else
        {
            var backend = f.Backends.Single(value => value.Format == format);
            Assert.Equal(format, backend.Plan!.Profile!.Format); Assert.Equal((ArchiveEncryptionMode)mode, backend.Plan.Profile.Encryption.Mode);
            Assert.Null(backend.Plan.Baseline); Assert.Single(backend.Plan.Changes);
            Assert.Equal(mode != 0, backend.SecretMatched);
            if (backend.Buffer is not null) Assert.All(backend.Buffer, character => Assert.Equal('\0', character));
        }
        foreach (var journal in Directory.GetFiles(f.Services.Paths.JournalDirectory, "*.fcj"))
        { string text = File.ReadAllText(journal); Assert.DoesNotContain(Secret, text); Assert.DoesNotContain(JsonSerializer.Serialize(Secret)[1..^1], text); }
    }

    [AvaloniaFact]
    public async Task Ordinary_composition_only_offers_registered_formats_and_cancel_clears_password_text()
    {
        using (var ordinary = await Fixture.Open(registered: false))
        {
            var operation = ordinary.Vm.ExecuteAsync(CommandIds.Pack); await ordinary.Ready();
            Assert.Equal(new[] { "ZIP" }, ordinary.Combo("Archive format").Items.Cast<object>().Select(value => value.ToString()));
            ordinary.Click("Cancel"); await ordinary.Complete(operation); Assert.Empty(ordinary.Services.Jobs.Jobs);
        }
        using var f = await Fixture.Open(); var pending = f.Vm.ExecuteAsync(CommandIds.Pack); await f.Ready(); f.SelectFormat(ArchiveWriteFormat.Rar5);
        f.Combo("Password protection").SelectedIndex = 2;
        var password = f.Input("Archive password"); var confirmation = f.Input("Confirm archive password"); password.Text = confirmation.Text = Secret;
        f.Click("Cancel"); await pending.WaitAsync(TimeSpan.FromSeconds(25), TestContext.Current.CancellationToken); Assert.Equal("", password.Text); Assert.Equal("", confirmation.Text); Assert.Empty(f.Services.Jobs.Jobs);
    }

    [AvaloniaFact]
    public async Task Pack_shows_the_reason_for_a_refused_archive_plan_before_starting_a_job()
    {
        using var f = await Fixture.Open();
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Tar);
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        var firstPack = f.Button("Pack");
        const string reason = "The systemd user session is missing cgroup delegation for CPU.";
        f.Backends.Single(backend => backend.Format == ArchiveWriteFormat.Tar).SubmissionAvailability = new(false, LocalizedText.Rendered(reason));

        f.Click("Pack");
        await Wait(() => f.Button("Pack") is { } current && !ReferenceEquals(current, firstPack));
        Assert.Contains(reason, f.Text());
        Assert.False(f.Button("Pack")!.IsEffectivelyEnabled);
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Cancel");
        await f.Complete(operation);
    }

    [AvaloniaFact]
    public async Task Alt_F5_keeps_the_format_and_path_when_the_dropdown_is_dismissed()
    {
        using var f = await Fixture.Open();
        Assert.True(f.Window.GetVisualDescendants().OfType<FileListControl>().First(list => list.Tab == f.Vm.ActiveTab).Focus());
        f.Window.KeyPress(Key.F5, RawInputModifiers.Alt, PhysicalKey.F5, null);
        f.Window.KeyRelease(Key.F5, RawInputModifiers.Alt, PhysicalKey.F5, null);
        await f.Ready();

        f.SelectFormat(ArchiveWriteFormat.TarZstd);
        string path = Path.Combine(f.Files, "chosen.tar.zst");
        f.Input("Archive path").Text = path;
        var format = f.Combo("Archive format");
        format.IsDropDownOpen = true;
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var backdrop = new Point(5, 5);
        for (int click = 0; click < 2; click++)
        {
            f.Window.MouseDown(backdrop, MouseButton.Left);
            f.Window.MouseUp(backdrop, MouseButton.Left);
            Assert.False(format.IsDropDownOpen);
            Assert.True(f.Vm.Dialogs.IsOpen);
        }
        Assert.Equal(ArchiveWriteFormat.TarZstd, Assert.IsType<ArchiveCreationFormat>(format.SelectedItem).Format);
        Assert.Equal(path, f.Input("Archive path").Text);
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Cancel");
        Assert.False(f.Vm.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public async Task Fixed_methods_are_visible_and_only_supported_levels_are_offered()
    {
        using var f = await Fixture.Open();
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        (ArchiveWriteFormat Format, string Method, bool HasLevels)[] cases =
        [
            (ArchiveWriteFormat.Tar, "Uncompressed", false),
            (ArchiveWriteFormat.TarGzip, "gzip (Deflate)", true),
            (ArchiveWriteFormat.Gzip, "gzip (Deflate)", true),
            (ArchiveWriteFormat.TarBzip2, "bzip2", false),
            (ArchiveWriteFormat.Bzip2, "bzip2", false),
            (ArchiveWriteFormat.TarZstd, "Zstandard", true),
            (ArchiveWriteFormat.Zstd, "Zstandard", true),
        ];
        foreach (var (format, method, hasLevels) in cases)
        {
            f.SelectFormat(format);
            Assert.Contains(f.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == method);
            Assert.False(f.Combo("Compression method").IsEffectivelyVisible);
            Assert.Equal(hasLevels, f.Combo("Compression level").IsEffectivelyVisible);
        }
        f.Click("Cancel");
        await f.Complete(operation);
    }

    [AvaloniaTheory]
    [InlineData(false, ArchiveRar5Compression.Best)]
    [InlineData(true, ArchiveRar5Compression.Store)]
    public async Task Rar5_dispatches_the_selected_method_and_level(bool store, ArchiveRar5Compression expected)
    {
        using var f = await Fixture.Open();
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Rar5);
        var method = f.Combo("Compression method");
        Assert.Equal("RAR5 compression", method.SelectedItem?.ToString());
        var level = f.Combo("Compression level");
        level.SelectedIndex = 4;
        if (store) method.SelectedIndex = 1;
        Assert.Equal(!store, level.IsEffectivelyVisible);
        f.Click("Pack");
        await f.Complete(operation);
        Assert.Equal((int)expected, Assert.Single(f.Services.Jobs.Jobs).Request.Archive!.Profile!.CompressionLevel);
    }

    [AvaloniaFact]
    public async Task Format_changes_only_replace_generated_suffixes_and_manual_conflicts_remain_editable()
    {
        using var f = await Fixture.Open(); var operation = f.Vm.ExecuteAsync(CommandIds.Pack); await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.TarGzip); Assert.EndsWith("a.tar.gz", f.Input("Archive path").Text);
        f.SelectFormat(ArchiveWriteFormat.TarBzip2); Assert.EndsWith("a.tar.bz2", f.Input("Archive path").Text);
        string manual = Path.Combine(f.Files, "manual.zip"); f.Input("Archive path").Text = manual;
        f.SelectFormat(ArchiveWriteFormat.SevenZip); Assert.Equal(manual, f.Input("Archive path").Text);
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == false);
        Assert.Contains("ends in .zip", f.Text()); Assert.Contains("Change the extension or choose ZIP.", f.Text()); Assert.Empty(f.Services.Jobs.Jobs);
        f.Input("Archive path").Text = Path.Combine(f.Files, "manual.7z");
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true); f.Click("Cancel"); await f.Complete(operation);
    }

    [AvaloniaTheory]
    [InlineData(ArchiveWriteFormat.Rar5)] [InlineData(ArchiveWriteFormat.SevenZip)]
    public async Task Existing_nonzip_targets_keep_the_creation_draft_and_never_become_replacement(ArchiveWriteFormat format)
    {
        using var f = await Fixture.Open(); var operation = f.Vm.ExecuteAsync(CommandIds.Pack); await f.Ready(); f.SelectFormat(format);
        bool reviewedDestination = DesktopReleaseFeatures.DestinationPanelReview;
        string target = f.Input("Archive path").Text!;
        if (!reviewedDestination) File.WriteAllText(target, "concurrent existing file");
        f.Combo("Password protection").SelectedIndex = 2; f.Input("Archive password").Text = f.Input("Confirm archive password").Text = Secret;
        var first = f.Button("Pack"); await Wait(() => first!.IsEffectivelyEnabled);
        if (reviewedDestination) File.WriteAllText(target, "concurrent existing file");
        f.Click("Pack");
        string action = "Pack";
        if (reviewedDestination)
        {
            action = "Continue";
            await Wait(() => f.Button(action)?.IsEffectivelyEnabled == true);
            Assert.Empty(f.Input("Archive password").Text!);
            Assert.Empty(f.Services.Jobs.Jobs);
            first = f.Button(action);
            f.Click(action);
        }
        await Wait(() => operation.IsCompleted || f.Button(action) is { } current && !ReferenceEquals(current, first) &&
            f.Text().Contains("filename already exists", StringComparison.Ordinal));
        if (operation.IsCompleted) await f.Complete(operation);
        Assert.False(operation.IsCompleted);
        Assert.Contains("filename already exists", f.Text());
        Assert.Equal(reviewedDestination ? "" : Secret, f.Input("Archive password").Text);
        Assert.Equal("concurrent existing file", File.ReadAllText(target)); Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Cancel"); await f.Complete(operation);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task Creation_keeps_the_captured_source_and_does_not_steal_focus_after_navigation(bool legacyZip)
    {
        using var f = await Fixture.Open(); var source = f.Vm.ActiveTab!;
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack); await f.Ready();
        if (!legacyZip) f.SelectFormat(ArchiveWriteFormat.Tar);
        string other = Directory.CreateDirectory(Path.Combine(f.Root, "other")).FullName;
        File.WriteAllText(Path.Combine(other, legacyZip ? "a.zip" : "a.tar"), "keep focus away from this name");
        File.WriteAllText(Path.Combine(other, "b.txt"), "keep focus here");
        source.Navigate(Location.FileSystem(other)); await Wait(() => source.Listing.State == ListingState.Complete);
        Assert.True(source.Listing.FocusName("b.txt")); f.Click("Pack"); await f.Complete(operation);
        var job = Assert.Single(f.Services.Jobs.Jobs); await Wait(() => job.State.IsFinished());
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(50); }
        Assert.Equal(Location.FileSystem(other), source.Location);
        Assert.True(source.Listing.TryGetFocused(out var focused)); Assert.Equal("b.txt", focused.Name);
        Assert.Equal(Path.Combine(f.Files, "a.txt"), Assert.Single(job.Request.Archive!.Changes).SourcePath);
        Assert.StartsWith(legacyZip ? f.Files : ArchiveLocalPath.ResolveDirectory(f.Files), job.Request.Archive.ArchivePath, StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(ArchiveWriteFormat.Rar5, "é", 513)]
    [InlineData(ArchiveWriteFormat.SevenZip, "x", 513)]
    public async Task Password_validation_preserves_exact_input_and_blocks_mismatch_or_encoded_overflow(ArchiveWriteFormat format, string unit, int count)
    {
        using var f = await Fixture.Open(); var operation = f.Vm.ExecuteAsync(CommandIds.Pack); await f.Ready(); f.SelectFormat(format);
        f.Combo("Password protection").SelectedIndex = 1;
        f.Input("Archive password").Text = Secret; f.Input("Confirm archive password").Text = Secret.Trim();
        // The format's destination check may still be running, with Pack off through it: wait for the reason itself.
        await Wait(() => f.Text().Contains("do not match", StringComparison.Ordinal)); Assert.False(Assert.IsType<Button>(f.Button("Pack")).IsEffectivelyEnabled);
        string oversized = string.Concat(Enumerable.Repeat(unit, count)); f.Input("Archive password").Text = f.Input("Confirm archive password").Text = oversized;
        Assert.Contains("encoded length", f.Text()); Assert.Equal(oversized, f.Input("Archive password").Text); Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Cancel"); await f.Complete(operation);
    }

    [AvaloniaFact]
    public async Task Every_7z_method_and_filter_maps_to_explicit_effective_options()
    {
        using var f = await Fixture.Open();
        using var dialog = new ArchiveCreationDialog(Path.Combine(f.Files,"matrix.zip"),LocalizedText.Rendered("one selected file"),ArchiveCreationFormat.All,_=>ArchiveJobAvailability.Ready);
        ComboBox Combo(string name) => dialog.Content.GetLogicalDescendants().OfType<ComboBox>().Single(value=>AutomationProperties.GetName(value)==name);
        var formats=Combo("Archive format");formats.SelectedItem=formats.Items.Cast<ArchiveCreationFormat>().Single(value=>value.Format==ArchiveWriteFormat.SevenZip);
        var methods = Combo("7z compression method"); var filters = Combo("7z preprocessing");
        Combo("7z dictionary").SelectedIndex=1;Combo("7z header compression").SelectedIndex=1;
        dialog.Content.GetLogicalDescendants().OfType<NumericUpDown>().Single().Value=17;
        ArchiveSevenZipCodec[] expectedMethods=[ArchiveSevenZipCodec.Lzma2,ArchiveSevenZipCodec.Lzma,ArchiveSevenZipCodec.Ppmd7,
            ArchiveSevenZipCodec.Bzip2,ArchiveSevenZipCodec.Deflate,ArchiveSevenZipCodec.Zstandard,ArchiveSevenZipCodec.Copy];
        for (int method = 0; method < methods.ItemCount; method++)
        for (int filter = 0; filter < filters.ItemCount; filter++)
        {
            methods.SelectedIndex = method; filters.SelectedIndex = filter; Dispatcher.UIThread.RunJobs();
            var profile=Assert.IsType<ArchiveWriteProfile>(dialog.Selection?.Profile);Assert.True(dialog.CanConfirm);
            Assert.Equal(expectedMethods[method],profile.SevenZip!.Codec);Assert.Equal((ArchiveSevenZipFilter)filter,profile.SevenZip.Filter);
            Assert.Equal(filter==1?17:1,profile.SevenZip.DeltaDistance);Assert.Equal(ArchiveSevenZipHeaderCompression.Raw,profile.SevenZip.HeaderCompression);
            Assert.Equal(expectedMethods[method] is ArchiveSevenZipCodec.Lzma or ArchiveSevenZipCodec.Lzma2?1<<20:8<<20,profile.DictionaryBytes);
            Assert.Equal(expectedMethods[method]==ArchiveSevenZipCodec.Copy?0:2,profile.CompressionLevel);
        }
    }

    [AvaloniaFact]
    public async Task Formats_the_destination_cannot_take_are_left_out_with_their_reason()
    {
        // Fedora 45 Workstation (btrfs home, 18 December 2026): only ZIP was offered, with nothing to say why.
        using var f = await Fixture.Open();
        const string reason = "Writing this archive format is not available on this drive: safe saving is not qualified for its filesystem.";
        TextBlock Note(ArchiveCreationDialog dialog) => dialog.Content.GetLogicalDescendants().OfType<TextBlock>()
            .Single(value => AutomationProperties.GetAutomationId(value) == "Formats not offered here");
        var zipOnly = ArchiveCreationFormat.All.Where(value => value.Format == ArchiveWriteFormat.Zip).ToArray();
        using (var dialog = new ArchiveCreationDialog(Path.Combine(f.Files, "matrix.zip"), LocalizedText.Rendered("one selected file"), zipOnly,
            plan => plan.ArchivePath.EndsWith(".zip", StringComparison.Ordinal) ? ArchiveJobAvailability.Ready : new(false, LocalizedText.Rendered(reason))))
        {
            Assert.True(Note(dialog).IsVisible);
            Assert.Equal("Other formats are not offered here. " + reason, Note(dialog).Text);
        }
        using (var dialog = new ArchiveCreationDialog(Path.Combine(f.Files, "matrix.zip"), LocalizedText.Rendered("one selected file"),
            ArchiveCreationFormat.All, _ => ArchiveJobAvailability.Ready))
            Assert.False(Note(dialog).IsVisible);
        // Ubuntu 26.04 ARM64 (18 December 2026): no writer at all for the other formats. The note gives the system's reason,
        // not the job refusal's "The archive was not changed".
        using (var dialog = new ArchiveCreationDialog(Path.Combine(f.Files, "matrix.zip"), LocalizedText.Rendered("one selected file"), zipOnly,
            plan => plan.ArchivePath.EndsWith(".zip", StringComparison.Ordinal) ? ArchiveJobAvailability.Ready : ArchiveJobAvailability.Unqualified))
            Assert.Equal("Other formats are not offered here. Writing this archive format is not available on this system yet: " +
                "its worker and safe-save support are not qualified here.", Note(dialog).Text);
    }

    [AvaloniaFact]
    public async Task CAB_options_and_early_limits_produce_the_requested_profile_and_refusals()
    {
        using var f = await Fixture.Open();
        using var dialog = new ArchiveCreationDialog(Path.Combine(f.Files, "matrix.zip"), LocalizedText.Rendered("one selected file"),
            ArchiveCreationFormat.All, _ => ArchiveJobAvailability.Ready);
        ComboBox Combo(string name) => dialog.Content.GetLogicalDescendants().OfType<ComboBox>()
            .Single(value => AutomationProperties.GetName(value) == name);
        var formats = Combo("Archive format");
        formats.SelectedItem = formats.Items.Cast<ArchiveCreationFormat>().Single(value => value.Format == ArchiveWriteFormat.Cab);
        Dispatcher.UIThread.RunJobs();
        var method = Combo("CAB method"); var window = Combo("LZX window"); var level = Combo("Compression level");
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), dialog.Selection?.Profile);
        Assert.Equal(CabUiText.Text("CAB-P-04"), ToolTip.GetTip(method));
        Assert.Equal(CabUiText.Text("CAB-P-05"), ToolTip.GetTip(window));
        window.SelectedIndex = 6;
        method.SelectedIndex = 1;
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), dialog.Selection?.Profile);
        level.SelectedIndex = 1;
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 1), dialog.Selection?.Profile);
        method.SelectedIndex = 0;
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 15, 2), dialog.Selection?.Profile);
        method.SelectedIndex = 2;
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), dialog.Selection?.Profile);
        Assert.False(((Control)level.Parent!).IsVisible);
        method.SelectedIndex = 0;

        dialog.SetEstimate(new(65_536, 0, 0, "", true, LocalizedText.Rendered("At least 65,536 files")));
        Assert.False(dialog.CanConfirm);
        Assert.Contains("A cabinet can hold at most 65,535 files.", Text());
        dialog.SetEstimate(new(1, 0, 0x7fff_8001, "large.dat", false, LocalizedText.Rendered("one file")));
        Assert.False(dialog.CanConfirm);
        Assert.Contains("“large.dat” is larger than a cabinet", Text());
        dialog.SetEstimate(new(1, 2_000_000_000, 2_000_000_000, "large.dat", false, LocalizedText.Rendered("one file")));
        Assert.False(dialog.CanConfirm);
        Assert.Contains("cannot be sure that this cabinet stays within", Text());
        dialog.SetEstimate(new(1, 7, 7, "a.txt", false, LocalizedText.Rendered("one file")));
        Assert.True(dialog.CanConfirm);
        dialog.MarkExistingTarget();
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), dialog.Selection?.Profile);
        Assert.False(method.IsEnabled); Assert.False(window.IsEnabled); Assert.False(level.IsEnabled);
        Assert.Contains(CabUiText.Text("CAB-P-06"), Text());

        string Text() => string.Join(' ', dialog.Content.GetLogicalDescendants().OfType<TextBlock>()
            .Select(item => item.Text));
    }

    // Multi-member creation and "Add" flows; the standalone formats have their own replacement workflow (ArchiveStandaloneUiTests).
    public static IEnumerable<object[]> NativeProfiles() => Profiles().Where(row => (ArchiveWriteFormat)row[0] != ArchiveWriteFormat.Zip &&
        !ArchiveStandalone.IsStandalone((ArchiveWriteFormat)row[0]));

    [AvaloniaTheory, MemberData(nameof(NativeProfiles))]
    public async Task Actual_confined_application_workers_create_from_the_real_format_and_password_dialog(ArchiveWriteFormat format, int mode)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_TXF_NATIVE") != "1")
            Assert.Skip("Run the explicit standard-user native creation UI lane.");
        var ct=TestContext.Current.CancellationToken;
        string assets=Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_APP_ASSETS")??throw new InvalidOperationException("Actual application assets are required.");
        // A package route lane checks that the installed or portable copy itself lets its workers read it.
        if(Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_PACKAGE_ROUTE")!="1")ArchiveAppContainer.ProvisionRuntimeReadAccess(assets);
        string executable=Path.Combine(assets,"FileCat.exe");
        var backends=new ArchiveJobBackends(ArchiveCreationFormat.All.Where(value=>value.Format!=ArchiveWriteFormat.Zip)
            .Select(value=>WindowsArchiveJobBackend.Create(value.Format,executable)));
        using var f=await Fixture.Open(customBackends:backends, nativeWindowsOriginMarks:true);
        string source=Path.Combine(f.Files,"a.txt");File.SetLastWriteTimeUtc(source,DateTime.UnixEpoch.AddSeconds(1700000000));
        // The mark a browser writes, ending in a NUL: FileCat refused it before I688, so no download could be packed.
        File.WriteAllText(source+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://example.test/r\r\nHostUrl=https://example.test/h\0");
        var operation=f.Vm.ExecuteAsync(CommandIds.Pack);await f.Ready();f.SelectFormat(format);
        if(mode!=0){f.Combo("Password protection").SelectedIndex=mode;f.Input("Archive password").Text=f.Input("Confirm archive password").Text=Secret;}
        await Wait(()=>f.Button("Pack")?.IsEffectivelyEnabled==true);f.Click("Pack");await f.Complete(operation);
        var job=Assert.Single(f.Services.Jobs.Jobs);await WaitForWorker(()=>job.State.IsFinished());
        Assert.True(job.State==JobState.Completed,job.State+": "+job.Summary+" "+JobIssue.Summarize(job.Issues));
        var plan=job.Request.Archive!;Assert.Equal(format,plan.Profile!.Format);Assert.Equal((ArchiveEncryptionMode)mode,plan.Profile.Encryption.Mode);
        var planning=new ArchiveJobPlanning(plan,ct);
        using var selected=ArchiveSelectionForest.Capture(planning.Sources,WindowsArchiveSelectionTree.Open,ct,planning.RetainedNameChars,planning.RetainedHeapBytes);
        var expected=planning.Review(null,selected,selected.Inputs,ct).CreatePlan(false,false,ct).Expected;
        byte[] bytes=File.ReadAllBytes(plan.ArchivePath);
        using var password=mode==0?null:new ArchiveJobPassword(Secret);
        var actual=await new ArchiveAssessmentClient((nonce,cpu)=>ArchiveAppContainer.StartAssessment(executable,nonce,cpu,2),protocolVersion:2)
            .AssessAsync(new(plan.Profile,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes))),()=>new MemoryStream(bytes,false),ct,password?.CreateGrant());
        Assert.Equal(expected.Digest,actual.Manifest.Digest);Assert.Equal("alpha",File.ReadAllText(source));
        using(var directory=WindowsArchiveDirectory.Open(f.Files))
        using(var file=directory.OpenSource(Path.GetFileName(plan.ArchivePath)))
            Assert.Equal(3,ArchiveWindowsOriginZone.Parse(((IArchiveRetainedFile)file).Observe(ct).Origin).DeclaredZone);
        Assert.Empty(JournalRecovery.Scan(f.Services.Paths.JournalDirectory));
        Assert.DoesNotContain(Directory.GetFiles(f.Files),path=>Path.GetFileName(path).StartsWith(".filecat-archive-",StringComparison.Ordinal));
        if(Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_CREATION_UI_EXPORT_ROOT") is { } export)
        {
            string folder=Path.Combine(export,$"format-{format}-mode-{mode}");Directory.CreateDirectory(folder);
            string name="ui-created"+ArchiveCreationFormat.All.Single(value=>value.Format==format).Extension;
            File.WriteAllBytes(Path.Combine(folder,name),bytes);
            File.WriteAllText(Path.Combine(folder,"ui-created.json"),JsonSerializer.Serialize(new {synthetic_public_vector=true,password=Secret,
                format=(int)format,mode,revision=Convert.ToHexString(SHA256.HashData(bytes)),features=Convert.ToHexString(expected.Features),
                members=expected.Members.Select(member=>new{name=member.Name,type=(int)member.Type,length=member.Length,sha256=member.Sha256,metadata=Convert.ToHexString(member.Metadata)})}));
        }
        await Wait(()=>f.Vm.ActiveTab!.Listing.State==ListingState.Complete);Dispatcher.UIThread.RunJobs();
        Assert.True(f.Vm.ActiveTab!.Listing.FocusName("b.txt"));
        var adding=f.Vm.ExecuteAsync(CommandIds.Pack);await f.Ready();f.SelectFormat(format);f.Input("Archive path").Text=plan.ArchivePath;
        if(mode!=0 && !DesktopReleaseFeatures.DestinationPanelReview)
        {
            // The protection setting used to create a new file must never convert an existing archive's mode.
            f.Combo("Password protection").SelectedIndex=mode==1?2:1;
            f.Input("Archive password").Text=f.Input("Confirm archive password").Text=Secret;
        }
        var updatePassword=f.Input("Archive password");var updateConfirmation=f.Input("Confirm archive password");
        string submit = DesktopReleaseFeatures.DestinationPanelReview ? "Continue" : "Pack";
        await Wait(()=>f.Button(submit)?.IsEffectivelyEnabled==true);
        if(mode!=0 && DesktopReleaseFeatures.DestinationPanelReview) updatePassword.Text=Secret;
        f.Click(submit);await Wait(()=>f.Button("Add") is not null);
        f.Click("Add");await f.Complete(adding);
        var added=Assert.Single(f.Services.Jobs.Jobs,value=>!ReferenceEquals(value,job));await WaitForWorker(()=>added.State.IsFinished());
        Assert.True(added.State==JobState.Completed,added.State+": "+added.Summary+" "+JobIssue.Summarize(added.Issues));
        var updatedPlan=added.Request.Archive!;Assert.NotNull(updatedPlan.NativeBaseline);Assert.NotNull(updatedPlan.ReviewedManifestDigest);
        if (format == ArchiveWriteFormat.Cab)
            Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), updatedPlan.Profile);
        else
            Assert.Equal(plan.Profile, updatedPlan.Profile);
        Assert.Equal("",updatePassword.Text);Assert.Equal("",updateConfirmation.Text);
        var baseline = format == ArchiveWriteFormat.Cab
            ? await new ArchiveAssessmentClient((nonce,cpu)=>ArchiveAppContainer.StartAssessment(executable,nonce,cpu,2),protocolVersion:2)
                .AssessAsync(new(updatedPlan.Profile!,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes))),
                    ()=>new MemoryStream(bytes,false),ct)
            : actual;
        var updatePlanning=new ArchiveJobPlanning(updatedPlan,ct);
        using var incoming=ArchiveSelectionForest.Capture(updatePlanning.Sources,WindowsArchiveSelectionTree.Open,ct,updatePlanning.RetainedNameChars,updatePlanning.RetainedHeapBytes);
        var updatedExpected=updatePlanning.Review(baseline,incoming,incoming.Inputs,ct).CreatePlan(false,false,ct).Expected;
        byte[] updatedBytes=File.ReadAllBytes(updatedPlan.ArchivePath);
        using var updateSecret=mode==0?null:new ArchiveJobPassword(Secret);
        var checkedUpdate=await new ArchiveAssessmentClient((nonce,cpu)=>ArchiveAppContainer.StartAssessment(executable,nonce,cpu,2),protocolVersion:2)
            .AssessAsync(new(updatedPlan.Profile!,updatedBytes.Length,Convert.ToHexString(SHA256.HashData(updatedBytes))),()=>new MemoryStream(updatedBytes,false),ct,updateSecret?.CreateGrant());
        Assert.Equal(updatedExpected.Digest,checkedUpdate.Manifest.Digest);Assert.Equal(new[]{"a.txt","b.txt"},checkedUpdate.Manifest.Members.Select(member=>member.Name));
        Assert.Equal("alpha",File.ReadAllText(source));Assert.Equal("beta",File.ReadAllText(Path.Combine(f.Files,"b.txt")));
        using(var directory=WindowsArchiveDirectory.Open(f.Files))
        using(var file=directory.OpenSource(Path.GetFileName(updatedPlan.ArchivePath)))
        {
            var after=((IArchiveRetainedFile)file).Observe(ct);Assert.Equal(updatedPlan.NativeBaseline!.Version.Identity,after.Version.Identity);
            Assert.Equal(3,ArchiveWindowsOriginZone.Parse(after.Origin).DeclaredZone);
        }
        Assert.Empty(JournalRecovery.Scan(f.Services.Paths.JournalDirectory));
        Assert.DoesNotContain(Directory.GetFiles(f.Files),path=>Path.GetFileName(path).StartsWith(".filecat-archive-",StringComparison.Ordinal));
        if(Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_UPDATE_UI_EXPORT_ROOT") is { } updateExport)
        {
            string folder=Path.Combine(updateExport,$"format-{format}-mode-{mode}");Directory.CreateDirectory(folder);
            string name="ui-updated"+ArchiveCreationFormat.All.Single(value=>value.Format==format).Extension;
            File.WriteAllBytes(Path.Combine(folder,name),updatedBytes);
            File.WriteAllText(Path.Combine(folder,"ui-updated.json"),JsonSerializer.Serialize(new{synthetic_public_vector=true,password=Secret,
                format=(int)format,mode,revision=Convert.ToHexString(SHA256.HashData(updatedBytes)),features=Convert.ToHexString(updatedExpected.Features),
                members=updatedExpected.Members.Select(member=>new{name=member.Name,type=(int)member.Type,length=member.Length,sha256=member.Sha256,metadata=Convert.ToHexString(member.Metadata)})}));
        }
        if (format == ArchiveWriteFormat.Cab)
            await VerifyCabDeleteAndTest(f, updatedPlan.ArchivePath,
                (nonce, cpu) => ArchiveAppContainer.StartAssessment(executable, nonce, cpu, 2));
    }

    private static Task Wait(Func<bool> condition) => Wait(condition, TimeSpan.FromSeconds(20));

    // A real worker's job spans its start, which may take the session's whole start-up allowance (a freshly installed
    // runtime that a busy computer scans): the installed routes lost first attempts to shorter waits (the second final
    // candidate's lost its first test of the run after 20 s).
    internal static readonly TimeSpan WorkerJobWait = ArchiveWorkerSession.StartupAllowance + TimeSpan.FromMinutes(1);

    private static Task WaitForWorker(Func<bool> condition) => Wait(condition, WorkerJobWait);

    private static async Task Wait(Func<bool> condition, TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        while (!condition()) { Dispatcher.UIThread.RunJobs(); if (watch.Elapsed > limit) throw new TimeoutException("Archive creation UI did not reach the expected state."); await Task.Delay(10); }
    }

    internal sealed class Fixture : IDisposable
    {
        internal required AppServices Services; internal required MainViewModel Vm; internal required MainWindow Window;
        internal required string Root; internal required RecordingBackend[] Backends;
        internal string Files => Path.Combine(Root, "files");
        private Border? Overlay => Window.GetVisualDescendants().OfType<Border>().LastOrDefault(value => value.Classes.Contains("backdrop"));
        internal Button? Button(string name) => Overlay?.GetVisualDescendants().OfType<Button>().FirstOrDefault(value => value.IsVisible && value.Content as string == name);
        internal void Click(string name)
        {
            // TextChanged is dispatched after Text is assigned. Deliver those events before a synthetic click,
            // as the real input loop does before accepting the next pointer or keyboard event.
            Dispatcher.UIThread.RunJobs(); Window.UpdateLayout();
            Assert.IsType<Button>(Button(name)).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        }
        internal TextBox? FindInput(string name) { Window.UpdateLayout(); return Window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(value => AutomationProperties.GetName(value) == name); }
        internal TextBox Input(string name) => FindInput(name) ?? throw new InvalidOperationException("Input is not attached: " + name);
        internal ComboBox Combo(string name) => Window.GetVisualDescendants().OfType<ComboBox>().Single(value => AutomationProperties.GetName(value) == name);
        internal string Text()
        {
            // A replacement dialog's buttons can attach before its scroll content completes layout.
            Window.UpdateLayout();
            return string.Join(" ", Window.GetVisualDescendants().OfType<TextBlock>().Where(value => value.IsVisible).Select(value => value.Text));
        }
        internal async Task Complete(Task operation)
        {
            try { await operation.WaitAsync(TimeSpan.FromSeconds(25), TestContext.Current.CancellationToken); }
            catch (TimeoutException error) { throw new TimeoutException("Creation command is pending. Visible text: " + Text(), error); }
        }
        // The dialog is up once its confirm button is. With destination review that button reads "Continue" as soon as
        // the destination check finds an archive at the suggested path, which can happen before the first look here.
        internal async Task Ready()
        {
            await Wait(() => Button("Pack") is not null || Button("Continue") is not null);
            Dispatcher.UIThread.RunJobs(); Window.UpdateLayout();
        }
        internal void SelectFormat(ArchiveWriteFormat format)
        {
            var box = Combo("Archive format"); box.SelectedItem = box.Items.Cast<ArchiveCreationFormat>().Single(value => value.Format == format);
            Dispatcher.UIThread.RunJobs(); Window.UpdateLayout();
        }
        internal static async Task<Fixture> Open(bool registered = true, ArchiveJobBackends? customBackends = null, bool nativeWindowsOriginMarks = false)
        {
            var backends = ArchiveCreationFormat.All.Where(value => value.Format != ArchiveWriteFormat.Zip).Select(value => new RecordingBackend(value.Format)).ToArray();
            var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(
                archiveBackends: customBackends ?? (registered ? new(backends) : null),
                nativeWindowsOriginMarks: nativeWindowsOriginMarks || DesktopReleaseFeatures.DestinationPanelReview);
            var fixture = new Fixture { Services = services, Vm = vm, Window = window, Root = root, Backends = backends };
            await Wait(() => vm.ActiveTab!.Listing.State == ListingState.Complete); Assert.True(vm.ActiveTab!.Listing.FocusName("a.txt")); return fixture;
        }
        public void Dispose()
        { ((OverlayDialogService)Vm.Dialogs).CancelAll(); AccessibilityTests.Close(Services, Window, Root); }
    }

    internal sealed class RecordingBackend(ArchiveWriteFormat format) : IArchiveJobBackend
    {
        public ArchiveWriteFormat Format => format;
        internal ArchivePlan? Plan; internal char[]? Buffer; internal bool SecretMatched;
        internal ArchiveJobAvailability SubmissionAvailability { get; set; } = ArchiveJobAvailability.Ready;
        public ArchiveJobAvailability Availability(ArchivePlan plan) => plan.Changes.Count == 0 ? ArchiveJobAvailability.Ready : SubmissionAvailability;
        public void Execute(ArchiveJobExecution execution)
        {
            Plan = execution.Plan;
            if (execution.Password is { } secret)
            {
                Buffer = (char[])typeof(ArchiveJobPassword).GetField("password", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(secret)!;
                using var grant = secret.CreateGrant(); SecretMatched = grant.UseOnce(value => value.SequenceEqual(Secret));
            }
            // Dispatch fixture only: codec/publication assertions live in the actual confined-worker UI lane.
            File.WriteAllText(Plan.ArchivePath, "owned UI dispatch fixture"); execution.Job.SetSummary(LocalizedText.Rendered("Creation dispatch observed."));
        }
    }
}
