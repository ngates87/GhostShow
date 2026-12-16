using GhostShow.App.ViewModels;
using GhostShow.Core.Inputs;
using GhostShow.Core.Playback;
using GhostShow.Core.Storage;

namespace GhostShow.App.Tests;

/// <summary>Starting GhostShow at login, with only its tray icon (docs/plan-remote.md, step 7 part 6).</summary>
public class StartAtLoginTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "ghostshow-autostart-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void It_starts_this_program_with_only_its_tray_icon() =>
        Assert.Equal("\"C:\\Programs\\GhostShow\\bin\\ghostshow-app.exe\" --background", StartAtLogin.Command(@"C:\Programs\GhostShow\bin\ghostshow-app.exe"));

    [Fact]
    public void On_Linux_it_is_an_autostart_entry_that_switching_off_removes()
    {
        var start = new LinuxAutostart(_folder, "/opt/ghostshow/ghostshow-app");
        Assert.False(start.IsOn);

        Assert.True(start.Set(true));
        Assert.True(start.IsOn);
        string entry = File.ReadAllText(Path.Combine(_folder, "ghostshow.desktop"));
        Assert.Contains("[Desktop Entry]", entry);
        Assert.Contains("Exec=\"/opt/ghostshow/ghostshow-app\" --background", entry);

        Assert.True(start.Set(false));
        Assert.False(start.IsOn);
        Assert.True(start.Set(false));   // already off
    }

    [Fact]
    public void Remote_Access_offers_it_where_it_can_and_says_when_it_couldn_t()
    {
        Assert.False(new RemoteViewModel(new StandIn(null)).CanStartAtLogin);

        var start = new FakeStart();
        var remote = new RemoteViewModel(new StandIn(start));
        Assert.True(remote.CanStartAtLogin);
        Assert.False(remote.StartsAtLogin);
        remote.StartsAtLogin = true;
        Assert.True(start.IsOn);
        Assert.True(remote.StartsAtLogin);

        start.Refuses = true;
        remote.StartsAtLogin = false;
        Assert.True(remote.StartsAtLogin);   // unchanged
        Assert.NotNull(remote.StartAtLoginProblem);
    }

    sealed class FakeStart : StartAtLogin
    {
        bool _on;
        public bool Refuses { get; set; }
        public override bool IsOn => _on;

        public override bool Set(bool on)
        {
            if (Refuses) return false;
            _on = on;
            return true;
        }
    }

    /// <summary>Only what Remote Access asks of this computer.</summary>
    sealed class StandIn(StartAtLogin? start) : IThisComputer
    {
        public StartAtLogin? StartAtLogin => start;
        public RemoteAccessState RemoteAccess => RemoteAccessState.Off;
        public event Action? RemoteAccessChanged { add { } remove { } }

        public ShowFilesState Files => ShowFilesState.Empty;
        public event Action? FilesChanged { add { } remove { } }
        public event Action? ShowReplacedElsewhere { add { } remove { } }
        public event Action<string>? Notice { add { } remove { } }
        public event Action<string>? Problem { add { } remove { } }
        public event Action<Guid>? OpenRequested { add { } remove { } }
        public Task NewAsync() => throw new NotSupportedException();
        public Task<bool> OpenAsync(string path) => throw new NotSupportedException();
        public Task SaveAsync() => throw new NotSupportedException();
        public Task SaveAsAsync(string pickedFolder) => throw new NotSupportedException();
        public Task CollectAudioAsync() => throw new NotSupportedException();
        public Task ForgetRecentAsync(string path) => throw new NotSupportedException();
        public Task<VenueMagicImport> ImportVenueMagicAsync(string path) => throw new NotSupportedException();
        public void Key(InputEvent input) => throw new NotSupportedException();
        public Task<string?> SetRemoteAccessAsync(bool on, int port) => throw new NotSupportedException();
        public void NewPin() => throw new NotSupportedException();
        public void RemoveDevice(Guid device) => throw new NotSupportedException();
        public void SetRole(Guid device, RemoteRole role) => throw new NotSupportedException();
        public PanelWidths Panels => new();
        public Task SavePanelsAsync(PanelWidths panels) => throw new NotSupportedException();
        public bool HasAdapter(int universe) => false;
    }
}
