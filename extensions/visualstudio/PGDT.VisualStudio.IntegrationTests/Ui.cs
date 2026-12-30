using System.Windows.Automation;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>What a person or a screen reader finds in a window of the extension, by the names of its controls in XAML.</summary>
internal sealed class Ui(AutomationElement root)
{
    /// <summary>The main window of Visual Studio.</summary>
    public static Ui Window() => new(AutomationElement.FromHandle(VisualStudioFixture.MainWindow));

    /// <summary>A dialog of Visual Studio, by its title.</summary>
    public static Ui Dialog(string title) => new(Wait.For(() => Screen.Windows(VisualStudioFixture.MainWindow).FirstOrDefault(window => window.Current.Name == title), "the screen has the dialog " + title, TimeSpan.FromSeconds(60)));

    public string Text(string id) => Control(id) is var control && control.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ? ((ValuePattern)value).Current.Value : control.Current.Name;

    public string Help(string id) => Control(id).Current.HelpText;

    public bool IsEnabled(string id) => Control(id).Current.IsEnabled;

    public bool Has(string id) => root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id)) is not null;

    public void Click(string id)
    {
        var control = Control(id);
        Wait.Until(() => control.Current.IsEnabled, id + " can be clicked", TimeSpan.FromSeconds(60));
        ((InvokePattern)control.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    public void Write(string id, string text) => ((ValuePattern)Control(id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(text);

    public void Toggle(string id) => ((TogglePattern)Control(id).GetCurrentPattern(TogglePattern.Pattern)).Toggle();

    public void Expand(string id) => ((ExpandCollapsePattern)Control(id).GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();

    /// <summary>Clicks on a line of the menu that is open. A menu is a window of its own.</summary>
    public static void Choose(string line)
    {
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
            new PropertyCondition(AutomationElement.NameProperty, line),
            new PropertyCondition(AutomationElement.ProcessIdProperty, AutomationElement.FromHandle(VisualStudioFixture.MainWindow).Current.ProcessId));
        var item = Wait.For(
            () => AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition).Cast<AutomationElement>().Select(window => window.FindFirst(TreeScope.Descendants, condition)).FirstOrDefault(found => found is not null),
            "the menu has " + line);
        ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    /// <summary>What a screen reader says for each line of the list of Differences.</summary>
    public List<string> Lines(string id) =>
        Control(id).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)).Cast<AutomationElement>().Select(line => line.Current.Name).ToList();

    private AutomationElement Control(string id) => Find(new PropertyCondition(AutomationElement.AutomationIdProperty, id), id);

    private AutomationElement Find(Condition condition, string what) => Wait.For(() => root.FindFirst(TreeScope.Descendants, condition), "the screen has " + what);
}
