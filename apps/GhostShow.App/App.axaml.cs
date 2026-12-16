using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using GhostShow.App.ViewModels;
using GhostShow.Core.Diagnostics;
using GhostShow.Core.Storage;
using GhostShow.Server;
using Microsoft.Extensions.Logging;

namespace GhostShow.App;

/// <summary>
/// Composition root: starts the show computer's server on its own thread (<see cref="ShowHost"/>, from GhostShow.Server),
/// and the window on it (<see cref="WindowHost"/>). The window appears at once; machine settings and the
/// profile library load asynchronously, so nothing slow runs on the UI thread.
/// </summary>
public partial class App : Application
{
    readonly RecentEventsLog _recentEvents = new();
    ILoggerFactory? _loggerFactory;

    /// <summary>This copy's hold on being the only GhostShow running (null in tests and previews).</summary>
    public SingleInstance? SingleInstance { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            // Another copy was started: it quits, and this window comes forward instead.
            if (SingleInstance is { } instance)
                instance.ShowRequested += () => Avalonia.Threading.Dispatcher.UIThread.Post(window.BringToFront);
            desktop.Exit += (_, _) => _loggerFactory?.Dispose();
            StartAsync(window);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>async void: this is the app's top-level startup, so there is no caller to return a Task to.</summary>
    async void StartAsync(MainWindow window)
    {
        _loggerFactory = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(LogLevel.Information)
            .AddProvider(_recentEvents)
            .AddSimpleConsole(options => { options.SingleLine = true; options.TimestampFormat = "HH:mm:ss "; }));
        Controls.TimelineCanvas.Log = _loggerFactory.CreateLogger<Controls.TimelineCanvas>();

        // The show computer's server, on a thread of its own (docs/plan-remote.md, step 7 part 4), and the window on it.
        var (show, settingsError) = await ShowHost.CreateAsync(_loggerFactory, AppPaths.Default, _recentEvents);
        var host = new WindowHost(show, window.StorageProvider, new Dialogs.SaveChangesDialogPrompt(window),
                                  _loggerFactory.CreateLogger<MainViewModel>());
        window.Host = host;
        await host.StartAsync(settingsError);

        if (UiLoadTest.IsRequested)
        {
            var loadTest = new UiLoadTest(host, _loggerFactory.CreateLogger<UiLoadTest>());
            window.Closing += (_, _) => loadTest.Dispose();
            await loadTest.StartAsync();
        }
    }
}
