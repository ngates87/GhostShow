using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Enums;
using SoundFlow.Structs;

namespace GhostShow.Audio.Asio;

/// <summary>
/// Some of the ASIO interface's channels (a left and a right, or one) as a SoundFlow playback device: sounds are added to
/// its master mixer like on any sound card, and <see cref="AsioOutput"/> plays the mix into its channels.
/// </summary>
sealed class AsioChannelDevice : AudioPlaybackDevice
{
    readonly AsioOutput _output;

    public AsioChannelDevice(AsioOutput output, AudioEngine engine, AudioFormat format, string name, int left, int? right)
        : base(engine, format, new AsioDeviceConfig())
    {
        _output = output;
        Left = left;
        Right = right;
        Info = new DeviceInfo { Name = name };
        Capability = Capability.Playback;
    }

    /// <summary>The channel its left side plays on, from 0.</summary>
    public int Left { get; }

    /// <summary>The channel its right side plays on, from 0; null for one channel (both sides of the mix go into it).</summary>
    public int? Right { get; }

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
