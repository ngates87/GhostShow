using GhostShow.Core.Editing;
using GhostShow.Core.Engine;
using GhostShow.Core.Model;
using GhostShow.Core.Playback;
using GhostShow.Core.Storage;
using GhostShow.Core.Timeline;

namespace GhostShow.Server;

/// <summary>
/// The open show's files: whether it has unsaved changes, saving (and saving again by itself shortly after each edit),
/// opening, new, copying its sounds into its folder, the recent list, and a device's File menu, which works by name in
/// the shows folder (<see cref="AppPaths.ShowsDirectory"/>). The desktop's folder and file pickers stay in its window and
/// hand paths here. Called on the show's thread.
/// </summary>
public sealed class ShowFiles : IDisposable
{
    public static readonly TimeSpan AutoSaveDelay = TimeSpan.FromMilliseconds(500);

    readonly ShowSession _session;
    readonly MachineSettings _settings;
    readonly AppPaths _paths;
    readonly Func<Task> _saveSettings;
    readonly Debouncer _autoSave;
    readonly SemaphoreSlim _saveGate = new(1, 1);
    long _dirtyGeneration;
    bool _collectingAudio;

    /// <param name="saveSettings">Saves this computer's settings (the recent list is in them).</param>
    public ShowFiles(ShowSession session, MachineSettings settings, AppPaths paths, Func<Task> saveSettings, IShowThread thread)
    {
        _session = session;
        _settings = settings;
        _paths = paths;
        _saveSettings = saveSettings;
        _autoSave = new Debouncer(thread, AutoSaveDelay, OnAutoSave);
    }

    public void Dispose() => _autoSave.Dispose();

    // ---- what the host is told ----

    /// <summary>Another show is open (new, opened, imported, closed): the host's screens and this computer's devices follow it.</summary>
    public Func<Task> AfterShowReplaced { get; set; } = () => Task.CompletedTask;

    /// <summary>Whether there are unsaved changes, the show's name or where it's saved changed.</summary>
    public event Action? Changed;

    /// <summary>The show was written: its timelines' titles lose their unsaved mark.</summary>
    public event Action? Saved;

    /// <summary>The recent list changed (a show opened or saved went to its top, or one was removed).</summary>
    public event Action? RecentChanged;

    /// <summary>The show got a name from a device (saved by name, or renamed): devices show it.</summary>
    public event Action? Renamed;

    /// <summary>What a file action did, for the status bar.</summary>
    public event Action<string>? Status;

    /// <summary>Why a file action couldn't be done, for the status bar (and the log).</summary>
    public event Action<string>? Problem;

    void Say(string message) => Status?.Invoke(message);
    void Fail(string message) => Problem?.Invoke(message);

    // ---- the open show ----

    /// <summary>Edited since it was last saved.</summary>
    public bool IsDirty { get; private set; }

    /// <summary>It has nowhere to save to yet: never saved, or an older single-file show (saved as a folder from then on).</summary>
    public bool NeedsFirstSave => _session.FilePath is null || _session.IsSingleFileShow;

    /// <summary>Its folder's name, or its old file's, or (unsaved) its name.</summary>
    /// <summary>The open show's folder (for a show from an older version, the one its file is in); null if it has none yet.</summary>
    public string? Folder => _session.ShowFolder;

    public string ShowName => _session.ShowFolder is { } folder && !_session.IsSingleFileShow ? Path.GetFileName(folder)
                            : _session.FilePath is { } file ? Path.GetFileName(file)
                            : _session.Project.Name;

    /// <summary>Where it's saved, in words.</summary>
    public string ShowFile => _session.IsSingleFileShow ? $"{_session.FilePath} (older single-file show: Save will ask for a folder)"
                            : _session.ShowFolder ?? "Not saved yet";

    /// <summary>The show was edited: it's saved again by itself shortly (once it has a folder).</summary>
    public void MarkDirty()
    {
        IsDirty = true;
        _dirtyGeneration++;
        Changed?.Invoke();
        ScheduleAutoSave(AutoSaveDelay);
    }

    void ScheduleAutoSave(TimeSpan delay)
    {
        if (NeedsFirstSave || !IsDirty) return;
        _autoSave.Poke(delay);
    }

    async void OnAutoSave()
    {
        if (IsDirty && !NeedsFirstSave) await WriteAsync(folder: null, automatic: true);
    }

