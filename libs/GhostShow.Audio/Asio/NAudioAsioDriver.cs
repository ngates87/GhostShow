using System.Runtime.Versioning;
using NAudio.Wave.Asio;

namespace GhostShow.Audio.Asio;

/// <summary>
/// A real ASIO driver, through NAudio's (MIT) low-level access: created, started, stopped and released on a COM thread of
/// its own (<see cref="StaWorker"/>). Every output channel gets a buffer; the interface plays at the sample rate it's set
/// to (other programs, or a Dante network, may depend on it), and files are converted to it as they're decoded.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class NAudioAsioDriver : IAsioDriver
{
    readonly StaWorker _thread;
    readonly AsioDriverExt _driver;
    int _frames;
    bool _started, _disposed;

    NAudioAsioDriver(StaWorker thread, string name)
    {
        _thread = thread;
        var driver = AsioDriver.GetAsioDriverByName(name);
        try
        {
            _driver = new AsioDriverExt(driver);   // initialises it: fails if the interface isn't there
        }
        catch
        {
            driver.ReleaseComAsioDriver();
            throw;
        }
        try
        {
            var capabilities = _driver.Capabilities;
            if (capabilities.SampleRate <= 0 && _driver.IsSampleRateSupported(48000)) _driver.SetSampleRate(48000);
            capabilities = _driver.Capabilities;
            OutputChannels = capabilities.NbOutputChannels;
            OutputChannelNames = [.. Enumerable.Range(0, OutputChannels)
                .Select(c => c < (capabilities.OutputChannelInfos?.Length ?? 0) ? capabilities.OutputChannelInfos![c].name?.Trim() ?? "" : "")];
            SampleRate = capabilities.SampleRate;
            SampleType = OutputChannels > 0 ? capabilities.OutputChannelInfos[0].type : AsioSampleType.Float32LSB;
            _driver.ResetRequestCallback = () => ResetRequested?.Invoke();
        }
        catch
        {
            _driver.ReleaseDriver();
            throw;
        }
    }

    /// <summary>The installed drivers (HKLM\SOFTWARE\ASIO; a 64-bit app sees the 64-bit drivers).</summary>
    public static IReadOnlyList<string> InstalledNames()
    {
        try
        {
            return AsioDriver.GetAsioDriverNames();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return [];
        }
    }

    public static IAsioDriver Open(string name)
    {
        var thread = new StaWorker($"ASIO: {name}");
        try
        {
            return thread.Invoke(() => (IAsioDriver)new NAudioAsioDriver(thread, name));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            thread.Dispose();
            if (!InstalledNames().Contains(name)) throw new InvalidOperationException("it isn't installed on this computer", ex);
            throw;
        }
    }

    public int OutputChannels { get; }
    public IReadOnlyList<string> OutputChannelNames { get; } = [];
    public double SampleRate { get; }
    public AsioSampleType SampleType { get; }
    public event Action? ResetRequested;

    public void Start(AsioFill fill) => _thread.Invoke(() =>
    {
        _frames = _driver.CreateBuffers(OutputChannels, 0, useMaxBufferSize: false);
        _driver.FillBufferCallback = (_, outputs) => fill(outputs, _frames);
        _driver.Start();
        _started = true;
    });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _thread.Invoke(() =>
            {
                if (_started) _driver.Stop();
                _driver.ReleaseDriver();
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The interface may be gone already; nothing more can be done for it.
        }
        _thread.Dispose();
    }
}
