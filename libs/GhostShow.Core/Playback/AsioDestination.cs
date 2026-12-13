namespace GhostShow.Core.Playback;

/// <summary>
/// How an output patched to ASIO channels is written in the show computer's settings: "ASIO: {driver} 5+6" (a left and a
/// right channel, any two), or "ASIO: {driver} 5" (one channel). Channels count from 1, as on the interface.
/// </summary>
public static class AsioDestination
{
    public const string Prefix = "ASIO: ";

    public static bool IsAsio(string? destination) => destination is not null && destination.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Format(string driver, int left, int? right) =>
        right is { } r ? $"{Prefix}{driver} {left}+{r}" : $"{Prefix}{driver} {left}";

    /// <summary>The driver and channels (from 1) a destination names; false if it isn't an ASIO one.</summary>
    public static bool TryParse(string? destination, out string driver, out int left, out int? right)
    {
        (driver, left, right) = ("", 0, null);
        if (!IsAsio(destination)) return false;
        int space = destination!.LastIndexOf(' ');
        if (space <= Prefix.Length) return false;
        var channels = destination[(space + 1)..].Split('+');
        if (channels.Length is < 1 or > 2 || !int.TryParse(channels[0], out left) || left < 1) return false;
        if (channels.Length == 2)
        {
            if (!int.TryParse(channels[1], out int r) || r < 1) return false;
            right = r;
        }
        driver = destination[Prefix.Length..space];
        return true;
    }
}
