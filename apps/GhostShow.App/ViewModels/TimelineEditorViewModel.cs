using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GhostShow.Core.Editing;
using GhostShow.Core.Model;
using GhostShow.Core.Engine;
using GhostShow.Core.Timeline;

namespace GhostShow.App.ViewModels;

/// <summary>An open timeline in the editor's tab strip.</summary>
public sealed partial class TimelineTabViewModel(ShowTimeline timeline) : ObservableObject
{
    public ShowTimeline Timeline { get; } = timeline;
    public string Title => Timeline.HasUnsavedChanges ? $"{Timeline.Name} *" : Timeline.Name;
    public string ToolTip => Timeline.TreePath;

    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(ToolTip));
    }
}

/// <summary>One channel of a lighting track, as listed in the track's header when it's expanded.</summary>
public sealed record LaneRowViewModel(ChannelLane Lane, string Label, string Color);

/// <summary>
/// A track header: name, kind, mute; for a lighting track also its channels (right-click → Channels…) and whether
/// it's expanded (tall, its clips showing their envelopes); for an audio track its volume (its output device is in
/// its properties, right-click → Properties… or its gear). Edits go through the show's document like everything else.
/// </summary>
public sealed partial class TrackRowViewModel : ObservableObject
{
    readonly TimelineEditorViewModel _editor;

    public TrackRowViewModel(TimelineTrack track, TimelineEditorViewModel editor)
    {
        Track = track;
        _editor = editor;
        IsExpanded = editor.IsExpanded(track);
        RefreshLanes();
        RefreshOutputs();
    }

    TimelineEditorViewModel editor => _editor;

    public TimelineTrack Track { get; }

    public bool IsLighting => Track.Kind == TrackKind.Lighting;

    public bool IsAudio => Track.Kind == TrackKind.Audio;

    /// <summary>Lighting: tall, with each clip's envelopes drawn inside it (where handles are edited).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Height), nameof(ShowSubtitle))]
    public partial bool IsExpanded { get; set; }

    partial void OnIsExpandedChanged(bool value) => _editor.SetExpanded(this, value);

    public ObservableCollection<LaneRowViewModel> Lanes { get; } = new();

    /// <summary>The header's height; the canvas draws the track's row at the same height.</summary>
    public double Height => TimelineEditorViewModel.HeightOf(Track, IsExpanded);

    public string ChannelSummary => Lanes.Count switch { 0 => "No channels: right-click → Channels…", 1 => "1 channel", var n => $"{n} channels" };

    /// <summary>
    /// What the track's channels belong to, in the track's order: its fixtures' names, then "3 raw channels" for
    /// channels by DMX address.
    /// </summary>
    public IReadOnlyList<string> FixtureNames()
    {
        var names = Track.Channels.Select(c => c.Target.FixtureId).OfType<Guid>().Distinct()
            .Select(id => _editor.FixtureName(id) ?? "Missing fixture").ToList();
        int raw = Track.Channels.Count(c => c.Target.FixtureId is null);
        if (raw > 0) names.Add(raw == 1 ? "1 raw channel" : $"{raw} raw channels");
        return names;
    }

    /// <summary>"Entry LED, Beam bar +2": the fixtures it controls, as many as are worth a line.</summary>
    public string FixtureSummary
    {
        get
        {
            var names = FixtureNames();
            if (names.Count == 0) return ChannelSummary;
            return names.Count <= 2 ? string.Join(", ", names) : $"{names[0]}, {names[1]} +{names.Count - 2}";
        }
    }

    /// <summary>The header's tooltip: every fixture, the channel count, and what the colour strip shows.</summary>
    public string? SubtitleTip => IsLighting && Lanes.Count > 0
        ? $"{string.Join("\n", FixtureNames())}\n({ChannelSummary})\nThe strip under its clips shows their colour and brightness as it plays."
        : null;

    /// <summary>
    /// Under the name, where there's room: what the track controls (lighting; its channel count when it's named after
    /// them already) or its kind.
    /// </summary>
    public string Subtitle => !IsLighting ? KindLabel : FixtureSummary == Track.Name ? ChannelSummary : FixtureSummary;

    public bool ShowSubtitle => IsLighting && Height > TimelineEditorViewModel.CollapsedTrackHeight;

    [RelayCommand]
    void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    void EditChannels() => _editor.EditChannels(this);

    [RelayCommand]
    void EditProperties() => _editor.EditTrackProperties(this);

    // ---- the header's right-click menu, and renaming in place (double-click or F2) ----

    [ObservableProperty]
    public partial bool IsRenaming { get; set; }

    [ObservableProperty]
    public partial string EditName { get; set; } = "";

    [RelayCommand]
    void StartRename()
    {
        EditName = Name;
        IsRenaming = true;
    }

    /// <summary>Enter, or leaving the box: an empty name keeps the old one.</summary>
    public void CommitRename()
    {
        if (!IsRenaming) return;
        IsRenaming = false;
        if (EditName.Trim() is { Length: > 0 } name) Name = name;
    }

    public void CancelRename() => IsRenaming = false;

    public string MuteLabel => Enabled ? "Mute" : "Unmute";

    [RelayCommand]
    void ToggleMute() => Enabled = !Enabled;

    [RelayCommand]
    void MoveUp() => _editor.MoveTrack(this, -1);

    [RelayCommand]
    void MoveDown() => _editor.MoveTrack(this, +1);

    [RelayCommand]
    void Remove() => _editor.RemoveTrack(this);

    public TrackKind Kind => Track.Kind;

    public string KindLabel => Track.Kind switch { TrackKind.Lighting => "Lighting", TrackKind.Event => "Events", _ => "Audio" };

    public string Name
    {
        get => Track.Name;
        set
        {
            if (value == Track.Name) return;
            editor.Edit("Rename track", () => Track.Name = value, (Track.Id, "name"), TimelineEditorViewModel.Only(Track));
        }
    }

    /// <summary>Audio: the track's volume, 0-100 (the header's slider).</summary>
    public double VolumePercent
    {
        get => Math.Round(Track.Volume * 100);
        set => editor.SetTrackVolume(Track, value / 100);
    }

    public string VolumeLabel => $"{VolumePercent:0}%";

    /// <summary>Audio: the show's outputs it can play on (the properties panel's dropdown): Main, then the show's.</summary>
    public ObservableCollection<AudioOutputChoice> Outputs { get; } = new();

    /// <summary>Audio: the show's output its clips play on; each computer patches outputs to its hardware (Audio screen).</summary>
    public AudioOutputChoice? SelectedOutput
    {
        get => Outputs.FirstOrDefault(o => o.Output == Track.AudioOutput);
        set
        {
            // Null when the list is rebuilt under the dropdown: not a choice.
            if (value is not null) editor.SetTrackAudioOutput(Track, value.Output);
        }
    }

    public static IReadOnlyList<AudioSide> Sides { get; } = [AudioSide.Stereo, AudioSide.Left, AudioSide.Right];

    /// <summary>Audio: which side of the device it plays on.</summary>
    public AudioSide SelectedSide
    {
        get => Track.AudioSide;
        set => editor.SetTrackAudioSide(Track, value);
    }

