using System.Security.Cryptography;
using System.Text;
using GhostShow.Core.Model;

namespace GhostShow.Core.Storage;

/// <summary>
/// Before show version 10, an audio track named the device it played on. From 10, the show lists its outputs and a track
/// picks one; each computer patches outputs to its hardware. Opening an older show makes each device name an output of
/// that name, and points its tracks at it. The output's ID comes from the name (<see cref="IdFor"/>), so the same old
/// show opened twice, or another that used the same device, gets the same output; and the show computer patches such an
/// output, while it still has the device's name, to that device, so the show plays as it did.
/// </summary>
public static class LegacyAudioDevices
{
    /// <summary>The output a device name becomes: the same every time.</summary>
    public static Guid IdFor(string device)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("GhostShow audio device: " + device));
        hash[7] = (byte)(hash[7] & 0x0F | 0x50);   // marked as a name-based GUID (version 5), so it can't be mistaken for a random one
        hash[8] = (byte)(hash[8] & 0x3F | 0x80);
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>Whether this output is one an older show's device became, still named after the device.</summary>
    public static bool IsDevice(AudioOutput output) => output.Id == IdFor(output.Name);

    /// <summary>Converts the tracks that still name a device. Their timelines are marked to be saved in the new form.</summary>
    public static void Apply(Project project)
    {
#pragma warning disable CS0618   // the old field is what this reads
        foreach (var timeline in project.Timelines)
            foreach (var track in timeline.Tracks)
            {
                if (track.AudioDevice is not { } device) continue;
                track.AudioDevice = null;
                timeline.HasUnsavedChanges = true;
                if (string.IsNullOrWhiteSpace(device)) continue;
                var id = IdFor(device);
                if (!project.AudioOutputs.Any(o => o.Id == id)) project.AudioOutputs.Add(new AudioOutput { Id = id, Name = device });
                track.AudioOutput = id;
            }
#pragma warning restore CS0618
    }

    /// <summary>
    /// Patches each output an older show's device became, still named after it, to that device on this computer, unless
    /// it's patched here already (to wherever). True if it patched any: the settings are to be saved.
    /// </summary>
    public static bool CarryOver(Project project, MachineSettings settings)
    {
        bool changed = false;
        foreach (var output in project.AudioOutputs.Where(IsDevice))
        {
            if (settings.Audio.PatchOf(output.Id) is not null) continue;
            settings.Audio = settings.Audio.WithPatch(output.Id, new AudioPatch(output.Id, output.Name));
            changed = true;
        }
        return changed;
    }
}
