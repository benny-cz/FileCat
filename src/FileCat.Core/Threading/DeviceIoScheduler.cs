using System.Collections.Concurrent;
using System.Diagnostics;

namespace FileCat.Core.Threading;

public enum IoPriority
{
    Interactive = 0,
    Normal = 1,
    Background = 2,
}

public enum DeviceHealth
{
    Responsive,
    NotResponding,
}

/// <summary>Marshals work to the UI thread; implemented by the UI layer and by tests.</summary>
public interface IUiDispatcher
{
    bool CheckAccess();
    void Post(Action action);
}

/// <summary>Runs posted actions inline; for tests and headless tools.</summary>
public sealed class InlineDispatcher : IUiDispatcher
{
    public bool CheckAccess() => true;
    public void Post(Action action) => action();
}

/// <summary>
/// Bounded per-device worker threads for calls that can hang (SMB redirector, removable media, cloud
/// recall; plan §6.3). A call running longer than the hang threshold is abandoned: its thread is
/// quarantined, a replacement may start (up to a hard cap), and the device reports "not responding".
/// Thread usage is bounded per device, not per tab.
/// </summary>
public sealed partial class DeviceIoScheduler : IDisposable
{
    [ThreadStatic] private static bool _isDeviceWorker;
    [ThreadStatic] private static bool _retireCurrentWorker;
    // The clock of the device call this code runs for: set on the worker around each call, and carried into the work it
    // awaits or starts (a provider's listing can connect on a pool thread while the worker waits for it). Only the clock
    // is carried, so a context that outlives its call keeps nothing of the call's work or result.
    private static readonly AsyncLocal<CallClock?> _currentCall = new();
    internal static bool IsDeviceWorker => _isDeviceWorker;
    /// <summary>A native thread-policy restoration failed; this thread must execute no further job.</summary>
    internal static void RetireCurrentWorker() => _retireCurrentWorker = true;

    /// <summary>
    /// Marks the device call this code runs for as waiting for a person: the system's dialog asking whether FileCat may
    /// read a drive, or FileCat's own question for a server's password or key. Until the returned scope is disposed the
    /// call's hang clock stands still, so a slow answer does not report the device as not responding; at the end the clock
    /// restarts, and the device's own work after the answer is measured as usual (I684). The system's own steps inside
    /// such a dialog's call, such as opening the drive after the approval, are not measured either. Outside a device call
    /// it does nothing.
    /// </summary>
    public static IDisposable AwaitingUser()
    {
        if (_currentCall.Value is not { } clock) return UserWait.None;
        Interlocked.Increment(ref clock.UserWaits);
        return new UserWait(clock);
    }

    /// <summary>
    /// Marks progress in the device call this code runs for: its hang clock restarts. A call made of many short steps that
    /// each answer (a folder's name lookups, C-02) is then measured per step, so only a step that does not answer within
    /// the threshold reports the device as not responding (C2 review round 2: 5,000 lookups of 50 ms reported a server
    /// that answered every one). Outside a device call it does nothing.
    /// </summary>
    /// <param name="oldestPending">Where steps run side by side, when the oldest one still waiting started: the clock then
    /// measures that one, so a step slower than the threshold is reported although others answer (review round 3). Null
    /// restarts the clock now.</param>
    public static void CallProgressed(long? oldestPending = null)
    {
        if (_currentCall.Value is { } clock) Volatile.Write(ref clock.Started, oldestPending ?? Stopwatch.GetTimestamp());
    }

    /// <summary>For tests: whether the device call this code runs for is waiting for a person.</summary>
    internal static bool IsAwaitingUser => _currentCall.Value is { } clock && Volatile.Read(ref clock.UserWaits) > 0;
    /// <summary>For tests: when the hang clock of the device call this code runs for last started.</summary>
    internal static long? CurrentCallClock => _currentCall.Value is { } clock ? Volatile.Read(ref clock.Started) : null;

    private readonly ConcurrentDictionary<string, DeviceQueue> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _watchdog;
    private readonly CancellationTokenSource _stopping = new();
    private int _disposeStarted;
    private volatile bool _disposed;

