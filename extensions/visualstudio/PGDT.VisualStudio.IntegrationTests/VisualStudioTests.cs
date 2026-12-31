using EnvDTE;
using EnvDTE80;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>What tests do with solutions and projects.</summary>
public abstract class VisualStudioTests(VisualStudioFixture visualStudio)
{
    private const string Language = "PGDT";

    protected VisualStudioFixture VisualStudio { get; } = visualStudio;

    /// <summary>A solution with one project, made from the template of the dialog New Project.</summary>
    protected Project NewProject(DTE2 dte, string name)
    {
        dte.Solution.Close(false);
        dte.Solution.Create(System.IO.Path.Combine(VisualStudio.Folder, name), name);
        return AddProject(dte, name);
    }

    protected static Project AddProject(DTE2 dte, string name)
    {
        var folder = System.IO.Path.GetDirectoryName((string)dte.Solution.Properties.Item("Path").Value);
        dte.Solution.AddFromTemplate(((Solution2)dte.Solution).GetProjectTemplate("project.vstemplate", Language), System.IO.Path.Combine(folder, name), name);
        return Wait.For(() => dte.Solution.Projects.Cast<Project>().SingleOrDefault(project => project.Name == name), "the project is in the solution");
    }

    protected static void Add(DTE2 dte, ProjectItems items, string template, string name) =>
        items.AddFromTemplate(((Solution2)dte.Solution).GetProjectItemTemplate(template + ".vstemplate", Language), name);

