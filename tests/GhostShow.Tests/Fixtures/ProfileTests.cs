using System.Xml.Linq;
using GhostShow.Core.Fixtures;
using GhostShow.Core.Storage;

namespace GhostShow.Tests.Fixtures;

public class BuiltInProfileTests
{
    [Fact]
    public void Every_built_in_profile_loads_and_validates()
    {
        var profiles = FixtureProfileLoader.LoadBuiltIn();

        Assert.Contains(profiles, p => p.Id == "generic/rgbw");
        Assert.All(profiles, p => Assert.Empty(FixtureProfileValidator.Validate(p)));
    }

    [Fact]
    public void The_SHEHDS_beam_bar_has_every_mode_its_manual_lists_starting_mid_tilt()
    {
        var bar = FixtureProfileLoader.LoadBuiltIn().Single(p => p.Id == "shehds/led-beam-bar-10x40w-rgbw");

        Assert.Equal(FixtureCategory.MovingHead, bar.EffectiveCategory);
        Assert.Equal([5, 7, 14, 18, 42, 54], bar.Modes.Select(m => m.Channels.Count));
        Assert.All(bar.Modes, m => Assert.Equal((ChannelFunction.Tilt, 128), (m.Channels[0].Function, m.Channels[0].DefaultValue)));
        var full = bar.Modes.Single(m => m.Name == "54 channel");
        Assert.Equal(["Total dimming", "Red", "White 10"], new[] { full.Channels[2].Name, full.Channels[4].Name, full.Channels[53].Name });
        Assert.Equal(11, full.Channels.Count(c => c.Function == ChannelFunction.Red));   // the bar's, then each module's
    }

    [Fact]
    public void The_SHEHDS_8x12W_beam_bar_has_both_modes_its_manual_lists_starting_mid_tilt()
    {
        var bar = FixtureProfileLoader.LoadBuiltIn().Single(p => p.Id == "shehds/led-beam-bar-8x12w-rgbw");

        Assert.Equal(FixtureCategory.MovingHead, bar.EffectiveCategory);
        Assert.Equal([9, 38], bar.Modes.Select(m => m.Channels.Count));
        Assert.All(bar.Modes, m => Assert.Equal((ChannelFunction.Tilt, 128), (m.Channels[0].Function, m.Channels[0].DefaultValue)));
        Assert.All(bar.Modes, m => Assert.Equal(("Total dimming", ChannelFunction.Intensity), (m.Channels[4].Name, m.Channels[4].Function)));
        var full = bar.Modes.Single(m => m.Name == "38 channel");
        Assert.Equal(["Strobe", "Red 1", "White 8"], new[] { full.Channels[5].Name, full.Channels[6].Name, full.Channels[37].Name });
        Assert.Equal(8, full.Channels.Count(c => c.Function == ChannelFunction.Red));   // one per module; the first is the bar's Red
    }

    [Fact]
    public void Profile_json_round_trips()
    {
        var original = TestProfiles.Spot;

        var copy = FixtureProfileLoader.ParseJson(FixtureProfileLoader.ToJson(original));

        Assert.Equal(original.Id, copy.Id);
        Assert.Equal(ChannelFunction.Shutter, copy.Modes[0].Channels[1].Function);
        Assert.Equal(32, copy.Modes[0].Channels[1].DefaultValue);
    }

    [Theory]
    [InlineData("""{ "model": "No id", "modes": [] }""")]
    [InlineData("""{ "id": "x", "model": "Bad function", "modes": [ { "name": "1", "channels": [ { "name": "A", "function": "Smoke" } ] } ] }""")]
    [InlineData("not json")]
    public void Malformed_profile_json_is_rejected_with_a_message(string json)
    {
        var ex = Assert.Throws<InvalidDataException>(() => FixtureProfileLoader.ParseJson(json));
        Assert.False(string.IsNullOrEmpty(ex.Message));
    }

    [Fact]
    public void Profile_without_modes_or_channels_fails_validation()
    {
        var profile = new FixtureProfile
        {
            Id = "x/y", Model = "Y",
            Modes = [new FixtureMode { Name = "Empty", Channels = [] }, new FixtureMode { Name = "empty", Channels = [] }],
        };

        var problems = FixtureProfileValidator.Validate(profile);

        Assert.Contains(problems, p => p.Contains("no channels"));
        Assert.Contains(problems, p => p.Contains("more than one mode"));
    }

    [Fact]
    public void Broken_profile_files_are_listed_and_do_not_stop_the_others_loading()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("good.json"), FixtureProfileLoader.ToJson(TestProfiles.Rgbw));
        File.WriteAllText(dir.File("bad.json"), "{ nope");
        File.WriteAllText(dir.File("notes.txt"), "ignored");
        var profiles = new List<FixtureProfile>();
        var errors = new List<ProfileLoadError>();

        FixtureProfileLoader.LoadDirectory(dir.Path, profiles, errors);

        Assert.Single(profiles);
        Assert.EndsWith("bad.json", Assert.Single(errors).Source);
    }

    [Fact]
    public void Same_fixture_from_two_sources_is_listed_once_but_both_ids_still_resolve()
    {
        var installed = new FixtureProfile { Id = "qlcplus/Elation/SIXPAR 200 IP", Manufacturer = "Elation", Model = "SIXPAR 200 IP", Modes = TestProfiles.Rgbw.Modes };
        var downloaded = new FixtureProfile { Id = "qlcplus/Elation/SIXPAR 200IP", Manufacturer = "Elation", Model = "SIXPAR 200IP", Modes = TestProfiles.Rgbw.Modes };

        var library = new FixtureProfileLibrary([installed, downloaded]);

        Assert.Same(downloaded, Assert.Single(library.Profiles));
        Assert.Same(installed, library.Find(installed.Id));
    }

    [Fact]
    public void Later_sources_replace_profiles_with_the_same_id()
    {
        var replacement = new FixtureProfile { Id = "TEST/RGBW", Model = "Mine", Modes = TestProfiles.Rgbw.Modes };

        var library = new FixtureProfileLibrary([TestProfiles.Rgbw, replacement]);

        Assert.Equal("Mine", library.Find("test/rgbw")!.Model);
    }
}

