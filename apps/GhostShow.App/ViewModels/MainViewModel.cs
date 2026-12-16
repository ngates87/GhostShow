using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using GhostShow.App.Client;
using GhostShow.Core.Engine;
using GhostShow.Core.Storage;
using Microsoft.Extensions.Logging;

namespace GhostShow.App.ViewModels;

/// <summary>
/// The show computer's main view: the shared frame over the window's own connection to the server, as a device's
/// (<see cref="ConnectedShellViewModel"/>), plus what only the show computer's window does, through
/// <see cref="IThisComputer"/>: its file dialogs, recent shows, the setup guide, Remote Access, its keys firing triggers. It
/// has no other way to the server (docs/plan-remote.md, step 7 part 3). Its screens refresh 30 times a second on the
/// UI thread, independent of DMX output timing.
/// </summary>
public sealed partial class MainViewModel : ConnectedShellViewModel
{
    static readonly FilePickerFileType OldShowFiles = new("GhostShow single-file show (older versions)") { Patterns = ["*.json"] };
    static readonly FilePickerFileType AudioFiles = new("Audio (WAV, MP3)") { Patterns = ["*.wav", "*.mp3", "*.WAV", "*.MP3"] };
    static readonly FilePickerFileType VenueMagicProjects = new("VenueMagic project") { Patterns = ["*.vmp", "*.vmp.bak"] };
    static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(33);

    readonly IThisComputer _thisComputer;
    readonly IStorageProvider _storage;
    readonly ILogger _logger;
    readonly DispatcherTimer _tick;
    readonly UnsavedChangesGuard _unsavedChanges;
    CancellationTokenSource? _connected;
    long _ticks;

    internal MainViewModel(RemoteShow connection, IThisComputer thisComputer, IStorageProvider storage, ISaveChangesPrompt savePrompt, ILogger logger)
        : base(connection, connection.Services with { Triggers = new WindowTriggers(connection.Triggers, thisComputer) })
    {
        _thisComputer = thisComputer;
        _storage = storage;
        _logger = logger;

        BottomWorkspace = new BottomWorkspaceViewModel(Playback, Inputs.Monitor, Lighting, Diagnostics, thisComputer.Panels, offersPlaying: false);
        Remote = new RemoteViewModel(thisComputer);
        _ = AudioDevices.RefreshAsync();
        Guide = new SetupGuideViewModel(Session, thisComputer.HasAdapter, page => CurrentPage = page, () =>
        {
            CurrentPage = Page.Timeline;
            if (Timeline.Tracks.FirstOrDefault(t => t.IsLighting) is { } lighting) Timeline.EditChannels(lighting);
        });

        thisComputer.FilesChanged += () =>
        {
            IsDirty = thisComputer.Files.IsDirty;
            RefreshRecentShows();
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(ShowFile));
        };
        thisComputer.Notice += message => StatusMessage = message;
        thisComputer.Problem += ReportError;
        // A device opened another show, or started a new one: the screens follow it (its copy arrives over the connection).
        thisComputer.ShowReplacedElsewhere += () =>
        {
            Guide.Reset();
            ShowEditor();
        };
        // A device opened a timeline: the editor shows it, and the transport works it.
        thisComputer.OpenRequested += id =>
        {
            if (Session.Project.Timelines.FirstOrDefault(t => t.Id == id) is not { } timeline) return;
            Timeline.OpenTimeline(timeline);
            Timeline.Tree.Reveal(timeline);
        };

