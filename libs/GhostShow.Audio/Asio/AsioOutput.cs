using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SoundFlow.Abstracts;
using SoundFlow.Structs;

namespace GhostShow.Audio.Asio;

/// <summary>
/// The ASIO driver in use (one at a time, as in VenueMagic) and its outputs: its channels in pairs, "ASIO: {driver} 1+2",
/// "3+4"…, each a device of its own (<see cref="AsioChannelDevice"/>) that tracks are routed to by name like any sound
/// card, a track's side picking one channel of the pair. An odd last channel is an output of its own ("5").
///
/// The driver calls <see cref="Fill"/> on its audio thread for every period: each open pair's mixer plays into its
/// channels, the rest are silent. If it stops calling (the interface unplugged, or taken by another program) or asks to be
/// reset, <see cref="Lost"/> is raised once, and this output is finished with: the service opens the driver again.
/// </summary>
sealed class AsioOutput : IDisposable
{
    public const string Prefix = "ASIO: ";

    /// <summary>How long without a period before the interface counts as gone (periods are a few milliseconds).</summary>
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(2);

    readonly IAsioDriver _driver;
    readonly AudioEngine _engine;
    readonly AudioFormat _format;
    readonly ILogger _logger;
    readonly Lock _lock = new();
    readonly Timer _watchdog;
    volatile AsioChannelDevice[] _devices = [];
    float[][] _channels = [];   // the mix for each output channel (audio thread only)
    float[] _pair = [];         // one device's stereo mix (audio thread only)
    long _lastPeriod;
    int _lost, _faultReported;

    AsioOutput(string driverName, IAsioDriver driver, AudioEngine engine, AudioFormat format, ILogger logger)
    {
        if (driver.OutputChannels < 1) throw new InvalidOperationException("it has no outputs");
        if (!AsioSamples.IsSupported(driver.SampleType))
            throw new NotSupportedException($"it wants {driver.SampleType} samples, which GhostShow can't write");
        if (driver.SampleRate is < 8000 or > 768000) throw new InvalidOperationException($"its sample rate ({driver.SampleRate} Hz) isn't usable");
        Driver = driverName;
        _driver = driver;
        _engine = engine;
        _logger = logger;
        _format = format with { SampleRate = (int)Math.Round(driver.SampleRate) };
        OutputNames = Names(driverName, driver.OutputChannels);
        driver.ResetRequested += () => OnLost("the driver asked to be reset (its settings changed, or the interface went)");
        _lastPeriod = Stopwatch.GetTimestamp();
        _watchdog = new Timer(_ => Watch(), null, Timeout.Infinite, Timeout.Infinite);
        driver.Start(Fill);
        _watchdog.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <summary>Opens a driver and starts it. Throws why it couldn't (the driver is released again).</summary>
    public static AsioOutput Open(string driverName, AsioDrivers drivers, AudioEngine engine, AudioFormat format, ILogger logger)
    {
        var driver = drivers.Open(driverName);
        try
        {
            return new AsioOutput(driverName, driver, engine, format, logger);
        }
        catch
        {
            driver.Dispose();
            throw;
        }
    }

    public string Driver { get; }

    /// <summary>"ASIO: {driver} 1+2", "3+4"…: what tracks and the default output are routed to.</summary>
    public IReadOnlyList<string> OutputNames { get; }

    public int SampleRate => _format.SampleRate;

    /// <summary>"16 outputs · 48 kHz, 24-bit".</summary>
    public string Description => $"{_driver.OutputChannels} output{(_driver.OutputChannels == 1 ? "" : "s")} · " +
                                 $"{_format.SampleRate / 1000.0:0.#} kHz, {AsioSamples.Describe(_driver.SampleType)}";

    /// <summary>Raised once (on a worker thread) when the interface stops, with why.</summary>
    public event Action<string>? Lost;

    public static bool IsAsio(string? name) => name is not null && name.StartsWith(Prefix, StringComparison.Ordinal);

    public static IReadOnlyList<string> Names(string driver, int channels) =>
    [
        .. Enumerable.Range(0, (channels + 1) / 2).Select(pair => pair * 2 + 1 < channels
            ? $"{Prefix}{driver} {pair * 2 + 1}+{pair * 2 + 2}"
            : $"{Prefix}{driver} {pair * 2 + 1}"),
    ];

    /// <summary>One of its outputs as a device to play on (started); null if it isn't one of this driver's.</summary>
    public AsioChannelDevice? OpenDevice(string name)
    {
        int index = -1;
        for (int i = 0; i < OutputNames.Count; i++) if (OutputNames[i] == name) index = i;
        if (index < 0 || _lost != 0) return null;
        int first = index * 2;
        var device = new AsioChannelDevice(this, _engine, _format, name, first, Math.Min(2, _driver.OutputChannels - first));
        lock (_lock) _devices = [.. _devices, device];
        device.Start();
        return device;
    }

    internal void Remove(AsioChannelDevice device)
    {
        lock (_lock) _devices = [.. _devices.Where(d => d != device)];
    }

    /// <summary>
    /// The driver's audio thread, every period: must be quick and must never throw (an exception here would take the whole
    /// program down, being called from the driver's native code).
    /// </summary>
    internal void Fill(IntPtr[] outputs, int frames)
    {
        Volatile.Write(ref _lastPeriod, Stopwatch.GetTimestamp());
        try
        {
            if (_channels.Length < outputs.Length || (_channels.Length > 0 && _channels[0].Length < frames))
            {
                _channels = [.. Enumerable.Range(0, outputs.Length).Select(_ => new float[frames])];
                _pair = new float[frames * 2];
            }
            for (int c = 0; c < outputs.Length; c++) Array.Clear(_channels[c], 0, frames);
            var pair = _pair.AsSpan(0, frames * 2);
            foreach (var device in _devices)
            {
                if (!device.IsRunning || device.FirstChannel >= outputs.Length) continue;
                pair.Clear();
                device.MasterMixer.Process(pair, 2);
                var left = _channels[device.FirstChannel];
                if (device.ChannelCount == 2 && device.FirstChannel + 1 < outputs.Length)
                {
                    var right = _channels[device.FirstChannel + 1];
                    for (int i = 0; i < frames; i++)
                    {
                        left[i] += pair[i * 2];
                        right[i] += pair[i * 2 + 1];
                    }
                }
                else
                {
                    for (int i = 0; i < frames; i++) left[i] += (pair[i * 2] + pair[i * 2 + 1]) / 2;   // a lone channel: both sides
                }
            }
            for (int c = 0; c < outputs.Length; c++) AsioSamples.Write(_channels[c].AsSpan(0, frames), outputs[c], _driver.SampleType);
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref _faultReported, 1) == 0)
                _logger.LogError("ASIO: mixing a period failed (later failures aren't logged): {Error}", ex.Message);
        }
    }

    void Watch()
    {
        if (Stopwatch.GetElapsedTime(Volatile.Read(ref _lastPeriod)) > Silence)
            OnLost("the interface stopped playing (unplugged, switched off, or taken by another program)");
    }

    void OnLost(string reason)
    {
        if (Interlocked.Exchange(ref _lost, 1) != 0) return;
        _watchdog.Change(Timeout.Infinite, Timeout.Infinite);
        Task.Run(() => Lost?.Invoke(reason));
    }

    /// <summary>Stops the interface and releases the driver (on its COM thread). Its devices play nothing from then on.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _lost, 1);
        _watchdog.Dispose();
        _driver.Dispose();
        lock (_lock) _devices = [];
    }
}
