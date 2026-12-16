using Avalonia.Controls;

namespace GhostShow.App.Dialogs;

/// <summary>Shows <see cref="CloseDialog"/> over the main window before GhostShow quits.</summary>
public sealed class SaveChangesDialogPrompt(Window owner) : ISaveChangesPrompt
{
    public async Task<SaveChoice> AskCloseAsync(CloseWarning warning) =>
        await new CloseDialog(warning).ShowDialog<SaveChoice?>(owner) ?? SaveChoice.Cancel;
}
