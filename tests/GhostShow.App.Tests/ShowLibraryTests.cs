using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using GhostShow.App.ViewModels;
using GhostShow.Core.Storage;
using Xunit;
using Page = GhostShow.App.ViewModels.Page;
using TabStrip = Avalonia.Controls.Primitives.TabStrip;

namespace GhostShow.App.Tests;

/// <summary>
/// The library (docs/plan-remote.md, step 8): the shows in the shows folder, listed on Home on every device and
/// opened and copied there by name. These work the show computer's window, which does it over its connection as a
/// device does; the questions are laid over the page, as in a browser.
/// </summary>
public sealed class ShowLibraryTests
{
    static T Finish<T>(Task<T> task)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < until) WindowRig.Pump(20);
        Assert.True(task.IsCompleted, "It didn't finish in 10 seconds.");
        return task.Result;
    }

    static void Until(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, $"Timed out waiting until {what}.");
            WindowRig.Pump(20);
        }
    }

    static Button ButtonSaying(WindowRig rig, string text) =>
        rig.Find<Button>(b => (b.Content as string == text || b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text)) && b.IsEffectivelyVisible);

    /// <summary>Two shows in the library: "Scares" (saved first) and "Big night", which is open.</summary>
    static void TwoShows(WindowRig rig)
    {
        var files = rig.Server.Files;
        Assert.Null(Finish(files.SaveAsByNameAsync("Scares")));
        Assert.Null(Finish(files.NewForDeviceAsync(discardUnsaved: true)));
        Assert.Null(Finish(files.SaveAsByNameAsync("Big night")));
        rig.ViewModel.ShowEditor();
        WindowRig.Pump(200);
    }

    [Fact]
    public Task Ctrl_O_shows_Home_over_the_open_show_with_the_library_and_Back_returns_to_it() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        TwoShows(rig);

        rig.Key(Key.O, RawInputModifiers.Control);
        Until(() => rig.ViewModel.ShowLibrary.Shows.Count == 2, "the library arrived");

        Assert.Equal(Page.Home, rig.ViewModel.CurrentPage);
        Assert.True(rig.ViewModel.IsShowOpen);
        Assert.Equal(["Big night", "Scares"], rig.ViewModel.ShowLibrary.Shows.Select(s => s.Name));   // the latest first
        Assert.Equal([true, false], rig.ViewModel.ShowLibrary.Shows.Select(s => s.IsOpen));
        WindowRig.Pump(100);
        Assert.True(rig.Find<TextBlock>(t => t.Text == "Open now").IsEffectivelyVisible);
        Assert.False(rig.Find<TabStrip>(t => t.Classes.Contains("sections")).IsEffectivelyVisible);
        Assert.False(rig.Find<Views.TimelineView>().IsEffectivelyVisible);

        rig.Click(rig.CenterOf(ButtonSaying(rig, "← Back to the show")));
        Assert.Equal(Page.Timeline, rig.ViewModel.CurrentPage);
        Assert.True(rig.Find<TabStrip>(t => t.Classes.Contains("sections")).IsEffectivelyVisible);
    });

    [Fact]
    public Task Going_to_a_section_leaves_Home() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        rig.ViewModel.OpenCommand.Execute(null);
        WindowRig.Pump();
        Assert.Equal(Page.Home, rig.ViewModel.CurrentPage);

        rig.Key(Key.D3, RawInputModifiers.Control);   // Audio
        Assert.Equal(Page.Audio, rig.ViewModel.CurrentPage);
        rig.ViewModel.OpenCommand.Execute(null);
        rig.Key(Key.D3, RawInputModifiers.Control);   // the section already chosen: Home goes all the same
        Assert.Equal(Page.Audio, rig.ViewModel.CurrentPage);
    });

    [Fact]
    public Task A_show_in_the_library_opens_from_Home_and_the_editor_shows_it() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        TwoShows(rig);
        rig.ViewModel.OpenCommand.Execute(null);
        Until(() => rig.ViewModel.ShowLibrary.Shows.Count == 2, "the library arrived");
        WindowRig.Pump(100);

        rig.Click(rig.CenterOf(ButtonSaying(rig, "Scares")));
        Until(() => rig.ViewModel.CurrentPage == Page.Timeline, "the editor showed the show");

        Assert.Equal("Scares", Path.GetFileName(rig.Session.ShowFolder));
        Until(() => rig.ViewModel.Title == "GhostShow — Scares", "the window's copy followed");
    });

    [Fact]
    public Task Duplicate_asks_for_a_name_over_the_page_and_the_copy_is_listed_with_the_latest_changes() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        TwoShows(rig);
        rig.Session.Project.Fixtures.Add(new() { Name = "Strobe", ProfileId = "generic/dimmer", ModeName = "1 channel", StartAddress = 40 });
        rig.Server.Files.MarkDirty();   // not saved yet: the copy has it all the same
        rig.ViewModel.OpenCommand.Execute(null);
        Until(() => rig.ViewModel.ShowLibrary.Shows.Count == 2, "the library arrived");
        WindowRig.Pump(100);

        var duplicate = rig.Find<Button>(b => b.Content as string == "Duplicate…" && b.DataContext is LibraryShowRow { Name: "Big night" });
        rig.Click(rig.CenterOf(duplicate));
        var question = rig.ViewModel.Question;
        Assert.NotNull(question);
        Assert.Equal("Big night copy", question.Name);
        WindowRig.Pump(100);
        var box = rig.Find<TextBox>(t => t.Name == "NameBox");
        Assert.True(box.IsFocused);

        // A name that's taken is refused, and the question stays to correct it.
        question.Name = "scares";
        rig.Key(Key.Enter);
        Until(() => question.Problem is not null, "the name was refused");
        Assert.Same(question, rig.ViewModel.Question);
        Assert.Contains("already a show called scares", question.Problem);

        question.Name = "Big night, take 2";
        rig.Key(Key.Enter);
        Until(() => rig.ViewModel.Question is null, "the question went");
        Until(() => rig.ViewModel.ShowLibrary.Shows.Count == 3, "the copy was listed");
        var copy = rig.ViewModel.ShowLibrary.Shows.Single(s => s.Name == "Big night, take 2");
        Assert.False(copy.IsOpen);
        Assert.Equal("Big night", Path.GetFileName(rig.Session.ShowFolder));   // the copy isn't opened

        var loaded = Finish(ShowFolderStore.LoadAsync(Path.Combine(rig.Server.Files.ShowsFolder, "Big night, take 2")));
        Assert.Equal("Big night, take 2", loaded.Project!.Name);
        Assert.Contains(loaded.Project.Fixtures, f => f.Name == "Strobe");
    });

    [Fact]
    public Task Esc_cancels_a_question_and_keys_don_t_reach_the_page_meanwhile() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        TwoShows(rig);
        rig.ViewModel.OpenCommand.Execute(null);
        Until(() => rig.ViewModel.ShowLibrary.Shows.Count == 2, "the library arrived");
        WindowRig.Pump(100);
        rig.Click(rig.CenterOf(rig.Find<Button>(b => b.Content as string == "Duplicate…")));
        var question = rig.ViewModel.Question!;

        rig.Key(Key.Space);   // types a space in the name; doesn't play
        Assert.Equal(Core.Playback.TransportState.Stopped, rig.Status.State);
        rig.Key(Key.Escape);

        Assert.Null(rig.ViewModel.Question);
        Assert.Null(Finish(question.Answer));
        Assert.Equal(2, rig.Server.Files.SavedShows().Count);
    });

    [Fact]
    public Task A_show_saved_elsewhere_is_listed_under_its_own_heading_not_in_the_library() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        TwoShows(rig);
        var elsewhere = Path.Combine(Path.GetTempPath(), "ghostshow-ui-tests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(elsewhere);   // an empty folder is used as it is
            Assert.True(Finish(rig.Server.Files.SaveAsAsync(elsewhere)));
            Until(() => rig.ViewModel.RecentShows.Count == 3, "the recent list had it");

            Assert.Equal([elsewhere], rig.ViewModel.RecentElsewhere.Select(r => r.Path));
        }
        finally
        {
            if (Directory.Exists(elsewhere)) Directory.Delete(elsewhere, recursive: true);
        }
    });

    [Theory]
    [InlineData("2026-12-16T20:30:00Z", "Saved today at 20:30")]
    [InlineData("2026-12-15T09:05:00Z", "Saved yesterday at 09:05")]
    [InlineData("2026-03-02T12:00:00Z", "Saved 2 Mar")]
    [InlineData("2025-12-16T12:00:00Z", "Saved 16 Dec 2025")]
    public void When_a_show_was_saved_is_said_simply(string saved, string expected)
    {
        var now = DateTime.Parse("2026-12-16T22:00:00Z", null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        Assert.Equal(expected, LibraryShowRow.DescribeSaved(DateTime.Parse(saved, null, System.Globalization.DateTimeStyles.AdjustToUniversal), now, TimeZoneInfo.Utc));
    }
}
