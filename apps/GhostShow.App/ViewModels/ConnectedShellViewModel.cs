using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GhostShow.App.Client;
using GhostShow.Core.Diagnostics;
using GhostShow.Core.Timeline;

namespace GhostShow.App.ViewModels;

/// <summary>
/// The shared main view's model for whatever works the show over a connection to the show computer's server: a
/// device's browser page, and the show computer's own window (<see cref="MainViewModel"/> adds what only it does). The
/// screens work the connection's copy of the show (<see cref="RemoteShow"/>), and this follows what arrives on it: the
/// whole show (keeping the timelines that were open), the status (warnings, whether the show is saved, the show
/// computer's load), who this is paired as, the triggers and the inputs. Its File menu and Home work by name in the
/// show computer's library (its shows folder), the same on every device; the show computer's window adds its folders
/// and dialogs. As it is, it's a device's (a browser page's); see docs/plan-remote.md, steps 7 and 8.
/// </summary>
public partial class ConnectedShellViewModel : ShellViewModel
{
    readonly DispatcherTimer _refresh;
    long _ticks;
    long _noticeNumber;
    bool _unsaved;
    List<Guid> _openTabs = [];
    Guid? _showing;

    /// <summary>A device's: it always has the show computer's show open.</summary>
    internal ConnectedShellViewModel(RemoteShow connection) : this(connection, connection.Services)
    {
        BottomWorkspace = new BottomWorkspaceViewModel(Playback, Inputs.Monitor, Lighting, null);
        ShowEditor();
    }

    private protected ConnectedShellViewModel(RemoteShow connection, ShellServices services) : base(connection.Session, services)
    {
        // As often as the show computer's own screens refresh; the show's state itself arrives with each status.
        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Background, (_, _) => Tick());
        Connection = connection;
        Inputs = new InputsViewModel(Session, connection.Inputs, Buttons);
        Audio = new AudioViewModel(Session, connection.Audio, AudioDevices);
        Diagnostics = new DiagnosticsViewModel(connection.Diagnostics);
        ShowLibrary = new ShowLibraryViewModel(connection.Link);

