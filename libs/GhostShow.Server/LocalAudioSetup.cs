using GhostShow.Audio;
using GhostShow.Core.Engine;
using GhostShow.Core.Model;
using GhostShow.Core.Playback;
using GhostShow.Core.Storage;
using GhostShow.Core.Timeline;

namespace GhostShow.Server;

/// <summary>
/// The show computer's sound, for the Audio screen (here and on devices, see <see cref="IAudioSetup"/>): where each of
/// the show's outputs plays here (the patch, by output, in its settings), their trims, the master volume and the ASIO
/// driver, how they stand, and the show's sound files. Called on the show's thread.
/// </summary>
public sealed class LocalAudioSetup : IAudioSetup
{
    static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(600);

    readonly AudioService _audio;
    readonly ShowSession _session;
    readonly MachineSettings _settings;
    readonly Func<Task> _saveSettings;
    readonly Debouncer _save;
    readonly HashSet<object> _watching = [];

    public LocalAudioSetup(AudioService audio, ShowSession session, MachineSettings settings, Func<Task> saveSettings, IShowThread thread)
    {
        _audio = audio;
        _session = session;
        _settings = settings;
        _saveSettings = saveSettings;
        // Volume and trim drags change them many times a second: save once they settle.
        _save = new Debouncer(thread, SaveDelay, () => _ = _saveSettings());
        audio.StatusChanged += () => thread.Post(Refresh);
        // Outputs added, renamed or removed here, undone, or on another device: the patch follows.
        session.Document.Changed += change =>
        {
            if (!change.Touches("audioOutputs")) return;
            ApplyPatch();
            Refresh();
        };
        State = AudioSetupState.Empty with { MasterVolume = settings.Audio.MasterVolume };
        Reload();
    }

    public AudioSetupState State { get; private set; }

    public event Action? Changed;

    /// <summary>For the warnings: each output a track uses whose sound isn't going where it should.</summary>
    public IEnumerable<string> Warnings =>
        Rows(_audio.Status).Where(r => r.Missing && r.UsedBy.Length > 0).Select(r => $"Audio output '{r.Name}': {r.Status}. See Audio.");

    /// <summary>A device's Audio screen opened or closed: while one is, the state is kept up to date for it.</summary>
    public void SetWatching(object screen, bool watching)
    {
        if (watching) _watching.Add(screen);
        else _watching.Remove(screen);
        if (watching) Refresh();
    }

    /// <summary>A device shows the Audio screen (the show computer's own refreshes it while it's on screen).</summary>
    public bool IsWatched => _watching.Count > 0;

    /// <summary>A new or opened show: its outputs patched as this computer has them (an older show's devices carried over).</summary>
    public void Reload()
    {
        CarryOverDevices();
        ApplyPatch();
        Refresh();
    }

    /// <summary>
    /// An older show's tracks named their devices; each name is now one of its outputs (<see cref="LegacyAudioDevices"/>).
    /// One this computer has no patch for yet, still named after its device, is patched to that device, so the show plays
    /// as it did.
    /// </summary>
    void CarryOverDevices()
    {
        if (LegacyAudioDevices.CarryOver(_session.Project, _settings)) _ = _saveSettings();
    }

    /// <summary>Tells the sound where each of the show's outputs plays (cheap when nothing changed: once a second, and on changes).</summary>
    public void ApplyPatch()
    {
        var outputs = _session.Project.AudioOutputs.Select(o => o.Id).ToHashSet();
        _audio.UsePatch(_settings.Audio.Patches.Where(p => outputs.Contains(p.Output)), _settings.Audio.MainTrim, outputs);
    }

