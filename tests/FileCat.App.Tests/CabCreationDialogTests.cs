using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;

namespace FileCat.App.Tests;

public sealed class CabCreationDialogTests
{
    [AvaloniaFact]
    public async Task Every_method_window_and_level_gives_its_profile()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        var format = Box(dialog, "Archive format");
        var entries = format.Items.Cast<ArchiveCreationFormat>().ToArray();
        int cab = Array.FindIndex(entries, entry => entry.Format == ArchiveWriteFormat.Cab);
        Assert.Equal(ArchiveWriteFormat.Rar5, entries[cab - 1].Format);
        Assert.Equal(".cab", entries[cab].Extension);
        format.SelectedItem = entries[cab];
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), dialog.Selection?.Profile);
        Assert.EndsWith(".cab", dialog.Selection?.Path, StringComparison.OrdinalIgnoreCase);

        var method = Box(dialog, "CAB method");
        var window = Box(dialog, "LZX window");
        var level = Box(dialog, "Compression level");
        for (int index = 0; index < 7; index++)
        {
            window.SelectedIndex = index;
            for (int effort = 0; effort < 2; effort++)
            {
                level.SelectedIndex = effort;
                Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21 - index, 2 + effort),
                    dialog.Selection?.Profile);
            }
        }
        method.SelectedIndex = 1;
        for (int index = 0; index < 3; index++)
        {
            level.SelectedIndex = index;
            Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: index switch
            {
                0 => 2, 1 => 1, _ => 3,
            }), dialog.Selection?.Profile);
        }
        method.SelectedIndex = 2;
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), dialog.Selection?.Profile);
        method.SelectedIndex = 0;
        Assert.Equal(6, window.SelectedIndex);
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 15, 2), dialog.Selection?.Profile);
    }

    [AvaloniaFact]
    public async Task The_default_is_LZX_with_a_2_MiB_window_at_Normal()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        SelectCab(dialog);
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), dialog.Selection?.Profile);
    }

    [AvaloniaFact]
    public async Task Choices_follow_UI_TEXT_section_3_with_the_default_first()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        SelectCab(dialog);
        var method = Box(dialog, "CAB method");
        var window = Box(dialog, "LZX window");
        var level = Box(dialog, "Compression level");
        // CAB-P-08 and CAB-P-09 list the choices separated by semicolons; CAB-P-10 has a list for LZX and one for MSZIP.
        string[] levels = CabUiText.Text("CAB-P-10").Split(". ");
        Assert.Equal(2, levels.Length);
        Assert.Equal(Choices(CabUiText.Text("CAB-P-08")), Names(method));
        Assert.Equal(Choices(CabUiText.Text("CAB-P-09")), Names(window));
        Assert.Equal(Choices(levels[0], "For LZX: "), Names(level));
        Assert.All(new[] { method, window, level }, box => Assert.Equal(0, box.SelectedIndex));
        method.SelectedIndex = 1;
        Assert.Equal(Choices(levels[1], "For MSZIP: "), Names(level));
        Assert.Equal(0, level.SelectedIndex);

        static string[] Choices(string text, string prefix = "")
        {
            Assert.StartsWith(prefix, text, StringComparison.Ordinal);
            return text[prefix.Length..].Split("; ");
        }
    }

    [AvaloniaFact]
    public async Task The_level_stays_when_the_new_method_offers_it_and_becomes_Normal_otherwise()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        SelectCab(dialog);
        var method = Box(dialog, "CAB method");
        var level = Box(dialog, "Compression level");
        // LZX's Smaller is level 3, which MSZIP offers too.
        level.SelectedIndex = 1;
        method.SelectedIndex = 1;
        Assert.Equal("Smaller", level.SelectedItem?.ToString());
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 3), dialog.Selection?.Profile);
        // MSZIP's Fast is level 1, which LZX does not offer.
        level.SelectedIndex = 1;
        Assert.Equal("Fast", level.SelectedItem?.ToString());
        method.SelectedIndex = 0;
        Assert.Equal("Normal", level.SelectedItem?.ToString());
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), dialog.Selection?.Profile);
    }

    [AvaloniaFact]
    public async Task The_window_choice_survives_a_change_of_method_and_back()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        SelectCab(dialog);
        var method = Box(dialog, "CAB method");
        var window = Box(dialog, "LZX window");
        window.SelectedIndex = 3;
        Assert.Equal("256 KiB", window.SelectedItem?.ToString());
        method.SelectedIndex = 1;
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), dialog.Selection?.Profile);
        method.SelectedIndex = 0;
        Assert.Equal("256 KiB", window.SelectedItem?.ToString());
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 18, 2), dialog.Selection?.Profile);
    }

    [AvaloniaFact]
    public async Task Method_choices_and_rows_follow_the_CAB_text_and_state()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        var format = Box(dialog, "Archive format");
        format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>()
            .Single(entry => entry.Format == ArchiveWriteFormat.Cab);
        Dispatcher.UIThread.RunJobs();
        var method = Box(dialog, "CAB method");
        var window = Box(dialog, "LZX window");
        var level = Box(dialog, "Compression level");
        Assert.Equal(["LZX", "MSZIP", "Stored"], Names(method));
        Assert.Equal(["2 MiB", "1 MiB", "512 KiB", "256 KiB", "128 KiB", "64 KiB", "32 KiB"], Names(window));
        Assert.Equal(["Normal", "Smaller (much slower)"], Names(level));
        Assert.Equal(CabUiText.Text("CAB-P-04"), ToolTip.GetTip(method));
        Assert.Equal(CabUiText.Text("CAB-P-04"), AutomationProperties.GetHelpText(method));
        Assert.Equal(CabUiText.Text("CAB-P-05"), ToolTip.GetTip(window));
        Assert.Equal(CabUiText.Text("CAB-P-05"), AutomationProperties.GetHelpText(window));
        Assert.True(((Control)window.Parent!).IsVisible);
        Assert.False(((Control)Box(dialog, "Password protection").Parent!).IsVisible);

        level.SelectedIndex = 1;
        method.SelectedIndex = 1;
        Assert.Equal(["Normal", "Fast", "Smaller"], Names(level));
        Assert.Equal(2, level.SelectedIndex);
        Assert.False(((Control)window.Parent!).IsVisible);
        level.SelectedIndex = 1;
        method.SelectedIndex = 0;
        Assert.Equal(0, level.SelectedIndex);
        method.SelectedIndex = 2;
        Assert.False(((Control)level.Parent!).IsVisible);
        Assert.Contains(CabUiText.Text(OperatingSystem.IsWindows() ? "CAB-P-03" : "CAB-P-03u"),
            string.Join(' ', dialog.Content.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text)));
    }

    [AvaloniaFact]
    public async Task Measured_limits_refuse_LZX_before_the_job_and_follow_the_selected_method()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        var format = Box(dialog, "Archive format");
        format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>()
            .Single(entry => entry.Format == ArchiveWriteFormat.Cab);
        Dispatcher.UIThread.RunJobs();
        var method = Box(dialog, "CAB method");
        dialog.SetEstimate(new(1, 1_992_294_400, 1_992_294_400, "large.bin", true, LocalizedText.Rendered("partial")));
        Assert.False(dialog.CanConfirm);
        // CAB-OP-04 with {size} in the application's size wording (UI_TEXT section 1).
        Assert.Equal(CabUiText.Text("CAB-OP-04").Replace("{size}", "1.86 GB", StringComparison.Ordinal), Problem(dialog));
        method.SelectedIndex = 1;
        Assert.True(dialog.CanConfirm);
        method.SelectedIndex = 2;
        Assert.True(dialog.CanConfirm);
        method.SelectedIndex = 0;
        dialog.SetEstimate(new(1, 2_306_867_200, 0, "", true, LocalizedText.Rendered("partial")));
        Assert.False(dialog.CanConfirm);
        Assert.Equal(CabUiText.Text("CAB-OP-04").Replace("{size}", "2.15 GB", StringComparison.Ordinal), Problem(dialog));
        format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>()
            .Single(entry => entry.Format == ArchiveWriteFormat.Tar);
        Assert.True(dialog.CanConfirm);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pack_onto_an_existing_cabinet_asks_CAB_P_07_and_adds_with_the_Preserve_profile(bool signed)
    {
        var backend = new ArchiveTargetUpdateUiTests.Backend(ArchiveWriteFormat.Cab, 0);
        using var f = await Fixture.Open(customBackends: new([backend]));
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Cab);
        string target = f.Input("Archive path").Text!;
        var builder = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("old"u8.ToArray()))
            .AddFile("old.txt", 0, 0, 3);
        byte[] original = signed ? builder.Sign(CabSignedFixture.Build).Build() : builder.Build();
        if (DesktopReleaseFeatures.DestinationPanelReview)
            await Until(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        File.WriteAllBytes(target, original);
        f.Combo("CAB method").SelectedIndex = 1; // A new CAB would use MSZIP; this one must preserve Stored.
        f.Click("Pack");
        if (DesktopReleaseFeatures.DestinationPanelReview)
        {
            await Until(() => f.Button("Continue")?.IsEffectivelyEnabled == true);
            f.Click("Continue");
        }
        await Until(() => f.Button("Add") is not null);
        Assert.Contains("The files are compressed the way this cabinet already is", f.Text());
        Assert.Contains("the method and level chosen in the dialog are not used", f.Text());
        Assert.Equal(signed, f.Text().Contains("The change removes its signature", StringComparison.Ordinal));
        Assert.Empty(f.Services.Jobs.Jobs);

        f.Click("Add");
        await f.Complete(operation);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await Until(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), backend.Plan?.Profile);
        Assert.Single(backend.Plan!.Changes);
        Assert.Equal(original, File.ReadAllBytes(target)); // The recording backend observes dispatch only.
    }

    [AvaloniaFact]
    public async Task Refused_existing_CAB_keeps_the_draft_and_explains_the_set_member()
    {
        var backend = new ArchiveTargetUpdateUiTests.Backend(ArchiveWriteFormat.Cab, 0);
        using var f = await Fixture.Open(customBackends: new([backend]));
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Cab);
        string target = f.Input("Archive path").Text!;
        byte[] original = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1]))
            .AddFile("old.txt", 0, 0, 1).Set(13, 0, null, "", "next.cab", "disk").Build();
        if (DesktopReleaseFeatures.DestinationPanelReview)
            await Until(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        File.WriteAllBytes(target, original);
        f.Click("Pack");
        if (DesktopReleaseFeatures.DestinationPanelReview)
        {
            await Until(() => f.Button("Continue")?.IsEffectivelyEnabled == true);
            f.Click("Continue");
        }
        await Until(() => f.Button("Continue") is not null &&
            f.Text().Contains("Cannot update this archive", StringComparison.Ordinal));
        Assert.Contains(CabTexts.SetMember, f.Text());
        Assert.DoesNotContain("If it is password protected", f.Text());
        Assert.Contains(CabUiText.Text("CAB-P-06"), f.Text());
        Assert.False(f.Combo("CAB method").IsEnabled);
        Assert.False(f.Combo("LZX window").IsEnabled);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Equal(original, File.ReadAllBytes(target));
        f.Click("Cancel");
        await f.Complete(operation);
    }

    [AvaloniaFact]
    public async Task CAB_is_offered_after_RAR5_with_the_extension_cab()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        var format = Box(dialog, "Archive format");
        var entries = format.Items.Cast<ArchiveCreationFormat>().ToArray();
        int cab = Array.FindIndex(entries, entry => entry.Format == ArchiveWriteFormat.Cab);
        Assert.True(cab > 0);
        Assert.Equal(ArchiveWriteFormat.Rar5, entries[cab - 1].Format);
        // The entry's text, as the box shows it, is CAB-D-20.
        Assert.Equal(CabUiText.Text("CAB-D-20"), Names(format)[cab]);
        Assert.Equal(".cab", entries[cab].Extension);
        format.SelectedItem = entries[cab];
        Dispatcher.UIThread.RunJobs();
        Assert.EndsWith(Path.DirectorySeparatorChar + "archive.cab", dialog.Selection?.Path, StringComparison.Ordinal);

        // In the Pack dialog itself, the path generated for the focused a.txt.
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        string[] shown = Names(f.Combo("Archive format"));
        Assert.Equal(Array.IndexOf(shown, "RAR5") + 1, Array.IndexOf(shown, CabUiText.Text("CAB-D-20")));
        f.SelectFormat(ArchiveWriteFormat.Cab);
        Assert.EndsWith(Path.DirectorySeparatorChar + "a.cab", f.Input("Archive path").Text, StringComparison.Ordinal);
        f.Click("Cancel");
        await f.Complete(operation);
    }

    [AvaloniaFact]
    public async Task Rows_follow_the_method()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        var format = Box(dialog, "Archive format");
        var method = Box(dialog, "CAB method");
        var window = Box(dialog, "LZX window");
        var level = Box(dialog, "Compression level");
        Assert.False(RowOf(method).IsVisible);
        Assert.False(RowOf(window).IsVisible);
        format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>().Single(entry => entry.Format == ArchiveWriteFormat.Cab);
        Dispatcher.UIThread.RunJobs();
        string help = CabUiText.Text(OperatingSystem.IsWindows() ? "CAB-P-03" : "CAB-P-03u");
        string other = CabUiText.Text(OperatingSystem.IsWindows() ? "CAB-P-03u" : "CAB-P-03");
        // LZX, MSZIP, Stored: the window row for LZX only, the compression row for LZX and MSZIP.
        foreach (var (index, windowRow, compressionRow) in new[] { (0, true, true), (1, false, true), (2, false, false), (0, true, true) })
        {
            method.SelectedIndex = index;
            Dispatcher.UIThread.RunJobs();
            Assert.True(RowOf(method).IsVisible);
            Assert.Equal(windowRow, RowOf(window).IsVisible);
            Assert.Equal(compressionRow, RowOf(level).IsVisible);
            // The protection rows are hidden for CAB: the protection choice, the password, its confirmation and help.
            Assert.False(RowOf(Box(dialog, "Password protection")).IsVisible);
            Assert.False(((Control)RowOf(Input(dialog, "Archive password")).Parent!).IsVisible);
            Assert.Single(Texts(dialog), text => text.IsVisible && text.Text == help);
            Assert.DoesNotContain(Texts(dialog), text => text.Text == other);
        }
        // Another format hides the CAB rows and their text again.
        format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>().Single(entry => entry.Format == ArchiveWriteFormat.Tar);
        Dispatcher.UIThread.RunJobs();
        Assert.False(RowOf(method).IsVisible);
        Assert.False(RowOf(window).IsVisible);
        Assert.DoesNotContain(Texts(dialog), text => text.IsVisible && text.Text == help);
    }

    [AvaloniaFact]
    public async Task Names_tab_order_and_help_texts_are_those_of_UI_TEXT_section_3()
    {
        using var f = await Fixture.Open();
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Cab);
        var format = f.Combo("Archive format");
        var method = f.Combo("CAB method");
        var window = f.Combo("LZX window");
        var level = f.Combo("Compression level");
        // Labels and accessible names: CAB-P-01 and CAB-P-02.
        foreach (var (box, id) in new[] { (method, "CAB-P-01"), (window, "CAB-P-02") })
        {
            var (label, name) = Label(id);
            Assert.Equal(name, AutomationProperties.GetName(box));
            Assert.Equal(label, Assert.IsType<TextBlock>(((Panel)RowOf(box)).Children[0]).Text);
        }
        // CAB-P-04 and CAB-P-05: each the control's tooltip and its help text.
        Assert.Equal(CabUiText.Text("CAB-P-04"), ToolTip.GetTip(method));
        Assert.Equal(CabUiText.Text("CAB-P-04"), AutomationProperties.GetHelpText(method));
        Assert.Equal(CabUiText.Text("CAB-P-05"), ToolTip.GetTip(window));
        Assert.Equal(CabUiText.Text("CAB-P-05"), AutomationProperties.GetHelpText(window));

        // Tab from the format box: method, window, compression, the "What is included" expander, then the dialog's buttons
        // Pack and Cancel, in the order of the dialog's footer, which is every dialog's: Cancel, then the action.
        Assert.True(format.Focus(NavigationMethod.Tab));
        var expander = f.Window.GetVisualDescendants().OfType<Expander>().Single(value => AutomationProperties.GetName(value) == "What is included");
        Control[] expected = [method, window, level, expander, f.Button("Cancel")!, f.Button("Pack")!];
        foreach (var control in expected)
        {
            CabUi.Press(f, Key.Tab, PhysicalKey.Tab);
            var focused = f.Window.FocusManager?.GetFocusedElement() as Control;
            Assert.True(focused is not null && (ReferenceEquals(focused, control) || control.IsVisualAncestorOf(focused)),
                $"Tab reached {Describe(focused)}, not {Describe(control)}.");
        }

        // Alt+Down and F4 open each box.
        foreach (var box in new[] { method, window, level })
        {
            foreach (var (key, physical, modifiers) in new[] { (Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt), (Key.F4, PhysicalKey.F4, RawInputModifiers.None) })
            {
                Assert.True(box.Focus(NavigationMethod.Tab));
                Assert.False(box.IsDropDownOpen);
                CabUi.Press(f, key, physical, modifiers);
                Assert.True(box.IsDropDownOpen, $"{key} did not open {AutomationProperties.GetName(box)}.");
                box.IsDropDownOpen = false;
                Dispatcher.UIThread.RunJobs();
            }
        }

        // Changing the method keeps the focus on the method box, also when the window row disappears.
        Assert.True(method.Focus(NavigationMethod.Tab));
        CabUi.Press(f, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(1, method.SelectedIndex);
        Assert.False(RowOf(window).IsVisible);
        Assert.Same(method, f.Window.FocusManager?.GetFocusedElement());
        CabUi.Press(f, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(2, method.SelectedIndex);
        Assert.Same(method, f.Window.FocusManager?.GetFocusedElement());
        f.Click("Cancel");
        await f.Complete(operation);

        static string Describe(object? value) => value is Control control
            ? control.GetType().Name + " " + (AutomationProperties.GetName(control) is { Length: > 0 } name ? name : (control as ContentControl)?.Content)
            : value?.ToString() ?? "nothing";
    }

    [AvaloniaFact]
    public async Task Limits_that_the_measured_selection_breaks_show_in_the_problem_line()
    {
        using var f = await Fixture.Open();
        using var dialog = NewDialog(f.Files);
        var format = Box(dialog, "Archive format");
        format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>().Single(entry => entry.Format == ArchiveWriteFormat.Cab);
        Dispatcher.UIThread.RunJobs();
        var method = Box(dialog, "CAB method");
        Assert.Null(ProblemLine(dialog));
        Assert.True(dialog.CanConfirm);

        // More than 65,535 files: CAB-OP-01 with {count} = Files; a partial count above the limit shows it too.
        Shows(new(65_536, 1_000, 10, "a.bin", false, LocalizedText.Rendered("65,536 files")), CabUiText.Fill("CAB-OP-01", [new("count", 65_536L)]));
        Shows(new(70_000, 1_000, 10, "a.bin", true, LocalizedText.Rendered("At least 70,000 files")), CabUiText.Fill("CAB-OP-01", [new("count", 70_000L)]));
        // A file above 0x7FFF8000 bytes: CAB-OP-03 with {name} = LargestFileName.
        Shows(new(2, 0x7FFF8001, 0x7FFF8001, "videos/big.bin", false, LocalizedText.Rendered("2 files")),
            CabUiText.Fill("CAB-OP-03", [new("name", "videos/big.bin")]));
        // 2,200 MiB with LZX: CAB-OP-04 with {size} = Bytes in the size wording of UI_TEXT.md §1
        // (2,306,867,200 / 1,024^3 = 2.148… GB, "0.0#" below 10: "2.15 GB"); a partial count above the limit shows it too.
        string large = CabUiText.Fill("CAB-OP-04", [new("size", "2.15 GB")]);
        Shows(new(3, 2_306_867_200, 1_000_000_000, "large.bin", false, LocalizedText.Rendered("3 files")), large);
        Shows(new(3, 2_306_867_200, 1_000_000_000, "large.bin", true, LocalizedText.Rendered("At least 3 files")), large);
        // 1,900 MiB (1,992,294,400 / 1,024^3 = 1.855… GB): too much for LZX's worst case, not for MSZIP or Stored.
        Shows(new(2, 1_992_294_400, 1_000_000_000, "large.bin", false, LocalizedText.Rendered("2 files")), CabUiText.Fill("CAB-OP-04", [new("size", "1.86 GB")]));
        method.SelectedIndex = 1;
        Assert.Null(ProblemLine(dialog));
        Assert.True(dialog.CanConfirm);
        method.SelectedIndex = 2;
        Assert.Null(ProblemLine(dialog));
        Assert.True(dialog.CanConfirm);
        method.SelectedIndex = 0;
        Assert.NotNull(ProblemLine(dialog));
        Assert.False(dialog.CanConfirm);
        // The same estimates with another format selected show nothing.
        foreach (var other in new[] { ArchiveWriteFormat.Zip, ArchiveWriteFormat.Tar, ArchiveWriteFormat.SevenZip })
        {
            format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>().Single(entry => entry.Format == other);
            Dispatcher.UIThread.RunJobs();
            foreach (var estimate in new PackEstimateResult[] { new(65_536, 1_000, 10, "a.bin", false, LocalizedText.Rendered("x")),
                new(2, 0x7FFF8001, 0x7FFF8001, "videos/big.bin", false, LocalizedText.Rendered("x")), new(3, 2_306_867_200, 1_000_000_000, "large.bin", false, LocalizedText.Rendered("x")) })
            {
                dialog.SetEstimate(estimate);
                Assert.Null(ProblemLine(dialog));
                Assert.True(dialog.CanConfirm);
            }
        }

        // PackEstimate.Measure: the count, the summed bytes, the largest file and its path below the selection's folder.
        string selected = Directory.CreateDirectory(Path.Combine(f.Root, "selected")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(selected, "nested")).FullName;
        File.WriteAllBytes(Path.Combine(selected, "one.bin"), new byte[3]);
        File.WriteAllBytes(Path.Combine(selected, "two.bin"), new byte[5]);
        File.WriteAllBytes(Path.Combine(nested, "three.bin"), new byte[9]);
        var measured = PackEstimate.Measure([(selected, true)], f.Root, TestContext.Current.CancellationToken);
        Assert.Equal((3L, 17L, 9L, Path.Combine("nested", "three.bin"), false),
            (measured.Files, measured.Bytes, measured.LargestFile, measured.LargestFileName, measured.Partial));
        // The text the dialog showed before (plan §11.2 step 6): the count with its size, then the space it needs.
        Assert.StartsWith($"3 files ({Fmt.Size(17)}) to pack. Saving needs up to about {Fmt.Size(17 + (64L << 20))} of free space",
            measured.Text, StringComparison.Ordinal);
        string empty = Directory.CreateDirectory(Path.Combine(f.Root, "empty")).FullName;
        var none = PackEstimate.Measure([(empty, true)], f.Root, TestContext.Current.CancellationToken);
        Assert.Equal((0L, 0L, 0L, ""), (none.Files, none.Bytes, none.LargestFile, none.LargestFileName));

        void Shows(PackEstimateResult estimate, string line)
        {
            dialog.SetEstimate(estimate);
            Assert.Equal(line, ProblemLine(dialog));
            Assert.False(dialog.CanConfirm); // While a line is shown, Pack cannot be confirmed.
        }
    }

    [AvaloniaFact]
    public async Task Other_refusals_are_messages_of_the_job()
    {
        var backend = new CabRecordingBackend();
        using var f = await Fixture.Open(customBackends: new([backend]), nativeWindowsOriginMarks: true);
        var tab = f.Vm.ActiveTab!;

        // Folders without files: nothing in the dialog; the job fails with CAB-OP-09.
        Directory.CreateDirectory(Path.Combine(f.Files, "empty one"));
        Directory.CreateDirectory(Path.Combine(f.Files, "empty two", "inner"));
        tab.Listing.Refresh();
        await CabUi.Wait(() => tab.Listing.State == ListingState.Complete && !tab.Listing.IsRefreshing &&
            tab.Listing.FindStoreIndex("empty one") >= 0 && tab.Listing.FindStoreIndex("empty two") >= 0);
        tab.Listing.MarkNames(["empty one", "empty two"], true);
        var folders = await PackCab(f, "folders.cab");
        Assert.Equal(CabUiText.Text("CAB-OP-09"), Refusal(folders));
        tab.Listing.MarkNames(["empty one", "empty two"], false);

        // A name of 256 bytes with its folder: the folder "d" holding a file of 127 two-byte characters ("d/" and 254 bytes;
        // no file system holds a single name of 256 bytes). Nothing in the dialog; the job fails with CAB-OP-02, whose
        // {name} keeps the first 39 and the last 40 of its 129 characters around an ellipsis (UI_TEXT.md §1, C-UI-NAME).
        string file = new((char)0xE9, 127);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(f.Files, "d")).FullName, file), "x");
        tab.Listing.Refresh();
        await CabUi.Wait(() => tab.Listing.State == ListingState.Complete && !tab.Listing.IsRefreshing && tab.Listing.FindStoreIndex("d") >= 0);
        Assert.True(tab.Listing.FocusName("d"));
        var named = await PackCab(f, "named.cab");
        string shortened = "d/" + new string((char)0xE9, 37) + (char)0x2026 + new string((char)0xE9, 40);
        Assert.Equal(CabUiText.Fill("CAB-OP-02", [new("name", shortened), new("count", 256L)]), Refusal(named));
        Assert.Equal(0, backend.Rebuilds);
        Assert.Equal(0, backend.Reservations);
    }

    [AvaloniaFact]
    public async Task A_refused_update_shows_its_text_and_the_dialog_returns_with_CAB_P_06()
    {
        // The refusal is produced as in ArchiveTargetUpdateUiTests: its scripted assessment is the strict catalog, which
        // refuses R:ro04 (data after the cabinet that is not a signature); the target review attaches CAB-RO-04.
        var backend = new ArchiveTargetUpdateUiTests.Backend(ArchiveWriteFormat.Cab, 0);
        using var f = await Fixture.Open(customBackends: new([backend]));
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Cab);
        string target = f.Input("Archive path").Text!;
        byte[] original = CabFixtures.B0().Trailing([0x20]).Build();
        if (DesktopReleaseFeatures.DestinationPanelReview)
            await Until(() => f.Button("Pack")?.IsEffectivelyEnabled == true);
        File.WriteAllBytes(target, original);
        string help = CabUiText.Text(OperatingSystem.IsWindows() ? "CAB-P-03" : "CAB-P-03u");
        Assert.Contains(help, f.Text());
        f.Click("Pack");
        if (DesktopReleaseFeatures.DestinationPanelReview)
        {
            await Until(() => f.Button("Continue")?.IsEffectivelyEnabled == true);
            f.Click("Continue");
        }
        await Until(() => f.Button("Continue") is not null && f.Text().Contains("Cannot update this archive", StringComparison.Ordinal));
        string problem = "Cannot update this archive: " + CabUiText.Refusal("CAB-RO-04");
        Assert.Contains(problem, CabUi.Lines(f));
        Assert.DoesNotContain(CabUi.Lines(f), line => line.Contains("password", StringComparison.OrdinalIgnoreCase));
        // Shown again: CAB-P-06 in place of CAB-P-03, and the method, window and compression rows disabled.
        Assert.Contains(CabUiText.Text("CAB-P-06"), CabUi.Lines(f));
        Assert.DoesNotContain(CabUi.Lines(f), line => line == help);
        Assert.False(f.Combo("CAB method").IsEnabled);
        Assert.False(f.Combo("LZX window").IsEnabled);
        Assert.False(f.Combo("Compression level").IsEnabled);
        Assert.Empty(f.Services.Jobs.Jobs);
        Assert.Equal(original, File.ReadAllBytes(target));
        f.Click("Cancel");
        await f.Complete(operation);
        Assert.Empty(f.Services.Jobs.Jobs);
    }

    /// <summary>Pack of the selection into a new cabinet: nothing in the dialog, and the job it submits, finished.</summary>
    private static async Task<Job> PackCab(Fixture f, string name)
    {
        int before = f.Services.Jobs.Jobs.Count;
        var operation = f.Vm.ExecuteAsync(CommandIds.Pack);
        await f.Ready();
        f.SelectFormat(ArchiveWriteFormat.Cab);
        f.Input("Archive path").Text = Path.Combine(f.Files, name);
        // Once the selection is measured, the dialog shows no problem and Pack can be confirmed.
        await CabUi.Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true && f.Text().Contains("to pack.", StringComparison.Ordinal),
            () => CabUi.Screen(f));
        var problem = CabUi.Card(f)!.GetVisualDescendants().OfType<TextBlock>()
            .Single(value => AutomationProperties.GetAutomationId(value) == "Archive creation problem");
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(problem));
        Assert.False(problem.IsVisible, problem.Text);
        f.Click("Pack");
        await f.Complete(operation);
        Assert.Equal(before + 1, f.Services.Jobs.Jobs.Count);
        var job = f.Services.Jobs.Jobs.Last();
        await CabUi.Wait(() => job.State.IsFinished(), () => CabUi.Describe(job));
        Assert.False(File.Exists(Path.Combine(f.Files, name)));
        return job;
    }

    private static string Refusal(Job job)
    {
        Assert.Equal(JobState.Failed, job.State);
        Assert.Null(job.Decision);
        return Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Error).Message;
    }

    /// <summary>The label and accessible name UI_TEXT.md §3 gives a row ("CAB method:" ("CAB method"; CAB-P-01)).</summary>
    private static (string Label, string Name) Label(string id)
    {
        string text = File.ReadAllText(Path.Combine(CabUiText.RepositoryRoot, "docs", "design", "cab", "UI_TEXT.md"));
        var match = Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "\"([^\"]+)\" \\(\"([^\"]+)\"; " + id + "\\)"));
        return (match.Groups[1].Value, match.Groups[2].Value);
    }

    private static Control RowOf(Control control) => (Control)control.Parent!;

    private static TextBox Input(ArchiveCreationDialog dialog, string name) => dialog.Content.GetLogicalDescendants().OfType<TextBox>()
        .Single(value => AutomationProperties.GetName(value) == name);

    private static TextBlock[] Texts(ArchiveCreationDialog dialog) => dialog.Content.GetLogicalDescendants().OfType<TextBlock>().ToArray();

    /// <summary>The dialog's problem line (a polite live region), or null while it is hidden.</summary>
    private static string? ProblemLine(ArchiveCreationDialog dialog) => dialog.Content.GetLogicalDescendants().OfType<TextBlock>()
        .Single(value => AutomationProperties.GetAutomationId(value) == "Archive creation problem") is { IsVisible: true } line ? line.Text : null;

    private static async Task Until(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (watch.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("CAB Pack UI did not reach the expected state.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static ArchiveCreationDialog NewDialog(string root) => new(
        Path.Combine(root, "archive.zip"), LocalizedText.Rendered("one selected file"), ArchiveCreationFormat.All,
        _ => ArchiveJobAvailability.Ready);

    private static void SelectCab(ArchiveCreationDialog dialog)
    {
        var format = Box(dialog, "Archive format");
        format.SelectedItem = format.Items.Cast<ArchiveCreationFormat>().Single(entry => entry.Format == ArchiveWriteFormat.Cab);
        Dispatcher.UIThread.RunJobs();
    }

    private static ComboBox Box(ArchiveCreationDialog dialog, string name) =>
        dialog.Content.GetLogicalDescendants().OfType<ComboBox>()
            .Single(value => AutomationProperties.GetName(value) == name);

    private static string[] Names(ComboBox box) => box.Items.Cast<object>()
        .Select(value => value.ToString()!).ToArray();

    private static string Problem(ArchiveCreationDialog dialog) =>
        dialog.Content.GetLogicalDescendants().OfType<TextBlock>()
            .Single(value => value.IsVisible && value.Text?.StartsWith("FileCat cannot be sure", StringComparison.Ordinal) == true).Text!;
}
