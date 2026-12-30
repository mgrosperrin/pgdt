using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>Pictures of what a person sees, in artifacts/visual-studio. Nothing checks them: they are for the eyes.</summary>
internal static class Screen
{
    /// <summary>What the windows of Visual Studio say, for a failure that nobody sees. The dialogs come first.</summary>
    public static List<string> Texts()
    {
        var devenv = System.Diagnostics.Process.GetProcessesByName("devenv").Select(process => process.Id).ToList();
        return [.. devenv.SelectMany(process => Dialogs(process)).Concat(Children(AutomationElement.RootElement).Where(window => devenv.Contains(window.Current.ProcessId)))
            .SelectMany(window => new[] { "[" + window.Current.Name + "]" }.Concat(window.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>().Select(Text).Where(text => !string.IsNullOrWhiteSpace(text)).Distinct().Take(100)))];

        static string Text(AutomationElement element) =>
            element.Current.ControlType == ControlType.Edit && element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && ((ValuePattern)value).Current.Value is { Length: > 0 and < 1000 } text ? $"{element.Current.Name} = {text}" : element.Current.Name;
    }

    /// <summary>Closes the dialogs that a test leaves when it fails, or Visual Studio answers to nobody.</summary>
    public static void CloseDialogs(int process)
    {
        // One can be in front of another.
        for (var turn = 0; turn < 3; turn++)
        {
            foreach (var dialog in Dialogs(process))
            {
                try
                {
                    // This closes a menu of it.
                    dialog.SetFocus();
                    ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close();
                }
                catch (Exception exception) when (exception is InvalidOperationException or ElementNotAvailableException)
                {
                    // It waits for the one in front of it, or is gone.
                }
            }

            Thread.Sleep(500);
        }
    }

    /// <summary>All the windows of the process that has one. A dialog is in the window that it stops: this does not read their contents, which takes a while.</summary>
    public static List<AutomationElement> Windows(IntPtr main) => Windows(AutomationElement.FromHandle(main).Current.ProcessId);

    private static List<AutomationElement> Windows(int process)
    {
        List<AutomationElement> found = [.. Children(AutomationElement.RootElement).Where(window => window.Current.ProcessId == process)];
        for (var index = 0; index < found.Count; index++)
        {
            found.AddRange(found[index].FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)).Cast<AutomationElement>().Where(window => !found.Contains(window)).ToList());
        }

        return found;
    }

    private static List<AutomationElement> Dialogs(int process) =>
        [.. Windows(process).Where(window => window.TryGetCurrentPattern(WindowPattern.Pattern, out var pattern) && ((WindowPattern)pattern).Current.IsModal)];

    /// <summary>Presses keys in the active document, as a person does. The names of keys are those of <see cref="System.Windows.Forms.SendKeys"/>.</summary>
    public static void Type(EnvDTE80.DTE2 dte, string keys)
    {
        var main = AutomationElement.FromHandle(dte.MainWindow.HWnd);
        try
        {
            Wait.Until(() => Focus(main), "Visual Studio has the focus");
        }
        catch (TimeoutException exception)
        {
            var other = AutomationElement.FocusedElement.Current;
            throw new TimeoutException($"{exception.Message}, and not {other.Name} ({other.ClassName}) of {System.Diagnostics.Process.GetProcessById(other.ProcessId).ProcessName}", exception);
        }

        System.Windows.Forms.SendKeys.SendWait(keys);
    }

    /// <summary>Gives the keys to the editor. The window in front must agree: Windows does not let another program take its place.</summary>
    private static bool Focus(AutomationElement main)
    {
        if (HasFocus(main))
        {
            return true;
        }

        if (AutomationElement.FocusedElement?.Current.ProcessId != main.Current.ProcessId)
        {
            // The start menu, for example: it closes, and it gives its place to nobody else.
            System.Windows.Forms.SendKeys.SendWait("{ESC}");
        }

        var window = new IntPtr(main.Current.NativeWindowHandle);
        var (front, mine) = (GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), GetCurrentThreadId());
        AttachThreadInput(mine, front, true);
        SetForegroundWindow(window);
        AttachThreadInput(mine, front, false);
        var editor = new PropertyCondition(AutomationElement.AutomationIdProperty, "WpfTextView");
        main.FindAll(TreeScope.Descendants, editor).Cast<AutomationElement>().FirstOrDefault(view => !view.Current.IsOffscreen && view.Current.IsKeyboardFocusable)?.SetFocus();
        return false;
    }

    private static bool HasFocus(AutomationElement main) =>
        AutomationElement.FocusedElement is { } focused && focused.Current.ProcessId == main.Current.ProcessId && focused.Current.AutomationId == "WpfTextView";

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint thread, uint other, bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>The start window comes back when a solution closes. It is in front of the others, and they do not answer.</summary>
    public static void CloseStartWindow(uint process)
    {
        var condition = new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "Continue without code"), new PropertyCondition(AutomationElement.ProcessIdProperty, (int)process));
        var found = Children(AutomationElement.RootElement).Where(window => window.Current.ProcessId == process).Select(window => window.FindFirst(TreeScope.Descendants, condition)).FirstOrDefault(link => link is not null);
        for (var element = found; element is not null; element = TreeWalker.ControlViewWalker.GetParent(element))
        {
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            {
                ((InvokePattern)invoke).Invoke();
                return;
            }
        }
    }

    private static IEnumerable<AutomationElement> Children(AutomationElement element) => element.FindAll(TreeScope.Children, Condition.TrueCondition).Cast<AutomationElement>();

    public static void Save(string name)
    {
        var folder = Path.Combine(VisualStudioFixture.RepositoryRoot(), "artifacts", "visual-studio");
        Directory.CreateDirectory(folder);
        var bounds = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        using var image = new Bitmap(bounds.Width, bounds.Height);
        using (var graphics = Graphics.FromImage(image))
        {
            try
            {
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // The session is locked: there is nothing to see.
                return;
            }
        }

        image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
    }
}
