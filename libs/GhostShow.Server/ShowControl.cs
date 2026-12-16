using GhostShow.Core.Engine;
using GhostShow.Core.Playback;
using GhostShow.Core.Timeline;

namespace GhostShow.Server;

/// <summary>
/// What a device asks the show computer to do: the transport, running and stopping timelines, buttons, Blackout, and
/// the File menu. The same playback, triggers and files the desktop's own controls use, so a device and the desktop
/// never behave differently. Called on the show's thread.
/// </summary>
/// <param name="focused">The timeline open in the editor on the show computer (the transport works it), as its screen says.</param>
/// <param name="blackout">The show computer's Blackout.</param>
/// <param name="testSound">Plays a test tone on one of the show's outputs (null: Main); false if it isn't connected.</param>
public sealed class ShowControl(ShowSession session, IPlayback playback, ShowTriggers triggers, ShowFiles files, Func<Guid?> focused,
                                Action blackout, Func<Guid?, AudioSide, bool> testSound,
                                Func<string, string, bool, Task<VenueMagicImport>> importVenueMagic) : IShowControl
{
    const string Gone = "That timeline isn't in the show any more.";

    /// <summary>A device opened a timeline: the editor on the show computer shows it, and the transport works it.</summary>
    public event Action<Guid>? OpenRequested;

    /// <summary>The timeline open in the editor on the show computer (the transport's), if any.</summary>
    public Guid? FocusedTimeline => focused();

    bool Has(Guid id) => session.Project.Timelines.Any(t => t.Id == id);

    public string? Transport(TransportAction action, TimeSpan? position)
    {
        if (focused() is not { } id || !Has(id)) return "No timeline is open in the editor on the show computer.";
        bool playing = playback.StatusOf(id).State == TransportState.Playing;
        switch (action)
        {
            case TransportAction.Play when !playing:
            case TransportAction.Pause when playing:
                playback.PlayOrPause(id);
                break;
            case TransportAction.Stop:
                playback.StopTimeline(id);
                break;
            case TransportAction.Restart:
                playback.Restart(id);
                break;
            case TransportAction.Seek:
                playback.Seek(id, position ?? TimeSpan.Zero);
                break;
        }
        return null;
    }

    public string? Run(Guid timelineId, RunOptions? how = null)
    {
        if (!Has(timelineId)) return Gone;
        playback.Launch(timelineId, how);
        return null;
    }

    public string? EndLoop(Guid timelineId)
    {
        if (!Has(timelineId)) return Gone;
        playback.EndLoop(timelineId);
        return null;
    }

    public string? StopTimeline(Guid timelineId)
    {
        if (!Has(timelineId)) return Gone;
        playback.StopTimeline(timelineId);
        return null;
    }

    public string? StopRunning(Guid runningId)
    {
        playback.StopPlayer(runningId);
        return null;
    }

    public string? StopAll()
    {
        playback.StopAll();
        return null;
    }

    public string? Blackout()
    {
        blackout();
        return null;
    }

    public string? PressButton(Guid buttonId) => triggers.Press(buttonId);

    public string? Open(Guid timelineId)
    {
        if (!Has(timelineId)) return Gone;
        OpenRequested?.Invoke(timelineId);
        return null;
    }

    public Task<string?> SaveAsync() => files.SaveForDeviceAsync();
    public IReadOnlyList<SavedShow> SavedShows() => files.SavedShows();
    public Task<string?> NewShowAsync(bool discardUnsaved) => files.NewForDeviceAsync(discardUnsaved);
    public Task<string?> OpenShowAsync(string name, bool discardUnsaved) => files.OpenByNameAsync(name, discardUnsaved);
    public Task<string?> SaveShowAsAsync(string name) => files.SaveAsByNameAsync(name);
    public Task<string?> RenameShowAsync(string name) => files.RenameAsync(name);
    public Task<string?> DuplicateShowAsync(string name, string copyName) => files.DuplicateAsync(name, copyName);
    public Task<(string? Error, string File)> ReceiveSoundAsync(Stream content, string fileName) => files.ReceiveSoundAsync(content, fileName);

    public async Task<VenueMagicImport> ImportVenueMagicAsync(Stream content, string fileName, bool discardUnsaved)
    {
        var (error, project) = await files.ReceiveProjectAsync(content, fileName);
        return error is not null ? new VenueMagicImport(error, "", []) : await importVenueMagic(project, Path.GetFileName(project), discardUnsaved);
    }
    public Task<(string? Error, string Name)> ZipShowAsync(string? name, string zipPath) => files.ZipAsync(name, zipPath);

    public string? TestSound(Guid? output, AudioSide side) =>
        testSound(output, side) ? null
        : $"Couldn't play on {(output is { } id ? session.Project.AudioOutputs.FirstOrDefault(o => o.Id == id)?.Name ?? "that output" : Core.Model.AudioOutput.MainName)}: it isn't connected (or is still opening).";
}
