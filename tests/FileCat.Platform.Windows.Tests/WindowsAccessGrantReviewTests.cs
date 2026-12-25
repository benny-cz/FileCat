using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Platform.Windows.Tests;

public sealed partial class WindowsAccessGrantReviewTests
{
    private const string Interactive = "S-1-5-4", Users = "S-1-5-32-545", Guests = "S-1-5-32-546";
    private const uint ReadMask = 0x120089, ReadAndExecuteMask = 0x1200A9;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rule_choice_binds_the_entry_its_place_among_identical_entries_and_the_dacl_digest(bool folder)
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows ACLs require Windows."); return; }
        var fixture = Directory.CreateTempSubdirectory("filecat-tui-rule-choice-");
        try
        {
            if (new DriveInfo(fixture.Root.FullName).DriveFormat != "NTFS")
            { Assert.Skip("A fixed NTFS volume is required."); return; }
            string path = Path.Join(fixture.FullName, folder ? "folder" : "original.bin");
            if (folder) Directory.CreateDirectory(path);
            else File.WriteAllText(path, "original");
            // A DENY, then INTERACTIVE and Users; inherited rules follow.
            SetExplicitRules(path, Deny(Guests, ReadMask), Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask));
            var source = ItemRef.ForFileSystemPath(path, folder ? EntryKind.Directory : EntryKind.File);
            var ct = TestContext.Current.CancellationToken;
            var facts = new WindowsFileRecords().ReadMetadata(path, ct).Summary;
            using var review = WindowsAccessGrantReview.Capture(source, facts, ct);
            var acl = Assert.IsType<WindowsDacl>(review.BeforeDacl);
            // The digest is the SHA-256 of the DACL as Windows stores it; the permissions page's own read has the same one.
            string digest = Convert.ToHexString(SHA256.HashData(StoredAcl(path)));
            Assert.Equal(digest, review.DaclDigest);
            using (var page = WindowsTerminalPermissionReader.Inspect(source, facts, ct))
                Assert.Equal(digest, WindowsAccessGrantReview.DigestOf(page.Snapshot));

