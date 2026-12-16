using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Platform.Storage;
using GhostShow.App.Client;
using GhostShow.App.ViewModels;
using GhostShow.Core.Storage;
using GhostShow.Core.Model;
using GhostShow.Core.Timeline;
using Page = GhostShow.App.ViewModels.Page;

namespace GhostShow.App.Tests;

/// <summary>
/// Files between a device and the show computer (docs/plan-remote.md, step 8 part 3): sounds and VenueMagic projects
/// sent from a device's picker, and shows downloaded as a .zip, over the web remote on a real port.
/// </summary>
public class DeviceFilesTests
{
    static void Until(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Timed out waiting until {what}.");
            WindowRig.Pump(20);
        }
    }

    static T Finish<T>(Task<T> task)
    {
        Until(() => task.IsCompleted, "the task finished");
        return task.GetAwaiter().GetResult();
    }

    static void Finish(Task task)
    {
        Until(() => task.IsCompleted, "the task finished");
        task.GetAwaiter().GetResult();
    }

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static readonly HttpClient Http = new();

    /// <summary>A device on the network, as a browser page is: Remote Access on, paired as an editor, the show arrived.</summary>
    sealed class Device : IDisposable
    {
        readonly CancellationTokenSource _stop = new();

        public Device(WindowRig rig)
        {
            var remote = rig.ViewModel.Remote;
            remote.Port = FreePort();
            Finish(remote.SetEnabledAsync(true));
            WindowRig.Pump(50);   // the screen hears of it from the show's thread
            Assert.True(remote.IsOn, remote.Status);
            string origin = $"http://127.0.0.1:{rig.Server.Remote.Server.Port}";
            var paired = Finish(Http.PostAsync($"{origin}/api/pair", new StringContent($$"""{"pin":"{{remote.Pin}}","name":"Phone"}""", Encoding.UTF8, "application/json")));
            string token = JsonNode.Parse(Finish(paired.Content.ReadAsStringAsync()))!["token"]!.GetValue<string>();

            Model = new ConnectedShellViewModel(new RemoteShow(new RemoteEndpoint(origin, () => token, "Not paired.", "Not paired any more."), FixtureProfileLoader.LoadBuiltIn()))
            {
                PickFile = Picker.PickAsync,
                OpenAddress = Launcher.OpenAsync,
            };
            bool arrived = false, status = false;
            Model.Connection.Arrived += _ => arrived = true;
            Model.Connection.StatusArrived += _ => status = arrived;
            _ = Model.Connection.RunAsync(_stop.Token);
            Until(() => status, "the show and its status arrived");
        }

        public ConnectedShellViewModel Model { get; }
        public FakePicker Picker { get; } = new();
        public FakeLauncher Launcher { get; } = new();

        /// <summary>Adds a sound clip at 2 s on the first timeline's audio track, as a double-click there does.</summary>
        public void AddSound()
        {
            var editor = Model.Timeline;
            int audio = editor.Tracks.ToList().FindIndex(t => t.Kind == TrackKind.Audio);
            Finish(editor.AddEventAtAsync(audio, TimeSpan.FromSeconds(2)));
        }

        public void Dispose() => _stop.Cancel();
    }

    static AudioEvent? Clip(WindowRig rig) =>
        rig.Session.Project.Timelines[0].Tracks.Where(t => t.Kind == TrackKind.Audio).SelectMany(t => t.Events).OfType<AudioEvent>().FirstOrDefault();

    [Fact]
    public Task A_device_s_window_connection_sends_no_files_but_a_device_on_the_network_does() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        Assert.False(rig.ViewModel.SendsFiles);   // the show computer has its folders
        Assert.True(rig.ViewModel.CanImport);
        using var device = new Device(rig);
        Assert.True(device.Model.SendsFiles);
        Assert.True(device.Model.CanImport);
    });

    [Fact]
    public Task A_sound_chosen_on_a_device_goes_into_the_show_s_audio_folder_and_its_clip_plays_it_from_there() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        Assert.Null(Finish(rig.Server.Files.SaveAsByNameAsync("Scares")));
        using var device = new Device(rig);
        device.Picker.File = ("scream.wav", [1, 2, 3, 4]);

        device.AddSound();

        Assert.Contains(device.Picker.Offered.SelectMany(t => t.Patterns ?? []), p => p == "*.wav");
        string folder = Path.Combine(rig.Server.Files.ShowsFolder, "Scares");
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(Path.Combine(folder, "audio", "scream.wav")));
        Until(() => Clip(rig) is not null, "the clip reached the show computer");
        Assert.Equal("audio/scream.wav", Clip(rig)!.File);   // inside the show's folder: it moves with it
        Assert.Equal(TimeSpan.FromSeconds(2), Clip(rig)!.Start);

        // Another of the same name doesn't replace it.
        device.Picker.File = ("scream.wav", [9]);
        device.AddSound();
        Assert.Equal([9], File.ReadAllBytes(Path.Combine(folder, "audio", "scream 2.wav")));
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(Path.Combine(folder, "audio", "scream.wav")));
    });

    [Fact]
    public Task A_sound_sent_for_a_show_never_saved_waits_and_its_first_save_brings_it_into_the_show_folder() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        Assert.True(rig.Server.Files.NeedsFirstSave);
        using var device = new Device(rig);
        device.Picker.File = ("thunder.mp3", [5, 6]);

        device.AddSound();
        Until(() => Clip(rig) is not null, "the clip reached the show computer");
        string waiting = Clip(rig)!.File;
        Assert.True(Path.IsPathRooted(waiting), waiting);
        Assert.StartsWith(Path.GetFullPath(rig.Server.Files.WaitingSoundsFolder), waiting);

        Assert.Null(Finish(rig.Server.Files.SaveAsByNameAsync("Storm")));
        Until(() => Clip(rig)!.File == "audio/thunder.mp3", "the sound was copied into the show folder");
        Assert.Equal([5, 6], File.ReadAllBytes(Path.Combine(rig.Server.Files.ShowsFolder, "Storm", "audio", "thunder.mp3")));
    });

    [Fact]
    public Task What_isn_t_a_sound_is_refused_and_no_clip_is_made() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        using var device = new Device(rig);
        device.Picker.File = ("notes.txt", [1]);

        device.AddSound();

        Assert.Equal("GhostShow plays WAV and MP3 sounds.", device.Model.StatusMessage);
        Assert.Null(Clip(rig));
    });

    [Fact]
    public Task A_device_downloads_the_open_show_as_a_zip_of_its_folder_naming_it_first_if_it_never_was() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        using var device = new Device(rig);

        var download = device.Model.DownloadShowCommand.ExecuteAsync(null);
        Until(() => device.Model.Question is not null, "it asked for a name");
        device.Model.Question!.Name = "Kept";
        Finish(device.Model.Question.ChooseDefaultAsync());
        Finish(download);

        var address = Assert.Single(device.Launcher.Opened);
        using var response = Finish(Http.GetAsync(address));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Kept.zip", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        using var zip = new ZipArchive(Finish(response.Content.ReadAsStreamAsync()));
        Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/') == "Kept/show.json");
    });

    [Fact]
    public Task A_device_downloads_a_show_from_the_library() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        Assert.Null(Finish(rig.Server.Files.SaveAsByNameAsync("Scares")));
        Assert.Null(Finish(rig.Server.Files.SaveAsByNameAsync("Scares 2025")));   // a copy, now the open one
        using var device = new Device(rig);
        device.Model.CurrentPage = Page.Home;
        Until(() => device.Model.ShowLibrary.Shows.Count == 2, "the library arrived");

        Finish(device.Model.DownloadShowCommand.ExecuteAsync(device.Model.ShowLibrary.Shows.Single(s => s.Name == "Scares")));

        using var response = Finish(Http.GetAsync(Assert.Single(device.Launcher.Opened)));
        using var zip = new ZipArchive(Finish(response.Content.ReadAsStreamAsync()));
        Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/') == "Scares/show.json");
        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("Scares 2025", StringComparison.Ordinal));
    });

    [Fact]
    public Task A_VenueMagic_project_s_folder_sent_zipped_is_unpacked_and_its_project_found() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        using var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string entry in new[] { "Haunt/Timelines/Lobby.vmt", "Haunt/Haunt.vmp.bak", "Haunt/Haunt.vmp", "Haunt/Old/Older.vmp" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                writer.Write(entry);
            }
        }
        zipped.Position = 0;

        var (error, project) = Finish(rig.Server.Files.ReceiveProjectAsync(zipped, "Haunt.zip"));

        Assert.Null(error);
        Assert.Equal("Haunt.vmp", Path.GetFileName(project));   // the shallowest, not its backup
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(project)!, "Timelines", "Lobby.vmt")));   // its timelines alongside
        Assert.StartsWith(Path.GetFullPath(rig.Server.Files.ImportsFolder), project);

        var (refused, _) = Finish(rig.Server.Files.ReceiveProjectAsync(new MemoryStream([1]), "notes.txt"));
        Assert.NotNull(refused);
    });

    /// <summary>A page's file picker, offering the file a test gives it.</summary>
    internal sealed class FakePicker
    {
        public (string Name, byte[] Content)? File { get; set; }

        /// <summary>The kinds of file offered, the last time.</summary>
        public IReadOnlyList<FilePickerFileType> Offered { get; private set; } = [];

        public Task<PickedFile?> PickAsync(string title, IReadOnlyList<FilePickerFileType> types)
        {
            Offered = types;
            return Task.FromResult(File is var (name, content) ? new PickedFile(name, () => Task.FromResult<Stream>(new MemoryStream(content))) : null);
        }
    }

    /// <summary>A page's launcher: the addresses it was asked to open (a download, in a browser).</summary>
    internal sealed class FakeLauncher
    {
        public List<Uri> Opened { get; } = [];

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(true);
        }
    }
}
