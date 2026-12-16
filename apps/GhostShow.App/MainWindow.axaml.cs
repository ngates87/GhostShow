using Avalonia;
using Avalonia.Controls;
using GhostShow.App.Dialogs;
using GhostShow.App.ViewModels;
using GhostShow.App.Views;

namespace GhostShow.App;

public partial class MainWindow : Window
{
    bool _outputStopped;
    bool _closing;   // the save prompt is open or shutdown is under way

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
            viewModel.ExitRequested += Close;
            viewModel.RemoteAccessRequested += () => ShowRemoteAccess(viewModel);
            viewModel.AboutRequested += async () => await new AboutDialog().ShowDialog(this);
        };
    }

    /// <summary>The server and this window's model on it, once started (closing stops them).</summary>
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

    /// <summary>
    /// Closing first warns what's still live and offers to save unsaved changes (Cancel keeps the window open; see
    /// <see cref="Dialogs.CloseDialog"/>), then is held until every output
    /// has sent its blackout and released its device, so fixtures don't keep the last look (or a fog machine keep
    /// fogging) after the app is gone.
    /// </summary>
    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_outputStopped || Host is not { } host) return;
        e.Cancel = true;   // decided asynchronously below; Close() is called again once it's safe
        if (_closing) return;   // already asking, or already shutting down
        _closing = true;
        if (!await host.ViewModel.ConfirmCloseAsync(await host.DescribeClosingAsync()))
        {
            _closing = false;
            return;
        }
        IsEnabled = false;
        await host.ShutdownAsync();
        _outputStopped = true;
        Close();
    }
}
