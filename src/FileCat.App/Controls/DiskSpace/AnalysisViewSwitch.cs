using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace FileCat.App.Controls.DiskSpace;

/// <summary>
/// A segmented choice (M-01): one toggle per view, exactly one of them on. It replaces the view combo box, so the
/// views are one click apart and the choice shows without opening anything.
/// </summary>
internal sealed class AnalysisViewSwitch : StackPanel
{
    private readonly ToggleButton[] _choices;
    private int _selected = -1;

    public AnalysisViewSwitch(string name, params string[] labels)
    {
        Orientation = Orientation.Horizontal;
        Items = labels;
        AutomationProperties.SetName(this, name);
        _choices = new ToggleButton[labels.Length];
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var choice = new ToggleButton
            {
                Content = labels[i], Padding = new Thickness(10, 2), MinHeight = 28,
                CornerRadius = new CornerRadius(i == 0 ? 4 : 0, i == labels.Length - 1 ? 4 : 0, i == labels.Length - 1 ? 4 : 0, i == 0 ? 4 : 0)
            };
            AutomationProperties.SetName(choice, labels[i]);
            choice.Click += (_, _) => SelectedIndex = index;
            _choices[i] = choice; Children.Add(choice);
        }
        SelectedIndex = 0;
    }

    public IReadOnlyList<string> Items { get; }

    /// <summary>The toggle that shows one choice (for keyboard and automation checks).</summary>
    internal ToggleButton Choice(int index) => _choices[index];

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            if (value < 0 || value >= _choices.Length) throw new ArgumentOutOfRangeException(nameof(value));
            bool changed = value != _selected;
            _selected = value;
            // A click toggles its own button before this runs; keep exactly the chosen one on.
            for (int i = 0; i < _choices.Length; i++) _choices[i].IsChecked = i == value;
            if (changed) SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? SelectionChanged;
}