    public string OutputTip => $"Output: {SelectedOutput?.Label ?? AudioOutput.MainName} (where it plays on each computer is set on the Audio screen)";

    /// <summary>Lists the outputs again when the dropdown opens (one may have been added on the Audio screen meanwhile).</summary>
    public void RefreshDeviceList() => RefreshOutputs();

    [RelayCommand]
    void TestOutput() => _editor.TestTrackOutput(this);

    internal void RefreshOutputs()
    {
        if (!IsAudio) return;
        var choices = AudioOutputChoice.For(_editor.ShowAudioOutputs, Track.AudioOutput);
        if (!choices.SequenceEqual(Outputs))
        {
            Outputs.Clear();
            foreach (var choice in choices) Outputs.Add(choice);
        }
        OnPropertyChanged(nameof(SelectedOutput));
        OnPropertyChanged(nameof(SelectedSide));
        OnPropertyChanged(nameof(OutputTip));
    }

    public bool Enabled
    {
        get => Track.Enabled;
        set
        {
            if (value == Track.Enabled) return;
            editor.Edit(value ? "Unmute track" : "Mute track", () => Track.Enabled = value, roots: TimelineEditorViewModel.Only(Track));
        }
    }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(MuteLabel));
        OnPropertyChanged(nameof(VolumePercent));
        OnPropertyChanged(nameof(VolumeLabel));
        RefreshOutputs();
        RefreshLanes();
    }

    void RefreshLanes()
    {
        var lanes = Track.Channels;
        if (Lanes.Select(l => l.Lane).SequenceEqual(lanes) && Lanes.All(l => l.Label == _editor.LaneLabel(l.Lane.Target))) return;
        Lanes.Clear();
        foreach (var lane in lanes) Lanes.Add(new LaneRowViewModel(lane, _editor.LaneLabel(lane.Target), TimelineEditorViewModel.LaneColor(lane)));
        OnPropertyChanged(nameof(Height));
        OnPropertyChanged(nameof(ChannelSummary));
        OnPropertyChanged(nameof(FixtureSummary));
        OnPropertyChanged(nameof(SubtitleTip));
        OnPropertyChanged(nameof(Subtitle));
    }
}

/// <summary>
/// The timeline editor: the show's timeline tree, the open timelines (tabs), the one being edited (and played), its
/// tracks, the selected events, and every editing command. All changes go through the show's
/// <see cref="ShowDocument"/> (<see cref="Edit"/>), undoable per timeline, and then recompile the playing timeline, so
/// edits during playback take effect on the next playback update (see docs/timeline.md, "Editing while playing").
/// </summary>
public sealed partial class TimelineEditorViewModel : ObservableObject
{
    public static readonly IReadOnlyList<SnapOption> SnapOptions =
    [
        new("Off", TimeSpan.Zero), new("1/20 s", TimeSpan.FromSeconds(0.05)), new("1/10 s", TimeSpan.FromSeconds(0.1)),
        new("1/4 s", TimeSpan.FromSeconds(0.25)), new("1/2 s", TimeSpan.FromSeconds(0.5)), new("1 s", TimeSpan.FromSeconds(1)),
    ];
    const double MinZoom = 2, MaxZoom = 2000;   // pixels per second

    readonly ShowSession _session;
    readonly PlaybackViewModel _playback;
    readonly Func<Task<string?>> _pickAudioFile;
    readonly Action _markDirty;
    readonly IEditHistory _history;
    readonly HashSet<Guid> _selection = [];
    List<(int Track, TimelineEvent Event)> _clipboard = [];

