namespace GhostShow.Core.Storage;

/// <summary>Where GhostShow keeps per-machine files. Overridable so tests and portable installs can use other folders.</summary>
public sealed record AppPaths(string ConfigDirectory)
{
    /// <summary>
    /// Linux: ~/.config/GhostShow. Windows: %APPDATA%\GhostShow. macOS: ~/Library/Application Support/GhostShow.
    /// GHOSTSHOW_CONFIG_DIR puts everything in that folder instead, shows included: a run that mustn't touch this
    /// computer's adapters, ports or shows (a load test, say) points it at an empty one, and every universe is simulated.
    /// </summary>
    public static AppPaths Default { get; } =
        Environment.GetEnvironmentVariable(ConfigDirectoryVariable) is { Length: > 0 } custom
            ? new(Path.GetFullPath(custom))
            : new(Path.Combine(FolderPath(Environment.SpecialFolder.ApplicationData), "GhostShow"))
            {
                ShowsDirectory = Path.Combine(FolderPath(Environment.SpecialFolder.MyDocuments), "GhostShow"),
            };

    public const string ConfigDirectoryVariable = "GHOSTSHOW_CONFIG_DIR";

    /// <summary>
    /// Where a show named from a device is saved, one folder per show: Documents/GhostShow on a real install. A device
    /// can't choose a place, since the desktop's folder picker is on the show computer. Inside the config folder
    /// otherwise, so tests never touch the real Documents.
    /// </summary>
    public string ShowsDirectory { get; init; } = Path.Combine(ConfigDirectory, "shows");

    // Without DoNotVerify, GetFolderPath returns "" when the folder doesn't exist yet (e.g. a fresh ~/.config),
    // which would silently turn every path relative to the working directory.
    static string FolderPath(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    public string MachineSettingsFile => Path.Combine(ConfigDirectory, "machine.json");

    /// <summary>What ended GhostShow, if something did: every other log is in memory or on the console, and goes with it.</summary>
    public string CrashLogFile => Path.Combine(ConfigDirectory, "crash.log");

    /// <summary>The user's own fixture profiles (.json or .qxf). Profiles here replace built-in ones with the same ID.</summary>
    public string UserProfilesDirectory => Path.Combine(ConfigDirectory, "profiles");

    /// <summary>Where QLC+ installs its fixture library on each OS, plus QLC+'s per-user folder. Missing ones are skipped.</summary>
    public static IReadOnlyList<string> QlcPlusFixtureDirectories
    {
        get
        {
            string home = FolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsWindows())
                return [@"C:\QLC+\Fixtures", Path.Combine(home, "QLC+", "Fixtures")];
            if (OperatingSystem.IsMacOS())
                return ["/Applications/QLC+.app/Contents/Resources/Fixtures", Path.Combine(home, "Library", "Application Support", "QLC+", "Fixtures")];
            return ["/usr/share/qlcplus/fixtures", Path.Combine(home, ".qlcplus", "fixtures")];
        }
    }
}
