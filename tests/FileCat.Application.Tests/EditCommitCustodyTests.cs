using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using FileCat.Edits;

namespace FileCat.Application.Tests;

public sealed class EditCommitCustodyTests
{
    [Fact]
    public void A_private_snapshot_stays_owned_until_the_finished_job_is_claimed_and_released_once()
    {
        var custody = new EditCommitCustody<string, Owned, Owned>();
        var session = new EditSessionRecord { Id = "edit-1", Kind = EditSessionRecord.RemoteKind };
        var copy = new Owned();
        var secret = new Owned();
        custody.Register("job-1", session, copy, secret);
        Assert.True(custody.AnyForSession(session.Id));
        Assert.False(custody.TryBeginFinish("job-1", JobState.Running, out var unfinished));
        Assert.Null(unfinished);
        Assert.Throws<InvalidOperationException>(() => custody.CompleteFinish("job-1", JobState.Running));
        Assert.Equal(0, copy.Disposals);
        Assert.Equal(0, secret.Disposals);

        Assert.True(custody.TryBeginFinish("job-1", JobState.Completed, out var pending));
        Assert.Same(copy, pending!.Copy);
        Assert.Same(secret, pending.ReadbackPassword);
        Assert.Throws<InvalidOperationException>(() => pending.Release(JobState.Running));
        Assert.Equal(0, copy.Disposals);
        Assert.False(custody.TryBeginFinish("job-1", JobState.Completed, out _));
        Assert.True(EditCommitCustody<string, Owned, Owned>.CanAcknowledge(session, JobState.Completed, false));
        pending.Release(JobState.Completed);
        custody.CompleteFinish("job-1", JobState.Completed);
        Assert.Equal(1, copy.Disposals);
        Assert.Equal(1, secret.Disposals);
        Assert.False(custody.AnyForSession(session.Id));
        Assert.Throws<ObjectDisposedException>(() => _ = pending.Copy);
    }

    [Fact]
    public void Cancellation_and_unreceipted_archive_publication_keep_the_working_copy_unacknowledged()
    {
        var remote = new EditSessionRecord { Kind = EditSessionRecord.RemoteKind };
        var native = new EditSessionRecord { Kind = EditSessionRecord.ArchiveKind, ArchiveFormat = ArchiveWriteFormat.Tar };
        Assert.False(EditCommitCustody<string, Owned, Owned>.CanAcknowledge(remote, JobState.Canceled, false));
        Assert.False(EditCommitCustody<string, Owned, Owned>.CanAcknowledge(remote, JobState.CompletedWithIssues, true));
        Assert.False(EditCommitCustody<string, Owned, Owned>.CanAcknowledge(native, JobState.CompletedWithIssues, false));
        Assert.True(EditCommitCustody<string, Owned, Owned>.CanAcknowledge(native, JobState.CompletedWithIssues, true));
    }

    [Fact]
    public void Releasing_a_failed_snapshot_still_disposes_its_readback_secret()
    {
        var custody = new EditCommitCustody<string, Owned, Owned>();
        var copy = new Owned { Fail = true };
        var secret = new Owned();
        custody.Register("job-1", new EditSessionRecord { Id = "edit-1" }, copy, secret);
        Assert.True(custody.TryBeginFinish("job-1", JobState.Failed, out var pending));
        Assert.Throws<IOException>(() => pending!.Release(JobState.Failed));
        custody.CompleteFinish("job-1", JobState.Failed);
        Assert.Equal(1, copy.Disposals);
        Assert.Equal(1, secret.Disposals);
        Assert.False(custody.Contains("job-1"));
    }

    private sealed class Owned : IDisposable
    {
        internal int Disposals;
        internal bool Fail;
        public void Dispose()
        {
            Disposals++;
            if (Fail) throw new IOException("Snapshot cleanup failed.");
        }
    }
}
