using GhostShow.Core.Diagnostics;
using GhostShow.Core.Storage;
using Microsoft.Extensions.Logging;

namespace GhostShow.Server;

/// <summary>
/// The show computer's server, hosted: built, started and stopped on the show's thread, and ticking itself
/// (<see cref="ServerTick.Start"/>), whether or not a window is open (docs/plan-remote.md, step 7 part 4). Made by
/// <see cref="CreateAsync"/> it has a thread of its own (<see cref="DedicatedShowThread"/>), so a window's drawing and
/// the show never wait for each other; a window reaches it through its connection.
/// </summary>
public sealed class ShowHost
{
    readonly DedicatedShowThread? _ownThread;
    readonly ILogger _logger;
    Task<bool>? _stopping;

    ShowHost(ShowServer server, DedicatedShowThread? ownThread, ILogger logger)
    {
        Server = server;
        _ownThread = ownThread;
        _logger = logger;
    }

    /// <summary>
    /// Starts a show thread, and builds this computer's services and the server on it. Returns it, and why this
    /// computer's settings couldn't be read, if they couldn't. Nothing runs until <see cref="StartAsync"/>.
    /// </summary>
    public static async Task<(ShowHost Host, string? SettingsError)> CreateAsync(ILoggerFactory loggers, AppPaths paths, RecentEventsLog log)
    {
        var logger = loggers.CreateLogger<ShowHost>();
        var thread = new DedicatedShowThread("GhostShow show");
        thread.Unhandled += e => logger.LogError(e, "Something went wrong on the show's thread; it carries on.");
        var (services, settingsError) = await thread.InvokeAsync(() => ShowServices.StartAsync(loggers, paths, log, thread)).Unwrap();
        return (await OnAsync(services, logger), settingsError);
    }

    /// <summary>
    /// The server on services already built, built on their thread; a <see cref="DedicatedShowThread"/> stops with it.
    /// </summary>
    public static async Task<ShowHost> OnAsync(ShowServices services, ILogger logger)
    {
        var server = await services.Thread.InvokeAsync(() => new ShowServer(services, logger));
        return new ShowHost(server, services.Thread as DedicatedShowThread, logger);
    }

    /// <summary>
    /// The server on services already built, whose thread is the caller's: for tests that work the server and a window
    /// on one thread.
    /// </summary>
    public static ShowHost On(ShowServices services, ILogger logger) => new(new ShowServer(services, logger), null, logger);

    public ShowServer Server { get; }

    /// <summary>The show's thread: everything done with <see cref="Server"/> is done on it.</summary>
    public IShowThread Thread => Server.Services.Thread;

    /// <summary>Runs a function on the show's thread (see <see cref="ShowThreadExtensions.InvokeAsync{T}"/>).</summary>
    public Task<T> InvokeAsync<T>(Func<T> function) => Thread.InvokeAsync(function);

    /// <summary>
    /// Starts output, the serial inputs and the server's own refresh, reopens the show used last, starts Remote Access
    /// if it was left on, and loads the full fixture library (<see cref="ShowServer.StartAsync"/>).
    /// </summary>
    public Task StartAsync() => Thread.InvokeAsync(() => Server.StartAsync(Server.Tick.Start)).Unwrap();

    /// <summary>
    /// Stops the server (<see cref="ShowServer.ShutdownAsync"/>: devices are told, the outputs send their blackout
    /// last), then its thread. False if an output didn't stop in time. Asked again, it's the same stop.
    /// </summary>
    public Task<bool> ShutdownAsync() => _stopping ??= StopAsync();

    /// <summary>Whether it has been stopped, or is stopping.</summary>
    public bool IsStopped => _stopping is not null;

    async Task<bool> StopAsync()
    {
        bool clean = await Thread.InvokeAsync(Server.ShutdownAsync).Unwrap();
        Server.Services.Probe.Dispose();
        _ownThread?.Dispose();   // what's already posted still runs
        _logger.LogInformation(clean ? "Shut down cleanly." : "Shut down; an output didn't stop in time.");
        return clean;
    }
}
