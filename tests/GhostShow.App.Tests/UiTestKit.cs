using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GhostShow.App.ViewModels;
using GhostShow.Audio;
using GhostShow.Core.Diagnostics;
using GhostShow.Core.Engine;
using GhostShow.Core.Fixtures;
using GhostShow.Core.Playback;
using GhostShow.Core.Storage;
using GhostShow.Core.Timeline;
using GhostShow.Dmx;
using Microsoft.Extensions.Logging.Abstractions;
using GhostShow.Server;

namespace GhostShow.App.Tests;

/// <summary>The app on Avalonia's headless platform: real windows, layout and input, nothing on screen.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

/// <summary>
/// UI tests run on one shared headless UI thread. Each test runs its body there with <see cref="Run"/>; the body
/// drives a real <see cref="MainWindow"/> with mouse and keyboard input (see <see cref="WindowRig"/>).
/// </summary>
static class Ui
{
    static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder)));

    public static Task Run(Action body) => Session.Value.Dispatch(body, TestContext.Current.CancellationToken);
}

/// <summary>
/// The main window on a show built in code: an RGBW fixture at 20 and a dimmer at 10, and a "Main" timeline
/// with a lighting track (Red of the RGB fixture) and an audio track, open in the editor.
/// </summary>
sealed class WindowRig : IDisposable
{
    readonly string _config = Path.Combine(Path.GetTempPath(), "ghostshow-ui-tests", Guid.NewGuid().ToString("N"));
    readonly ShowThreadProbe _probe;

    /// <param name="serialInputs">Serial inputs with a stand-in port, for tests of commands arriving.</param>
    /// <param name="settings">This computer's settings to start with.</param>
    /// <param name="setUp">Changes the show before the window opens, e.g. to give it input devices.</param>
    /// <param name="serverOnItsOwnThread">
    /// The server on a thread of its own, as in the app. Otherwise it's on the UI thread, so a test can look at
    /// <see cref="Session"/> and the rest directly; on its own thread only through <see cref="ShowHost.InvokeAsync{T}"/>.
    /// </param>
    public WindowRig(GhostShow.Inputs.SerialInputs? serialInputs = null, MachineSettings? settings = null, Action<ShowSession>? setUp = null,
                     bool serverOnItsOwnThread = false)
    {
        IShowThread thread = serverOnItsOwnThread ? new DedicatedShowThread("test show") : UiShowThread.Instance;
        _probe = new ShowThreadProbe(thread);
        // Built-in profiles: starting the window loads the full library, which replaces whatever the session had.
        Session = new ShowSession(new ShowEngine(), new FixtureProfileLibrary(FixtureProfileLoader.LoadBuiltIn()), NullLogger<ShowSession>.Instance);
        Rgb = new FixtureInstance { Name = "Entry LED", ProfileId = "generic/rgbw", ModeName = "5 channel (dimmer first)", StartAddress = 20 };
        Session.Project.Fixtures.AddRange([new FixtureInstance { Name = "Fog", ProfileId = "generic/dimmer", ModeName = "1 channel", StartAddress = 10 }, Rgb]);
        var lighting = Session.Project.Timelines[0].Tracks[0];
        lighting.Channels.Add(new ChannelLane { Target = LaneTarget.FixtureControl(Rgb.Id, ChannelFunction.Red) });
        setUp?.Invoke(Session);
        Session.Apply();

        Audio = new AudioService(NullLogger.Instance, useNullDevice: true);
        Manager = new PlaybackManager(Session.Engine, Audio, new StopwatchClock());
        var services = new ShowServices(Session, new OutputManager(Session.Engine, NullLoggerFactory.Instance), Manager,
                                       new PlaybackLoop(Manager, NullLogger.Instance), Audio, settings ?? new MachineSettings(),
                                       new AppPaths(_config), new RecentEventsLog(), _probe, thread, new NoAdapters(), serialInputs);
        Window = new MainWindow { Width = 1400, Height = 820 };
        // The server and the window on its connection, as the app has them (docs/plan-remote.md, step 7).
        var show = serverOnItsOwnThread ? Wait(ShowHost.OnAsync(services, NullLogger.Instance)) : ShowHost.On(services, NullLogger.Instance);
        Host = new WindowHost(show, Window.StorageProvider, new Dialogs.SaveChangesDialogPrompt(Window), NullLogger<MainViewModel>.Instance);
        Window.Host = Host;
        Window.Show();
        Wait(show.StartAsync());
        Host.Connect();
        Pump(300);
        ViewModel.ShowEditor();
        Editor.PixelsPerSecond = 60;
        Pump(300);
    }

    public ShowSession Session { get; }
    public FixtureInstance Rgb { get; }
    public AudioService Audio { get; }
    public PlaybackManager Manager { get; }

    /// <summary>The open timeline's transport status.</summary>
    public PlaybackStatus Status => Manager.StatusOf(Editor.SelectedTimeline!.Id);
    public MainWindow Window { get; }
    public WindowHost Host { get; }

    /// <summary>The server: what a test does as a device, or as the show computer's own things, goes to it.</summary>
    public ShowServer Server => Host.Server;
    public MainViewModel ViewModel => Host.ViewModel;
    public TimelineEditorViewModel Editor => ViewModel.Timeline;
    public TimelineTrack Lighting => Shown.Project.Timelines[0].Tracks[0];

    /// <summary>
    /// The show the screens work on: the window's copy of the server's (<see cref="Session"/>), kept in step over its
    /// connection.
    /// </summary>
    public ShowSession Shown => ViewModel.ScreenSession;

