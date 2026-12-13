using GhostShow.Core.Model;
using GhostShow.Core.Timeline;

namespace GhostShow.App.ViewModels;

/// <summary>A device to patch an output to; Name null means "whatever the system's default is" (or, for an output, none).</summary>
public sealed record AudioDeviceChoice(string Label, string? Name)
{
    public override string ToString() => Label;
}

/// <summary>One of the show's outputs, for an audio track to play on; Output null is Main.</summary>
public sealed record AudioOutputChoice(string Label, Guid? Output)
{
    public override string ToString() => Label;

    /// <summary>
    /// An audio track's choices: Main, then the show's outputs; and the track's own output marked "(removed)" if it's
    /// been taken out of the show (it plays on Main; undo brings the output back).
    /// </summary>
    public static IReadOnlyList<AudioOutputChoice> For(IReadOnlyList<AudioOutput> outputs, Guid? current)
    {
        var choices = new List<AudioOutputChoice> { new(AudioOutput.MainName, null) };
        choices.AddRange(outputs.Select(o => new AudioOutputChoice(o.Name, o.Id)));
        if (current is { } id && !outputs.Any(o => o.Id == id)) choices.Add(new AudioOutputChoice("(removed: plays on Main)", id));
        return choices;
    }
}

/// <summary>
/// The show computer's sound cards, for the Audio screen's patch, and test tones on the show's outputs (the Audio screen
/// and audio tracks). On the show computer they're its own (<see cref="LocalAudioDevices"/>), refreshed when the screen
/// opens (so a USB interface plugged in since shows up); over the connection the show computer sends them when they change.
/// </summary>
/// <param name="testSound">Plays a short tone on one of the show's outputs (null: Main); false if its device isn't open.</param>
/// <param name="refresh">Looks again for devices; null where the show computer says when they change.</param>
public sealed class AudioDeviceList(Func<Guid?, AudioSide, bool> testSound, Func<Task>? refresh = null)
{
    public IReadOnlyList<string> Names { get; private set; } = [];

    /// <summary>Raised on the UI thread when <see cref="Names"/> changes.</summary>
    public event Action? Changed;

    public Task RefreshAsync() => refresh?.Invoke() ?? Task.CompletedTask;

    /// <summary>A short tone on one of the show's outputs (null: Main), on the show computer. False if its device isn't open.</summary>
    public bool PlayTestSound(Guid? output, AudioSide side = AudioSide.Stereo) => testSound(output, side);

    /// <summary>The devices there are now (on the UI thread).</summary>
    public void Update(IReadOnlyList<string> names)
    {
        if (names.SequenceEqual(Names)) return;
        Names = [.. names];
        Changed?.Invoke();
    }
}