    async Task ReplacedAsync()
    {
        _autoSave.Cancel();
        IsDirty = false;
        await AfterShowReplaced();
        Changed?.Invoke();
    }

    // ---- new, open, import, close ----

    /// <summary>A new, empty show (unsaved until Save picks its folder). Unsaved changes must have been dealt with.</summary>
    public async Task NewAsync()
    {
        _session.New();
        await ReplacedAsync();
    }

    /// <summary>Uses this show (an imported one): unsaved until Save picks its folder.</summary>
    public async Task UseAsync(Project project)
    {
        _session.Use(project);
        await ReplacedAsync();
        MarkDirty();
    }

    /// <summary>
    /// Opens a show folder, or an older single-file show. Returns whether it opened; says what to know about it (or why
    /// it couldn't open) as <see cref="Status"/> (or <see cref="Problem"/>).
    /// </summary>
    public async Task<bool> OpenAsync(string path)
    {
        var result = await _session.OpenAsync(path);
        if (result.Project is null)
        {
            Fail(result.Error!);
            return false;
        }
        await ReplacedAsync();
        var notes = new List<string>();
        if (_settings.AdoptMigratedOutputs(result.MigratedOutputs) > 0)
        {
            await _saveSettings();
            notes.Add("Its output assignments were moved to this machine's settings.");
        }
        await RememberAsync();
        if (result.IsSingleFileShow) notes.Add("This show is from an older version (a single file). Saving asks for a folder to save it in; the old file isn't changed.");
        if (result.Warnings is { Count: > 0 } warnings) notes.Add($"{warnings.Count} problem(s) opening it: {string.Join(" ", warnings)}");
        if (!result.IsSingleFileShow && _session.ShowFolder is { } folder && AudioCollector.Plan(_session.Project.Timelines, folder) is { Count: > 0 } outside)
            notes.Add($"{(outside.Count == 1 ? "1 sound is" : $"{outside.Count} sounds are")} outside the show folder: File → Copy Audio Into Show Folder (or the next save) copies them in.");
        Say(notes.Count > 0 ? string.Join(" ", notes) : $"Opened {ShowName}.");
        return true;
    }

    // ---- saving ----

    /// <summary>Saves where it's saved already. Only for a show that has a folder (see <see cref="NeedsFirstSave"/>).</summary>
    public Task<bool> SaveAsync() => WriteAsync(folder: null);

    /// <summary>Saves it as this folder (see <see cref="FolderFor"/>).</summary>
    public Task<bool> SaveAsAsync(string folder) => WriteAsync(folder);

    /// <summary>
    /// The folder to save in, for a place picked: an empty folder (e.g. one just made in the picker) is used as it is;
    /// anywhere else, a new folder named after the show is made inside it, so a show is never mixed into another
    /// folder's files.
    /// </summary>
    public string FolderFor(string picked)
    {
        bool usable = !Directory.EnumerateFileSystemEntries(picked).Any()
                      || (_session.ShowFolder is { } current && !_session.IsSingleFileShow && Path.GetFullPath(picked) == Path.GetFullPath(current));
        if (usable) return picked;
        string name = TimelineNames.Sanitize(_session.Project.Name, "Show");
        return Path.Combine(picked, TimelineNames.Unique(name, Directory.EnumerateFileSystemEntries(picked).Select(Path.GetFileName).OfType<string>()));
    }

    async Task<bool> WriteAsync(string? folder, bool automatic = false)
    {
        await _saveGate.WaitAsync();
        long generation = _dirtyGeneration;
        bool saved = false;
        try
        {
            if (automatic && !IsDirty) return true;
            var warnings = await _session.SaveAsync(folder);
            saved = true;
            if (_dirtyGeneration == generation) IsDirty = false;
            else
            {
                // The disk snapshot was taken before a newer edit. ShowFolderStore may also have cleared timeline
                // dirty flags while finishing its writes, so make the next pass write the complete current state.
                foreach (var timeline in _session.Project.Timelines) timeline.HasUnsavedChanges = true;
                IsDirty = true;
            }
            Saved?.Invoke();
            if (!automatic) await RememberAsync();
            if (!automatic)
                Say(warnings.Count == 0 ? $"Saved {_session.ShowFolder}." : $"Saved {_session.ShowFolder}. {string.Join(" ", warnings)}");
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail($"Couldn't save the show: {ex.Message}. Files already saved are complete; nothing was deleted.");
        }
        finally
        {
            _saveGate.Release();
        }

        if (saved) _ = CollectAudioAsync(quiet: true);   // sounds added from elsewhere: copied into the show folder
        if (saved && _dirtyGeneration != generation) ScheduleAutoSave(AutoSaveDelay);
        else if (!saved && IsDirty && !NeedsFirstSave) ScheduleAutoSave(TimeSpan.FromSeconds(2));
        return saved;
    }

