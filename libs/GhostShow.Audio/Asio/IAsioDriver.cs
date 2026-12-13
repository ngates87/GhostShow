using NAudio.Wave.Asio;

namespace GhostShow.Audio.Asio;

/// <summary>Fills every output channel's buffer for one ASIO period: a buffer per channel, <paramref name="frames"/> samples each.</summary>
public delegate void AsioFill(IntPtr[] outputs, int frames);

/// <summary>
/// An open ASIO driver, as the show's audio uses it: the real one through NAudio (<see cref="NAudioAsioDriver"/>), or a
/// test's stand-in. Its calls may be slow (a driver talks to its hardware) and are made off the show's and UI's threads.
/// </summary>
public interface IAsioDriver : IDisposable
{
    /// <summary>How many output channels the interface has.</summary>
    int OutputChannels { get; }

    /// <summary>Their names, as the driver gives them ("Analog 1", "DVS Transmit 3"); "" where it doesn't.</summary>
    IReadOnlyList<string> OutputChannelNames { get; }

    /// <summary>The interface's sample rate, as it's set now (the show plays at it rather than changing it).</summary>
    double SampleRate { get; }

    /// <summary>What a sample is in its buffers.</summary>
    AsioSampleType SampleType { get; }

    /// <summary>Starts the interface: from then on <paramref name="fill"/> is called on the driver's audio thread for every period.</summary>
    void Start(AsioFill fill);

    /// <summary>Raised (on any thread) when the driver asks to be reset: its settings changed, or the interface went.</summary>
    event Action? ResetRequested;
}

/// <summary>The ASIO drivers on this computer: listed by name, and opened one at a time.</summary>
/// <param name="List">The installed drivers' names (reading the registry: nothing is opened).</param>
/// <param name="Open">Opens one by name; throws why it couldn't.</param>
public sealed record AsioDrivers(Func<IReadOnlyList<string>> List, Func<string, IAsioDriver> Open)
{
    /// <summary>The drivers installed on this computer (none except on Windows).</summary>
    public static AsioDrivers Installed { get; } = OperatingSystem.IsWindows()
        ? new(NAudioAsioDriver.InstalledNames, NAudioAsioDriver.Open)
        : new(() => [], _ => throw new PlatformNotSupportedException("ASIO is only on Windows."));
}
