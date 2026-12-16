using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using GhostShow.App.Client;
using GhostShow.App.ViewModels;
using GhostShow.Core.Fixtures;
using GhostShow.Core.Storage;
using Xunit;
using Page = GhostShow.App.ViewModels.Page;

namespace GhostShow.App.Tests;

/// <summary>
/// One File menu (docs/plan-remote.md, step 8 part 2): New, Open…, Save, Save As… and Rename… work by name in the
/// library, the same on every device, the show computer's window included; their questions are laid over the page.
/// </summary>
public sealed class FileMenuTests
{
    static T Finish<T>(Task<T> task)
    {
        Until(() => task.IsCompleted, "it finished");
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

    static IEnumerable<string> Library(WindowRig rig) => rig.Server.Files.SavedShows().Select(s => s.Name).Order();

    /// <summary>Waits for the question over the page.</summary>
    static QuestionViewModel Question(WindowRig rig)
    {
        Until(() => rig.ViewModel.Question is not null, "a question was asked");
        WindowRig.Pump(50);
        return rig.ViewModel.Question!;
    }

    /// <summary>Answers a question by typing a name, then Enter.</summary>
    static void Answer(WindowRig rig, string name)
    {
        var question = Question(rig);
        Assert.True(question.AsksForName);
        question.Name = name;
        rig.Key(Key.Enter);
        Until(() => rig.ViewModel.Question != question, "the name was taken");
    }

    static void Choose(WindowRig rig, string label)
    {
        var question = Question(rig);
        rig.Click(rig.CenterOf(rig.Find<Button>(b => b.Content as string == label && b.IsEffectivelyVisible)));
        Until(() => rig.ViewModel.Question != question, "it was answered");
    }

    [Fact]
    public Task Save_names_a_show_never_saved_over_the_page_and_keeps_it_in_the_library() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        Assert.True(rig.Server.Files.NeedsFirstSave);

        rig.Key(Key.S, RawInputModifiers.Control);
        var question = Question(rig);
        Assert.Equal("Save show", question.Title);
        Answer(rig, "Haunt");

        Assert.False(rig.Server.Files.NeedsFirstSave);
        Assert.Equal(["Haunt"], Library(rig));
        Until(() => rig.ViewModel.Title == "GhostShow — Haunt", "the title followed");
    });

    [Fact]
    public Task Save_As_copies_a_saved_show_under_another_name_and_opens_the_copy() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        Assert.Null(Finish(rig.Server.Files.SaveAsByNameAsync("Scares")));
        WindowRig.Pump(200);

        rig.Key(Key.S, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("Scares 2", Question(rig).Name);
        Answer(rig, "Scares, the long version");

        Assert.Equal(["Scares", "Scares, the long version"], Library(rig));
        Assert.Equal("Scares, the long version", Path.GetFileName(rig.Session.ShowFolder));
        Assert.Equal("Scares, the long version", rig.Session.Project.Name);
        Until(() => rig.ViewModel.Title == "GhostShow — Scares, the long version", "the window followed");
    });

    [Fact]
    public Task Rename_renames_the_open_show_and_its_folder() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        Assert.Null(Finish(rig.Server.Files.SaveAsByNameAsync("Scares")));
        WindowRig.Pump(200);

        rig.ViewModel.RenameCommand.Execute(null);
        Assert.Equal("Scares", Question(rig).Name);
        Answer(rig, "Frights");

        Assert.Equal(["Frights"], Library(rig));
        Assert.Equal("Frights", Path.GetFileName(rig.Session.ShowFolder));
    });

    [Fact]
    public Task Leaving_a_show_never_saved_asks_whether_to_lose_it() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        var files = rig.Server.Files;
        files.MarkDirty();
        WindowRig.Pump(100);

        rig.Key(Key.N, RawInputModifiers.Control);
        var question = Question(rig);
        Assert.Equal("Lose this show?", question.Title);
        Assert.Equal(["Cancel", "Don't save", "Save it first…"], question.Choices.Select(c => c.Label));
        Choose(rig, "Cancel");
        Assert.True(files.IsDirty);   // nothing happened

        // Saved first, by name, and then the new show starts.
        rig.Key(Key.N, RawInputModifiers.Control);
        Choose(rig, "Save it first…");
        Answer(rig, "Kept");
        Until(() => files.NeedsFirstSave, "the new show started");
        Assert.Equal(["Kept"], Library(rig));

        // Or lost, when the person says so.
        files.MarkDirty();
        WindowRig.Pump(100);
        var before = rig.Session.Project;
        rig.Key(Key.N, RawInputModifiers.Control);
        Choose(rig, "Don't save");
        Until(() => rig.Session.Project != before, "the new show started");
        Assert.Equal(["Kept"], Library(rig));
        Assert.Equal(Page.Timeline, rig.ViewModel.CurrentPage);
    });

    [Fact]
    public Task A_saved_show_with_changes_is_saved_before_the_window_leaves_it_without_asking() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        var files = rig.Server.Files;
        Assert.Null(Finish(files.SaveAsByNameAsync("Scares")));
        rig.Session.Project.Fixtures.Add(new FixtureInstance { Name = "Strobe", ProfileId = "generic/dimmer", ModeName = "1 channel", StartAddress = 40 });
        files.MarkDirty();   // saved by itself in half a second: Close Show comes first

        rig.Key(Key.W, RawInputModifiers.Control);   // the show computer's own, through IThisComputer
        Until(() => !rig.ViewModel.IsShowOpen, "the show closed");

        Assert.Null(rig.ViewModel.Question);
        var saved = Finish(ShowFolderStore.LoadAsync(Path.Combine(files.ShowsFolder, "Scares")));
        Assert.Contains(saved.Project!.Fixtures, f => f.Name == "Strobe");
    });

    [Fact]
    public Task A_device_works_the_same_File_menu_and_Home() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        using var stop = new CancellationTokenSource();
        // A device's model, as a browser page has it, on a connection of its own.
        var device = new ConnectedShellViewModel(new RemoteShow(WindowConnection.To(rig.Server.Remote), FixtureProfileLoader.LoadBuiltIn()));
        bool arrived = false, status = false;
        device.Connection.Arrived += _ => arrived = true;
        device.Connection.StatusArrived += _ => status = arrived;
        _ = device.Connection.RunAsync(stop.Token);
        try
        {
            Until(() => status, "the show and its status arrived");
            Assert.False(device.IsShowComputer);
            Assert.Equal(Page.Timeline, device.CurrentPage);

            device.SaveCommand.Execute(null);
            Until(() => device.Question is not null, "it asked for a name");
            device.Question!.Name = "From the iPad";
            var saving = device.Question.ChooseDefaultAsync();
            Until(() => saving.IsCompleted && device.Question is null, "it was answered");
            Until(() => !rig.Server.Files.NeedsFirstSave, "the show computer saved it");
            Assert.Equal(["From the iPad"], Library(rig));

            device.OpenCommand.Execute(null);
            Assert.Equal(Page.Home, device.CurrentPage);
            Until(() => device.ShowLibrary.Shows.Count == 1, "the library arrived");
            Assert.True(device.ShowLibrary.Shows[0].IsOpen);
            device.OpenFromLibraryCommand.Execute(device.ShowLibrary.Shows[0]);   // the open one: back to it
            Assert.Equal(Page.Timeline, device.CurrentPage);
        }
        finally
        {
            stop.Cancel();
            WindowRig.Pump(100);
        }
    });

    [Fact]
    public Task A_device_s_page_has_the_menus_shortcuts_but_leaves_Ctrl_N_to_the_browser() => Ui.Run(() =>
    {
        using var rig = new WindowRig();
        using var stop = new CancellationTokenSource();
        var device = new ConnectedShellViewModel(new RemoteShow(WindowConnection.To(rig.Server.Remote), FixtureProfileLoader.LoadBuiltIn()));
        bool arrived = false;
        device.Connection.Arrived += _ => arrived = true;
        _ = device.Connection.RunAsync(stop.Token);
        // The page as a browser shows it: the shared main view on the device's model.
        var page = new Window { Width = 1200, Height = 780, Content = new Views.MainView { DataContext = device } };
        page.Show();
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.Control)
        {
            page.KeyPress(key, modifiers, PhysicalKey.None, null);
            page.KeyRelease(key, modifiers, PhysicalKey.None, null);
            WindowRig.Pump(50);
        }
        try
        {
            Until(() => arrived, "the show arrived");

            Press(Key.D3);
            Assert.Equal(Page.Audio, device.CurrentPage);
            Press(Key.O);
            Assert.Equal(Page.Home, device.CurrentPage);
            Press(Key.S);
            Until(() => device.Question is not null, "Save asked for a name");
            Press(Key.O);   // a question's keys are its own
            Assert.Equal(Page.Home, device.CurrentPage);
            device.Question!.Cancel();

            static MenuItem New(Visual root) => root.GetLogicalDescendants().OfType<MenuItem>().First(m => m.Header as string == "_New Show");
            Assert.Null(New(page).InputGesture);   // a browser keeps Ctrl+N for a window of its own
            Assert.Equal(new KeyGesture(Key.N, KeyModifiers.Control), New(rig.Window).InputGesture);
        }
        finally
        {
            page.Close();
            stop.Cancel();
            WindowRig.Pump(100);
        }
    });
}
