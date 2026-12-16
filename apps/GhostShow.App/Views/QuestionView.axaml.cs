using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GhostShow.App.ViewModels;

namespace GhostShow.App.Views;

/// <summary>
/// A question over the page (<see cref="QuestionViewModel"/>). It takes the keyboard while it's there: the cursor in the
/// name, or on the default button; Enter answers, Esc cancels, and no key reaches the page behind.
/// </summary>
public partial class QuestionView : UserControl
{
    public QuestionView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is QuestionViewModel) Dispatcher.UIThread.Post(TakeFocus, DispatcherPriority.Loaded);
    }

    void TakeFocus()
    {
        if (DataContext is not QuestionViewModel question) return;
        if (question.AsksForName)
        {
            NameBox.Focus();
            NameBox.SelectAll();
            return;
        }
        // The default choice: the last button.
        this.GetVisualDescendants().OfType<Button>().LastOrDefault()?.Focus();
    }

    async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not QuestionViewModel question) return;
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                question.Cancel();
                break;
            case Key.Enter:
                e.Handled = true;
                await question.ChooseDefaultAsync();
                break;
        }
    }
}
