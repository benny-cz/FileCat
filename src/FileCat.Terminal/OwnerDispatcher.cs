using System.Collections.Concurrent;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

internal sealed class OwnerDispatcher(Action<Action> schedule) : IUiDispatcher
{
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly ConcurrentQueue<(Action Run, Action? Dropped)> _queue = new();
    private readonly object _gate = new();
    private int _scheduled;
    private volatile bool _stopped;

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _owner;

    public void Post(Action action)
    {
        TryPost(action);
    }

    internal bool TryPost(Action action, Action? dropped = null)
    {
        lock (_gate)
        {
            if (_stopped) return false;
            _queue.Enqueue((action, dropped));
        }
        Schedule();
        return true;
    }

    private void Schedule()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0) schedule(Drain);
    }

    /// <summary>
    /// A stopped Terminal.Gui application can discard an Invoke(Drain) that was already scheduled. When its
    /// replacement attaches, force one fresh wake for any queued work even if that discarded callback left
    /// _scheduled set. A duplicate wake is harmless: Drain takes each queued item only once.
    /// </summary>
    internal void HostReattached()
    {
        if (!_stopped && !_queue.IsEmpty) schedule(Drain);
    }

    private void Drain()
    {
        try
        {
            for (int count = 0; count < 32 && _queue.TryDequeue(out var item); count++)
            {
                if (_stopped) item.Dropped?.Invoke();
                else item.Run();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _scheduled, 0);
            if (!_stopped && !_queue.IsEmpty) Schedule();
        }
    }

    internal void Stop()
    {
        lock (_gate) _stopped = true;
        while (_queue.TryDequeue(out var item)) item.Dropped?.Invoke();
    }
}
