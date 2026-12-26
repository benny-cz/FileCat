using System.Diagnostics;
using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The target checked again when a synchronization's removal runs (C-02): a Mirror into an NTFS folder with the
/// case-sensitive flag copies "A.txt" and removes "a.txt"; where the folder resolves "A.txt" to "a.txt" by the time the
/// jobs run, the copy's conflict is answered Skip, and the removal keeps "a.txt", the target's only copy.
/// </summary>
public sealed class NameEquivalenceJobTests
{
    private static void SetCaseSensitive(string folder, bool on)
    {
        var start = new ProcessStartInfo("fsutil.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "file", "setCaseSensitiveInfo", folder, on ? "enable" : "disable" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "fsutil did not finish");
        Assert.SkipWhen(process.ExitCode != 0, $"fsutil cannot set the case-sensitive flag here: {output.Trim()}");
    }

    private static async Task Run(JobManager jobs, JobRequest request)
    {
        var job = jobs.Submit(request);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!job.State.IsFinished())
        {
            Assert.True(DateTime.UtcNow < deadline, $"{job.Title} did not finish");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mirror_removes_a_case_variant_only_while_the_copied_name_does_not_resolve_to_it(bool flagTurnedOff)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows NTFS case-sensitive folders required.");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-c02-job-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string left = Directory.CreateDirectory(Path.Combine(root, "left")).FullName;
            string right = Directory.CreateDirectory(Path.Combine(root, "right")).FullName;
            SetCaseSensitive(right, true);
            File.WriteAllText(Path.Combine(left, "A.txt"), "the source");
            File.WriteAllText(Path.Combine(right, "a.txt"), "the target's only copy");
            var files = new WindowsFileOperations();
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            var compared = TreeCompare.Compare(providers, Location.FileSystem(left), Location.FileSystem(right),
                CompareCriteria.Size | CompareCriteria.Time, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken, files: files);
            // The left folder takes the two names for one file, the case-sensitive right one does not: into the right they
            // are planned apart, as its exact names say.
            var entry = Assert.Single(compared.Entries);
            Assert.Equal(("A.txt", "a.txt", NameVerdictKind.OneWay), (entry.RelativePath, entry.RightName, entry.IntoRight?.Kind));
            var plan = SyncPlanner.Propose(compared, sourceIsLeft: true, SyncMode.Mirror);
            Assert.Equal([("A.txt", SyncAction.Copy, true), ("a.txt", SyncAction.Remove, true)],
                plan.Select(i => (i.Entry.RelativePath, i.Action, i.Include)).OrderBy(i => i.RelativePath, StringComparer.Ordinal));
            var requests = SyncPlanner.BuildRequests(plan, sourceIsLeft: true, Location.FileSystem(right), providers, deletePermanently: true);
            var copy = Assert.Single(requests, r => r.Kind == JobKind.Copy);
            var removal = Assert.Single(requests, r => r.Kind == JobKind.Delete);
            Assert.Equal(["A.txt"], Assert.Single(removal.ResolvingNames!).Value);
            // The user answers the copy's conflict with Skip.
            copy = new JobRequest
            {
                Kind = copy.Kind, Sources = copy.Sources, Destination = copy.Destination, Mode = copy.Mode, Description = copy.Description,
                Options = new TransferOptions { Conflicts = ConflictPolicy.Skip },
            };
            // Meanwhile the folder lost its flag: "A.txt" now resolves to "a.txt".
            if (flagTurnedOff) SetCaseSensitive(right, false);
            var jobs = new JobManager(files, providers, Path.Combine(root, "journal"));
            await Run(jobs, copy);
            await Run(jobs, removal);
            string[] names = [.. Directory.GetFiles(right).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];
            if (flagTurnedOff)
            {
                Assert.Equal(["a.txt"], names);
                Assert.Equal("the target's only copy", File.ReadAllText(Path.Combine(right, "a.txt")));
                Assert.Contains(jobs.Jobs.SelectMany(j => j.Issues), i => i.Message.ToString().Contains("from the source resolves to it in the target", StringComparison.Ordinal));
            }
            else
            {
                Assert.Equal(["A.txt"], names);
                Assert.Equal("the source", File.ReadAllText(Path.Combine(right, "A.txt")));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
