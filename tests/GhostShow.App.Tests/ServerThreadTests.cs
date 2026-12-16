using Avalonia.Controls;
using Avalonia.VisualTree;
using GhostShow.Core.Playback;
using GhostShow.Server;

namespace GhostShow.App.Tests;

/// <summary>
/// The window on a server with a thread of its own, as the app has them (docs/plan-remote.md, step 7 part 4): the
/// window touches nothing of the server's, so the two work side by side.
/// </summary>
public class ServerThreadTests
{
    static T Until<T>(Func<Task<T>> ask, Func<T, bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var answer = WindowRig.Wait(ask());
            if (condition(answer)) return answer;
            if (DateTime.UtcNow > until) throw new TimeoutException($"Timed out waiting until {what}.");
            WindowRig.Pump(20);
        }
    }

    [Fact]
    public Task The_window_works_a_server_on_its_own_thread() => Ui.Run(() =>
    {
        var rig = new WindowRig(serverOnItsOwnThread: true);
        var show = rig.Host.Show;
        var session = rig.Session;   // the server's: only on its thread from here on
        Assert.NotEqual(Environment.CurrentManagedThreadId, WindowRig.Wait(show.InvokeAsync(() => Environment.CurrentManagedThreadId)));

        // The window has the show, and its edits reach the server...
        var main = rig.Editor.SelectedTimeline!;
        Assert.Equal(WindowRig.Wait(show.InvokeAsync(() => session.Project.Timelines[0].Id)), main.Id);
        rig.Change(() => main.Name = "Renamed in the window", main);
        Until(() => show.InvokeAsync(() => session.Project.Timelines[0].Name), name => name == "Renamed in the window", "the server has the edit");

        // ...and the server's reach it.
        WindowRig.Wait(show.InvokeAsync(() =>
        {
            var track = session.Project.Timelines[0].Tracks[0];
            session.Document.Record("Rename track", () => track.Name = "Renamed on the server", track);
            return true;
        }));
        rig.RoundTrip();
        Assert.Equal("Renamed on the server", rig.Lighting.Name);

        // Playing from the window plays on the server, and the window hears it.
        rig.ViewModel.Playback.PlayPauseCommand.Execute(null);
        Until(() => show.InvokeAsync(() => rig.Manager.StatusOf(main.Id).State), state => state == TransportState.Playing, "the server plays it");
        rig.RoundTrip();
        WindowRig.Pump(100);
        Assert.True(rig.ViewModel.Playback.IsPlaying);

        // Quitting asks the server what's live, then stops it and its thread.
        var quitting = rig.Window.QuitAsync();
        var dialog = Assert.IsType<Dialogs.CloseDialog>(rig.CloseDialog());
        WindowRig.Pump(50);
        var text = string.Join("\n", dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("Playing: Renamed in the window", text);
        dialog.Close(SaveChoice.DontSave);
        Assert.True(WindowRig.Wait(quitting));
        Assert.False(rig.Window.IsVisible);
        Assert.True(show.IsStopped);
        Assert.False(show.InvokeAsync(() => true).Wait(500));   // the show's thread has stopped
        rig.Dispose();
    });
}
