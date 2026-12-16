namespace GhostShow.App;

public enum SaveChoice { Save, DontSave, Cancel }

/// <summary>Asks before GhostShow quits. The app shows a dialog; tests answer directly.</summary>
public interface ISaveChangesPrompt
{
    /// <summary>
    /// Before the app closes, every time: what's still live, and with unsaved changes, whether to save first. Save is
    /// save and close; DontSave is close (without saving, if there's anything to save).
    /// </summary>
    Task<SaveChoice> AskCloseAsync(CloseWarning warning);
}

/// <summary>
/// Before GhostShow quits, which stops the show: always asks, saying what's still live, and with unsaved changes offers
/// to save first. (Leaving a show for another asks over the page instead, the same on every device: see
/// ConnectedShellViewModel.ReadyToLeaveAsync.)
/// </summary>
/// <param name="save">Saves (naming a show that was never saved): whether it was.</param>
public sealed class UnsavedChangesGuard(Func<bool> isDirty, Func<Task<bool>> save, ISaveChangesPrompt prompt)
{
    /// <returns>True if it's fine to quit.</returns>
    public async Task<bool> ConfirmCloseAsync(CloseWarning warning) => await prompt.AskCloseAsync(warning) switch
    {
        SaveChoice.Save => !isDirty() || await save(),   // not saved (cancelled, or the disk was full): don't lose the work
        SaveChoice.DontSave => true,
        _ => false,
    };
}