        _unsavedChanges = new UnsavedChangesGuard(() => thisComputer.Files.IsDirty, () => ShowName, SaveShowAsync, savePrompt);
        _tick = new DispatcherTimer(TickInterval, DispatcherPriority.Background, (_, _) => Tick());
        FollowPanelWidths();
    }

    /// <summary>The whole show arrived over the connection: the screens follow it, and so does the setup guide.</summary>
    protected override void OnArrived(System.Text.Json.Nodes.JsonObject hello)
    {
        base.OnArrived(hello);
        Guide.Refresh();
    }

    /// <summary>Unsaved changes are this computer's own here (<see cref="IThisComputer.Files"/>), sooner than the status says.</summary>
    protected override void OnSaveState(bool unsaved) { }

    /// <summary>Connects the window to the server: its screens show the show once it has arrived, and refresh from then on.</summary>
    public void Connect()
    {
        RefreshRecentShows();
        _connected = new CancellationTokenSource();
        _ = Connection.RunAsync(_connected.Token);
        _tick.Start();
    }

    /// <summary>The window is going: its connection closes.</summary>
    public void Disconnect()
    {
        _tick.Stop();
        _connected?.Cancel();
    }

    // ---- the side panels' widths: this computer's, as last dragged ----

    DispatcherTimer? _savePanels;

    /// <summary>Opens the panels at their saved widths, and saves a width a moment after it's been dragged.</summary>
    void FollowPanelWidths()
    {
        var panels = _thisComputer.Panels;
        Timeline.TreeWidth = panels.Timelines ?? TimelineEditorViewModel.UsualTreeWidth;
        Timeline.InspectorWidth = panels.Inspector ?? TimelineEditorViewModel.UsualInspectorWidth;
        BottomWorkspace.PanelHeight = panels.TimelineBottom ?? BottomWorkspaceViewModel.UsualHeight;
        BottomWorkspace.IsOpen = panels.TimelineBottomOpen ?? false;
        Buttons.PanelWidth = panels.Buttons ?? ButtonsViewModel.UsualWidth;
        // Not on every step of a drag: once it's let go (or paused).
        _savePanels = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) =>
        {
            _savePanels!.Stop();
            await _thisComputer.SavePanelsAsync(panels);
        });
        _savePanels.Stop();
        Timeline.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TimelineEditorViewModel.TreeWidth)) Note(() => panels.Timelines = Timeline.TreeWidth);
            else if (e.PropertyName == nameof(TimelineEditorViewModel.InspectorWidth)) Note(() => panels.Inspector = Timeline.InspectorWidth);
        };
        BottomWorkspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BottomWorkspaceViewModel.PanelHeight)) Note(() => panels.TimelineBottom = BottomWorkspace.PanelHeight);
            else if (e.PropertyName == nameof(BottomWorkspaceViewModel.IsOpen)) Note(() => panels.TimelineBottomOpen = BottomWorkspace.IsOpen);
            else if (e.PropertyName == nameof(BottomWorkspaceViewModel.SelectedPane)) Note(() => panels.TimelineSelectedPane = BottomWorkspace.SelectedPane?.Key);
        };
        BottomWorkspace.Panes.CollectionChanged += (_, _) => Note(() => panels.TimelinePanes = BottomWorkspace.Panes.Select(p => p.Key).ToList());
        Buttons.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ButtonsViewModel.PanelWidth)) Note(() => panels.Buttons = Buttons.PanelWidth);
        };

        void Note(Action change)
        {
            change();
            _savePanels.Stop();
            _savePanels.Start();
        }
    }

    protected override string ShowName => _thisComputer.Files.Name;

    /// <summary>Where the open show is saved, in words.</summary>
    public string ShowFile => _thisComputer.Files.File;

    /// <summary>
    /// Before the window closes, every time: says what's still live (closing stops it, see <paramref name="warning"/>)
    /// and offers to save unsaved changes. False means the user cancelled closing.
    /// </summary>
    public Task<bool> ConfirmCloseAsync(CloseWarning warning) => _unsavedChanges.ConfirmCloseAsync(warning);

    public RemoteViewModel Remote { get; }
    public SetupGuideViewModel Guide { get; }

    /// <summary>The show the screens work on: the window's copy of the server's, kept in step over its connection.</summary>
    internal ShowSession ScreenSession => Session;

    public override bool IsShowComputer => true;
    public override object? GuidePart => Guide;
    public override object? MenuBarPart => Remote;

    /// <summary>Something that went wrong where no screen did it: said in the status bar, and logged.</summary>
    public void ShowProblem(string message) => ReportError(message);

    // ---- Home's own part here: its folders, and shows opened from elsewhere ----

    protected override async Task OpenRecent(RecentShowRow? row)
    {
        if (row is null) return;
        if (!row.Exists)
        {
            ReportError($"{row.Path} isn't there any more. Use × to remove it from the list.");
            return;
        }
        if (!await _unsavedChanges.ConfirmAsync("opening another show")) return;
        await OpenPathAsync(row.Path);
    }

    protected override Task ForgetRecent(RecentShowRow? row) => row is null ? Task.CompletedTask : _thisComputer.ForgetRecentAsync(row.Path);

    void RefreshRecentShows()
    {
        var files = _thisComputer.Files;
        var rows = files.Recent.Select(r => new RecentShowRow(r.Path, Path.GetFileName(r.Path), Path.GetDirectoryName(r.Path) ?? "", r.Exists)).ToList();
        Fill(RecentShows, rows);
        // Home lists the library itself: the rest are shows kept elsewhere.
        Fill(RecentElsewhere, [.. rows.Where(row => !InFolder(row.Path, files.ShowsFolder))]);

        static void Fill(System.Collections.ObjectModel.ObservableCollection<RecentShowRow> list, List<RecentShowRow> rows)
        {
            if (rows.SequenceEqual(list)) return;
            list.Clear();
            foreach (var row in rows) list.Add(row);
        }
        static bool InFolder(string path, string folder) =>
            folder.Length > 0 && Path.GetDirectoryName(Path.GetFullPath(path)) is { } parent
            && string.Equals(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                             OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The usual question here: save (picking a folder for a new show), don't save, or cancel.</summary>
    protected override async Task<bool?> ReadyToLeaveAsync(string doing) => await _unsavedChanges.ConfirmAsync(doing) ? true : null;

    protected override void OnShowReplaced()
    {
        Guide.Reset();
        base.OnShowReplaced();
    }

    protected override void OnPageShown()
    {
        base.OnPageShown();
        Guide.OnTimeline = CurrentPage == Page.Timeline;
        Guide.Refresh();
        if (CurrentPage == Page.Audio) _ = Audio.RefreshDevicesCommand.ExecuteAsync(null);
        if (CurrentPage == Page.InputMonitor) Inputs.RefreshPortsCommand.Execute(null);   // a cable may have been plugged in
        Tick();
    }

    protected override async Task NewShowAsync()
    {
        if (!await _unsavedChanges.ConfirmAsync("starting a new show")) return;
        await _thisComputer.NewAsync();
        Guide.Reset();
        ShowEditor();
        StatusMessage = "New show. Save (Ctrl+S) picks its folder.";
    }

    /// <summary>What the last import couldn't convert (also in the log).</summary>
    public IReadOnlyList<string> ImportNotes { get; private set; } = [];

    /// <summary>
    /// File → Import VenueMagic project: a new show from a VenueMagic project's patch (its fixture types become custom
    /// types), with an empty timeline for each of its timelines. Unsaved until Save picks a folder.
    /// </summary>
    protected override async Task ImportVenueMagic()
    {
        if (!await _unsavedChanges.ConfirmAsync("importing a VenueMagic project")) return;
        var files = await _storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a VenueMagic project (.vmp)", FileTypeFilter = [VenueMagicProjects] });
        if (files is not [var file] || file.TryGetLocalPath() is not { } path) return;
        await ImportVenueMagicAsync(path);
    }

    public async Task ImportVenueMagicAsync(string path)
    {
        var import = await _thisComputer.ImportVenueMagicAsync(path);
        if (import.Error is { } error)
        {
            ReportError(error);
            return;
        }
        Guide.Reset();
        ShowEditor();
        StatusMessage = import.Summary;
        ImportNotes = import.Notes;
    }

    /// <summary>Closes the show (offering to save) and returns to Home.</summary>
    protected override async Task CloseShow()
    {
        if (!IsShowOpen || !await _unsavedChanges.ConfirmAsync("closing the show")) return;
        await _thisComputer.NewAsync();   // an empty show underneath, so the engine and outputs carry on (dark)
        IsShowOpen = false;
        StatusMessage = "";
    }

    /// <summary>Home's Open a show folder…, and File → Open Show Folder…: a show folder (one with a show.json) anywhere.</summary>
    protected override async Task OpenFolder()
    {
        if (!await _unsavedChanges.ConfirmAsync("opening another show")) return;
        var folders = await _storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open show folder" });
        if (folders is not [var folder] || folder.TryGetLocalPath() is not { } path) return;
        if (!ShowFolderStore.IsShowFolder(path))
        {
            ReportError($"{Path.GetFileName(path)} isn't a show folder (it has no {ShowFolderStore.ShowFileName}). " +
                        "To open a show from an older version, use Open ▾ → Older single-file show.");
            return;
        }
        await OpenPathAsync(path);
    }

    /// <summary>Opens a show saved by an older version as a single .json file. It's saved as a folder from then on.</summary>
    protected override async Task OpenOldShow()
    {
        if (!await _unsavedChanges.ConfirmAsync("opening another show")) return;
        var files = await _storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open older single-file show", FileTypeFilter = [OldShowFiles] });
        if (files is [var file] && file.TryGetLocalPath() is { } path) await OpenPathAsync(path);
    }

    async Task OpenPathAsync(string path)
    {
        if (!await _thisComputer.OpenAsync(path)) return;
        Guide.Reset();
        ShowEditor();
    }

    /// <summary>
    /// Copies the sounds the show uses from outside its folder into its "audio" folder (see <see cref="IThisComputer.CollectAudioAsync"/>).
    /// </summary>
    protected override Task CollectAudio() => _thisComputer.CollectAudioAsync();

    protected override async Task SaveShowAsync()
    {
        if (_thisComputer.Files.NeedsFirstSave) await SaveAs();
        else await _thisComputer.SaveAsync();
    }

    /// <summary>
    /// Saves the show as a folder. Pick where: an empty folder (e.g. one just made in the picker) is used as it is;
    /// anywhere else, a new folder named after the show is made inside it, so a show is never mixed into another
    /// folder's files.
    /// </summary>
    protected override async Task SaveAs()
    {
        var picked = await _storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Save show: choose a folder for it (an empty one, or a place to make it in)",
        });
        if (picked is not [var location] || location.TryGetLocalPath() is not { } path) return;
        await _thisComputer.SaveAsAsync(path);
    }

    /// <summary>Changes reach the server as edits, and it marks the show unsaved itself.</summary>
    protected override void MarkDirty() { }

    protected override async Task<string?> PickAudioFileAsync()
    {
        var files = await _storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a sound", FileTypeFilter = [AudioFiles] });
        return files is [var file] ? file.TryGetLocalPath() : null;
    }

    protected override void ReportError(string message)
    {
        base.ReportError(message);
        _logger.LogWarning("{Message}", message);
    }

    /// <summary>Screens refresh only while visible; the setup guide once a second.</summary>
    protected override void Tick()
    {
        base.Tick();
        if (++_ticks % 30 == 0) Guide.Refresh();
    }
}
