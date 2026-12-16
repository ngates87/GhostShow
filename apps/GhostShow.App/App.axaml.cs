using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using GhostShow.App.ViewModels;
using GhostShow.Core.Diagnostics;
using GhostShow.Core.Storage;
using GhostShow.Server;
using Microsoft.Extensions.Logging;

namespace GhostShow.App;

/// <summary>
/// Composition root: starts the show computer's server on its own thread (<see cref="ShowHost"/>, from GhostShow.Server),
/// a window on it (<see cref="WindowHost"/>), and the tray icon. The show runs whether or not a window is open
/// (docs/plan-remote.md, step 7 part 5): closing the window closes only the window; the tray icon opens one again,
/// as starting GhostShow again does, and Quit stops the show. The window appears at once; machine settings and the
/// profile library load asynchronously, so nothing slow runs on the UI thread.
/// </summary>
public partial class App : Application
{
    /// <summary>Starts with only the tray icon: the show runs, and a window opens when asked for.</summary>
    public const string BackgroundArgument = "--background";

    static readonly TimeSpan CrashLoop = TimeSpan.FromSeconds(30);

    readonly RecentEventsLog _recentEvents = new();
    ILoggerFactory? _loggerFactory;
    ILogger? _logger;
    IClassicDesktopStyleApplicationLifetime? _desktop;
    ShowHost? _show;
    MainWindow? _window;
    readonly StartAtLogin? _startAtLogin = StartAtLogin.ForThisComputer();
    string? _forNextWindow;   // a problem the next window opened says: settings that didn't load, the last window breaking
    DateTime _lastCrash = DateTime.MinValue;

    /// <summary>This copy's hold on being the only GhostShow running (null in tests and previews).</summary>
    public SingleInstance? SingleInstance { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;   // the show outlives its windows: Quit ends it
            if (desktop.Args?.Contains(BackgroundArgument) != true) OpenWindow();
            // Another copy was started: it quits, and this one's window comes forward (or opens) instead.
            if (SingleInstance is { } instance) instance.ShowRequested += () => Dispatcher.UIThread.Post(OpenWindow);
            _ = new WindowCrashGuard(() => _window, WindowCrashed);
            desktop.Exit += (_, _) => _loggerFactory?.Dispose();
            StartAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>async void: this is the app's top-level startup, so there is no caller to return a Task to.</summary>
    async void StartAsync()
    {
        _loggerFactory = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(LogLevel.Information)
            .AddProvider(_recentEvents)
            .AddSimpleConsole(options => { options.SingleLine = true; options.TimestampFormat = "HH:mm:ss "; }));
        _logger = _loggerFactory.CreateLogger<MainViewModel>();
        Controls.TimelineCanvas.Log = _loggerFactory.CreateLogger<Controls.TimelineCanvas>();

        // The show computer's server, on a thread of its own (docs/plan-remote.md, step 7 part 4).
        var (show, settingsError) = await ShowHost.CreateAsync(_loggerFactory, AppPaths.Default, _recentEvents);
        _forNextWindow = settingsError;
        await show.StartAsync();
        _show = show;
        AddTrayIcon();
        if (_window is { } window) await AttachAsync(window);
    }

    /// <summary>Opens the window, or brings it to the front if it's open.</summary>
    void OpenWindow()
    {
        if (_desktop is null) return;
        if (_window is { } open)
        {
            open.BringToFront();
            return;
        }
        var window = new MainWindow();
        _window = window;
        _desktop.MainWindow = window;
        window.Closed += (_, _) =>
        {
            if (_window == window) _window = null;
        };
        window.ShowStopped += () => _desktop.Shutdown();
        window.Show();
        if (_show is not null) _ = AttachAsync(window);
    }

    async Task AttachAsync(MainWindow window)
    {
        var host = new WindowHost(_show!, window.StorageProvider, new Dialogs.SaveChangesDialogPrompt(window), _logger!, _startAtLogin);
        window.Host = host;
        host.Connect(_forNextWindow);
        _forNextWindow = null;

        if (UiLoadTest.IsRequested)
        {
            var loadTest = new UiLoadTest(host, _loggerFactory!.CreateLogger<UiLoadTest>());
            window.Closing += (_, _) => loadTest.Dispose();
            await loadTest.StartAsync();
        }
    }

    /// <summary>The tray icon's Quit: in the window, so the close warning has somewhere to show.</summary>
    async void Quit()
    {
        OpenWindow();
        if (_window is { } window) await window.QuitAsync();
    }

    void AddTrayIcon()
    {
        var open = new NativeMenuItem("Open GhostShow");
        open.Click += (_, _) => OpenWindow();
        var quit = new NativeMenuItem("Quit GhostShow…");
        quit.Click += (_, _) => Quit();
        var menu = new NativeMenu { Items = { open, new NativeMenuItemSeparator() } };
        if (_startAtLogin is { } start)
        {
            // The same as the installer's choice, and Remote Access's.
            var atLogin = new NativeMenuItem("Start When I Log In") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = start.IsOn };
            atLogin.Click += (_, _) =>
            {
                start.Set(!start.IsOn);
                atLogin.IsChecked = start.IsOn;
            };
            menu.Opening += (_, _) => atLogin.IsChecked = start.IsOn;
            menu.Items.Add(atLogin);
            menu.Items.Add(new NativeMenuItemSeparator());
        }
        menu.Items.Add(quit);
        var tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://ghostshow-app/Assets/ghostshow.ico"))),
            ToolTipText = "GhostShow: the show is running",
            Menu = menu,
        };
        tray.Clicked += (_, _) => OpenWindow();
        TrayIcon.SetIcons(this, [tray]);
    }

    /// <summary>
    /// The window broke (see <see cref="WindowCrashGuard"/>) and has closed; the show runs on. A fresh one opens and says
    /// so, unless the last one broke moments ago too (then the tray icon opens one when wanted).
    /// </summary>
    void WindowCrashed(Exception exception)
    {
        _logger?.LogError(exception, "The window closed after an error; the show runs on.");
        _forNextWindow = $"The last window closed after an error; the show kept running. ({exception.Message}) "
                         + "Details are in Diagnostics → Recent events.";
        bool again = DateTime.UtcNow - _lastCrash < CrashLoop;
        _lastCrash = DateTime.UtcNow;
        if (!again) Dispatcher.UIThread.Post(OpenWindow);
    }
}
