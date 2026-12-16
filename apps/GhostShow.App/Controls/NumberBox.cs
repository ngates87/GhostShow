using Avalonia.Controls;

namespace GhostShow.App.Controls;

/// <summary>
/// The screens' number box: a NumericUpDown whose number can't be emptied. Clearing it to type another number leaves
/// the number as it was, and leaving the box empty shows it again. A plain NumericUpDown makes its value null, which no
/// number on the screens can hold, so its binding failed and showed a raw InvalidCastException under the box (pushing
/// the toolbar around). Styled as a NumericUpDown.
/// </summary>
public class NumberBox : NumericUpDown
{
    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    /// <summary>No number (the box cleared) keeps the number it had; before it has one, there's nothing to keep.</summary>
    protected override decimal? OnCoerceValue(decimal? baseValue) => base.OnCoerceValue(baseValue ?? Value);
}
