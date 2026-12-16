using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using GhostShow.App.Client;
using GhostShow.Core.Diagnostics;

namespace GhostShow.App.ViewModels;

/// <summary>
/// The shared main view's model for whatever works the show over a connection to the show computer's server: a
/// device's browser page, and the show computer's own window (<see cref="MainViewModel"/> adds what only it does). The
/// screens work the connection's copy of the show (<see cref="RemoteShow"/>), and this follows what arrives on it: the
/// whole show (keeping the timelines that were open), the status (warnings, whether the show is saved, the show
/// computer's load), who this is paired as, the triggers and the inputs. See docs/plan-remote.md, step 7.
/// </summary>
public abstract partial class ConnectedShellViewModel : ShellViewModel
{
    long _ticks;
    long _noticeNumber;
    bool _unsaved;
    List<Guid> _openTabs = [];
    Guid? _showing;

    private protected ConnectedShellViewModel(RemoteShow connection, ShellServices services) : base(connection.Session, services)
    {
        Connection = connection;
        Inputs = new InputsViewModel(Session, connection.Inputs, Buttons);
        Audio = new AudioViewModel(Session, connection.Audio, AudioDevices);
        Diagnostics = new DiagnosticsViewModel(connection.Diagnostics);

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

    public InputsViewModel Inputs { get; }
    public AudioViewModel Audio { get; }
    public DiagnosticsViewModel Diagnostics { get; }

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
        NeedsFirstSave = needsFirstSave;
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

    /// <summary>The show has never been saved, so it has no name or place yet (from the status).</summary>
    protected bool NeedsFirstSave { get; private set; }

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
