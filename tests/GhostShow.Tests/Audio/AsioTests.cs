using System.Runtime.InteropServices;
using GhostShow.Audio;
using GhostShow.Audio.Asio;
using GhostShow.Core.Playback;
using GhostShow.Core.Storage;
using GhostShow.Core.Timeline;
using Microsoft.Extensions.Logging;
using NAudio.Wave.Asio;

namespace GhostShow.Tests.Audio;

/// <summary>
/// ASIO outputs, on a stand-in driver (<see cref="FakeAsio"/>) that asks for its buffers in real time like an interface
/// does, so the service's mixing, the patch (outputs to channels, and their trims), and loss and recovery run for real;
/// the default output is miniaudio's null device, as in <see cref="AudioServiceTests"/>. Nothing here opens a real ASIO
/// driver.
/// </summary>
public class AsioTests : IAsyncLifetime
{
    readonly ListLogger _log = new();
    readonly List<FakeAsio> _opened = [];
    readonly AudioService _audio;
    string? _cannotOpen;
    int _channels = 6;
    IReadOnlyList<string> _channelNames = [];
    string? _toneFile;

    public AsioTests()
    {
        _audio = new AudioService(_log, useNullDevice: true, new AsioDrivers(() => ["Fake ASIO", "Other ASIO"], name =>
        {
            if (_cannotOpen is { } reason) throw new InvalidOperationException(reason);
            var driver = new FakeAsio(_channels, 44100) { OutputChannelNames = _channelNames };
            lock (_opened) _opened.Add(driver);
            return driver;
        }));
    }

    FakeAsio Interface
    {
        get { lock (_opened) return _opened[^1]; }
    }

    public async ValueTask InitializeAsync() => Assert.True(await _audio.OpenAsync(null), "the null device opens");

    public ValueTask DisposeAsync()
    {
        _audio.Dispose();
        if (_toneFile is not null) File.Delete(_toneFile);
        return ValueTask.CompletedTask;
    }

    /// <summary>Lets the interface play a while, then the channels that played (over 1 %): "3 4".</summary>
    async Task<string> HeardOn(TimeSpan? over = null) =>
        string.Join(" ", (await Peaks(over)).Select((peak, channel) => (peak, channel)).Where(c => c.peak > 0.01f).Select(c => c.channel + 1));

    /// <summary>Lets the interface play a while, then each channel's loudest sample.</summary>
    async Task<float[]> Peaks(TimeSpan? over = null)
    {
        Interface.TakePeaks();
        await Task.Delay(over ?? TimeSpan.FromMilliseconds(250));
        return Interface.TakePeaks();
    }

    /// <summary>One of the show's outputs, patched to these channels (the only output the show uses), and open.</summary>
    async Task<Guid> Patched(string destination)
    {
        var output = Guid.NewGuid();
        _audio.UsePatch([new AudioPatch(output, destination)], 1, [output]);
        await Eventually.True(() => _audio.Status.Outputs.Single().Open, "its channels open");
        return output;
    }

