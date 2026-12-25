using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>Expected edit revisions are checked again after the owned upload and before target mutation.</summary>
public sealed class RemoteEditTargetPublicationTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(RemoteProtocols.Sftp, "unchanged", false)]
    [InlineData(RemoteProtocols.Ftp, "unchanged", true)]
    [InlineData(RemoteProtocols.Sftp, "length", true)]
    [InlineData(RemoteProtocols.Sftp, "same-size-time", true)]
    [InlineData(RemoteProtocols.Ftp, "same-size-time", false)]
    [InlineData(RemoteProtocols.Ftp, "time", false)]
    [InlineData(RemoteProtocols.Sftp, "gone", false)]
    [InlineData(RemoteProtocols.Ftp, "link", true)]
    [InlineData(RemoteProtocols.Sftp, "directory", true)]
    public async Task Approved_replacement_does_not_overwrite_a_target_changed_during_upload(string protocol, string change, bool move)
    {
        using var rig = new Rig(protocol, atomic: false);
        var server = rig.Server;
        server.Dir("/owned");
        server.File("/sentinel", "link target stays");
        server.File(Target, "base");
        Snapshot? during = null;
        server.DuringUpload = () =>
        {
            switch (change)
            {
                case "length": server.Lookup(Target, false)!.Data = "someone else's longer bytes"u8.ToArray(); break;
                case "same-size-time": server.Lookup(Target, false)!.Data = "evil"u8.ToArray(); break;
                case "time": server.Lookup(Target, false)!.Modified = server.Lookup(Target, false)!.Modified.AddSeconds(3); break;
                case "gone": server.Dir("/owned").Children.Remove("notes.txt"); break;
                case "link": server.Link(Target, "/sentinel"); break;
                case "directory": server.Dir("/owned").Children.Remove("notes.txt"); server.Dir(Target); break;
            }
            during = rig.Snapshot();
        };
        var sourceHash = Hash(File.ReadAllBytes(rig.SourcePath));
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = move ? JobKind.Move : JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt",
            Options = new TransferOptions { Conflicts = ConflictPolicy.Replace },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.NotNull(during);
        Assert.Equal("link target stays", server.Read("/sentinel"));
        Assert.DoesNotContain(server.Dir("/owned").Children.Keys, n => n.StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal));
        if (change == "unchanged")
        {
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(sourceHash, rig.Snapshot().SHA256);
            Assert.Equal(!move, File.Exists(rig.SourcePath));
        }
        else
        {
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(during, rig.Snapshot());
            Assert.Equal(sourceHash, Hash(File.ReadAllBytes(rig.SourcePath)));
            Assert.Equal(0, job.BytesDone);
            Assert.Contains(job.Issues, i => i.Message.ToString().Contains(
                change == "same-size-time" ? "destination content changed on the server" : "destination changed on the server",
                StringComparison.Ordinal));
        }
    }

    public static TheoryData<string, string, bool> Cases
    {
        get
        {
            var cases = new TheoryData<string, string, bool>();
            foreach (string protocol in new[] { RemoteProtocols.Sftp, RemoteProtocols.Ftp, RemoteProtocols.FtpExplicitTls, RemoteProtocols.FtpImplicitTls })
                foreach (string change in new[] { "unchanged", "length", "time", "same-size-time", "gone", "link", "directory", "appeared" })
                    foreach (bool atomic in new[] { false, true }) cases.Add(protocol, change, atomic);
            return cases;
        }
    }

    [Theory]
    [InlineData(RemoteProtocols.Sftp)]
    [InlineData(RemoteProtocols.Ftp)]
    public async Task Edit_refuses_same_metadata_content_change_before_upload(string protocol)
    {
        using var rig = new Rig(protocol, atomic: false);
        var server = rig.Server;
        server.Dir("/owned");
        server.File(Target, "base");
        var expected = new ContentRevision(4, server.Lookup(Target, false)!.Modified.Ticks);
        server.Lookup(Target, false)!.Data = "evil"u8.ToArray();
        Snapshot changed = rig.Snapshot();
        string sourceHash = Hash(File.ReadAllBytes(rig.SourcePath));
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt",
            ExpectedTarget = expected, ExpectedTargetSha256 = Hash("base"u8.ToArray()),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Skip },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal(changed, rig.Snapshot());
        Assert.Equal(sourceHash, Hash(File.ReadAllBytes(rig.SourcePath)));
        Assert.Equal(0, job.BytesDone);
        Assert.DoesNotContain(rig.Calls, c => c.Operation is "CreateNew" or "Rename" or "TryReplace" or "Delete");
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("content changed", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Edit_target_is_rechecked_after_upload_before_publication(string protocol, string change, bool atomic)
    {
        using var rig = new Rig(protocol, atomic);
        var server = rig.Server;
        server.Dir("/owned");
        server.File("/sentinel", "owned link target stays");
        if (change != "appeared") server.File(Target, "base");
        Snapshot initial = rig.Snapshot();
        ContentRevision? expected = change == "appeared" ? null : new(4, server.Lookup(Target, false)!.Modified.Ticks);
        Snapshot? during = null;
        int mutationAt = -1;
        server.DuringUpload = () =>
        {
            switch (change)
            {
                case "length": server.Lookup(Target, false)!.Data = "theirs, longer"u8.ToArray(); break;
                case "same-size-time": server.Lookup(Target, false)!.Data = "evil"u8.ToArray(); break;
                case "time": server.Lookup(Target, false)!.Modified = server.Lookup(Target, false)!.Modified.AddSeconds(1); break;
                case "gone": server.Dir("/owned").Children.Remove("notes.txt"); break;
                case "link": server.Link(Target, "/sentinel"); break;
                case "directory": server.Dir("/owned").Children.Remove("notes.txt"); server.Dir(Target); break;
                case "appeared": server.File(Target, "late arrival"); break;
            }
            during = rig.Snapshot();
            mutationAt = rig.Calls.Count;
        };
        string sourceHash = Hash(File.ReadAllBytes(rig.SourcePath));
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt", ExpectedTarget = expected,
            ExpectedTargetSha256 = expected is null ? null : Hash("base"u8.ToArray()),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Skip },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Snapshot after = rig.Snapshot();
        string[] names = server.Dir("/owned").Children.Keys.ToArray();
        var calls = rig.Calls.ToArray();
        var targetCalls = calls.Where(c => c.Path == Target && c.Operation is "Rename" or "TryReplace" or "Delete" or "MoveTo").ToArray();
        string sourceAfter = Hash(File.ReadAllBytes(rig.SourcePath));
        string sentinel = server.Read("/sentinel");
        output.WriteLine("EDIT_TARGET_PUBLICATION " + JsonSerializer.Serialize(new
        {
            protocol, change, atomic, Initial = initial, Expected = expected, During = during, After = after,
            MutationAt = mutationAt, Calls = calls, TargetCalls = targetCalls, Names = names,
            State = job.State.ToString(), job.BytesDone, rig.Decisions,
            Issues = job.Issues.Select(i => new { i.Message, Outcome = i.Outcome.ToString() }).ToArray(),
            SourceBefore = sourceHash, SourceAfter = sourceAfter, rig.SourcePath, rig.Root,
            Sentinel = sentinel, ActualOwnedWorkingFileAndUploadExecutor = true, ControlledInMemoryChannel = true,
            NativeServerOrAtomicCASOrPostCheckRaceQualified = false,
        }));
        Assert.NotNull(during);
        Assert.Equal(sourceHash, sourceAfter);
        Assert.Equal("owned link target stays", sentinel);
        Assert.Equal(change == "gone" ? [] : new[] { "notes.txt" }, names);
        Assert.Contains(calls.Skip(mutationAt), c => c.Operation == "List" && c.Path == "/owned");
        if (change == "unchanged")
        {
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(sourceHash, after.SHA256);
            Assert.Equal(new FileInfo(rig.SourcePath).Length, job.BytesDone);
            Assert.Equal(0, rig.Decisions);
        }
        else
        {
            Assert.Equal(during, after);
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(0, job.BytesDone);
            Assert.Equal(change == "appeared" ? 1 : 0, rig.Decisions);
            if (change == "appeared") Assert.Single(targetCalls, c => c.Operation == "Rename");
            else
            {
                Assert.Empty(targetCalls);
                Assert.Contains(job.Issues, i => i.Message.ToString().Contains("Not written:", StringComparison.Ordinal));
            }
        }
    }

    [Theory]
    [InlineData(RemoteProtocols.Sftp, "same-size-time", false)]
    [InlineData(RemoteProtocols.Ftp, "same-size-time", false)]
    [InlineData(RemoteProtocols.FtpExplicitTls, "metadata", false)]
    [InlineData(RemoteProtocols.FtpImplicitTls, "gone", false)]
    [InlineData(RemoteProtocols.Sftp, "same-size-time", true)]
    [InlineData(RemoteProtocols.Ftp, "gone", true)]
    public async Task Non_atomic_fallback_does_not_delete_a_target_changed_after_final_check(string protocol, string change, bool edit)
    {
        using var rig = new Rig(protocol, atomic: false);
        var server = rig.Server;
        server.Dir("/owned");
        server.File(Target, "base");
        var expected = new ContentRevision(4, server.Lookup(Target, false)!.Modified.Ticks);
        string sourceHash = Hash(File.ReadAllBytes(rig.SourcePath));
        Snapshot? changed = null;
        rig.BeforeTryReplace = () =>
        {
            var target = server.Lookup(Target, false)!;
            switch (change)
            {
                case "same-size-time": target.Data = "evil"u8.ToArray(); break;
                case "metadata": target.Modified = target.Modified.AddSeconds(3); break;
                case "gone": server.Dir("/owned").Children.Remove("notes.txt"); break;
            }
            changed = rig.Snapshot();
        };
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt",
            ExpectedTarget = edit ? expected : null,
            ExpectedTargetSha256 = edit ? Hash("base"u8.ToArray()) : null,
            Options = new TransferOptions { Conflicts = edit ? ConflictPolicy.Skip : ConflictPolicy.Replace },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.NotNull(changed);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal(changed, rig.Snapshot());
        Assert.Equal(sourceHash, Hash(File.ReadAllBytes(rig.SourcePath)));
        Assert.Equal(0, job.BytesDone);
        Assert.DoesNotContain(server.Dir("/owned").Children.Keys,
            name => name.StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal));
        Assert.Contains(rig.Calls, call => call.Operation == "TryReplace" && call.Path == Target);
        Assert.DoesNotContain(rig.Calls, call => call.Operation == "Delete" && call.Path == Target);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("Not written:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RemoteProtocols.Sftp, "content", false)]
    [InlineData(RemoteProtocols.Ftp, "content", false)]
    [InlineData(RemoteProtocols.FtpExplicitTls, "content", false)]
    [InlineData(RemoteProtocols.FtpImplicitTls, "content", false)]
    [InlineData(RemoteProtocols.Sftp, "metadata", false)]
    [InlineData(RemoteProtocols.Ftp, "metadata", false)]
    [InlineData(RemoteProtocols.Sftp, "content", true)]
    [InlineData(RemoteProtocols.Ftp, "metadata", true)]
    public async Task Non_atomic_replacement_refuses_a_target_changed_during_backup_rename(string protocol, string change, bool edit)
    {
        using var rig = new Rig(protocol, atomic: false);
        var server = rig.Server;
        server.Dir("/owned");
        server.File(Target, "base");
        var expected = new ContentRevision(4, server.Lookup(Target, false)!.Modified.Ticks);
        string sourceHash = Hash(File.ReadAllBytes(rig.SourcePath));
        rig.BeforeMove = (source, backup) =>
        {
            if (source != Target || !backup.StartsWith("/owned/.fc-", StringComparison.Ordinal)) return;
            var target = server.Lookup(Target, false)!;
            if (change == "content") target.Data = "evil"u8.ToArray();
            else target.Modified = target.Modified.AddSeconds(3);
        };
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt",
            ExpectedTarget = edit ? expected : null,
            ExpectedTargetSha256 = edit ? Hash("base"u8.ToArray()) : null,
            Options = new TransferOptions { Conflicts = edit ? ConflictPolicy.Skip : ConflictPolicy.Replace },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        var interrupted = Assert.Single(JournalRecovery.Scan(Path.Join(rig.Root, "journal")));
        var intent = Assert.Single(interrupted.OpenIntents, i => i.Operation == "remote-replace-backup");
        Assert.Null(server.Lookup(Target, false));
        Assert.Equal(change == "content" ? "evil" : "base", server.Read(intent.Target!));
        Assert.NotNull(server.Lookup(intent.Staged!, false));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal(sourceHash, Hash(File.ReadAllBytes(rig.SourcePath)));
        Assert.DoesNotContain(rig.Calls, call => call.Operation == "Rename" && call.Path == Target);
        Assert.DoesNotContain(rig.Calls, call => call.Operation == "Delete" && call.Path == intent.Target);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains(intent.Target!, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RemoteProtocols.Sftp)]
    [InlineData(RemoteProtocols.Ftp)]
    [InlineData(RemoteProtocols.FtpExplicitTls)]
    [InlineData(RemoteProtocols.FtpImplicitTls)]
    public async Task Non_atomic_replacement_refuses_a_new_public_item_after_backup_rename(string protocol)
    {
        using var rig = new Rig(protocol, atomic: false);
        var server = rig.Server;
        server.Dir("/owned");
        server.File(Target, "base");
        string sourceHash = Hash(File.ReadAllBytes(rig.SourcePath));
        rig.AfterMove = (source, backup) =>
        {
            if (source == Target && backup.StartsWith("/owned/.fc-", StringComparison.Ordinal))
                server.File(Target, "intruder");
        };
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt",
            Options = new TransferOptions { Conflicts = ConflictPolicy.Replace },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        var interrupted = Assert.Single(JournalRecovery.Scan(Path.Join(rig.Root, "journal")));
        var intent = Assert.Single(interrupted.OpenIntents, i => i.Operation == "remote-replace-backup");
        Assert.Equal("intruder", server.Read(Target));
        Assert.Equal("base", server.Read(intent.Target!));
        Assert.NotNull(server.Lookup(intent.Staged!, false));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal(sourceHash, Hash(File.ReadAllBytes(rig.SourcePath)));
        Assert.DoesNotContain(rig.Calls, call => call.Operation == "Rename" && call.Path == Target);
        Assert.DoesNotContain(rig.Calls, call => call.Operation == "Delete" && call.Path == intent.Target);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains(intent.Target!, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RemoteProtocols.Sftp, "backup-move")]
    [InlineData(RemoteProtocols.Ftp, "backup-move")]
    [InlineData(RemoteProtocols.Sftp, "backup-move-uncertain")]
    [InlineData(RemoteProtocols.FtpExplicitTls, "publish")]
    [InlineData(RemoteProtocols.FtpImplicitTls, "publish")]
    [InlineData(RemoteProtocols.FtpExplicitTls, "publish-uncertain")]
    [InlineData(RemoteProtocols.Sftp, "backup-cleanup")]
    [InlineData(RemoteProtocols.Ftp, "backup-cleanup")]
    [InlineData(RemoteProtocols.Ftp, "backup-cleanup-uncertain")]
    public async Task Non_atomic_replacement_keeps_both_versions_and_an_open_review_on_server_failure(string protocol, string failure)
    {
        using var rig = new Rig(protocol, atomic: false);
        var server = rig.Server;
        server.Dir("/owned");
        server.File(Target, "base");
        string sourceHash = Hash(File.ReadAllBytes(rig.SourcePath));
        rig.BeforeMove = (source, target) =>
        {
            if (failure.StartsWith("backup-move", StringComparison.Ordinal) && source == Target && target.StartsWith("/owned/.fc-", StringComparison.Ordinal))
            {
                if (failure.EndsWith("uncertain", StringComparison.Ordinal)) RenameOnServer(server, source, target);
                throw new IOException("owned backup rename failure");
            }
        };
        rig.BeforeRename = (source, target) =>
        {
            if (failure.StartsWith("publish", StringComparison.Ordinal) && target == Target && source.StartsWith("/owned/.fc-", StringComparison.Ordinal))
            {
                if (failure.EndsWith("uncertain", StringComparison.Ordinal)) RenameOnServer(server, source, target);
                throw new IOException("owned stage publication failure");
            }
        };
        rig.BeforeDelete = path =>
        {
            if (failure.StartsWith("backup-cleanup", StringComparison.Ordinal) && path.StartsWith("/owned/.fc-", StringComparison.Ordinal))
            {
                if (failure.EndsWith("uncertain", StringComparison.Ordinal)) RemoveOnServer(server, path);
                throw new IOException("owned backup cleanup failure");
            }
        };
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt",
            Options = new TransferOptions { Conflicts = ConflictPolicy.Replace },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        var interrupted = Assert.Single(JournalRecovery.Scan(Path.Join(rig.Root, "journal")));
        var backup = Assert.Single(interrupted.OpenIntents, intent => intent.Operation == "remote-replace-backup");
        Assert.Equal(Target, backup.Path);
        Assert.StartsWith("/owned/.fc-", backup.Target);
        Assert.StartsWith("/owned/.fc-", backup.Staged);
        if (failure == "backup-move")
        {
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal("base", server.Read(Target));
            Assert.Null(server.Lookup(backup.Target!, false));
            Assert.True(File.Exists(rig.SourcePath));
        }
        else if (failure == "backup-move-uncertain")
        {
            Assert.Equal(JobState.Failed, job.State);
            Assert.Null(server.Lookup(Target, false));
            Assert.Equal("base", server.Read(backup.Target!));
            Assert.True(File.Exists(rig.SourcePath));
        }
        else if (failure == "publish")
        {
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal("base", server.Read(backup.Target!));
            Assert.Null(server.Lookup(Target, false));
            Assert.Equal(sourceHash, Hash(File.ReadAllBytes(rig.SourcePath)));
        }
        else if (failure == "publish-uncertain")
        {
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal("base", server.Read(backup.Target!));
            Assert.Equal(sourceHash, rig.Snapshot().SHA256);
            Assert.True(File.Exists(rig.SourcePath));
        }
        else
        {
            Assert.Equal(JobState.CompletedWithIssues, job.State);
            if (failure == "backup-cleanup-uncertain") Assert.Null(server.Lookup(backup.Target!, false));
            else Assert.Equal("base", server.Read(backup.Target!));
            Assert.Equal(sourceHash, rig.Snapshot().SHA256);
            Assert.False(File.Exists(rig.SourcePath));
        }
        if (failure is not ("backup-move" or "backup-cleanup-uncertain"))
            Assert.Contains(server.Dir("/owned").Children.Keys, name => name == RemotePath.Name(backup.Target!));
        if (failure is "backup-move" or "backup-move-uncertain" or "publish")
            Assert.Contains(server.Dir("/owned").Children.Keys, name => name == RemotePath.Name(backup.Staged!));
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains(backup.Target!, StringComparison.Ordinal));
    }

    private static void RenameOnServer(FakeSftpServer server, string source, string target)
    {
        lock (server.Lock)
        {
            var (from, fromName) = server.ParentOf(source);
            var (to, toName) = server.ParentOf(target);
            var entry = from.Children[fromName];
            from.Children.Remove(fromName);
            entry.Name = toName;
            to.Children.Add(toName, entry);
        }
    }

    private static void RemoveOnServer(FakeSftpServer server, string path)
    {
        lock (server.Lock)
        {
            var (parent, name) = server.ParentOf(path);
            parent.Children.Remove(name);
        }
    }

    [Theory]
    [InlineData(RemoteProtocols.Sftp, true)]
    [InlineData(RemoteProtocols.Sftp, false)]
    [InlineData(RemoteProtocols.Ftp, true)]
    [InlineData(RemoteProtocols.FtpExplicitTls, true)]
    [InlineData(RemoteProtocols.FtpImplicitTls, true)]
    public async Task Link_replacement_keeps_the_link_or_refuses_a_server_that_renames_its_target(string protocol, bool renamesLinksThemselves)
    {
        using var rig = new Rig(protocol, atomic: false);
        rig.Server.Dir("/owned");
        rig.Server.File("/owned/target.txt", "target contents");
        rig.Server.Link(Target, "/owned/target.txt");
        rig.Server.RenamesLinksThemselves = renamesLinksThemselves;
        if (renamesLinksThemselves)
            rig.BeforeRename = (_, target) =>
            {
                if (target == Target) throw new IOException("publication failed after moving link aside");
            };
        var job = rig.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(rig.SourcePath, EntryKind.File)],
            Destination = SftpProvider.At(rig.Profile, "/owned"), NewName = "notes.txt",
            Options = new TransferOptions { Conflicts = ConflictPolicy.Replace },
        });
        rig.Jobs.MaxConcurrent = 4; rig.Jobs.Schedule();
        var clock = Stopwatch.StartNew();
        while (!job.State.IsFinished() || rig.Jobs.HasActiveWork)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("target contents", rig.Server.Read("/owned/target.txt"));
        Assert.True(File.Exists(rig.SourcePath));
        if (renamesLinksThemselves)
        {
            var interrupted = Assert.Single(JournalRecovery.Scan(Path.Join(rig.Root, "journal")));
            var backup = Assert.Single(interrupted.OpenIntents, i => i.Operation == "remote-replace-backup");
            Assert.Null(rig.Server.Lookup(Target, false));
            Assert.Equal("/owned/target.txt", rig.Server.Lookup(backup.Target!, false)!.LinkTarget);
            Assert.NotNull(rig.Server.Lookup(backup.Staged!, false));
        }
        else
        {
            Assert.Equal("/owned/target.txt", rig.Server.Lookup(Target, false)!.LinkTarget);
            Assert.Empty(JournalRecovery.Scan(Path.Join(rig.Root, "journal")));
            Assert.DoesNotContain(rig.Server.Dir("/owned").Children.Keys,
                name => name.StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal));
        }
    }

    private const string Target = "/owned/notes.txt";
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private sealed record Snapshot(string Kind, long Length, long ModifiedTicks, string? SHA256, string? Link);
    private sealed record Call(string Operation, string Path, string? Source = null);
    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("fc-edit-target-").FullName;
        public string SourcePath { get; }
        public FakeSftpServer Server { get; } = new();
        public RemoteProfile Profile { get; }
        public JobManager Jobs { get; }
        public ConcurrentQueue<Call> Calls { get; } = new();
        public Action? BeforeTryReplace;
        public Action<string, string>? BeforeRename;
        public Action<string, string>? BeforeMove;
        public Action<string, string>? AfterMove;
        public Action<string>? BeforeDelete;
        public int Decisions;
        private readonly SftpConnections connections;
        public Rig(string protocol, bool atomic)
        {
            SourcePath = Path.Join(Root, "working.txt"); File.WriteAllBytes(SourcePath, "mine edited bytes"u8.ToArray());
            Server.PosixRename = atomic;
            Profile = new() { Host = "owned.invalid", User = "user", Protocol = protocol, PlainTextAccepted = true };
            var interaction = new ScriptedInteraction { HostKeyAnswer = HostKeyDecision.AcceptOnce };
            for (int i = 0; i < 10; i++) interaction.Secrets.Enqueue("secret");
            connections = new SftpConnections(id => id == Profile.Id ? Profile : null,
                new Connector(Server, Calls, () => BeforeTryReplace?.Invoke(),
                    (source, target) => BeforeRename?.Invoke(source, target),
                    (source, target) => BeforeMove?.Invoke(source, target),
                    (source, target) => AfterMove?.Invoke(source, target),
                    path => BeforeDelete?.Invoke(path)),
                new HostKeyTrust(Path.Join(Root, "known_hosts"), []), new SessionSecretStore(), interaction);
            var providers = new ProviderRegistry(); providers.Register(new LocalFileSystemProvider());
            providers.Register(new SftpProvider(connections, () => [Profile], p => p)); SftpJobs.Register();
            Jobs = new JobManager(new PortableFileOperations(), providers, Path.Join(Root, "journal")) { MaxConcurrent = 0 };
            Jobs.DecisionRequested += d => { Interlocked.Increment(ref Decisions); d.Resolve(new Decision(DecisionAction.Skip)); };
        }
        public Snapshot Snapshot()
        {
            var node = Server.Lookup(Target, false);
            return node is null ? new("missing", 0, 0, null, null)
                : new(node.LinkTarget is not null ? "link" : node.IsDirectory ? "directory" : "file",
                    node.Data.LongLength, node.Modified.Ticks, Hash(node.Data), node.LinkTarget);
        }
        public void Dispose()
        {
            foreach (var job in Jobs.Jobs) job.Cancel();
            Assert.True(SpinWait.SpinUntil(() => !Jobs.HasActiveWork, TimeSpan.FromSeconds(3)));
            connections.Dispose(); Assert.Equal(0, Server.ActiveChannels);
            string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(parent, Path.GetFullPath(Root));
            Directory.Delete(Root, recursive: true); Assert.False(Directory.Exists(Root));
        }
    }
    private sealed class Connector(FakeSftpServer server, ConcurrentQueue<Call> calls, Action beforeTryReplace,
        Action<string, string> beforeRename, Action<string, string> beforeMove,
        Action<string, string> afterMove, Action<string> beforeDelete) : ISftpConnector
    {
        public ISftpChannel Connect(RemoteProfile profile, ConnectContext context, CancellationToken ct)
            => new Channel(new FakeConnector(server).Connect(profile, context, ct), calls, beforeTryReplace,
                beforeRename, beforeMove, afterMove, beforeDelete);
    }
    private sealed class Channel(ISftpChannel inner, ConcurrentQueue<Call> calls, Action beforeTryReplace,
        Action<string, string> beforeRename, Action<string, string> beforeMove,
        Action<string, string> afterMove, Action<string> beforeDelete) : ISftpChannel
    {
        public bool IsConnected => inner.IsConnected;
        public bool RenamesLinksThemselves => inner.RenamesLinksThemselves;
        public string HomeDirectory => inner.HomeDirectory;
        public IReadOnlyList<IRemoteEntry> List(string path, CancellationToken ct)
        {
            calls.Enqueue(new("List", path));
            return inner.List(path, ct).Select(e => (IRemoteEntry)new Entry(e, calls, beforeMove, afterMove, beforeDelete)).ToArray();
        }
        public RemoteStat? Stat(string path) { calls.Enqueue(new("Stat", path)); return inner.Stat(path); }
        public bool LooksUpLinksThemselves => inner.LooksUpLinksThemselves;
        public RemoteStat? LookupExact(string path, CancellationToken ct) { calls.Enqueue(new("LookupExact", path)); return inner.LookupExact(path, ct); }
        public Stream OpenRead(string path) { calls.Enqueue(new("OpenRead", path)); return inner.OpenRead(path); }
        public Stream CreateNew(string path) { calls.Enqueue(new("CreateNew", path)); return inner.CreateNew(path); }
        public Stream OpenWriteAt(string path, long offset) { calls.Enqueue(new("OpenWriteAt", path)); return inner.OpenWriteAt(path, offset); }
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Rename(string source, string target)
        {
            calls.Enqueue(new("Rename", target, source));
            beforeRename(source, target);
            inner.Rename(source, target);
        }
        public bool TryReplace(string source, string target)
        {
            calls.Enqueue(new("TryReplace", target, source));
            beforeTryReplace();
            return inner.TryReplace(source, target);
        }
        public void SetModified(string path, DateTime utc) => inner.SetModified(path, utc);
        public void Dispose() => inner.Dispose();
    }
    private sealed class Entry(IRemoteEntry inner, ConcurrentQueue<Call> calls,
        Action<string, string> beforeMove, Action<string, string> afterMove,
        Action<string> beforeDelete) : IRemoteEntry
    {
        public string Name => inner.Name;
        public string FullPath => inner.FullPath;
        public bool IsDirectory => inner.IsDirectory;
        public bool IsLink => inner.IsLink;
        public long Size => inner.Size;
        public DateTime ModifiedUtc => inner.ModifiedUtc;
        public void Delete() { calls.Enqueue(new("Delete", FullPath)); beforeDelete(FullPath); inner.Delete(); }
        public void MoveTo(string path)
        {
            string source = FullPath;
            calls.Enqueue(new("MoveTo", path, source));
            beforeMove(source, path);
            inner.MoveTo(path);
            afterMove(source, path);
        }
    }
}
