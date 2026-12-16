using GhostShow.App.Client;
using GhostShow.App.ViewModels;

namespace GhostShow.Browser;

/// <summary>
/// The shared main view's model in a device's browser: everything a connection does is shared with the show computer's
/// own window (<see cref="ConnectedShellViewModel"/>). What's left is a device's: its File menu works by name in the
/// show computer's shows folder (<see cref="FileMenu"/>), and it has no file pickers.
/// </summary>
sealed class BrowserShellViewModel : ConnectedShellViewModel
{
    readonly FileMenu _fileMenu;

    public BrowserShellViewModel(RemoteShow connection, FileMenu fileMenu) : base(connection, connection.Services)
    {
        _fileMenu = fileMenu;
        BottomWorkspace = new BottomWorkspaceViewModel(Playback, Inputs.Monitor, Lighting, null);
        ShowEditor();   // a device always has the show computer's show open
        // As often as the desktop's screens refresh; the show's state itself arrives with each status.
        new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(33), Avalonia.Threading.DispatcherPriority.Background, (_, _) => Tick()).Start();
    }

    public override bool IsShowComputer => false;
    protected override string ShowName => Session.Project.Name;

    /// <summary>Edits are saved on the show computer, which says so in its status.</summary>
    protected override void MarkDirty() { }

    /// <summary>Sounds are chosen on the show computer for now (uploading one is planned).</summary>
    protected override Task<string?> PickAudioFileAsync()
    {
        ShowNotice("Sounds are added on the show computer for now.");
        return Task.FromResult<string?>(null);
    }

    protected override Task NewShowAsync()
    {
        _fileMenu.New();
        return Task.CompletedTask;
    }

    protected override Task OpenShowAsync()
    {
        _fileMenu.Open();
        return Task.CompletedTask;
    }

    protected override Task SaveShowAsync()
    {
        _fileMenu.Save();
        return Task.CompletedTask;
    }

    protected override Task Rename()
    {
        _fileMenu.Rename();
        return Task.CompletedTask;
    }

    protected override void ReportError(string message) => ShowNotice(message);

    protected override void OnStatus(System.Text.Json.Nodes.JsonObject status)
    {
        base.OnStatus(status);
        _fileMenu.Update(IsDirty, NeedsFirstSave);
    }
}
