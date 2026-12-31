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

    /// <summary>Opens a menu of the main window, and gives what it has.</summary>
    /// <param name="choice">A line of the last menu to click on, or nothing.</param>
    /// <param name="path">The names of the menus, from the menu bar.</param>
    public static List<string> Menu(string? choice, params string[] path)
    {
        var opened = new Stack<ExpandCollapsePattern>();
        List<string> names = [];
        // A menu closes when something else takes the focus.
        Wait.Until(
            () =>
            {
                Close();
                foreach (var name in path)
                {
                    var before = new HashSet<string>(Items().Select(Id));
                    if (Items().FirstOrDefault(item => item.Current.Name == name) is not { } menu)
                    {
                        return false;
                    }

                    var pattern = (ExpandCollapsePattern)menu.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                    pattern.Expand();
                    opened.Push(pattern);
                    Thread.Sleep(1000);
                    var items = Items().Where(item => !before.Contains(Id(item))).ToList();
                    names = [.. items.Select(item => item.Current.Name)];
                    if (name == path[path.Length - 1] && choice is not null)
                    {
                        if (items.FirstOrDefault(item => item.Current.Name == choice) is not { } line)
                        {
                            return false;
                        }

                        ((InvokePattern)line.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    }
                }

                return names.Count > 0;
            },
            $"the menu {string.Join(", ", path)} is open" + (choice is null ? "" : " and has " + choice),
            TimeSpan.FromSeconds(60));
        Close();
        return names;

        void Close()
        {
            while (opened.Count > 0)
            {
                try
                {
                    opened.Pop().Collapse();
                }
                catch (Exception exception) when (exception is InvalidOperationException or ElementNotAvailableException)
                {
                    // It closed with the choice.
                }
            }
        }

        static string Id(AutomationElement item) => string.Join(".", item.GetRuntimeId());

        static List<AutomationElement> Items()
        {
            var process = AutomationElement.FromHandle(VisualStudioFixture.MainWindow).Current.ProcessId;
            var condition = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem), new PropertyCondition(AutomationElement.ProcessIdProperty, process), new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
            return [.. AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, process)).Cast<AutomationElement>().SelectMany(window => window.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>())];
        }
    }

    /// <summary>The area that has a control, and those beside it.</summary>
    public Ui Around(string id) => new(TreeWalker.ControlViewWalker.GetParent(Control(id)));

    /// <summary>The texts that nobody can read, because their color is almost the one behind them.</summary>
    public List<string> Unreadable() => Screen.Unreadable(root);

    /// <summary>What a screen reader says for each line of the list of Differences.</summary>
    public List<string> Lines(string id) =>
        Control(id).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)).Cast<AutomationElement>().Select(line => line.Current.Name).ToList();

    private AutomationElement Control(string id) => Find(new PropertyCondition(AutomationElement.AutomationIdProperty, id), id);

    private AutomationElement Find(Condition condition, string what) => Wait.For(() => root.FindFirst(TreeScope.Descendants, condition), "the screen has " + what);
}
