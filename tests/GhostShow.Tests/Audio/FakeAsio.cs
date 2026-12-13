using System.Runtime.InteropServices;
using GhostShow.Audio.Asio;
using NAudio.Wave.Asio;

namespace GhostShow.Tests.Audio;

/// <summary>
/// An ASIO interface: buffers of 32-bit samples, asked for every 10 ms on a thread of its own, keeping each channel's
/// loudest sample. It can stop asking (unplugged) or ask to be reset.
/// </summary>
sealed class FakeAsio : IAsioDriver
{
    readonly IntPtr[] _buffers;
    readonly float[] _peaks;
    readonly Lock _lock = new();
    readonly Thread _thread;
    AsioFill? _fill;
    volatile bool _stopping;

    public FakeAsio(int channels, double sampleRate)
    {
        OutputChannels = channels;
        SampleRate = sampleRate;
        Frames = (int)(sampleRate / 100);
        _buffers = [.. Enumerable.Range(0, channels).Select(_ => Marshal.AllocHGlobal(Frames * 4))];
        _peaks = new float[channels];
        _thread = new Thread(Run) { IsBackground = true, Name = "Fake ASIO" };
    }

    public int OutputChannels { get; }
    public IReadOnlyList<string> OutputChannelNames { get; init; } = [];
    public double SampleRate { get; }
    public AsioSampleType SampleType => AsioSampleType.Int32LSB;
    public int Frames { get; }
    public volatile bool Unplugged;
    public bool Disposed { get; private set; }
    public int Periods;
    public event Action? ResetRequested;

    public void Start(AsioFill fill)
    {
        _fill = fill;
        _thread.Start();
    }

    public void RequestReset() => ResetRequested?.Invoke();

    void Run()
    {
        var samples = new int[Frames];
        while (!_stopping)
        {
            if (!Unplugged)
            {
                _fill!(_buffers, Frames);
                Interlocked.Increment(ref Periods);
                lock (_lock)
                {
                    for (int c = 0; c < _buffers.Length; c++)
                    {
                        Marshal.Copy(_buffers[c], samples, 0, Frames);
                        foreach (int sample in samples) _peaks[c] = Math.Max(_peaks[c], Math.Abs(sample / (float)int.MaxValue));
                    }
                }
            }
            Thread.Sleep(10);
        }
    }

    /// <summary>Each channel's loudest sample since the last call (0 to 1), and starts again.</summary>
    public float[] TakePeaks()
    {
        lock (_lock)
        {
            var peaks = _peaks.ToArray();
            Array.Clear(_peaks);
            return peaks;
        }
    }

    public void Dispose()
    {
        _stopping = true;
        if (_thread.IsAlive) _thread.Join();
        foreach (var buffer in _buffers) Marshal.FreeHGlobal(buffer);
        Disposed = true;
    }
}