    /// <summary>
    /// Copies the sounds the show uses from outside its folder into its "audio" folder, then points the clips at the
    /// copies (one undo step): the show folder then holds everything, so it can be zipped and moved, and its sounds
    /// play from the local disk instead of a slow or cloud drive. Runs after every save too (quietly when there's
    /// nothing to copy), so a sound added from elsewhere is copied in shortly after.
    /// </summary>
    public async Task CollectAudioAsync(bool quiet)
    {
        if (_collectingAudio) return;
        if (_session.ShowFolder is not { } folder || _session.IsSingleFileShow)
        {
            if (!quiet) Say("Save the show first: its sounds are copied into its folder.");
            return;
        }
        var project = _session.Project;
        var plan = AudioCollector.Plan(project.Timelines, folder);
        if (plan.Count == 0)
        {
            if (!quiet) Say("Every sound is already in the show folder.");
            return;
        }

        _collectingAudio = true;
        string what = plan.Count == 1 ? Path.GetFileName(plan[0].Source) : $"{plan.Count} sounds";
        try
        {
            long shown = -1;
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                long percent = p.Done * 100 / Math.Max(1, p.Total);
                if (percent == shown) return;
                shown = percent;
                Say($"Copying {what} into the show folder… {percent}%");
            });
            await Task.Run(() => AudioCollector.CopyAsync(plan, folder, progress));
            if (_session.Project != project || _session.ShowFolder != folder) return;   // another show meanwhile

