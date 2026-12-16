using System.Runtime.InteropServices.JavaScript;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GhostShow.App.ViewModels;
using GhostShow.App.Views;
using GhostShow.App.Client;
using GhostShow.Core.Fixtures;
using GhostShow.Core.Storage;

namespace GhostShow.Browser;

/// <summary>
/// The page: says what it's doing until the show has arrived, then shows the desktop app's own main view
/// (<see cref="MainView"/>) on the same model as the show computer's window (<see cref="ConnectedShellViewModel"/>),
/// over this page's connection. What's left here is a page's own: its title, <c>?open=</c>, and its file picker and
/// downloads. Shortcuts are the main view's, as in the window.
/// </summary>
sealed class ShellView : Border
{
    static readonly IReadOnlyList<FixtureProfile> BuiltInProfiles = FixtureProfileLoader.LoadBuiltIn();

    readonly TextBlock _message = new() { Foreground = Brushes.Gray, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(24) };
    readonly RemoteShow _show = new(BrowserPage.Endpoint(), BuiltInProfiles) { BuiltFrom = BrowserAppSources.Fingerprint };
    readonly ConnectedShellViewModel _shell;
    bool _shown;

    public ShellView()
    {
        Background = Brushes.Black;
        Child = _message;
        _message.Text = "Connecting to the show computer…";
        _shell = new ConnectedShellViewModel(_show);
        _shell.StartRefreshing();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Title)) ShowTitle();
        };

        // After the main view's model has followed the show (it was built first, so it hears first).
        _show.Arrived += _ =>
        {
            if (!_shown)
            {
                _shown = true;
                // The page's own picker and downloads: files go to and from the show computer.
                if (TopLevel.GetTopLevel(this) is { } page) _shell.UseDeviceFiles(page.StorageProvider, page.Launcher);
                Child = new MainView { DataContext = _shell };
                OpenFromAddress();
            }
            ShowTitle();
        };
        _show.Problem += m =>
        {
            if (!_shown) _message.Text = m;
        };
        SayWhyTheClipboardFails();
    }

    /// <summary>
    /// Copy and paste in a text box use the system clipboard, which a browser gives only to a page on https or on the
    /// show computer itself (localhost). Over plain http Avalonia's clipboard call fails: the page says why instead.
    /// Copying clips on the timeline is the page's own, so it works anywhere.
    /// </summary>
    void SayWhyTheClipboardFails()
    {
        if (JSHost.GlobalThis.GetPropertyAsBoolean("isSecureContext")) return;
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            if (!e.Exception.ToString().Contains("lipboard", StringComparison.Ordinal)) return;
            e.Handled = true;
            _shell.ShowNotice("Copy and paste in text boxes need the page on https, or on the show computer itself: browsers keep the clipboard from plain http pages.");
        };
    }

    /// <summary>Connects (and reconnects, whenever the connection drops) until the page is closed.</summary>
    public Task StartAsync() => _show.RunAsync();

    /// <summary>The page's title: the show's, as the desktop's window has.</summary>
    void ShowTitle() => JSHost.GlobalThis.GetPropertyAsJSObject("document")?.SetProperty("title", _shell.Title);

    /// <summary>
    /// <c>/app/?open=Rooms/Lobby</c> opens that timeline (by its place in the tree) once the show has arrived: a
    /// bookmark for the timeline you're working on.
    /// </summary>
    void OpenFromAddress()
    {
        var query = JSHost.GlobalThis.GetPropertyAsJSObject("location")?.GetPropertyAsString("search") ?? "";
        var open = query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0] == "open" && p.Length == 2)?[1];
        if (open is null) return;
        if (_show.Session.Project.FindTimeline(Uri.UnescapeDataString(open)) is { } timeline) _shell.Timeline.OpenTimeline(timeline);
    }
}