        connection.Arriving += OnArriving;
        connection.Arrived += OnArrived;
        connection.StatusArrived += OnStatus;
        connection.DeviceChanged += ShowDevice;
        connection.TriggersChanged += Buttons.ShowStates;
        connection.InputArrived += m => RemoteTriggers.OnInput(Buttons, m);
        connection.Edits.Notice += ShowNotice;
        connection.Disconnected += () => ShowNotice("Lost the connection to the show computer. Trying again… Edits made now won't be kept.");
    }

    /// <summary>The connection the screens work the show over, and the copy of the show it keeps.</summary>
    internal RemoteShow Connection { get; }

    /// <summary>The screens refresh 30 times a second from now on, while they're shown.</summary>
    public void StartRefreshing() => _refresh.Start();

    public void StopRefreshing() => _refresh.Stop();

    // ---- a device's answers to what only the host knows (the show computer's window has its own) ----

    public override bool IsShowComputer => false;
    protected override string ShowName => Session.Project.Name;

    /// <summary>Edits reach the server as edits, and it marks the show unsaved itself (the status says so).</summary>
    protected override void MarkDirty() { }

    /// <summary>Sounds are chosen on the show computer for now (uploading one is planned: docs/plan-remote.md, step 8).</summary>
    protected override Task<string?> PickAudioFileAsync()
    {
        ShowNotice("Sounds are added on the show computer for now.");
        return Task.FromResult<string?>(null);
    }

    public InputsViewModel Inputs { get; }
    public AudioViewModel Audio { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    /// <summary>The shows in the show computer's shows folder, as Home lists them.</summary>
    public ShowLibraryViewModel ShowLibrary { get; }

    public override object AudioPage => Audio;
    public override object InputsPage => Inputs;
    public override object DiagnosticsPage => Diagnostics;
    public override object ButtonsPart => Buttons;

    /// <summary>The right of the status bar: whether the show is saved, who this is paired as, the show computer's load.</summary>
    public ConnectionStatusViewModel Status { get; } = new();
    public override object? StatusPart => Status;

    /// <summary>The show computer's Blackout: playback stops and every manual level goes to 0, wherever it was asked.</summary>
    protected override void BlackoutShow() => Connection.Link.Send("blackout");

    /// <summary>The whole show is about to replace the copy: what's open on it now, to open again on the new one.</summary>
    void OnArriving()
    {
        _openTabs = Timeline.Tabs.Select(t => t.Timeline.Id).ToList();
        _showing = Timeline.SelectedTimeline?.Id;
        Playback.Reset();
    }

    /// <summary>
    /// The whole show arrived (on connecting, on a resync, or another show was opened): the screens on the fresh copy,
    /// with the same timelines open and the same one showing, and the Lighting screens on the same fixture.
    /// </summary>
    protected virtual void OnArrived(JsonObject hello)
    {
        if (StatusMessage?.StartsWith("Lost the connection", StringComparison.Ordinal) == true) StatusMessage = "";
        Lighting.Reload();
        Timeline.Reload();
        Buttons.Reload();
        Inputs.Reload();
        var opened = Timeline.Tabs.FirstOrDefault();   // Reload opens the tree's first timeline
        foreach (var id in _openTabs)
            if (Session.Project.Timelines.FirstOrDefault(t => t.Id == id) is { } timeline) Timeline.OpenTimeline(timeline);
        if (Session.Project.Timelines.FirstOrDefault(t => t.Id == _showing) is { } shown)
        {
            Timeline.OpenTimeline(shown);
            Timeline.Tree.Reveal(shown);
        }
        if (opened is not null && !_openTabs.Contains(opened.Timeline.Id) && _openTabs.Count > 0 && Timeline.Tabs.Count > 1) Timeline.CloseTabCommand.Execute(opened);
        Lighting.Fixtures.Sync();   // the same screen and selection, on the fresh copy
        Lighting.Outputs.Reload();
        ShowDevice(hello["device"]);
        OnPropertyChanged(nameof(Title));
        if (CurrentPage == Page.Home) ShowLibrary.Refresh();   // (the first time, Home was shown before the connection was up)
    }

    /// <summary>A status message (20 times a second): the screens show it at once, with the show computer's warnings and load.</summary>
    protected virtual void OnStatus(JsonObject status)
    {
        Playback.Tick();
        ShowWarnings(status["warnings"]?.AsArray().Select(w => w?.GetValue<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w!).ToList() ?? []);
        if (status["load"] is JsonObject load)
            Status.Load.Show(new LoadReading(load["level"]?.GetValue<double>() ?? 0, load["tip"]?.GetValue<string>() ?? ""));
        bool unsaved = status["unsaved"]?.GetValue<bool>() == true;
        bool needsFirstSave = status["needsFirstSave"]?.GetValue<bool>() == true;
        Status.SaveState = !unsaved ? "Saved" : needsFirstSave ? "Not saved: File → Save gives it a name" : "Saving…";
        _needsFirstSave = needsFirstSave;
        OnSaveState(unsaved);
        if (unsaved == _unsaved) return;
        _unsaved = unsaved;
        if (unsaved) return;
        // Saved (here or anywhere else): the timelines' " *" marks go.
        foreach (var timeline in Session.Project.Timelines) timeline.HasUnsavedChanges = false;
        Timeline.RefreshTitles();
    }

    /// <summary>Whether the show has unsaved changes, as the status says (the show computer's window knows sooner).</summary>
    protected virtual void OnSaveState(bool unsaved)
    {
        IsDirty = unsaved;
        OnPropertyChanged(nameof(Title));   // the show may have been renamed
    }

    /// <summary>The show has never been saved, so it has no name or place yet (from the status; the window knows sooner).</summary>
    protected virtual bool NeedsFirstSave => _needsFirstSave;
    bool _needsFirstSave;

    /// <summary>Who this is paired as (in the hello, and again when its role is changed on the show computer).</summary>
    void ShowDevice(JsonNode? device)
    {
        if (device is null) return;
        bool isOperator = device["role"]?.GetValue<string>() == "operator";
        Status.Who = IsShowComputer ? "" : $"{device["name"]} ({device["role"]})";
        Status.ShowsSaveState = !isOperator;
        IsEditor = !isOperator;
        Buttons.CanEdit = !isOperator;   // an operator presses buttons and arms triggers, but doesn't change them
    }

    protected override void OnPageShown()
    {
        base.OnPageShown();
        if (CurrentPage == Page.Home) ShowLibrary.Refresh();
        // The type picker needs the whole library: only fetched once Lighting is wanted.
        if (CurrentPage is >= Page.DmxSetup and <= Page.Monitor) _ = Connection.Library.LoadAsync();
        // The show computer reads its sound files, and measures itself, only while a screen shows it.
        Connection.Audio.SetWatching(CurrentPage == Page.Audio);
        Connection.Diagnostics.SetWatching(CurrentPage == Page.Diagnostics);
    }

    protected override void Tick()
    {
        base.Tick();
        if (++_ticks % 30 == 0) Inputs.Tick();   // once a second: "Last: BTN24 4 s ago"
    }

    // ---- the File menu and Home, by name in the library ----

    /// <summary>Said under a name being asked for: where the show will be.</summary>
    const string LibraryNote = "It's kept in Documents/GhostShow on the show computer.";

    Task<string?> RequestAsync(string action, params (string Name, System.Text.Json.Nodes.JsonNode? Value)[] fields) => Connection.Link.RequestAsync(action, fields);

    /// <summary>File → Open…: Home, which lists the library.</summary>
    protected override Task OpenShowAsync()
    {
        CurrentPage = Page.Home;
        return Task.CompletedTask;
    }

    protected override async Task NewShowAsync()
    {
        if (await ReadyToLeaveAsync("starting a new show") is not { } discard) return;
        if (await RequestAsync("newShow", ("discardUnsaved", discard)) is { } error)
        {
            ReportError(error);
            return;
        }
        OnShowReplaced();
        ShowNotice("New show. File → Save gives it a name.");
    }

    /// <summary>Saves now; a show that has never been saved is given a name first, and saves itself from then on.</summary>
    protected override Task SaveShowAsync() => SaveNowAsync();

    /// <summary>Saves now (naming a show that was never saved): whether it was.</summary>
    protected async Task<bool> SaveNowAsync()
    {
        if (NeedsFirstSave) return await SaveFirstAsync();
        if (await RequestAsync("save") is not { } error) return true;
        ReportError(error);
        return false;
    }

    /// <summary>
    /// File → Save As…: under another name in the library. A show never saved is simply named; a saved one is copied
    /// under the name and the copy opened, so work goes on in the copy.
    /// </summary>
    protected override async Task SaveAs()
    {
        if (NeedsFirstSave)
        {
            await SaveFirstAsync();
            return;
        }
        string suggested = TimelineNames.Unique(ShowName, ShowLibrary.Shows.Select(s => s.Name).Append(ShowName));
        await AskForNameAsync("Save show as", "Save", suggested, name => RequestAsync("saveShowAs", ("name", name)),
                              "A copy is made under this name in Documents/GhostShow on the show computer, and opened.");
    }

    /// <summary>Names a show that has never been saved, which saves it in the library: whether it was.</summary>
    async Task<bool> SaveFirstAsync() =>
        await AskForNameAsync("Save show", "Save", ShowName, name => RequestAsync("saveShowAs", ("name", name)), LibraryNote) is not null;

    /// <summary>File → Rename…: a show that has a name (a new one is named when it's first saved).</summary>
    protected override async Task Rename()
    {
        if (NeedsFirstSave) await SaveFirstAsync();
        else await AskForNameAsync("Rename show", "Rename", ShowName, name => RequestAsync("renameShow", ("name", name)), LibraryNote);
    }

    /// <summary>Home: opens a show from the library (the one open already: back to it).</summary>
    [RelayCommand]
    async Task OpenFromLibrary(LibraryShowRow? row)
    {
        if (row is null) return;
        if (row.IsOpen && IsShowOpen)
        {
            ShowEditor();
            return;
        }
        if (await ReadyToLeaveAsync($"opening {row.Name}") is not { } discard) return;
        if (await RequestAsync("openShow", ("name", row.Name), ("discardUnsaved", discard)) is { } error)
        {
            ReportError(error);
            ShowLibrary.Refresh();   // it may have gone
        }
        else OnShowReplaced();
    }

    /// <summary>Home: a copy of a show in the library, under a name asked for. The copy isn't opened.</summary>
    [RelayCommand]
    async Task DuplicateShow(LibraryShowRow? row)
    {
        if (row is null) return;
        string suggested = TimelineNames.Unique($"{row.Name} copy", ShowLibrary.Shows.Select(s => s.Name));
        string? copy = await AskForNameAsync($"Duplicate {row.Name}", "Duplicate", suggested,
                                             name => RequestAsync("duplicateShow", ("name", row.Name), ("copy", name)), LibraryNote);
        if (copy is null) return;
        ShowNotice($"Made {copy}, a copy of {row.Name}.");
        ShowLibrary.Refresh();
    }

    /// <summary>
    /// Before leaving the open show for another: whether to go ahead, and if so whether the person agreed to lose a
    /// show that was never saved (true). Null: stay. The show computer saves a show with a name itself before leaving
    /// it, so only a never-saved one needs asking about.
    /// </summary>
    protected virtual async Task<bool?> ReadyToLeaveAsync(string doing)
    {
        if (!IsDirty || !NeedsFirstSave) return false;
        string? choice = await AskAsync("Lose this show?", $"This show has never been saved. If you carry on with {doing}, it will be lost.",
                                        "Don't save", "Save it first…");
        return choice switch
        {
            "Don't save" => true,
            "Save it first…" => await SaveFirstAsync() ? false : null,
            _ => null,
        };
    }

    /// <summary>Another show was opened, or a new one started, from here: the editor on it.</summary>
    protected virtual void OnShowReplaced() => ShowEditor();

    /// <summary>A message in the status bar, for a few seconds.</summary>
    public void ShowNotice(string text)
    {
        StatusMessage = text;
        long number = ++_noticeNumber;
        DispatcherTimer.RunOnce(() =>
        {
            if (number == _noticeNumber && StatusMessage == text) StatusMessage = "";
        }, TimeSpan.FromSeconds(6));
    }
}

/// <summary>The right of the status bar: whether the show is saved, who this is paired as, and the show computer's load.</summary>
public sealed partial class ConnectionStatusViewModel : ObservableObject
{
    /// <summary>A device's name and role; empty on the show computer itself.</summary>
    [ObservableProperty]
    public partial string Who { get; set; } = "";

    [ObservableProperty]
    public partial string SaveState { get; set; } = "";

    /// <summary>An operator can't save, so it isn't told.</summary>
    [ObservableProperty]
    public partial bool ShowsSaveState { get; set; } = true;

    /// <summary>The show computer's load (not this device's), as its status says; click for Diagnostics.</summary>
    public PerformanceMeterViewModel Load { get; } = new();
}
