using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GhostShow.Core.Storage;

namespace GhostShow.App.ViewModels;

/// <summary>
/// View → Remote Access…: lets devices on the show's network (an iPad, a laptop, a phone) open GhostShow in their
/// browser. Only the show computer's window has it: the screen over Remote Access as the show computer has it
/// (<see cref="IThisComputer.RemoteAccess"/>). Switching it on starts the web remote; devices pair with the PIN shown
/// here, as an editor or an operator, and stay paired until removed here. Off until switched on; it stays on (it starts
/// with the show) until switched off. See docs/plan-remote.md.
/// </summary>
public sealed partial class RemoteViewModel : ObservableObject
{
    readonly IThisComputer _thisComputer;
    RemoteAccessState _state = RemoteAccessState.Off;

    internal RemoteViewModel(IThisComputer thisComputer)
    {
        _thisComputer = thisComputer;
        _thisComputer.RemoteAccessChanged += Refresh;   // on the UI thread
        Port = _state.Port;
        Refresh();
    }

    /// <summary>Where the full app is, for a device: the first address with /app/ (null if it isn't served).</summary>
    public string? FullAppAddress => _state.ServesFullApp && Addresses.FirstOrDefault() is { } first ? first + "app/" : null;

    /// <summary>Whether devices can connect (the web remote is running).</summary>
    [ObservableProperty]
    public partial bool IsOn { get; private set; }

    /// <summary>The switch: on starts the web remote, off stops it (and disconnects every device).</summary>
    public bool IsEnabled
    {
        get => IsOn;
        set
        {
            if (value != IsOn) _ = SetEnabledAsync(value);
        }
    }

    [ObservableProperty]
    public partial decimal Port { get; set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    public string Pin => _state.Pin;

    public IReadOnlyList<string> Addresses => _state.Addresses;

    /// <summary>What the QR code holds: the first address (a phone's camera opens it).</summary>
    public string? QrText => Addresses.FirstOrDefault();

    public ObservableCollection<RemoteDeviceRow> Devices { get; } = new();

    public int ConnectedCount => _state.ConnectedCount;

    /// <summary>For the menu bar's indicator: "2 devices", "1 device", "On".</summary>
    public string ConnectedLabel => ConnectedCount switch { 0 => "Remote on", 1 => "1 device", var n => $"{n} devices" };

    /// <summary>Switches it on or off; if it can't start, <see cref="Status"/> says why.</summary>
    public Task SetEnabledAsync(bool on) => _thisComputer.SetRemoteAccessAsync(on, (int)Math.Clamp(Port, 1024, 65535));

    [RelayCommand]
    void NewPin() => _thisComputer.NewPin();

    /// <summary>Whether starting at login is offered here (Windows and Linux, for this computer's own GhostShow).</summary>
    public bool CanStartAtLogin => _thisComputer.StartAtLogin is not null;

    /// <summary>
    /// GhostShow starts when this person logs in, with only its tray icon, so devices can reach the show without anyone
    /// opening it. The same as the installer's choice, and the tray icon's.
    /// </summary>
    public bool StartsAtLogin
    {
        get => _thisComputer.StartAtLogin?.IsOn == true;
        set
        {
            if (_thisComputer.StartAtLogin is { } start && !start.Set(value))
                StartAtLoginProblem = "Windows didn't let GhostShow change that. Try again, or use the installer's option.";
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    public partial string? StartAtLoginProblem { get; private set; }

    /// <summary>Reads again whether it starts at login (the tray icon may have changed it).</summary>
    public void RefreshStartAtLogin() => OnPropertyChanged(nameof(StartsAtLogin));

    internal void Remove(RemoteDeviceRow row) => _thisComputer.RemoveDevice(row.Id);

    internal void SetRole(RemoteDeviceRow row, RemoteRole role) => _thisComputer.SetRole(row.Id, role);

    void Refresh()
    {
        var was = _state;
        _state = _thisComputer.RemoteAccess;
        if (_state.Port != was.Port) Port = _state.Port;   // the port it's on, or kept from last time (not one being typed)
        IsOn = _state.IsOn;
        OnPropertyChanged(nameof(IsEnabled));
        var rows = _state.Devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new RemoteDeviceRow(d, this)).ToList();
        Devices.Clear();
        foreach (var row in rows) Devices.Add(row);
        Status = !IsOn ? _state.Problem ?? "Off: nothing on the network can reach GhostShow."
               : Addresses.Count == 0 ? "On, but this computer isn't on a network devices could reach it on."
               : "On: on a device on this network, open the address below, then enter the PIN.";
        OnPropertyChanged(nameof(Pin));
        OnPropertyChanged(nameof(Addresses));
        OnPropertyChanged(nameof(QrText));
        OnPropertyChanged(nameof(FullAppAddress));
        OnPropertyChanged(nameof(ConnectedCount));
        OnPropertyChanged(nameof(ConnectedLabel));
    }
}

/// <summary>A paired device, in Remote Access.</summary>
public sealed partial class RemoteDeviceRow(RemoteDeviceState device, RemoteViewModel owner) : ObservableObject
{
    public static IReadOnlyList<string> Roles { get; } = ["Editor", "Operator"];

    public Guid Id => device.Id;
    public string Name => device.Name;

    public int RoleIndex
    {
        get => device.Role == RemoteRole.Operator ? 1 : 0;
        set => owner.SetRole(this, value == 1 ? RemoteRole.Operator : RemoteRole.Editor);
    }

    public bool IsConnected => device.ConnectedFrom is not null;

    public string Seen => device.ConnectedFrom is { } address ? $"Connected from {address}"
                        : device.LastSeen is { } seen ? $"Last seen {Ago(DateTimeOffset.UtcNow - seen)}"
                        : "Never connected";

    static string Ago(TimeSpan time) => time.TotalMinutes < 1 ? "just now"
        : time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min ago"
        : time.TotalDays < 1 ? $"{(int)time.TotalHours} h ago"
        : $"{(int)time.TotalDays} days ago";

    [RelayCommand]
    void Remove() => owner.Remove(this);
}
