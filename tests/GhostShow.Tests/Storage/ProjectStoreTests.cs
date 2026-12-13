using GhostShow.Core.Fixtures;
using GhostShow.Core.Inputs;
using GhostShow.Core.Model;
using GhostShow.Core.Storage;
using GhostShow.Core.Timeline;

namespace GhostShow.Tests.Storage;

public class ProjectStoreTests : IDisposable
{
    readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Missing_file_is_reported_not_thrown()
    {
        var result = await ProjectStore.LoadAsync(_dir.File("nope.json"), TestContext.Current.CancellationToken);

        Assert.Null(result.Project);
        Assert.Contains("nope.json", result.Error);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{ "fixtures": "should be a list" }""")]
    public void Malformed_show_is_reported_not_thrown(string json)
    {
        var result = ProjectStore.FromJson(json);

        Assert.Null(result.Project);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void Show_from_a_newer_version_is_refused_with_an_explanation()
    {
        var result = ProjectStore.FromJson("""{ "version": 99 }""");

        Assert.Null(result.Project);
        Assert.Contains("newer", result.Error);
    }

    [Fact]
    public void Version_1_show_keeps_its_scenes_and_hands_back_its_output_assignments()
    {
        const string version1 = """
            {
              "Version": 1,
              "Name": "Demo Haunt",
              "Scenes": [ { "Name": "Lightning Room", "DurationMs": 8000, "Loop": true, "Tracks": [] } ],
              "Universes": [ { "Number": 0, "Name": "Main", "Output": { "type": "openDmx", "Port": "/dev/ttyUSB0", "SerialNumber": "AB0PFDWZ" } } ]
            }
            """;

        var result = ProjectStore.FromJson(version1);

        Assert.Equal("Lightning Room", Assert.Single(result.Project!.Timelines).Name);
        Assert.Equal(Project.CurrentSchemaVersion, result.Project.Version);
        var binding = Assert.Single(result.MigratedOutputs);
        Assert.Equal(new OutputBinding(1, new OpenDmxDeviceConfig("/dev/ttyUSB0", "AB0PFDWZ")), binding);   // universes now count from 1
    }

    [Fact]
    public void Version_2_show_numbered_from_0_is_renumbered_from_1_everywhere()
    {
        const string version2 = """
            {
              "version": 2,
              "universes": [ { "number": 0, "name": "Universe 0" }, { "number": 1, "name": "Back rooms" } ],
              "fixtures": [ { "name": "Par", "profileId": "generic/dimmer", "modeName": "1 channel", "universe": 1, "startAddress": 5 } ],
              "scenes": [ { "name": "S", "tracks": [ { "type": "channel", "universe": 0, "channel": 3,
                                                         "keyframes": [ { "timeMs": 0, "value": 0 }, { "timeMs": 1000, "value": 200 } ] } ] } ]
            }
            """;

        var project = ProjectStore.FromJson(version2).Project!;

        Assert.Equal([(1, "Universe 1"), (2, "Back rooms")], project.Universes.Select(u => (u.Number, u.Name)));
        Assert.Equal(2, project.Fixtures[0].Universe);
        var clip = Assert.IsType<LightingClip>(Assert.Single(project.Timelines[0].Tracks[0].Events));   // keyframes → points in a block
        Assert.Equal(LaneTarget.Raw(1, 3), Assert.Single(clip.Lanes).Target);
        Assert.Equal(Project.CurrentSchemaVersion, project.Version);
    }

    [Fact]
    public void Old_show_without_a_universe_list_gets_universe_1()
    {
        var project = ProjectStore.FromJson("""{ "version": 1, "scenes": [] }""").Project!;

        Assert.Equal([1], project.Universes.Select(u => u.Number));
    }

    [Fact]
    public void Current_show_is_not_renumbered()
    {
        var project = ProjectStore.FromJson("""{ "version": 3, "universes": [ { "number": 1, "name": "Main" } ] }""").Project!;

        Assert.Equal(1, Assert.Single(project.Universes).Number);
    }

    [Fact]
    public void New_shows_start_with_universe_1()
    {
        Assert.Equal([1], new Project().Universes.Select(u => u.Number));
        Assert.Equal(1, new FixtureInstance().Universe);
    }

    [Fact]
    public void Version_4_single_file_show_keeps_its_timelines()
    {
        var result = ProjectStore.FromJson("""{ "version": 4, "timelines": [ { "name": "A", "loop": true, "tracks": [ { "name": "L", "kind": "Lighting" } ] } ] }""");

        Assert.True(result.IsSingleFileShow);
        Assert.Equal(4, result.FileVersion);
        var timeline = Assert.Single(result.Project!.Timelines);
        Assert.Equal(("A", true, "L"), (timeline.Name, timeline.Loop, timeline.Tracks[0].Name));
    }

    [Fact]
    public void Version_7_show_s_serial_triggers_listen_to_one_serial_device()
    {
        var project = ProjectStore.FromJson("""
            { "version": 7, "buttons": [
              { "name": "Scare", "triggers": [ { "source": "serial", "address": "BTN24" }, { "source": "keyboard", "address": "F5" } ] },
              { "name": "Other", "triggers": [ { "source": "serial", "address": "BTN25" } ] } ] }
            """).Project!;

        var device = Assert.IsType<SerialInputDevice>(Assert.Single(project.Inputs));
        Assert.Equal((LegacySerialTriggers.DeviceName, 9600), (device.Name, device.BaudRate));
        Assert.Equal([device.Id, null, device.Id], project.Buttons.SelectMany(b => b.Triggers).Select(t => t.Input));
    }

    [Fact]
    public void Version_8_show_s_triggers_learned_from_a_command_with_a_value_listen_to_its_input_at_that_value()
    {
        var project = ProjectStore.FromJson("""
            { "version": 8, "buttons": [ { "name": "Scare", "triggers": [
              { "source": "serial", "address": "BTN24=On" }, { "source": "serial", "address": "GO" }, { "source": "keyboard", "address": "F5" } ] } ] }
            """).Project!;

        Assert.Equal([("BTN24", "On"), ("GO", null), ("F5", null)], project.Buttons[0].Triggers.Select(t => (t.Address, t.Value)));
    }

    [Fact]
    public void Input_devices_and_the_device_a_trigger_listens_to_are_saved()
    {
        var device = new SerialInputDevice { Name = "Ethereal FX", BaudRate = 57600 };
        var project = new Project
        {
            Inputs = [device],
            Buttons = [new ShowButton { Name = "Scare", Triggers = [new InputTrigger { Source = InputTrigger.Serial, Input = device.Id, Address = "BTN24" }] }],
        };

        var loaded = ProjectStore.FromJson(ProjectStore.ToJson(project)).Project!;

        var back = Assert.IsType<SerialInputDevice>(Assert.Single(loaded.Inputs));
        Assert.Equal((device.Id, "Ethereal FX", 57600), (back.Id, back.Name, back.BaudRate));
        Assert.Equal(device.Id, loaded.Buttons.Single().Triggers.Single().Input);
    }

    [Fact]
    public void Show_json_does_not_contain_the_timelines()
    {
        Assert.DoesNotContain("timelines", ProjectStore.ToJson(new Project()), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
#pragma warning disable CS0618   // the old field, as an older show has it
    public void Before_version_10_audio_tracks_that_named_their_device_play_on_outputs_named_after_it()
    {
        static TimelineTrack Track(string? device) => new() { Kind = TrackKind.Audio, AudioDevice = device };
        var project = new Project { Timelines = [
            new ShowTimeline { Name = "A", Tracks = [Track("USB Interface"), Track(null)] },
            new ShowTimeline { Name = "B", Tracks = [Track("USB Interface"), Track(" ")] }] };

        LegacyAudioDevices.Apply(project);   // as a show folder's timelines are read

        var output = Assert.Single(project.AudioOutputs);   // one per device, however many tracks used it
        Assert.Equal(("USB Interface", LegacyAudioDevices.IdFor("USB Interface")), (output.Name, output.Id));
        Assert.True(LegacyAudioDevices.IsDevice(output));
        var tracks = project.Timelines.SelectMany(t => t.Tracks).ToList();
        Assert.Equal([output.Id, null, output.Id, null], tracks.Select(t => t.AudioOutput));   // none (or blank): Main
        Assert.All(tracks, t => Assert.Null(t.AudioDevice));
        Assert.True(project.Timelines.All(t => t.HasUnsavedChanges), "saved in the new form");
        Assert.Equal(LegacyAudioDevices.IdFor("USB Interface"), LegacyAudioDevices.IdFor("USB Interface"));   // the same every time
        Assert.NotEqual(LegacyAudioDevices.IdFor("USB Interface"), LegacyAudioDevices.IdFor("Speakers"));
    }
#pragma warning restore CS0618

    [Fact]
    public void Audio_outputs_are_saved_with_the_show()
    {
        var lobby = new AudioOutput { Name = "Lobby" };

        var loaded = ProjectStore.FromJson(ProjectStore.ToJson(new Project { AudioOutputs = [lobby] })).Project!;

        var back = Assert.Single(loaded.AudioOutputs);
        Assert.Equal((lobby.Id, "Lobby"), (back.Id, back.Name));
    }

    [Fact]
    public void An_older_show_s_device_outputs_are_patched_to_those_devices_on_this_computer_once()
    {
        var usb = new AudioOutput { Id = LegacyAudioDevices.IdFor("USB Interface"), Name = "USB Interface" };
        var lobby = new AudioOutput { Name = "Lobby" };
        var project = new Project { AudioOutputs = [usb, lobby] };
        var settings = new MachineSettings();

        Assert.True(LegacyAudioDevices.CarryOver(project, settings));   // the show plays as it did
        Assert.Equal(new AudioPatch(usb.Id, "USB Interface"), settings.Audio.PatchOf(usb.Id));
        Assert.Null(settings.Audio.PatchOf(lobby.Id));   // one made in this version is patched by hand
        Assert.False(LegacyAudioDevices.CarryOver(project, settings));

        settings.Audio = settings.Audio.WithPatch(usb.Id, new AudioPatch(usb.Id, "ASIO: Dante Virtual Soundcard 1+2"));
        Assert.False(LegacyAudioDevices.CarryOver(project, settings));   // repatched here: kept
        Assert.Equal("ASIO: Dante Virtual Soundcard 1+2", settings.Audio.PatchOf(usb.Id)!.Destination);

        usb.Name = "Stage";   // renamed: the show's own output now, patched by hand like any other
        Assert.False(LegacyAudioDevices.CarryOver(project, new MachineSettings()));
    }
}
