using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>The options of a comparison or of a deployment, one per line.</summary>
internal sealed class OptionsList : StackPanel
{
    private readonly List<Action<OptionValues>> _readers = [];
    private OptionValues? _values;
    private bool _isReading;

    /// <summary>Makes the list.</summary>
    /// <param name="change">Hears what a person changes.</param>
    /// <param name="scopes">Which options to show.</param>
    public void Build(Action<DatabaseOption, string> change, params OptionScope[] scopes)
    {
        foreach (var option in DatabaseOption.All.Where(option => scopes.Contains(option.Scope)))
        {
            if (option.IsBoolean)
            {
                var box = new CheckBox { Content = option.Label, Margin = new(0, 3, 0, 3) };
                box.Click += (_, _) => Change(option, box.IsChecked == true ? "true" : "false");
                Add(option, box, box, values => box.IsChecked = values[option] == "true");
            }
            else if (option.Choices.Length > 0)
            {
                var list = new ComboBox { MinWidth = 180, ItemsSource = option.Choices.Select(option.LabelOf).ToList() };
                list.SelectionChanged += (_, _) => Change(option, option.Choices[Math.Max(0, list.SelectedIndex)]);
                Add(option, list, WithLabel(option, list), values => list.SelectedIndex = Array.IndexOf(option.Choices, values[option]));
            }
            else
            {
                var box = new TextBox { MinWidth = 180 };
                box.LostKeyboardFocus += (_, _) =>
                {
                    Change(option, box.Text.Trim() is { Length: > 0 } text ? text : option.Default);
                    // What cannot be goes away: the box always has what runs.
                    box.Text = _values?[option] ?? box.Text;
                };
                Add(option, box, WithLabel(option, box), values => box.Text = values[option]);
            }
        }

        void Change(DatabaseOption option, string value)
        {
            if (!_isReading)
            {
                change(option, value);
            }
        }
    }

    /// <summary>Shows the values.</summary>
    public void Read(OptionValues values)
    {
        _values = values;
        _isReading = true;
        // Not under the hands of a person.
        _readers.ForEach(reader => reader(values));
        _isReading = false;
    }

    private void Add(DatabaseOption option, FrameworkElement control, UIElement line, Action<OptionValues> read)
    {
        AutomationProperties.SetAutomationId(control, option.Name);
        AutomationProperties.SetName(control, option.Label);
        _readers.Add(values =>
        {
            if (!control.IsKeyboardFocusWithin || control is CheckBox)
            {
                read(values);
            }
        });
        Children.Add(line);
    }

    private static DockPanel WithLabel(DatabaseOption option, FrameworkElement control)
    {
        var line = new DockPanel { Margin = new(0, 3, 0, 3), LastChildFill = false };
        var label = new Label { Content = option.Label, Target = control, Width = 300, Padding = new(0) };
        label.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(label);
        line.Children.Add(control);
        return line;
    }
}
