using GhostShow.Core.Dmx;

namespace GhostShow.Core.Timeline;

public enum TimelineIssueSeverity { Warning, Error }

/// <param name="EventId">The event the problem is about, or null for a timeline-wide problem.</param>
public sealed record TimelineIssue(TimelineIssueSeverity Severity, Guid? EventId, string Message)
{
    public override string ToString() => $"{Severity}: {Message}";
}

/// <summary>Which byte of a 16-bit fade a step plays (a tilt move's coarse and fine channels), or its own byte.</summary>
enum StepByte : byte { Whole, High, Low }

/// <summary>
/// One channel's part of a levels event, flattened. Times are TimeSpan ticks. A 16-bit fade (a tilt move) is played
/// as two steps, one for each byte of the same 16-bit value (WideFrom to WideTo), so the fine byte turns over smoothly
/// as the coarse one steps, rather than fading on its own.
/// </summary>
readonly record struct LevelStep(long Start, long Fade, int Slot, int Index, byte From, byte To,
                                 ushort WideFrom = 0, ushort WideTo = 0, StepByte Part = StepByte.Whole)
{
    public byte ValueAt(long t)
    {
        bool done = Fade <= 0 || t >= Start + Fade;
        double progress = done ? 1 : (double)(t - Start) / Fade;
        if (Part == StepByte.Whole) return done ? To : (byte)Math.Round(From + (To - From) * progress);
        var wide = (ushort)Math.Round(WideFrom + (WideTo - WideFrom) * progress);
        return Part == StepByte.High ? (byte)(wide >> 8) : (byte)(wide & 0xFF);
    }
}

/// <summary>An event track's command, flattened: at Time (ticks), run, stop or end the loop of another timeline.</summary>
/// <param name="Options">For Run: whether it loops, and whether it plays only if it isn't playing already.</param>
public sealed record TimelineCue(Guid EventId, long Time, Guid Timeline, TimelineCommand Command, RunOptions Options = default);

/// <param name="End">When the cue stops; null when it plays until the file ends on its own (length unknown).</param>
/// <param name="Output">The show's output it plays on (its track's); null for Main. Each computer patches it to its hardware.</param>
/// <param name="Side">The side of that output it plays on (its track's).</param>
public sealed record AudioCue(Guid EventId, string Name, string Path, long Start, long? End, long Offset,
                              double Volume, long FadeIn, long FadeOut, bool Loop, Guid? Output = null, AudioSide Side = AudioSide.Stereo)
{
    /// <summary>Whether two sounds come out of the same speakers (the same output). Stereo uses both sides.</summary>
    public bool SharesOutputWith(AudioCue other) =>
        Output == other.Output && (Side == AudioSide.Stereo || other.Side == AudioSide.Stereo || Side == other.Side);

    /// <summary>Volume at timeline position t from the event volume and its fade-in/out (evaluated from time, not stepped).</summary>
    public double VolumeAt(long t)
    {
        double gain = Volume;
        if (FadeIn > 0 && t < Start + FadeIn) gain *= Math.Clamp((double)(t - Start) / FadeIn, 0, 1);
        if (FadeOut > 0 && End is { } end && t > end - FadeOut) gain *= Math.Clamp((double)(end - t) / FadeOut, 0, 1);
        return gain;
    }

    public bool IsDueAt(long t) => t >= Start && (End is null || t < End);

    /// <summary>Where in the file playback should be at timeline position t (wrapping when looping).</summary>
    public long FileOffsetAt(long t, long? fileLength)
    {
        long played = Math.Max(0, t - Start);
        if (Loop && fileLength is { } length && length - Offset > 0) played %= length - Offset;
        return Offset + played;
    }
}

/// <summary>Levels the timeline wants at one moment: per universe, a value and whether the timeline controls it.</summary>
public sealed class LevelsFrame
{
    internal LevelsFrame(IReadOnlyList<int> universes)
    {
        Universes = universes;
        Values = universes.Select(_ => new byte[DmxUniverse.ChannelCount]).ToArray();
        Controlled = universes.Select(_ => new bool[DmxUniverse.ChannelCount]).ToArray();
    }

    public IReadOnlyList<int> Universes { get; }

    /// <summary>[universe slot][address - 1].</summary>
    public byte[][] Values { get; }

    /// <summary>[universe slot][address - 1]: true where some started event controls the channel.</summary>
    public bool[][] Controlled { get; }

