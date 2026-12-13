using GhostShow.App.ViewModels;
using GhostShow.Core.Editing;
using GhostShow.Core.Model;
using GhostShow.Core.Playback;

namespace GhostShow.App.Tests;

/// <summary>
/// The Audio screen, a patch panel, on whatever runs it: the outputs are the show's (edited like the rest of it), and
/// where they play is the show computer's (<see cref="IAudioSetup"/>), so what it shows comes from there, and patching,
/// trims, the volume and test tones ask it.
/// </summary>
public class RemoteAudioTests : IDisposable
{
    /// <summary>The show computer's sound, as the screen hears of it: records what it was asked.</summary>
    sealed class ShowComputer : IAudioSetup
    {
        public readonly List<string> Calls = [];
        public AudioSetupState State { get; private set; } = AudioSetupState.Empty;
        public event Action? Changed;

        public void Says(AudioSetupState state)
        {
            State = state;
            Changed?.Invoke();
        }

        public Task<string?> PatchAsync(Guid output, string? destination)
        {
            Calls.Add($"patch {output} {destination}");
            return Task.FromResult(destination == "Broken" ? "Couldn't open Broken; it will be retried every few seconds." : null);
        }

        public void SetTrim(Guid output, double trim) => Calls.Add($"trim {output} {trim}");

        public Task<string?> ChooseAsioAsync(string? driver)
        {
            Calls.Add($"asio {driver}");
            return Task.FromResult<string?>(driver == "Broken ASIO" ? "Couldn't open Broken ASIO: no interface" : null);
        }

        public void SetVolume(double volume) => Calls.Add($"volume {volume}");

        public string? TestSound(Guid output)
        {
            Calls.Add($"test {output}");
            return output == Guid.Empty ? null : "Lobby isn't connected.";
        }
    }

    readonly TestRig _rig = new();
    readonly ShowComputer _showComputer = new();
    readonly AudioDeviceList _devices = new((_, _) => true);
    readonly AudioOutput _lobby = new() { Name = "Lobby" };

    public RemoteAudioTests()
    {
        _rig.Session.Project.AudioOutputs.Add(_lobby);
        _devices.Update(["Speakers", "USB Interface"]);
    }

    public void Dispose() => _rig.Dispose();

    AudioViewModel Screen() => new(_rig.Session, _showComputer, _devices);

    static OutputPatchState Row(Guid output, string name, string? destination, double trim = 1, string usedBy = "", string status = "", bool missing = false) =>
        new(output, name, destination, trim, usedBy, status, missing);

    [Fact]
    public void The_screen_shows_the_show_s_outputs_patched_as_the_show_computer_has_them_without_sending_it_back()
    {
        var screen = Screen();
        _showComputer.Says(new AudioSetupState(0.75, "Open: USB Interface · 1 playing", false, null,
            [Row(Guid.Empty, "Main", "USB Interface", 0.9, "Main: Thunder", "Connected · USB Interface"),
             Row(_lobby.Id, "Lobby", "Headset", 0.5, "Main: Whisper", "Not connected: plays on Main", missing: true)],
            [new ShowSoundRow("thunder.wav", "Main", "0:04.0", "Found", false)]));

        Assert.Equal(("Open: USB Interface · 1 playing", 75.0), (screen.StatusLabel, screen.VolumePercent));
        Assert.Equal(["Main", "Lobby"], screen.Outputs.Select(o => o.Name));
        var (main, lobby) = (screen.Outputs[0], screen.Outputs[1]);
        Assert.True(main.IsMain);
        Assert.Equal(["System default", "Speakers", "USB Interface"], main.Destinations.Select(d => d.Label));
        Assert.Equal(("USB Interface", 90.0, false), (main.SelectedDestination?.Label, main.TrimPercent, main.IsFaulted));
        Assert.Equal(["Not patched (plays on Main)", "Speakers", "USB Interface", "Headset (not connected)"], lobby.Destinations.Select(d => d.Label));
        Assert.Equal(("Headset (not connected)", 50.0, true), (lobby.SelectedDestination?.Label, lobby.TrimPercent, lobby.IsFaulted));
        Assert.Equal("Used by Main: Whisper", lobby.UsedByLabel);
        Assert.Equal("thunder.wav", screen.Sounds.Single().File);
        Assert.Empty(_showComputer.Calls);
    }

    [Fact]
    public void Patching_trims_the_volume_and_test_tones_ask_the_show_computer()
    {
        var screen = Screen();
        var (main, lobby) = (screen.Outputs[0], screen.Outputs[1]);

        screen.VolumePercent = 40;
        lobby.SelectedDestination = lobby.Destinations.Single(d => d.Label == "USB Interface");
        main.SelectedDestination = main.Destinations.Single(d => d.Label == "Speakers");
        lobby.TrimPercent = 80;
        main.TestCommand.Execute(null);
        Assert.Equal("Playing a test tone on Main (A440, half a second).", screen.Message);
        lobby.TestCommand.Execute(null);
        Assert.Equal("Lobby isn't connected.", screen.Message);

        Assert.Equal(["volume 0.4", $"patch {_lobby.Id} USB Interface", $"patch {Guid.Empty} Speakers", $"trim {_lobby.Id} 0.8",
                      $"test {Guid.Empty}", $"test {_lobby.Id}"], _showComputer.Calls);

        _showComputer.Says(AudioSetupState.Empty with { Outputs = [Row(Guid.Empty, "Main", "USB Interface"), Row(_lobby.Id, "Lobby", null)] });
        _showComputer.Calls.Clear();
        main.SelectedDestination = null;   // the list rebuilt under the dropdown: not a choice
        main.SelectedDestination = main.Destinations[0];
        Assert.Equal([$"patch {Guid.Empty} "], _showComputer.Calls);   // back to the system default
    }

