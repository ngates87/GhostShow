using Avalonia.Threading;
using GhostShow.App.ViewModels;
using GhostShow.Core.Fixtures;
using GhostShow.Core.Model;
using GhostShow.Core.Timeline;
using GhostShow.Server;
using Microsoft.Extensions.Logging;

namespace GhostShow.App;

/// <summary>
/// Developer hook for measuring UI responsiveness under load (docs/performance.md). Never active otherwise.
/// - GHOSTSHOW_UI_LOAD_TEST=1: the app opens on the DMX monitor and a worker thread changes all 512 channels of the
///   first universe ~1,000 times a second.
/// - GHOSTSHOW_UI_LOAD_TEST=timeline: a busy show (20 RGBW fixtures, a 60 s looping timeline with 2,000 fades) is
///   opened on the server as a new, unsaved show, so nothing is saved over the show that was open, and reaches the
///   window over its connection as any other show would; the window opens it on the Timeline screen and plays it, and
///   every 2 s moves a lighting point through the editor (an undoable edit, sent to the server, which recompiles it),
///   as during editing while playing.
/// Either way, how long work waits for the UI thread, and for the show's thread, is logged every 30 s.
/// </summary>
sealed class UiLoadTest(WindowHost host, ILogger logger) : IDisposable
{
    public const string EnvironmentVariable = "GHOSTSHOW_UI_LOAD_TEST";

    readonly CancellationTokenSource _stop = new();
    readonly ShowThreadProbe _ui = new(UiShowThread.Instance);   // the server's own probe measures the show's thread

    static string? Mode => Environment.GetEnvironmentVariable(EnvironmentVariable);

    public static bool IsRequested => Mode is "1" or "timeline";

    MainViewModel ViewModel => host.ViewModel;

    public async Task StartAsync()
    {
        if (Mode == "timeline") await StartTimelineAsync();
        else StartChannels();
        _ = Task.Run(ReportAsync);   // runs until the window closes
    }

    void StartChannels()
    {
        var engine = host.Server.Services.Session.Engine;
        logger.LogWarning("UI load test running: all 512 channels of universe {Universe} are being changed continuously.", engine.Universes[0]);
        ViewModel.ShowEditor();
        ViewModel.CurrentPage = Page.Monitor;
        Task.Factory.StartNew(() =>
        {
            int universe = engine.Universes[0], step = 0;
            while (!_stop.IsCancellationRequested)
            {
                step++;
                for (int address = 1; address <= 512; address++) engine.SetChannel(universe, address, (address * 7 + step) & 0xFF);
                Thread.Sleep(1);
            }
        }, TaskCreationOptions.LongRunning);
    }

    async Task StartTimelineAsync()
    {
        var random = new Random(1);
        var project = BusyShow(random);
        await await host.Server.Services.Thread.InvokeAsync(() => host.Server.Files.UseAsync(project));   // no folder: never auto-saved
        await ViewModel.Connection.CatchUpAsync();   // the window has it: what the server sent before this answer
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

        var timeline = ViewModel.ScreenSession.Project.Timelines.Single();   // the window's copy
        ViewModel.ShowEditor();
        ViewModel.Timeline.Reload();
        ViewModel.Playback.PlayPauseCommand.Execute(null);
        logger.LogWarning("UI load test running: playing a 2,000-event timeline on the Timeline screen, editing it every 2 s.");

        var points = timeline.Tracks.SelectMany(t => t.Events.OfType<LightingClip>()).SelectMany(c => c.Lanes).SelectMany(l => l.Points).ToList();
        int edits = 0;
        var editTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Normal, (_, _) =>
        {
            ViewModel.Timeline.SelectPoint(points[random.Next(points.Count)], additive: false);
            ViewModel.Timeline.MoveSelectedPoints(TimeSpan.FromSeconds(random.Next(2) == 0 ? 0.5 : -0.5), random.Next(-20, 21));
            if (++edits == 1) logger.LogWarning("UI load test: the first edit was made; {Points} points to pick from.", points.Count);
        });
        editTimer.Start();
        _stop.Token.Register(() => Dispatcher.UIThread.Post(editTimer.Stop));
    }

    /// <summary>The busy show: 20 RGBW fixtures and one looping 60 s timeline with 2,000 fades across four lighting tracks.</summary>
    static Project BusyShow(Random random)
    {
        var project = new Project();
        for (int i = 0; i < 20; i++)
            project.Fixtures.Add(new FixtureInstance { Name = $"Par {i + 1}", ProfileId = "generic/rgbw", ModeName = "5 channel (dimmer first)", StartAddress = 1 + i * 5 });

        ChannelFunction[] controls = [ChannelFunction.Intensity, ChannelFunction.Red, ChannelFunction.Green, ChannelFunction.Blue, ChannelFunction.White];
        var tracks = Enumerable.Range(0, 4).Select(i => new TimelineTrack { Name = $"Lighting {i + 1}", Kind = TrackKind.Lighting }).ToList();
        for (int i = 0; i < 2000; i++)
            tracks[i % tracks.Count].Events.Add(new LevelsEvent
            {
                FixtureId = project.Fixtures[random.Next(project.Fixtures.Count)].Id,
                Start = TimeSpan.FromSeconds(random.NextDouble() * 54),
                Fade = TimeSpan.FromSeconds(random.Next(6)),
                Levels = controls.Take(random.Next(1, 6)).Select(c => new Level((byte)random.Next(256), Control: c)).ToList(),
            });
        var timeline = new ShowTimeline { Name = "Load test", Length = TimeSpan.FromSeconds(60), Loop = true, Tracks = [.. tracks] };
        LevelEventConversion.Upgrade(timeline);   // lighting as the editor stores it: blocks holding each channel's points
        project.Timelines = [timeline];
        return project;
    }

    async Task ReportAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
        {
            var ui = _ui.Snapshot();
            var show = host.Server.Services.Probe.Snapshot();
            logger.LogWarning("UI load test: UI thread wait p50 {P50:0.0} ms, p95 {P95:0.0} ms, max {Max:0.0} ms over the last {Seconds} s; "
                              + "show thread p50 {ShowP50:0.0} ms, p95 {ShowP95:0.0} ms, max {ShowMax:0.0} ms.",
                              ui.P50Ms, ui.P95Ms, ui.MaxMs, ui.Samples / 10, show.P50Ms, show.P95Ms, show.MaxMs);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ui.Dispose();
    }
}
