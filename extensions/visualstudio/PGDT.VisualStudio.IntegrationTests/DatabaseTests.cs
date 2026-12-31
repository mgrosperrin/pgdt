using System.Text.RegularExpressions;
using EnvDTE80;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>
/// The windows that compare, publish and import. Their logic has its own tests, without Visual Studio: here, a person uses them.
/// Those with a database need PGDT_TEST_DATABASE, a server where the user can create databases: Host=...;Port=...;Username=...;Password=...
/// </summary>
public sealed class DatabaseTests(VisualStudioFixture visualStudio) : VisualStudioTests(visualStudio)
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(90);
    private static readonly string? Server = Environment.GetEnvironmentVariable("PGDT_TEST_DATABASE");

    [Fact]
    public void A_project_is_compared_with_a_package() => VisualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Compared");
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY, name text);");
        Build(dte).Should().Be(0, Errors(dte));
        var old = Path(project, "old.pgpac");
        File.Copy(Directory.GetFiles(System.IO.Path.GetDirectoryName(project.FullName), "Compared.pgpac", SearchOption.AllDirectories).First(file => file.Contains(@"\bin\")), old);
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY);");
        Write(project, "orders.sql", "CREATE TABLE orders (id bigint PRIMARY KEY);");
        var session = Path(project, "Release.pgcompare.json");
        File.WriteAllText(session, """{ "schemaVersion": 1, "source": { "type": "project", "path": "Compared.pgproj" }, "target": { "type": "package", "path": "old.pgpac" } }""");
        Select(dte, "Compared", "Release.pgcompare.json");

        Execute(dte, "PGDT.OpenComparison");

        var window = Ui.Window();
        Wait.Until(() => window.Help("Target") == "old.pgpac", "the comparison is open");
        window.Click("Compare");
        Wait.Until(() => window.Lines("Tree").Count == 3, "the comparison shows a group with two tables", Long);
        Wait.Until(() => window.Lines("Tree")[1].Contains("data"), "the comparison finds the risk", Long);
        window.Lines("Tree").Should().SatisfyRespectively(
            group => group.Should().Contain("public (2)"),
            changed => changed.Should().Contain("customer"),
            added => added.Should().Contain("orders"));
        window.IsEnabled("Script").Should().BeTrue();
        window.IsEnabled("Publish").Should().BeFalse("a package is not a database");
        Screen.Save("compare");

        window.Click("Script");
        Wait.Until(() => dte.ActiveDocument?.Name.EndsWith(".sql", StringComparison.Ordinal) == true && Text(dte).Contains("orders"), "the script is open", Long);
        Screen.Save("script");
    });

    [Fact]
    public void Commands_are_in_their_menus() => VisualStudio.Run(dte =>
    {
        NewProject(dte, "Menus");

        Ui.Menu("Import a Database...", click: false, "File", "New");
        Ui.Menu("Schema Compare", click: false, "Tools", "PostgreSQL Data Tools").Should().Contain(["Schema Compare", "Import a Database...", "Connections...", "Restart the Language Server"]);
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Windows_can_be_read_in_a_theme(string theme) => VisualStudio.Run(dte =>
    {
        var before = VisualStudio.Logged().Count();
        Ui.Menu(theme, click: true, "Tools", "Theme");
        var project = NewProject(dte, "Theme" + theme);
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY, name text);");
        Write(project, "gone.sql", "CREATE TABLE gone (id bigint PRIMARY KEY);");
        Build(dte).Should().Be(0, Errors(dte));
        File.Copy(Directory.GetFiles(System.IO.Path.GetDirectoryName(project.FullName), project.Name + ".pgpac", SearchOption.AllDirectories).First(file => file.Contains(@"\bin\")), Path(project, "new.pgpac"));
        File.Delete(Path(project, "gone.sql"));
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY);");
        File.WriteAllText(Path(project, "Update.pgcompare.json"), $$"""{ "schemaVersion": 1, "source": { "type": "package", "path": "new.pgpac" }, "target": { "type": "project", "path": "{{project.Name}}.pgproj" } }""");
        Open(dte, project, "customer.sql");
        Select(dte, project.Name, "Update.pgcompare.json");
        Execute(dte, "PGDT.OpenComparison");
        var window = Ui.Window();
        Wait.Until(() => window.Help("Source") == "new.pgpac", "the comparison is open");
        window.Click("Compare");
        Wait.Until(() => window.Lines("Tree").Count == 3, "the comparison shows a group with two tables", Long);
        // The screen of a test machine is small.
        dte.ToolWindows.ErrorList.Parent.Close();
        Thread.Sleep(1000);
        Screen.Save("theme-compare-" + theme);
        var unreadable = window.Around("Tree").Unreadable("Change", "customer", "Create", "gone").Select(text => "Schema Compare, " + text).ToList();

        // The files that change, then the script that is open gets its column.
        Later(() => window.Click("Update"));
        var dialog = Ui.Dialog($"Files of {project.Name}.pgproj to change: 2");
        Look("files", $"Changed: {project.Name}/customer.sql", $"New: {project.Name}/public/Tables/gone.sql");
        dialog.Click("Change");
        Wait.Until(() => File.ReadAllText(Path(project, "customer.sql")).Contains("name"), "the project has the column", Long);
        Open(dte, project, "customer.sql");
        Wait.Until(() => Text(dte).Contains("name"), "the script has the column");
        Thread.Sleep(2000);
        unreadable.AddRange(VisualStudio.EditorErrors(before));

        Later(() => Execute(dte, "PGDT.Connections"));
        dialog = Ui.Dialog("Connections");
        Later(() => dialog.Click("Add"));
        dialog = Ui.Dialog("Connection");
        Look("connection");
        var saved = project.Name + " " + Guid.NewGuid();
        foreach (var (control, value) in new[] { ("ConnectionName", saved), ("Password", "none") })
        {
            dialog.Write(control, value);
        }

        dialog.Toggle("SavePassword");
        dialog.Click("Ok");
        dialog = Ui.Dialog("Connections");
        Wait.Until(() => dialog.Has("List"), "the list is there");
        Look("connections", saved);
        dialog.Click("CloseButton");

        Later(() => Execute(dte, "PGDT.ImportDatabase"));
        dialog = Ui.Dialog("Import a Database");
        Look("import");
        dialog.Click("CloseButton");

        Select(dte, project.Name, "");
        Later(() => Execute(dte, "PGDT.Publish"));
        dialog = Ui.Dialog("Publish a Database");
        Look("publish");
        dialog.Click("CloseButton");

        unreadable.Should().BeEmpty();

        void Look(string name, params string[] seen)
        {
            Thread.Sleep(1000);
            Screen.Save($"theme-{name}-{theme}");
            unreadable.AddRange(dialog.Unreadable(seen).Select(text => name + ", " + text));
        }
    });

    [Fact]
    public void A_project_is_published_then_compared_with_its_database() => WithDatabase((dte, connection, database) =>
    {
        var project = NewProject(dte, "Published");
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY, name text);");
        Select(dte, "Published", "");
        Later(() => Execute(dte, "PGDT.Publish"));
        var dialog = Ui.Dialog("Publish a Database");
        AddConnection(dialog, "Target", connection, database);

        Wait.Until(() => dialog.Text("Report").Contains("customer"), "the dialog says what it does", Long);
        dialog.IsEnabled("Publish").Should().BeTrue(dialog.Text("Report"));
        Screen.Save("publish");
        dialog.Click("Publish");
        Wait.Until(() => !dialog.Text("Report").Contains("customer") || dialog.Text("Report").Contains("deployed"), "the database is deployed", Long);
        Screen.Save("published");
        dialog.Click("CloseButton");

        // What goes away with data needs an agreement.
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY);");
        Select(dte, "Published", "");
        Execute(dte, "PGDT.CompareProject");
        var window = Ui.Window();
        window.Click("Target");
        Ui.Choose(database);
        window.Click("Compare");
        Wait.Until(() => window.Lines("Tree").Any(line => line.Contains("customer")), "the comparison finds the column", Long);
        Screen.Save("compare-database");
        Later(() => window.Click("Publish"));
        dialog = Ui.Dialog("Publish a Database");
        Wait.Until(() => dialog.Has("AcceptsDataLoss"), "the dialog asks an agreement", Long);
        dialog.IsEnabled("Publish").Should().BeFalse();
        Screen.Save("publish-data-loss");
        dialog.Toggle("AcceptsDataLoss");
        Wait.Until(() => dialog.IsEnabled("Publish"), "the agreement is enough");
        dialog.Click("CloseButton");
    });

    [Fact]
    public void A_database_becomes_a_project() => WithDatabase((dte, connection, database) =>
    {
        dte.Solution.Close(false);
        Later(() => Execute(dte, "PGDT.ImportDatabase"));
        var dialog = Ui.Dialog("Import a Database");
        AddConnection(dialog, "Database", connection, database);
        dialog.Write("ProjectName", "Imported");
        dialog.Write("Folder", VisualStudio.Folder);
        Screen.Save("import");

        dialog.Click("Run");

        // With nothing more to say, the dialog closes. Visual Studio only answers then.
        Wait.Until(() => dte.Solution.Projects.Count == 1, "the project is open", Long);
        Tree(dte, "Imported").Should().NotBeEmpty();
    });

    /// <summary>Writes a new connection in the dialog, from the menu of a button.</summary>
    private static void AddConnection(Ui dialog, string button, string connection, string database)
    {
        Later(() => dialog.Click(button));
        Later(() => Ui.Choose("Add a Connection..."));
        var asked = Ui.Dialog("Connection");
        foreach (var (control, value) in new[] { ("ConnectionName", database), ("Host", Part("Host")), ("Port", Part("Port")), ("DatabaseName", database), ("User", Part("Username")), ("Password", Part("Password")) })
        {
            asked.Write(control, value);
        }

        // Nothing of a test stays on the machine.
        asked.Toggle("SavePassword");
        Screen.Save("connection");
        asked.Click("Ok");
        Wait.Until(() => dialog.Help(button) == database, "the dialog has the connection");

        string Part(string name) => Regex.Match(connection, $"(?:^|;){name}=([^;]*)").Groups[1].Value;
    }

    /// <summary>A call that opens a dialog ends with the dialog.</summary>
    private static void Later(Action act)
    {
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                MessageFilter.Register();
                act();
            }
            catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException or TimeoutException)
            {
                // The test finds no dialog, and this is why.
                VisualStudioFixture.Notes.Enqueue(exception.Message);
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
    }

    private static void Select(DTE2 dte, string project, string file)
    {
        dte.ToolWindows.SolutionExplorer.Parent.Activate();
        Wait.For(() => file == "" ? Root(dte, project) : Node(dte, project, file), file + " is in the project").Select(EnvDTE.vsUISelectionType.vsUISelectionTypeSelect);
    }

    private static string Text(DTE2 dte)
    {
        var document = (EnvDTE.TextDocument)dte.ActiveDocument.Object("TextDocument");
        return document.StartPoint.CreateEditPoint().GetText(document.EndPoint);
    }

    private void WithDatabase(Action<DTE2, string, string> act)
    {
        Assert.SkipWhen(Server is null, "PGDT_TEST_DATABASE names no server.");
        var database = "pgdt_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        Psql($"CREATE DATABASE {database}");
        try
        {
            VisualStudio.Run(dte => act(dte, Server!, database));
        }
        finally
        {
            Psql($"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    private static void Psql(string command)
    {
        var parts = Server!.Split(';').Select(part => part.Split('=')).ToDictionary(part => part[0], part => part[1]);
        var start = new System.Diagnostics.ProcessStartInfo("psql", $"-h {parts["Host"]} -p {parts["Port"]} -U {parts["Username"]} -d postgres -v ON_ERROR_STOP=1 -c \"{command}\"") { UseShellExecute = false };
        start.Environment["PGPASSWORD"] = parts["Password"];
        using var psql = System.Diagnostics.Process.Start(start);
        psql.WaitForExit();
        psql.ExitCode.Should().Be(0, command);
    }
}
