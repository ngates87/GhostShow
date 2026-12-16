using Avalonia.Controls;
using Avalonia.Threading;

namespace GhostShow.App;

/// <summary>
/// An exception on the UI thread breaks a window, not the show (docs/plan-remote.md, step 7 part 5): the show runs on
/// its own thread, so everything on the UI thread is a window's. The exception is caught, the window it may have left
/// half-drawn is closed (the show goes on, as when it's closed by hand), and the owner is told, to log it and open a
/// fresh window if it wants one. Without this, the exception would end the program, show and all.
/// </summary>
public sealed class WindowCrashGuard : IDisposable
{
    readonly Func<Window?> _window;
    readonly Action<Exception> _closed;

    /// <param name="window">The open window, if any.</param>
    /// <param name="closed">Told what went wrong, after the window has been closed.</param>
    public WindowCrashGuard(Func<Window?> window, Action<Exception> closed)
    {
        _window = window;
        _closed = closed;
        Dispatcher.UIThread.UnhandledException += OnUnhandled;
    }

    void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            _window()?.Close();
        }
        catch (Exception)
        {
            // It's broken enough not to close cleanly: it's left as it is, and the owner can open another.
        }
        _closed(e.Exception);
    }

    public void Dispose() => Dispatcher.UIThread.UnhandledException -= OnUnhandled;
}
