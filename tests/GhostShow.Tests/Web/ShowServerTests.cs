using System.Net.Http.Json;
using System.Text.Json.Nodes;
using GhostShow.Audio;
using GhostShow.Core.Diagnostics;
using GhostShow.Core.Editing;
using GhostShow.Core.Engine;
using GhostShow.Core.Fixtures;
using GhostShow.Core.Model;
using GhostShow.Core.Playback;
using GhostShow.Core.Storage;
using GhostShow.Core.Timeline;
using GhostShow.Dmx;
using GhostShow.Server;
using GhostShow.Tests.Dmx;
using Microsoft.Extensions.Logging.Abstractions;

namespace GhostShow.Tests.Web;

/// <summary>The server on its own (docs/plan-remote.md, steps 5 and 7): no window, its own show thread.</summary>
public sealed class ShowServerTests : IDisposable
{
    readonly TempDirectory _config = new();
    readonly DedicatedShowThread _thread = new();
    readonly List<Exception> _unhandled = [];

    public ShowServerTests() => _thread.Unhandled += e => { lock (_unhandled) _unhandled.Add(e); };

    public void Dispose()
    {
        _thread.Dispose();
        _config.Dispose();
    }

    [Fact]
    public async Task Awaits_on_the_show_thread_come_back_to_it()
    {
        bool before = false, after = false;
        await await _thread.InvokeAsync(async () =>
        {
            before = _thread.IsCurrent;
            await Task.Delay(10);
            after = _thread.IsCurrent;
        });

        Assert.True(before && after);
    }