            Assert.Equal(new WindowsRuleChoice(2, Interactive, ReadMask, 0, 1, 1, digest), review.Choose(2));
            Assert.Equal(new WindowsRuleChoice(3, Users, ReadAndExecuteMask, 0, 1, 1, digest), review.Choose(3));
            // A DENY rule, an inherited rule and numbers outside the list are never bound.
            Assert.False(WindowsAccessGrantReview.IsRemovable(acl.Entries[0]));
            Assert.Throws<NotSupportedException>(() => review.Choose(1));
            int inherited = Array.FindIndex(acl.Entries.ToArray(), entry => (entry.Flags & 0x10) != 0) + 1;
            Assert.True(inherited > 3, "The fixture folder passes rules on.");
            Assert.False(WindowsAccessGrantReview.IsRemovable(acl.Entries[inherited - 1]));
            Assert.Throws<NotSupportedException>(() => review.Choose(inherited));
            Assert.Throws<NotSupportedException>(() => review.Choose(0));
            Assert.Throws<NotSupportedException>(() => review.Choose(acl.Entries.Length + 1));
            Assert.False(review.IsPrepared);
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(fixture.FullName); }
    }

    [Fact]
    public void A_choice_among_identical_entries_says_which_one_and_resolves_only_while_all_of_them_remain()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows DACL parsing requires Windows.");
        // Windows drops exact duplicates when it stores a DACL, so these DACLs are parsed, not read from a file.
        var dacl = Dacl(Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask), Allow(Interactive, ReadMask));
        var first = WindowsAccessGrantReview.Choose(dacl, "digest", 1);
        var second = WindowsAccessGrantReview.Choose(dacl, "digest", 3);
        Assert.Equal(new WindowsRuleChoice(1, Interactive, ReadMask, 0, 1, 2, "digest"), first);
        Assert.Equal(new WindowsRuleChoice(3, Interactive, ReadMask, 0, 2, 2, "digest"), second);
        Assert.Equal(new WindowsRuleChoice(2, Users, ReadAndExecuteMask, 0, 1, 1, "digest"),
            WindowsAccessGrantReview.Choose(dacl, "digest", 2));
        Assert.Equal(0, WindowsAccessGrantReview.Resolve(dacl, first));
        Assert.Equal(2, WindowsAccessGrantReview.Resolve(dacl, second));
        // A rule inserted before them moves each to the next number; the content still names the same entry.
        var inserted = Dacl(Allow(Guests, ReadMask), Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask),
            Allow(Interactive, ReadMask));
        Assert.Equal(1, WindowsAccessGrantReview.Resolve(inserted, first));
        Assert.Equal(3, WindowsAccessGrantReview.Resolve(inserted, second));
        // With one of the identical entries gone, which one is left cannot be told, so neither resolves.
        var one = Dacl(Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask));
        Assert.Equal(-1, WindowsAccessGrantReview.Resolve(one, first));
        Assert.Equal(-1, WindowsAccessGrantReview.Resolve(one, second));
        // Other rights for the same account are another entry.
        var widened = Dacl(Allow(Interactive, ReadAndExecuteMask), Allow(Users, ReadAndExecuteMask), Allow(Interactive, ReadMask));
        Assert.Equal(-1, WindowsAccessGrantReview.Resolve(widened, first));
        Assert.Throws<NotSupportedException>(() => WindowsAccessGrantReview.Choose(Dacl(Deny(Interactive, ReadMask)), "digest", 1));
    }

    [Fact]
    public async Task A_removal_bound_to_one_dacl_refuses_another_and_removes_exactly_the_chosen_entry()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        var fixture = Directory.CreateTempSubdirectory("filecat-tui-remove-bound-");
        try
        {
            if (new DriveInfo(fixture.Root.FullName).DriveFormat != "NTFS")
            { Assert.Skip("A fixed NTFS volume is required."); return; }
            string path = Path.Join(fixture.FullName, "original.bin");
            string journals = Path.Join(fixture.FullName, "journals");
            Directory.CreateDirectory(journals);
            File.WriteAllText(path, "original");
            SetExplicitRules(path, Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask));
            var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
            var ct = TestContext.Current.CancellationToken;
            FileDetailsSnapshot Facts() => new WindowsFileRecords().ReadMetadata(path, ct).Summary;
            using var mutationOwner = new AccountMutationCoordinator(fixture.FullName);
            var providers = new ProviderRegistry();
            providers.Register(new WindowsFileSystemProvider());
            var jobs = new JobManager(new WindowsFileOperations(), providers, journals, ArchiveJobBackends.Empty,
                new NoStorageTransforms(),
                createPermissionJournal: (leaf, token) => WindowsAnalysisPrivateDirectory.CreatePermissionJournal(journals, leaf, token),
                mutationCoordinator: mutationOwner);
            async Task<Job> Submit(WindowsAccessGrantReview review)
            {
                var finished = new TaskCompletionSource<Job>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnFinished(Job job) => finished.TrySetResult(job);
                jobs.JobFinished += OnFinished;
                try
                {
                    var submitted = review.Submit(jobs);
                    Assert.Same(submitted, await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
                    return submitted;
                }
                finally { jobs.JobFinished -= OnFinished; }
            }

            WindowsRuleChoice chosen;
            using (var read = WindowsAccessGrantReview.Capture(source, Facts(), ct))
                chosen = read.Choose(2);
            Assert.Equal(Users, chosen.Sid);
            // Another writer inserts a rule before the chosen one: rule 2 is now Guests, and Users is rule 3.
            SetExplicitRules(path, Allow(Interactive, ReadMask), Allow(Guests, ReadMask), Allow(Users, ReadAndExecuteMask));
            byte[] inserted = StoredAcl(path);
            using (var current = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                var refused = Assert.Throws<NotSupportedException>(() => current.PrepareRemove(chosen, ct));
                Assert.Contains("changed after the list was read", refused.Message, StringComparison.Ordinal);
                Assert.False(current.IsPrepared);
                Assert.True(current.IsCaptured);
                // Chosen again from the current list, the same entry has a new number and nothing else changes.
                var again = current.Choose(3);
                Assert.Equal(chosen with { Number = 3, DaclDigest = current.DaclDigest! }, again);
                current.PrepareRemove(again, ct);
                Assert.Same(again, current.Removal);
                Assert.Equal(Users, current.RemovedEntry?.Principal?.Id);
                Assert.Equal(ReadAndExecuteMask, current.RemovedEntry?.Mask);
                Assert.Equal([(AceQualifier.AccessAllowed, Interactive, ReadMask), (AceQualifier.AccessAllowed, Guests, ReadMask)],
                    ExplicitRules(Assert.IsType<WindowsDacl>(current.ExpectedDacl)));
            }
            Assert.Equal(inserted, StoredAcl(path));
            Assert.False(Directory.Exists(Path.Join(journals, "permissions")));

            // The DACL changes after the capture: preparation refuses, and the binding is released.
            using (var stale = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                var choice = stale.Choose(3);
                SetExplicitRules(path, Allow(Guests, ReadMask), Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask));
                Assert.Throws<PermissionBindingConflictException>(() => stale.PrepareRemove(choice, ct));
                Assert.False(stale.IsPrepared);
                Assert.False(stale.IsCaptured);
            }

            // The DACL changes after preparation: the job refuses and writes nothing.
            using (var prepared = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                prepared.PrepareRemove(prepared.Choose(3), ct);
                SetExplicitRules(path, Allow(Guests, ReadMask), Allow(Users, ReadAndExecuteMask), Allow(Interactive, ReadMask));
                byte[] moved = StoredAcl(path);
                Assert.Equal(PermissionVerdict.Conflict, Assert.Single((await Submit(prepared)).PermissionResults).Verdict);
                Assert.Equal(moved, StoredAcl(path));
            }

            // Bound to the DACL as it is now, the removal takes exactly the chosen entry and keeps the others in order.
            using (var removal = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                var users = removal.Choose(2);
                Assert.Equal(Users, users.Sid);
                removal.PrepareRemove(users, ct);
                Assert.Equal(PermissionVerdict.Verified, Assert.Single((await Submit(removal)).PermissionResults).Verdict);
            }
            Assert.Equal([(AceQualifier.AccessAllowed, Guests, ReadMask), (AceQualifier.AccessAllowed, Interactive, ReadMask)],
                StoredExplicitRules(path));
            Assert.Equal("original", File.ReadAllText(path));
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(fixture.FullName); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_one_explicit_allow_rule_preserves_other_rules_and_children(bool folder)
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        var fixture = Directory.CreateTempSubdirectory("filecat-tui-remove-allow-");
        try
        {
            if (new DriveInfo(fixture.Root.FullName).DriveFormat != "NTFS")
            { Assert.Skip("A fixed NTFS volume is required."); return; }
            string path = Path.Join(fixture.FullName, folder ? "folder" : "original.bin");
            string journals = Path.Join(fixture.FullName, "journals");
            Directory.CreateDirectory(journals);
            if (folder) Directory.CreateDirectory(path);
            else File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
            string? child = folder ? Path.Join(path, "existing.bin") : null;
            if (child is not null) File.WriteAllText(child, "child bytes");
            byte[]? childSecurity = child is not null
                ? new FileInfo(child).GetAccessControl().GetSecurityDescriptorBinaryForm() : null;
            var source = ItemRef.ForFileSystemPath(path, folder ? EntryKind.Directory : EntryKind.File);
            var ct = TestContext.Current.CancellationToken;
            FileDetailsSnapshot Facts() => new WindowsFileRecords().ReadMetadata(path, ct).Summary;
            const string sid = "S-1-5-21-1-2-3-424242";
            using var mutationOwner = new AccountMutationCoordinator(fixture.FullName);
            var providers = new ProviderRegistry();
            providers.Register(new WindowsFileSystemProvider());
            var jobs = new JobManager(new WindowsFileOperations(), providers, journals, ArchiveJobBackends.Empty,
                new NoStorageTransforms(),
                createPermissionJournal: (leaf, token) => WindowsAnalysisPrivateDirectory.CreatePermissionJournal(journals, leaf, token),
                mutationCoordinator: mutationOwner);
            async Task<Job> Submit(WindowsAccessGrantReview review)
            {
                var finished = new TaskCompletionSource<Job>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnFinished(Job job) => finished.TrySetResult(job);
                jobs.JobFinished += OnFinished;
                try
                {
                    var submitted = review.Submit(jobs);
                    Assert.Same(submitted, await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
                    return submitted;
                }
                finally { jobs.JobFinished -= OnFinished; }
            }

            using (var grant = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                Assert.Null(grant.Refusal);
                grant.Prepare(sid, WindowsGrantPreset.Read, ct);
                Assert.Equal(PermissionVerdict.Verified, Assert.Single((await Submit(grant)).PermissionResults).Verdict);
            }
            using var observed = WindowsTerminalPermissionReader.Inspect(source, Facts(), ct);
            var before = Assert.IsType<WindowsDacl>(observed.Snapshot.Access.Value?.Acl);
            int occurrence = Array.FindIndex(before.Entries.ToArray(), entry => entry.Kind == WindowsAceKind.Allow &&
                entry.Flags == 0 && entry.Principal?.Id == sid) + 1;
            Assert.True(occurrence > 0);
            using (var canceled = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                canceled.PrepareRemove(canceled.Choose(occurrence), ct);
                Assert.True(canceled.IsRemoval);
                Assert.Equal(before.Entries.Length - 1, canceled.ExpectedRuleCount);
            }
            using (var unchanged = WindowsTerminalPermissionReader.Inspect(source, Facts(), ct))
                Assert.Contains(Assert.IsType<WindowsDacl>(unchanged.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Principal?.Id == sid && entry.Flags == 0);
            Assert.Single(Directory.EnumerateFiles(Path.Join(journals, "permissions"), "*.fcj"));

            using (var removal = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                removal.PrepareRemove(removal.Choose(occurrence), ct);
                Assert.Equal(sid, removal.GrantedSid);
                Assert.Equal(PermissionVerdict.Verified, Assert.Single((await Submit(removal)).PermissionResults).Verdict);
            }
            using (var after = WindowsTerminalPermissionReader.Inspect(source, Facts(), ct))
            {
                var acl = Assert.IsType<WindowsDacl>(after.Snapshot.Access.Value?.Acl);
                Assert.Equal(before.Entries.Length - 1, acl.Entries.Length);
                Assert.DoesNotContain(acl.Entries, entry => entry.Principal?.Id == sid && entry.Flags == 0);
            }
            if (child is not null)
            {
                Assert.Equal("child bytes", File.ReadAllText(child));
                Assert.Equal(childSecurity, new FileInfo(child).GetAccessControl().GetSecurityDescriptorBinaryForm());
                string future = Path.Join(path, "future.bin");
                File.WriteAllText(future, "future bytes");
                using var futureInspection = WindowsTerminalPermissionReader.Inspect(
                    ItemRef.ForFileSystemPath(future, EntryKind.File),
                    new WindowsFileRecords().ReadMetadata(future, ct).Summary, ct);
                Assert.DoesNotContain(Assert.IsType<WindowsDacl>(futureInspection.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Principal?.Id == sid);
            }
            else Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));
            var receipts = Directory.EnumerateFiles(Path.Join(journals, "permissions"), "*.fcj").ToArray();
            Assert.Equal(2, receipts.Length);
            Assert.All(receipts, file => Assert.Contains("\"t\":\"end\"", File.ReadAllText(file), StringComparison.Ordinal));
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(fixture.FullName); }
    }

    [Fact]
    public async Task Folder_grant_is_explicit_noninheriting_and_leaves_existing_and_future_children_alone()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        var fixture = Directory.CreateTempSubdirectory("filecat-tui-folder-grant-");
        try
        {
            if (new DriveInfo(fixture.Root.FullName).DriveFormat != "NTFS")
            { Assert.Skip("A fixed NTFS volume is required."); return; }
            string path = Path.Join(fixture.FullName, "folder");
            string journals = Path.Join(fixture.FullName, "journals");
            Directory.CreateDirectory(path);
            Directory.CreateDirectory(journals);
            string existing = Path.Join(path, "existing.bin");
            File.WriteAllText(existing, "before");
            byte[] existingSecurity = new FileInfo(existing).GetAccessControl().GetSecurityDescriptorBinaryForm();
            var source = ItemRef.ForFileSystemPath(path, EntryKind.Directory);
            var ct = TestContext.Current.CancellationToken;
            FileDetailsSnapshot Facts(string item) => new WindowsFileRecords().ReadMetadata(item, ct).Summary;
            const string sid = "S-1-5-21-1-2-3-424242";

            using (var canceled = WindowsAccessGrantReview.Capture(source, Facts(path), ct))
            {
                Assert.Null(canceled.Refusal);
                canceled.Prepare(sid, WindowsGrantPreset.Read, ct);
                Assert.Equal(canceled.BeforeRuleCount + 1, canceled.ExpectedRuleCount);
            }
            Assert.False(Directory.Exists(Path.Join(journals, "permissions")));

            using var applied = WindowsAccessGrantReview.Capture(source, Facts(path), ct);
            Assert.Null(applied.Refusal);
            applied.Prepare(sid, WindowsGrantPreset.Read, ct);
            using var mutationOwner = new AccountMutationCoordinator(fixture.FullName);
            var providers = new ProviderRegistry();
            providers.Register(new WindowsFileSystemProvider());
            var jobs = new JobManager(new WindowsFileOperations(), providers, journals, ArchiveJobBackends.Empty,
                new NoStorageTransforms(),
                createPermissionJournal: (leaf, token) => WindowsAnalysisPrivateDirectory.CreatePermissionJournal(journals, leaf, token),
                mutationCoordinator: mutationOwner);
            var finished = new TaskCompletionSource<Job>(TaskCreationOptions.RunContinuationsAsynchronously);
            jobs.JobFinished += job => finished.TrySetResult(job);
            var submitted = applied.Submit(jobs);
            Assert.Same(submitted, await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
            Assert.Equal(PermissionVerdict.Verified, Assert.Single(submitted.PermissionResults).Verdict);
            using (var after = WindowsTerminalPermissionReader.Inspect(source, Facts(path), ct))
                Assert.Contains(Assert.IsType<WindowsDacl>(after.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Kind == WindowsAceKind.Allow && entry.Principal?.Id == sid &&
                        entry.Mask == applied.GrantedMask && entry.Flags == 0);
            Assert.Equal(existingSecurity, new FileInfo(existing).GetAccessControl().GetSecurityDescriptorBinaryForm());
            Assert.Equal("before", File.ReadAllText(existing));
            string future = Path.Join(path, "future.bin");
            File.WriteAllText(future, "after");
            var futureSource = ItemRef.ForFileSystemPath(future, EntryKind.File);
            using (var child = WindowsTerminalPermissionReader.Inspect(futureSource, Facts(future), ct))
                Assert.DoesNotContain(Assert.IsType<WindowsDacl>(child.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Principal?.Id == sid);
            string journalPath = Assert.Single(Directory.EnumerateFiles(Path.Join(journals, "permissions"), "*.fcj"));
            string journal = File.ReadAllText(journalPath);
            Assert.Contains("\"t\":\"permission-outcome\"", journal, StringComparison.Ordinal);
            Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);
            File.WriteAllLines(journalPath, File.ReadAllLines(journalPath)[..^1]);
            var interrupted = Assert.Single(WindowsPermissionJournalRecovery.Scan(journals, ct));
            var current = WindowsPermissionJournalRecovery.InspectCurrent(interrupted, 0, ct);
            Assert.True(current.SameReviewedObject);
            Assert.Equal("Matches the last retained expected security revision", current.SecurityRevisionRelation);
            Assert.Contains(current.WindowsAccessEntries, entry => entry.Kind == WindowsAceKind.Allow &&
                entry.Principal?.Id == sid && entry.Flags == 0);

            var directory = new DirectoryInfo(path);
            var protectedAcl = directory.GetAccessControl();
            protectedAcl.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
            directory.SetAccessControl(protectedAcl);
            var drift = WindowsPermissionJournalRecovery.InspectCurrent(interrupted, 0, ct);
            Assert.True(drift.SameReviewedObject);
            Assert.Equal("Differs from the last retained before and expected security revisions", drift.SecurityRevisionRelation);
            using var refused = WindowsAccessGrantReview.Capture(source, Facts(path), ct);
            Assert.Contains("simple, unprotected DACL", refused.Refusal, StringComparison.Ordinal);
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(fixture.FullName); }
    }

    [Fact]
    public async Task Changed_acl_after_review_cannot_receive_the_rule()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        var fixture = Directory.CreateTempSubdirectory("filecat-tui-grant-race-");
        try
        {
            if (new DriveInfo(fixture.Root.FullName).DriveFormat != "NTFS")
            { Assert.Skip("A fixed NTFS volume is required."); return; }
            string path = Path.Join(fixture.FullName, "original.bin");
            string journals = Path.Join(fixture.FullName, "journals");
            Directory.CreateDirectory(journals);
            File.WriteAllText(path, "original");
            var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
            var ct = TestContext.Current.CancellationToken;
            using var review = WindowsAccessGrantReview.Capture(source,
                new WindowsFileRecords().ReadMetadata(path, ct).Summary, ct);
            Assert.Null(review.Refusal);
            review.Prepare("S-1-5-4", WindowsGrantPreset.Read, ct);
            // The held native binding denies name replacement. A second security writer can still change this DACL.
            var file = new FileInfo(path);
            var external = file.GetAccessControl();
            external.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-545"),
                FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(external);

            using var mutationOwner = new AccountMutationCoordinator(fixture.FullName);
            var providers = new ProviderRegistry();
            providers.Register(new WindowsFileSystemProvider());
            var jobs = new JobManager(new WindowsFileOperations(), providers, journals, ArchiveJobBackends.Empty,
                new NoStorageTransforms(),
                createPermissionJournal: (leaf, token) => WindowsAnalysisPrivateDirectory.CreatePermissionJournal(journals, leaf, token),
                mutationCoordinator: mutationOwner);
            var finished = new TaskCompletionSource<Job>(TaskCreationOptions.RunContinuationsAsynchronously);
            jobs.JobFinished += job => finished.TrySetResult(job);
            var submitted = review.Submit(jobs);
            Assert.Same(submitted, await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
            Assert.Equal(PermissionVerdict.Conflict, Assert.Single(submitted.PermissionResults).Verdict);
            Assert.Equal("original", File.ReadAllText(path));
            using (var after = WindowsTerminalPermissionReader.Inspect(source,
                new WindowsFileRecords().ReadMetadata(path, ct).Summary, ct))
                Assert.DoesNotContain(Assert.IsType<WindowsDacl>(after.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Kind == WindowsAceKind.Allow && entry.Principal?.Id == "S-1-5-4" && entry.Flags == 0);
            string receipt = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(Path.Join(journals, "permissions"), "*.fcj")));
            Assert.Contains("\"kind\":\"Permissions\"", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("\"t\":\"permission-intent\"", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("\"t\":\"permission-outcome\"", receipt, StringComparison.Ordinal);
            Assert.Contains("\"t\":\"end\"", receipt, StringComparison.Ordinal);
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(fixture.FullName); }
    }

    [Fact]
    public async Task Cancel_then_apply_changes_only_the_bound_file_acl_and_records_a_verified_receipt()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        var fixture = Directory.CreateTempSubdirectory("filecat-tui-grant-");
        try
        {
            if (new DriveInfo(fixture.Root.FullName).DriveFormat != "NTFS")
            { Assert.Skip("A fixed NTFS volume is required."); return; }
            string path = Path.Join(fixture.FullName, "original.bin");
            string journals = Path.Join(fixture.FullName, "journals");
            Directory.CreateDirectory(journals);
            File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
            var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
            var ct = TestContext.Current.CancellationToken;
            FileDetailsSnapshot Facts() => new WindowsFileRecords().ReadMetadata(path, ct).Summary;
            const string sid = "S-1-5-4"; // INTERACTIVE; the added rule is explicit and applies to this file only.

            using (var canceled = WindowsAccessGrantReview.Capture(source, Facts(), ct))
            {
                Assert.Null(canceled.Refusal);
                canceled.Prepare(sid, WindowsGrantPreset.Read, ct);
                Assert.True(canceled.IsPrepared);
                Assert.Equal(canceled.BeforeRuleCount + 1, canceled.ExpectedRuleCount);
                Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));
            }
            Assert.Empty(Directory.EnumerateFiles(journals, "*.fcj", SearchOption.AllDirectories));

            using var applied = WindowsAccessGrantReview.Capture(source, Facts(), ct);
            Assert.Null(applied.Refusal);
            applied.Prepare(sid, WindowsGrantPreset.Read, ct);
            using var mutationOwner = new AccountMutationCoordinator(fixture.FullName);
            var providers = new ProviderRegistry();
            providers.Register(new WindowsFileSystemProvider());
            var jobs = new JobManager(new WindowsFileOperations(), providers, journals, ArchiveJobBackends.Empty,
                new NoStorageTransforms(),
                createPermissionJournal: (leaf, token) => WindowsAnalysisPrivateDirectory.CreatePermissionJournal(journals, leaf, token),
                mutationCoordinator: mutationOwner);
            var finished = new TaskCompletionSource<Job>(TaskCreationOptions.RunContinuationsAsynchronously);
            jobs.JobFinished += job => finished.TrySetResult(job);
            var submitted = applied.Submit(jobs);
            Assert.Same(submitted, await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
            var result = Assert.Single(submitted.PermissionResults);
            Assert.Equal(PermissionVerdict.Verified, result.Verdict);
            Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));

            using (var after = WindowsTerminalPermissionReader.Inspect(source, Facts(), ct))
            {
                var acl = Assert.IsType<WindowsDacl>(after.Snapshot.Access.Value?.Acl);
                Assert.Contains(acl.Entries, entry => entry.Kind == WindowsAceKind.Allow && entry.Principal?.Id == sid &&
                    entry.Mask == applied.GrantedMask && entry.Flags == 0);
            }
            string journalPath = Assert.Single(Directory.EnumerateFiles(Path.Join(journals, "permissions"), "*.fcj"));
            string receipt = File.ReadAllText(journalPath);
            Assert.Contains("\"t\":\"permission-intent\"", receipt, StringComparison.Ordinal);
            Assert.Contains("\"t\":\"permission-outcome\"", receipt, StringComparison.Ordinal);
            Assert.Contains("\"t\":\"end\"", receipt, StringComparison.Ordinal);
            File.WriteAllLines(journalPath, File.ReadAllLines(journalPath)[..^1]);
            var interrupted = Assert.Single(WindowsPermissionJournalRecovery.Scan(journals, ct));
            var current = WindowsPermissionJournalRecovery.InspectCurrent(interrupted, 0, ct);
            Assert.True(current.SameReviewedObject);
            Assert.Equal(WindowsDaclForm.Entries, current.WindowsAclForm);
            Assert.Contains(current.WindowsAccessEntries, entry => entry.Kind == WindowsAceKind.Allow &&
                entry.Principal?.Id == sid && entry.Flags == 0);
            Assert.Equal("Matches the last retained expected security revision", current.SecurityRevisionRelation);

            var file = new FileInfo(path);
            var external = file.GetAccessControl();
            external.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-545"),
                FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(external);
            var drift = WindowsPermissionJournalRecovery.InspectCurrent(interrupted, 0, ct);
            Assert.True(drift.SameReviewedObject);
            Assert.Equal("Differs from the last retained before and expected security revisions", drift.SecurityRevisionRelation);

            string replacement = Path.Join(fixture.FullName, "replacement.bin");
            File.WriteAllText(replacement, "sentinel");
            File.Move(replacement, path, overwrite: true);
            var changedPath = WindowsPermissionJournalRecovery.InspectCurrent(interrupted, 0, ct);
            Assert.False(changedPath.SameReviewedObject);
            Assert.Equal("sentinel", File.ReadAllText(path));
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(fixture.FullName); }
    }

    private static (AceQualifier Kind, string Sid, uint Mask) Allow(string sid, uint mask) => (AceQualifier.AccessAllowed, sid, mask);

    private static (AceQualifier Kind, string Sid, uint Mask) Deny(string sid, uint mask) => (AceQualifier.AccessDenied, sid, mask);

    private static RawAcl Rules(params (AceQualifier Kind, string Sid, uint Mask)[] rules)
    {
        var acl = new RawAcl(GenericAcl.AclRevision, rules.Length);
        for (int i = 0; i < rules.Length; i++)
            acl.InsertAce(i, new CommonAce(AceFlags.None, rules[i].Kind, unchecked((int)rules[i].Mask),
                new SecurityIdentifier(rules[i].Sid), false, null));
        return acl;
    }

    /// <summary>A DACL of these explicit rules as FileCat parses a stored descriptor, duplicates kept.</summary>
    private static WindowsDacl Dacl(params (AceQualifier Kind, string Sid, uint Mask)[] rules)
    {
        var descriptor = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent | ControlFlags.SelfRelative,
            null, null, null, Rules(rules));
        byte[] bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return WindowsPermissionDescriptor.Dacl(bytes, "local");
    }

    /// <summary>Store these explicit rules, in this order, as the DACL; Windows adds the inherited rules after them.</summary>
    private static void SetExplicitRules(string path, params (AceQualifier Kind, string Sid, uint Mask)[] rules)
    {
        var acl = Rules(rules);
        byte[] bytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(bytes, 0);
        uint error = SetNamedSecurityInfo(path, 1 /* SE_FILE_OBJECT */, 4 /* DACL_SECURITY_INFORMATION */, 0, 0, bytes, 0);
        if (error != 0) throw new Win32Exception((int)error);
    }

    /// <summary>The DACL exactly as the file system stores it, read without FileCat.</summary>
    private static byte[] StoredAcl(string path)
    {
        _ = GetFileSecurity(path, 4 /* DACL_SECURITY_INFORMATION */, null, 0, out uint length);
        byte[] descriptor = new byte[length];
        Assert.True(GetFileSecurity(path, 4, descriptor, length, out _), $"GetFileSecurityW failed: {Marshal.GetLastPInvokeError()}");
        int offset = BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(16));
        return descriptor.AsSpan(offset, BinaryPrimitives.ReadUInt16LittleEndian(descriptor.AsSpan(offset + 2))).ToArray();
    }

    private static (AceQualifier Kind, string Sid, uint Mask)[] StoredExplicitRules(string path) => new RawAcl(StoredAcl(path), 0)
        .Cast<GenericAce>().Where(ace => (ace.AceFlags & AceFlags.Inherited) == 0).Cast<CommonAce>()
        .Select(ace => (ace.AceQualifier, ace.SecurityIdentifier.Value, unchecked((uint)ace.AccessMask))).ToArray();

    private static (AceQualifier Kind, string Sid, uint Mask)[] ExplicitRules(WindowsDacl dacl) => dacl.Entries
        .Where(entry => (entry.Flags & 0x10) == 0)
        .Select(entry => (entry.Kind == WindowsAceKind.Allow ? AceQualifier.AccessAllowed : AceQualifier.AccessDenied,
            entry.Principal!.Value.Id, entry.Mask!.Value)).ToArray();

    [LibraryImport("advapi32.dll", EntryPoint = "SetNamedSecurityInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint SetNamedSecurityInfo(string objectName, int objectType, uint securityInfo, nint owner, nint group,
        byte[] dacl, nint sacl);

    [LibraryImport("advapi32.dll", EntryPoint = "GetFileSecurityW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileSecurity(string path, uint information, byte[]? descriptor, uint length, out uint needed);
}
