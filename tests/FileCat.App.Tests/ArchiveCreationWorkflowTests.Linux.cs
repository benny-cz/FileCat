using System.Security.Cryptography;
using Avalonia.Headless.XUnit;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.App.Tests;

public sealed partial class ArchiveCreationWorkflowTests
{
    /// <summary>
    /// The Linux counterpart of the Windows confined-worker UI lane: the real Pack dialog creates each profile and the real
    /// Add flow updates it, with every worker role run as the published application under the confined Linux launcher.
    /// It must run inside the user's systemd manager (the runner uses systemd-run --user) for the delegated cgroups.
    /// </summary>
    [AvaloniaTheory, MemberData(nameof(NativeProfiles))]
    public async Task Actual_confined_Linux_application_workers_create_and_add_through_the_real_dialogs(ArchiveWriteFormat format, int mode)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_LINUX_NATIVE") != "1")
            Assert.Skip("Run the explicit confined Linux application-worker UI lane.");
        string? executable = Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_LINUX_APP");
        Assert.True(!string.IsNullOrEmpty(executable) && Path.IsPathFullyQualified(executable) && File.Exists(executable),
            "A published self-contained FileCat application is required.");
        await ConfinedApplicationWorkflow(format, mode, value => FileCat.Core.Archives.Linux.LinuxArchiveJobBackend.Create(value, executable!),
            (nonce, cpu) => FileCat.Core.Archives.Linux.LinuxArchiveProcess.Start(executable!, nonce, cpu, ["archive-assess-v2", nonce.ToString("D")]));
    }

    /// <summary>
    /// The macOS counterpart: every worker role runs as the published application in its App Sandbox worker, started
    /// through the sandbox launcher beside it (route decision of 12 November 2026).
    /// </summary>
    [AvaloniaTheory, MemberData(nameof(NativeProfiles))]
    public async Task Actual_sandboxed_macOS_application_workers_create_and_add_through_the_real_dialogs(ArchiveWriteFormat format, int mode)
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_MAC_NATIVE") != "1")
            Assert.Skip("Run the explicit sandboxed macOS application-worker UI lane.");
        string? executable = Environment.GetEnvironmentVariable("FILECAT_ARCHIVE_MAC_APP");
        Assert.True(!string.IsNullOrEmpty(executable) && Path.IsPathFullyQualified(executable) && File.Exists(executable),
            "A published self-contained FileCat application with its sandbox launcher is required.");
        await ConfinedApplicationWorkflow(format, mode, value => FileCat.Core.Archives.MacOS.MacArchiveJobBackend.Create(value, executable!),
            (nonce, cpu) => FileCat.Core.Archives.MacOS.MacArchiveProcess.Start(executable!, nonce, cpu, ["archive-assess-v2", nonce.ToString("D")]));
    }

    private async Task ConfinedApplicationWorkflow(ArchiveWriteFormat format, int mode, Func<ArchiveWriteFormat, IArchiveJobBackend> backend,
        Func<Guid, TimeSpan, IArchiveWorkerProcess> assess)
    {
        var ct = TestContext.Current.CancellationToken;
        var backends = new ArchiveJobBackends(ArchiveCreationFormat.All.Where(value => value.Format != ArchiveWriteFormat.Zip)
            .Select(value => backend(value.Format)));
        using var f = await Fixture.Open(customBackends: backends);
        string source = Path.Combine(f.Files, "a.txt"); File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
        // ext4 and APFS keep nanoseconds; whole seconds keep 7z's 100 ns precision review out of this unattended lane.
        File.SetLastWriteTimeUtc(Path.Combine(f.Files, "b.txt"), DateTime.UnixEpoch.AddSeconds(1700000001));

        var operation = f.Vm.ExecuteAsync(CommandIds.Pack); await f.Ready(); f.SelectFormat(format);
        if (mode != 0) { f.Combo("Password protection").SelectedIndex = mode; f.Input("Archive password").Text = f.Input("Confirm archive password").Text = Secret; }
        await Wait(() => f.Button("Pack")?.IsEffectivelyEnabled == true); f.Click("Pack"); await f.Complete(operation);
        var job = Assert.Single(f.Services.Jobs.Jobs); await WaitLong(() => job.State.IsFinished(), () => Describe(job));
        Assert.True(job.State == JobState.Completed, job.State + ": " + job.Summary + " " + JobIssue.Summarize(job.Issues));
        var plan = job.Request.Archive!; Assert.Equal(format, plan.Profile!.Format);
        // Creation left nothing of FileCat's own beside the new archive.
        Assert.DoesNotContain(Directory.GetFileSystemEntries(f.Files), path => Path.GetFileName(path).StartsWith(".filecat-archive-", StringComparison.Ordinal));

        await Wait(() => f.Vm.ActiveTab!.Listing.State == Core.Listing.ListingState.Complete);
        Assert.True(f.Vm.ActiveTab!.Listing.FocusName("b.txt"));
        var adding = f.Vm.ExecuteAsync(CommandIds.Pack); await f.Ready(); f.SelectFormat(format); f.Input("Archive path").Text = plan.ArchivePath;
        if (mode != 0 && !DesktopReleaseFeatures.DestinationPanelReview)
        {
            f.Combo("Password protection").SelectedIndex = mode;
            f.Input("Archive password").Text = f.Input("Confirm archive password").Text = Secret;
        }
        string submit = DesktopReleaseFeatures.DestinationPanelReview ? "Continue" : "Pack";
        await Wait(() => f.Button(submit)?.IsEffectivelyEnabled == true);
        if (mode != 0 && DesktopReleaseFeatures.DestinationPanelReview) f.Input("Archive password").Text = Secret;
        f.Click(submit); await WaitLong(() => f.Button("Add") is not null);
        f.Click("Add"); await f.Complete(adding);
        var added = Assert.Single(f.Services.Jobs.Jobs, value => !ReferenceEquals(value, job)); await WaitLong(() => added.State.IsFinished(), () => Describe(added));
        Assert.True(added.State == JobState.Completed, added.State + ": " + added.Summary + " " + JobIssue.Summarize(added.Issues));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(f.Files), path => Path.GetFileName(path).StartsWith(".filecat-archive-", StringComparison.Ordinal));
        Assert.Empty(JournalRecovery.Scan(f.Services.Paths.JournalDirectory));

        byte[] bytes = File.ReadAllBytes(plan.ArchivePath);
        using var password = mode == 0 ? null : new ArchiveJobPassword(Secret);
        var assessed = await new ArchiveAssessmentClient(assess, protocolVersion: 2)
            .AssessAsync(new(plan.Profile, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))), () => new MemoryStream(bytes, false), ct, password?.CreateGrant());
        Assert.Equal(new[] { "a.txt", "b.txt" }, assessed.Manifest.Members.Select(member => member.Name));
        Assert.Equal("alpha", File.ReadAllText(source));
        if (format == ArchiveWriteFormat.Cab)
            await VerifyCabDeleteAndTest(f, plan.ArchivePath, assess);
    }

    private static async Task VerifyCabDeleteAndTest(Fixture f, string path, Func<Guid, TimeSpan, IArchiveWorkerProcess> assess)
    {
        var ct = TestContext.Current.CancellationToken;
        var tab = f.Vm.ActiveTab!;
        var cabinet = ArchiveProvider.ForFile(path, ArchiveKind.Cab);
        tab.Navigate(cabinet);
        await WaitLong(() => tab.Location == cabinet && !tab.IsLoading &&
            tab.Listing.State is (ListingState.Complete or ListingState.Failed),
            () => $"CAB listing: {tab.Listing.State}; {tab.Listing.Error}; {tab.Listing.LoadError}");
        Assert.True(tab.Listing.State == ListingState.Complete,
            $"CAB listing: {tab.Listing.Error}; {tab.Listing.LoadError}");
        Assert.True(tab.Listing.FocusName("b.txt"));

        int beforeDelete = f.Services.Jobs.Jobs.Count;
        var deleting = f.Vm.ExecuteAsync(CommandIds.DeletePermanent);
        await WaitLong(() => f.Button("Remove") is not null, () => "CAB removal dialog: " + f.Text());
        f.Click("Remove");
        await f.Complete(deleting);
        await WaitLong(() => f.Services.Jobs.Jobs.Count == beforeDelete + 1,
            () => "CAB removal did not submit a job: " + f.Text());
        var removed = f.Services.Jobs.Jobs.Last();
        await WaitLong(() => removed.State.IsFinished(), () => Describe(removed));
        Assert.True(removed.State == JobState.Completed, Describe(removed) + " " + JobIssue.Summarize(removed.Issues));
        Assert.Equal(ArchiveWriteFormat.Cab, removed.Request.Archive?.Profile?.Format);

        byte[] updated = File.ReadAllBytes(path);
        var assessed = await new ArchiveAssessmentClient(assess, protocolVersion: 2)
            .AssessAsync(new(removed.Request.Archive!.Profile!, updated.Length, Convert.ToHexString(SHA256.HashData(updated))),
                () => new MemoryStream(updated, false), ct);
        Assert.Equal(["a.txt"], assessed.Manifest.Members.Select(member => member.Name).ToArray());
        Assert.Empty(JournalRecovery.Scan(f.Services.Paths.JournalDirectory));

        tab.Navigate(cabinet);
        await WaitLong(() => tab.Location == cabinet && !tab.IsLoading &&
            tab.Listing.State is (ListingState.Complete or ListingState.Failed),
            () => $"Updated CAB listing: {tab.Listing.State}; {tab.Listing.Error}; {tab.Listing.LoadError}");
        Assert.True(tab.Listing.State == ListingState.Complete,
            $"Updated CAB listing: {tab.Listing.Error}; {tab.Listing.LoadError}");
        Assert.True(tab.Listing.FocusName("a.txt"));
        int beforeTest = f.Services.Jobs.Jobs.Count;
        await f.Complete(f.Vm.ExecuteAsync(CommandIds.TestArchive));
        await WaitLong(() => f.Services.Jobs.Jobs.Count == beforeTest + 1,
            () => "CAB Test did not submit a job: " + f.Text());
        var tested = f.Services.Jobs.Jobs.Last();
        await WaitLong(() => tested.State.IsFinished(), () => Describe(tested));
        Assert.Equal(JobState.Completed, tested.State);
        Assert.Equal(Schemes.Archive, tested.Request.ArchiveTestProviderScheme);
        Assert.Equal(path, Assert.Single(tested.Request.Sources).FileSystemPath);
        Assert.Equal("1 file passed", tested.Summary);
    }

    private static async Task WaitLong(Func<bool> condition, Func<string>? describe = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (watch.Elapsed > WorkerJobWait)
                throw new TimeoutException("The confined archive workflow did not reach the expected state. " + describe?.Invoke());
            await Task.Delay(10);
        }
    }

    private static string Describe(Job job) => $"{job.State}; decision: {job.Decision?.Request.Title ?? "none"}; {job.Summary}";
}