    internal void Clear()
    {
        foreach (var values in Values) Array.Clear(values);
        foreach (var controlled in Controlled) Array.Clear(controlled);
    }
}

/// <summary>
/// A timeline flattened for playback: immutable, sorted, fixture references resolved to DMX addresses, disabled and
/// invalid events dropped. Built by <see cref="TimelineCompiler"/>; swapped into the player as a whole, so playback
/// always sees one consistent version even while the timeline is being edited.
/// </summary>
public sealed class CompiledTimeline
{
    readonly LevelStep[] _steps;   // sorted by Start, then track order, then event and level order

    internal CompiledTimeline(LevelStep[] steps, IReadOnlyList<int> universes, IReadOnlyList<AudioCue> audio,
                              long length, bool loop, IReadOnlyList<TimelineIssue> issues,
                              TimelinePlayback? playback = null, IReadOnlyList<TimelineCue>? cues = null, bool openEnded = false)
    {
        OpenEnded = openEnded;
        Cues = cues ?? [];
        _steps = steps;
        Playback = playback ?? new TimelinePlayback();
        Channels = steps.Select(s => (universes[s.Slot], s.Index + 1)).ToHashSet();
        Universes = universes;
        AudioCues = audio;
        Length = length;
        Loop = loop;
        Issues = issues;
    }

    public static CompiledTimeline Empty { get; } = new([], [], [], 0, false, []);

    /// <summary>Universe numbers the timeline drives, in slot order (see <see cref="LevelsFrame"/>).</summary>
    public IReadOnlyList<int> Universes { get; }

    /// <summary>Sorted by start.</summary>
    public IReadOnlyList<AudioCue> AudioCues { get; }

    /// <summary>Event tracks' commands, sorted by time.</summary>
    public IReadOnlyList<TimelineCue> Cues { get; }

    /// <summary>The timelines its event tracks run or stop.</summary>
    public IEnumerable<Guid> CueTargets => Cues.Select(c => c.Timeline).Distinct();

    /// <summary>In ticks.</summary>
    public long Length { get; }

    /// <summary>
    /// Its end isn't known, so it doesn't end on its own: it has no set length and a sound whose end isn't known (its
    /// file not measured yet, or a sound looping forever). Once the file is measured it's compiled again with its end.
    /// </summary>
    public bool OpenEnded { get; }

    public bool Loop { get; }

    public IReadOnlyList<TimelineIssue> Issues { get; }

    /// <summary>Priority, overriding and release (from the timeline).</summary>
    public TimelinePlayback Playback { get; }

    /// <summary>Every channel the timeline sets at some point, as (universe, address): what it can override.</summary>
    public IReadOnlySet<(int Universe, int Address)> Channels { get; }

    /// <summary>Whether this has a sound on the same speakers as a cue of another timeline.</summary>
    public bool SharesOutputWith(AudioCue cue)
    {
        foreach (var own in AudioCues)
            if (own.SharesOutputWith(cue)) return true;
        return false;
    }

    /// <summary>Whether two timelines use any of the same outputs: a DMX channel, or the same speakers.</summary>
    public bool OverlapsWith(CompiledTimeline other)
    {
        if (Channels.Overlaps(other.Channels)) return true;
        foreach (var cue in other.AudioCues)
            if (SharesOutputWith(cue)) return true;
        return false;
    }

    public int LevelStepCount => _steps.Length;

    public LevelsFrame CreateFrame() => new(Universes);

    /// <summary>
    /// The levels at timeline position t (ticks). Every channel takes the value of the latest-starting event that
    /// controls it: later starts override earlier ones, and on a tie the later track (then the later event in a
    /// track) wins. Fades are evaluated from t, so seeking into the middle of one gives the right value. No allocation.
    /// </summary>
    public void EvaluateLevels(long t, LevelsFrame frame)
    {
        frame.Clear();
        int count = StepsStartedBy(t);
        for (int i = 0; i < count; i++)
        {
            ref readonly var step = ref _steps[i];
            frame.Values[step.Slot][step.Index] = step.ValueAt(t);
            frame.Controlled[step.Slot][step.Index] = true;
        }
    }

    /// <summary>How many steps have started by t: binary search for the first step starting after t.</summary>
    int StepsStartedBy(long t)
    {
        int lo = 0, hi = _steps.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_steps[mid].Start <= t) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
