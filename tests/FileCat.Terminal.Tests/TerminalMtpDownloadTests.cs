using System.Reflection;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

public sealed class TerminalMtpDownloadTests
{
    [Fact]
    public void Failed_device_refresh_keeps_prior_rows_and_reports_the_error_in_the_footer()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-refresh-failure");
        var device = new FixtureMtpProvider();
        OpenStorageRoot(fixture, device);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("photo.bin", StringComparison.Ordinal)), fixture.Frame());
        device.FailStorageListing = true;
        fixture.Key("R");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Refresh failed; prior device rows remain.",
            StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("photo.bin", fixture.Frame(), StringComparison.Ordinal);

        // The footer goes by the refresh that failed and not by the words of its message (T-35).
        var status = typeof(LocalTerminalSession).GetProperty("_status", BindingFlags.Instance | BindingFlags.NonPublic)!;
        const string words = "Reading the device listing again; no files are changed.";
        Assert.Equal(words, status.GetValue(fixture.Session)?.ToString());
        status.SetValue(fixture.Session, LocalizedText.Rendered(words));
        Assert.DoesNotContain("Refresh failed; prior device rows remain.", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains(words, fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Device_file_delete_requires_exact_word_and_escape_preserves_item_and_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-delete-review");
        var device = new FixtureMtpProvider { AllowDelete = true };
        OpenFile(fixture, device);
        fixture.Key("C");
        Assert.Contains("Review permanent deletion of this exact device file", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        // Enter and the word arrive while the review still checks (no frame takes its answer meanwhile): nothing happens.
        fixture.Key("F8");
        fixture.Key("Enter");
        Assert.Empty(fixture.Session!.Jobs);
        fixture.Session.OnPaste("delete");
        fixture.Key("Enter");
        Assert.Empty(fixture.Session.Jobs);
        Assert.Contains("DEVICE / DELETE ONE FILE PERMANENTLY", fixture.Frame(), StringComparison.Ordinal);
        // That word is cleared when the review is ready (C-01): it is typed again then.
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return fixture.Session.PageReadyForTests; }, TimeSpan.FromSeconds(10)),
            fixture.Frame());
        Assert.Empty(fixture.Session.Jobs);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session.OnPaste("DELETE");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Enter Delete", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("F3");
        string details = fixture.Frame();
        // The device path as the panel's location row shows it, each separator single (H-17).
        Assert.Contains(@"Test phone\Storage\photo.bin", details, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", details, StringComparison.Ordinal);
        Assert.Contains(device.ObjectId, details, StringComparison.Ordinal);
        Assert.Contains("storage-object", details, StringComparison.Ordinal);
        Assert.Contains("Esc List", details, StringComparison.Ordinal);
        // Esc goes back one level (M-56): to the review with the typed word; a second Esc closes it.
        fixture.Key("Escape");
        string back = fixture.Frame();
        Assert.Contains("DEVICE / DELETE ONE FILE PERMANENTLY", back, StringComparison.Ordinal);
        Assert.Contains("Type delete > DELETE", back, StringComparison.Ordinal);
        Assert.Contains("Esc Cancel", back, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("DEVICE / DELETE ONE FILE PERMANENTLY", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("original-object", device.ObjectId);
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61, 0xFF, 0x0A }, device.Bytes);
        Assert.Empty(fixture.Session.Jobs);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void A_word_typed_while_the_device_delete_review_still_checks_never_counts()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-delete-early-word");
        var device = new FixtureMtpProvider { AllowDelete = true };
        OpenFile(fixture, device);
        // F8 opens the review, which checks the device first; the word and Enter arrive before that check answers, as no
        // frame takes its answer meanwhile (C-01, core review round 2, #1).
        fixture.Key("F8");
        fixture.Session!.OnPaste("delete");
        fixture.Key("Enter");
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return fixture.Session.PageReadyForTests; }, TimeSpan.FromSeconds(10)),
            fixture.Frame());
        // Ready, the early word is gone, and Enter deletes nothing.
        Assert.DoesNotContain("Type delete > delete", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        for (int i = 0; i < 5; i++) fixture.Frame();
        Assert.Empty(fixture.Session.Jobs);
        Assert.Equal("original-object", device.ObjectId);
        // Typed now, it counts.
        fixture.Session.OnPaste("delete");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => fixture.Session.Jobs.Count == 1), fixture.Frame());
    }

    [Fact]
    public void A_word_pasted_before_the_device_deletes_first_frame_never_counts()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-delete-paste-first");
        var device = new FixtureMtpProvider { AllowDelete = true };
        OpenFile(fixture, device);
        // F8, the word pasted at once, and the review's check lands before any frame or key (C-01; review round 3, L10).
        fixture.Key("F8");
        fixture.Session!.OnPaste("delete");
        Thread.Sleep(500);
        fixture.Frame();
        Assert.True(fixture.Session.PageReadyForTests);
        fixture.Key("Enter");
        for (int i = 0; i < 5; i++) fixture.Frame();
        Assert.Empty(fixture.Session.Jobs);
        Assert.Equal("original-object", device.ObjectId);
    }

    [Fact]
    public void Device_file_delete_refuses_replaced_object_and_revoked_delete_capability()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-delete-refusal");
        var device = new FixtureMtpProvider { AllowDelete = true };
        OpenFile(fixture, device);
        device.ObjectId = "substituted-photo";
        fixture.Key("F8");
        fixture.Session!.OnPaste("DELETE");
        Assert.True(fixture.WaitFor(frame => frame.Contains("selected device file changed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Empty(fixture.Session.Jobs);
        fixture.Key("Escape");
        device.ObjectId = "original-object";
        fixture.Key("F8");
        // The word is typed once the review is ready: one typed before is cleared then (C-01).
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return fixture.Session.PageReadyForTests; }, TimeSpan.FromSeconds(10)),
            fixture.Frame());
        fixture.Session.OnPaste("DELETE");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        device.AllowDelete = false;
        Assert.Contains("listing or selection changed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Empty(fixture.Session.Jobs);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Device_rename_review_shows_full_bound_paths_and_escape_keeps_the_device_and_journal_unchanged()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-rename-review");
        var device = new FixtureMtpProvider { AllowRename = true };
        OpenFile(fixture, device);
        fixture.Key("C");
        Assert.Contains("Review rename of this exact device item", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("F2");
        Assert.Contains("DEVICE / RENAME ONE ITEM", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste("renamed-photo.bin");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Enter Rename", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("F3");
        string details = fixture.Frame();
        Assert.Contains(@"Test phone\Storage\photo.bin", details, StringComparison.Ordinal);
        Assert.Contains(@"Test phone\Storage\renamed-photo.bin", details, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", details, StringComparison.Ordinal);
        Assert.Contains(device.ObjectId, details, StringComparison.Ordinal);
        // Esc goes back one level (M-56): to the review with the typed name; a second Esc closes it.
        fixture.Key("Escape");
        string back = fixture.Frame();
        Assert.Contains("DEVICE / RENAME ONE ITEM", back, StringComparison.Ordinal);
        Assert.Contains("Name > renamed-photo.bin", back, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("DEVICE / RENAME ONE ITEM", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Session.Jobs);
        Assert.Empty(fixture.Journals());
        Assert.Equal("original-object", device.ObjectId);
    }

    [Fact]
    public void Device_rename_refuses_replaced_object_or_revoked_rename_capability_before_submission()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-rename-refusal");
        var device = new FixtureMtpProvider { AllowRename = true };
        OpenFile(fixture, device);
        device.ObjectId = "substituted-photo";
        fixture.Key("F2");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste("new-name.bin");
        Assert.True(fixture.WaitFor(frame => frame.Contains("selected device item changed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Empty(fixture.Session.Jobs);
        fixture.Key("Escape");
        device.ObjectId = "original-object";
        fixture.Key("F2");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session.OnPaste("new-name.bin");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        device.AllowRename = false;
        Assert.Contains("listing or selection changed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Empty(fixture.Session.Jobs);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Local_file_to_device_review_shows_both_paths_and_escape_keeps_disk_and_journal_unchanged()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-upload-review");
        string local = Path.Join(fixture.Source, "local-photo.bin");
        byte[] bytes = [0x00, 0x41, 0xFF, 0x0A];
        File.WriteAllBytes(local, bytes);
        var device = new FixtureMtpProvider { AllowUpload = true };
        OpenDeviceAsTarget(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / TO DEVICE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Existing names SKIP", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("F3");
        string details = fixture.Frame();
        string sourceLines = string.Concat(details.Split('\n')
            .SkipWhile(line => !line.Contains("SOURCE · exact local file", StringComparison.Ordinal)).Skip(1)
            .TakeWhile(line => !line.Contains("DESTINATION · proposed device item", StringComparison.Ordinal))
            .Select(line => line.Trim()));
        Assert.Contains(local, sourceLines, StringComparison.Ordinal);
        Assert.Contains(@"Test phone\Storage\local-photo.bin", details, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", details, StringComparison.Ordinal);
        // Esc goes back one level (M-56): to the review's list; a second Esc closes it.
        fixture.Key("Escape");
        string back = fixture.Frame();
        Assert.Contains("COPY / TO DEVICE", back, StringComparison.Ordinal);
        Assert.Contains("Esc Cancel", back, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("COPY / TO DEVICE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(local));
        Assert.Empty(fixture.Session!.Jobs);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void An_Enter_pressed_while_the_device_upload_review_captures_asks_first_once_it_is_ready()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-upload-held");
        File.WriteAllBytes(Path.Join(fixture.Source, "local-photo.bin"), [0x00, 0x41, 0xFF, 0x0A]);
        var device = new FixtureMtpProvider { AllowUpload = true };
        OpenDeviceAsTarget(fixture, device);
        // F5 opens the review, which captures first; a held Enter arrives meanwhile (C-01, core review round 2, #1).
        fixture.Key("F5");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / TO DEVICE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Session!.Jobs);
        // Ready, its Enter asks first; the held key started nothing.
        fixture.Key("Enter");
        Assert.Equal("Start the device upload? Y starts it, Esc goes back.", fixture.Session.OpenQuestionForTests);
        Assert.Empty(fixture.Session.Jobs);
        fixture.Key("Y");
        Assert.True(fixture.WaitFor(_ => fixture.Session.Jobs.Count == 1), fixture.Frame());
    }

    [Fact]
    public void Device_upload_includes_hidden_marks_by_default_and_F4_submits_only_the_effective_roots()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-hidden-upload");
        File.WriteAllText(Path.Join(fixture.Source, "a.bin"), "alpha");
        File.WriteAllText(Path.Join(fixture.Source, "b.bin"), "beta");
        File.WriteAllText(Path.Join(fixture.Source, "local-photo.bin"), "other");
        OpenDeviceAsTarget(fixture, new FixtureMtpProvider { AllowUpload = true });
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Session!.OnKey(new KeyChord("/", KeyMods.None), "/"); fixture.Type("a.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin 1/3", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Selected 3 roots", StringComparison.Ordinal) &&
            frame.Contains("Hidden marks IN", StringComparison.Ordinal) && frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Selected 1 root ", StringComparison.Ordinal) &&
            frame.Contains("Hidden marks OUT", StringComparison.Ordinal) && frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Selected 3 roots", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Selected 1 root ", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        var job = Assert.Single(fixture.Session!.Jobs);
        Assert.Equal("a.bin", Assert.Single(job.Request.Sources).Name);
        Assert.Equal("alpha", File.ReadAllText(Path.Join(fixture.Source, "a.bin")));
        Assert.Equal("beta", File.ReadAllText(Path.Join(fixture.Source, "b.bin")));
    }

    [Fact]
    public void Device_upload_with_only_hidden_marks_disables_start_when_F4_excludes_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-hidden-empty");
        File.WriteAllText(Path.Join(fixture.Source, "local-photo.bin"), "original");
        OpenDeviceAsTarget(fixture, new FixtureMtpProvider { AllowUpload = true });
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Session!.OnKey(new KeyChord("/", KeyMods.None), "/"); fixture.Type("nothing-matches"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("0/1", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Selected 1 root ", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F4");
        Assert.Contains("Selected 0 roots", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Contains("No visible source remains", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Empty(fixture.Session!.Jobs);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
        Assert.Equal("original", File.ReadAllText(Path.Join(fixture.Source, "local-photo.bin")));
    }

    [Fact]
    public void Local_folder_to_device_review_maps_every_child_and_escape_leaves_source_and_journal_untouched()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-tree-review");
        string root = Directory.CreateDirectory(Path.Join(fixture.Source, "Tree")).FullName;
        string nested = Directory.CreateDirectory(Path.Join(root, "nested")).FullName;
        byte[] original = [0x41, 0x00, 0xFF, 0x0A];
        File.WriteAllBytes(Path.Join(nested, "deep.bin"), original);
        File.WriteAllText(Path.Join(root, "first.txt"), "first\n");
        File.WriteAllText(Path.Join(fixture.Source, "local-photo.bin"), "other");
        var device = new FixtureMtpProvider { AllowUpload = true, AllowCreate = true };
        OpenDeviceAsTarget(fixture, device);
        fixture.Key("Home"); fixture.Key("Down");
        Assert.Contains("Tree", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / TO DEVICE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("4 reviewed items", narrow, StringComparison.Ordinal);
        Assert.Contains("folders MERGE", narrow, StringComparison.Ordinal);
        fixture.Key("F3");
        Assert.Contains(@"Test phone\Storage\Tree", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Right"); fixture.Key("Right");
        string details = fixture.Frame();
        Assert.Contains(@"Test phone\Storage\Tree\nested", details, StringComparison.Ordinal);
        fixture.Key("Right");
        details = fixture.Frame();
        Assert.Contains("deep.bin", details, StringComparison.Ordinal);
        Assert.Contains(@"Test phone\Storage\Tree\nested\deep.bin", details, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", details, StringComparison.Ordinal);
        device.AllowCreate = false;
        Assert.Contains("Copy unavailable", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Empty(fixture.Session!.Jobs);
        fixture.Key("Escape");
        Assert.Equal(original, File.ReadAllBytes(Path.Join(nested, "deep.bin")));
        Assert.Empty(fixture.Session!.Jobs);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Local_folder_to_device_requires_folder_creation_and_rejects_links_before_a_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-tree-refusal");
        string root = Directory.CreateDirectory(Path.Join(fixture.Source, "Tree")).FullName;
        string outside = Path.Join(fixture.Source, "outside.txt");
        File.WriteAllText(outside, "outside");
        File.WriteAllText(Path.Join(fixture.Source, "local-photo.bin"), "other");
        File.CreateSymbolicLink(Path.Join(root, "link.txt"), outside);
        var device = new FixtureMtpProvider { AllowUpload = true };
        OpenDeviceAsTarget(fixture, device);
        fixture.Key("Home"); fixture.Key("Down"); fixture.Key("F5");
        Assert.Contains("cannot create folders", fixture.Frame(), StringComparison.Ordinal);
        device.AllowCreate = true;
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("unsupported link", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Empty(fixture.Session!.Jobs);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
        Assert.Equal("outside", File.ReadAllText(outside));
    }

    [Fact]
    public void Device_list_as_target_refuses_file_upload_before_a_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-upload-root");
        File.WriteAllText(Path.Join(fixture.Source, "local-photo.bin"), "sample");
        var session = fixture.Start();
        session.RegisterMtpForTests(new FixtureMtpProvider { AllowUpload = true });
        fixture.Key("Tab");
        fixture.Key("L", KeyMods.Ctrl); fixture.Key("U", KeyMods.Ctrl); session.OnPaste("mtp:"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Test phone", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab"); fixture.Key("End"); fixture.Key("F5");
        Assert.Contains("TARGET device unchanged: open a storage", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(session.Jobs);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Ctrl_G_lists_the_actions_of_a_device_panel_and_no_marks()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-actions");
        OpenFile(fixture, new FixtureMtpProvider());
        fixture.Key("G", KeyMods.Ctrl);
        Assert.Equal("Panels > Actions", fixture.Stack);
        var entries = fixture.Session!.ActionsForTests;
        Assert.Contains(entries, entry => entry.Key == "R");
        Assert.Contains(entries, entry => entry.Key == "O");
        // A device panel refuses marks, working sets and the edit and hex-save lists.
        Assert.DoesNotContain(entries, entry => entry.Key is "+" or "-" or "*" or "U" or "W" or "Y" or "E");
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void Device_folder_create_review_names_exact_storage_and_cancels_without_a_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-create-folder");
        var device = new FixtureMtpProvider { AllowCreate = true };
        OpenFile(fixture, device);
        fixture.Key("F7");
        fixture.Session!.OnPaste("Review Room");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DEVICE / CREATE FOLDER", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains(@"Parent Test phone\Storage", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains(@"Create Test phone\Storage\Review Room", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("Enter Create", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Empty(fixture.Session.Jobs);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Device_folder_create_refuses_bad_name_and_revoked_capability_without_a_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private device fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-create-refusal");
        var device = new FixtureMtpProvider { AllowCreate = true };
        OpenFile(fixture, device);
        fixture.Key("F7");
        fixture.Session!.OnPaste("valid-name");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste("wrong/name");
        Assert.Contains("without a slash", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Empty(fixture.Session.Jobs);
        device.AllowCreate = false;
        Assert.Contains("listing changed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Empty(fixture.Session.Jobs);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Reviewed_device_file_copy_writes_exact_local_bytes_and_a_completed_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-copy");
        var device = new FixtureMtpProvider();
        OpenFile(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / DEVICE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("COPY / DEVICE", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Contains("Enter Copy", fixture.Frame(60, 18), StringComparison.Ordinal);
        string review = fixture.Frame();
        // The device folder as the panel's location row shows it, each separator single (H-17).
        Assert.Contains(@"COPY / DEVICE  1 item from Test phone\Storage", review, StringComparison.Ordinal);
        Assert.Contains(@"From  ""Test phone\Storage""", review, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", review, StringComparison.Ordinal);
        Assert.Contains(fixture.Destination, review, StringComparison.Ordinal);
        fixture.Key("F3");
        Assert.Contains("original-object", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("Listed bytes  5", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F3");
        fixture.Key("Enter");
        string output = Path.Join(fixture.Destination, "photo.bin");
        Assert.True(fixture.WaitIdle(() => File.Exists(output) && fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(device.Bytes, File.ReadAllBytes(output));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"kind\":\"Extract\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(fixture.Destination, ".fc-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Device_copy_conflict_decision_keeps_the_existing_local_file_and_publishes_a_new_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-conflict");
        string original = Path.Join(fixture.Destination, "photo.bin");
        File.WriteAllText(original, "OLD");
        var device = new FixtureMtpProvider();
        OpenFile(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => fixture.Session!.Jobs.Any(job => job.State == JobState.AwaitingDecision)), fixture.Frame());
        fixture.Key("F12"); fixture.Key("Enter");
        Assert.Contains("photo.bin", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("K");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            fixture.Session!.Jobs.All(job => job.State.IsFinished())), fixture.Frame());
        Assert.Equal("OLD", File.ReadAllText(original));
        Assert.Equal(2, Directory.GetFiles(fixture.Destination, "*.bin").Length);
        Assert.Contains(Directory.GetFiles(fixture.Destination, "*.bin").Where(path => path != original),
            path => File.ReadAllBytes(path).SequenceEqual(device.Bytes));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }

    [Fact]
    public void Device_object_changed_while_conflict_waits_cannot_publish_after_keep_both_answer()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-conflict-race");
        string original = Path.Join(fixture.Destination, "photo.bin");
        File.WriteAllText(original, "OLD");
        var device = new FixtureMtpProvider();
        OpenFile(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => fixture.Session!.Jobs.Any(job => job.State == JobState.AwaitingDecision)), fixture.Frame());
        device.ObjectId = "substituted-after-question";
        fixture.Key("F12"); fixture.Key("Enter"); fixture.Key("K");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            fixture.Session!.Jobs.All(job => job.State.IsFinished())), fixture.Frame());
        Assert.Equal("OLD", File.ReadAllText(original));
        Assert.Single(Directory.GetFiles(fixture.Destination, "*.bin"));
        Assert.DoesNotContain("\"op\":\"publish\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }

    [Fact]
    public void Changed_device_object_after_review_refuses_before_creating_destination()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-changed");
        var device = new FixtureMtpProvider();
        OpenFile(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        device.ObjectId = "substituted-object";
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "photo.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Failed\"", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("\"op\":\"publish\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Cancel_during_device_read_leaves_no_published_file_and_records_the_outcome()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-cancel");
        var device = new FixtureMtpProvider { BlockRead = true };
        OpenFile(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(device.ReadEntered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), fixture.Frame());
        fixture.Key("F12"); fixture.Key("C");
        device.ContinueRead.Set();
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            fixture.Session!.Jobs.All(job => job.State.IsFinished())), fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "photo.bin")));
        Assert.Empty(Directory.GetFiles(fixture.Destination, ".fc-*", SearchOption.AllDirectories));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Canceled\"", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("\"op\":\"publish\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_device_folder_copy_walks_nested_objects_into_the_exact_local_tree()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-folder");
        var device = new FixtureMtpProvider();
        OpenFolder(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / DEVICE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("COPY / DEVICE", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("F3");
        Assert.Contains("album-object", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("folder contents are checked as copied", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F3"); fixture.Key("Enter");
        string album = Path.Join(fixture.Destination, "Album");
        string cover = Path.Join(album, "cover.bin");
        string nested = Path.Join(album, "inner", "photo.bin");
        Assert.True(fixture.WaitIdle(() => File.Exists(cover) && File.Exists(nested) && fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(device.CoverBytes, File.ReadAllBytes(cover));
        Assert.Equal(device.NestedBytes, File.ReadAllBytes(nested));
        Assert.Equal(2, Directory.GetFiles(album, "*", SearchOption.AllDirectories).Length);
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(fixture.Destination, ".fc-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Existing_local_folder_merges_and_asks_about_its_conflicting_file()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-folder-merge");
        string album = Directory.CreateDirectory(Path.Join(fixture.Destination, "Album")).FullName;
        string original = Path.Join(album, "cover.bin");
        File.WriteAllText(original, "OLD");
        var device = new FixtureMtpProvider();
        OpenFolder(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("folders MERGE", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => fixture.Session!.Jobs.Any(job => job.State == JobState.AwaitingDecision)), fixture.Frame());
        Assert.Equal(device.NestedBytes, File.ReadAllBytes(Path.Join(album, "inner", "photo.bin")));
        fixture.Key("F12"); fixture.Key("Enter"); fixture.Key("K");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            fixture.Session!.Jobs.All(job => job.State.IsFinished())), fixture.Frame());
        Assert.Equal("OLD", File.ReadAllText(original));
        Assert.Contains(Directory.GetFiles(album, "cover*.bin"), path =>
            path != original && File.ReadAllBytes(path).SequenceEqual(device.CoverBytes));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }

    [Fact]
    public void Whole_device_storage_is_discoverable_and_copies_into_its_own_local_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-storage");
        var device = new FixtureMtpProvider();
        OpenStorageRoot(fixture, device);
        Assert.Contains("F5 Copy to local", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("C");
        Assert.Contains("Review copying storage, files or folders", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / DEVICE", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F3");
        Assert.Contains("storage-object", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F3"); fixture.Key("Enter");
        string storage = Path.Join(fixture.Destination, "Storage");
        string photo = Path.Join(storage, "photo.bin");
        string nested = Path.Join(storage, "Album", "inner", "photo.bin");
        Assert.True(fixture.WaitIdle(() => File.Exists(photo) && File.Exists(nested) && fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(device.Bytes, File.ReadAllBytes(photo));
        Assert.Equal(device.NestedBytes, File.ReadAllBytes(nested));
        Assert.Equal(device.CoverBytes, File.ReadAllBytes(Path.Join(storage, "Album", "cover.bin")));
        Assert.Equal(3, Directory.GetFiles(storage, "*", SearchOption.AllDirectories).Length);
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }

    [Fact]
    public void Substituted_device_folder_after_review_refuses_without_a_local_counterpart()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-folder-replaced");
        var device = new FixtureMtpProvider();
        OpenFolder(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        device.AlbumObjectId = "substituted-album";
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(Directory.Exists(Path.Join(fixture.Destination, "Album")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Failed\"", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("\"op\":\"publish\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Changed_nested_folder_after_listing_cannot_create_that_target_but_other_files_report_partial_copy()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private transfer fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("mtp-nested-replaced");
        var device = new FixtureMtpProvider { ReplaceInnerAfterListing = true };
        OpenFolder(fixture, device);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            fixture.Session!.Jobs.All(job => job.State.IsFinished())), fixture.Frame());
        string album = Path.Join(fixture.Destination, "Album");
        Assert.False(Directory.Exists(Path.Join(album, "inner")));
        Assert.Equal(device.CoverBytes, File.ReadAllBytes(Path.Join(album, "cover.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.DoesNotContain("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"op\":\"publish\"", journal, StringComparison.Ordinal);
        var job = Assert.Single(fixture.Session!.Jobs);
        Assert.Equal(JobRootOutcome.Failed, job.RootOutcomeAt(0));
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("folder cannot be opened", StringComparison.Ordinal));
    }

    private static void OpenFolder(TerminalSessionFixture fixture, FixtureMtpProvider device)
    {
        OpenFile(fixture, device);
        fixture.Key("Up");
    }

    private static void OpenFile(TerminalSessionFixture fixture, FixtureMtpProvider device)
    {
        OpenStorageRoot(fixture, device);
        fixture.Key("Enter");
        // The target panel can hold a file of the same name, so the name alone does not say that the device's list is there.
        Assert.True(fixture.WaitListed("photo.bin"), fixture.Frame());
        fixture.Key("End");
    }

    private static void OpenStorageRoot(TerminalSessionFixture fixture, FixtureMtpProvider device)
    {
        var session = fixture.Start();
        session.RegisterMtpForTests(device);
        fixture.Key("L", KeyMods.Ctrl); fixture.Key("U", KeyMods.Ctrl); session.OnPaste("mtp:"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Test phone", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Storage", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
    }

    private static void OpenDeviceAsTarget(TerminalSessionFixture fixture, FixtureMtpProvider device)
    {
        var session = fixture.Start();
        session.RegisterMtpForTests(device);
        Assert.True(fixture.WaitFor(frame => frame.Contains("local-photo.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("L", KeyMods.Ctrl); fixture.Key("U", KeyMods.Ctrl); session.OnPaste("mtp:"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Test phone", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Storage", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("photo.bin", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("End");
    }

    private sealed record SourceTag(string SourceIdentity) : IProviderSourceIdentity;

    private sealed class FixtureMtpProvider : ResourceProvider, ISelectedSourceReview,
        FileCat.Platform.Windows.Mtp.IMtpMutationDestination
    {
        internal byte[] Bytes { get; } = [0x41, 0x00, 0x61, 0xFF, 0x0A];
        internal byte[] CoverBytes { get; } = [0x43, 0x4F, 0x56, 0x45, 0x52];
        internal byte[] NestedBytes { get; } = [0x4E, 0x00, 0x45, 0x53, 0x54];
        internal string ObjectId = "original-object";
        internal string AlbumObjectId = "album-object";
        internal string InnerObjectId = "inner-object";
        internal bool ReplaceInnerAfterListing;
        internal bool BlockRead;
        internal bool AllowCreate;
        internal bool AllowUpload;
        internal bool AllowRename;
        internal bool AllowDelete;
        internal bool FailStorageListing;
        internal readonly ManualResetEventSlim ReadEntered = new(false);
        internal readonly ManualResetEventSlim ContinueRead = new(false);
        private const long Modified = 638_000_000_000_000_000;
        public override string Scheme => Schemes.Mtp;
        public override string GetDisplayPath(Location location) => location.Session is null ? "Phones and cameras" :
            location.Path.Length == 0 ? "Test phone" : "Test phone\\" + location.Path.Replace('/', '\\');
        public override Location? GetParent(Location location) => location.Session is null ? null :
            location.Path.Length == 0 ? new Location(Schemes.Mtp, "") :
            new Location(Schemes.Mtp, location.Path.Contains('/') ? location.Path[..location.Path.LastIndexOf('/')] : "", session: "fixture");
        public override LocationCapabilities GetCapabilities(Location location) => location.Session is not null
            ? LocationCapabilities.Enumerate | LocationCapabilities.ReadContent |
              (AllowCreate && location.Path.Length > 0 ? LocationCapabilities.CreateDirectory : 0)
              | (AllowUpload && location.Path.Length > 0 ? LocationCapabilities.TransferTarget : 0)
              | (AllowRename && location.Path.Length > 0 ? LocationCapabilities.Rename : 0)
              | (AllowDelete && location.Path.Length > 0 ? LocationCapabilities.Delete : 0)
            : LocationCapabilities.Enumerate;
        public string CaptureDestinationIdentity(Location folder, LocationCapabilities needed, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if ((GetCapabilities(folder) & needed) != needed || folder.Path != "Storage")
                throw new IOException("The test storage no longer accepts new folders.");
            return "storage-object";
        }
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (FailStorageListing && location.Path == "Storage")
                throw new IOException("The test phone disconnected during refresh.");
            if (location.Session is null) sink.AddBatch([new EntryData("Test phone", EntryKind.Drive, -1, 0)]);
            else if (location.Path.Length == 0) sink.AddBatch([new EntryData("Storage", EntryKind.Directory, -1, 0)
                { Tag = new SourceTag("storage-object") }]);
            else if (location.Path == "Storage") sink.AddBatch([
                new EntryData("Album", EntryKind.Directory, -1, Modified) { Tag = new SourceTag(AlbumObjectId) },
                new EntryData("photo.bin", EntryKind.File, Bytes.Length, Modified) { Tag = new SourceTag(ObjectId) }]);
            else if (location.Path == "Storage/Album")
            {
                sink.AddBatch([
                    new EntryData("inner", EntryKind.Directory, -1, Modified) { Tag = new SourceTag(InnerObjectId) },
                    new EntryData("cover.bin", EntryKind.File, CoverBytes.Length, Modified) { Tag = new SourceTag("cover-object") }]);
                if (ReplaceInnerAfterListing) InnerObjectId = "substituted-inner";
            }
            else if (location.Path == "Storage/Album/inner") sink.AddBatch([
                new EntryData("photo.bin", EntryKind.File, NestedBytes.Length, Modified) { Tag = new SourceTag("nested-photo-object") }]);
            return Task.CompletedTask;
        }
        public override Location? GetChildLocation(Location parent, in EntryData entry) => entry.Kind switch
        {
            EntryKind.Drive => new Location(Schemes.Mtp, "", session: "fixture"),
            EntryKind.Directory => new Location(Schemes.Mtp,
                parent.Path.Length == 0 ? entry.Name : parent.Path + "/" + entry.Name, session: "fixture"),
            EntryKind.Parent => GetParent(parent),
            _ => null,
        };
        public override Location? GetChildLocation(ItemRef item)
        {
            string? expected = (item.Parent.Path, item.Name) switch
            {
                ("", "Storage") => "storage-object",
                ("Storage", "Album") => AlbumObjectId,
                ("Storage/Album", "inner") => InnerObjectId,
                _ => null,
            };
            return item.ProviderSourceIdentity == expected ?
                GetChildLocation(item.Parent, new EntryData(item.Name, item.Kind)) : null;
        }
        public bool MatchesSelectedSources(IReadOnlyList<ItemRef> items, CancellationToken ct) =>
            items.All(item => item.ProviderSourceIdentity is not null) && SelectedSourceReview.Matches(this, items, ct);
        public override IContentSource OpenContent(ItemRef item)
        {
            var (identity, bytes) = (item.Parent.Path, item.Name) switch
            {
                ("Storage", "photo.bin") => (ObjectId, Bytes),
                ("Storage/Album", "cover.bin") => ("cover-object", CoverBytes),
                ("Storage/Album/inner", "photo.bin") => ("nested-photo-object", NestedBytes),
                _ => throw new FileNotFoundException("The device object is missing."),
            };
            if (item.ProviderSourceIdentity != identity) throw new IOException("The device object changed.");
            IContentSource source = new MemoryContentSource(item.Name, bytes);
            return BlockRead ? new BlockingContent(source, ReadEntered, ContinueRead) : source;
        }
    }

    private sealed class BlockingContent(IContentSource inner, ManualResetEventSlim entered, ManualResetEventSlim release)
        : IContentSource
    {
        public string DisplayName => inner.DisplayName;
        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public string? LocalPath => inner.LocalPath;
        public ContentRevision? GetRevision() => inner.GetRevision();
        public int Read(long offset, Span<byte> buffer)
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new IOException("The private test read was never released.");
            return inner.Read(offset, buffer);
        }
        public void Dispose() => inner.Dispose();
    }
}
