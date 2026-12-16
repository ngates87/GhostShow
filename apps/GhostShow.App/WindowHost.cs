using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GhostShow.App.Client;
using GhostShow.App.ViewModels;
using GhostShow.Core.Fixtures;
using GhostShow.Core.Storage;
using GhostShow.Server;
using Microsoft.Extensions.Logging;

namespace GhostShow.App;

/// <summary>
/// The show computer's server and its window, together in this program (docs/plan-remote.md, step 7): builds the server
/// (<see cref="ShowServer"/>), and the window's model (<see cref="MainViewModel"/>) on the window's own connection to it
/// and on <see cref="IThisComputer"/>; starts them, ticks the server, says what closing would stop, and stops them.
/// The app and the UI tests both build one.
/// </summary>
public sealed class WindowHost
{
    static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(33);

    readonly DispatcherTimer _serverTick;
    readonly ILogger _logger;

    public WindowHost(ShowServices services, IStorageProvider storage, ISaveChangesPrompt savePrompt, ILogger logger)
    {
        _logger = logger;
        Server = new ShowServer(services, logger);
        ThisComputer = new LocalThisComputer(Server, logger);
        var connection = new RemoteShow(WindowConnection.To(Server.Remote), FixtureProfileLoader.LoadBuiltIn());
        // The transport (Space, the show's buttons) works the timeline open in the window's editor, which it says it shows.
        Server.FocusedTimeline = () => Server.Remote.Server.WatchedByThisComputer;
        ViewModel = new MainViewModel(connection, ThisComputer, storage, savePrompt, logger);
        // The server's own refresh: triggers, the load meter, outputs, inputs, warnings. Run from here while it's on the UI thread.
        _serverTick = new DispatcherTimer(TickInterval, DispatcherPriority.Background, (_, _) => Server.Tick.Tick());
    }

    public ShowServer Server { get; }
    internal LocalThisComputer ThisComputer { get; }
    public MainViewModel ViewModel { get; }

    /// <summary>
    /// Starts output and the server (reopening the show used last, if it's still there), then connects the window,
    /// which shows the show once it has arrived. <paramref name="settingsError"/>: why this computer's settings didn't load.
    /// </summary>
    public async Task StartAsync(string? settingsError)
    {
        if (settingsError is not null) ViewModel.ShowProblem(settingsError);
        await Server.StartAsync(_serverTick.Start);
        ViewModel.Connect();
    }

    /// <summary>What closing now would stop: fixtures not blacked out, timelines running, devices connected.</summary>
    public Task<CloseWarning> DescribeClosingAsync() => Server.Services.Thread.InvokeAsync(() =>
        CloseWarning.Of(Server.Services.Session.Engine, Server.Playback.Running, Server.Remote.Server.Connected.Count,
                        Server.Files.ShowName, Server.Files.IsDirty));

    /// <summary>
    /// Stops: the window's connection, then the server (devices are told it's going; outputs send their blackout last).
    /// </summary>
    public async Task ShutdownAsync()
    {
        _serverTick.Stop();
        ViewModel.Disconnect();
        bool clean = await await Server.Services.Thread.InvokeAsync(Server.ShutdownAsync);
        _logger.LogInformation(clean ? "Shut down cleanly." : "Shut down; an output didn't stop in time.");
    }
}
