using System.Collections.Concurrent;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Core.Threading;
using FileCat.Transfers;

namespace FileCat.Application.Tests;

public sealed class LocalCopyDraftTests
{
    [Theory]
    [InlineData(ConflictPolicy.Skip)]
    [InlineData(ConflictPolicy.KeepBothRenameIncoming)]
    public async Task Pane_review_handles_a_hard_link_to_a_marked_source(ConflictPolicy choice)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Uses an ordinary Linux hard-link fixture."); return; }
        using var fixture = new Fixture();
        string source = Path.Join(fixture.Source, "a.bin"), alias = Path.Join(fixture.Destination, "a.bin");
        using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/ln")
            { ArgumentList = { "--", source, alias } })!)
        {
            await link.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, link.ExitCode);
        }
        await fixture.LoadAsync();
        fixture.Listing.MarkNames(["a.bin", "b.bin"], true);
        using var draft = fixture.Capture();
        var replace = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder,
            Options: new(ConflictPolicy.Replace), ReviewSameItem: true));
        Assert.False(replace.IsPrepared);
        Assert.Contains("its own source", replace.Problem);
        var review = await draft.PrepareAsync(replace.Input with { Options = new(choice) });
        Assert.True(review.IsPrepared, review.Problem);
        bool keepBoth = choice == ConflictPolicy.KeepBothRenameIncoming;
        Assert.Equal(keepBoth ? 2 : 1, review.RootCount);
        Assert.Equal(keepBoth ? "a (2).bin" : "b.bin", Path.GetFileName(draft.MappingAt(review, 0).Destination));
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([0x41, 0, 0x61], File.ReadAllBytes(source));
        Assert.Equal([0x41, 0, 0x61], File.ReadAllBytes(alias));
        Assert.Equal([0x42, 0, 0x62], File.ReadAllBytes(Path.Join(fixture.Destination, "b.bin")));
        Assert.Equal(keepBoth, File.Exists(Path.Join(fixture.Destination, "a (2).bin")));
    }

    [Fact]
    public async Task Pane_review_explains_a_same_folder_move_and_allows_an_explicit_case_change()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Uses the ordinary Linux reviewed rename adapter."); return; }
        using var fixture = new Fixture();
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        var noop = await draft.PrepareAsync(new(Path.Join(fixture.Source, "."), LocalCopyDestinationMode.IntoFolder,
            Kind: JobKind.Move, ReviewSameItem: true));
        Assert.False(noop.IsPrepared);
        Assert.Contains("already in this folder", noop.Problem);
        Assert.Empty(fixture.Jobs.Jobs);
        var rename = await draft.PrepareAsync(noop.Input with
        {
            DestinationText = Path.Join(fixture.Source, "A.bin"), Mode = LocalCopyDestinationMode.ExactName,
        });
        Assert.True(rename.IsPrepared, rename.Problem);
        var job = draft.Submit(rename, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(File.Exists(Path.Join(fixture.Source, "a.bin")));
        Assert.Equal([0x41, 0, 0x61], File.ReadAllBytes(Path.Join(fixture.Source, "A.bin")));
    }

    [Fact]
    public async Task Portable_windows_adapter_refuses_folder_copy_before_submitting_an_unbound_tree()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows native folder admission."); return; }
        using var fixture = new Fixture();
        string folder = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        File.WriteAllBytes(Path.Join(folder, "child.bin"), [0x41]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.False(review.IsPrepared);
        Assert.Contains("bound source tree", review.Problem, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { }));
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(folder, "child.bin")));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Empty(Directory.GetFiles(fixture.Journals));
    }

    [Fact]
    public async Task Linux_folder_merge_refuses_a_replaced_reviewed_destination_before_writing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed folder merge."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41]);
        string target = Directory.CreateDirectory(Path.Join(fixture.Destination, "folder")).FullName;
        File.WriteAllBytes(Path.Join(target, "sentinel.bin"), [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        Assert.Equal(1, review.ExistingRelativeFolderCount);
        Assert.True(draft.MappingAt(review, 0).MergesDirectory);
        fixture.Jobs.MaxConcurrent = 0;
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        Assert.Equal(review.ExistingAncestor, fixture.Destination);
        Assert.Equal(fixture.Jobs.FileOperations.GetFileIdentity(target),
            job.Request.ExpectedDestinationChildren![target].Identity);
        Directory.Move(target, target + ".reviewed");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Join(target, "sentinel.bin"), [0x22]);
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(target + ".reviewed", "sentinel.bin")));
        Assert.Equal([0x22], File.ReadAllBytes(Path.Join(target, "sentinel.bin")));
        Assert.False(File.Exists(Path.Join(target, "incoming.bin")));
        Assert.False(File.Exists(Path.Join(target + ".reviewed", "incoming.bin")));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type is "copy-artifact" or "copy-directory");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Linux_folder_copy_refuses_changed_child_membership_or_identity_before_creating_output(bool addChild)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed folder source."); return; }
        using var fixture = new Fixture();
        string folder = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        string child = Path.Join(folder, "item.bin");
        File.WriteAllBytes(child, [0x41]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        fixture.Jobs.MaxConcurrent = 0;
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        Assert.Equal(fixture.Jobs.FileOperations.GetFileIdentity(child),
            job.Request.ExpectedSourceEntries![child].Identity);
        DateTime folderTime = Directory.GetLastWriteTimeUtc(folder);
        if (addChild) File.WriteAllBytes(Path.Join(folder, "late.bin"), [0x22]);
        else
        {
            DateTime childTime = File.GetLastWriteTimeUtc(child);
            File.Move(child, Path.Join(fixture.Source, "reviewed-item.bin"));
            File.WriteAllBytes(child, [0x22]);
            File.SetLastWriteTimeUtc(child, childTime);
        }
        Directory.SetLastWriteTimeUtc(folder, folderTime);
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal(addChild ? [0x41] : [0x22], File.ReadAllBytes(child));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type is "copy-artifact" or "copy-directory");
    }

    [Fact]
    public async Task Linux_folder_copy_preserves_its_link_skip_while_binding_regular_children()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed folder links."); return; }
        using var fixture = new Fixture();
        string folder = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        File.WriteAllBytes(Path.Join(folder, "item.bin"), [0x41]);
        File.CreateSymbolicLink(Path.Join(folder, "shortcut"), "item.bin");
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(fixture.Destination, "folder", "item.bin")));
        Assert.Null(new FileInfo(Path.Join(fixture.Destination, "folder", "shortcut")).LinkTarget);
        Assert.Equal("item.bin", new FileInfo(Path.Join(folder, "shortcut")).LinkTarget);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("link", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Linux_folder_copy_refuses_a_new_occupant_of_the_reviewed_free_name(bool occupantIsFile)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed folder copy."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41]);
        string target = Path.Join(fixture.Destination, "folder");
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        Assert.Equal(0, review.ExistingTargetCount);
        Assert.False(draft.MappingAt(review, 0).MergesDirectory);
        fixture.Jobs.MaxConcurrent = 0;
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        Assert.Contains(target, job.Request.ExpectedAbsentDestinationDirectories!);
        if (occupantIsFile) File.WriteAllBytes(target, [0x22]);
        else
        {
            Directory.CreateDirectory(target);
            File.WriteAllBytes(Path.Join(target, "sentinel.bin"), [0x22]);
        }
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.Equal([0x22], File.ReadAllBytes(occupantIsFile ? target : Path.Join(target, "sentinel.bin")));
        if (!occupantIsFile) Assert.False(File.Exists(Path.Join(target, "incoming.bin")));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type is "copy-artifact" or "copy-directory");
    }

    [Fact]
    public async Task Linux_folder_merge_refuses_a_reviewed_destination_that_disappeared()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed folder merge."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41]);
        string target = Directory.CreateDirectory(Path.Join(fixture.Destination, "folder")).FullName;
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        fixture.Jobs.MaxConcurrent = 0;
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        Directory.Delete(target);
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.False(Directory.Exists(target));
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type is "copy-artifact" or "copy-directory");
    }

    [Fact]
    public async Task Linux_nested_folder_merge_uses_both_reviewed_directories_and_preserves_existing_bytes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed nested merge."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41, 0x00, 0x61]);
        string target = Directory.CreateDirectory(Path.Join(fixture.Destination, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(target, "sentinel.bin"), [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        Assert.Equal(2, review.ExistingRelativeFolderCount);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        Assert.Contains(source, job.Request.ExpectedSourceDirectories!.Keys);
        Assert.Contains(target, job.Request.ExpectedDestinationChildren!.Keys);
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(Path.Join(target, "incoming.bin")));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(target, "sentinel.bin")));
        Assert.Equal("Completed", fixture.ReadJournal()[^1].Get("state"));
    }

    [Fact]
    public async Task Linux_nested_merge_refuses_a_substituted_reviewed_folder_before_child_copy()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed nested merge."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41]);
        string target = Directory.CreateDirectory(Path.Join(fixture.Destination, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(target, "sentinel.bin"), [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        fixture.Jobs.MaxConcurrent = 0;
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        Directory.Move(target, target + ".reviewed");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Join(target, "sentinel.bin"), [0x22]);
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(target + ".reviewed", "sentinel.bin")));
        Assert.Equal([0x22], File.ReadAllBytes(Path.Join(target, "sentinel.bin")));
        Assert.False(File.Exists(Path.Join(target, "incoming.bin")));
        Assert.False(File.Exists(Path.Join(target + ".reviewed", "incoming.bin")));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type is "copy-artifact" or "copy-directory");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Linux_nested_folder_refuses_a_new_occupant_of_its_reviewed_free_name(bool directory)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed nested folder."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41]);
        Directory.CreateDirectory(Path.Join(fixture.Destination, "folder"));
        string target = Path.Join(fixture.Destination, "folder", "nested");
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        Assert.Equal(1, review.NewRelativeFolderCount);
        fixture.Jobs.MaxConcurrent = 0;
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        Assert.Contains(target, job.Request.ExpectedAbsentDestinationDirectories!);
        if (directory) Directory.CreateDirectory(target);
        else File.WriteAllBytes(target, [0x22]);
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.False(File.Exists(Path.Join(target, "incoming.bin")));
        if (directory) Assert.Empty(Directory.GetFileSystemEntries(target));
        else Assert.Equal([0x22], File.ReadAllBytes(target));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type is "copy-artifact" or "copy-directory");
    }

    [Fact]
    public async Task Linux_nested_merge_refuses_a_replaced_source_directory_even_when_the_root_still_matches()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed nested source."); return; }
        using var fixture = new Fixture();
        string sourceRoot = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        string nested = Directory.CreateDirectory(Path.Join(sourceRoot, "nested")).FullName;
        File.WriteAllBytes(Path.Join(nested, "incoming.bin"), [0x41]);
        string target = Directory.CreateDirectory(Path.Join(fixture.Destination, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(target, "sentinel.bin"), [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        fixture.Jobs.MaxConcurrent = 0;
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        var reviewedRoot = job.Request.ExpectedSourceDirectories![sourceRoot];
        string retired = Path.Join(fixture.Source, "retired-nested");
        Directory.Move(nested, retired);
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Join(nested, "incoming.bin"), [0x22]);
        Directory.SetLastWriteTimeUtc(sourceRoot, reviewedRoot.Info.ModifiedUtc);
        Assert.True(reviewedRoot.Matches(sourceRoot, fixture.Jobs.FileOperations));
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(retired, "incoming.bin")));
        Assert.Equal([0x22], File.ReadAllBytes(Path.Join(nested, "incoming.bin")));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(target, "sentinel.bin")));
        Assert.False(File.Exists(Path.Join(target, "incoming.bin")));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type is "copy-artifact" or "copy-directory");
    }

    [Fact]
    public async Task Linux_folder_conflict_keep_both_places_nested_bytes_under_the_approved_new_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed folder conflict."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41]);
        string occupied = Path.Join(fixture.Destination, "folder");
        File.WriteAllBytes(occupied, [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.Decision is not null);
        var conflict = Assert.IsType<ConflictRequest>(job.Decision!.Request);
        string incomingName = Assert.IsType<string>(conflict.SuggestedIncomingName);
        Assert.True(LocalCopyConflict.TryAnswer(job.Decision!, new(DecisionAction.KeepBothRenameIncoming)));
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([0x11], File.ReadAllBytes(occupied));
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(fixture.Destination, incomingName, "nested", "incoming.bin")));
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.Equal("Completed", fixture.ReadJournal()[^1].Get("state"));
    }

    [Fact]
    public async Task Linux_folder_conflict_keep_both_existing_moves_only_the_reviewed_file_then_copies_the_tree()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux reviewed folder conflict."); return; }
        using var fixture = new Fixture();
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "folder", "nested")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41]);
        string occupied = Path.Join(fixture.Destination, "folder");
        File.WriteAllBytes(occupied, [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.Decision is not null);
        string suggested = Assert.IsType<ConflictRequest>(job.Decision!.Request).SuggestedExistingName!;
        Assert.True(LocalCopyConflict.TryAnswer(job.Decision!, new(DecisionAction.KeepBothRenameExisting)));
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(fixture.Destination, suggested)));
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(occupied, "nested", "incoming.bin")));
        Assert.Equal([0x41], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.Equal("Completed", fixture.ReadJournal()[^1].Get("state"));
    }

    [Theory]
    [InlineData(DecisionAction.KeepBothRenameIncoming)]
    [InlineData(DecisionAction.KeepBothRenameExisting)]
    public async Task Reviewed_copy_refuses_a_keep_both_name_taken_while_the_conflict_waits(DecisionAction action)
    {
        using var fixture = new Fixture();
        string source = Path.Join(fixture.Source, "a.bin");
        string occupied = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(occupied, [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.Decision is not null);
        var conflict = Assert.IsType<ConflictRequest>(job.Decision!.Request);
        string suggested = Assert.IsType<string>(action == DecisionAction.KeepBothRenameIncoming
            ? conflict.SuggestedIncomingName : conflict.SuggestedExistingName);
        string taken = Path.Join(fixture.Destination, suggested);
        File.WriteAllBytes(taken, [0x99]);
        Assert.True(LocalCopyConflict.TryAnswer(job.Decision!, new(action)));
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(source));
        Assert.Equal([0x11], File.ReadAllBytes(occupied));
        Assert.Equal([0x99], File.ReadAllBytes(taken));
        Assert.Equal(2, Directory.GetFiles(fixture.Destination).Length);
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type == "copy-artifact" ||
            record.Type == "intent" && record.Get("op") == "rename-existing");
    }

    [Fact]
    public async Task Linux_reviewed_copy_keep_both_existing_uses_the_suggested_name_and_completes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux native reviewed conflict rename."); return; }
        using var fixture = new Fixture();
        string source = Path.Join(fixture.Source, "a.bin");
        string occupied = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(occupied, [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.Decision is not null);
        string suggested = Assert.IsType<ConflictRequest>(job.Decision!.Request).SuggestedExistingName!;
        Assert.True(LocalCopyConflict.TryAnswer(job.Decision!, new(DecisionAction.KeepBothRenameExisting)));
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.True(job.State == JobState.Completed,
            job.State + ": " + string.Join(" | ", job.Issues.Select(issue => issue.Message)));
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(source));
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(occupied));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(fixture.Destination, suggested)));
        var journal = fixture.ReadJournal();
        var rename = Assert.Single(journal, record => record.Type == "intent" &&
            record.Get("op") == "rename-existing");
        Assert.Contains(journal, record => record.Type == "done" &&
            record.Get("n") == rename.Get("n") && record.Get("outcome") == "Committed");
        Assert.Equal("Completed", journal[^1].Get("state"));
    }

    [Fact]
    public async Task Linux_keep_both_existing_refuses_a_substitute_at_the_questioned_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux native reviewed conflict rename."); return; }
        using var fixture = new Fixture();
        string source = Path.Join(fixture.Source, "a.bin");
        string occupied = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(occupied, [0x11]);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(review.IsPrepared, review.Problem);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.Decision is not null);
        string suggested = Assert.IsType<ConflictRequest>(job.Decision!.Request).SuggestedExistingName!;
        string retired = Path.Join(fixture.Destination, "reviewed-original.bin");
        File.Move(occupied, retired);
        File.WriteAllBytes(occupied, [0x22]);
        Assert.True(LocalCopyConflict.TryAnswer(job.Decision!, new(DecisionAction.KeepBothRenameExisting)));
        await Fixture.WaitAsync(() => job.State.IsFinished() && !fixture.Jobs.HasActiveWork);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(source));
        Assert.Equal([0x11], File.ReadAllBytes(retired));
        Assert.Equal([0x22], File.ReadAllBytes(occupied));
        Assert.False(File.Exists(Path.Join(fixture.Destination, suggested)));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Type == "copy-artifact" ||
            record.Type == "intent" && record.Get("op") == "rename-existing");
    }

    [Fact]
    public async Task Dense_capture_discards_canceled_or_stale_owner_admission()
    {
        using var fixture = new Fixture();
        for (int i = 0; i < 80; i++) File.WriteAllBytes(Path.Join(fixture.Source, $"f{i:000}.bin"), [0x41]);
        await fixture.LoadAsync();
        fixture.Listing.MarkAll(true);
        var owner = new QueuedDispatcher();
        using var stop = new CancellationTokenSource();
        var canceled = fixture.CaptureAsync(owner, stop.Token);
        await Fixture.WaitAsync(() => owner.Pending > 0);
        stop.Cancel();
        owner.Drain();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);

        var stale = fixture.CaptureAsync(owner, TestContext.Current.CancellationToken);
        await Fixture.WaitAsync(() => owner.Pending > 0);
        fixture.Listing.UnmarkEverything();
        owner.Drain();
        Assert.Null(await stale);
        Assert.Empty(Directory.GetFiles(fixture.Journals));
    }

    [Fact]
    public async Task Dense_mark_capture_keeps_one_ordered_root_contract()
    {
        using var fixture = new Fixture();
        for (int i = 0; i < 100; i++) File.WriteAllBytes(Path.Join(fixture.Source, $"f{i:000}.bin"), [0x41]);
        await fixture.LoadAsync();
        fixture.Listing.MarkAll(true);
        using var draft = Assert.IsType<LocalCopyDraft>(await fixture.CaptureAsync(ct: TestContext.Current.CancellationToken));
        Assert.Equal(102, draft.RootCount);
        Assert.Equal(0, draft.HiddenRootCount);
        var roots = draft.RetainRoots(includeHidden: true);
        try
        {
            Assert.Equal(102, roots.Count);
            Assert.Equal("a.bin", roots[0].Name);
            Assert.Equal("f099.bin", roots[^1].Name);
        }
        finally { roots.Release(); }
    }

    [Fact]
    public async Task Excluding_hidden_marks_reviews_and_submits_the_exact_visible_root_once()
    {
        using var fixture = new Fixture();
        await fixture.LoadAsync(hideB: true);
        fixture.Listing.MarkNames(["a.bin", "b.bin"], true);
        using var draft = fixture.Capture();
        string destination = Path.Join(fixture.Destination, "label");
        var two = await draft.PrepareAsync(new(destination, LocalCopyDestinationMode.AskIfAmbiguous));
        Assert.Equal(2, two.RootCount);
        Assert.True(two.CreatesFolder);
        var ambiguous = await draft.PrepareAsync(new(destination, LocalCopyDestinationMode.AskIfAmbiguous, IncludeHidden: false));
        Assert.Equal(1, ambiguous.RootCount);
        Assert.Contains("Use exact name", ambiguous.Problem);
        Assert.False(draft.IsCurrent(two));
        var exact = await draft.PrepareAsync(new(destination, LocalCopyDestinationMode.ExactName, IncludeHidden: false));
        Assert.Equal(new LocalCopyMapping(Path.Join(fixture.Source, "a.bin"), destination, false), draft.MappingAt(exact, 0));
        Assert.False(Directory.Exists(destination));
        Assert.Empty(fixture.Jobs.Jobs);

        Job? registered = null;
        var job = draft.Submit(exact, QueueMode.Start, fixture.Jobs, candidate => registered = candidate);
        Assert.Same(job, registered);
        Assert.Throws<InvalidOperationException>(() => draft.Submit(exact, QueueMode.Start, fixture.Jobs, _ => { }));
        await Fixture.WaitAsync(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(new byte[] { 0x41, 0, 0x61 }, File.ReadAllBytes(destination));
        Assert.Equal([destination], Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal([0], job.CompletedRootIndices);
        var journal = fixture.ReadJournal();
        Assert.Equal("label", Assert.Single(journal, record => record.Type == "begin").Get("newName"));
        Assert.Equal("Committed", Assert.Single(journal, record => record.Type == "done").Get("outcome"));
        Assert.Equal("Completed", journal[^1].Get("state"));
    }

    [Fact]
    public async Task Hidden_only_marks_do_not_fall_back_to_the_focused_row()
    {
        using var fixture = new Fixture();
        await fixture.LoadAsync(hideB: true);
        fixture.Listing.FocusName("a.bin");
        fixture.Listing.MarkNames(["b.bin"], true);
        using var draft = fixture.Capture();
        var empty = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder, IncludeHidden: false));
        Assert.Equal(0, empty.RootCount);
        Assert.False(empty.IsPrepared);
        Assert.Throws<InvalidOperationException>(() => draft.Submit(empty, QueueMode.Queue, fixture.Jobs, _ => { }));
        Assert.Empty(fixture.Jobs.Jobs);
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public async Task Queued_review_refuses_a_substituted_destination_directory()
    {
        using var fixture = new Fixture();
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        fixture.Jobs.MaxConcurrent = 0;
        using var draft = fixture.Capture();
        var approved = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        Assert.True(approved.IsPrepared, approved.Problem);
        if (fixture.Jobs.FileOperations.GetFileIdentity(fixture.Destination) is null) return;
        var job = draft.Submit(approved, QueueMode.Queue, fixture.Jobs, _ => { });
        Assert.Equal(JobState.Queued, job.State);
        string retired = fixture.Destination + "-original";
        Directory.Move(fixture.Destination, retired);
        Directory.CreateDirectory(fixture.Destination);
        fixture.Jobs.MaxConcurrent = 1;
        fixture.Jobs.Schedule();
        await Fixture.WaitAsync(() => job.State.IsFinished());
        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("destination folder changed", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFileSystemEntries(retired));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Get("outcome") == "Committed");
    }

    [Fact]
    public async Task Queued_cancellation_has_no_worker_journal_or_destination_write()
    {
        using var fixture = new Fixture();
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        fixture.Jobs.MaxConcurrent = 0;
        using var draft = fixture.Capture();
        string destination = Path.Join(fixture.Destination, "new folder");
        var approved = await draft.PrepareAsync(new(destination, LocalCopyDestinationMode.IntoFolder));
        var job = draft.Submit(approved, QueueMode.Queue, fixture.Jobs, _ => { });
        job.Cancel();
        await Fixture.WaitAsync(() => job.State.IsFinished());
        Assert.Equal(JobState.Canceled, job.State);
        Assert.False(Directory.Exists(destination));
        Assert.Empty(Directory.GetFiles(fixture.Journals));
    }

    [Fact]
    public async Task Late_probe_cannot_revive_a_destination_or_a_changed_selection()
    {
        var files = new BlockingFiles();
        using var fixture = new Fixture(files);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        files.BlockedPath = Path.Join(fixture.Destination, "old");
        var stale = draft.PrepareAsync(new(files.BlockedPath, LocalCopyDestinationMode.ExactName));
        try
        {
            await Fixture.WaitAsync(() => files.Entered.IsSet);
            string destination = Path.Join(fixture.Destination, "new");
            var current = await draft.PrepareAsync(new(destination, LocalCopyDestinationMode.ExactName));
            Assert.True(current.IsPrepared, current.Problem);
            Assert.True(draft.IsCurrent(current));
            fixture.Listing.ToggleMark(fixture.Listing.FocusedIndex);
            Assert.False(draft.IsCurrent(current));
            Assert.Throws<InvalidOperationException>(() => draft.Submit(current, QueueMode.Start, fixture.Jobs, _ => { }));
            Assert.Empty(fixture.Jobs.Jobs);
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        }
        finally { files.Release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stale);
    }

    [Fact]
    public async Task Preparing_many_roots_reports_progress_without_admitting_a_partial_review()
    {
        var files = new BlockingFiles();
        using var fixture = new Fixture(files);
        await fixture.LoadAsync();
        fixture.Listing.MarkNames(["a.bin", "b.bin"], true);
        using var draft = fixture.Capture();
        files.BlockedPath = Path.Join(fixture.Source, "b.bin");
        int announced = 0;
        draft.PreparationChanged += () => announced = draft.PreparedRootCount;
        var pending = draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        try
        {
            await Fixture.WaitAsync(() => files.Entered.IsSet);
            Assert.Equal(1, announced);
            Assert.Equal(1, draft.PreparedRootCount);
            Assert.False(pending.IsCompleted);
            Assert.Empty(fixture.Jobs.Jobs);
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
            draft.Invalidate();
            Assert.Equal(0, draft.PreparedRootCount);
        }
        finally { files.Release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task Conflict_default_keeps_existing_bytes_and_answers_only_the_pending_job()
    {
        using var fixture = new Fixture();
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        string destination = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(destination, "OLD"u8.ToArray());
        using var draft = fixture.Capture();
        var approval = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder));
        var job = draft.Submit(approval, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.Decision is not null);
        var decision = job.Decision!;
        Assert.IsType<ConflictRequest>(decision.Request);
        Assert.True(LocalCopyConflict.TryAnswer(decision, new(LocalCopyConflict.DefaultAction)));
        Assert.False(LocalCopyConflict.TryAnswer(decision, new(DecisionAction.Replace)));
        await Fixture.WaitAsync(() => job.State.IsFinished());
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Equal("OLD"u8.ToArray(), File.ReadAllBytes(destination));
        Assert.Empty(job.CompletedRootIndices);
        Assert.DoesNotContain(fixture.ReadJournal(), record => record.Get("outcome") == "Committed");
    }

    [Fact]
    public async Task Linux_move_submits_the_reviewed_file_and_refuses_a_folder_merge()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Assert.Skip("The reviewed move route needs Linux or macOS."); return; }
        using var fixture = new Fixture();
        string folder = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        string occupied = Directory.CreateDirectory(Path.Join(fixture.Destination, "folder")).FullName;
        await fixture.LoadAsync();
        fixture.Listing.FocusName("folder");
        using (var directoryDraft = fixture.Capture())
        {
            var refused = await directoryDraft.PrepareAsync(new(fixture.Destination,
                LocalCopyDestinationMode.IntoFolder, Kind: JobKind.Move));
            Assert.False(refused.IsPrepared);
            Assert.Contains("does not merge or replace", refused.Problem);
        }
        Assert.True(Directory.Exists(folder));
        Assert.Empty(Directory.GetFiles(fixture.Journals));
        Directory.Delete(occupied);

        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination,
            LocalCopyDestinationMode.IntoFolder, Kind: JobKind.Move));
        Assert.True(review.IsPrepared, review.Problem);
        Assert.Equal(new LocalCopyMapping(Path.Join(fixture.Source, "a.bin"),
            Path.Join(fixture.Destination, "a.bin"), false), draft.MappingAt(review, 0));
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.bin")));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.True(Directory.Exists(folder));
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(File.Exists(Path.Join(fixture.Source, "a.bin")));
        Assert.Equal(new byte[] { 0x41, 0, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        var journal = fixture.ReadJournal();
        Assert.Equal("Move", Assert.Single(journal, record => record.Type == "begin").Get("kind"));
        Assert.Equal("Completed", journal[^1].Get("state"));
    }

    [Fact]
    public async Task Linux_move_renames_a_reviewed_folder_on_its_mount_and_refuses_a_link()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Assert.Skip("The reviewed move route needs Linux or macOS."); return; }
        using var fixture = new Fixture();
        string folder = Directory.CreateDirectory(Path.Join(fixture.Source, "folder")).FullName;
        File.WriteAllText(Path.Join(folder, "inside.txt"), "inside");
        File.CreateSymbolicLink(Path.Join(fixture.Source, "link"), folder);
        await fixture.LoadAsync();
        fixture.Listing.FocusName("link");
        using (var linkDraft = fixture.Capture())
        {
            var refused = await linkDraft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder, Kind: JobKind.Move));
            Assert.False(refused.IsPrepared);
            Assert.Contains("Links", refused.Problem);
        }
        fixture.Listing.FocusName("folder");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(fixture.Destination, LocalCopyDestinationMode.IntoFolder, Kind: JobKind.Move));
        Assert.True(review.IsPrepared, review.Problem);
        var job = draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        await Fixture.WaitAsync(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(Directory.Exists(folder));
        Assert.Equal("inside", File.ReadAllText(Path.Join(fixture.Destination, "folder", "inside.txt")));
        Assert.Equal(folder, new FileInfo(Path.Join(fixture.Source, "link")).LinkTarget);
    }

    [Fact]
    public async Task Linux_move_to_another_mount_compares_and_removes_each_source_by_identity()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) { Assert.Skip("Needs Linux with /dev/shm."); return; }
        using var fixture = new Fixture();
        string other = Path.Join("/dev/shm", "filecat-transfer-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            if (UnixFiles.LinuxMountId(other) == UnixFiles.LinuxMountId(fixture.Source))
            { Assert.Skip("/dev/shm is not a separate mount here."); return; }
            string tree = Directory.CreateDirectory(Path.Join(fixture.Source, "tree", "inner")).FullName;
            File.WriteAllText(Path.Join(tree, "x.txt"), "x");
            await fixture.LoadAsync();
            fixture.Listing.FocusName("a.bin");
            using (var fileDraft = fixture.Capture())
            {
                var review = await fileDraft.PrepareAsync(new(other, LocalCopyDestinationMode.IntoFolder, Kind: JobKind.Move));
                Assert.True(review.IsPrepared, review.Problem);
                var job = fileDraft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
                await Fixture.WaitAsync(() => job.State.IsFinished());
                Assert.True(job.State == JobState.Completed,
                    string.Join(" | ", job.Issues.Select(issue => issue.Message)));
            }
            Assert.False(File.Exists(Path.Join(fixture.Source, "a.bin")));
            Assert.Equal(new byte[] { 0x41, 0, 0x61 }, File.ReadAllBytes(Path.Join(other, "a.bin")));
            fixture.Listing.FocusName("tree");
            using (var folderDraft = fixture.Capture())
            {
                var review = await folderDraft.PrepareAsync(new(other, LocalCopyDestinationMode.IntoFolder, Kind: JobKind.Move));
                Assert.True(review.IsPrepared, review.Problem);
                var job = folderDraft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
                await Fixture.WaitAsync(() => job.State.IsFinished());
                Assert.True(job.State == JobState.Completed,
                    string.Join(" | ", job.Issues.Select(issue => issue.Message)));
            }
            Assert.False(Directory.Exists(Path.Join(fixture.Source, "tree")));
            Assert.Equal("x", File.ReadAllText(Path.Join(other, "tree", "inner", "x.txt")));
            var records = Directory.GetFiles(fixture.Journals, "*.fcj").SelectMany(JobJournal.ReadAll).ToArray();
            Assert.Equal(2, records.Count(record => record.Type == "intent" && record.Get("op") == "delete-source"));
            Assert.Equal(2, records.Count(record => record.Type == "end" && record.Get("state") == "Completed"));
        }
        finally { Directory.Delete(other, recursive: true); }
    }
    [Fact]
    public async Task Same_parent_move_review_refuses_a_cross_directory_rename_before_submission()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Assert.Skip("The reviewed move route needs Linux or macOS."); return; }
        using var fixture = new Fixture();
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        string outside = Path.Join(fixture.Destination, "renamed.bin");
        var refused = await draft.PrepareAsync(new(outside, LocalCopyDestinationMode.ExactName,
            Kind: JobKind.Move, RequireSameParent: true));
        Assert.False(refused.IsPrepared);
        Assert.Contains("original directory", refused.Problem);
        Assert.Empty(fixture.Jobs.Jobs);
        Assert.Empty(Directory.GetFiles(fixture.Journals));
        Assert.False(File.Exists(outside));

        string sibling = Path.Join(fixture.Source, "renamed.bin");
        var approved = await draft.PrepareAsync(new(sibling, LocalCopyDestinationMode.ExactName,
            Kind: JobKind.Move, RequireSameParent: true));
        Assert.True(approved.IsPrepared, approved.Problem);
        Assert.Equal(sibling, draft.MappingAt(approved, 0).Destination);
        Assert.False(draft.IsCurrent(refused));
    }

    [Fact]
    public async Task Portable_windows_adapter_does_not_offer_an_unbound_F2_move()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows adapter capability check."); return; }
        using var fixture = new Fixture(new PortableFileOperations());
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        using var draft = fixture.Capture();
        var review = await draft.PrepareAsync(new(Path.Join(fixture.Source, "renamed.bin"),
            LocalCopyDestinationMode.ExactName, Kind: JobKind.Move, RequireSameParent: true));
        Assert.False(review.IsPrepared);
        Assert.Contains("native adapter", review.Problem);
        Assert.Empty(fixture.Jobs.Jobs);
        Assert.Empty(Directory.GetFiles(fixture.Journals));
    }

    [Fact]
    public async Task Linux_move_conflict_skip_preserves_both_files_then_keep_both_commits_without_replacement()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Assert.Skip("The reviewed move route needs Linux or macOS."); return; }
        using var fixture = new Fixture();
        await fixture.LoadAsync();
        fixture.Listing.FocusName("a.bin");
        string source = Path.Join(fixture.Source, "a.bin");
        string target = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(target, "OLD"u8.ToArray());

        async Task<Job> Submit()
        {
            using var draft = fixture.Capture();
            var review = await draft.PrepareAsync(new(fixture.Destination,
                LocalCopyDestinationMode.IntoFolder, Kind: JobKind.Move));
            Assert.True(review.IsPrepared, review.Problem);
            Assert.True(draft.MappingAt(review, 0).DestinationExists);
            return draft.Submit(review, QueueMode.Start, fixture.Jobs, _ => { });
        }

        var skipped = await Submit();
        await Fixture.WaitAsync(() => skipped.Decision is not null);
        Assert.IsType<ConflictRequest>(skipped.Decision!.Request);
        Assert.True(LocalCopyConflict.TryAnswer(skipped.Decision!, new(DecisionAction.Skip)));
        await Fixture.WaitAsync(() => skipped.State.IsFinished());
        Assert.Equal("OLD"u8.ToArray(), File.ReadAllBytes(target));
        Assert.Equal(new byte[] { 0x41, 0, 0x61 }, File.ReadAllBytes(source));

        var keptBoth = await Submit();
        await Fixture.WaitAsync(() => keptBoth.Decision is not null);
        var conflict = Assert.IsType<ConflictRequest>(keptBoth.Decision!.Request);
        Assert.False(conflict.CanReplace);
        string incomingName = Assert.IsType<string>(conflict.SuggestedIncomingName);
        Assert.False(LocalCopyConflict.TryAnswer(keptBoth.Decision!, new(DecisionAction.Replace)));
        Assert.True(LocalCopyConflict.TryAnswer(keptBoth.Decision!, new(DecisionAction.KeepBothRenameIncoming)));
        await Fixture.WaitAsync(() => keptBoth.State.IsFinished());
        Assert.Equal(JobState.Completed, keptBoth.State);
        Assert.False(File.Exists(source));
        Assert.Equal("OLD"u8.ToArray(), File.ReadAllBytes(target));
        Assert.Equal(new byte[] { 0x41, 0, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Destination, incomingName)));
        Assert.Contains(Directory.GetFiles(fixture.Journals, "*.fcj"), file =>
            JobJournal.ReadAll(file).Any(record => record.Type == "done" && record.Get("outcome") == "Committed"));
    }

    private sealed class BlockingFiles : PortableFileOperations
    {
        internal string? BlockedPath { get; set; }
        internal ManualResetEventSlim Entered { get; } = new();
        internal ManualResetEventSlim Release { get; } = new();

        public override FileSystemItemInfo? TryGetInfo(string path)
        {
            if (path == BlockedPath)
            {
                Entered.Set();
                if (!Release.Wait(TimeSpan.FromSeconds(15))) throw new IOException("Fixture probe timed out.");
            }
            return base.TryGetInfo(path);
        }
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-transfer-test-").FullName;
        private readonly DeviceIoScheduler _io = new();
        private readonly OwnerTurns _owner = new();
        internal string Source { get; }
        internal string Destination { get; }
        internal string Journals { get; }
        internal ListingModel Listing { get; }
        internal JobManager Jobs { get; }

        internal Fixture(IFileSystemOperations? files = null)
        {
            Source = Directory.CreateDirectory(Path.Join(_root, "src")).FullName;
            Destination = Directory.CreateDirectory(Path.Join(_root, "dst")).FullName;
            Journals = Directory.CreateDirectory(Path.Join(_root, "journals")).FullName;
            File.WriteAllBytes(Path.Join(Source, "a.bin"), [0x41, 0, 0x61]);
            File.WriteAllBytes(Path.Join(Source, "b.bin"), [0x42, 0, 0x62]);
            var providers = new ProviderRegistry();
            providers.Register(new PortableFileSystemProvider());
            Listing = new(providers, _io, _owner);
            Jobs = new(files ?? (OperatingSystem.IsWindows() ? new PortableFileOperations() : new UnixFileOperations()), providers, Journals);
        }

        internal async Task LoadAsync(bool hideB = false)
        {
            if (hideB)
            {
                Assert.True(Mask.TryParse("a.bin", out var filter, out _));
                Listing.Filter = filter;
            }
            _owner.Run(() => Listing.Load(Location.FileSystem(Source)));
            await WaitAsync(() => Listing.State == ListingState.Complete);
        }

        internal LocalCopyDraft Capture() => LocalCopyDraft.Capture(Listing, null, null, _owner, _io, Jobs.FileOperations)!;
        internal Task<LocalCopyDraft?> CaptureAsync(IUiDispatcher? owner = null, CancellationToken ct = default) =>
            LocalCopyDraft.CaptureAsync(Listing, null, null, owner ?? _owner, _io, Jobs.FileOperations, ct: ct);
        internal IReadOnlyList<JournalRecord> ReadJournal() => JobJournal.ReadAll(Assert.Single(Directory.GetFiles(Journals, "*.fcj")));

        internal static async Task WaitAsync(Func<bool> ready)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (!ready()) await Task.Delay(20, timeout.Token);
        }

        public void Dispose()
        {
            foreach (var job in Jobs.Jobs) job.Cancel();
            Assert.True(SpinWait.SpinUntil(() => !Jobs.HasActiveWork, TimeSpan.FromSeconds(5)));
            foreach (var job in Jobs.Jobs) ItemSources.Release(job.Request.Sources);
            Listing.Dispose();
            _io.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>
    /// Runs posted work on the thread that posts it, but never in the middle of the owner's own turn, as no dispatcher of the
    /// product does either: a listing whose scan ended inside <c>Load</c> would drop its result and load for ever.
    /// </summary>
    private sealed class OwnerTurns : IUiDispatcher
    {
        private readonly Lock _turn = new();
        public bool CheckAccess() => true;
        public void Post(Action action) => Run(action);
        internal void Run(Action action) { lock (_turn) action(); }
    }

    private sealed class QueuedDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _actions = new();
        internal int Pending => _actions.Count;
        public bool CheckAccess() => true;
        public void Post(Action action) => _actions.Enqueue(action);
        internal void Drain() { while (_actions.TryDequeue(out var action)) action(); }
    }
}
