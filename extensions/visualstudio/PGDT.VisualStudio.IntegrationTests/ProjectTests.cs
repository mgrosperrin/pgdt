using EnvDTE;
using EnvDTE80;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>What a person does with database projects in Visual Studio, checked on disk and on the screen.</summary>
public sealed class ProjectTests(VisualStudioFixture visualStudio)
{
    private const string Language = "PGDT";
    private const string ProjectType = "{76A8F216-C60F-4B48-8E10-D46EE49D5A1C}";

    [Fact]
    public void Files_can_be_added_renamed_and_deleted() => visualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Files");
        project.Kind.Should().Be(ProjectType);
        var before = File.ReadAllText(project.FullName);

        var tables = project.ProjectItems.AddFolder("tables");
        Directory.Exists(Path(project, "tables")).Should().BeTrue();
        // A name that needs quotes.
        Add(dte, tables.ProjectItems, "table", "order.sql");
        Wait.Until(() => Item(project, "order.sql") is not null, "the new file is in Solution Explorer");
        File.ReadAllText(Path(project, "tables/order.sql")).Should().Contain("CREATE TABLE public.\"order\" (").And.Contain("order_pkey").And.NotContain("$");

        File.WriteAllText(Path(project, "tables/bill.sql"), "CREATE TABLE bill (id bigint PRIMARY KEY);\n");
        Wait.For(() => Item(project, "bill.sql"), "a file written by another program appears").Name = "invoice.sql";
        File.Exists(Path(project, "tables/invoice.sql")).Should().BeTrue();
        File.Exists(Path(project, "tables/bill.sql")).Should().BeFalse();

        Item(project, "tables")!.Name = "data";
        File.Exists(Path(project, "data/invoice.sql")).Should().BeTrue();
        Wait.For(() => Item(project, "invoice.sql"), "the file is in the renamed folder").Delete();
        File.Exists(Path(project, "data/invoice.sql")).Should().BeFalse();

