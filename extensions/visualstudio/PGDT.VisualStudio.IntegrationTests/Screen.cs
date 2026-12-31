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

    private static readonly IntPtr AboveAll = new(-1);
    private static readonly IntPtr NotAboveAll = new(-2);
    // It keeps its place, its size, and does not take the focus.
    private const uint OnlyOrder = 0x13;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint thread, uint other, bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>Puts Visual Studio in front of the other programs, and the mouse where it opens no menu.</summary>
    public static void Front()
    {
        var window = VisualStudioFixture.MainWindow;
        _ = GetWindowThreadProcessId(window, out var process);
        Wait.Until(
            () =>
            {
                var front = GetForegroundWindow();
                if (GetWindowThreadProcessId(front, out var other) is var thread && other == process)
                {
                    return true;
                }

                // Windows only lets the program that has the last key of a person choose the window in front.
                System.Windows.Forms.SendKeys.SendWait("{ESC}");
                var mine = GetCurrentThreadId();
                AttachThreadInput(mine, thread, true);
                SetForegroundWindow(window);
                AttachThreadInput(mine, thread, false);
                return false;
            },
            "Visual Studio is in front");
        var bounds = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        System.Windows.Forms.Cursor.Position = new Point(bounds.Right - 1, bounds.Bottom / 2);
    }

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

    /// <summary>The texts of a window whose contrast is under 3, the least that the accessibility rules (WCAG) accept for any text. What is disabled can be pale.</summary>
    public static List<string> Unreadable(AutomationElement root, string[] seen)
    {
        Front();
        // The window of another program can still cover a part of it.
        var window = root.Current.NativeWindowHandle is not 0 and var handle ? new IntPtr(handle) : VisualStudioFixture.MainWindow;
        SetWindowPos(window, AboveAll, 0, 0, 0, 0, OnlyOrder).Should().BeTrue();
        try
        {
            // The time to draw what was behind.
            Thread.Sleep(1000);
            return Read(root, seen);
        }
        finally
        {
            SetWindowPos(window, NotAboveAll, 0, 0, 0, 0, OnlyOrder);
        }
    }

    private static List<string> Read(AutomationElement root, string[] seen)
    {
        List<AutomationElement> texts;
        // The text of a button is not in the view that a screen reader has.
        using (new CacheRequest { TreeFilter = Automation.RawViewCondition }.Activate())
        {
            texts = [.. root.FindAll(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text), new PropertyCondition(AutomationElement.IsOffscreenProperty, false))).Cast<AutomationElement>()];
        }

        texts.Should().NotBeEmpty();
        seen.Except(texts.Select(text => text.Current.Name)).Should().BeEmpty("the window shows them");
        List<string> unreadable = [];
        foreach (var text in texts.Where(text => !string.IsNullOrWhiteSpace(text.Current.Name) && IsEnabled(text)))
        {
            var place = text.Current.BoundingRectangle;
            if (place.IsEmpty || place.Width < 4 || place.Height < 4)
            {
                continue;
            }

            using var image = new Bitmap((int)place.Width, (int)place.Height);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.CopyFromScreen((int)place.X, (int)place.Y, 0, 0, image.Size);
            }

            var colors = Enumerable.Range(0, image.Width).SelectMany(x => Enumerable.Range(0, image.Height).Select(y => image.GetPixel(x, y))).GroupBy(color => color).OrderByDescending(group => group.Count()).Select(group => group.Key).ToList();
            var contrast = colors.Max(color => Contrast(color, colors[0]));
            TestContext.Current.TestOutputHelper?.WriteLine($"{contrast:0.0} on {colors[0].Name}: {text.Current.Name} at {place}");
            if (contrast < 3)
            {
                unreadable.Add($"{text.Current.Name}: {contrast:0.0} on {colors[0].Name}");
            }
        }

        return unreadable;

        static bool IsEnabled(AutomationElement element)
        {
            for (var parent = element; parent is not null && parent.Current.ControlType != ControlType.Window; parent = TreeWalker.RawViewWalker.GetParent(parent))
            {
                if (!parent.Current.IsEnabled)
                {
                    return false;
                }
            }

            return true;
        }

        static double Contrast(Color one, Color other)
        {
            var (a, b) = (Light(one), Light(other));
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        static double Light(Color color)
        {
            return 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);

            static double Part(byte value) => value / 255.0 is var part && part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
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