    [Fact]
    public async Task The_server_runs_with_no_window()
    {
        var session = new ShowSession(new ShowEngine(), new FixtureProfileLibrary(FixtureProfileLoader.LoadBuiltIn()), NullLogger<ShowSession>.Instance);
        session.Use(new Project { Name = "Haunt 2026", Timelines = [new ShowTimeline { Name = "Main", Length = TimeSpan.FromSeconds(30) }] });
        var audio = new AudioService(NullLogger.Instance, useNullDevice: true);
        var manager = new PlaybackManager(session.Engine, audio, new StopwatchClock());
        var settings = new MachineSettings { Remote = new RemoteSettings { Enabled = true, Port = FreePort() } };
        var services = new ShowServices(session, new OutputManager(session.Engine, NullLoggerFactory.Instance), manager,
                                        new PlaybackLoop(manager, NullLogger.Instance), audio, settings, new AppPaths(_config.Path),
                                        new RecentEventsLog(), new ShowThreadProbe(_thread), _thread, new FakeAdapterFinder());

        var server = await _thread.InvokeAsync(() => new ShowServer(services, NullLogger.Instance));
        await await _thread.InvokeAsync(() => server.StartAsync(server.Tick.Start));

        Assert.True(server.Remote.IsOn, server.Remote.Problem);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{settings.Remote.Port}/") };
        var paired = await http.PostAsJsonAsync("api/pair", new { pin = server.Remote.Server.Pairing.Pin, name = "iPad" }, TestContext.Current.CancellationToken);
        var token = (await paired.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["token"]!.GetValue<string>();
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{settings.Remote.Port}/api/live?token={token}"), TestContext.Current.CancellationToken);
        var hello = JsonNode.Parse(await NextRawAsync(socket, "hello"))!;
        Assert.Equal("Haunt 2026", hello["show"]!["name"]!.GetValue<string>());
        await Eventually.True(() => server.Tick.Count > 3, "the server ticks itself");

        Assert.True(await await _thread.InvokeAsync(server.ShutdownAsync));
        Assert.Empty(_unhandled);
    }

    [Fact]
    public async Task Choosing_an_ASIO_driver_saves_it_says_its_channels_and_how_it_stands()
    {
        var (server, settings, audio, _) = await AudioServerAsync(new Project());
        Assert.Equal(["Dante Virtual Soundcard"], server.Audio.State.AsioDrivers);
        Assert.Equal("", server.Audio.State.AsioStatus);

        Assert.Null(await await _thread.InvokeAsync(() => server.Audio.ChooseAsioAsync("Dante Virtual Soundcard")));

        Assert.Equal("Dante Virtual Soundcard", settings.Audio.AsioDriver);   // saved with this computer's settings
        Assert.Equal(("Open: 4 outputs · 48 kHz, 32-bit", false), (server.Audio.State.AsioStatus, server.Audio.State.AsioFaulted));
        Assert.Equal(4, server.Audio.State.AsioChannels.Count);   // to patch outputs to
        audio.Dispose();
    }

    [Fact]
    public async Task The_patch_panel_patches_the_show_s_outputs_on_this_computer_and_says_how_each_stands()
    {
        AudioOutput lobby = new() { Name = "Lobby" }, effects = new() { Name = "Effects" };
        var project = new Project
        {
            AudioOutputs = [lobby, effects],
            Timelines = [new ShowTimeline { Name = "Main", Tracks = [
                new TimelineTrack { Name = "Music", Kind = TrackKind.Audio, AudioOutput = lobby.Id },
                new TimelineTrack { Name = "Thunder", Kind = TrackKind.Audio },
                new TimelineTrack { Name = "Gone", Kind = TrackKind.Audio, AudioOutput = Guid.NewGuid() }] }],   // its output was removed
        };
        var (server, settings, audio, session) = await AudioServerAsync(project);
        await await _thread.InvokeAsync(() => server.Audio.ChooseAsioAsync("Dante Virtual Soundcard"));

        Assert.Null(await await _thread.InvokeAsync(() => server.Audio.PatchAsync(lobby.Id, "ASIO: Dante Virtual Soundcard 3+4")));
        await _thread.InvokeAsync(() =>
        {
            server.Audio.SetTrim(lobby.Id, 0.5);
            server.Audio.SetTrim(Guid.Empty, 0.9);   // Main's
            return true;
        });

        Assert.Equal(new AudioPatch(lobby.Id, "ASIO: Dante Virtual Soundcard 3+4", 0.5), settings.Audio.PatchOf(lobby.Id));   // this computer's
        Assert.Equal(0.9, settings.Audio.MainTrim);
        await Eventually.True(() => _thread.InvokeAsync(() => server.Audio.State.Outputs[1].Status.StartsWith("Connected")).Result, "the lobby's channels open");
        var rows = server.Audio.State.Outputs;
        Assert.Equal(["Main", "Lobby", "Effects"], rows.Select(r => r.Name));
        Assert.Equal((null, 0.9, "Main: Thunder, Main: Gone", false), (rows[0].Destination, rows[0].Trim, rows[0].UsedBy, rows[0].Missing));
        Assert.Equal(("ASIO: Dante Virtual Soundcard 3+4", 0.5, "Main: Music"), (rows[1].Destination, rows[1].Trim, rows[1].UsedBy));
        Assert.Equal(("Not patched: plays on Main", true, ""), (rows[2].Status, rows[2].Missing, rows[2].UsedBy));
        Assert.Empty(await _thread.InvokeAsync(() => server.Audio.Warnings.ToList()));   // nothing uses the effects output yet

        await await _thread.InvokeAsync(() => server.Audio.PatchAsync(lobby.Id, "Not plugged in"));
        Assert.Equal(["Audio output 'Lobby': Not connected: plays on Main. See Audio."], await _thread.InvokeAsync(() => server.Audio.Warnings.ToList()));
        Assert.Equal(0.5, settings.Audio.PatchOf(lobby.Id)!.Trim);   // repatching keeps its trim

        // Renamed in the show (here, undone, or on a device): the panel follows; the patch is by output, so it stays.
        await _thread.InvokeAsync(() =>
        {
            session.Document.Record("Rename output", () => lobby.Name = "Foyer", [ShowDocument.Shallow(lobby)]);
            return true;
        });
        Assert.Equal(("Foyer", "Not plugged in"), (server.Audio.State.Outputs[1].Name, server.Audio.State.Outputs[1].Destination));
        audio.Dispose();
    }

    /// <summary>A server for a show, with a stand-in ASIO interface of 4 channels, its Audio screen open.</summary>
    async Task<(ShowServer Server, MachineSettings Settings, AudioService Audio, ShowSession Session)> AudioServerAsync(Project project)
    {
        var session = new ShowSession(new ShowEngine(), new FixtureProfileLibrary(FixtureProfileLoader.LoadBuiltIn()), NullLogger<ShowSession>.Instance);
        session.Use(project);
        var audio = new AudioService(NullLogger.Instance, useNullDevice: true, new GhostShow.Audio.Asio.AsioDrivers(() => ["Dante Virtual Soundcard"],
                                     _ => new GhostShow.Tests.Audio.FakeAsio(4, 48000)));
        await audio.OpenAsync(null);
        var manager = new PlaybackManager(session.Engine, audio, new StopwatchClock());
        var settings = new MachineSettings();
        var services = new ShowServices(session, new OutputManager(session.Engine, NullLoggerFactory.Instance), manager,
                                        new PlaybackLoop(manager, NullLogger.Instance), audio, settings, new AppPaths(_config.Path),
                                        new RecentEventsLog(), new ShowThreadProbe(_thread), _thread, new FakeAdapterFinder());
        var server = await _thread.InvokeAsync(() => new ShowServer(services, NullLogger.Instance));
        await _thread.InvokeAsync(() =>
        {
            server.Audio.SetWatching(this, true);   // the Audio screen is open
            return true;
        });
        return (server, settings, audio, session);
    }

    static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static Task<string> NextRawAsync(System.Net.WebSockets.ClientWebSocket socket, string type) => RemoteServerTests.NextRawAsync(socket, type);
}