    public DeviceIoScheduler(TimeSpan? hangThreshold = null, int threadsPerDevice = 2, int maxThreadsPerDevice = 6)
    {
        StoppingToken = _stopping.Token;
        HangThreshold = hangThreshold ?? TimeSpan.FromSeconds(8);
        ThreadsPerDevice = Math.Max(1, threadsPerDevice);
        MaxThreadsPerDevice = Math.Max(ThreadsPerDevice, maxThreadsPerDevice);
        _watchdog = new Timer(_ => Watch(), null, 500, 500);
    }

    public TimeSpan HangThreshold { get; }
    public int ThreadsPerDevice { get; }
    public int MaxThreadsPerDevice { get; }
    internal TimeSpan IdleQueueTimeout { get; set; } = TimeSpan.FromSeconds(30);
    internal Action<Thread> StartWorkerThread { get; init; } = static thread => thread.Start();

    /// <summary>Shutdown has begun; callers must not publish newly admitted work.</summary>
    public bool IsStopped => _disposed;
    /// <summary>Opt-in cancellation for bounded asynchronous preparations; synchronous calls retain their owner until return.</summary>
    public CancellationToken StoppingToken { get; }

    /// <summary>Raised (on a pool thread) when a device changes between responsive and not responding.</summary>
    public event Action<string, DeviceHealth>? HealthChanged;

    public DeviceHealth GetHealth(string deviceKey) =>
        (_devices.TryGetValue(deviceKey, out var q) && q.Health == DeviceHealth.NotResponding) || ObservedNotResponding(deviceKey)
            ? DeviceHealth.NotResponding : DeviceHealth.Responsive;

    public Task Run(string deviceKey, IoPriority priority, Action<CancellationToken> work, CancellationToken ct = default) =>
        Run<bool>(deviceKey, priority, c => { work(c); return true; }, ct);

    /// <summary>Queues work for a device. After shutdown began the work is not run and the task is canceled.</summary>
    public Task<T> Run<T>(string deviceKey, IoPriority priority, Func<CancellationToken, T> work, CancellationToken ct = default)
        => Enqueue(deviceKey, priority, work, ct, retainRunningOwner: false);

    /// <summary>Queued cancellation is immediate; a started call retains its owner until its delegate returns.</summary>
    public Task<T> RunOwned<T>(string deviceKey, IoPriority priority, Func<CancellationToken, T> work, CancellationToken ct = default)
        => Enqueue(deviceKey, priority, work, ct, retainRunningOwner: true);

    private Task<T> Enqueue<T>(string deviceKey, IoPriority priority, Func<CancellationToken, T> work, CancellationToken ct, bool retainRunningOwner)
    {
        // Late requests (a watcher notification posted just before exit) are canceled, not thrown at the UI.
        if (_disposed) return Task.FromCanceled<T>(new CancellationToken(canceled: true));
        var item = new WorkItem<T>(work, ct, retainRunningOwner);
        // A queue may retire between GetOrAdd and admission. Retry on a fresh queue rather than
        // canceling a live caller or leaving work stranded on a worker that has exited.
        try
        {
            while (!_devices.GetOrAdd(deviceKey, k => new DeviceQueue(this, k)).Enqueue(item, priority)) { }
        }
        catch
        {
            item.Cancel();
            throw;
        }
        return item.Task;
    }

    private void Forget(string key, DeviceQueue queue) =>
        ((ICollection<KeyValuePair<string, DeviceQueue>>)_devices).Remove(new(key, queue));

    private void Watch()
    {
        if (_disposed) return;
        foreach (var q in _devices.Values) q.Watch();
        WatchObserved();
    }

