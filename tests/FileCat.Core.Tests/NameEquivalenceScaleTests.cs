using System.Diagnostics;
using FileCat.Core.Compare;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// The scale check of C-02, run by hand (FILECAT_C02_SCALE=1): 100,000 names only in the source, synchronized into an
/// existing folder over SMB and compared against one over SFTP, with 1 ms and 30 ms added to every lookup, and the time
/// until the review shows (the comparison and the plan), as M-32 records it for disk usage.
/// </summary>
public sealed class NameEquivalenceScaleTests
{
    public static TheoryData<string, int> Cases => new() { { "smb", 1 }, { "sftp", 1 }, { "smb", 30 }, { "sftp", 30 } };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task One_hundred_thousand_names_only_in_the_source_are_checked_sixteen_at_a_time(string target, int milliseconds)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("FILECAT_C02_SCALE") == "1", "A scale check run by hand: set FILECAT_C02_SCALE=1.");
        const int Names = 100_000;
        var lab = new NameLab();
        var source = lab.Folder("L", NameLab.Ext4());
        for (int i = 0; i < Names; i++) source.File($"new-{i:D6}.dat");
        var folder = lab.Folder("R", target == "smb" ? NameLab.Smb() : NameLab.Sftp());
        folder.File("already-there.dat").File("Makefile");
        folder.Latency = TimeSpan.FromMilliseconds(milliseconds);
        long lastReport = 0, reports = 0;
        var names = new NameEquivalence(_ => lab, progress => { Interlocked.Exchange(ref lastReport, progress.Done); Interlocked.Increment(ref reports); });
        var clock = Stopwatch.StartNew();
        var result = await Task.Factory.StartNew(() => lab.Compare(names: names), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .WaitAsync(TimeSpan.FromMinutes(20), TestContext.Current.CancellationToken);
        var compared = clock.Elapsed;
        var plan = SyncPlanner.Propose(result, sourceIsLeft: true, SyncMode.Mirror);
        var shown = clock.Elapsed;
        Assert.Equal(Names, plan.Count(i => i.Action == SyncAction.Copy && i.Include));
        Assert.Equal(Names, lab.LookupsIn("R"));
        Assert.InRange(lab.MaxInFlight, 2, NameEquivalence.NetworkParallelism);
        string line = $"C02_SCALE target={target} latency={milliseconds}ms names={Names} lookups={lab.LookupsIn("R")} " +
            $"at-a-time={lab.MaxInFlight} compare={compared.TotalSeconds:F1}s review-shown={shown.TotalSeconds:F1}s " +
            $"progress-reports={Interlocked.Read(ref reports)} last-progress={Interlocked.Read(ref lastReport)} os={Environment.OSVersion.Platform}";
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "filecat-c02-scale.txt"), line + Environment.NewLine);
    }
}
