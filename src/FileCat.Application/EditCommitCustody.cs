using FileCat.Core.Edit;
using FileCat.Core.Jobs;

namespace FileCat.Edits;

/// <summary>
/// Owns the sealed working-copy snapshot (and any archive readback password) from job registration through its
/// terminal outcome. Both hosts use the same rule: a fast job is registered before it starts, completion is claimed
/// once, and the snapshot is released only after the finished job's publication and journal have returned.
/// </summary>
public sealed class EditCommitCustody<TJob, TCopy, TSecret>
    where TJob : notnull
    where TCopy : class, IDisposable
    where TSecret : class, IDisposable
{
    private readonly Dictionary<TJob, Pending> _pending = [];

    public int Count => _pending.Count;

    public sealed class Pending(EditSessionRecord session, TCopy copy, TSecret? readbackPassword)
    {
        private TCopy? _copy = copy;
        private TSecret? _readbackPassword = readbackPassword;
        internal bool Finishing;
        internal bool Released;

        public EditSessionRecord Session { get; } = session;
        public TCopy Copy => _copy ?? throw new ObjectDisposedException(nameof(Pending));
        public TSecret? ReadbackPassword => _readbackPassword;
        public bool IsReleased => Released;

        /// <summary>Release under the host's direct-mutation owner, after the job has retired.</summary>
        public void Release(JobState state)
        {
            if (!Finishing || !state.IsFinished())
                throw new InvalidOperationException("The edit job has not reached its owned finished outcome.");
            Released = true;
            var copy = Interlocked.Exchange(ref _copy, null);
            var secret = Interlocked.Exchange(ref _readbackPassword, null);
            try { copy?.Dispose(); }
            finally { secret?.Dispose(); }
        }
    }

    public bool Contains(TJob job) => _pending.ContainsKey(job);

    public bool AnyForSession(string id) => _pending.Values.Any(commit => commit.Session.Id == id);

    /// <summary>Call inside the job manager's registration callback, before the worker can finish.</summary>
    public void Register(TJob job, EditSessionRecord session, TCopy copy, TSecret? readbackPassword = null) =>
        _pending.Add(job, new Pending(session, copy, readbackPassword));

    /// <summary>Only a terminal job may be acknowledged, and only one callback may do it.</summary>
    public bool TryBeginFinish(TJob job, JobState state, out Pending? commit)
    {
        commit = null;
        if (!state.IsFinished() || !_pending.TryGetValue(job, out var found) || found.Finishing) return false;
        found.Finishing = true;
        commit = found;
        return true;
    }

    /// <summary>Submission failed after registration. The caller still owns disposal of its local resources.</summary>
    public void AbandonRegistration(TJob job) => _pending.Remove(job);

    /// <summary>
    /// Call on the owning UI loop after <see cref="Pending.Release"/> returns (or throws after attempting cleanup).
    /// The registration stays visible until cleanup is finished, so another UI action cannot borrow its session.
    /// </summary>
    public void CompleteFinish(TJob job, JobState state)
    {
        if (!state.IsFinished() || !_pending.TryGetValue(job, out var commit) || !commit.Finishing || !commit.Released)
            throw new InvalidOperationException("The edit commit has not reached its owned finished outcome.");
        _pending.Remove(job);
    }

    /// <summary>A completed-with-issues native archive can be acknowledged only with its publication receipt.</summary>
    public static bool CanAcknowledge(EditSessionRecord session, JobState state, bool nativePublication) =>
        state == JobState.Completed || session.IsNativeArchive && state == JobState.CompletedWithIssues && nativePublication;
}