        dte.ExecuteCommand("File.SaveAll");
        File.ReadAllText(project.FullName).Should().Be(before, "the scripts of a project are not in its file");
    });

    [Fact]
    public void Scripts_of_every_template_are_built() => visualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Templates");
        var templates = Directory.GetFiles(System.IO.Path.Combine(ExtensionFolder(dte), "ItemTemplates"), "*.vstemplate", SearchOption.AllDirectories)
            .Select(System.IO.Path.GetFileNameWithoutExtension).ToList();
        templates.Should().HaveCountGreaterThan(20);

        foreach (var template in templates)
        {
            // The default name of the dialog.
            Add(dte, project.ProjectItems, template, DefaultName(dte, template));
        }

        // What the templates expect.
        Write(project, "customer.sql", "CREATE TABLE public.customer (id bigint PRIMARY KEY, owner_name text, city text, postal_code text);");
        EditProject(dte, project, """<ExtensionReference Include="pg_trgm" />""");

        Build(dte).Should().Be(0, Errors(dte));
        foreach (var file in Directory.GetFiles(Path(project, ""), "*.sql"))
        {
            File.ReadAllText(file).Should().NotContain("$pgdt").And.NotContain("$safe");
        }

        File.ReadAllText(Path(project, "set_updated_at.sql")).Should().Contain("AS $$").And.Contain("\n$$;");
    });

    [Fact]
    public void A_build_only_does_what_changed() => visualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Built");
        Add(dte, project.ProjectItems, "table", "customer.sql");
        var package = Path(project, "bin/Debug/Built.pgpac");

        Build(dte).Should().Be(0, Errors(dte));
        var date = File.GetLastWriteTimeUtc(package);
        Build(dte).Should().Be(0);
        File.GetLastWriteTimeUtc(package).Should().Be(date);

        Write(project, "customer.sql", "CREATE TABLE public.customer (id bigint PRIMARY KEY, name text);");
        Build(dte).Should().Be(0);
        File.GetLastWriteTimeUtc(package).Should().BeAfter(date);

        date = File.GetLastWriteTimeUtc(package);
        dte.ExecuteCommand("Build.RebuildSolution");
        Wait.Until(() => dte.Solution.SolutionBuild.BuildState == vsBuildState.vsBuildStateDone && File.Exists(package) && File.GetLastWriteTimeUtc(package) > date, "Rebuild writes the package again");

        dte.Solution.SolutionBuild.Clean(true);
        File.Exists(package).Should().BeFalse();
    });

    [Fact]
    public void A_script_can_run_before_a_deployment() => visualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Before");
        // Not a definition: the build only accepts it before or after a deployment.
        Write(project, "before.sql", "DELETE FROM pg_temp.nothing;");
        var script = Wait.For(() => Item(project, "before.sql"), "the script is in the project");
        Build(dte).Should().Be(1);

        // "Build action" in the Properties window.
        script.Properties.Item("ItemType").Value = "PreDeploy";

        dte.ExecuteCommand("File.SaveAll");
        File.ReadAllText(project.FullName).Should().Contain("PreDeploy");
        Build(dte).Should().Be(0, Errors(dte));
    });

    [Fact]
    public void An_error_of_the_build_leads_to_its_script() => visualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Broken");
        // The list only fills up once its window exists.
        dte.ToolWindows.ErrorList.Parent.Activate();
        Write(project, "broken.sql", "CREATE VIEW broken AS\nSELECT *\nFROM missing;");
        Wait.Until(() => Item(project, "broken.sql") is not null, "the script is in the project");

        Build(dte).Should().Be(1);

        // Each read of ErrorItems is a copy.
        var error = Wait.For(() => ErrorItems(dte).FirstOrDefault(error => error.FileName.EndsWith("broken.sql", StringComparison.Ordinal)), "the error is in the list");
        ErrorItems(dte).Should().ContainSingle(Errors(dte));
        (error.Line, error.Column).Should().Be((3, 6));
        error.Navigate();
        Wait.Until(() => dte.ActiveDocument?.Name == "broken.sql" && ((TextSelection)dte.ActiveDocument.Selection).ActivePoint is { Line: 3, LineCharOffset: 6 }, "the script is open at the name");
    });

    [Fact]
    public void Two_projects_with_references_open_again() => visualStudio.Run(dte =>
    {
        var shared = NewProject(dte, "Shared");
        Add(dte, shared.ProjectItems, "table", "customer.sql");
        var sales = AddProject(dte, "Sales");
        Write(sales, "customer_names.sql", "CREATE VIEW customer_names AS SELECT id FROM customer;");
        // The dialog Add Project Reference uses it.
        ((VSLangProj.VSProject)sales.Object).References.AddProject(shared);
        EditProject(dte, sales, """<ExtensionReference Include="pg_trgm" /><ExtensionReference Include="hstore" /><RoleReference Include="reader" />""");
        Build(dte).Should().Be(0, Errors(dte));

        var solution = System.IO.Path.Combine(visualStudio.Folder, "Shared", "Two.sln");
        dte.Solution.SaveAs(solution);
        dte.Solution.Close(true);
        dte.Solution.Open(solution);

        ShowsUp("customer_names.sql");
        ShowsUp("Dependencies/Projects/Shared");
        ShowsUp("Database References/Extensions/hstore");
        ShowsUp("Database References/Extensions/pg_trgm");
        ShowsUp("Database References/Roles/reader");
        Tree(dte, "Shared").Should().Contain("customer.sql").And.NotContain("Database References");

        // Delete, on a reference.
        Node(dte, "Sales", "Database References/Extensions/hstore")!.Select(vsUISelectionType.vsUISelectionTypeSelect);
        dte.ToolWindows.SolutionExplorer.Parent.Activate();
        dte.ExecuteCommand("Edit.Delete");
        Wait.Until(() => !Tree(dte, "Sales").Contains("Database References/Extensions/hstore"), "the extension is no longer in Solution Explorer");
        dte.ExecuteCommand("File.SaveAll");
        File.ReadAllText(System.IO.Path.Combine(visualStudio.Folder, "Shared", "Sales", "Sales.pgproj")).Should().NotContain("hstore").And.Contain("pg_trgm");
        Build(dte).Should().Be(0, Errors(dte));

        void ShowsUp(string node) => Wait.Until(() => Tree(dte, "Sales").Contains(node), node + " is in Solution Explorer");
    });

    /// <summary>A solution with one project, made from the template of the dialog New Project.</summary>
    private Project NewProject(DTE2 dte, string name)
    {
        dte.Solution.Close(false);
        dte.Solution.Create(System.IO.Path.Combine(visualStudio.Folder, name), name);
        return AddProject(dte, name);
    }

    private static Project AddProject(DTE2 dte, string name)
    {
        var folder = System.IO.Path.GetDirectoryName((string)dte.Solution.Properties.Item("Path").Value);
        dte.Solution.AddFromTemplate(((Solution2)dte.Solution).GetProjectTemplate("project.vstemplate", Language), System.IO.Path.Combine(folder, name), name);
        return Wait.For(() => dte.Solution.Projects.Cast<Project>().SingleOrDefault(project => project.Name == name), "the project is in the solution");
    }

    private static void Add(DTE2 dte, ProjectItems items, string template, string name) =>
        items.AddFromTemplate(((Solution2)dte.Solution).GetProjectItemTemplate(template + ".vstemplate", Language), name);

    private static string ExtensionFolder(DTE2 dte) =>
        System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(((Solution2)dte.Solution).GetProjectTemplate("project.vstemplate", Language))));

    private static string DefaultName(DTE2 dte, string template) =>
        System.Xml.Linq.XDocument.Load(((Solution2)dte.Solution).GetProjectItemTemplate(template + ".vstemplate", Language)).Descendants().Single(element => element.Name.LocalName == "DefaultName").Value;

    private static string Path(Project project, string file) => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(project.FullName), file.Replace('/', '\\'));

    private static void Write(Project project, string file, string script) => File.WriteAllText(Path(project, file), script + "\n");

    /// <summary>Adds items to the file of a project, as another program would.</summary>
    private static void EditProject(DTE2 dte, Project project, string items)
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

    private static ProjectItem? Item(Project project, string name) => Item(project.ProjectItems, name);

    private static ProjectItem? Item(ProjectItems items, string name)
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
    private static int Build(DTE2 dte)
    {
        dte.Solution.SolutionBuild.Build(true);
        return dte.Solution.SolutionBuild.LastBuildInfo;
    }

    private static List<ErrorItem> ErrorItems(DTE2 dte)
    {
        var errors = dte.ToolWindows.ErrorList.ErrorItems;
        return Enumerable.Range(1, errors.Count).Select(index => errors.Item(index)).ToList();
    }

    private static string Errors(DTE2 dte) =>
        string.Join("; ", ErrorItems(dte).Select(error => $"{error.Description} in {error.FileName} line {error.Line}")).Replace("{", "{{").Replace("}", "}}");

    /// <summary>The paths of all the nodes of a project in Solution Explorer.</summary>
    private static List<string> Tree(DTE2 dte, string project)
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

    private static UIHierarchyItem? Node(DTE2 dte, string project, string path) =>
        path.Split('/').Aggregate((UIHierarchyItem?)Root(dte, project), (node, name) => node?.UIHierarchyItems.Cast<UIHierarchyItem>().FirstOrDefault(item => Name(item) == name));

    /// <summary>The project system writes a star before the names of nodes that are not files, such as Dependencies. The screen does not have it.</summary>
    private static string Name(UIHierarchyItem item) => item.Name.TrimStart('*');

    private static UIHierarchyItem Root(DTE2 dte, string project) =>
        dte.ToolWindows.SolutionExplorer.UIHierarchyItems.Item(1).UIHierarchyItems.Cast<UIHierarchyItem>().Single(item => item.Name == project);
}
