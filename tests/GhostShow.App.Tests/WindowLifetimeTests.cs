using Avalonia.Threading;
using GhostShow.App.ViewModels;
using GhostShow.Server;
using Microsoft.Extensions.Logging.Abstractions;

namespace GhostShow.App.Tests;

/// <summary>
/// The show outlives its windows (docs/plan-remote.md, step 7 part 5): closing the window, or the window breaking,
/// leaves the show running, and a new window picks it up where it is. Only Quit stops it.
/// </summary>
public class WindowLifetimeTests
{
    [Fact]
    public Task Closing_the_window_leaves_the_show_running_and_another_window_picks_it_up() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        var main = rig.Editor.SelectedTimeline!;
        rig.Change(() => main.Name = "Still here", main);
        rig.ViewModel.Playback.PlayPauseCommand.Execute(null);
        rig.RoundTrip();
        Assert.True(rig.Manager.IsRunning(main.Id));

        rig.Window.Close();   // no warning: nothing stops
        WindowRig.Pump(100);
        Assert.False(rig.Window.IsVisible);
        Assert.Empty(rig.Window.OwnedWindows);
        Assert.False(rig.Host.Show.IsStopped);
        Assert.True(rig.Manager.IsRunning(main.Id));
        Assert.Null(rig.Server.Remote.Server.WatchedByThisComputer);   // its connection has closed

        // The tray icon's Open, or starting GhostShow again: a new window on the same show, as it is now.
        var window = new MainWindow { Width = 1400, Height = 820 };
        var host = new WindowHost(rig.Host.Show, window.StorageProvider, new Dialogs.SaveChangesDialogPrompt(window), NullLogger<MainViewModel>.Instance);
        window.Host = host;
        window.Show();
        host.Connect();
        WindowRig.Pump(300);
        host.ViewModel.ShowEditor();
        WindowRig.Pump(100);
        Assert.Equal("Still here", host.ViewModel.Timeline.SelectedTimeline?.Name);
        Assert.True(host.ViewModel.Playback.IsRunning(main.Id));

        // Quit, from the new window: the warning, then the show stops.
        var quitting = window.QuitAsync();
        var dialog = Assert.IsType<Dialogs.CloseDialog>(WaitForDialog(window));
        dialog.Close(SaveChoice.DontSave);
        Assert.True(WindowRig.Wait(quitting));
        Assert.True(rig.Host.Show.IsStopped);
        Assert.False(window.IsVisible);
    });

    [Fact]
    public Task A_window_that_breaks_closes_and_the_show_runs_on() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        var main = rig.Editor.SelectedTimeline!;
        rig.ViewModel.Playback.PlayPauseCommand.Execute(null);
        rig.RoundTrip();
        Exception? caught = null;
        using (new WindowCrashGuard(() => rig.Window, e => caught = e))
        {
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("A screen broke."));
            WindowRig.Pump(100);
        }
        Assert.Equal("A screen broke.", caught?.Message);
        Assert.False(rig.Window.IsVisible);
        Assert.False(rig.Host.Show.IsStopped);
        Assert.True(rig.Manager.IsRunning(main.Id));
    });

    static Dialogs.CloseDialog? WaitForDialog(MainWindow window)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        Dialogs.CloseDialog? dialog;
        while ((dialog = window.OwnedWindows.OfType<Dialogs.CloseDialog>().FirstOrDefault()) is null && DateTime.UtcNow < until) WindowRig.Pump(10);
        return dialog;
    }
}
