using GhostShow.Core.Inputs;
using GhostShow.Core.Storage;

namespace GhostShow.App;

/// <summary>
/// What only the show computer's own window does, beyond what any device does over its connection
/// (docs/plan-remote.md, step 7 part 3): its file dialogs and Home's recent shows, importing, the keyboard that fires
/// triggers, Remote Access, and this computer's settings for the window. The window reaches the server through its
/// connection and this, and nothing else. Everything here is called on the UI thread and raises its events there.
/// </summary>
public interface IThisComputer
{
    // ---- the open show's files ----

    /// <summary>The open show's name, where it's saved, whether it's saved, and the recent list.</summary>
    ShowFilesState Files { get; }

    /// <summary><see cref="Files"/> changed.</summary>
    event Action? FilesChanged;

    /// <summary>Another show was opened, or a new one started, by a device (the window does its own itself).</summary>
    event Action? ShowReplacedElsewhere;

    /// <summary>Something to say in the status bar: a show opened or saved, sounds copied in, Blackout asked by a device.</summary>
    event Action<string>? Notice;

    /// <summary>Something that went wrong: a show that couldn't open or save, settings that couldn't be saved.</summary>
    event Action<string>? Problem;

    /// <summary>A device asked to open a timeline: the window's editor shows it, so the transport works it.</summary>
    event Action<Guid>? OpenRequested;

    /// <summary>
    /// A new, empty show. The open show is saved first if it has a name; one never saved is lost, so the window asks
    /// first (as it does for <see cref="OpenAsync"/> and <see cref="ImportVenueMagicAsync"/>).
    /// </summary>
    Task NewAsync();

    /// <summary>Opens a show folder, or an older single-file show; false if it couldn't (said as a <see cref="Problem"/>).</summary>
    Task<bool> OpenAsync(string path);

    /// <summary>Saves where it's saved (only for a show that has a folder: see <see cref="ShowFilesState.NeedsFirstSave"/>).</summary>
    Task SaveAsync();

    /// <summary>Save to Folder: an empty folder as it is, anywhere else in a new folder named after the show.</summary>
    Task SaveAsAsync(string pickedFolder);

    /// <summary>Copies the sounds the show uses from outside its folder into it.</summary>
    Task CollectAudioAsync();

    /// <summary>Takes a show off the recent list.</summary>
    Task ForgetRecentAsync(string path);

    /// <summary>A new show from a VenueMagic project (its fixture types become custom types), unsaved until saved.</summary>
    Task<VenueMagicImport> ImportVenueMagicAsync(string path);

    // ---- the keyboard ----

    /// <summary>A key pressed or let go on the show computer: an input to the triggers, where a device's keys never are.</summary>
    void Key(InputEvent input);

    // ---- Remote Access ----

    RemoteAccessState RemoteAccess { get; }

    /// <summary><see cref="RemoteAccess"/> changed: switched on or off, a device paired, connected or gone.</summary>
    event Action? RemoteAccessChanged;

    /// <summary>On starts the web remote on this port; off stops it. Null, or why it couldn't start.</summary>
    Task<string?> SetRemoteAccessAsync(bool on, int port);

    void NewPin();
    void RemoveDevice(Guid device);
    void SetRole(Guid device, RemoteRole role);

    // ---- this computer's settings, for the window ----

    /// <summary>The side panels' widths, as last dragged here (a copy: <see cref="SavePanelsAsync"/> keeps a change).</summary>
    PanelWidths Panels { get; }

    Task SavePanelsAsync(PanelWidths panels);

    /// <summary>Whether this universe has a real adapter here (not the simulator), for the setup guide.</summary>
    bool HasAdapter(int universe);

    /// <summary>Whether GhostShow starts when this person logs in, with only its tray icon; null where it isn't offered.</summary>
    StartAtLogin? StartAtLogin { get; }
}

/// <summary>The open show's files, as the show computer has them.</summary>
/// <param name="Name">The show folder's name, or the old file's, or (never saved) the show's name.</param>
/// <param name="File">Where it's saved, in words.</param>
/// <param name="NeedsFirstSave">It has nowhere to save to yet: Save asks for a folder.</param>
/// <param name="Recent">Shows opened or saved here, most recent first, and whether each is still there.</param>
public sealed record ShowFilesState(string Name, string File, bool IsDirty, bool NeedsFirstSave, IReadOnlyList<(string Path, bool Exists)> Recent)
{
    public static readonly ShowFilesState Empty = new("", "Not saved yet", false, true, []);

    /// <summary>The shows folder, which Home lists as the library (empty: not known).</summary>
    public string ShowsFolder { get; init; } = "";
}

/// <summary>What importing a VenueMagic project did: null <see cref="Error"/> if it did, with what it made and what it couldn't convert.</summary>
public sealed record VenueMagicImport(string? Error, string Summary, IReadOnlyList<string> Notes);

/// <summary>Remote Access as it stands: whether devices can connect, how, and the devices paired.</summary>
/// <param name="Port">The port it's on, or will be on when switched on.</param>
/// <param name="Problem">Why it couldn't start, the last time it was switched on.</param>
/// <param name="Addresses">The addresses devices can use (none while off).</param>
/// <param name="ServesFullApp">The full app is served at /app/.</param>
/// <param name="ConnectedCount">Connections from devices (a device open in two tabs counts twice).</param>
public sealed record RemoteAccessState(bool IsOn, int Port, string? Problem, string Pin, IReadOnlyList<string> Addresses, bool ServesFullApp,
                                       IReadOnlyList<RemoteDeviceState> Devices, int ConnectedCount)
{
    public static readonly RemoteAccessState Off = new(false, RemoteSettings.DefaultPort, null, "", [], false, [], 0);
}

/// <summary>A paired device: its role, and where it's connected from (null: not connected).</summary>
public sealed record RemoteDeviceState(Guid Id, string Name, RemoteRole Role, DateTimeOffset? LastSeen, string? ConnectedFrom);
