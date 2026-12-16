using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GhostShow.Core.Editing;
using GhostShow.Core.Engine;
using GhostShow.Core.Model;
using GhostShow.Core.Playback;

namespace GhostShow.App.ViewModels;

/// <summary>
/// Where an output can be patched: a sound card by name, or an ASIO driver (its channels are then picked as left and
/// right). Destination null and no driver: Main's system default, or another output's "not patched".
/// </summary>
public sealed record DestinationChoice(string Label, string? Destination, string? AsioDriver = null)
{
    public override string ToString() => Label;
}

/// <summary>An ASIO channel (from 1) to patch an output's left or right to; null: none (the output is mono, on the left channel).</summary>
public sealed record AsioChannelChoice(string Label, int? Channel)
{
    public override string ToString() => Label;
}

/// <summary>
/// One row of the patch panel: one of the show's outputs (Main first), its name (the show's), and where it plays on the
/// show computer, its trim and how it stands (the show computer's).
/// </summary>
public sealed partial class AudioOutputRow : ObservableObject
{
    readonly AudioViewModel _screen;
    bool _updating;

    internal AudioOutputRow(AudioViewModel screen, AudioOutput? model)
    {
        _screen = screen;
        Model = model;
    }

    /// <summary>The show's output; null for Main.</summary>
    public AudioOutput? Model { get; }

    /// <summary>The output as the show computer knows it: <see cref="Guid.Empty"/> for Main.</summary>
    public Guid Output => Model?.Id ?? Guid.Empty;

    public bool IsMain => Model is null;

    /// <summary>What the show's tracks call it. Main's can't be changed.</summary>
    public string Name
    {
        get => Model?.Name ?? AudioOutput.MainName;
        set
        {
            if (Model is null || string.IsNullOrWhiteSpace(value) || value.Trim() == Model.Name) return;
            if (string.Equals(value.Trim(), AudioOutput.MainName, StringComparison.OrdinalIgnoreCase)) return;   // Main is Main
            _screen.Rename(Model, value.Trim());
        }
    }

    /// <summary>Where it's patched now (see <see cref="OutputPatchState.Destination"/>).</summary>
    public string? Destination { get; private set; }

    public ObservableCollection<DestinationChoice> Destinations { get; } = new();

    [ObservableProperty]
    public partial DestinationChoice? SelectedDestination { get; set; }

    /// <summary>It's patched to the chosen ASIO driver's channels: pick which.</summary>
    [ObservableProperty]
    public partial bool IsAsio { get; private set; }

    public ObservableCollection<AsioChannelChoice> LeftChannels { get; } = new();

    public ObservableCollection<AsioChannelChoice> RightChannels { get; } = new();

    [ObservableProperty]
    public partial AsioChannelChoice? SelectedLeft { get; set; }

    [ObservableProperty]
    public partial AsioChannelChoice? SelectedRight { get; set; }

    /// <summary>Its level, 0-100 %.</summary>
    [ObservableProperty]
    public partial double TrimPercent { get; set; } = 100;

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>A track uses it and its sound isn't going where it should.</summary>
    [ObservableProperty]
    public partial bool IsFaulted { get; private set; }

    /// <summary>The tracks on it: "Main: Thunder, Lobby: Music".</summary>
    [ObservableProperty]
    public partial string UsedBy { get; private set; } = "";

    /// <summary>"Used by Main: Thunder"; "No tracks use it yet".</summary>
    public string UsedByLabel => UsedBy.Length > 0 ? $"Used by {UsedBy}" : "No tracks use it yet";

    partial void OnUsedByChanged(string value) => OnPropertyChanged(nameof(UsedByLabel));

    internal void Refresh() => OnPropertyChanged(nameof(Name));