    /// <summary>A 48 kHz stereo WAV of A440 on the left only, so which channel it reaches shows.</summary>
    string LeftToneFile(double seconds)
    {
        _toneFile = Path.Combine(Path.GetTempPath(), $"ghostshow-asio-{Guid.NewGuid():N}.wav");
        int rate = 48000, frames = (int)(rate * seconds);
        using var w = new BinaryWriter(File.Create(_toneFile));
        w.Write("RIFF"u8); w.Write(36 + frames * 4); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(frames * 4);
        for (int i = 0; i < frames; i++)
        {
            w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 0.5 * short.MaxValue));
            w.Write((short)0);
        }
        return _toneFile;
    }

    static AudioCue Cue(string path, Guid? output, AudioSide side = AudioSide.Stereo) =>
        new(Guid.NewGuid(), Path.GetFileName(path), path, Start: 0, End: null, Offset: 0, Volume: 1, FadeIn: 0, FadeOut: 0, Loop: false)
        {
            Output = output,
            Side = side,
        };

    [Fact]
    public void An_output_is_patched_to_any_left_and_right_channel_of_a_driver_or_to_one()
    {
        Assert.Equal("ASIO: Dante Virtual Soundcard 5+6", AsioDestination.Format("Dante Virtual Soundcard", 5, 6));
        Assert.Equal("ASIO: X 9+2", AsioDestination.Format("X", 9, 2));
        Assert.Equal("ASIO: X 3", AsioDestination.Format("X", 3, null));

        Assert.True(AsioDestination.TryParse("ASIO: Dante Virtual Soundcard 5+6", out string driver, out int left, out int? right));
        Assert.Equal(("Dante Virtual Soundcard", 5, (int?)6), (driver, left, right));
        Assert.True(AsioDestination.TryParse("ASIO: X 3", out driver, out left, out right));
        Assert.Equal(("X", 3, (int?)null), (driver, left, right));
        foreach (string? notAsio in new[] { "Speakers", "ASIO: X", "ASIO: X 0+1", "ASIO: X 1+a", "ASIO: X 1+2+3", null })
            Assert.False(AsioDestination.TryParse(notAsio, out _, out _, out _), notAsio);
    }

    [Theory]
    [InlineData(AsioSampleType.Int16LSB, 2)]
    [InlineData(AsioSampleType.Int24LSB, 3)]
    [InlineData(AsioSampleType.Int32LSB, 4)]
    [InlineData(AsioSampleType.Int32LSB24, 4)]
    [InlineData(AsioSampleType.Float32LSB, 4)]
    [InlineData(AsioSampleType.Float64LSB, 8)]
    public void Samples_are_written_in_the_driver_s_type_and_clipped_rather_than_wrapped(AsioSampleType type, int bytes)
    {
        float[] samples = [0.5f, -1f, 1.5f, -2f];
        var buffer = Marshal.AllocHGlobal(samples.Length * bytes);
        try
        {
            AsioSamples.Write(samples, buffer, type);

            double[] read = [.. Enumerable.Range(0, samples.Length).Select(i => Read(buffer, i, type))];
            Assert.Equal([0.5, -1, 1, -1], read.Select(r => Math.Round(r, 3)));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    static double Read(IntPtr buffer, int i, AsioSampleType type) => type switch
    {
        AsioSampleType.Int16LSB => Marshal.ReadInt16(buffer, i * 2) / (double)short.MaxValue,
        AsioSampleType.Int24LSB => ((Marshal.ReadByte(buffer, i * 3) | Marshal.ReadByte(buffer, i * 3 + 1) << 8 | Marshal.ReadByte(buffer, i * 3 + 2) << 16) << 8 >> 8) / (double)0x7FFFFF,
        AsioSampleType.Int32LSB => Marshal.ReadInt32(buffer, i * 4) / (double)int.MaxValue,
        AsioSampleType.Int32LSB24 => Marshal.ReadInt32(buffer, i * 4) / (double)0x7FFFFF,
        AsioSampleType.Float32LSB => BitConverter.Int32BitsToSingle(Marshal.ReadInt32(buffer, i * 4)),
        AsioSampleType.Float64LSB => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(buffer, i * 8)),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    [Fact]
    public async Task Choosing_a_driver_opens_it_and_says_its_channels_for_the_patch()
    {
        Assert.Equal(["Fake ASIO", "Other ASIO"], _audio.InstalledAsioDrivers());
        _channelNames = ["Analog 1", "Analog 2", "ADAT 1", "ADAT 2", "", "SPDIF R"];

        Assert.Null(await _audio.UseAsioAsync("Fake ASIO"));

        var asio = _audio.Status.Asio!;
        Assert.Equal(("Fake ASIO", true, "6 outputs · 44.1 kHz, 32-bit", (string?)null), (asio.Driver, asio.Open, asio.Description, asio.Error));
        Assert.Equal(["Analog 1", "Analog 2", "ADAT 1", "ADAT 2", "", "SPDIF R"], asio.Channels);
        Assert.DoesNotContain(await _audio.ListDevicesAsync(), d => d.StartsWith("ASIO"));   // patched to by channel, not listed as devices
        await Eventually.True(() => Interface.Periods > 3, "the interface asks for its buffers");
    }

    [Fact]
    public async Task A_test_tone_plays_on_its_output_s_channels_only_and_a_side_picks_one()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        var lobby = await Patched("ASIO: Fake ASIO 3+4");

        Assert.True(_audio.TestOutput(lobby));
        Assert.Equal("3 4", await HeardOn());

        Assert.True(_audio.TestOutput(lobby, AudioSide.Right));
        Assert.Equal("4", await HeardOn());
    }

    [Fact]
    public async Task An_output_s_left_and_right_can_be_any_two_channels()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        var stage = await Patched("ASIO: Fake ASIO 6+2");

        Assert.True(_audio.TestOutput(stage, AudioSide.Left));
        Assert.Equal("6", await HeardOn());

        Assert.True(_audio.TestOutput(stage, AudioSide.Right));
        Assert.Equal("2", await HeardOn());
    }

    [Fact]
    public async Task A_mono_output_gets_both_sides_of_a_sound()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        var effects = await Patched("ASIO: Fake ASIO 5");
        var cue = Cue(LeftToneFile(2), effects, AudioSide.Right);   // its left side mixed into its right

        _audio.Start(cue, TimeSpan.Zero, 1);

        Assert.Equal("5", await HeardOn(TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public async Task An_output_s_trim_sets_its_level_and_Main_has_a_trim_of_its_own()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        Assert.True(await _audio.OpenAsync("ASIO: Fake ASIO 5+6"));   // Main on the interface too, to hear it
        var lobby = Guid.NewGuid();
        _audio.UsePatch([new AudioPatch(lobby, "ASIO: Fake ASIO 1+2")], mainTrim: 0.2, [lobby]);
        await Eventually.True(() => _audio.Status.Outputs.Single().Open, "its channels open");

        Assert.True(_audio.TestOutput(lobby));
        float full = (await Peaks())[0];   // Main's trim isn't the lobby's
        _audio.UsePatch([new AudioPatch(lobby, "ASIO: Fake ASIO 1+2", Trim: 0.5)], mainTrim: 0.2, [lobby]);
        Assert.True(_audio.TestOutput(lobby));
        float half = (await Peaks())[0];
        Assert.True(_audio.TestOutput(null));
        float main = (await Peaks())[4];

        Assert.InRange(full, 0.1f, 1f);
        Assert.InRange(half / full, 0.42, 0.58);
        Assert.InRange(main / full, 0.15, 0.25);
    }

    [Fact]
    public async Task Repatching_an_output_moves_its_sounds_and_a_trim_doesn_t()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        var lobby = await Patched("ASIO: Fake ASIO 1+2");
        var cue = Cue(LeftToneFile(3), lobby);
        _audio.Start(cue, TimeSpan.Zero, 1);
        Assert.Equal("1", await HeardOn());
        int generation = _audio.Generation;

        _audio.UsePatch([new AudioPatch(lobby, "ASIO: Fake ASIO 1+2", Trim: 0.5)], 1, [lobby]);
        Assert.Equal(generation, _audio.Generation);   // the same channels, quieter: it plays on

        AudioPatch[] moved = [new(lobby, "ASIO: Fake ASIO 5+6")];
        _audio.UsePatch(moved, 1, [lobby]);
        Assert.True(_audio.Generation > generation, "the player is told to restart its sounds where they belong");
        await Eventually.True(() => _audio.Status.Outputs.Any(o => o is { Name: "ASIO: Fake ASIO 5+6", Open: true }), "the new channels open");

        _audio.Start(cue, TimeSpan.FromSeconds(0.5), 1);   // as the player does, on the new generation
        Assert.Equal("5", await HeardOn());
        _audio.UsePatch(moved, 1, [lobby]);   // a second later
        Assert.Equal(["ASIO: Fake ASIO 5+6"], _audio.Status.Outputs.Select(o => o.Name));   // the old ones close once nothing plays on them
    }

    [Fact]
    public async Task A_track_s_left_and_right_stay_apart_and_a_48_kHz_file_plays_in_real_time_on_a_44_1_kHz_interface()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        var cue = Cue(LeftToneFile(1), await Patched("ASIO: Fake ASIO 1+2"));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        _audio.Start(cue, TimeSpan.Zero, 1);

        Assert.Equal("1", await HeardOn(TimeSpan.FromMilliseconds(400)));
        await Eventually.True(() => _audio.GetState(cue.EventId) == AudioInstanceState.Finished, "the file plays out", TimeSpan.FromSeconds(5));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.85, 1.6);
    }

    [Fact]
    public async Task An_output_patched_to_ASIO_plays_on_the_default_output_until_the_driver_opens_then_moves()
    {
        var lobby = Guid.NewGuid();
        _audio.UsePatch([new AudioPatch(lobby, "ASIO: Fake ASIO 3+4")], 1, [lobby]);
        var cue = Cue(LeftToneFile(3), lobby);
        _audio.Start(cue, TimeSpan.Zero, 1);
        await Eventually.True(() => _audio.Status.MissingOutputs.Contains("ASIO: Fake ASIO 3+4"), "it's listed as not connected");
        int generation = _audio.Generation;

        await _audio.UseAsioAsync("Fake ASIO");

        await Eventually.True(() => _audio.Status.Outputs.Single().Open, "it opens with the driver");
        Assert.True(_audio.Generation > generation, "the player is told to restart its sounds where they belong");
    }

    [Fact]
    public async Task The_default_output_can_be_an_ASIO_output_and_waits_on_the_system_default_until_the_driver_opens()
    {
        Assert.True(await _audio.OpenAsync("ASIO: Fake ASIO 1+2"));   // no driver yet: the system's default meanwhile
        Assert.NotEqual("ASIO: Fake ASIO 1+2", _audio.Status.DeviceName);

        await _audio.UseAsioAsync("Fake ASIO");

        Assert.Equal("ASIO: Fake ASIO 1+2", _audio.Status.DeviceName);
        Assert.True(_audio.PlayTestSound());
        Assert.Equal("1 2", await HeardOn());
    }

    [Fact]
    public async Task A_driver_that_can_t_open_says_why_and_turning_ASIO_off_clears_it()
    {
        _cannotOpen = "no interface is connected";

        Assert.Equal("Couldn't open Fake ASIO: no interface is connected", await _audio.UseAsioAsync("Fake ASIO"));
        Assert.Equal(new AsioStatus("Fake ASIO", false, null, "Couldn't open Fake ASIO: no interface is connected"), _audio.Status.Asio);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("no interface is connected"));

        Assert.Null(await _audio.UseAsioAsync(null));
        Assert.Null(_audio.Status.Asio);
    }

    [Fact]
    public async Task Switching_drivers_closes_the_first_and_moves_its_sounds_to_the_default_output()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        var first = Interface;
        await Patched("ASIO: Fake ASIO 1+2");
        int generation = _audio.Generation;

        await _audio.UseAsioAsync("Other ASIO");

        Assert.True(first.Disposed, "the first driver is released");
        Assert.False(_audio.Status.Outputs.Single().Open);   // patched to the first driver's channels: not connected
        Assert.True(_audio.Generation > generation);
        Assert.Equal("Other ASIO", _audio.Status.Asio!.Driver);
    }

    [Fact]
    public async Task An_interface_that_asks_to_be_reset_is_opened_again()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        await Patched("ASIO: Fake ASIO 1+2");
        var first = Interface;
        bool listChanged = false;
        _audio.DevicesChanged += () => listChanged = true;

        first.RequestReset();

        await Eventually.True(() => _audio.Status.Asio is { Open: false, Error: not null }, "it's reported lost");
        await Eventually.True(() => listChanged && first.Disposed, "its outputs leave the lists, and the driver is released");
        await Eventually.True(() => Interface != first && _audio.Status.Asio is { Open: true }, "it's opened again", TimeSpan.FromSeconds(8));
        await Eventually.True(() => _audio.Status.Outputs.Single().Open, "its tracks go back to it", TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task An_interface_that_stops_asking_for_buffers_counts_as_unplugged()
    {
        await _audio.UseAsioAsync("Fake ASIO");
        Assert.True(await _audio.OpenAsync("ASIO: Fake ASIO 1+2"));

        Interface.Unplugged = true;

        await Eventually.True(() => _audio.Status.Asio is { Open: false }, "it's reported lost", TimeSpan.FromSeconds(6));
        Assert.Contains("unplugged", _audio.Status.Asio!.Error);
        await Eventually.True(() => _audio.Status is { State: AudioDeviceState.Open } s && s.DeviceName != "ASIO: Fake ASIO 1+2",
                              "the default output goes to the system's default meanwhile");
    }

    [Fact]
    public async Task The_real_drivers_a_driver_that_isn_t_installed_fails_cleanly()
    {
        // The real path (NAudio, on its COM thread), without opening any driver: none has this name.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "ASIO is only on Windows");
        using var audio = new AudioService(_log, useNullDevice: true);

        string? error = await audio.UseAsioAsync("GhostShow test: no such driver");

        Assert.Equal("Couldn't open GhostShow test: no such driver: it isn't installed on this computer", error);
        Assert.DoesNotContain("GhostShow test: no such driver", audio.InstalledAsioDrivers());
    }

    [Fact]
    public async Task Closing_the_service_releases_the_driver()
    {
        await _audio.UseAsioAsync("Fake ASIO");

        _audio.Dispose();

        Assert.True(Interface.Disposed);
    }
}
