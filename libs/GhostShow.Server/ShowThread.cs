namespace GhostShow.Server;

/// <summary>
/// The thread the show is edited and read on: one of its own (<see cref="DedicatedShowThread"/>, from
/// <see cref="ShowHost"/>), or in tests that work a window and the server together, the UI thread.
/// </summary>
public interface IShowThread
{
    /// <summary>Runs this on the show's thread, after what's already waiting.</summary>
    void Post(Action action);
}

public static class ShowThreadExtensions
{
    /// <summary>
    /// Runs a function on the show's thread and returns what it returns (or throws what it throws). Whoever awaits it
    /// carries on off that thread, so a device's connection never runs on the show's thread.
    /// </summary>
    public static Task<T> InvokeAsync<T>(this IShowThread thread, Func<T> function)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        thread.Post(() =>
        {
            try
            {
                done.SetResult(function());
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });
        return done.Task;
    }
}

/// <summary>
/// Runs an action on the show's thread at an interval, for a host with no refresh timer of its own. Never more than one
/// waits: while the thread is busy, ticks that fall due are skipped rather than queued up behind it.
/// </summary>
public sealed class ShowHeartbeat : IDisposable
{
    readonly IShowThread _thread;
    readonly Action _action;
    readonly Timer _timer;
    int _waiting;   // 1 while a tick is posted and hasn't finished

    public ShowHeartbeat(IShowThread thread, TimeSpan interval, Action action)
    {
        _thread = thread;
        _action = action;
        _timer = new Timer(_ => Due(), null, interval, interval);
    }

    /// <summary>The interval is up: a tick is posted, unless the last one is still waiting or running.</summary>
    internal void Due()
    {
        if (Interlocked.Exchange(ref _waiting, 1) == 1) return;
        _thread.Post(() =>
        {
            try
            {
                _action();
            }
            finally
            {
                Volatile.Write(ref _waiting, 0);
            }
        });
    }

    public void Dispose() => _timer.Dispose();
}

/// <summary>Runs an action on the show's thread once calls have stopped for a while (a volume drag is saved once it settles).</summary>
public sealed class Debouncer(IShowThread thread, TimeSpan delay, Action action) : IDisposable
{
    readonly Lock _lock = new();
    Timer? _timer;

    /// <summary>Starts (or restarts) the wait.</summary>
    public void Poke() => Poke(delay);

    /// <summary>Starts (or restarts) the wait, this long this time.</summary>
    public void Poke(TimeSpan wait)
    {
        lock (_lock)
        {
            _timer ??= new Timer(_ => thread.Post(action));
            _timer.Change(wait, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stops waiting (an action already on its way to the show's thread still runs).</summary>
    public void Cancel()
    {
        lock (_lock) _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        lock (_lock) _timer?.Dispose();
    }
}

/// <summary>
/// A thread of its own for the show (<see cref="ShowHost"/>), so a window's drawing and the show never wait for each
/// other: runs what's posted, in order, and an await on it carries on on it, as on a UI thread. A posted action that
/// throws is reported (<see cref="Unhandled"/>) and the thread carries on.
/// </summary>
public sealed class DedicatedShowThread : IShowThread, IDisposable
{
    readonly System.Collections.Concurrent.BlockingCollection<Action> _queue = new();
    readonly Thread _thread;

    public DedicatedShowThread(string name = "show")
    {
        _thread = new Thread(Run) { Name = name, IsBackground = true };
        _thread.Start();
    }

    /// <summary>A posted action threw.</summary>
    public event Action<Exception>? Unhandled;

    /// <summary>Whether this is the show's thread.</summary>
    public bool IsCurrent => Thread.CurrentThread == _thread;

    public void Post(Action action)
    {
        try
        {
            _queue.Add(action);
        }
        catch (InvalidOperationException)
        {
            // Stopped: nothing runs any more.
        }
    }

    void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new Context(this));
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Unhandled?.Invoke(e);
            }
        }
    }

    /// <summary>Stops once what's already posted has run.</summary>
    public void Dispose() => _queue.CompleteAdding();

    sealed class Context(DedicatedShowThread thread) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => thread.Post(() => callback(state));
        public override SynchronizationContext CreateCopy() => this;
    }
}
