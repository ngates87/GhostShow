using Avalonia.Platform.Storage;
using GhostShow.App.Client;
using GhostShow.App.ViewModels;
using GhostShow.Core.Storage;
using GhostShow.Server;
using Microsoft.Extensions.Logging;

namespace GhostShow.App;

/// <summary>
/// The show computer's server and its window, together in this program (docs/plan-remote.md, step 7): the server as
/// hosted (<see cref="ShowHost"/>, on a thread of its own in the app), and the window's model
/// (<see cref="MainViewModel"/>) on the window's own connection to it and on <see cref="IThisComputer"/>. Starts them,
/// says what closing would stop, and stops them. The app and the UI tests both build one.
/// </summary>
public sealed class WindowHost
{
    public WindowHost(ShowHost show, IStorageProvider storage, ISaveChangesPrompt savePrompt, ILogger logger)
    {
        Show = show;
        ThisComputer = new LocalThisComputer(Server, logger);
        var connection = new RemoteShow(WindowConnection.To(Server.Remote), FixtureProfileLoader.LoadBuiltIn());
        // The transport (Space, the show's buttons) works the timeline open in the window's editor, which it says it shows.
        Server.FocusedTimeline = () => Server.Remote.Server.WatchedByThisComputer;
        ViewModel = new MainViewModel(connection, ThisComputer, storage, savePrompt, logger);
    }

    public ShowHost Show { get; }

    /// <summary>The server: only on its thread (<see cref="ShowHost.InvokeAsync{T}"/>), unless that's this one.</summary>
    public ShowServer Server => Show.Server;

    internal LocalThisComputer ThisComputer { get; }
    public MainViewModel ViewModel { get; }

    /// <summary>
    /// Starts the server (output, reopening the show used last, its own refresh), then connects the window, which shows
    /// the show once it has arrived. <paramref name="settingsError"/>: why this computer's settings didn't load.
    /// </summary>
    public async Task StartAsync(string? settingsError)
    {
        if (settingsError is not null) ViewModel.ShowProblem(settingsError);
        await Show.StartAsync();
        ViewModel.Connect();
    }

    /// <summary>What closing now would stop: fixtures not blacked out, timelines running, devices connected.</summary>
    public Task<CloseWarning> DescribeClosingAsync() => Show.InvokeAsync(() =>
        CloseWarning.Of(Server.Services.Session.Engine, Server.Playback.Running, Server.Remote.Server.Connected.Count,
                        Server.Files.ShowName, Server.Files.IsDirty));

    /// <summary>Stops: the window's connection, then the server (devices are told it's going; outputs send their blackout last).</summary>
    public async Task ShutdownAsync()
    {
        ViewModel.Disconnect();
        await Show.ShutdownAsync();
    }
}
