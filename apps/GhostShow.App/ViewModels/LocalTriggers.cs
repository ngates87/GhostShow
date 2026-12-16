using GhostShow.Core.Inputs;
using GhostShow.Server;

namespace GhostShow.App.ViewModels;

/// <summary>
/// A Buttons panel straight on the server's triggers (<see cref="ShowTriggers"/>), in-process: for tests of the panel
/// without a connection. It shows them as a device's panel does, only sooner: how they stand after each change, and
/// each input as it arrives.
/// </summary>
public sealed class LocalTriggers(ShowTriggers triggers) : IRemoteTriggers
{
    public ShowTriggers Triggers => triggers;

    public void Press(Guid button) => triggers.Press(button);
    public void SetArmed(bool armed) => triggers.SetArmed(armed);
    public void SetOn(Guid owner, int index, bool on) => triggers.SetOn(owner, index, on);
    public void Reset(Guid owner, int index) => triggers.Reset(owner, index);
    public void SetLearning(bool learning) => triggers.SetLearning(this, learning);
    public Guid? Input(InputEvent input) => triggers.Input(input);

    public void Attach(ButtonsViewModel panel)
    {
        triggers.Changed += () => panel.ShowStates(triggers.States);
        triggers.InputReceived += panel.ShowInput;
        panel.ShowStates(triggers.States);
    }
}

/// <summary>
/// The window's Buttons panel: a device's way to the triggers (<see cref="Client.RemoteTriggers"/>), except for this
/// computer's keys. They're the show computer's keyboard, which fires triggers where a device's never does, so they go
/// to the show by the window's own way in (<see cref="IThisComputer.Key"/>), as the show computer's other own things
/// do (its files, Remote Access). What came of them arrives over the connection like any input ("input"), for the
/// input monitor.
/// </summary>
public sealed class WindowTriggers(IRemoteTriggers overTheConnection, IThisComputer thisComputer) : IRemoteTriggers
{
    public void Press(Guid button) => overTheConnection.Press(button);
    public void SetArmed(bool armed) => overTheConnection.SetArmed(armed);
    public void SetOn(Guid owner, int index, bool on) => overTheConnection.SetOn(owner, index, on);
    public void Reset(Guid owner, int index) => overTheConnection.Reset(owner, index);
    public void SetLearning(bool learning) => overTheConnection.SetLearning(learning);

    public Guid? Input(InputEvent input)
    {
        thisComputer.Key(input);
        return null;   // what it fired arrives over the connection
    }
}
