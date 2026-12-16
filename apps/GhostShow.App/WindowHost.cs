using Avalonia.Platform.Storage;
using GhostShow.App.Client;
using GhostShow.App.ViewModels;
using GhostShow.Core.Storage;
using GhostShow.Server;
using Microsoft.Extensions.Logging;

namespace GhostShow.App;

/// <summary>
/// A window on the show computer's server, in the same program (docs/plan-remote.md, step 7): the window's model
/// (<see cref="MainViewModel"/>) on the window's own connection to the server and on <see cref="IThisComputer"/>.
/// Connects it, says what quitting would stop, and lets the server go on without it when the window closes. The
/// server itself (<see cref="ShowHost"/>) outlives its windows: the app starts and stops it, and so do the UI tests.
/// </summary>
public sealed class WindowHost : IDisposable
{
    /// <param name="startAtLogin">Whether GhostShow starts at login, where that's offered (Remote Access shows it).</param>
    public WindowHost(ShowHost show, IStorageProvider storage, ISaveChangesPrompt savePrompt, ILogger logger, StartAtLogin? startAtLogin = null)
    {
        Show = show;
        ThisComputer = new LocalThisComputer(Server, logger, startAtLogin);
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
    /// Connects the window to the server (started, or starting: it shows the show once it has arrived), saying
    /// <paramref name="problem"/> first if there is one (this computer's settings didn't load, the last window broke).
    /// </summary>
    public void Connect(string? problem = null)
    {
        if (problem is not null) ViewModel.ShowProblem(problem);
        ViewModel.Connect();
    }

    /// <summary>What quitting now would stop: fixtures not blacked out, timelines running, devices connected.</summary>
    public Task<CloseWarning> DescribeClosingAsync() => Show.InvokeAsync(() =>
        CloseWarning.Of(Server.Services.Session.Engine, Server.Playback.Running, Server.Remote.Server.Connected.Count,
                        Server.Files.ShowName, Server.Files.IsDirty));

    /// <summary>The window has closed: its connection closes, and the server goes on without it.</summary>
    public void Dispose()
    {
        ViewModel.Disconnect();
        ThisComputer.Dispose();
    }
}
