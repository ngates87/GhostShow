using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Enums;
using SoundFlow.Structs;

namespace GhostShow.Audio.Asio;

/// <summary>
/// One output of the ASIO interface (a pair of channels, or a lone last one) as a SoundFlow playback device: sounds are
/// added to its master mixer like on any sound card, and <see cref="AsioOutput"/> plays the mix into its channels.
/// </summary>
sealed class AsioChannelDevice : AudioPlaybackDevice
{
    readonly AsioOutput _output;

    public AsioChannelDevice(AsioOutput output, AudioEngine engine, AudioFormat format, string name, int firstChannel, int channelCount)
        : base(engine, format, new AsioDeviceConfig())
    {
        _output = output;
        FirstChannel = firstChannel;
        ChannelCount = channelCount;
        Info = new DeviceInfo { Name = name };
        Capability = Capability.Playback;
    }

    /// <summary>Its first channel, from 0.</summary>
    public int FirstChannel { get; }

    /// <summary>2, or 1 for a lone last channel (both sides of the mix go into it).</summary>
    public int ChannelCount { get; }

    public override void Start() => IsRunning = true;

    public override void Stop() => IsRunning = false;

    public override void Dispose()
    {
        if (IsDisposed) return;
        IsRunning = false;
        _output.Remove(this);
        MasterMixer.Dispose();
        IsDisposed = true;
    }

    sealed class AsioDeviceConfig : DeviceConfig;
}
