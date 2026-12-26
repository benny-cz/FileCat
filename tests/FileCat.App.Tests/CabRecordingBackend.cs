using System.Buffers.Binary;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Archives;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;

namespace FileCat.App.Tests;

/// <summary>
/// The recording backend composed for a cabinet (TESTS.md §5.6). The target is held by this platform's own native lease,
/// as the application holds it, so the review, the edit of a member and the job see the file's real identity; the
/// assessment is the scripted one of <see cref="ArchiveTargetUpdateUiTests.Backend"/>, which for CAB is the strict catalog
/// itself, run in process over the file the lease holds. A job runs the production job core,
/// <see cref="ArchiveNativeJobBackend{T}"/>: it assesses the cabinet again, captures its inputs from the platform's
/// selection tree, asks the product's own decisions (CAB-RV-01 and the combined review) and makes the product's own
/// refusals. It rebuilds nothing: a transform or verification worker, a stage, a sidecar or a publication is refused and
/// counted, so a test that cancels at a question proves that nothing was encoded or written. With
/// <c>runJobs: false</c> a job only records its plan and completes, as the scripted backend's do.
/// </summary>
internal sealed class CabRecordingBackend : IArchiveJobBackend
{
    internal const string NothingRebuilt = "The recording backend rebuilds no archive.";
    internal const string Recorded = "Observed reviewed update dispatch.";
    private readonly ArchiveTargetUpdateUiTests.Backend scripted;
    private readonly IArchiveJobBackend core;
    private readonly bool runJobs;
    private readonly List<ArchivePlan> plans = [];
    private int rebuilds, reservations, leases;

    /// <param name="runJobs">Whether a job runs the production job core, or only records its plan and completes.</param>
    /// <param name="refusal">When set, the worker refuses every assessment with this reason.</param>
    internal CabRecordingBackend(ArchiveWriteFormat format = ArchiveWriteFormat.Cab, bool runJobs = true, ArchiveWriteReason? refusal = null)
    {
        scripted = new(format, 0);
        this.runJobs = runJobs;
        var assessor = refusal is { } reason
            ? new ArchiveAssessmentClient((nonce, _) => new ArchiveTargetUpdateUiTests.Process(nonce, (_, _, send) => Refused(send, reason)),
                protocolVersion: 2)
            : scripted.Assessor;
        core = new ArchiveNativeJobBackend<NoStage>(format, _ => ArchiveJobAvailability.Ready, (plan, ct) => new Scope(this, plan, ct),
            assessor, new ArchiveTransformClient(Rebuild, protocolVersion: 2), new ArchiveVerificationClient(Rebuild, protocolVersion: 2),
            supportsSourceRemoval: true, openReview: Open);
    }

    public ArchiveWriteFormat Format => core.Format;
    public ArchiveTargetReviewer? TargetReviewer => core.TargetReviewer;
    public ArchiveJobAvailability Availability(ArchivePlan plan) => core.Availability(plan);
    public void Execute(ArchiveJobExecution execution)
    {
        lock (plans) plans.Add(execution.Plan);
        if (runJobs) core.Execute(execution);
        else execution.Job.SetSummary(LocalizedText.Rendered(Recorded));
    }

    /// <summary>Every plan a job submitted to this backend, in order.</summary>
    internal IReadOnlyList<ArchivePlan> Plans { get { lock (plans) return plans.ToArray(); } }
    /// <summary>Transform and verification workers asked for: a job that got this far would have encoded data.</summary>
    internal int Rebuilds => Volatile.Read(ref rebuilds);
    /// <summary>Stages and sidecars asked for: a job that got this far would have written beside the archive.</summary>
    internal int Reservations => Volatile.Read(ref reservations);
    /// <summary>Native leases on the target still open (reviews, edits and job scopes).</summary>
    internal int ActiveLeases => Volatile.Read(ref leases);
    /// <summary>Assessments the scripted worker answered.</summary>
    internal int Assessments => scripted.Assessments;

    private IArchiveTargetReadLease Open(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IArchiveTargetReadLease lease = OperatingSystem.IsWindows()
            ? new WindowsArchiveJobBackend.ReadLease(path, ct) : UnixArchiveTargetReadLease.Open(path, ct);
        scripted.TargetPath = path; // The scripted assessment reads the file this lease holds.
        Interlocked.Increment(ref leases);
        return new Counted(this, lease);
    }

    private IArchiveWorkerProcess Rebuild(Guid nonce, TimeSpan cpu)
    {
        Interlocked.Increment(ref rebuilds);
        throw new InvalidOperationException(NothingRebuilt);
    }

