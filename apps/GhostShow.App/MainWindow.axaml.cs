using Avalonia;
using Avalonia.Controls;
using GhostShow.App.Dialogs;
using GhostShow.App.ViewModels;
using GhostShow.App.Views;

namespace GhostShow.App;

public partial class MainWindow : Window
{
    bool _showStopped;
    bool _quitting;   // the close warning is open, or the show is stopping

    /// <summary>The window: what's inside is the main view (Views/MainView), shared with the browser page.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        Deactivated += (_, _) => View.HostLostFocus();
        Activated += (_, _) => View.HostGotFocus();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel viewModel) return;
            viewModel.ExitRequested += () => _ = QuitAsync();
            viewModel.RemoteAccessRequested += () => ShowRemoteAccess(viewModel);
            viewModel.AboutRequested += async () => await new AboutDialog().ShowDialog(this);
        };
    }

    /// <summary>This window's model on the server, once the server has started (Quit stops the server).</summary>
    public WindowHost? Host
    {
        get;
        set
        {
            field = value;
            DataContext = value?.ViewModel;
        }
    }

    RemoteWindow? _remote;

    /// <summary>View → Remote Access… (or the menu bar's indicator): one window, brought to the front if it's open.</summary>
    void ShowRemoteAccess(MainViewModel viewModel)
    {
        viewModel.Remote.RefreshStartAtLogin();   // the tray icon may have changed it
        if (_remote is { } open)
        {
            open.Activate();
            return;
        }
        _remote = new RemoteWindow { DataContext = viewModel.Remote };
        _remote.Closed += (_, _) => _remote = null;
        _remote.Show(this);
    }

    /// <summary>The window's state before it was minimized, so bringing it back keeps it maximized if it was.</summary>
    WindowState _stateBeforeMinimized = WindowState.Normal;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && change.GetOldValue<WindowState>() is var old && old != WindowState.Minimized)
            _stateBeforeMinimized = old;
    }

    /// <summary>Shows the window in front of the others (another copy of GhostShow was started).</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = _stateBeforeMinimized;
        Show();
        Activate();
    }

    /// <summary>The show has stopped (Quit): the program can end.</summary>
    public event Action? ShowStopped;

    /// <summary>
    /// Quit (File → Exit, Ctrl+Q, the tray icon's Quit): first warns what's still live and offers to save unsaved
    /// changes (Cancel keeps everything running; see <see cref="Dialogs.CloseDialog"/>), then stops the show, held until
    /// every output has sent its blackout and released its device, so fixtures don't keep the last look (or a fog
    /// machine keep fogging) after GhostShow is gone; then this window closes. False if it was cancelled.
    /// </summary>
    public async Task<bool> QuitAsync()
    {
        if (_quitting || Host is not { } host) return false;   // already asking, or already stopping
        _quitting = true;
        if (!await host.ViewModel.ConfirmCloseAsync(await host.DescribeClosingAsync()))
        {
            _quitting = false;
            return false;
        }
        IsEnabled = false;
        host.Dispose();
        await host.Show.ShutdownAsync();
        _showStopped = true;
        Close();
        ShowStopped?.Invoke();
        return true;
    }

    /// <summary>
    /// Closing the window closes only the window: the show goes on (the tray icon brings a window back, or quits). While
    /// Quit is under way it waits for that.
    /// </summary>
    void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_showStopped) return;
        if (_quitting)
        {
            e.Cancel = true;
            return;
        }
        Host?.Dispose();
    }
}
