using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.6: a private root with the production Unix job backends (CAB and the other write formats) and their
/// WorkerProbe children, whose roles are recorded, and a decision handler that records each request and answers it, or
/// holds it until the test answers. Shared by the job-level CAB classes <c>CabReviewTests</c>, <c>CabNativeJobTests</c>
/// and <c>CabSignedChangeTests</c>.
/// </summary>
internal sealed class CabJobLane : IDisposable
{
    internal const string AssessRole = "archive-assess-v2", TransformRole = "archive-transform-v2", VerifyRole = "archive-verify-v2";
    internal static readonly ArchiveWriteProfile Preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
    internal static readonly DateTime Ordinary = DateTime.UnixEpoch.AddSeconds(1700000000);
    private static readonly ArchiveWriteFormat[] Formats = [ArchiveWriteFormat.Cab, ArchiveWriteFormat.Zip, ArchiveWriteFormat.Tar,
        ArchiveWriteFormat.SevenZip, ArchiveWriteFormat.Rar5, ArchiveWriteFormat.Gzip];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TempDir temp = new();
    private readonly List<string> workers = [];
    private readonly Queue<PendingDecision> held = new();
    private readonly SemaphoreSlim holding = new(0);

    internal CabJobLane()
    {
        Root = UnixFiles.RealPath(temp.Path) ?? throw new IOException("The test directory has no native identity.");
        File.SetUnixFileMode(Root, (UnixFileMode)0x1c0);
        Journals = Path.Combine(Root, "journals");
        Manager = CreateManager();
    }

    internal string Root { get; }
    internal string Journals { get; }
    internal List<ConfirmRequest> Decisions { get; } = [];
    /// <summary>The answer to each request; null holds the request until the test resolves it (<see cref="NextHeld"/>).</summary>
    internal Func<ConfirmRequest, DecisionAction?> Answer { get; set; } = _ => DecisionAction.CancelJob;
    /// <summary>Runs on the job's thread after an answer was given and before the job goes on.</summary>
    internal Action<ConfirmRequest>? Answered { get; set; }
    /// <summary>Takes the place of the job's assessment child (a scripted worker).</summary>
    internal Func<Guid, IArchiveWorkerProcess>? ScriptedAssessment { get; set; }
    /// <summary>Takes the place of the job's transform child (a scripted worker).</summary>
    internal Func<Guid, IArchiveWorkerProcess>? ScriptedTransform { get; set; }
    /// <summary>Runs as a job's worker is about to start, with the worker's role; the job waits for it.</summary>
    internal Action<string>? Starting { get; set; }
    internal JobManager Manager { get; private set; }
    internal ArchiveAssessmentClient Assessor { get; } = new((nonce, _) => Child.Start(nonce, AssessRole), protocolVersion: 2);
    /// <summary>The roles of the workers the jobs started, in order (the lane's own reviews are not counted).</summary>
    internal IReadOnlyList<string> Workers { get { lock (workers) return workers.ToArray(); } }