    protected static string ExtensionFolder(DTE2 dte) =>
        System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(((Solution2)dte.Solution).GetProjectTemplate("project.vstemplate", Language))));

    protected static string DefaultName(DTE2 dte, string template) =>
        System.Xml.Linq.XDocument.Load(((Solution2)dte.Solution).GetProjectItemTemplate(template + ".vstemplate", Language)).Descendants().Single(element => element.Name.LocalName == "DefaultName").Value;

    protected static string Path(Project project, string file) => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(project.FullName), file.Replace('/', '\\'));

    /// <summary>Writes a script, as another program would.</summary>
    protected static void Write(Project project, string file, string script) => Wait.Until(
        () =>
        {
            try
            {
                File.WriteAllText(Path(project, file), script + "\n");
                return true;
            }
            catch (IOException)
            {
                // Visual Studio reads it at the same time, because it changed just before.
                return false;
            }
        },
        file + " can be written");

    /// <summary>Adds items to the file of a project, as another program would.</summary>
    protected static void EditProject(DTE2 dte, Project project, string items)
    {
        dte.ExecuteCommand("File.SaveAll");
        // Visual Studio can take a change that comes right after its own for the same one.
        Wait.Until(() => DateTime.UtcNow - File.GetLastWriteTimeUtc(project.FullName) > TimeSpan.FromSeconds(3), "the file of the project is quiet");
        File.WriteAllText(project.FullName, File.ReadAllText(project.FullName).Replace("</Project>", $"<ItemGroup>{items}</ItemGroup></Project>"));
        var name = project.Name;
        try
        {
            Wait.Until(() => Tree(dte, name).Any(node => node.StartsWith("Database References/", StringComparison.Ordinal)), "Visual Studio reads the project again");
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"{e.Message}. It shows {string.Join(", ", Tree(dte, name))}. The file is:\n{File.ReadAllText(project.FullName)}", e);
        }
    }

    protected static ProjectItem? Item(Project project, string name) => Item(project.ProjectItems, name);

    protected static ProjectItem? Item(ProjectItems items, string name)
    {
        foreach (ProjectItem item in items)
        {
            if (item.Name == name)
            {
                return item;
            }

            if (item.ProjectItems is { } children && Item(children, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>The number of projects that failed.</summary>
    protected static int Build(DTE2 dte)
    {
        dte.Solution.SolutionBuild.Build(true);
        return dte.Solution.SolutionBuild.LastBuildInfo;
    }

    protected static List<ErrorItem> ErrorItems(DTE2 dte)
    {
        var errors = dte.ToolWindows.ErrorList.ErrorItems;
        return Enumerable.Range(1, errors.Count).Select(index => errors.Item(index)).ToList();
    }

    protected static string Errors(DTE2 dte) =>
        string.Join("; ", ErrorItems(dte).Select(error => $"{error.Description} in {error.FileName} line {error.Line}")).Replace("{", "{{").Replace("}", "}}");

    /// <summary>The paths of all the nodes of a project in Solution Explorer.</summary>
    protected static List<string> Tree(DTE2 dte, string project)
    {
        var nodes = new List<string>();
        Visit(Root(dte, project).UIHierarchyItems, "");
        return nodes;

        void Visit(UIHierarchyItems items, string path)
        {
            items.Expanded = true;
            foreach (UIHierarchyItem item in items)
            {
                nodes.Add(path + Name(item));
                Visit(item.UIHierarchyItems, path + Name(item) + "/");
            }
        }
    }

    protected static UIHierarchyItem? Node(DTE2 dte, string project, string path) =>
        path.Split('/').Aggregate((UIHierarchyItem?)Root(dte, project), (node, name) => Children(node).FirstOrDefault(item => Name(item) == name));

    /// <summary>A node that is closed has no children yet.</summary>
    private static IEnumerable<UIHierarchyItem> Children(UIHierarchyItem? node)
    {
        if (node is null)
        {
            return [];
        }

        node.UIHierarchyItems.Expanded = true;
        return node.UIHierarchyItems.Cast<UIHierarchyItem>();
    }

    /// <summary>The project system writes a star before the names of nodes that are not files, such as Dependencies. The screen does not have it.</summary>
    protected static string Name(UIHierarchyItem item) => item.Name.TrimStart('*');

    protected static UIHierarchyItem Root(DTE2 dte, string project) =>
        dte.ToolWindows.SolutionExplorer.UIHierarchyItems.Item(1).UIHierarchyItems.Cast<UIHierarchyItem>().Single(item => item.Name == project);

    /// <summary>Opens a file that is in no project, without the editor of SQL Server Data Tools.</summary>
    protected static void OpenText(DTE2 dte, string path) => dte.ExecuteCommand("File.OpenFile", $"\"{path}\" /e:\"Source Code (Text) Editor\"");

    /// <summary>Runs a command. Visual Studio makes it available a moment after the selection.</summary>
    protected static void Execute(DTE2 dte, string command)
    {
        try
        {
            Wait.Until(() => dte.Commands.Item(command).IsAvailable, command + " is available", TimeSpan.FromSeconds(15));
            dte.ExecuteCommand(command);
        }
        catch (Exception e) when (e is TimeoutException or System.Runtime.InteropServices.COMException)
        {
            var near = dte.Commands.Cast<Command>().Where(other => other.Name is { } name && (name.StartsWith("PGDT.", StringComparison.Ordinal) || (name.StartsWith("Edit.", StringComparison.Ordinal) && (name.Contains("Comment") || name.Contains("Complet")))));
            throw new InvalidOperationException($"{command}: {e.Message}. The active window is {dte.ActiveWindow?.Caption}, the document {dte.ActiveDocument?.Name} in {dte.ActiveDocument?.Language}. "
                + $"Commands: {string.Join(", ", near.Select(other => $"{other.Name} {other.IsAvailable}"))}", e);
        }
    }

    /// <summary>Opens a script of a project, with the cursor at its start.</summary>
    protected static TextSelection Open(DTE2 dte, Project project, string file)
    {
        // From the project: its scripts have our editor, and other .sql files the one of SQL Server Data Tools.
        Wait.For(() => Item(project, System.IO.Path.GetFileName(file)), file + " is in the project").Open(Constants.vsViewKindPrimary).Activate();
        Wait.Until(() => dte.ActiveDocument?.FullName == Path(project, file), file + " is open");
        var selection = (TextSelection)dte.ActiveDocument.Selection;
        selection.StartOfDocument();
        return selection;
    }
}