    internal void RaiseHealth(string key, DeviceHealth health)
    {
        // A queue's return must not announce recovery while another actual operation still holds
        // this device as a related dependency. Publish the aggregate state at notification time.
        try { HealthChanged?.Invoke(key, GetHealth(key)); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        _disposed = true;
        try { _stopping.Cancel(); }
        catch (AggregateException error) { Debug.WriteLine(error); }
        finally
        {
            _watchdog.Dispose();
            foreach (var q in _devices.Values) q.Shutdown();
            _stopping.Dispose();
        }
    }

    /// <summary>When a running call's hang clock started, and whether it is waiting for a person.</summary>
    private sealed class CallClock
    {
        public long Started;
        /// <summary>Open <see cref="AwaitingUser"/> scopes; the watchdog does not measure the call while any is open.</summary>
        public int UserWaits;
    }

    private abstract class WorkItem
    {
        public readonly CallClock Clock = new();
        public abstract CancellationToken Token { get; }
        public abstract bool IsCompleted { get; }
        public abstract void Execute();
        public abstract void Cancel();
    }

    private sealed class WorkItem<T> : WorkItem
    {
        private Func<CancellationToken, T>? _work;
        private readonly CancellationToken _ct;
        private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration _reg;
        private readonly bool _retainRunningOwner;

        public WorkItem(Func<CancellationToken, T> work, CancellationToken ct, bool retainRunningOwner)
        {
            _work = work;
            _ct = ct;
            _retainRunningOwner = retainRunningOwner;
            if (ct.CanBeCanceled)
            {
                _reg = ct.Register(static s => ((WorkItem<T>)s!).Cancel(), this);
                // Registration can invoke Cancel synchronously before _reg has been assigned.
                if (IsCompleted) _reg.Unregister();
            }
        }

        public Task<T> Task => _tcs.Task;
        public override CancellationToken Token => _ct;
        public override bool IsCompleted => _tcs.Task.IsCompleted;

        public override void Execute()
        {
            // A running call owns its delegate locally until its safe boundary. A queued cancellation can
            // drop the captured payload without waiting for a blocked device to drain the queue.
            var work = Interlocked.Exchange(ref _work, null);
            try
            {
                _ct.ThrowIfCancellationRequested();
                if (work is not null) _tcs.TrySetResult(work(_ct));
            }
            catch (OperationCanceledException oce) when (_ct.IsCancellationRequested)
            {
                _tcs.TrySetCanceled(oce.CancellationToken);
            }
            catch (Exception ex)
            {
                _tcs.TrySetException(ex);
            }
            finally
            {
                _reg.Dispose();
            }
        }

        // Canceling a running item only completes its task; the thread finishes at its own safe boundary.
        public override void Cancel()
        {
            if (Interlocked.Exchange(ref _work, null) is null && _retainRunningOwner) return;
            _tcs.TrySetCanceled(_ct);
            // Nonblocking: cancellation can be executing this very registration. Do not keep a retired
            // work item rooted in an otherwise live CancellationTokenSource after shutdown/queue drain.
            _reg.Unregister();
        }
    }

    private sealed class UserWait : IDisposable
    {
        internal static readonly UserWait None = new(null);
        private CallClock? _clock;

        internal UserWait(CallClock? clock) => _clock = clock;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _clock, null) is not { } clock) return;
            // Restart the clock before the wait ends: a watchdog tick that sees the wait over then also sees the new start.
            Volatile.Write(ref clock.Started, Stopwatch.GetTimestamp());
            Interlocked.Decrement(ref clock.UserWaits);
        }
    }

    private sealed class Worker
    {
        public Thread? Thread;
        public WorkItem? Current;
        public bool Quarantined;
    }

    private sealed class DeviceQueue(DeviceIoScheduler owner, string key)
    {
        private readonly object _lock = new();
        private readonly PriorityQueue<WorkItem, (int, long)> _queue = new();
        private readonly List<Worker> _workers = [];
        private long _seq;
        private bool _shutdown;
        private int _idle;

        public DeviceHealth Health { get; private set; }

        public bool Enqueue(WorkItem item, IoPriority priority)
        {
            lock (_lock)
            {
                // Admission can resume after Shutdown, or create a queue after Dispose took its snapshot.
                if (owner._disposed)
                {
                    item.Cancel();
                    return true;
                }
                if (_shutdown) return false; // idle retirement; the caller retries on a new queue
                // A pulsed worker still counts as idle until it reacquires this lock. A burst can therefore
                // outgrow those idle slots before any worker starts its call; admit the remaining capacity now.
                // Start the worker before publishing the work item. A failed start must not leave the item queued.
                if (_queue.Count >= _idle && _workers.Count < owner.MaxThreadsPerDevice && ActiveWorkers() < owner.ThreadsPerDevice)
                    StartWorker();
                _queue.Enqueue(item, ((int)priority, _seq++));
                if (Diagnostics.FileCatEventSource.Log.IsEnabled()) Diagnostics.FileCatEventSource.Log.QueueDepth(key, _queue.Count);
                if (_idle > 0) Monitor.Pulse(_lock);
                return true;
            }
        }

        private int ActiveWorkers()
        {
            int n = 0;
            foreach (var w in _workers) if (!w.Quarantined) n++;
            return n;
        }

        private void StartWorker()
        {
            var w = new Worker();
            try
            {
                var t = new Thread(() => Loop(w))
                {
                    IsBackground = true,
                    Name = $"FileCat I/O {key}",
                    Priority = ThreadPriority.Normal,
                };
                w.Thread = t;
                _workers.Add(w);
                owner.StartWorkerThread(t);
            }
            catch
            {
                _workers.Remove(w);
                if (_workers.Count == 0 && _queue.Count == 0)
                {
                    _shutdown = true;
                    owner.Forget(key, this);
                }
                throw;
            }
        }

        private void Loop(Worker self)
        {
            _isDeviceWorker = true;
            while (true)
            {
                WorkItem item;
                lock (_lock)
                {
                    while (true)
                    {
                        if (_shutdown || self.Quarantined && ActiveWorkers() >= owner.ThreadsPerDevice)
                        {
                            _workers.Remove(self);
                            UpdateHealthLocked();
                            return;
                        }
                        if (_queue.TryDequeue(out var next, out _))
                        {
                            if (next.IsCompleted) continue;
                            item = next;
                            break;
                        }
                        _idle++;
                        bool signaled = Monitor.Wait(_lock, owner.IdleQueueTimeout);
                        _idle--;
                        if (!signaled && _queue.Count == 0 && ActiveWorkers() > 1)
                        {
                            _workers.Remove(self);
                            return;
                        }
                        if (!signaled && _queue.Count == 0 && _workers.Count == 1)
                        {
                            // Retire the final idle worker and its key together. Enqueue either wins this
                            // lock and wakes us, or sees _shutdown and retries after the exact-key removal.
                            _shutdown = true;
                            _workers.Remove(self);
                            owner.Forget(key, this);
                            return;
                        }
                    }
                    self.Current = item;
                    Volatile.Write(ref item.Clock.Started, Stopwatch.GetTimestamp());
                }
                _currentCall.Value = item.Clock;
                try
                {
                    item.Execute();
                }
                finally
                {
                    _currentCall.Value = null;
                }
                lock (_lock)
                {
                    self.Current = null;
                    if (_retireCurrentWorker)
                    {
                        _workers.Remove(self);
                        if (_queue.Count > 0 && !_shutdown && _workers.Count < owner.MaxThreadsPerDevice) StartWorker();
                        else if (_workers.Count == 0 && _queue.Count == 0)
                        {
                            _shutdown = true;
                            owner.Forget(key, this);
                        }
                        Debug.WriteLine("FileCat retired an ownership worker after native thread-policy restoration failed.");
                        UpdateHealthLocked();
                        return;
                    }
                    if (self.Quarantined)
                    {
                        // The hung call eventually returned; the thread may rejoin if the pool is short.
                        self.Quarantined = ActiveWorkers() >= owner.ThreadsPerDevice;
                        UpdateHealthLocked();
                    }
                }
            }
        }

        public void Watch()
        {
            lock (_lock)
            {
                long now = Stopwatch.GetTimestamp();
                // Replacements are appended below; inspect only the workers present when this tick began.
                int count = _workers.Count;
                for (int i = 0; i < count; i++)
                {
                    var w = _workers[i];
                    if (w.Quarantined || w.Current is not { } call) continue;
                    // A call waiting for a person's answer is not hung (I684). Read the wait before the clock:
                    // a wait that just ended restarted the clock before it ended.
                    if (Volatile.Read(ref call.Clock.UserWaits) > 0) continue;
                    if (Stopwatch.GetElapsedTime(Volatile.Read(ref call.Clock.Started), now) > owner.HangThreshold)
                    {
                        w.Quarantined = true;
                        if (_queue.Count > 0 && _workers.Count < owner.MaxThreadsPerDevice) StartWorker();
                    }
                }
                UpdateHealthLocked();
            }
        }

        private void UpdateHealthLocked()
        {
            bool hung = _workers.Any(w => w.Quarantined && w.Current is not null);
            var health = hung ? DeviceHealth.NotResponding : DeviceHealth.Responsive;
            if (health == Health) return;
            Health = health;
            ThreadPool.QueueUserWorkItem(_ => owner.RaiseHealth(key, health));
        }

        public void Shutdown()
        {
            lock (_lock)
            {
                _shutdown = true;
                while (_queue.TryDequeue(out var item, out _)) item.Cancel();
                Monitor.PulseAll(_lock);
            }
        }
    }
}
