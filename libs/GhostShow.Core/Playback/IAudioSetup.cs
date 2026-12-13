namespace GhostShow.Core.Playback;

/// <summary>
/// One row of the patch panel: one of the show's outputs (Main first), where it plays on the show computer, its trim,
/// the tracks that use it, and how it stands.
/// </summary>
/// <param name="Output">The show's output; <see cref="Guid.Empty"/> for Main.</param>
/// <param name="Name">"Main", "Lobby".</param>
/// <param name="Destination">Where it's patched: a sound card by name, or ASIO channels ("ASIO: driver 5+6"). Null: for
/// Main, the system's default; for another output, not patched (it plays on Main).</param>
/// <param name="Trim">Its level, 0 to 1.</param>
/// <param name="UsedBy">"Main: Thunder, Lobby: Music"; "" when no track uses it.</param>
/// <param name="Status">"Connected · 1 playing", "Not connected: plays on Main", "Not patched: plays on Main".</param>
/// <param name="Missing">Its sound isn't going where it should (a warning, if a track uses it).</param>
public sealed record OutputPatchState(Guid Output, string Name, string? Destination, double Trim, string UsedBy, string Status, bool Missing);

/// <summary>A sound file the show uses, and whether the show computer can play it.</summary>
/// <param name="Used">The timelines it's in: "Main, Lobby (3 events)".</param>
/// <param name="Length">"0:12.5", "…" while it's measured, or "" if it's missing.</param>
public sealed record ShowSoundRow(string File, string Used, string Length, string Status, bool Missing);

/// <summary>Everything the Audio screen shows about the show computer's sound.</summary>
/// <param name="MasterVolume">0 to 1.</param>
/// <param name="Status">Main's device: "Open: Speakers · 2 playing", "Not available (retrying every few seconds)".</param>
/// <param name="Outputs">The patch: Main, then the show's outputs in order.</param>
public sealed record AudioSetupState(double MasterVolume, string Status, bool IsFaulted, string? LastError,
                                     IReadOnlyList<OutputPatchState> Outputs, IReadOnlyList<ShowSoundRow> Sounds)
{
    public static readonly AudioSetupState Empty = new(1, "", false, null, [], []);

    /// <summary>The ASIO driver chosen in its settings (null: none): outputs can be patched to its channels.</summary>
    public string? AsioDriver { get; init; }

    /// <summary>The ASIO drivers installed on the show computer.</summary>
    public IReadOnlyList<string> AsioDrivers { get; init; } = [];

    /// <summary>"Open: 16 outputs · 48 kHz, 24-bit", "Opening…", "Not available: …"; "" when none is chosen.</summary>
    public string AsioStatus { get; init; } = "";

    public bool AsioFaulted { get; init; }

    /// <summary>While the ASIO driver is open: its output channels' names from channel 1 ("Analog 1"; "" if it doesn't say).</summary>
    public IReadOnlyList<string> AsioChannels { get; init; } = [];

    /// <summary>The same on screen? (A record's own comparison would only compare the lists by reference.)</summary>
    public bool SameAs(AudioSetupState other) =>
        this with { Outputs = other.Outputs, Sounds = other.Sounds, AsioDrivers = other.AsioDrivers, AsioChannels = other.AsioChannels } == other
        && Outputs.SequenceEqual(other.Outputs) && Sounds.SequenceEqual(other.Sounds)
        && AsioDrivers.SequenceEqual(other.AsioDrivers) && AsioChannels.SequenceEqual(other.AsioChannels);
}

/// <summary>
/// The show computer's sound, for the Audio screen: where each of the show's outputs plays there (the patch), their
/// trims, the master volume and the ASIO driver (its settings, not the show's), how they stand, and the show's sound
/// files there. The sound card is only on the show computer (<c>LocalAudioSetup</c>); a device's screen asks over the
/// connection (<c>RemoteAudioSetup</c>). The outputs themselves (their names) are the show's, edited like the rest of it.
/// </summary>
public interface IAudioSetup
{
    AudioSetupState State { get; }

    /// <summary><see cref="State"/> changed. On the show's thread on the show computer; on the UI thread on a device.</summary>
    event Action? Changed;

    /// <summary>
    /// Patches an output (<see cref="Guid.Empty"/>: Main) to a sound card or ASIO channels (see
    /// <see cref="OutputPatchState.Destination"/>), saved in the show computer's settings; null: Main to the system's
    /// default, another output to nowhere (it plays on Main). Returns why it couldn't, or null.
    /// </summary>
    Task<string?> PatchAsync(Guid output, string? destination);

    /// <summary>An output's level (<see cref="Guid.Empty"/>: Main), 0 to 1: at once, and saved once it settles.</summary>
    void SetTrim(Guid output, double trim);

    /// <summary>
    /// Uses this ASIO driver's channels (null: none), saved in its settings: one driver at a time. Returns why it couldn't
    /// be opened (it's tried again every few seconds), or null.
    /// </summary>
    Task<string?> ChooseAsioAsync(string? driver);

    /// <summary>The master volume for all show audio, 0 to 1: at once, and saved once it settles.</summary>
    void SetVolume(double volume);

    /// <summary>A short tone on an output (<see cref="Guid.Empty"/>: Main), at its trim. Returns why it couldn't, or null.</summary>
    string? TestSound(Guid output);
}
