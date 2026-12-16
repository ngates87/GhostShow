using Avalonia.Controls;
using Avalonia.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using GhostShow.App.Controls;

namespace GhostShow.App.Tests;

/// <summary>
/// The screens' number boxes (<see cref="NumberBox"/>): a box cleared while typing a new number keeps the number it had,
/// rather than failing to give a number to a property that must have one (docs/plan-remote.md, step 9).
/// </summary>
public partial class NumberBoxTests
{
    sealed partial class Lengthy : ObservableObject
    {
        [ObservableProperty]
        public partial decimal Seconds { get; set; } = 30;
    }

    static (Window Window, T Box, Lengthy Source) Show<T>() where T : NumericUpDown, new()
    {
        var source = new Lengthy();
        var box = new T { Minimum = 0, Maximum = 600, DataContext = source };
        box.Bind(NumericUpDown.ValueProperty, new Binding(nameof(Lengthy.Seconds)) { Mode = BindingMode.TwoWay });
        var focusAway = new Button();
        var window = new Window { Content = new StackPanel { Children = { box, focusAway } } };
        window.Show();
        WindowRig.Pump(50);
        return (window, box, source);
    }

    [Fact]
    public Task A_plain_number_box_cleared_fails_to_give_its_number_back_which_is_why_the_screens_don_t_use_one() => Ui.Run(() =>
    {
        var (window, box, source) = Show<NumericUpDown>();

        box.Text = "";
        WindowRig.Pump(50);

        Assert.Null(box.Value);
        Assert.True(DataValidationErrors.GetHasErrors(box));   // the raw InvalidCastException, under the box
        Assert.Equal(30, source.Seconds);
        window.Close();
    });

    [Fact]
    public Task Cleared_it_keeps_its_number_and_shows_it_again_on_leaving_the_box() => Ui.Run(() =>
    {
        var (window, box, source) = Show<NumberBox>();
        box.Focus();

        box.Text = "";
        WindowRig.Pump(50);

        Assert.Equal(30, box.Value);
        Assert.False(DataValidationErrors.GetHasErrors(box));
        Assert.Equal("", box.Text);   // left alone while typing

        box.Text = "12.5";
        WindowRig.Pump(50);
        Assert.Equal(12.5m, source.Seconds);

        box.Text = " ";
        ((StackPanel)window.Content!).Children[1].Focus();
        WindowRig.Pump(50);
        Assert.Equal(12.5m, source.Seconds);
        Assert.Equal(12.5m, box.Value);
        Assert.False(string.IsNullOrWhiteSpace(box.Text));
        window.Close();
    });
}