public class QlcFixtureImporterTests
{
    const string Eurolite = """
        <?xml version='1.0' encoding='UTF-8'?>
        <!DOCTYPE FixtureDefinition>
        <FixtureDefinition xmlns="http://www.qlcplus.org/FixtureDefinition">
         <Manufacturer>Eurolite</Manufacturer>
         <Model>LED PARty RGBW</Model>
         <Type>Color Changer</Type>
         <Channel Name="Red" Preset="IntensityRed"/>
         <Channel Name="Green" Preset="IntensityGreen"/>
         <Channel Name="Blue" Preset="IntensityBlue"/>
         <Channel Name="White" Preset="IntensityWhite"/>
         <Channel Name="Dimmer" Preset="IntensityDimmer"/>
         <Channel Name="Shutter">
          <Group Byte="0">Shutter</Group>
          <Capability Min="0" Max="7">Closed</Capability>
          <Capability Min="8" Max="15" Preset="ShutterOpen">Open</Capability>
          <Capability Min="16" Max="255">Strobe</Capability>
         </Channel>
         <Channel Name="Pan" Default="127"><Group Byte="0">Pan</Group></Channel>
         <Channel Name="Pan fine"><Group Byte="1">Pan</Group></Channel>
         <Mode Name="6 Channel">
          <Channel Number="1">Green</Channel>
          <Channel Number="0">Red</Channel>
          <Channel Number="2">Blue</Channel>
          <Channel Number="3">White</Channel>
          <Channel Number="4">Dimmer</Channel>
          <Channel Number="5">Shutter</Channel>
         </Mode>
         <Mode Name="Pan only">
          <Channel Number="0">Pan</Channel>
          <Channel Number="1">Pan fine</Channel>
         </Mode>
        </FixtureDefinition>
        """;

    static FixtureProfile Import(string xml) => QlcFixtureImporter.Import(XDocument.Parse(xml));

    [Fact]
    public void Identity_comes_from_manufacturer_and_model()
    {
        var profile = Import(Eurolite);

        Assert.Equal("qlcplus/Eurolite/LED PARty RGBW", profile.Id);
        Assert.Equal("Color Changer", profile.Type);
    }

    [Fact]
    public void Mode_channels_are_in_dmx_order_with_functions_from_presets_and_groups()
    {
        var mode = Import(Eurolite).FindMode("6 Channel")!;

        Assert.Equal(["Red", "Green", "Blue", "White", "Dimmer", "Shutter"], mode.Channels.Select(c => c.Name));
        Assert.Equal([ChannelFunction.Red, ChannelFunction.Green, ChannelFunction.Blue, ChannelFunction.White,
                      ChannelFunction.Intensity, ChannelFunction.Shutter], mode.Channels.Select(c => c.Function));
    }

    [Fact]
    public void Shutter_defaults_to_open_and_explicit_defaults_are_kept()
    {
        var profile = Import(Eurolite);

        Assert.Equal(8, profile.FindMode("6 Channel")!.Channels[5].DefaultValue);
        Assert.Equal(127, profile.FindMode("Pan only")!.Channels[0].DefaultValue);
    }

    [Fact]
    public void Pan_and_tilt_fine_channels_and_their_travel_in_degrees_are_imported()
    {
        var mode = Import(Eurolite).FindMode("Pan only")!;
        Assert.Equal((ChannelFunction.Pan, ChannelFunction.PanFine), (mode.Channels[0].Function, mode.Channels[1].Function));
        Assert.Null(mode.Channels[0].RangeDegrees);   // the file doesn't say

        string withFocus = Eurolite.Replace("</FixtureDefinition>", "<Physical><Focus Type=\"Head\" PanMax=\"540\" TiltMax=\"0\"/></Physical></FixtureDefinition>");
        var pan = Import(withFocus).FindMode("Pan only")!.Channels;
        Assert.Equal((540.0, 540.0), (pan[0].RangeDegrees, pan[1].RangeDegrees));
    }

    [Fact]
    public void Mode_using_an_undefined_channel_is_rejected()
    {
        string broken = Eurolite.Replace("<Channel Number=\"5\">Shutter</Channel>", "<Channel Number=\"5\">Fog</Channel>");

        var ex = Assert.Throws<InvalidDataException>(() => Import(broken));
        Assert.Contains("Fog", ex.Message);
    }

    [Fact]
    public void Non_fixture_xml_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => Import("<Workspace/>"));
    }

    /// <summary>Runs only where QLC+ is installed: every shipped definition should import and validate.</summary>
    [Fact]
    public void Every_installed_QLC_plus_fixture_imports()
    {
        // QLC+'s per-user folder can be there, with a few fixtures or none, without QLC+: only a whole library is tested.
        string? directory = AppPaths.QlcPlusFixtureDirectories.FirstOrDefault(d =>
            Directory.Exists(d) && Directory.EnumerateFiles(d, "*.qxf", SearchOption.AllDirectories).Take(1000).Count() == 1000);
        Assert.SkipWhen(directory is null, "QLC+ isn't installed on this machine.");
        var profiles = new List<FixtureProfile>();
        var errors = new List<ProfileLoadError>();

        FixtureProfileLoader.LoadDirectory(directory!, profiles, errors);

        Assert.True(profiles.Count > 1000, $"only {profiles.Count} imported");
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Take(10)));
    }
}
