using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

public sealed class JobRetirementOwnershipTests(ITestOutputHelper output)
{
    [Fact]
    public void Failed_admission_notifies_registered_owners_that_no_completion_will_follow()
    {
        using var temp = new TempDir();
        string source = Path.Combine(temp.Path, "source.txt");
        File.WriteAllText(source, "unchanged source");
        var manager = Manager(temp.Path);
        Job? registered = null, rolledBack = null;
        int removed = 0, finished = 0;
        manager.JobAdded += _ => throw new IOException("injected admission observer failure");
        manager.JobRemoved += job => { Assert.Same(registered, job); removed++; };
        manager.JobFinished += _ => finished++;
        manager.JobAdmissionRolledBack += job => rolledBack = job;

        var error = Assert.Throws<IOException>(() =>
            manager.SubmitWithRegistration(Copy(temp.Path, source, 1), job => registered = job));

        Assert.Contains("injected admission observer failure", error.Message, StringComparison.Ordinal);
        Assert.Same(registered, rolledBack);
        Assert.Equal(JobState.Canceled, rolledBack!.State);
        Assert.Equal(1, removed);
        Assert.Equal(0, finished);
        Assert.Empty(manager.Jobs);
        Assert.Equal("unchanged source", File.ReadAllText(source));
    }

    [Theory,InlineData(0),InlineData(1)]
    public void Removal_of_a_canceled_admission_waits_for_owners_and_all_add_observers(int concurrent)
    {
        using var temp=new TempDir();string source=Path.Combine(temp.Path,"source.txt");File.WriteAllText(source,"unchanged source");
        var manager=Manager(temp.Path);manager.MaxConcurrent=concurrent;
        Job? registered=null;int added=0,removed=0,finished=0;
        manager.JobAdded+=job=>
        {
            Assert.Same(registered,job);added++;job.Cancel();manager.Remove(job);
            Assert.Equal(JobState.Queued,job.State);Assert.Null(job.StartedUtc);Assert.Contains(job,manager.Jobs);
        };
        manager.JobAdded+=job=>{Assert.Equal(1,added);Assert.Same(registered,job);Assert.Equal(JobState.Queued,job.State);added++;};
        manager.JobRemoved+=job=>{removed++;Assert.Equal(2,added);Assert.Equal(JobState.Canceled,job.State);Assert.Null(job.StartedUtc);};
        manager.JobFinished+=job=>{finished++;Assert.Same(registered,job);Assert.Equal(2,added);Assert.DoesNotContain(job,manager.Jobs);};
        var submitted=manager.SubmitWithRegistration(Copy(temp.Path,source,1),job=>registered=job);
        Assert.Same(registered,submitted);Assert.Equal(JobState.Canceled,submitted.State);Assert.Null(submitted.StartedUtc);
        Assert.Equal(1,removed);Assert.Equal(1,finished);Assert.Empty(manager.Jobs);Assert.Equal("unchanged source",File.ReadAllText(source));
    }

    public static IEnumerable<object[]> RetiredCases()
    {
        foreach (string route in new[] { "remove", "clear", "trim" })
        foreach (int count in new[] { 1, 128, 4096 }) yield return [route, count];
    }
    [Theory, MemberData(nameof(RetiredCases))]
    public void Removed_finished_jobs_do_not_own_the_manager_or_its_live_request(string route, int count) => ManagerCase(route, count, false);
    [Theory]
    [InlineData(1)] [InlineData(128)] [InlineData(4096)]
    public void An_intentionally_live_manager_keeps_its_current_request(int count) => ManagerCase("remove", count, true);
    [Theory, MemberData(nameof(RetiredCases))]
    public void Cancelled_waiters_release_removed_blockers_and_their_frozen_sources(string route, int count) => WaitingCase(route, count, false);
    [Theory]
    [InlineData(1)] [InlineData(128)] [InlineData(4096)]
    public void A_live_waiter_preserves_its_actual_blocker_and_reason(int count) => WaitingCase("live", count, true);

