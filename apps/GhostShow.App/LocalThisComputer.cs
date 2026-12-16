using Avalonia.Threading;
using GhostShow.Core.Import;
using GhostShow.Core.Inputs;
using GhostShow.Core.Storage;
using GhostShow.Server;
using Microsoft.Extensions.Logging;

namespace GhostShow.App;

/// <summary>
/// <see cref="IThisComputer"/> for a window in the same program as the server: each call runs on the show's thread,
/// and what the server reports is gathered there and handed to the UI thread. The window never touches the server's
/// objects itself, so the two needn't share a thread (docs/plan-remote.md, step 7 parts 3 and 4). One per window:
/// disposed when it closes, so the next window's starts afresh.
/// </summary>
sealed class LocalThisComputer : IThisComputer, IDisposable
{
    public const string BlackoutDone = "Blackout: playback stopped and every manual level set to 0.";

    readonly ShowServer _server;
    readonly IShowThread _thread;
    readonly ILogger _logger;
    int _ownReplacements;   // the window's own new, open or import under way (on the show's thread)
    volatile HashSet<int> _adapters = [];   // universes with a real adapter, replaced whole
    bool _closed;   // the window has closed: nothing more is handed to it (UI thread)

    public LocalThisComputer(ShowServer server, ILogger logger, StartAtLogin? startAtLogin = null)
    {
        _server = server;
        StartAtLogin = startAtLogin;
        _thread = server.Services.Thread;
        _logger = logger;
        // Only a window writes them (when a panel is dragged), and the last one has closed: safe to read here.
        Panels = Copy(server.Services.Settings.Panels);
        _thread.Post(Attach);
    }

    /// <summary>On the show's thread: hears what the server reports from now on, and how things stand now.</summary>
    void Attach()
    {
        var files = _server.Files;
        files.Changed += FilesNow;
        files.RecentChanged += FilesNow;
        files.Status += OnStatus;
        files.Problem += OnProblem;
        _server.Problem += OnProblem;
        _server.DeviceBlackout += OnDeviceBlackout;
        _server.Control.OpenRequested += OnOpenRequested;
        _server.ScreensFollowShow = ScreensFollowShow;
        _server.Remote.Changed += RemoteAccessNow;
        _server.Outputs.Changed += AdaptersNow;
        FilesNow();
        RemoteAccessNow();
        AdaptersNow();
    }

    void Detach()
    {
        var files = _server.Files;
        files.Changed -= FilesNow;
        files.RecentChanged -= FilesNow;
        files.Status -= OnStatus;
        files.Problem -= OnProblem;
        _server.Problem -= OnProblem;
        _server.DeviceBlackout -= OnDeviceBlackout;
        _server.Control.OpenRequested -= OnOpenRequested;
        if (_server.ScreensFollowShow == ScreensFollowShow) _server.ScreensFollowShow = () => Task.CompletedTask;
        _server.Remote.Changed -= RemoteAccessNow;
        _server.Outputs.Changed -= AdaptersNow;
    }

    /// <summary>The window has closed (on the UI thread): the server goes on without it.</summary>
    public void Dispose()
    {
        _closed = true;
        _thread.Post(Detach);
    }

    void OnStatus(string message) => Ui(() => Notice?.Invoke(message));
    void OnProblem(string message) => Ui(() => Problem?.Invoke(message));
    void OnDeviceBlackout() => Ui(() => Notice?.Invoke(BlackoutDone));
    void OnOpenRequested(Guid timeline) => Ui(() => OpenRequested?.Invoke(timeline));

    /// <summary>Another show is open: unless the window opened it itself, it shows the editor and the guide again.</summary>
    Task ScreensFollowShow()
    {
        if (_ownReplacements == 0) Ui(() => ShowReplacedElsewhere?.Invoke());
        return Task.CompletedTask;
    }

