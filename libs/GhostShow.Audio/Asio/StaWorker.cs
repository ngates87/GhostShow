using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GhostShow.Audio.Asio;

/// <summary>
/// A thread of its own in a single-threaded COM apartment, pumping window messages while it waits for work. ASIO drivers
/// are COM objects that only work when created on such a thread (and some post messages to a hidden window of their own),
/// so everything said to one is said here. The driver's audio callbacks come on its own thread, not this one.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class StaWorker : IDisposable
{
    /// <summary>How long a driver call may take before it's given up on (a driver can hang when its interface is gone).</summary>
    static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    readonly ConcurrentQueue<Action> _work = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Thread _thread;
    volatile bool _stopping;

    public StaWorker(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Runs a call on the thread and waits for it. Throws what it threw, or a TimeoutException if it hangs.</summary>
    public T Invoke<T>(Func<T> call)
    {
        if (Thread.CurrentThread == _thread) return call();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() =>
        {
            try
            {
                done.SetResult(call());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        _wake.Set();
        if (!done.Task.Wait(CallTimeout)) throw new TimeoutException("The ASIO driver didn't answer.");
        return done.Task.GetAwaiter().GetResult();
    }

    public void Invoke(Action call) => Invoke(() =>
    {
        call();
        return true;
    });

    void Run()
    {
        var handles = new[] { _wake.SafeWaitHandle.DangerousGetHandle() };
        while (true)
        {
            while (_work.TryDequeue(out var work)) work();
            if (_stopping) return;
            uint woke = MsgWaitForMultipleObjectsEx(1, handles, Infinite, QsAllInput, MwmoInputAvailable);
            if (woke == WaitObject0 + 1)
            {
                while (PeekMessage(out var message, IntPtr.Zero, 0, 0, PmRemove))
                {
                    TranslateMessage(message);
                    DispatchMessage(message);
                }
            }
        }
    }

    /// <summary>Lets queued work finish, then ends the thread (waiting a little for it).</summary>
    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _thread.Join(CallTimeout);
    }

    const uint Infinite = 0xFFFFFFFF, WaitObject0 = 0, QsAllInput = 0x04FF, MwmoInputAvailable = 0x0004, PmRemove = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint milliseconds, uint wakeMask, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PeekMessage(out Msg message, IntPtr hwnd, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool TranslateMessage(in Msg message);

    [DllImport("user32.dll")]
    static extern IntPtr DispatchMessage(in Msg message);
}
