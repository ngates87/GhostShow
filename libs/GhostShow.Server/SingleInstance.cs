using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace GhostShow.Server;

/// <summary>
/// Only one GhostShow runs at a time: two copies would fight over the DMX interfaces and sound cards, and a show
/// saved in one would overwrite the other's changes. The first copy holds a named lock for as long as it runs and
/// listens for a "show yourself" message. A second copy finds the lock taken, sends that message so the running
/// window comes to the front (or opens, if only the tray icon was showing), and quits. The desktop app and
/// `ghostshow serve` share the lock: either is this computer's GhostShow.
///
/// The lock is a named mutex: the operating system releases it when the process ends, even after a crash, so a
/// crashed GhostShow never blocks the next start. The message goes over a named pipe (Windows) or a local socket
/// (Linux, macOS); .NET's NamedPipe classes do both.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    const string ShowMessage = "show";

    readonly Mutex _lock;
    readonly string _pipeName;
    readonly CancellationTokenSource _stop = new();

    SingleInstance(Mutex held, string pipeName)
    {
        _lock = held;
        _pipeName = pipeName;
        _ = ListenAsync();
    }

    /// <summary>
    /// Raised (on a worker thread) when another copy was started and wants this one shown instead.
    /// </summary>
    public event Action? ShowRequested;

    /// <summary>
    /// The name both copies agree on. Per user, because Windows pipe names are shared by everyone on the computer; and
    /// per settings folder, so a copy run on other settings (GHOSTSHOW_CONFIG_DIR) is a GhostShow of its own.
    /// </summary>
    public static string DefaultName => GhostShow.Core.Storage.AppPaths.Default.ConfigDirectory == DefaultConfigDirectory
        ? $"GhostShow-{Environment.UserName}"
        : $"GhostShow-{Environment.UserName}-{StableId(GhostShow.Core.Storage.AppPaths.Default.ConfigDirectory)}";

    /// <summary>The same in every process (string.GetHashCode isn't: it's randomised per process).</summary>
    static string StableId(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..12];

    static string DefaultConfigDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "GhostShow");

    /// <summary>
    /// Takes the lock if no other copy holds it, and starts listening for later copies. Returns null if another copy is running.
    /// </summary>
    public static SingleInstance? TryClaim(string name)
    {
        var mutex = new Mutex(initiallyOwned: true, $"{name}-lock", out bool createdNew);
        if (createdNew) return new SingleInstance(mutex, $"{name}-show");
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// Asks the running copy to show its window. Returns false if it didn't answer within the timeout (still
    /// starting, or not responding).
    /// </summary>
    public static bool AskRunningToShow(string name, TimeSpan timeout)
    {
        // Windows only lets the program the user just started bring a window to the front. This copy is that
        // program, so it hands the permission on; without it the running window would only flash in the taskbar.
        if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(AnyProcess);
        try
        {
            using var pipe = new NamedPipeClientStream(".", $"{name}-show", PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeout);
            using var writer = new StreamWriter(pipe);
            writer.WriteLine(ShowMessage);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Answers later copies until disposed. The next listener opens before the current one closes: on Linux and macOS
    /// a copy started in that gap would otherwise connect, send its message, and have it dropped.
    /// </summary>
    async Task ListenAsync()
    {
        var next = NewListener();
        while (!_stop.IsCancellationRequested)
        {
            var current = next;
            try
            {
                await current.WaitForConnectionAsync(_stop.Token);
                next = NewListener();
                using var reader = new StreamReader(current);
                if (await reader.ReadLineAsync(_stop.Token) == ShowMessage) ShowRequested?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                // A copy that gave up halfway (closed before writing): wait for the next one.
            }
            finally
            {
                // Failed before the next listener opened: open it now, or the loop would wait on a closed one.
                if (next == current && !_stop.IsCancellationRequested) next = NewListener();
                await current.DisposeAsync();
            }
        }
        await next.DisposeAsync();
    }

    NamedPipeServerStream NewListener() =>
        new(_pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _lock.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Released from another thread than the one that took it: closing it below frees it all the same.
        }
        _lock.Dispose();
    }

    const int AnyProcess = -1;   // ASFW_ANY

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);
}