    void Ui(Action action) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) action();
    });

    Task<T> OnShow<T>(Func<Task<T>> work) => _thread.InvokeAsync(work).Unwrap();
    Task OnShow(Func<Task> work) => _thread.InvokeAsync(work).Unwrap();

    /// <summary>The window's own new show or open: the window shows what it wants afterwards itself.</summary>
    async Task<T> Replacing<T>(Func<Task<T>> work)
    {
        _ownReplacements++;
        try
        {
            return await work();
        }
        finally
        {
            _ownReplacements--;
        }
    }

    // ---- files ----

    public ShowFilesState Files { get; private set; } = ShowFilesState.Empty;
    public event Action? FilesChanged;
    public event Action? ShowReplacedElsewhere;
    public event Action<string>? Notice;
    public event Action<string>? Problem;
    public event Action<Guid>? OpenRequested;

    void FilesNow()
    {
        var files = _server.Files;
        var state = new ShowFilesState(files.ShowName, files.ShowFile, files.IsDirty, files.NeedsFirstSave, files.RecentShows) { ShowsFolder = files.ShowsFolder };
        Ui(() =>
        {
            Files = state;
            FilesChanged?.Invoke();
        });
    }

    public Task NewAsync() => OnShow(() => Replacing(async () =>
    {
        if (!await LeaveAsync()) return false;
        await _server.Files.NewAsync();
        return true;
    }));

    public Task<bool> OpenAsync(string path) => OnShow(() => Replacing(async () => await LeaveAsync() && await _server.Files.OpenAsync(path)));

    /// <summary>
    /// Before another show replaces the open one: it's saved first if it has a name, as for a device. (Whether to lose
    /// one that was never saved has been asked already, over the window's page.) False if it couldn't be saved.
    /// </summary>
    async Task<bool> LeaveAsync()
    {
        if (await _server.Files.ReadyToLeaveAsync(discardUnsaved: true) is not { } problem) return true;
        Ui(() => Problem?.Invoke(problem));
        return false;
    }

    public Task SaveAsync() => OnShow(() => _server.Files.SaveAsync());

    public Task SaveAsAsync(string pickedFolder) => OnShow(() => _server.Files.SaveAsAsync(_server.Files.FolderFor(pickedFolder)));

    public Task CollectAudioAsync() => OnShow(() => _server.Files.CollectAudioAsync(quiet: false));

    public Task ForgetRecentAsync(string path) => OnShow(() => _server.Files.ForgetRecentAsync(path));

    public Task<VenueMagicImport> ImportVenueMagicAsync(string path) => OnShow(async () =>
    {
        ImportResult result;
        try
        {
            string name = Path.GetFileName(path).Split('.')[0];
            result = await Task.Run(() => VenueMagicImporter.Import(VenueMagicProject.Read(path), name));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new VenueMagicImport($"Couldn't import {Path.GetFileName(path)}: {ex.Message}", "", []);
        }
        if (await _server.Files.ReadyToLeaveAsync(discardUnsaved: true) is { } leaving) return new VenueMagicImport(leaving, "", []);
        foreach (var profile in result.Profiles)
            if (await _server.Library.SaveCustomAsync(profile) is { } error) Ui(() => Problem?.Invoke(error));
        await Replacing(async () =>
        {
            await _server.Files.UseAsync(result.Project);
            return true;
        });
        foreach (var note in result.Notes) _logger.LogWarning("Import: {Note}", note);
        string summary = $"Imported {Path.GetFileName(path)}: {result.Project.Fixtures.Count} fixtures, {result.Profiles.Count} fixture types, "
                         + $"{result.Project.Timelines.Count} timelines"
                         + (result.Notes.Count > 0 ? $"; {result.Notes.Count} notes on what wasn't converted (Diagnostics → recent events)" : "")
                         + ". Save (Ctrl+S) gives it a name.";
        return new VenueMagicImport(null, summary, result.Notes);
    });

    // ---- the keyboard ----

    public void Key(InputEvent input) => _thread.Post(() => _server.Triggers.Input(input));

    // ---- Remote Access ----

    public RemoteAccessState RemoteAccess { get; private set; } = RemoteAccessState.Off;
    public event Action? RemoteAccessChanged;

    void RemoteAccessNow()
    {
        var remote = _server.Remote;
        var web = remote.Server;
        var connected = web.Connected;
        var devices = web.Pairing.Devices
            .Select(d => new RemoteDeviceState(d.Id, d.Name, d.Role, d.LastSeen, connected.FirstOrDefault(c => c.Id == d.Id)?.Address))
            .ToList();
        var state = new RemoteAccessState(remote.IsOn, remote.IsOn ? web.Port : remote.Port, remote.Problem, web.Pairing.Pin, web.Addresses,
                                          web.BrowserAppFolder is not null, devices, connected.Count);
        Ui(() =>
        {
            RemoteAccess = state;
            RemoteAccessChanged?.Invoke();
        });
    }

    public Task<string?> SetRemoteAccessAsync(bool on, int port) => OnShow(() => _server.Remote.SetEnabledAsync(on, port));

    public void NewPin() => _thread.Post(() =>
    {
        _server.Remote.NewPin();
        RemoteAccessNow();
    });

    public void RemoveDevice(Guid device) => _thread.Post(() => _server.Remote.Remove(device));

    public void SetRole(Guid device, RemoteRole role) => _thread.Post(() => _server.Remote.SetRole(device, role));

    // ---- this computer's settings, for the window ----

    public PanelWidths Panels { get; }

    public Task SavePanelsAsync(PanelWidths panels)
    {
        var copy = Copy(panels);
        return OnShow(async () =>
        {
            var kept = _server.Services.Settings.Panels;
            (kept.Timelines, kept.Inspector, kept.Buttons, kept.TimelineBottom, kept.TimelineBottomOpen, kept.TimelinePanes, kept.TimelineSelectedPane) =
                (copy.Timelines, copy.Inspector, copy.Buttons, copy.TimelineBottom, copy.TimelineBottomOpen, copy.TimelinePanes, copy.TimelineSelectedPane);
            await _server.SaveSettingsAsync();
        });
    }

    static PanelWidths Copy(PanelWidths panels) => new()
    {
        Timelines = panels.Timelines, Inspector = panels.Inspector, Buttons = panels.Buttons, TimelineBottom = panels.TimelineBottom,
        TimelineBottomOpen = panels.TimelineBottomOpen, TimelinePanes = panels.TimelinePanes is { } panes ? [.. panes] : null,
        TimelineSelectedPane = panels.TimelineSelectedPane,
    };

    public bool HasAdapter(int universe) => _adapters.Contains(universe);

    public StartAtLogin? StartAtLogin { get; }

    void AdaptersNow() =>
        _adapters = [.. _server.Services.Settings.Outputs.Where(o => o.Device is not SimulatorDeviceConfig).Select(o => o.Universe)];
}