    [Fact]
    public void An_output_patched_to_ASIO_picks_its_left_and_right_channel_by_name()
    {
        var screen = Screen();
        _showComputer.Says(AudioSetupState.Empty with
        {
            AsioDriver = "Dante Virtual Soundcard",
            AsioChannels = ["DVS Transmit 1", "DVS Transmit 2", "", "DVS Transmit 4"],
            Outputs = [Row(Guid.Empty, "Main", null), Row(_lobby.Id, "Lobby", null)],
        });
        var lobby = screen.Outputs[1];
        Assert.Equal("ASIO: Dante Virtual Soundcard (pick channels)", lobby.Destinations[^1].Label);
        Assert.False(lobby.IsAsio);

        lobby.SelectedDestination = lobby.Destinations[^1];
        Assert.Equal($"patch {_lobby.Id} ASIO: Dante Virtual Soundcard 1+2", _showComputer.Calls[^1]);   // the first pair, to change

        _showComputer.Says(_showComputer.State with { Outputs = [Row(Guid.Empty, "Main", null), Row(_lobby.Id, "Lobby", "ASIO: Dante Virtual Soundcard 1+2")] });
        Assert.True(lobby.IsAsio);
        Assert.Equal(["1: DVS Transmit 1", "2: DVS Transmit 2", "3", "4: DVS Transmit 4"], lobby.LeftChannels.Select(c => c.Label));
        Assert.Equal("None (mono)", lobby.RightChannels[0].Label);
        Assert.Equal((1, (int?)2), (lobby.SelectedLeft?.Channel, lobby.SelectedRight?.Channel));
        Assert.Equal("ASIO: Dante Virtual Soundcard (pick channels)", lobby.SelectedDestination?.Label);

        lobby.SelectedLeft = lobby.LeftChannels[3];
        Assert.Equal($"patch {_lobby.Id} ASIO: Dante Virtual Soundcard 4+2", _showComputer.Calls[^1]);
        lobby.SelectedRight = lobby.RightChannels[0];
        Assert.Equal($"patch {_lobby.Id} ASIO: Dante Virtual Soundcard 4", _showComputer.Calls[^1]);   // mono, on the left channel

        // Patched to another driver's channels (chosen on the show computer before): shown as it is, not repatched.
        _showComputer.Calls.Clear();
        _showComputer.Says(_showComputer.State with { Outputs = [Row(Guid.Empty, "Main", null), Row(_lobby.Id, "Lobby", "ASIO: Old 3+4")] });
        Assert.Equal(("ASIO: Old 3+4 (not connected)", false), (lobby.SelectedDestination?.Label, lobby.IsAsio));
        Assert.Empty(_showComputer.Calls);
    }

    [Fact]
    public void Outputs_are_added_renamed_and_removed_in_the_show_with_undo()
    {
        var screen = Screen();

        screen.AddOutputCommand.Execute(null);
        Assert.Equal(["Main", "Lobby", "Output 2"], screen.Outputs.Select(o => o.Name));
        var added = screen.Outputs[2];
        added.Name = "Effects";
        added.Name = "Effects ";   // the same, trimmed: nothing to do
        added.Name = "main";        // Main is Main
        Assert.Equal(["Lobby", "Effects"], _rig.Session.Project.AudioOutputs.Select(o => o.Name));

        screen.Outputs[1].RemoveCommand.Execute(null);
        Assert.Equal(["Main", "Effects"], screen.Outputs.Select(o => o.Name));
        Assert.Same(added, screen.Outputs[1]);   // kept, so a name being typed isn't lost

        _rig.Session.Document.UndoLatest(null);
        Assert.Equal(["Main", "Lobby", "Effects"], screen.Outputs.Select(o => o.Name));
        _rig.Session.Document.UndoLatest(null);
        Assert.Equal("Output 2", screen.Outputs[2].Name);
        Assert.Empty(_showComputer.Calls);   // the show's, not the show computer's
    }

    [Fact]
    public void The_ASIO_driver_is_picked_from_the_show_computer_s_and_says_how_it_went()
    {
        var screen = Screen();
        Assert.True(screen.NoAsioDrivers);   // none installed: the screen says so

        _showComputer.Says(AudioSetupState.Empty with { AsioDrivers = ["Focusrite USB ASIO", "Broken ASIO"] });
        Assert.False(screen.NoAsioDrivers);
        Assert.Equal(["Off", "Focusrite USB ASIO", "Broken ASIO"], screen.AsioDrivers.Select(d => d.Label));
        Assert.Equal("Off", screen.SelectedAsioDriver?.Label);

        screen.SelectedAsioDriver = screen.AsioDrivers[1];
        Assert.Null(screen.Message);   // opened: the Status line says how it stands
        screen.SelectedAsioDriver = screen.AsioDrivers[2];
        Assert.Equal("Couldn't open Broken ASIO: no interface", screen.Message);
        Assert.Equal(["asio Focusrite USB ASIO", "asio Broken ASIO"], _showComputer.Calls);

        // Chosen on the show computer, where it's since been uninstalled: still shown, and not asked for again.
        _showComputer.Says(AudioSetupState.Empty with { AsioDriver = "Old ASIO", AsioStatus = "Not available: gone", AsioFaulted = true });
        Assert.Equal("Old ASIO (not installed)", screen.SelectedAsioDriver?.Label);
        Assert.Equal(("Not available: gone", true), (screen.AsioStatus, screen.AsioFaulted));
        Assert.Equal(2, _showComputer.Calls.Count);
    }
}