    private static byte[] Refused(ArchiveWorkerProtocol send, ArchiveWriteReason reason)
    {
        using var output = new MemoryStream();
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, (int)reason);
        send.Write(output, ArchiveWorkerMessage.Refused, bytes);
        return output.ToArray();
    }

    private sealed class Counted(CabRecordingBackend owner, IArchiveTargetReadLease inner) : IArchiveTargetReadLease
    {
        private int disposed;
        public IArchiveRetainedFile File => inner.File;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { inner.Dispose(); }
            finally { Interlocked.Decrement(ref owner.leases); }
        }
    }

    /// <summary>The job's native authority: the reviewed target under the same lease as its review, real input trees.</summary>
    private sealed class Scope : IArchiveJobNativeScope<NoStage>
    {
        private readonly CabRecordingBackend owner;
        private readonly IArchiveTargetReadLease? lease;
        public ArchiveRetainedBinding? Original { get; }

        internal Scope(CabRecordingBackend owner, ArchivePlan plan, CancellationToken ct)
        {
            this.owner = owner;
            ct.ThrowIfCancellationRequested();
            if (plan.Baseline is null) return;
            lease = owner.Open(plan.ArchivePath, ct);
            try { Original = new(lease.File, lease.File.Observe(ct)); }
            catch { lease.Dispose(); throw; }
        }

        public IArchiveSelectionTree OpenInputTree(string path) => OperatingSystem.IsWindows()
            ? WindowsArchiveSelectionTree.Open(path) : UnixArchiveSelectionTree.Open(path);

        public ArchiveArtifactReservation Reserve(Guid nonce, ArchiveArtifactKind kind, long maximum)
        {
            Interlocked.Increment(ref owner.reservations);
            throw new InvalidOperationException(NothingRebuilt);
        }

        public NoStage Create(ArchiveArtifactReservation reservation) => throw new InvalidOperationException(NothingRebuilt);

        public ArchiveJobPublication Publish(JobJournal journal, ArchivePreparedContainer<NoStage> prepared,
            IReadOnlyDictionary<int, ArchiveRetainedBinding> inputs, CancellationToken ct) => throw new InvalidOperationException(NothingRebuilt);

        public void Dispose() => lease?.Dispose();
    }

    /// <summary>The stage type of a backend that never creates a stage.</summary>
    private sealed class NoStage : IArchiveRetainedStage
    {
        private NoStage() { }
        public string ObjectIdentity => throw Never();
        public ArchiveFileObservation Observe(CancellationToken ct) => throw Never();
        public void Review(ArchiveFileObservation expected, CancellationToken ct) => throw Never();
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct) => throw Never();
        public string ReviewCreation(ArchiveArtifactReservation reservation, CancellationToken ct) => throw Never();
        public Stream BeginEvidence(ArchiveArtifactReservation reservation, CancellationToken ct) => throw Never();
        public ArchiveFileObservation SealEvidence(CancellationToken ct) => throw Never();
        public void StopWrites() => throw Never();
        public Stream BeginRebuild(long exactMaximumLength, CancellationToken ct) => throw Never();
        public ArchiveFileObservation SealForVerification(CancellationToken ct) => throw Never();
        public void Dispose() { }
        private static InvalidOperationException Never() => new(NothingRebuilt);
    }
}

/// <summary>What the cabinet UI tests of TESTS.md §5.6 read from the window, and how they answer a job's decision.</summary>
internal static class CabUi
{
    internal static async Task Wait(Func<bool> condition, Func<string>? describe = null, int seconds = 60)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (clock.Elapsed > TimeSpan.FromSeconds(seconds))
                throw new TimeoutException("The cabinet UI did not reach the expected state. " + describe?.Invoke());
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The dialog in front: the card of the last overlay.</summary>
    internal static DialogCard? Card(Fixture f)
    {
        f.Window.UpdateLayout();
        return f.Window.GetVisualDescendants().OfType<Border>().LastOrDefault(value => value.Classes.Contains("backdrop"))?
            .GetVisualDescendants().OfType<DialogCard>().FirstOrDefault();
    }

    internal static string? Title(Fixture f) => Card(f)?.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(block => block.Classes.Contains("dialogTitle"))?.Text;

    /// <summary>The visible text blocks of the dialog in front, outside its title and buttons, as drawn.</summary>
    internal static string[] Lines(Fixture f) => Card(f) is not { } card ? [] : card.GetVisualDescendants().OfType<TextBlock>()
        .Where(block => block.IsEffectivelyVisible && !block.Classes.Contains("dialogTitle") &&
            block.FindAncestorOfType<Button>() is null)
        .Select(Drawn).Where(text => text.Length != 0).ToArray();

    internal static string Drawn(TextBlock block) => block.Inlines is { Count: > 0 } inlines
        ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";