    internal static void Native()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("Production Unix CAB job lane.");
    }

    internal void ClearWorkers() { lock (workers) workers.Clear(); }

    /// <summary>A new manager over the same journal folder, as after a restart; nothing of the old one carries over.</summary>
    internal JobManager Restart() => Manager = CreateManager();

    private JobManager CreateManager()
    {
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(), Journals,
            new(Formats.Select(format => UnixArchiveJobBackend.Create(format,
                (nonce, _) => Start(nonce, AssessRole), (nonce, _) => Start(nonce, TransformRole), (nonce, _) => Start(nonce, VerifyRole)))));
        // Raised on the job's own thread, which waits for the answer after the handler returns.
        manager.DecisionRequested += pending =>
        {
            var request = Assert.IsType<ConfirmRequest>(pending.Request);
            lock (Decisions) Decisions.Add(request);
            if (Answer(request) is { } action)
            {
                pending.Resolve(new Decision(action));
                Answered?.Invoke(request);
                return;
            }
            lock (held) held.Enqueue(pending);
            holding.Release();
        };
        return manager;
    }

    private IArchiveWorkerProcess Start(Guid nonce, string role)
    {
        Starting?.Invoke(role);
        lock (workers) workers.Add(role);
        return role == AssessRole && ScriptedAssessment is { } scripted ? scripted(nonce)
            : role == TransformRole && ScriptedTransform is { } transform ? transform(nonce) : Child.Start(nonce, role);
    }

    internal string Write(string relative, byte[] bytes, DateTime? modifiedUtc = null)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, modifiedUtc ?? Ordinary);
        return path;
    }

    internal string Folder(string relative) => Directory.CreateDirectory(Path.Combine(Root, relative)).FullName;

    /// <summary>Writes <paramref name="cabinet"/> below the root and reviews it as a command does before it submits a job.</summary>
    internal async Task<(string Path, ArchiveTargetReview Reviewed)> Review(string name, byte[] cabinet)
    {
        string path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, cabinet);
        return (path, await Review(path));
    }

    internal Task<ArchiveTargetReview> Review(string path) =>
        new ArchiveTargetReviewer(UnixArchiveTargetReadLease.Open, Assessor).ReviewAsync(path, Preserve, null, Ct);

    internal ArchivePlan Pack(string name, ArchiveWriteProfile profile, params ArchiveChange[] changes) =>
        new(Path.Combine(Root, name), null, changes, Profile: profile);

    /// <summary>A plan bound to the cabinet's current native observation without a review, for a cabinet the review refuses.</summary>
    internal static ArchivePlan Unreviewed(string path, params ArchiveChange[] changes)
    {
        using var lease = UnixArchiveTargetReadLease.Open(path, Ct);
        var native = lease.File.Observe(Ct);
        var modified = native.MemberModified ?? throw new IOException("The target has no modification time.");
        var baseline = new ArchiveBaseline(native.Version.Length,
            DateTimeOffset.FromUnixTimeSeconds(modified.Seconds).AddTicks(modified.Nanoseconds / 100).UtcTicks, native.Version.Sha256);
        return new ArchivePlan(path, baseline, changes, Profile: Preserve) { NativeBaseline = native };
    }

    internal Job Submit(ArchivePlan plan) => Manager.SubmitArchive(plan, null);

    internal async Task<Job> Run(ArchivePlan plan, Action<Job>? watch = null)
    {
        var job = Submit(plan);
        await Wait(job, watch);
        return job;
    }

    /// <summary>
    /// Runs <paramref name="plan"/> and cancels its job as its worker of <paramref name="role"/> starts: the transform once
    /// the job entered Rebuilding, the verifier once it entered Checking, either before anything is saved.
    /// </summary>
    internal async Task<Job> RunCanceledAt(ArchivePlan plan, string role)
    {
        Job? running = null;
        var previous = Starting;
        Starting = started =>
        {
            previous?.Invoke(started);
            if (started == role) Volatile.Read(ref running)!.Cancel();
        };
        try
        {
            var job = Manager.SubmitArchive(plan, null, register: submitted => Volatile.Write(ref running, submitted));
            await Wait(job);
            return job;
        }
        finally { Starting = previous; }
    }

    internal static async Task Wait(Job job, Action<Job>? watch = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(300));
        while (!job.State.IsFinished())
        {
            watch?.Invoke(job);
            await Task.Delay(10, deadline.Token);
        }
    }

    /// <summary>The next request whose answer was held; the job waits for it.</summary>
    internal async Task<PendingDecision> NextHeld()
    {
        if (!await holding.WaitAsync(TimeSpan.FromSeconds(120), Ct)) throw new TimeoutException("No job asked a held question.");
        lock (held) return held.Dequeue();
    }

    internal static string[] PrivateDirectories(string folder) =>
        Directory.GetDirectories(folder, ArchiveExchangeUpdateFacts.PrivateDirectoryPrefix + "*");

    internal string JournalOf(Job job) => Assert.Single(Directory.GetFiles(Journals, "job-*-" + job.ShortId + ".fcj"));

    /// <summary>The archive transactions (stage, sidecars and their records) that <paramref name="job"/> reserved.</summary>
    internal int TransactionsOf(Job job) => JournalRecovery.ReadArchiveTransactions(JournalOf(job)).Transactions.Count;

    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>The job's own review, as <c>ArchiveNativeJobBackend.ExecuteCore</c> prepares it; the result owns the inputs.</summary>
    internal static IDisposable Prepare(ArchivePlan request, ArchiveAssessment? source, out ArchiveWorkflowReview review)
    {
        var planning = new ArchiveJobPlanning(request, Ct);
        var selection = planning.CaptureInputs(UnixArchiveSelectionTree.Open, Ct);
        IDisposable owned;
        ArchiveCapturedInputs captured;
        if (selection is null)
        {
            var empty = new ArchiveCapturedInputs();
            owned = empty; captured = empty;
            try { empty.RetainSelection(planning.RetainedNameChars, planning.RetainedHeapBytes); empty.Seal(Ct); }
            catch { empty.Dispose(); throw; }
        }
        else { owned = selection; captured = selection.Inputs; }
        try { review = planning.Review(source, selection, captured, Ct); }
        catch { owned.Dispose(); throw; }
        return owned;
    }

    public void Dispose()
    {
        // A held question that a failed test left open would keep its job waiting.
        lock (held) while (held.Count > 0) held.Dequeue().Resolve(new Decision(DecisionAction.CancelJob));
        holding.Dispose();
        temp.Dispose();
    }
}