    /// <summary>
    /// Changes the show as a screen does, through the document of the show the screens work on, so over the connection
    /// the server has it too; then lets it get there.
    /// </summary>
    public void Change(Action change, params object[] roots)
    {
        Shown.Document.Record("Set up the test", change, roots);
        Pump(50);
    }

    /// <summary>
    /// Over the connection, waits until the server has dealt with everything the window sent (an edit, an undo, a key)
    /// and the window has what came back. Clicks, drags and keys wait for it themselves. Without the connection,
    /// there's nothing to wait for.
    /// </summary>
    public void RoundTrip()
    {
        var answered = ViewModel.Connection.CatchUpAsync();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!answered.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(1);
        }
        Assert.True(answered.IsCompleted, "The server didn't answer in 5 seconds.");
        Pump(30);   // what arrived before the answer is waiting to be applied
    }

    /// <summary>
    /// The whole fixture library, as the first Lighting screen shown fetches it, fetched now: arriving later, it would
    /// rebuild the fixture rows (new objects, the same fixtures) in the middle of a test.
    /// </summary>
    public void LoadLibrary()
    {
        Wait(ViewModel.Connection.Library.LoadAsync());
        Pump(50);
    }

    /// <summary>Lets the UI thread work until this is done (5 s at most), and returns what it gave.</summary>
    public static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Lets the UI thread work until this is done (5 s at most).</summary>
    public static void Wait(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(10);
        Assert.True(task.IsCompleted, "Not done in 5 seconds.");
        task.GetAwaiter().GetResult();
    }

    /// <summary>Lets the UI thread catch up: layout, bindings, posted work.</summary>
    public static void Pump(int milliseconds = 100)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        do
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        } while (DateTime.UtcNow < until);
    }

    public T Find<T>(Func<T, bool>? where = null) where T : Visual =>
        Window.GetVisualDescendants().OfType<T>().First(c => where?.Invoke(c) ?? true);

    public Point CenterOf(Visual visual) => visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), Window)!.Value;

    public void Click(Point at, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.MouseDown(at, button, modifiers);
        Window.MouseUp(at, button, modifiers);
        Pump(50);
        RoundTrip();
    }

    public void DoubleClick(Point at)
    {
        Click(at);
        Click(at);
        Pump(100);
    }

    public void Drag(Point from, Point to, int steps = 8)
    {
        Window.MouseDown(from, MouseButton.Left);
        Pump(20);
        for (int i = 1; i <= steps; i++)
        {
            Window.MouseMove(from + (to - from) * ((double)i / steps));
            Pump(15);
        }
        Window.MouseUp(to, MouseButton.Left);
        Pump(100);
        RoundTrip();
    }

    public void Key(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        KeyDown(key, modifiers);
        Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Pump(20);
        RoundTrip();
    }

    /// <summary>Presses a key without letting go, as when it's held down (again: as when it repeats).</summary>
    public void KeyDown(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPress(key, modifiers, PhysicalKey.None, null);
        Pump(80);
        RoundTrip();
    }

    public void Type(string text)
    {
        Window.KeyTextInput(text);
        Pump(50);
    }

    // ---- the timeline canvas ----

    public Controls.TimelineCanvas Canvas => Find<Controls.TimelineCanvas>();

    /// <summary>
    /// A point in a timeline row at a time: at a level (0 = bottom, 1 = top) of an expanded lighting row's envelopes,
    /// or, without one, half way down the row.
    /// </summary>
    public Point At(TimelineRow row, double seconds, double? level = null) =>
        Canvas.TranslatePoint(new Point(seconds * Editor.PixelsPerSecond,
                                        level is { } l ? Controls.TimelineCanvas.LevelY(row, l * 255) : Controls.TimelineCanvas.RulerHeight + row.Top + row.Height / 2),
                              Window)!.Value;

    public TimelineRow TrackRow(string name) => Editor.Rows.First(r => r.Track.Name == name);

    /// <summary>Clicks a menu item with the mouse, on the popup it's shown in (a menu is its own surface).</summary>
    public void ClickMenuItem(MenuItem item)
    {
        var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException($"'{item.Header}' isn't shown.");
        var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(at, MouseButton.Left);
        popup.MouseUp(at, MouseButton.Left);
        Pump();
    }

    /// <summary>An item of the canvas's last right-click menu (or of one of its submenus), by its header.</summary>
    public MenuItem MenuItem(string header)
    {
        IEnumerable<MenuItem> All(IEnumerable<object?> items) => items.OfType<MenuItem>().SelectMany(i => All(i.Items).Prepend(i));
        return All(Canvas.LastMenu?.Items ?? throw new InvalidOperationException("No menu is open.")).First(i => i.Header as string == header);
    }

    /// <summary>The close warning, once it's open (quitting asks the show's thread what's live first).</summary>
    public Dialogs.CloseDialog? CloseDialog()
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        Dialogs.CloseDialog? dialog;
        while ((dialog = Window.OwnedWindows.OfType<Dialogs.CloseDialog>().FirstOrDefault()) is null && DateTime.UtcNow < until) Pump(10);
        return dialog;
    }

    public void Dispose()
    {
        // Quit, as File → Exit does: the close warning, shown every time once the show's thread has said what's live, is
        // answered "Quit" (without saving), so the show stops before the next test starts.
        if (Window.IsVisible)
        {
            var quitting = Window.QuitAsync();
            CloseDialog()?.Close(SaveChoice.DontSave);
            Wait(quitting);
        }
        if (!Host.Show.IsStopped) Wait(Host.Show.ShutdownAsync());   // the window was closed: the show ran on
        Audio.Dispose();
        _probe.Dispose();
        if (Directory.Exists(_config)) Directory.Delete(_config, recursive: true);
    }
}
