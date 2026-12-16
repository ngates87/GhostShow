using GhostShow.Core.Storage;
using Microsoft.Win32;

namespace GhostShow.App;

/// <summary>
/// Whether GhostShow starts when this person logs in to this computer, with only its tray icon
/// (<see cref="App.BackgroundArgument"/>), so the show, and Remote Access if it's on, is there without anyone opening
/// it (docs/plan-remote.md, step 7 part 6). Kept where the operating system looks, not in GhostShow's settings, so the
/// installer's choice and the app's are the same thing: on Windows the GhostShow value of the user's Run key, on Linux
/// an autostart entry. Not offered elsewhere (macOS), or for a copy run on other settings (GHOSTSHOW_CONFIG_DIR).
/// </summary>
public abstract class StartAtLogin
{
    /// <summary>The Run key's value name, and the autostart entry's file name: the installer uses the same.</summary>
    public const string Name = "GhostShow";

    /// <summary>What starts: this program, with only its tray icon.</summary>
    public static string Command(string program) => $"\"{program}\" {App.BackgroundArgument}";

    /// <summary>This computer's, for this program; null where it isn't offered.</summary>
    public static StartAtLogin? ForThisComputer()
    {
        if (Environment.GetEnvironmentVariable(AppPaths.ConfigDirectoryVariable) is { Length: > 0 }) return null;
        if (Environment.ProcessPath is not { } program) return null;
        if (OperatingSystem.IsWindows()) return new WindowsRunKey(program);
        if (OperatingSystem.IsLinux())
        {
            string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return new LinuxAutostart(Path.Combine(config, "autostart"), program);
        }
        return null;
    }

    /// <summary>Whether it starts at login (whichever copy of GhostShow was registered: an upgrade keeps the same place).</summary>
    public abstract bool IsOn { get; }

    /// <summary>Starts at login from now on, or doesn't. False (and unchanged) if the system wouldn't let it.</summary>
    public abstract bool Set(bool on);
}

/// <summary>Windows: the user's Run key, as the installer writes it.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsRunKey(string program, string key = @"Software\Microsoft\Windows\CurrentVersion\Run") : StartAtLogin
{
    public override bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(key);
            return run?.GetValue(Name) is string;
        }
    }

    public override bool Set(bool on)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(key);
            if (on) run.SetValue(Name, Command(program));
            else run.DeleteValue(Name, throwOnMissingValue: false);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }
}

/// <summary>Linux: an XDG autostart entry (GNOME, KDE, Xfce and the rest).</summary>
public sealed class LinuxAutostart(string folder, string program) : StartAtLogin
{
    string File => Path.Combine(folder, $"{Name.ToLowerInvariant()}.desktop");

    public override bool IsOn => System.IO.File.Exists(File);

    public override bool Set(bool on)
    {
        try
        {
            if (!on)
            {
                System.IO.File.Delete(File);
                return true;
            }
            Directory.CreateDirectory(folder);
            System.IO.File.WriteAllText(File, $"""
                [Desktop Entry]
                Type=Application
                Name=GhostShow
                Comment=Runs the show, with its icon in the tray
                Exec={Command(program)}
                X-GNOME-Autostart-enabled=true

                """);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
