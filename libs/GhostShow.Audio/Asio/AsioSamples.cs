using NAudio.Wave.Asio;

namespace GhostShow.Audio.Asio;

/// <summary>Writes mixed samples (floats, -1 to 1) into an ASIO channel's buffer, in the driver's sample type.</summary>
static class AsioSamples
{
    /// <summary>The little-endian types (every Windows driver's); the big-endian ones were for old Macs.</summary>
    public static bool IsSupported(AsioSampleType type) => type is AsioSampleType.Int16LSB or AsioSampleType.Int24LSB
        or AsioSampleType.Int32LSB or AsioSampleType.Float32LSB or AsioSampleType.Float64LSB or AsioSampleType.Int32LSB16
        or AsioSampleType.Int32LSB18 or AsioSampleType.Int32LSB20 or AsioSampleType.Int32LSB24;

    /// <summary>"24-bit", "32-bit float": for the Audio screen.</summary>
    public static string Describe(AsioSampleType type) => type switch
    {
        AsioSampleType.Int16LSB or AsioSampleType.Int32LSB16 => "16-bit",
        AsioSampleType.Int32LSB18 => "18-bit",
        AsioSampleType.Int32LSB20 => "20-bit",
        AsioSampleType.Int24LSB or AsioSampleType.Int32LSB24 => "24-bit",
        AsioSampleType.Int32LSB => "32-bit",
        AsioSampleType.Float32LSB => "32-bit float",
        AsioSampleType.Float64LSB => "64-bit float",
        _ => type.ToString(),
    };

    public static unsafe void Write(ReadOnlySpan<float> samples, IntPtr buffer, AsioSampleType type)
    {
        int count = samples.Length;
        switch (type)
        {
            case AsioSampleType.Float32LSB:
                var floats = new Span<float>((void*)buffer, count);
                for (int i = 0; i < count; i++) floats[i] = Math.Clamp(samples[i], -1f, 1f);
                break;
            case AsioSampleType.Float64LSB:
                var doubles = new Span<double>((void*)buffer, count);
                for (int i = 0; i < count; i++) doubles[i] = Math.Clamp(samples[i], -1f, 1f);
                break;
            case AsioSampleType.Int16LSB:
                var shorts = new Span<short>((void*)buffer, count);
                for (int i = 0; i < count; i++) shorts[i] = (short)Scale(samples[i], short.MaxValue);
                break;
            case AsioSampleType.Int24LSB:
                var bytes = new Span<byte>((void*)buffer, count * 3);
                for (int i = 0; i < count; i++)
                {
                    int value = Scale(samples[i], 0x7FFFFF);
                    bytes[i * 3] = (byte)value;
                    bytes[i * 3 + 1] = (byte)(value >> 8);
                    bytes[i * 3 + 2] = (byte)(value >> 16);
                }
                break;
            default:
                // 32-bit containers: full scale, or 16 to 24 bits of it right-justified.
                int max = type switch
                {
                    AsioSampleType.Int32LSB16 => short.MaxValue,
                    AsioSampleType.Int32LSB18 => 0x1FFFF,
                    AsioSampleType.Int32LSB20 => 0x7FFFF,
                    AsioSampleType.Int32LSB24 => 0x7FFFFF,
                    AsioSampleType.Int32LSB => int.MaxValue,
                    _ => throw new NotSupportedException($"ASIO samples of type {type} aren't supported."),
                };
                var ints = new Span<int>((void*)buffer, count);
                for (int i = 0; i < count; i++) ints[i] = Scale(samples[i], max);
                break;
        }
    }

    /// <summary>
    /// Clipped to -1..1 first: a mix can add up past full scale, and an overflow would wrap round to a loud crack. (Float
    /// buffers are clipped too: some drivers turn them into integers without checking.)
    /// </summary>
    static int Scale(float sample, int max) => (int)(Math.Clamp((double)sample, -1.0, 1.0) * max);
}
