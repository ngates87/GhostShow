using GhostShow.Core.Timeline;

namespace GhostShow.Core.Playback;

/// <summary>The editor's transport, as a device works it.</summary>
public enum TransportAction { Play, Pause, Stop, Restart, Seek }

/// <summary>
/// What a screen can ask the show computer to do. A device's requests are run on the show's thread (see IRemoteHost.InvokeAsync).
/// Each returns null when it's done, or why it couldn't be (shown on the device).
/// </summary>
public interface IShowControl
{
    /// <summary>The timeline open in the editor (play, pause, stop, play from the start, or go to a position).</summary>
    string? Transport(TransportAction action, TimeSpan? position);

    /// <summary>
    /// Runs a timeline from its start, as a show button does: another copy if it's already running. how: loop and
    /// "Play one only" as a button says; null (a device's list of timelines): as if played on its own.
    /// </summary>
    string? Run(Guid timelineId, RunOptions? how = null);

    /// <summary>Every copy of a timeline playing in a loop finishes the pass it's on, then stops.</summary>
    string? EndLoop(Guid timelineId);

    /// <summary>Stops a timeline and every copy of it.</summary>
    string? StopTimeline(Guid timelineId);

    /// <summary>Stops one running timeline or copy (an entry of the status's running list).</summary>
    string? StopRunning(Guid runningId);

    string? StopAll();

    /// <summary>The desktop's Blackout: playback stops and every manual level goes to 0.</summary>
    string? Blackout();

    /// <summary>Presses a show button (runs its actions).</summary>
    string? PressButton(Guid buttonId);

    /// <summary>Opens a timeline in the editor: it becomes the one the transport works.</summary>
    string? Open(Guid timelineId);

    /// <summary>Saves the show where it's saved already (choosing a place is done on the show computer).</summary>
    Task<string?> SaveAsync();

    /// <summary>
    /// The shows a device can open, the library: the folders in the shows folder (<c>AppPaths.ShowsDirectory</c>),
    /// the most recently saved first.
    /// </summary>
    IReadOnlyList<SavedShow> SavedShows();

    /// <summary>
    /// Copies a show in the shows folder to a new one called <paramref name="copyName"/> (the open show's latest
    /// changes are saved first). The copy isn't opened.
    /// </summary>
    Task<string?> DuplicateShowAsync(string name, string copyName);

    /// <summary>
    /// Starts a new show. The show open now is saved first if it has a folder. If it has never been saved, this is
    /// refused unless <paramref name="discardUnsaved"/> says the person agreed to lose it.
    /// </summary>
    Task<string?> NewShowAsync(bool discardUnsaved);

    /// <summary>Opens a show from the shows folder by name. The show open now is treated as in <see cref="NewShowAsync"/>.</summary>
    Task<string?> OpenShowAsync(string name, bool discardUnsaved);

    /// <summary>
    /// Save As, in the shows folder: a show's first save names it and saves it there (after which it saves itself); a
    /// saved show is copied there under the name, and the copy opened.
    /// </summary>
    Task<string?> SaveShowAsAsync(string name);

    /// <summary>Renames the open show and its folder.</summary>
    Task<string?> RenameShowAsync(string name);

    /// <summary>
    /// A sound sent from a device (WAV or MP3), kept where the open show keeps its sounds, its audio folder, under a
    /// name not taken there; a show never saved has no folder yet, so its sounds wait elsewhere and its first save
    /// copies them in. What a clip stores to play it (relative to the show's folder, e.g. "audio/thunder.wav", or a
    /// path on the show computer: see AudioPaths), or why not.
    /// </summary>
    /// <param name="fileName">The file's name, as the device had it.</param>
    Task<(string? Error, string File)> ReceiveSoundAsync(Stream content, string fileName);

    /// <summary>
    /// A new show from a VenueMagic project sent from a device: a .vmp, or a .zip of its folder (with its timelines and
    /// sounds). Its fixture types become custom types, and it's unsaved until it's given a name. The show open now is
    /// treated as in <see cref="NewShowAsync"/>.
    /// </summary>
    /// <param name="fileName">The file's name, as the device had it.</param>
    Task<VenueMagicImport> ImportVenueMagicAsync(Stream content, string fileName, bool discardUnsaved);

    /// <summary>
    /// Writes a show as a zip file, its folder inside: the open one (null), saved first, or one in the library by name.
    /// The show's name, or why it couldn't.
    /// </summary>
    Task<(string? Error, string Name)> ZipShowAsync(string? name, string zipPath);

    /// <summary>Plays a short test tone on one of the show's audio outputs (null: Main), to check which speakers it is.</summary>
    string? TestSound(Guid? output, AudioSide side);
}

/// <summary>A show in the shows folder, as a device's library lists it.</summary>
/// <param name="Saved">When it was last saved (its show.json written), in UTC.</param>
/// <param name="IsOpen">It's the show open now.</param>
public sealed record SavedShow(string Name, DateTime Saved, bool IsOpen);

/// <summary>What importing a VenueMagic project did: null <see cref="Error"/> if it did, with what it made and what it couldn't convert.</summary>
public sealed record VenueMagicImport(string? Error, string Summary, IReadOnlyList<string> Notes);
