using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace GhostShow.App.ViewModels;

/// <summary>
/// A question laid over the page (<see cref="ShellViewModel.Question"/>), the same on every device: a browser page can't
/// open a second window, so the show computer's window asks this way too. Either a choice between buttons, or a name
/// to type, which stays open until the show computer accepts it so a refused name can be corrected. Enter picks the
/// last choice, Esc cancels.
/// </summary>
public sealed partial class QuestionViewModel : ObservableObject
{
    readonly TaskCompletionSource<string?> _answer = new();
    readonly Func<string, Task<string?>>? _submitName;

    QuestionViewModel(string title, string text, string? name, Func<string, Task<string?>>? submitName, string note, IReadOnlyList<string> choices)
    {
        Title = title;
        Text = text;
        Name = name ?? "";
        AsksForName = name is not null;
        _submitName = submitName;
        Note = note;
        Choices = [new QuestionChoice("Cancel", IsDefault: false, IsCancel: true), .. choices.Select((label, i) => new QuestionChoice(label, i == choices.Count - 1, IsCancel: false))];
    }

    /// <summary>A choice: each label a button after Cancel, the last one the default.</summary>
    public static QuestionViewModel Choice(string title, string text, params string[] choices) => new(title, text, null, null, "", choices);

    /// <summary>
    /// A name to give. <paramref name="submit"/> tries it: null when it's done, otherwise why not (shown under the box,
    /// and the question stays).
    /// </summary>
    public static QuestionViewModel ForName(string title, string confirm, string suggested, Func<string, Task<string?>> submit, string note = "") =>
        new(title, "", suggested, submit, note, [confirm]);

    public string Title { get; }

    /// <summary>What's being asked, in a sentence or two (empty for a name).</summary>
    public string Text { get; }

    /// <summary>Under the box, in small print (empty: nothing).</summary>
    public string Note { get; }

    public bool AsksForName { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    /// <summary>Why the name wasn't accepted (null: nothing to say).</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>Waiting for the show computer to accept the name: the buttons wait too.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseCommand))]
    public partial bool IsWorking { get; private set; }

    /// <summary>Cancel first, then the choices; the last is the default (Enter).</summary>
    public IReadOnlyList<QuestionChoice> Choices { get; }

    /// <summary>The label chosen, or for a name the name accepted; null if cancelled.</summary>
    public Task<string?> Answer => _answer.Task;

    /// <summary>Answered or cancelled: it's taken off the page.</summary>
    public event Action? Closed;

    [RelayCommand(CanExecute = nameof(CanChoose), AllowConcurrentExecutions = true)]   // Cancel stays while a name is tried
    async Task Choose(QuestionChoice? choice)
    {
        if (choice is null || choice.IsCancel)
        {
            Close(null);
            return;
        }
        if (_submitName is null)
        {
            Close(choice.Label);
            return;
        }
        string name = Name.Trim();
        Problem = null;
        IsWorking = true;
        string? problem;
        try
        {
            problem = await _submitName(name);
        }
        finally
        {
            IsWorking = false;
        }
        if (problem is null) Close(name);
        else Problem = problem;
    }

    bool CanChoose(QuestionChoice? choice) => !IsWorking || choice?.IsCancel == true;

    /// <summary>Enter: the default choice.</summary>
    public Task ChooseDefaultAsync() => ChooseCommand.CanExecute(Choices[^1]) ? ChooseCommand.ExecuteAsync(Choices[^1]) : Task.CompletedTask;

    /// <summary>Esc, or another question takes its place.</summary>
    public void Cancel() => Close(null);

    void Close(string? answer)
    {
        if (!_answer.TrySetResult(answer)) return;
        Closed?.Invoke();
    }
}

/// <summary>One of a question's buttons.</summary>
public sealed record QuestionChoice(string Label, bool IsDefault, bool IsCancel);
