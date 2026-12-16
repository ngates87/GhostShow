using Avalonia.Threading;
using GhostShow.Server;

namespace GhostShow.App;

/// <summary>
/// The UI thread as an <see cref="IShowThread"/>: the show's thread in UI tests that work the window and the server
/// together (the app gives the server a thread of its own), and what the UI load test measures.
/// </summary>
public sealed class UiShowThread : IShowThread
{
    public static readonly UiShowThread Instance = new();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}