            var clips = AudioCollector.Clips(project.Timelines, plan, folder);
            if (clips.Count > 0)
                _session.Document.Record($"Copy {what} into the show folder", () => AudioCollector.Repoint(project.Timelines, plan, folder),
                                         [.. clips.Select(ShowDocument.Shallow)]);
            Say($"Copied {what} into {Path.Combine(folder, AudioCollector.Folder)}; the show plays them from there now.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Couldn't copy {what} into the show folder: {ex.Message}. The show still plays them from where they are.");
        }
        finally
        {
            _collectingAudio = false;
        }
    }

    // ---- shows opened or saved here, most recent first ----

    /// <summary>The recent list: each show's path, and whether it's still there.</summary>
    public IReadOnlyList<(string Path, bool Exists)> RecentShows =>
        [.. _settings.RecentShows.Select(path => (path, Directory.Exists(path) ? ShowFolderStore.IsShowFolder(path) : File.Exists(path)))];

    public async Task ForgetRecentAsync(string path)
    {
        _settings.RemoveRecentShow(path);
        RecentChanged?.Invoke();
        await _saveSettings();
    }

    /// <summary>After opening or saving: this show goes to the top of the recent list.</summary>
    async Task RememberAsync()
    {
        string? path = _session.IsSingleFileShow ? _session.FilePath : _session.ShowFolder;
        if (path is null) return;
        _settings.AddRecentShow(path);
        RecentChanged?.Invoke();
        await _saveSettings();
    }

    // ---- a device's File menu: by name, in the shows folder (each returns null when done, otherwise why not) ----

    /// <summary>The shows folder: the library, which every device's Home lists.</summary>
    public string ShowsFolder => _paths.ShowsDirectory;

    /// <summary>The shows in the shows folder: the library every device opens from. The most recently saved first.</summary>
    public IReadOnlyList<SavedShow> SavedShows()
    {
        if (!Directory.Exists(_paths.ShowsDirectory)) return [];
        return [.. Directory.EnumerateDirectories(_paths.ShowsDirectory)
            .Where(ShowFolderStore.IsShowFolder)
            .Select(folder => new SavedShow(Path.GetFileName(folder)!, File.GetLastWriteTimeUtc(Path.Combine(folder, ShowFolderStore.ShowFileName)), IsOpen(folder)))
            .OrderByDescending(show => show.Saved)
            .ThenBy(show => show.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Whether this folder is where the open show is saved.</summary>
    bool IsOpen(string folder) =>
        _session.ShowFolder is { } open && !_session.IsSingleFileShow
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(open)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                         OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Copies a show in the shows folder to a new one, named <paramref name="copyName"/>; the copy isn't opened. If it's
    /// the open show, its latest changes are saved first, so the copy has them.
    /// </summary>
    public async Task<string?> DuplicateAsync(string name, string copyName)
    {
        if (TimelineNames.Problem(name) is { } invalid) return invalid;
        string folder = Path.GetFullPath(Path.Combine(_paths.ShowsDirectory, name));
        if (!ShowFolderStore.IsShowFolder(folder)) return $"There's no show called {name} any more.";
        if (await CopyAsync(folder, name, copyName) is { } problem) return problem;
        Say($"Copied {name} to {copyName}.");
        return null;
    }

    /// <summary>
    /// Copies a show folder into the shows folder as <paramref name="copyName"/> (the open show's latest changes saved
    /// first). Null when it's done, otherwise why not.
    /// </summary>
    async Task<string?> CopyAsync(string folder, string name, string copyName)
    {
        if (TimelineNames.Problem(copyName) is { } invalidCopy) return invalidCopy;
        try
        {
            Directory.CreateDirectory(_paths.ShowsDirectory);
            if (NameIsTaken(_paths.ShowsDirectory, copyName)) return $"There's already a show called {copyName}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't use {_paths.ShowsDirectory}: {ex.Message}";
        }
        bool open = IsOpen(folder);
        if (open && IsDirty && !await WriteAsync(folder: null)) return $"Couldn't save {name} first, so it wasn't copied: see the show computer.";

        string target = Path.Combine(_paths.ShowsDirectory, copyName);
        // An automatic save of the open show mustn't be writing into it while it's copied.
        if (open) await _saveGate.WaitAsync();
        try
        {
            // Its sounds may be large: copied off the show's thread, which carries on meanwhile.
            await Task.Run(() => CopyShow(folder, target, copyName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                return $"Couldn't copy {name}: {ex.Message} What was copied is still in {target}.";
            }
            return $"Couldn't copy {name}: {ex.Message}";
        }
        finally
        {
            if (open) _saveGate.Release();
        }
        return null;
    }

    // ---- files from and to a device ----

    /// <summary>Where sounds sent from a device wait while the open show has never been saved (its first save copies them in).</summary>
    public string WaitingSoundsFolder => Path.Combine(_paths.ConfigDirectory, "uploads", "sounds");

    /// <summary>Where projects sent from a device to import are kept (an imported show's sounds stay there until it's saved).</summary>
    public string ImportsFolder => Path.Combine(_paths.ConfigDirectory, "uploads", "imports");

    /// <summary>Where a sound sent from a device goes: the open show's audio folder, or, never saved, <see cref="WaitingSoundsFolder"/>.</summary>
    public string SoundFolder() =>
        !NeedsFirstSave && _session.ShowFolder is { } folder ? Path.Combine(folder, AudioCollector.Folder) : WaitingSoundsFolder;

    /// <summary>
    /// A sound sent from a device, kept in <see cref="SoundFolder"/> under a name not taken there: what a clip stores
    /// for it (made here, where the show's folder is known: "audio/thunder.wav" for a saved show), or why not.
    /// </summary>
    public async Task<(string? Error, string File)> ReceiveSoundAsync(Stream content, string fileName)
    {
        string name = TimelineNames.Sanitize(Path.GetFileName(fileName), "sound");
        if (!(name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)))
            return ("GhostShow plays WAV and MP3 sounds.", "");
        string folder = SoundFolder();
        try
        {
            string received = await Task.Run(() => ReceiveAsync(content, folder, name));   // off the show's thread: it may be large
            return (null, AudioPaths.ToReference(received, _session.ShowFolder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ($"Couldn't keep {name} on the show computer: {ex.Message}", "");
        }
    }

    /// <summary>
    /// A VenueMagic project sent from a device to import: a .vmp, or a .zip of its folder, unpacked in a folder of its
    /// own in <see cref="ImportsFolder"/> (the imported show's sounds are used from there until it's saved). The
    /// project file's path, or why not.
    /// </summary>
    public async Task<(string? Error, string Project)> ReceiveProjectAsync(Stream content, string fileName)
    {
        string name = TimelineNames.Sanitize(Path.GetFileName(fileName), "project");
        bool zip = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        if (!zip && !IsVenueMagicProject(name)) return ("Send a VenueMagic project (.vmp), or a .zip of its folder with its timelines and sounds.", "");
        try
        {
            Directory.CreateDirectory(ImportsFolder);
            string stem = TimelineNames.Sanitize(name.Split('.')[0], "project");
            string folder = Path.Combine(ImportsFolder, TimelineNames.Unique(stem, Directory.EnumerateFileSystemEntries(ImportsFolder).Select(Path.GetFileName).OfType<string>()));
            string? project = await Task.Run(async () =>
            {
                string received = await ReceiveAsync(content, folder, name);
                if (!zip) return received;
                System.IO.Compression.ZipFile.ExtractToDirectory(received, folder);   // refuses an entry that would land outside it
                File.Delete(received);
                return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => IsVenueMagicProject(Path.GetFileName(f)))
                    .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(f => f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault();
            });
            return project is null ? ($"There's no VenueMagic project (.vmp) in {name}.", "") : (null, project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ($"Couldn't keep {name} on the show computer: {ex.Message}", "");
        }

        static bool IsVenueMagicProject(string name) =>
            name.EndsWith(".vmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".vmp.bak", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Writes what arrives into the folder under a name not taken there ("scream 2.wav"), as a hidden part file until
    /// it has all arrived, so a broken-off upload never looks like a whole file. Its path.
    /// </summary>
    static async Task<string> ReceiveAsync(Stream content, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        string part = Path.Combine(folder, $".{Guid.NewGuid():N}.part");
        try
        {
            await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await content.CopyToAsync(file);
            string stem = name[..^Path.GetExtension(name).Length], extension = Path.GetExtension(name);
            for (int i = 1; ; i++)
            {
                string target = Path.Combine(folder, i == 1 ? name : $"{stem} {i}{extension}");
                if (File.Exists(target) || Directory.Exists(target)) continue;
                File.Move(part, target);
                return target;
            }
        }
        finally
        {
            if (File.Exists(part)) File.Delete(part);
        }
    }

    /// <summary>
    /// Writes a show as a zip file with its folder inside: the open one (null; saved first), or one in the library by
    /// name. Its name, or why it couldn't.
    /// </summary>
    public async Task<(string? Error, string Name)> ZipAsync(string? name, string zipPath)
    {
        string folder;
        if (name is null)
        {
            if (NeedsFirstSave || _session.ShowFolder is not { } current) return ("This show hasn't been saved yet: File → Save gives it a name first.", "");
            folder = current;
        }
        else
        {
            if (TimelineNames.Problem(name) is { } invalid) return (invalid, "");
            folder = Path.GetFullPath(Path.Combine(_paths.ShowsDirectory, name));
            if (!ShowFolderStore.IsShowFolder(folder)) return ($"There's no show called {name} any more.", "");
        }
        string showName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        bool open = IsOpen(folder);
        if (open && IsDirty && !await WriteAsync(folder: null)) return ($"Couldn't save {showName} first: see the show computer.", "");

        // An automatic save of the open show mustn't be writing into it while it's read.
        if (open) await _saveGate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
                System.IO.Compression.ZipFile.CreateFromDirectory(folder, zipPath, System.IO.Compression.CompressionLevel.Fastest, includeBaseDirectory: true);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ($"Couldn't zip {showName}: {ex.Message}", "");
        }
        finally
        {
            if (open) _saveGate.Release();
        }
        return (null, showName);
    }

    /// <summary>Everything in the show's folder, then the copy's show.json takes its new name.</summary>
    static void CopyShow(string from, string to, string name)
    {
        Directory.CreateDirectory(to);
        foreach (string directory in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));

        string showFile = Path.Combine(to, ShowFolderStore.ShowFileName);
        if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(showFile)) is System.Text.Json.Nodes.JsonObject show)
        {
            show["name"] = name;
            File.WriteAllText(showFile, show.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
    }

    /// <summary>
    /// Save, asked for by a device. Only where the show is saved already: the folder picker is on the show computer, so
    /// a device can't choose a place.
    /// </summary>
    public async Task<string?> SaveForDeviceAsync()
    {
        if (NeedsFirstSave) return "This show hasn't got a name yet: use File → Save.";
        return await WriteAsync(folder: null) ? null : "Couldn't save the show: see the show computer.";
    }

    public async Task<string?> NewForDeviceAsync(bool discardUnsaved)
    {
        if (await ReadyToLeaveAsync(discardUnsaved) is { } problem) return problem;
        await NewAsync();
        Say("New show.");
        return null;
    }

    public async Task<string?> OpenByNameAsync(string name, bool discardUnsaved)
    {
        // TimelineNames.Problem refuses separators and leading dots, so a name can't reach outside the shows folder.
        if (TimelineNames.Problem(name) is { } invalid) return invalid;
        string folder = Path.GetFullPath(Path.Combine(_paths.ShowsDirectory, name));
        if (!ShowFolderStore.IsShowFolder(folder)) return $"There's no show called {name} any more.";
        if (await ReadyToLeaveAsync(discardUnsaved) is { } problem) return problem;
        await OpenAsync(folder);
        return _session.ShowFolder == folder ? null : $"Couldn't open {name}: see the show computer.";
    }

    /// <summary>
    /// Save As, by name in the shows folder. A show that was never saved is saved there under that name, and saves
    /// itself from then on. A saved one is copied there (its latest changes first) and the copy is opened, so work
    /// goes on in the copy and the original stays as it was saved.
    /// </summary>
    public async Task<string?> SaveAsByNameAsync(string name)
    {
        if (TimelineNames.Problem(name) is { } invalid) return invalid;
        if (!NeedsFirstSave && _session.ShowFolder is { } current)
        {
            if (await CopyAsync(current, ShowName, name) is { } problem) return problem;
            string copy = Path.GetFullPath(Path.Combine(_paths.ShowsDirectory, name));
            await OpenAsync(copy);
            return _session.ShowFolder == copy ? null : $"Couldn't open {name}: see the show computer.";
        }
        try
        {
            Directory.CreateDirectory(_paths.ShowsDirectory);
            if (NameIsTaken(_paths.ShowsDirectory, name)) return $"There's already a show called {name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't use {_paths.ShowsDirectory}: {ex.Message}";
        }

        string oldName = _session.Project.Name;
        _session.Project.Name = name;
        if (!await WriteAsync(Path.Combine(_paths.ShowsDirectory, name)))
        {
            _session.Project.Name = oldName;
            return "Couldn't save the show: see the show computer.";
        }
        Renamed?.Invoke();
        return null;
    }

    public async Task<string?> RenameAsync(string name)
    {
        if (NeedsFirstSave || _session.ShowFolder is not { } folder) return "This show hasn't got a name yet: use File → Save.";
        if (TimelineNames.Problem(name) is { } invalid) return invalid;
        if (name == Path.GetFileName(folder)) return null;
        string parent = Path.GetDirectoryName(folder)!;
        string target = Path.Combine(parent, name);

        // An automatic save mustn't be writing into the folder while it moves.
        await _saveGate.WaitAsync();
        try
        {
            bool onlyCaseChanges = string.Equals(name, Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase);
            if (!onlyCaseChanges && NameIsTaken(parent, name)) return $"There's already a show called {name}.";
            Directory.Move(folder, target);
            _session.FolderMoved(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't rename the show, so nothing changed. A file in its folder may be in use: {ex.Message}";
        }
        finally
        {
            _saveGate.Release();
        }

        _session.Project.Name = name;
        MarkDirty();   // show.json holds the name too
        _settings.RemoveRecentShow(folder);
        await RememberAsync();
        Renamed?.Invoke();
        Changed?.Invoke();
        return null;
    }

    /// <summary>Case-insensitive, since a Windows folder can't differ from another by case alone.</summary>
    static bool NameIsTaken(string folder, string name) =>
        Directory.EnumerateFileSystemEntries(folder).Any(entry => string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Before another show replaces this one: a saved show is simply saved, as auto-save would in a moment. There's
    /// nowhere to save one that was never named, so the device (or the window) has to ask its user first. Null when
    /// it's fine to go on, otherwise why not.
    /// </summary>
    public async Task<string?> ReadyToLeaveAsync(bool discardUnsaved)
    {
        if (!IsDirty) return null;
        if (NeedsFirstSave) return discardUnsaved ? null : "This show hasn't been saved, and would be lost.";
        return await WriteAsync(folder: null) ? null : "Couldn't save the open show, so it stays open: see the show computer.";
    }
}