    /// <param name="pickAudioFile">Asks for a sound: what a clip stores for it (see ShellViewModel.PickAudioFileAsync).</param>
    /// <param name="history">Undo and Redo: the show document's, unless they're elsewhere (in the browser build, on the show computer).</param>
    public TimelineEditorViewModel(ShowSession session, PlaybackViewModel playback, Func<Task<string?>> pickAudioFile, Action markDirty,
                                   AudioDeviceList? audioDevices = null, IEditHistory? history = null)
    {
        _session = session;
        _history = history ?? session.Document;
        // The inspector shows what's just been selected; with nothing selected, the timeline.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ShowPropertiesHint)) return;
            IsTimelineTab = ShowPropertiesHint;
            OnPropertyChanged(nameof(SelectionTabLabel));
            OnPropertyChanged(nameof(InspectorTitle));
            OnPropertyChanged(nameof(InspectorSummary));
        };
        _history.HistoryChanged += () =>
        {
            OnPropertyChanged(nameof(UndoLabel));
            OnPropertyChanged(nameof(RedoLabel));
            OnPropertyChanged(nameof(InspectorTitle));   // a rename, or a clip turned into another kind
            OnPropertyChanged(nameof(LengthSeconds));    // ending with its last clip: moved, resized, added...
            OnPropertyChanged(nameof(EndsWithLastClip));
        };
        AudioDevices = audioDevices;
        _playback = playback;
        _pickAudioFile = pickAudioFile;
        _markDirty = markDirty;
        Tree = new TimelineTreeViewModel(session, markDirty, OpenTimeline);
        Tree.StructureChanged += RefreshTitles;
        playback.Open = id =>
        {
            if (session.Project.Timelines.FirstOrDefault(t => t.Id == id) is { } timeline) OpenTimeline(timeline);
        };
        // Fixture names and channels in track headers follow patch changes (a renamed or removed fixture).
        session.Applied += () =>
        {
            foreach (var row in Tracks) row.Refresh();
            Relayout();
        };
        playback.Compiled += () => ErrorEvents = playback.Issues.Where(i => i.EventId is not null).Select(i => i.EventId!.Value).ToHashSet();
        session.Document.Changed += OnDocumentChanged;
        Reload();
    }

    ShowDocument Document => _session.Document;

    /// <summary>
    /// Makes an edit to the open timeline, as one undo step: the change is made on the model directly, and the
    /// document records it (see <see cref="ShowDocument.Record"/>), which also tells every other client.
    /// </summary>
    /// <param name="mergeKey">Edits with equal keys in quick succession are one step (dragging a slider, typing).</param>
    /// <param name="roots">
    /// What the change touches (required): objects compared with everything in them, or <see cref="Only"/> their own
    /// properties and lists. Name only what changes: comparing a whole big timeline takes tens of milliseconds, a clip
    /// or a lane well under one.
    /// </param>
    internal void Edit(string description, Action change, object? mergeKey = null, params object[] roots)
    {
        if (roots.Length == 0) throw new ArgumentException("An edit names what it changes.", nameof(roots));
        if (SelectedTimeline is not { } timeline) return;
        Document.Record(description, change, roots, mergeKey, within: timeline);
    }

    /// <summary>A root for <see cref="Edit"/>: only the object's own properties and which items its lists hold.</summary>
    internal static object Only(object o) => ShowDocument.Shallow(o);

    public PlaybackViewModel Playback => _playback;

    /// <summary>This computer's audio devices, for audio tracks' outputs; null without audio (tests).</summary>
    public AudioDeviceList? AudioDevices { get; }

    /// <summary>The show's audio outputs (besides Main), for the tracks' Output dropdowns.</summary>
    internal IReadOnlyList<AudioOutput> ShowAudioOutputs => _session.Project.AudioOutputs;

    /// <summary>Raised with a short message for the status bar (e.g. a test tone on a track's output).</summary>
    public event Action<string>? Notice;

    public TimelineTreeViewModel Tree { get; }

    /// <summary>Open timelines, as tabs. The selected one is edited, and is the one the transport plays.</summary>
    public ObservableCollection<TimelineTabViewModel> Tabs { get; } = new();

    [ObservableProperty]
    public partial TimelineTabViewModel? SelectedTab { get; set; }

    public ObservableCollection<TrackRowViewModel> Tracks { get; } = new();

    [ObservableProperty]
    public partial ShowTimeline? SelectedTimeline { get; set; }

    [ObservableProperty]
    public partial TrackRowViewModel? SelectedTrack { get; set; }

    /// <summary>Property editor for the selected event, when exactly one is selected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPropertiesHint))]
    public partial EventPropertiesViewModel? Properties { get; private set; }

    [ObservableProperty]
    public partial double PixelsPerSecond { get; set; } = 60;

    [ObservableProperty]
    public partial SnapOption Snap { get; set; } = SnapOptions[2];

    /// <summary>Bumped whenever the timeline's content changes, so the canvas redraws.</summary>
    [ObservableProperty]
    public partial long Revision { get; private set; }

    [ObservableProperty]
    public partial IReadOnlySet<Guid> Selection { get; private set; } = new HashSet<Guid>();

    [ObservableProperty]
    public partial IReadOnlySet<Guid> ErrorEvents { get; private set; } = new HashSet<Guid>();

    public string UndoLabel => _history.NextUndo(SelectedTimeline?.Id) is { } d ? $"Undo {d}" : "Undo";
    public string RedoLabel => _history.NextRedo(SelectedTimeline?.Id) is { } d ? $"Redo {d}" : "Redo";
    public string SelectionLabel => (_selection.Count, _selectedPoints.Count) switch
    {
        (0, 0) => "Nothing selected",
        (0, 1) => "1 handle selected",
        (0, var p) => $"{p} handles selected",
        (var n, _) => $"{n} {SelectedKind(n)} selected",
    };

    /// <summary>Renaming is done in the tree (it renames the file too).</summary>
    public string TimelineName => SelectedTimeline?.Name ?? "";

    public bool Loop
    {
        get => SelectedTimeline?.Loop ?? false;
        set
        {
            if (SelectedTimeline is not { } timeline || value == timeline.Loop) return;
            Edit(value ? "Loop timeline" : "Stop looping", () => timeline.Loop = value, roots: Only(timeline));
            OnPropertyChanged(nameof(PlaybackSummary));
        }
    }

    // ---- its triggers: inputs that run it ----

    /// <summary>
    /// Where a timeline's triggers come from (the show computer's buttons panel, which hears every input); null where
    /// inputs aren't heard (a browser), and Timeline properties has no triggers section.
    /// </summary>
    public Func<ShowTimeline?, TriggerListViewModel?>? TriggersOf
    {
        get => _triggersOf;
        set
        {
            _triggersOf = value;
            OnPropertyChanged(nameof(Triggers));
        }
    }

    Func<ShowTimeline?, TriggerListViewModel?>? _triggersOf;

    /// <summary>The open timeline's triggers, for Timeline properties.</summary>
    public TriggerListViewModel? Triggers => _triggersOf?.Invoke(SelectedTimeline);

    // ---- playing alongside other timelines (see TimelinePlayback) ----

    // ---- the inspector: one panel for what's selected (a clip, a track, a handle, its channels) and the timeline ----

    /// <summary>Whether the inspector is out (otherwise folded to a strip at the edge). It stays as left; it isn't saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorSummary), nameof(InspectorSlideWidth))]
    public partial bool IsInspectorOpen { get; set; } = true;

    [RelayCommand]
    void ToggleInspector() => IsInspectorOpen = !IsInspectorOpen;

    public const double UsualInspectorWidth = 312, UsualTreeWidth = 230;

    /// <summary>The inspector's width, as dragged by its grip.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorSlideWidth))]
    public partial double InspectorWidth { get; set; } = UsualInspectorWidth;

    /// <summary>How much room the inspector takes: its width and the gap before it (its grip), or none while folded. Slides.</summary>
    public double InspectorSlideWidth => IsInspectorOpen ? InspectorWidth + 8 : 0;

    /// <summary>Whether the timeline tree is out (otherwise folded to a strip at the edge).</summary>
    [ObservableProperty]
    public partial bool IsTreeOpen { get; set; } = true;

    [RelayCommand]
    void ToggleTree()
    {
        IsTreeOpen = !IsTreeOpen;
        _treeFoldedForRoom = false;
        _treeKeptOpen = IsTreeOpen;   // opened by hand: it stays, however little room the lanes have
    }

    /// <summary>The lanes (headers and canvas) are cramped below this width, so the tree folds away to make room.</summary>
    public const double RoomyLanes = 640;

    bool _treeFoldedForRoom, _treeKeptOpen;

    /// <summary>
    /// As the lanes' width changes: folds the tree while they're cramped (the open timeline's tab still says which it is),
    /// and brings it back once there's room for both, unless it was folded or opened by hand.
    /// </summary>
    public void MakeRoomForLanes(double lanesWidth)
    {
        if (IsTreeOpen && !_treeKeptOpen && lanesWidth < RoomyLanes)
        {
            IsTreeOpen = false;
            _treeFoldedForRoom = true;
        }
        else if (!IsTreeOpen && _treeFoldedForRoom && lanesWidth - TreeWidth - 8 >= RoomyLanes + 40)   // 40: not on the edge
        {
            IsTreeOpen = true;
            _treeFoldedForRoom = false;
        }
    }

    /// <summary>The timeline tree's width, as dragged by its grip.</summary>
    [ObservableProperty]
    public partial double TreeWidth { get; set; } = UsualTreeWidth;

    /// <summary>The inspector shows the timeline's properties, not the selection's. Selecting something shows that.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorTitle))]
    public partial bool IsTimelineTab { get; set; } = true;

    [RelayCommand]
    void ShowTimelineTab() => IsTimelineTab = true;

    [RelayCommand]
    void ShowSelectionTab()
    {
        if (!ShowPropertiesHint) IsTimelineTab = false;
    }

    /// <summary>
    /// The selection tab's name: what sort of thing is inspected, as the other tab is "Timeline": "Clip", "Event",
    /// "Track", "Handle" or "Channels"; "Selection" with nothing. (The title bar names it; the panel's heading says
    /// what kind it is.)
    /// </summary>
    public string SelectionTabLabel => ChannelPicker is not null ? "Channels"
                                     : PointProperties is not null ? "Handle"
                                     : Properties is not null ? Properties.Event is TimelineCommandEvent ? "Event" : "Clip"
                                     : TrackProperties is not null ? "Track"
                                     : "Selection";

    /// <summary>
    /// The inspector's title bar: the name of what its open tab shows, as it's named on the timeline: the clip
    /// (its name, or what it is), the track, the handle's clip, the track whose channels are picked, or the timeline.
    /// </summary>
    public string InspectorTitle => IsTimelineTab ? TimelineName
                                  : ChannelPicker is not null ? ChannelPicker.TrackName
                                  : PointProperties is not null ? PointProperties.ClipName
                                  : Properties is not null ? Properties.Event.Name is { Length: > 0 } name ? name
                                                             : Properties.Event is LightingClip clip ? clip.KindName : Properties.Kind
                                  : TrackProperties is not null ? TrackProperties.Row.Name
                                  : TimelineName;

    /// <summary>On the folded inspector's strip: what's selected, or how the timeline plays.</summary>
    public string InspectorSummary => ShowPropertiesHint ? $"Timeline: {PlaybackSummary}" : SelectionLabel;

    static readonly string[] PlaybackProperties =
        [nameof(Priority), nameof(OverrideMode), nameof(IsSuppressing), nameof(ReleaseFadeSeconds), nameof(DuckPercent), nameof(ReleaseAtEnd), nameof(PlaybackSummary)];

    void SetPlayback(string description, string field, Func<TimelinePlayback, TimelinePlayback> change)
    {
        if (SelectedTimeline is not { } timeline) return;
        var (old, updated) = (timeline.Playback, change(timeline.Playback));
        if (old == updated) return;
        Edit(description, () => timeline.Playback = updated, (timeline.Id, "playback", field), Only(timeline));
    }

    /// <summary>Higher wins channels shared with other playing timelines (0 normal; e.g. 10 for scares).</summary>
    public decimal Priority
    {
        get => SelectedTimeline?.Playback.Priority ?? 0;
        set => SetPlayback("Change priority", "priority", p => p with { Priority = (int)value });
    }

    public const string Pause = "Pause", Suppress = "Suppress", RunAlongside = "Run alongside";
    public static IReadOnlyList<string> OverrideModes { get; } = [Pause, Suppress, RunAlongside];

    /// <summary>
    /// What happens to lower-priority timelines using the same outputs. Pause: they stop, and resume where they were.
    /// Suppress: they keep advancing, this takes their shared lights, and their sound on the same speakers is turned
    /// down. Run alongside: the same, with their sound untouched. Saved as PauseOverridden and DuckOthers.
    /// </summary>
    public string OverrideMode
    {
        get => SelectedTimeline?.Playback is not { } p ? RunAlongside : p.PauseOverridden ? Pause : p.DuckOthers < 1 ? Suppress : RunAlongside;
        set => SetPlayback($"{value} what it overrides", "override", p => value switch
        {
            Pause => p with { PauseOverridden = true, DuckOthers = 1 },
            Suppress => p with { PauseOverridden = false, DuckOthers = p.DuckOthers < 1 ? p.DuckOthers : 0 },
            _ => p with { PauseOverridden = false, DuckOthers = 1 },
        });
    }

    public bool IsSuppressing => OverrideMode == Suppress;

    /// <summary>The usual settings for a scare: over the ambient, which comes back by itself when it ends.</summary>
    [RelayCommand]
    void MakeScare() => SetPlayback("Make it a scare", "preset", p => p with
    {
        Priority = Math.Max(p.Priority, 10),
        PauseOverridden = true,
        DuckOthers = 1,
        ReleaseAtEnd = true,
        ReleaseFade = p.ReleaseFade > TimeSpan.Zero ? p.ReleaseFade : TimeSpan.FromSeconds(1),
    });

    public decimal ReleaseFadeSeconds
    {
        get => (decimal)(SelectedTimeline?.Playback.ReleaseFade.TotalSeconds ?? 0);
        set => SetPlayback("Change release fade", "release", p => p with { ReleaseFade = TimeSpan.FromSeconds((double)Math.Max(0, value)) });
    }

    /// <summary>Lower-priority timelines' sounds while this plays, in percent (100 = untouched).</summary>
    public decimal DuckPercent
    {
        get => (decimal)Math.Round((SelectedTimeline?.Playback.DuckOthers ?? 1) * 100);
        set => SetPlayback("Change ducking", "duck", p => p with { DuckOthers = (double)Math.Clamp(value, 0, 100) / 100 });
    }

    public bool ReleaseAtEnd
    {
        get => SelectedTimeline?.Playback.ReleaseAtEnd ?? false;
        set => SetPlayback(value ? "Release at the end" : "Hold at the end", "end", p => p with { ReleaseAtEnd = value });
    }

    /// <summary>On the folded Timeline properties strip: "Normal", or "Loops when played here · Priority 10 · pauses others".</summary>
    public string PlaybackSummary
    {
        get
        {
            if (SelectedTimeline is not { } timeline || (timeline.Playback == new TimelinePlayback() && !timeline.Loop)) return "Normal";
            var p = timeline.Playback;
            var parts = new List<string>();
            if (timeline.Loop) parts.Add("Loops when played here");
            if (p.Priority != 0) parts.Add($"Priority {p.Priority}");
            if (p.PauseOverridden) parts.Add("pauses others");
            else if (p.DuckOthers < 1) parts.Add($"others' sound at {p.DuckOthers:P0}");
            if (p.ReleaseAtEnd) parts.Add("releases at end");
            if (p.ReleaseFade > TimeSpan.Zero) parts.Add($"{p.ReleaseFade.TotalSeconds:0.#} s release");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// How long it plays, in seconds: its own length, or (<see cref="EndsWithLastClip"/>) where its last clip ends.
    /// Setting it gives it its own length (0 or less: back to ending with its last clip).
    /// </summary>
    public decimal LengthSeconds
    {
        get => SelectedTimeline?.Length is { } length ? (decimal)length.TotalSeconds : Math.Round((decimal)LastClipEnd().TotalSeconds, 2);
        set
        {
            if (SelectedTimeline is not { } timeline) return;
            TimeSpan? length = value <= 0 ? null : TimeSpan.FromSeconds((double)value);
            if (length == timeline.Length || (length is { } l && timeline.Length is null && l == LastClipEnd())) return;
            Edit("Change timeline length", () => timeline.Length = length, (timeline.Id, "length"), Only(timeline));
        }
    }

    /// <summary>
    /// It ends where its last clip does (no length of its own). Unticked, it gets its own length, starting from
    /// where its last clip ends now (at least a second), to change from there.
    /// </summary>
    public bool EndsWithLastClip
    {
        get => SelectedTimeline?.Length is null;
        set
        {
            if (SelectedTimeline is not { } timeline || value == (timeline.Length is null)) return;
            TimeSpan? length = value ? null : TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling(LastClipEnd().TotalSeconds * 10) / 10));
            Edit(value ? "End with the last clip" : "Give the timeline a length", () => timeline.Length = length, null, Only(timeline));
        }
    }

    /// <summary>Where the open timeline's last clip ends (0 with none).</summary>
    TimeSpan LastClipEnd() => AllEvents().Select(EndOf).DefaultIfEmpty(TimeSpan.Zero).Max();

    partial void OnSelectedTabChanged(TimelineTabViewModel? value)
    {
        if (value?.Timeline != SelectedTimeline) SelectedTimeline = value?.Timeline;
    }

    partial void OnSelectedTimelineChanged(ShowTimeline? value)
    {
        if (SelectedTab?.Timeline != value) SelectedTab = value is null ? null : Tabs.FirstOrDefault(t => t.Timeline == value) ?? AddTab(value);
        if (value is null && _treeFoldedForRoom)
        {
            IsTreeOpen = true;   // nothing open: the tree is where one is opened
            _treeFoldedForRoom = false;
        }
        ClearSelection();
        EnvelopeEditor?.Show(null);   // its clip was on the other timeline
        RebuildTracks();
        _playback.SetTimeline(value);
        OnPropertyChanged(nameof(TimelineName));
        OnPropertyChanged(nameof(InspectorTitle));
        OnPropertyChanged(nameof(Triggers));
        OnPropertyChanged(nameof(Loop));
        OnPropertyChanged(nameof(LengthSeconds));
        OnPropertyChanged(nameof(EndsWithLastClip));
        foreach (var name in PlaybackProperties) OnPropertyChanged(name);
        OnPropertyChanged(nameof(UndoLabel));
        OnPropertyChanged(nameof(RedoLabel));
        Revision++;
    }

    partial void OnSelectedTrackChanged(TrackRowViewModel? oldValue, TrackRowViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        if (!_rebuildingTracks) PanelsFollowSelectedTrack();
        OnPropertyChanged(nameof(AddLabel));
        OnPropertyChanged(nameof(IsAudioTrackSelected));
        OnPropertyChanged(nameof(CanAddToTrack));
    }

    /// <summary>The toolbar's Add button is for sounds; lighting clips (Level Control and effects) are in the Effects menu.</summary>
    public bool IsAudioTrackSelected => SelectedTrack?.Kind == TrackKind.Audio;

    /// <summary>
    /// The toolbar's Add button works on audio and event tracks (lighting clips come from the Effects menu). It's always
    /// there, so choosing a track never moves the toolbar, and the tracks under the pointer with it.
    /// </summary>
    public bool CanAddToTrack => SelectedTrack?.Kind is TrackKind.Audio or TrackKind.Event;

    /// <summary>The toolbar's Add button says what it adds to the selected track.</summary>
    public string AddLabel => SelectedTrack?.Kind switch
    {
        TrackKind.Audio => "+ Sound…",
        TrackKind.Event => "+ Event",
        _ => "+ Add",
    };

    partial void OnPixelsPerSecondChanged(double value) => Revision++;

    /// <summary>Rebuilds everything from the show, e.g. after New or Open: the tree, and the first timeline opened.</summary>
    public void Reload()
    {
        Tabs.Clear();
        SelectedTab = null;
        Tree.Rebuild();
        var first = Tree.AllNodes().OfType<TimelineNode>().FirstOrDefault()?.Timeline;
        SelectedTimeline = first;
        if (first is null) OnSelectedTimelineChanged(null);
        else Tree.Reveal(first);
    }

    /// <summary>Opens a timeline in a tab (or switches to its tab).</summary>
    public void OpenTimeline(ShowTimeline timeline) => SelectedTimeline = timeline;

    [RelayCommand]
    void CloseTab(TimelineTabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab is null) return;
        int index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        if (SelectedTab == tab || SelectedTab is null)
            SelectedTimeline = Tabs.Count == 0 ? null : Tabs[Math.Clamp(index, 0, Tabs.Count - 1)].Timeline;
    }

    /// <summary>A timeline left the show (deleted, here or elsewhere): its tab closes. (Playback unloads it: see ShowPlayback.)</summary>
    void OnTimelineRemoved(ShowTimeline timeline)
    {
        if (Tabs.FirstOrDefault(t => t.Timeline == timeline) is { } tab) CloseTab(tab);
    }

    /// <summary>After saving (the " *" marks go) or a rename in the tree.</summary>
    public void RefreshTitles()
    {
        foreach (var tab in Tabs) tab.Refresh();
        Tree.RefreshTitles();
        OnPropertyChanged(nameof(TimelineName));
        OnPropertyChanged(nameof(InspectorTitle));
    }

    TimelineTabViewModel AddTab(ShowTimeline timeline)
    {
        var tab = new TimelineTabViewModel(timeline);
        Tabs.Add(tab);
        return tab;
    }

    // ---- selection (called by the canvas) ----

    /// <summary>Click on an event: select it alone, or with additive (Ctrl) toggle it in the selection.</summary>
    public void SelectEvent(Guid id, bool additive)
    {
        if (!additive) _selection.Clear();
        _selectedPoints.Clear();
        if (additive && _selection.Contains(id)) _selection.Remove(id);
        else _selection.Add(id);
        if (FindTrackOf(id) is { } trackIndex) SelectedTrack = Tracks[trackIndex];
        SelectionChanged();
    }

    public void ClearSelection()
    {
        _selection.Clear();
        _selectedPoints.Clear();
        SelectionChanged();
    }

    [RelayCommand]
    void SelectAll()
    {
        foreach (var e in AllEvents()) _selection.Add(e.Id);
        SelectionChanged();
    }

    // ---- edits from the canvas ----

    /// <summary>
    /// Moves every selected clip, and those linked to them, by delta (each snapped to the grid, unless the caller
    /// already snapped the drag to an edge; none goes before 0). Nothing moves if one of them is locked. One undo step.
    /// </summary>
    public void MoveSelection(TimeSpan delta, bool snapToGrid = true)
    {
        var moving = MovingWith(_selection);
        var events = AllEvents().Where(e => moving.Contains(e.Id)).ToList();
        if (events.Count == 0 || delta == TimeSpan.Zero) return;
        var earliest = events.Min(e => e.Start);
        if (earliest + delta < TimeSpan.Zero) delta = -earliest;
        var after = events.ToDictionary(e => e, e => snapToGrid ? SnapTime(e.Start + delta) : e.Start + delta);
        Edit(events.Count == 1 ? "Move clip" : $"Move {events.Count} clips", () => { foreach (var (e, t) in after) e.Start = t; }, roots: [.. events.Select(Only)]);
    }

    /// <summary>Drag of a clip's right edge: an audio clip's length, or a lighting clip's (scaling or cropping its envelopes).</summary>
    public void ResizeEvent(Guid id, TimeSpan length) => ResizeEvent(id, length, snapToGrid: true);

    /// <param name="snapToGrid">False when the drag already snapped the edge (to the playhead or another clip).</param>
    public void ResizeEvent(Guid id, TimeSpan length, bool snapToGrid)
    {
        TimeSpan Snapped(TimeSpan start, TimeSpan l) => snapToGrid ? SnapTime(start + l) - start : l;
        switch (FindEvent(id))
        {
            case { Locked: true }:
                return;
            case AudioEvent audio:
                length = Snapped(audio.Start, length < TimeSpan.Zero ? TimeSpan.Zero : length);
                if (audio.Length == length || length <= TimeSpan.Zero) return;
                Edit("Change audio length", () => audio.Length = length, roots: Only(audio));
                break;
            case LightingClip clip:
                ResizeClip(clip, clip.Start, Snapped(clip.Start, length));
                break;
        }
    }

    /// <summary>
    /// Drag of a clip's left edge to a new start (snapped), its end kept: a lighting clip's envelopes scale or are
    /// cropped; an audio clip is trimmed, starting later (or earlier) into its file.
    /// </summary>
    public void ResizeEventStart(Guid id, TimeSpan start, bool snapToGrid = true)
    {
        start = start < TimeSpan.Zero ? TimeSpan.Zero : start;
        if (snapToGrid) start = SnapTime(start);
        switch (FindEvent(id))
        {
            case { Locked: true }:
                return;
            case LightingClip clip:
                var end = clip.Start + clip.Length;
                if (start < end) ResizeClip(clip, start, end - start);
                break;
            case AudioEvent audio:
                var delta = start - audio.Start;
                if (audio.Offset + delta < TimeSpan.Zero) delta = -audio.Offset;   // can't start before the file does
                var visibleLength = LengthOf(audio);
                if (delta == TimeSpan.Zero || (visibleLength > TimeSpan.Zero && delta >= visibleLength)) return;
                var (newStart, newOffset) = (audio.Start + delta, audio.Offset + delta);
                TimeSpan? newLen = audio.Length is { } l ? l - delta : null;
                Edit("Trim audio start", () => (audio.Start, audio.Offset, audio.Length) = (newStart, newOffset, newLen), roots: Only(audio));
                break;
        }
    }

    /// <summary>Double-click on a lane: add an event of that track's kind there.</summary>
    public async Task AddEventAtAsync(int trackIndex, TimeSpan time)
    {
        if (trackIndex < 0 || trackIndex >= Tracks.Count) return;
        SelectedTrack = Tracks[trackIndex];
        await AddEventToSelectedTrackAsync(SnapTime(time));
    }

    public void SeekTo(TimeSpan time) => _playback.Seek(SnapTime(time < TimeSpan.Zero ? TimeSpan.Zero : time));

    // ---- commands ----

    /// <summary>Adds a clip of the selected track's kind at the playhead (lighting: a Level Control clip).</summary>
    [RelayCommand]
    Task AddEvent() => AddEventToSelectedTrackAsync(SnapTime(_playback.Position));

    async Task AddEventToSelectedTrackAsync(TimeSpan at)
    {
        if (SelectedTrack is not { } row) return;
        if (row.IsLighting)
        {
            AddClipAt(row, at);
            return;
        }
        if (row.Kind == TrackKind.Event)
        {
            AddCommandEventAt(row, at);
            return;
        }
        if (await NewAudioEventAsync(at) is not { } e) return;
        var track = row.Track;
        Edit($"Add {Describe(e)}", () => track.Events.Add(e), roots: Only(track));
        _selection.Clear();
        _selection.Add(e.Id);
        SelectionChanged();
    }

    /// <summary>
    /// An event track's event at a time: runs a timeline. To start with, the first one in the tree this timeline
    /// doesn't run yet (so a second event doesn't quietly run the first one's timeline again), else the first other
    /// one; the properties panel picks another, or Stop. The label beside it says which.
    /// </summary>
    TimelineCommandEvent AddCommandEventAt(TrackRowViewModel row, TimeSpan at)
    {
        var runs = AllEvents().OfType<TimelineCommandEvent>().Select(e => e.TimelineId).ToHashSet();
        var others = _session.Project.Timelines.Where(t => t != SelectedTimeline).OrderBy(t => t.TreePath, StringComparer.OrdinalIgnoreCase).ToList();
        var target = others.FirstOrDefault(t => !runs.Contains(t.Id)) ?? others.FirstOrDefault();
        var e = new TimelineCommandEvent { Start = at, Command = TimelineCommand.Run, TimelineId = target?.Id ?? Guid.Empty };
        var track = row.Track;
        Edit("Add Run timeline event", () => track.Events.Add(e), roots: Only(track));
        _selection.Clear();
        _selection.Add(e.Id);
        SelectionChanged();
        return e;
    }

    /// <summary>
    /// A timeline dragged from the tree onto the lanes (as in VenueMagic): a Run timeline event for it at the time, on
    /// the event track it was dropped on; dropped on another kind of track, on this timeline's first event track, which
    /// is made if there isn't one. One undo step. Nothing for the open timeline itself (it would run itself).
    /// </summary>
    public TimelineCommandEvent? DropTimeline(ShowTimeline target, TrackRowViewModel? row, TimeSpan at)
    {
        if (SelectedTimeline is not { } timeline || target == timeline) return null;
        var existing = row is { Kind: TrackKind.Event } ? row.Track : timeline.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Event);
        var track = existing ?? new TimelineTrack { Kind = TrackKind.Event, Name = "Events 1" };
        var e = new TimelineCommandEvent { Start = SnapTime(at < TimeSpan.Zero ? TimeSpan.Zero : at), Command = TimelineCommand.Run, TimelineId = target.Id };
        Edit($"Run {target.Name} here", () =>
        {
            if (existing is null) timeline.Tracks.Add(track);
            track.Events.Add(e);
        }, roots: existing is null ? [Only(timeline)] : [Only(track)]);
        SelectedTrack = Tracks.FirstOrDefault(t => t.Track == track);
        _selection.Clear();
        _selection.Add(e.Id);
        SelectionChanged();
        return e;
    }

    /// <summary>A timeline's place in the tree ("Rooms/Lobby"), or null if it isn't in the show.</summary>
    public string? TimelinePath(Guid id) => _session.Project.Timelines.FirstOrDefault(t => t.Id == id)?.TreePath;

    async Task<AudioEvent?> NewAudioEventAsync(TimeSpan at)
    {
        var file = await _pickAudioFile();
        if (file is null) return null;
        return new AudioEvent { Start = at, File = file };
    }

    /// <summary>Deletes the selected clips (except locked ones), or the selected handles.</summary>
    [RelayCommand]
    void Delete()
    {
        if (_selectedPoints.Count > 0)
        {
            DeleteSelectedPoints();
            return;
        }
        var removals = SelectedEvents().Where(e => !e.Locked).Select(e => (Track: TrackContaining(e)!, Event: e)).ToList();
        if (removals.Count == 0) return;
        // A lighting track's starting levels (for channels that start at their first clip) are the first clip's start
        // handles: deleting that clip puts them back to 0, so they don't carry over unseen into whatever comes first next.
        var removed = removals.Select(r => r.Event).ToHashSet();
        var resets = removals.Select(r => r.Track).Distinct()
            .Where(t => TrackLevels.PlayingOrder(t).FirstOrDefault() is { } first && removed.Contains(first))
            .SelectMany(t => t.Channels.Where(c => c.Start != ChannelStart.Fixed && c.StartLevel != 0))
            .ToList();
        Edit(removals.Count == 1 ? $"Delete {Describe(removals[0].Event)}" : $"Delete {removals.Count} clips", () =>
        {
            foreach (var r in removals) r.Track.Events.Remove(r.Event);
            foreach (var c in resets) c.StartLevel = 0;
        }, roots: [.. removals.Select(r => r.Track).Distinct().Select(Only), .. resets.Select(Only)]);
        ClearSelection();
    }

    /// <summary>Copies of the selected events, placed right after the last of them, on the same tracks.</summary>
    [RelayCommand]
    void Duplicate()
    {
        var events = SelectedEvents().ToList();
        if (events.Count == 0) return;
        var span = events.Max(EndOf) - events.Min(e => e.Start);
        var offset = span > TimeSpan.Zero ? span : TimeSpan.FromSeconds(1);
        PasteCopies(events.Select(e => (TrackContaining(e)!, e)).ToList(), e => e.Start + offset, "Duplicate");
    }

    [RelayCommand]
    void Copy()
    {
        _clipboard = SelectedEvents().Select(e => (Tracks.IndexOf(Tracks.First(t => t.Track.Events.Contains(e))), e.Clone())).ToList();
        OnPropertyChanged(nameof(CanPaste));
    }

    /// <summary>Pastes the copied events at the playhead, keeping their spacing; onto their own tracks when the kind matches.</summary>
    [RelayCommand]
    void Paste() => PasteAt(_playback.Position);

    public bool CanPaste => _clipboard.Count > 0;

    /// <summary>Pastes the copied events starting at a time (the right-click menu's "Paste here").</summary>
    public void PasteAt(TimeSpan time)
    {
        if (_clipboard.Count == 0 || Tracks.Count == 0) return;
        var earliest = _clipboard.Min(c => c.Event.Start);
        var at = SnapTime(time < TimeSpan.Zero ? TimeSpan.Zero : time);
        var targets = _clipboard.Select(c =>
        {
            var kind = KindOf(c.Event);
            var track = c.Track < Tracks.Count && Tracks[c.Track].Kind == kind ? Tracks[c.Track].Track
                      : SelectedTrack?.Kind == kind ? SelectedTrack.Track
                      : Tracks.FirstOrDefault(t => t.Kind == kind)?.Track;
            return (Track: track, c.Event);
        }).Where(t => t.Track is not null).Select(t => (t.Track!, t.Event)).ToList();
        PasteCopies(targets, e => at + (e.Start - earliest), "Paste");
    }

    void PasteCopies(List<(TimelineTrack Track, TimelineEvent Source)> sources, Func<TimelineEvent, TimeSpan> startOf, string verb)
    {
        var copies = sources.Select(s =>
        {
            var copy = s.Source.Clone();
            copy.Start = startOf(s.Source);
            return (s.Track, Copy: copy);
        }).ToList();
        if (copies.Count == 0) return;
        Edit(copies.Count == 1 ? $"{verb} {Describe(copies[0].Copy)}" : $"{verb} {copies.Count} clips", () =>
        {
            foreach (var c in copies) c.Track.Events.Add(c.Copy);
        }, roots: [.. copies.Select(c => c.Track).Distinct().Select(Only)]);
        _selection.Clear();
        foreach (var c in copies) _selection.Add(c.Copy.Id);
        SelectionChanged();
    }

    [RelayCommand]
    void Split() => SplitAtPlayhead();

    [RelayCommand]
    void Lock() => ToggleLock();

    [RelayCommand]
    void LinkClips() => Link();

    [RelayCommand]
    void UnlinkClips() => Unlink();

    [RelayCommand]
    void Undo() => _history.UndoLatest(SelectedTimeline?.Id);

    [RelayCommand]
    void Redo() => _history.RedoLatest(SelectedTimeline?.Id);

    [RelayCommand]
    void ZoomIn() => PixelsPerSecond = Math.Min(MaxZoom, PixelsPerSecond * 1.5);

    [RelayCommand]
    void ZoomOut() => PixelsPerSecond = Math.Max(MinZoom, PixelsPerSecond / 1.5);

    /// <summary>Fits the whole timeline into the given width (the view passes its visible width).</summary>
    public void ZoomToFit(double width)
    {
        double seconds = Math.Max(1, ContentLength().TotalSeconds * 1.05);
        PixelsPerSecond = Math.Clamp(width / seconds, MinZoom, MaxZoom);
    }

    [RelayCommand]
    void AddTrack(TrackKind kind)
    {
        if (SelectedTimeline is not { } timeline) return;
        int count = timeline.Tracks.Count(t => t.Kind == kind) + 1;
        var track = new TimelineTrack { Kind = kind, Name = kind switch { TrackKind.Lighting => $"Lighting {count}", TrackKind.Event => $"Events {count}", _ => $"Audio {count}" } };
        Edit("Add track", () => timeline.Tracks.Add(track), roots: Only(timeline));
        SelectedTrack = Tracks.FirstOrDefault(t => t.Track == track);
        // A lighting track does nothing until it has fixtures: ask which, straight away (there's nothing to pick from
        // in a show with none yet; the track says how to add them later).
        if (kind == TrackKind.Lighting && SelectedTrack is { } row && _session.Project.Fixtures.Count > 0) EditChannels(row);
    }

    [RelayCommand]
    void RemoveTrack()
    {
        if (SelectedTrack is { } row) RemoveTrack(row);
    }

    /// <summary>Removes a track (undoable), e.g. from its header's right-click menu.</summary>
    public void RemoveTrack(TrackRowViewModel row)
    {
        if (SelectedTimeline is not { } timeline) return;
        var track = row.Track;
        Edit($"Remove track '{track.Name}'", () => timeline.Tracks.Remove(track), roots: Only(timeline));
    }

    /// <summary>Track order decides ties: where two events start together on one channel, the lower track wins.</summary>
    [RelayCommand]
    void MoveTrackUp() => MoveTrack(-1);

    [RelayCommand]
    void MoveTrackDown() => MoveTrack(+1);

    void MoveTrack(int direction)
    {
        if (SelectedTrack is { } row) MoveTrack(row, direction);
    }

    /// <summary>An audio track's volume (0-1, multiplied into its clips'). Dragging the slider makes one undo step.</summary>
    public void SetTrackVolume(TimelineTrack track, double volume)
    {
        volume = Math.Round(Math.Clamp(volume, 0, 1), 2);
        if (track.Volume == volume) return;
        Edit("Change track volume", () => track.Volume = volume, (track.Id, "volume"), Only(track));
    }

    /// <summary>
    /// An audio track's output: one of the show's (null: Main), as VenueMagic's tracks pick a named audio output. Saved
    /// in the show; where the output plays is each computer's patch (Audio screen).
    /// </summary>
    public void SetTrackAudioOutput(TimelineTrack track, Guid? output)
    {
        if (track.AudioOutput == output) return;
        Edit("Change track output", () => track.AudioOutput = output, roots: Only(track));
    }

    public void SetTrackAudioSide(TimelineTrack track, AudioSide side)
    {
        if (track.AudioSide == side) return;
        Edit("Change track side", () => track.AudioSide = side, roots: Only(track));
    }

    /// <summary>A short tone on the track's output, to check which speakers it is.</summary>
    public void TestTrackOutput(TrackRowViewModel row)
    {
        string name = row.SelectedOutput?.Label ?? AudioOutput.MainName;
        bool played = AudioDevices?.PlayTestSound(row.Track.AudioOutput, row.Track.AudioSide) ?? false;
        Notice?.Invoke(played ? $"Playing a test tone on {name}." : $"Couldn't play on {name}: it isn't connected (or is still opening).");
    }

    /// <summary>Moves a track up (-1) or down (+1), keeping it selected.</summary>
    public void MoveTrack(TrackRowViewModel row, int direction)
    {
        if (SelectedTimeline is not { } timeline) return;
        SelectedTrack = row;
        var track = row.Track;
        int from = timeline.Tracks.IndexOf(track), to = from + direction;
        if (to < 0 || to >= timeline.Tracks.Count) return;
        Edit("Move track", () =>
        {
            timeline.Tracks.RemoveAt(from);
            timeline.Tracks.Insert(to, track);
        }, roots: Only(timeline));
    }

    // ---- helpers ----

    /// <summary>
    /// After any change to the show (made here, or by another client): the show is unsaved, changed timelines' tabs
    /// and tree entries show it, and if the open timeline changed, everything showing it follows.
    /// </summary>
    void OnDocumentChanged(ShowChange change)
    {
        _markDirty();
        // A timeline that's gone (deleted, or its adding undone): its tab closes.
        foreach (var gone in Tabs.Select(t => t.Timeline).Where(t => !_session.Project.Timelines.Contains(t)).ToList()) OnTimelineRemoved(gone);
        foreach (var tab in Tabs) tab.Refresh();
        foreach (var timeline in _session.Project.Timelines.Where(t => change.Timelines.Contains(t.Id))) Tree.NodeOf(timeline)?.Refresh();
        if (change.Touches("audioOutputs")) foreach (var row in Tracks) row.RefreshOutputs();   // added, renamed or removed on the Audio screen
        if (SelectedTimeline is { } open && change.Timelines.Contains(open.Id)) OnEdited();
    }

    void OnEdited()
    {
        RebuildTracksIfChanged();
        foreach (var row in Tracks) row.Refresh();
        _selection.RemoveWhere(id => FindEvent(id) is null);
        var points = AllLanes().SelectMany(l => l.Points).ToHashSet();
        _selectedPoints.RemoveWhere(p => !points.Contains(p));
        SelectionChanged();
        Relayout();
        OnPropertyChanged(nameof(Loop));
        OnPropertyChanged(nameof(LengthSeconds));
        OnPropertyChanged(nameof(EndsWithLastClip));
        foreach (var name in PlaybackProperties) OnPropertyChanged(name);
        Revision++;
        TrackProperties?.Refresh();
        EnvelopeEditor?.Refresh();
        // (Playback compiles the changed timeline itself: see ShowPlayback.)
    }

    void SelectionChanged()
    {
        Selection = new HashSet<Guid>(_selection);
        if (_selection.Count > 0 || _selectedPoints.Count > 0) TrackProperties = null;   // the panel shows what was picked
        PointSelectionChanged();
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(CanLink));
        OnPropertyChanged(nameof(CanUnlink));
        EnvelopeEditorFollowSelection();
        var single = _selection.Count == 1 ? FindEvent(_selection.First()) : null;
        if (Properties?.Event != single)
            Properties = single is null ? null : new EventPropertiesViewModel(single, _session, _pickAudioFile, _playback, ResizeEvent, this);
        else
            Properties?.Refresh();
        ShowSelectedTrack();   // nothing picked: the highlighted track's properties
    }

    // True while the track rows are being replaced. The list is empty for a moment then, and the track list on screen
    // sets SelectedTrack to null: the panels mustn't follow that and close.
    bool _rebuildingTracks;

    void RebuildTracks()
    {
        var selectedTrack = SelectedTrack?.Track;
        _rebuildingTracks = true;
        try
        {
            Tracks.Clear();
            foreach (var track in SelectedTimeline?.Tracks ?? []) Tracks.Add(new TrackRowViewModel(track, this));
            SelectedTrack = Tracks.FirstOrDefault(t => t.Track == selectedTrack) ?? Tracks.FirstOrDefault();
        }
        finally
        {
            _rebuildingTracks = false;
        }
        PanelsFollowSelectedTrack();
        Relayout();
    }

    void RebuildTracksIfChanged()
    {
        var current = SelectedTimeline?.Tracks ?? [];
        if (!current.SequenceEqual(Tracks.Select(t => t.Track))) RebuildTracks();
    }

    public TimeSpan SnapTime(TimeSpan time)
    {
        var grid = Snap.Interval;
        if (grid <= TimeSpan.Zero) return time;
        return TimeSpan.FromTicks((long)Math.Round((double)time.Ticks / grid.Ticks) * grid.Ticks);
    }

    /// <summary>How long a clip lasts on screen: a lighting clip's length, audio length (or the file's).</summary>
    public TimeSpan LengthOf(TimelineEvent e) => e switch
    {
        LightingClip clip => clip.Length,
        AudioEvent audio => audio.Length ?? AudioFileLength(audio) - audio.Offset ?? TimeSpan.Zero,
        _ => TimeSpan.Zero,
    };

    public TimeSpan? AudioFileLength(AudioEvent audio) => string.IsNullOrWhiteSpace(audio.File)
        ? null
        : _playback.AudioLength(audio.File);

    public Waveform? WaveformOf(AudioEvent audio) => string.IsNullOrWhiteSpace(audio.File)
        ? null
        : _playback.AudioWaveform(audio.File);

    /// <summary>Whether a clip's sound file is still being read or opened (slow on a cloud or network drive).</summary>
    public bool IsAudioLoading(AudioEvent audio) => !string.IsNullOrWhiteSpace(audio.File) && _playback.IsAudioLoading(audio.File);

    public string? FixtureName(Guid id) => _session.Project.Fixtures.FirstOrDefault(f => f.Id == id)?.Name;

    TimeSpan EndOf(TimelineEvent e) => e.Start + LengthOf(e);

    TimeSpan ContentLength() => SelectedTimeline?.Length ?? AllEvents().Select(EndOf).DefaultIfEmpty(TimeSpan.FromSeconds(30)).Max();

    IEnumerable<TimelineEvent> AllEvents() => (SelectedTimeline?.Tracks ?? []).SelectMany(t => t.Events);

    IEnumerable<TimelineEvent> SelectedEvents() => AllEvents().Where(e => _selection.Contains(e.Id));

    TimelineEvent? FindEvent(Guid id) => AllEvents().FirstOrDefault(e => e.Id == id);

    TimelineTrack? TrackContaining(TimelineEvent e) => SelectedTimeline?.Tracks.FirstOrDefault(t => t.Events.Contains(e));

    int? FindTrackOf(Guid id)
    {
        for (int i = 0; i < Tracks.Count; i++) if (Tracks[i].Track.Events.Any(e => e.Id == id)) return i;
        return null;
    }

    static TrackKind KindOf(TimelineEvent e) => e switch { LightingClip => TrackKind.Lighting, TimelineCommandEvent => TrackKind.Event, _ => TrackKind.Audio };

    /// <summary>"clip", "sounds", or "items" for a mix.</summary>
    string SelectedKind(int count)
    {
        var kinds = SelectedEvents().Select(e => e switch { LightingClip => "clip", TimelineCommandEvent => "event", _ => "sound" }).Distinct().ToList();
        string kind = kinds.Count == 1 ? kinds[0] : "item";
        return count == 1 ? kind : kind + "s";
    }

    static string Describe(TimelineEvent e) => e switch
    {
        LightingClip { Effect: not null } clip => $"{clip.KindName} effect",
        LightingClip => "Level Control clip",
        TimelineCommandEvent { Command: var command } => $"{command} timeline event",
        _ => "audio clip",
    };
}

public sealed record SnapOption(string Label, TimeSpan Interval)
{
    public override string ToString() => Label;
}