    private sealed record Rig(Job Held, JobManager? Manager, WeakReference ManagerWeak, WeakReference TargetWeak,
        WeakReference SourcesWeak, bool FrozenSourcesMatch, bool OriginalBlocked, int CurrentJobs);
    private static byte[] KnownBytes() => Enumerable.Range(0,32768).Select(i => (byte)(i*31+17)).ToArray();
    private static JobRequest Copy(string root, string path, int count) => new() {
        Kind=JobKind.Copy, Sources=Enumerable.Range(0,count).Select(_ => ItemRef.ForFileSystemPath(path, EntryKind.File)).ToArray(),
        Destination=Location.FileSystem(Path.Join(root,"destination")) };
    private static JobManager Manager(string root)
    {
        var registry=new ProviderRegistry();registry.Register(new LocalFileSystemProvider());
        return new JobManager(new PortableFileOperations(),registry,Path.Join(root,"journal")){MaxConcurrent=0};
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Caller_registration_precedes_a_job_canceled_synchronously_in_JobAdded(int concurrent)
    {
        string root = Directory.CreateTempSubdirectory("filecat-job-register-").FullName;
        try
        {
            string source = Path.Join(root, "known.bin");
            File.WriteAllBytes(source, KnownBytes());
            var manager = Manager(root);
            manager.MaxConcurrent = concurrent;
            Job? registered = null, finished = null;
            manager.JobAdded += job =>
            {
                Assert.Same(registered, job);
                job.Cancel();
            };
            manager.JobFinished += job =>
            {
                Assert.Same(registered, job);
                finished = job;
            };
            var submitted = manager.SubmitWithRegistration(Copy(root, source, 1), job => registered = job);
            Assert.Same(submitted, registered);
            Assert.Same(submitted, finished);
            Assert.Equal(JobState.Canceled, submitted.State);
            Assert.Equal(KnownBytes(), File.ReadAllBytes(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Resuming_a_job_paused_in_JobAdded_starts_its_first_scheduling_pass()
    {
        string root = Directory.CreateTempSubdirectory("filecat-job-pause-registration-").FullName;
        try
        {
            string source = Path.Join(root, "known.bin");
            File.WriteAllBytes(source, KnownBytes());
            Directory.CreateDirectory(Path.Join(root, "destination"));
            var manager = Manager(root);
            manager.MaxConcurrent = 1;
            manager.JobAdded += job => job.Pause();
            var job = manager.Submit(Copy(root, source, 1));
            Assert.Equal(JobState.Queued, job.State);
            Assert.False(File.Exists(Path.Join(root, "destination", "known.bin")));
            job.Resume();
            Assert.True(SpinWait.SpinUntil(() => job.State.IsFinished(), TimeSpan.FromSeconds(5)));
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(KnownBytes(), File.ReadAllBytes(Path.Join(root, "destination", "known.bin")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Rig Removed(string root,string path,string route,int count,bool live)
    {
        var manager=Manager(root); if(route=="trim")manager.KeepFinished=0;
        Job retired=manager.Submit(Copy(root,path,1));retired.Cancel();Assert.Equal(JobState.Canceled,retired.State);
        Job current=manager.Submit(Copy(root,path,count));
        bool sourcesMatch=current.Request.Sources.Count==count&&current.Request.Sources.All(v=>v.FileSystemPath==path);
        if(route=="remove")manager.Remove(retired);else if(route=="clear")manager.ClearFinished();
        Assert.DoesNotContain(retired,manager.Jobs);Assert.Same(current,Assert.Single(manager.Jobs));
        Assert.Equal(JobState.Queued,current.State);Assert.Null(current.StartedUtc);Assert.Null(retired.StartedUtc);
        return new Rig(retired,live?manager:null,new WeakReference(manager),new WeakReference(current),
            new WeakReference(current.Request.Sources),sourcesMatch,false,manager.Jobs.Count);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Rig Waiting(string root,string path,string route,int count,bool live)
    {
        var manager=Manager(root);
        Job blocker=manager.Submit(Copy(root,path,count));Job waiter=manager.Submit(Copy(root,path,1));
        Assert.Same(blocker,waiter.WaitingFor);Assert.False(string.IsNullOrEmpty(waiter.WaitReason));
        bool sourcesMatch=blocker.Request.Sources.Count==count&&blocker.Request.Sources.All(v=>v.FileSystemPath==path);
        if(!live)
        {
            waiter.Cancel();blocker.Cancel();Assert.Equal(JobState.Canceled,waiter.State);Assert.Equal(JobState.Canceled,blocker.State);
            if(route=="remove")manager.Remove(blocker);
            else if(route=="clear")manager.ClearFinished();
            else {manager.KeepFinished=0;manager.Submit(new JobRequest{Kind=JobKind.CreateDirectory,Sources=[],Destination=Location.FileSystem(root),NewName="queued-witness"});}
            Assert.DoesNotContain(blocker,manager.Jobs);
        }
        Assert.Null(blocker.StartedUtc);Assert.Null(waiter.StartedUtc);
        return new Rig(waiter,manager,new WeakReference(manager),new WeakReference(blocker),
            new WeakReference(blocker.Request.Sources),sourcesMatch,true,manager.Jobs.Count);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Collect(){for(int i=0;i<4;i++){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}}
    private void ManagerCase(string route,int count,bool live)
    {
        string root=Directory.CreateTempSubdirectory("filecat-job-manager-retirement-").FullName;
        string path=Path.Join(root,"known.bin");File.WriteAllBytes(path,KnownBytes());string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        Rig? rig=null;
        try
        {
            rig=Removed(root,path,route,count,live);Collect();
            bool managerAlive=rig.ManagerWeak.IsAlive,targetAlive=rig.TargetWeak.IsAlive,sourcesAlive=rig.SourcesWeak.IsAlive;
            bool unchanged=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))==hash;
            output.WriteLine("JOB_RETIREMENT_OWNERSHIP "+JsonSerializer.Serialize(new{kind="manager",route,count,live,root,managerAlive,targetAlive,sourcesAlive,
                rig.FrozenSourcesMatch,rig.CurrentJobs,heldState=rig.Held.State.ToString(),unchanged,knownBytes=32768,allKnownBytes=File.ReadAllBytes(path).SequenceEqual(KnownBytes()),
                noExecutorStarted=rig.Held.StartedUtc is null,queuedCancellationOnly=true,managedReachabilityNotProcessPeak=true}));
            GC.KeepAlive(rig.Held);GC.KeepAlive(rig.Manager);
            Assert.True(unchanged);Assert.True(rig.FrozenSourcesMatch);Assert.Equal(live,managerAlive);Assert.Equal(live,targetAlive);Assert.Equal(live,sourcesAlive);
        }
        finally {if(rig?.Manager is{} manager)foreach(var job in manager.Jobs)job.Cancel();Directory.Delete(root,true);}
    }
    private void WaitingCase(string route,int count,bool live)
    {
        string root=Directory.CreateTempSubdirectory("filecat-job-waiter-retirement-").FullName;
        string path=Path.Join(root,"known.bin");File.WriteAllBytes(path,KnownBytes());string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        Rig? rig=null;
        try
        {
            rig=Waiting(root,path,route,count,live);Collect();
            bool targetAlive=rig.TargetWeak.IsAlive,sourcesAlive=rig.SourcesWeak.IsAlive,hasBlocker=rig.Held.WaitingFor is not null,hasReason=rig.Held.WaitReason is not null;
            bool unchanged=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))==hash;
            output.WriteLine("JOB_RETIREMENT_OWNERSHIP "+JsonSerializer.Serialize(new{kind="waiting",route,count,live,root,targetAlive,sourcesAlive,hasBlocker,hasReason,
                rig.OriginalBlocked,rig.FrozenSourcesMatch,rig.CurrentJobs,heldState=rig.Held.State.ToString(),unchanged,knownBytes=32768,
                allKnownBytes=File.ReadAllBytes(path).SequenceEqual(KnownBytes()),noExecutorStarted=rig.Held.StartedUtc is null,
                queuedCancellationOnly=true,managedReachabilityNotProcessPeak=true}));
            GC.KeepAlive(rig.Held);GC.KeepAlive(rig.Manager);
            Assert.True(unchanged);Assert.True(rig.FrozenSourcesMatch);Assert.Equal(live,targetAlive);Assert.Equal(live,sourcesAlive);Assert.Equal(live,hasBlocker);Assert.Equal(live,hasReason);
        }
        finally {if(rig?.Manager is{} manager)foreach(var job in manager.Jobs)job.Cancel();Directory.Delete(root,true);}
    }
}