    public async Task<string?> PatchAsync(Guid output, string? destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) destination = null;
        if (output == Guid.Empty)
        {
            if (destination != _settings.Audio.DeviceName)
            {
                _settings.Audio = _settings.Audio with { DeviceName = destination };
                _ = _saveSettings();
            }
            Refresh();
            bool opened = await _audio.OpenAsync(destination);
            Refresh();
            return opened ? null : $"Couldn't open {destination ?? "the system default"}; it will be retried every few seconds.";
        }
        var old = _settings.Audio.PatchOf(output);
        double trim = old?.Trim ?? 1.0;
        var patch = destination is null && trim == 1.0 ? null : new AudioPatch(output, destination, trim);
        if (old != patch)
        {
            _settings.Audio = _settings.Audio.WithPatch(output, patch);
            _ = _saveSettings();
        }
        ApplyPatch();
        Refresh();
        return null;
    }

    public void SetTrim(Guid output, double trim)
    {
        trim = Math.Round(Math.Clamp(trim, 0, 1), 3);
        if (output == Guid.Empty)
        {
            if (trim == _settings.Audio.MainTrim) return;
            _settings.Audio = _settings.Audio with { MainTrim = trim };
        }
        else
        {
            var old = _settings.Audio.PatchOf(output);
            if ((old?.Trim ?? 1.0) == trim) return;
            _settings.Audio = _settings.Audio.WithPatch(output, new AudioPatch(output, old?.Destination, trim));
        }
        _save.Poke();
        ApplyPatch();
        Refresh();
    }

    public async Task<string?> ChooseAsioAsync(string? driver)
    {
        if (driver != _settings.Audio.AsioDriver)
        {
            _settings.Audio = _settings.Audio with { AsioDriver = driver };
            _ = _saveSettings();
        }
        Refresh();
        string? error = await _audio.UseAsioAsync(driver);
        Refresh();
        return error;
    }

    public void SetVolume(double volume)
    {
        volume = Math.Clamp(volume, 0, 1);
        _audio.MasterVolume = volume;
        if (volume == _settings.Audio.MasterVolume) return;
        _settings.Audio = _settings.Audio with { MasterVolume = volume };
        _save.Poke();
        Refresh();
    }

    public string? TestSound(Guid output) =>
        _audio.TestOutput(output == Guid.Empty ? null : output) ? null : $"{NameOf(output)} isn't connected.";

    string NameOf(Guid output) =>
        output == Guid.Empty ? AudioOutput.MainName : _session.Project.AudioOutputs.FirstOrDefault(o => o.Id == output)?.Name ?? "That output";

    /// <summary>When the screen opens, then once a second while it's on screen here or on a device.</summary>
    public void Refresh()
    {
        var status = _audio.Status;
        var state = new AudioSetupState(_settings.Audio.MasterVolume,
            status.State switch
            {
                AudioDeviceState.Open => $"Open: {status.DeviceName} · {status.Playing} playing",
                AudioDeviceState.Failed => "Not available (retrying every few seconds)",
                _ => "Closed",
            },
            status.State != AudioDeviceState.Open, status.LastError, Rows(status), Sounds())
        {
            AsioDriver = _settings.Audio.AsioDriver,
            AsioDrivers = _audio.InstalledAsioDrivers(),
            AsioStatus = status.Asio switch
            {
                null => "",
                { Open: true, Description: var description } => $"Open: {description}",
                { Error: { } error } => $"Not available: {error} (tried again every few seconds)",
                _ => "Opening…",
            },
            AsioFaulted = status.Asio is { Open: false, Error: not null },
            AsioChannels = status.Asio?.Channels ?? [],
        };
        if (state.SameAs(State)) return;
        State = state;
        Changed?.Invoke();
    }

    /// <summary>The patch panel: Main, then each of the show's outputs, with the tracks on it and how it stands.</summary>
    List<OutputPatchState> Rows(AudioStatus status)
    {
        var outputs = _session.Project.AudioOutputs.Select(o => o.Id).ToHashSet();
        var tracks = _session.Project.Timelines
            .SelectMany(t => t.Tracks.Where(track => track.Kind == TrackKind.Audio)
                .Select(track => (Output: track.AudioOutput is { } id && outputs.Contains(id) ? id : Guid.Empty, Track: $"{t.Name}: {track.Name}")))
            .ToLookup(x => x.Output, x => x.Track);
        string UsedBy(Guid output) => string.Join(", ", tracks[output]);

        string? main = _settings.Audio.DeviceName;
        var (mainStatus, mainMissing) = status.State switch
        {
            AudioDeviceState.Open when main is null || status.DeviceName == main => ($"Connected · {status.DeviceName}", false),
            AudioDeviceState.Open => ($"Not connected: plays on {status.DeviceName} meanwhile", true),
            AudioDeviceState.Failed => ("Not available (retrying every few seconds)", true),
            _ => ("Closed", false),
        };
        var rows = new List<OutputPatchState>
        {
            new(Guid.Empty, AudioOutput.MainName, main, _settings.Audio.MainTrim, UsedBy(Guid.Empty), mainStatus, mainMissing),
        };
        foreach (var output in _session.Project.AudioOutputs)
        {
            var patch = _settings.Audio.PatchOf(output.Id);
            string? destination = string.IsNullOrWhiteSpace(patch?.Destination) ? null : patch!.Destination;
            var routed = destination is null ? null : status.Outputs.FirstOrDefault(o => o.Name == destination);
            var (text, missing) = destination switch
            {
                null => ("Not patched: plays on Main", true),
                _ when destination == main || (status.State == AudioDeviceState.Open && destination == status.DeviceName) => ("Connected (Main's device)", false),
                _ when routed is { Open: true } => ($"Connected · {routed.Playing} playing", false),
                _ => ("Not connected: plays on Main", true),
            };
            rows.Add(new OutputPatchState(output.Id, output.Name, destination, patch?.Trim ?? 1.0, UsedBy(output.Id), text, missing));
        }
        return rows;
    }

    /// <summary>Every audio event in every timeline, grouped by file.</summary>
    List<ShowSoundRow> Sounds() =>
    [
        .. _session.Project.Timelines
            .SelectMany(t => t.Tracks.SelectMany(track => track.Events.OfType<AudioEvent>()).Select(e => (Timeline: t.Name, Event: e)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Event.File))
            .GroupBy(x => x.Event.File)
            .Select(g =>
            {
                string path = AudioPaths.Resolve(g.Key, _session.ShowFolder);
                bool exists = File.Exists(path);
                var length = exists ? _audio.GetLength(path) : null;
                string used = string.Join(", ", g.Select(x => x.Timeline).Distinct()) + (g.Count() > 1 ? $" ({g.Count()} events)" : "");
                return new ShowSoundRow(g.Key, used, length is { } l ? PlaybackText.Format(l) : exists ? "…" : "",
                                        exists ? "Found" : $"Missing: {path}", !exists);
            }),
    ];
}