    /// <summary>How it stands on the show computer (null: not known yet), and what it can be patched to there.</summary>
    internal void Show(OutputPatchState? state, IReadOnlyList<string> devices, string? asioDriver, IReadOnlyList<string> asioChannels)
    {
        Destination = state?.Destination;
        Status = state?.Status ?? "";
        UsedBy = state?.UsedBy ?? "";
        IsFaulted = state is { Missing: true, UsedBy.Length: > 0 };

        bool onAsio = AsioDestination.TryParse(Destination, out string driver, out int left, out int? right) && driver == asioDriver;
        var choices = new List<DestinationChoice> { new(IsMain ? "System default" : "Not patched (plays on Main)", null) };
        choices.AddRange(devices.Select(d => new DestinationChoice(d, d)));
        if (asioDriver is not null) choices.Add(new DestinationChoice($"{AsioDestination.Prefix}{asioDriver} (pick channels)", null, asioDriver));
        if (Destination is { } patched && !onAsio && !devices.Contains(patched))
            choices.Add(new DestinationChoice(devices.Count == 0 ? patched : $"{patched} (not connected)", patched));

        var channels = new List<AsioChannelChoice>();
        if (onAsio)
        {
            int count = Math.Max(asioChannels.Count, Math.Max(left, right ?? 0));
            for (int c = 1; c <= count; c++)
            {
                string name = c <= asioChannels.Count ? asioChannels[c - 1] : "";
                channels.Add(new AsioChannelChoice(name.Length > 0 && name != c.ToString() ? $"{c}: {name}" : $"{c}", c));
            }
        }
        var rights = new List<AsioChannelChoice> { new("None (mono)", null) };
        rights.AddRange(channels);

        _updating = true;
        try
        {
            Replace(Destinations, choices);
            SelectedDestination = onAsio
                ? Destinations.First(d => d.AsioDriver == asioDriver)
                : Destinations.FirstOrDefault(d => d.AsioDriver is null && d.Destination == Destination) ?? Destinations[0];
            IsAsio = onAsio;
            Replace(LeftChannels, channels);
            Replace(RightChannels, onAsio ? rights : []);
            SelectedLeft = onAsio ? LeftChannels.FirstOrDefault(c => c.Channel == left) : null;
            SelectedRight = onAsio ? RightChannels.FirstOrDefault(c => c.Channel == right) : null;
            double trim = state?.Trim ?? 1;
            if (Math.Abs(TrimPercent / 100 - trim) > 0.001) TrimPercent = Math.Round(trim * 100);
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Only when they differ, so a dropdown isn't rebuilt (and closed) under the pointer once a second.</summary>
    static void Replace<T>(ObservableCollection<T> items, IReadOnlyList<T> with)
    {
        if (items.SequenceEqual(with)) return;
        items.Clear();
        foreach (var item in with) items.Add(item);
    }

    partial void OnSelectedDestinationChanged(DestinationChoice? value)
    {
        if (_updating || value is null) return;
        string? destination = value.AsioDriver is { } driver
            // Its channels as they were if it's on this driver already; otherwise the first pair, to change below.
            ? AsioDestination.TryParse(Destination, out string was, out _, out _) && was == driver
                ? Destination
                : AsioDestination.Format(driver, 1, _screen.AsioChannelCount == 1 ? null : 2)
            : value.Destination;
        if (destination != Destination) _screen.Patch(this, destination);
    }

    partial void OnSelectedLeftChanged(AsioChannelChoice? value) => PatchChannels();

    partial void OnSelectedRightChanged(AsioChannelChoice? value) => PatchChannels();

    void PatchChannels()
    {
        if (_updating || SelectedLeft?.Channel is not { } left || SelectedDestination?.AsioDriver is not { } driver) return;
        int? right = SelectedRight?.Channel;
        string destination = AsioDestination.Format(driver, left, right == left ? null : right);   // the same twice is mono
        if (destination != Destination) _screen.Patch(this, destination);
    }

    partial void OnTrimPercentChanged(double value)
    {
        if (!_updating) _screen.SetTrim(this, Math.Clamp(value, 0, 100) / 100);
    }

    [RelayCommand]
    void Test() => _screen.Test(this);

    [RelayCommand]
    void Remove() => _screen.Remove(this);
}

/// <summary>
/// The Audio screen, a patch panel: the show's audio outputs (Main, and any added here, which tracks pick by name), and
/// where each plays on the show computer: a sound card, or channels of its ASIO driver, with a trim. The outputs are the
/// show's, edited like the rest of it; the patch, the trims, the master volume and the ASIO driver are the show computer's
/// settings, not the show's (like DMX adapters), so a show moved to another computer is patched there once and every
/// track follows. Also test tones, and the sound files the show uses. The sound is the show computer's
/// (<see cref="IAudioSetup"/>), on its screen and a device's alike.
/// </summary>
public sealed partial class AudioViewModel : ObservableObject
{
    readonly ShowSession _session;
    readonly IAudioSetup _setup;
    readonly AudioDeviceList _deviceList;
    bool _updating;

    public AudioViewModel(ShowSession session, IAudioSetup setup, AudioDeviceList deviceList)
    {
        _session = session;
        _setup = setup;
        _deviceList = deviceList;
        setup.Changed += ShowSetup;
        deviceList.Changed += ShowOutputs;
        // Outputs added, renamed or removed here, undone, or on another device: the rows follow.
        session.Document.Changed += change =>
        {
            if (change.Touches("audioOutputs")) Sync();
        };
        Sync();
        ShowSetup();
    }

    /// <summary>The patch: Main, then the show's outputs in order.</summary>
    public ObservableCollection<AudioOutputRow> Outputs { get; } = new();

    /// <summary>"Off", then the ASIO drivers installed on the show computer.</summary>
    public ObservableCollection<AudioDeviceChoice> AsioDrivers { get; } = new();

    [ObservableProperty]
    public partial AudioDeviceChoice? SelectedAsioDriver { get; set; }

    /// <summary>"Open: 16 outputs · 48 kHz, 24-bit"; "" when none is chosen.</summary>
    [ObservableProperty]
    public partial string AsioStatus { get; private set; } = "";

    [ObservableProperty]
    public partial bool AsioFaulted { get; private set; }

    /// <summary>No ASIO driver is installed (and none chosen): the screen says so instead of offering a list of one.</summary>
    [ObservableProperty]
    public partial bool NoAsioDrivers { get; private set; } = true;

    /// <summary>The open ASIO driver's output channels (0 while it isn't open).</summary>
    internal int AsioChannelCount => _setup.State.AsioChannels.Count;

    public ObservableCollection<ShowSoundRow> Sounds { get; } = new();

    /// <summary>Master volume for all show audio, 0-100 %.</summary>
    [ObservableProperty]
    public partial double VolumePercent { get; set; }

    [ObservableProperty]
    public partial string StatusLabel { get; private set; } = "Opening…";

    [ObservableProperty]
    public partial bool IsFaulted { get; private set; }

    [ObservableProperty]
    public partial string? LastError { get; private set; }

    [ObservableProperty]
    public partial string? Message { get; private set; }

    // ---- the show's outputs ----

    /// <summary>Matches the rows to the show's outputs, keeping rows that stay (a name being typed isn't lost).</summary>
    void Sync()
    {
        var model = _session.Project.AudioOutputs;
        if (Outputs.Count == 0) Outputs.Add(new AudioOutputRow(this, null));   // Main
        for (int i = 0; i < model.Count; i++)
        {
            if (i + 1 < Outputs.Count && Outputs[i + 1].Model == model[i]) continue;
            int existing = -1;
            for (int j = i + 2; j < Outputs.Count && existing < 0; j++)
                if (Outputs[j].Model == model[i]) existing = j;
            if (existing >= 0) Outputs.Move(existing, i + 1);
            else Outputs.Insert(i + 1, new AudioOutputRow(this, model[i]));
        }
        while (Outputs.Count > model.Count + 1) Outputs.RemoveAt(Outputs.Count - 1);
        foreach (var row in Outputs) row.Refresh();
        ShowOutputs();
    }

    /// <summary>Adds an output to the show ("Output 2"), not patched yet: it plays on Main until it is.</summary>
    [RelayCommand]
    void AddOutput()
    {
        var output = new AudioOutput { Name = UniqueName() };
        _session.Document.Record("Add output", () => _session.Project.AudioOutputs.Add(output), [ShowDocument.Shallow(_session.Project)]);
        Message = $"Added {output.Name}: pick where it plays, then pick it as the Output of audio tracks (the gear on the track).";
    }

    string UniqueName()
    {
        var taken = _session.Project.AudioOutputs.Select(o => o.Name).Append(AudioOutput.MainName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int n = _session.Project.AudioOutputs.Count + 1; ; n++)
            if (!taken.Contains($"Output {n}")) return $"Output {n}";
    }

    /// <summary>Takes it out of the show (undo puts it back). Tracks on it keep it, and play on Main meanwhile.</summary>
    internal void Remove(AudioOutputRow row)
    {
        if (row.Model is not { } output) return;
        _session.Document.Record("Remove output", () => _session.Project.AudioOutputs.Remove(output), [ShowDocument.Shallow(_session.Project)]);
        Message = row.UsedBy.Length > 0 ? $"Removed {output.Name}: its tracks play on Main (Undo puts it back)." : $"Removed {output.Name}.";
    }

    /// <summary>Typing merges into one undo step.</summary>
    internal void Rename(AudioOutput output, string name) =>
        _session.Document.Record("Rename output", () => output.Name = name, [ShowDocument.Shallow(output)], (output.Id, "name"));

    // ---- the show computer's patch ----

    internal void Patch(AudioOutputRow row, string? destination)
    {
        Message = null;
        _ = PatchAsync(row, destination);
    }

    /// <summary>Why it couldn't, if it said; otherwise its status says how it went.</summary>
    async Task PatchAsync(AudioOutputRow row, string? destination) => Message = await _setup.PatchAsync(row.Output, destination);

    internal void SetTrim(AudioOutputRow row, double trim) => _setup.SetTrim(row.Output, trim);

    internal void Test(AudioOutputRow row) =>
        Message = _setup.TestSound(row.Output) ?? $"Playing a test tone on {row.Name} (A440, half a second).";

    partial void OnSelectedAsioDriverChanged(AudioDeviceChoice? value)
    {
        if (_updating || value is null || value.Name == _setup.State.AsioDriver) return;
        Message = value.Name is null ? "Closing the ASIO driver…" : $"Opening {value.Name}…";
        _ = ChooseAsioAsync(value);
    }

    /// <summary>Why it couldn't open, if it said; otherwise its Status line says how it went (a device isn't waited for).</summary>
    async Task ChooseAsioAsync(AudioDeviceChoice choice) => Message = await _setup.ChooseAsioAsync(choice.Name);

    partial void OnVolumePercentChanged(double value)
    {
        if (!_updating) _setup.SetVolume(Math.Clamp(value, 0, 100) / 100);
    }

    /// <summary>Lists the sound cards again (e.g. after plugging in a USB interface).</summary>
    [RelayCommand]
    Task RefreshDevices() => _deviceList.RefreshAsync();

    /// <summary>Each output as the show computer has it.</summary>
    void ShowOutputs()
    {
        var state = _setup.State;
        foreach (var row in Outputs)
            row.Show(state.Outputs.FirstOrDefault(o => o.Output == row.Output), _deviceList.Names, state.AsioDriver, state.AsioChannels);
    }

    /// <summary>The ASIO choices: off, every installed driver, and the chosen one marked "not installed" if it isn't.</summary>
    void ShowAsio(AudioSetupState state)
    {
        AsioStatus = state.AsioStatus;
        AsioFaulted = state.AsioFaulted;
        NoAsioDrivers = state.AsioDrivers.Count == 0 && state.AsioDriver is null;
        var choices = new List<AudioDeviceChoice> { new("Off", null) };
        choices.AddRange(state.AsioDrivers.Select(d => new AudioDeviceChoice(d, d)));
        if (state.AsioDriver is { } chosen && !state.AsioDrivers.Contains(chosen))
            choices.Add(new AudioDeviceChoice($"{chosen} (not installed)", chosen));
        _updating = true;
        try
        {
            if (!choices.SequenceEqual(AsioDrivers))
            {
                AsioDrivers.Clear();
                foreach (var choice in choices) AsioDrivers.Add(choice);
            }
            SelectedAsioDriver = AsioDrivers.FirstOrDefault(d => d.Name == state.AsioDriver) ?? AsioDrivers[0];
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>How the show computer's sound stands now.</summary>
    void ShowSetup()
    {
        var state = _setup.State;
        StatusLabel = state.Status.Length > 0 ? state.Status : "Opening…";
        IsFaulted = state.IsFaulted;
        LastError = state.LastError;
        _updating = true;
        try
        {
            if (Math.Abs(VolumePercent / 100 - state.MasterVolume) > 0.001) VolumePercent = Math.Round(state.MasterVolume * 100);
        }
        finally
        {
            _updating = false;
        }
        ShowAsio(state);
        ShowOutputs();
        if (!state.Sounds.SequenceEqual(Sounds))
        {
            Sounds.Clear();
            foreach (var sound in state.Sounds) Sounds.Add(sound);
        }
    }
}