    internal static string Describe(Job job) => $"{job.State}; decision: {job.Decision?.Request.Title ?? "none"}; {job.Summary}; " +
        JobIssue.Summarize(job.Issues);

    internal static string Screen(Fixture f) => $"Dialog: {Title(f)} | {string.Join(" | ", Lines(f))} | Notice: {f.Vm.Notification}";

    /// <summary>
    /// The application has handled the finished job: it showed the job's notice, which it does after refreshing the listings
    /// the job touched; it compared the tabs that show the archive through a link, which it does off the UI thread; and those
    /// listings are complete again. A command started earlier can meet that refresh.
    /// </summary>
    internal static async Task<string> Handled(Fixture f, Job job, params TabViewModel[] tabs)
    {
        await Wait(() => job.State.IsFinished(), () => Describe(job));
        // The job's own notice of its outcome; while it waited, its decision had a notice of its own.
        bool Outcome(UserNotification notice) => notice.Message.StartsWith(job.Title + ":", StringComparison.Ordinal) &&
            !notice.Message.StartsWith(job.Title + ": a decision is required", StringComparison.Ordinal);
        await Wait(() => f.Vm.RecentNotifications.Any(Outcome), () => Screen(f));
        // macOS reaches its temporary folder through /var, a link, while native jobs hold the archive with its folder resolved.
        await Wait(() => f.Vm.LinkedRefreshes.IsCompleted, () => Screen(f));
        foreach (var tab in tabs)
            await Wait(() => tab.Listing.State is ListingState.Complete or ListingState.Failed && !tab.Listing.IsRefreshing);
        return f.Vm.RecentNotifications.Last(Outcome).Message;
    }

    internal static void Press(Fixture f, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        f.Window.KeyPress(key, modifiers, physical, null);
        f.Window.KeyRelease(key, modifiers, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// TESTS.md §5.6, <c>CabSignedChangeUiTests</c>: the job's decision shows CAB-RV-01 for <paramref name="cabinet"/>; Cancel
    /// is the initial action; the Proceed button has the danger class; Enter on the opened decision does not proceed; after
    /// Cancel the file is unchanged and no job result claims a change.
    /// </summary>
    internal static async Task CancelAtTheSignatureQuestion(Fixture f, CabRecordingBackend backend, Job job, string cabinet, byte[] original)
    {
        await Wait(() => job.Decision is { Task.IsCompleted: false } || job.State.IsFinished(), () => Describe(job));
        Assert.False(job.State.IsFinished(), "The job asked nothing: " + Describe(job));
        var pending = job.Decision!;
        Assert.Equal(0, backend.Rebuilds);
        Assert.Equal(0, backend.Reservations);
        string proceedLabel = CabUiText.Action("CAB-RV-01");
        var review = f.Vm.ReviewDecisionAsync(job);
        await Wait(() => f.Button(proceedLabel) is not null, () => Screen(f) + " | " + Describe(job));
        Assert.Equal(CabUiText.Title("CAB-RV-01"), Title(f));
        Assert.Contains(CabUiText.Fill("CAB-RV-01", [new("archive", Path.GetFileName(cabinet))]), Lines(f));
        var cancel = Assert.IsType<Button>(f.Button("Cancel operation"));
        var proceed = Assert.IsType<Button>(f.Button(proceedLabel));
        Assert.True(cancel.IsDefault);
        Assert.False(proceed.IsDefault);
        Assert.Contains("danger", proceed.Classes);
        Assert.DoesNotContain("danger", cancel.Classes);
        await Wait(() => cancel.IsFocused, () => "Focused: " + f.Window.FocusManager?.GetFocusedElement());
        Press(f, Key.Enter, PhysicalKey.Enter);
        await review.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        var answer = await pending.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal(DecisionAction.CancelJob, answer.Action);
        await Wait(() => job.State.IsFinished(), () => Describe(job));
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Equal(original, File.ReadAllBytes(cabinet));
        Assert.Equal(JobState.Canceled.Describe(), job.Summary);
        Assert.Equal(0, job.ItemsDone);
        Assert.DoesNotContain(job.Issues, issue => issue.Outcome == StepOutcome.Committed);
        Assert.Null(job.ArchiveEditPublication);
        Assert.Equal(0, backend.Rebuilds);
        Assert.Equal(0, backend.Reservations);
        // The application's notice says the job was canceled, never that an archive was saved.
        string notice = await Handled(f, job);
        Assert.StartsWith(job.Title + ": canceled.", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("saved", notice, StringComparison.OrdinalIgnoreCase);
        await Wait(() => backend.ActiveLeases == 0, () => backend.ActiveLeases + " leases open");
    }
}
