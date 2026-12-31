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
    /// <param name="line">What the last menu must have.</param>
    /// <param name="click">Whether to click on that line.</param>
    /// <param name="path">The names of the menus, from the menu bar.</param>
    public static List<string> Menu(string line, bool click, params string[] path)
    {
        var opened = new Stack<ExpandCollapsePattern>();
        var said = "";
        // A menu closes when something else takes the focus.
        for (var turn = 0; turn < 5; turn++)
        {
            Screen.Front();
            try
            {
                foreach (var name in path)
                {
                    var before = new HashSet<string>(Items().Select(Id));
                    var pattern = (ExpandCollapsePattern)Items().First(item => item.Current.Name == name).GetCurrentPattern(ExpandCollapsePattern.Pattern);
                    pattern.Expand();
                    opened.Push(pattern);
                    Thread.Sleep(1000);
                    var items = Items().Where(item => !before.Contains(Id(item))).ToList();
                    List<string> names = [.. items.Select(item => item.Current.Name)];
                    said += $" {name}: {string.Join(", ", names)}.";
                    if (name == path[path.Length - 1] && items.FirstOrDefault(item => item.Current.Name == line) is { } found)
                    {
                        if (click)
                        {
                            ((InvokePattern)found.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                        }

                        return names;
                    }
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or ElementNotAvailableException or System.Runtime.InteropServices.COMException)
            {
                said += " " + exception.Message;
            }
            finally
            {
                Close();
            }
        }

        throw new TimeoutException($"The menu {string.Join(", ", path)} has no {line}. It said:{said}");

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
    /// <param name="seen">Texts that the window must show, or the test would look at nothing.</param>
    public List<string> Unreadable(params string[] seen) => Screen.Unreadable(root, seen);

    /// <summary>What a screen reader says for each line of the list of Differences.</summary>
    public List<string> Lines(string id) =>
        Control(id).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)).Cast<AutomationElement>().Select(line => line.Current.Name).ToList();

    private AutomationElement Control(string id) => Find(new PropertyCondition(AutomationElement.AutomationIdProperty, id), id);

    private AutomationElement Find(Condition condition, string what) => Wait.For(() => root.FindFirst(TreeScope.Descendants, condition), "the screen has " + what);
}
