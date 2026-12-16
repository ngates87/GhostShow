using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using GhostShow.App.Client;

namespace GhostShow.App.ViewModels;

/// <summary>
/// The library: the shows in the show computer's shows folder (Documents/GhostShow), as Home lists them on every device,
/// the show computer's own window included. It asks over the connection ("listShows"), and the shell opens and
/// duplicates them by name (see <see cref="ConnectedShellViewModel"/>; docs/plan-remote.md, step 8).
/// </summary>
public sealed partial class ShowLibraryViewModel : ObservableObject
{
    readonly RemoteLink _link;

    internal ShowLibraryViewModel(RemoteLink link)
    {
        _link = link;
        // The answer may come on the connection's thread.
        link.Shows += message => Dispatcher.UIThread.Post(() => Show(message));
    }

    /// <summary>The most recently saved first.</summary>
    public ObservableCollection<LibraryShowRow> Shows { get; } = new();

    /// <summary>The list has come at least once (until then, "no shows" would be wrong).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasLoaded { get; private set; }

    /// <summary>There are no shows in the shows folder yet.</summary>
    public bool IsEmpty => HasLoaded && Shows.Count == 0;

    /// <summary>Asks the show computer for the list again; it arrives as a "shows" message.</summary>
    public void Refresh() => _link.Send("listShows");

    void Show(JsonObject message)
    {
        var now = DateTime.UtcNow;
        var rows = message["shows"]?.AsArray().OfType<JsonObject>().Select(show => new LibraryShowRow(
            show["name"]?.GetValue<string>() ?? "",
            DateTime.TryParse(show["saved"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var saved) ? saved : DateTime.MinValue,
            show["open"]?.GetValue<bool>() == true,
            now)).Where(row => row.Name.Length > 0).ToList() ?? [];
        Shows.Clear();
        foreach (var row in rows) Shows.Add(row);
        HasLoaded = true;
        OnPropertyChanged(nameof(IsEmpty));
    }
}

/// <summary>A show in the library: its name, when it was saved (UTC), and whether it's the one open.</summary>
/// <param name="Now">When the list arrived (UTC), for "today" and "yesterday".</param>
public sealed record LibraryShowRow(string Name, DateTime Saved, bool IsOpen, DateTime Now)
{
    public string SavedText => DescribeSaved(Saved, Now, TimeZoneInfo.Local);

    /// <summary>"Saved today at 21:30", "Saved yesterday at 09:05", "Saved 3 Dec", "Saved 3 Dec 2025", in this time zone.</summary>
    public static string DescribeSaved(DateTime savedUtc, DateTime nowUtc, TimeZoneInfo zone)
    {
        if (savedUtc == DateTime.MinValue) return "";
        var saved = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(savedUtc, DateTimeKind.Utc), zone);
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone).Date;
        var english = CultureInfo.InvariantCulture;
        if (saved.Date == today) return $"Saved today at {saved.ToString("HH:mm", english)}";
        if (saved.Date == today.AddDays(-1)) return $"Saved yesterday at {saved.ToString("HH:mm", english)}";
        return saved.Year == today.Year ? $"Saved {saved.ToString("d MMM", english)}" : $"Saved {saved.ToString("d MMM yyyy", english)}";
    }
}
