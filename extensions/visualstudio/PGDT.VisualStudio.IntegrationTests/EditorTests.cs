using EnvDTE;
using EnvDTE80;
using Process = System.Diagnostics.Process;
using Thread = System.Threading.Thread;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>What the language server gives to a person who writes a script.</summary>
public sealed class EditorTests(VisualStudioFixture visualStudio) : VisualStudioTests(visualStudio)
{
    private static readonly TimeSpan Start = TimeSpan.FromSeconds(60);

    [Fact]
    public void Errors_follow_what_a_person_writes() => VisualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Live");
        dte.ToolWindows.ErrorList.Parent.Activate();
        Write(project, "names.sql", "CREATE VIEW names AS\nSELECT *\nFROM missing;");

        var script = Open(dte, project, "names.sql");
        var error = Wait.For(() => ErrorItems(dte).FirstOrDefault(), "the server finds the error", Start);
        (System.IO.Path.GetFileName(error.FileName), error.Line, error.Column).Should().Be(("names.sql", 3, 6));
        Screen.Save("error");

        // The build finds it too: the list has it once.
        Build(dte).Should().Be(1);
        Thread.Sleep(2000);
        ErrorItems(dte).Should().ContainSingle(Errors(dte));

        script.MoveToLineAndOffset(3, 1);
        script.EndOfLine(Extend: true);
        script.Insert("FROM pg_class;");
        Wait.Until(() => ErrorItems(dte).Count == 0, "the error goes away");
        Screen.Save("no-error");
    });

    [Fact]
    public void Names_lead_to_their_definition() => VisualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Names");
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY, name text);");
        Write(project, "names.sql", "CREATE VIEW names AS\nSELECT name FROM customer;");
        Ready(dte, project);

        var script = Open(dte, project, "names.sql");
        script.MoveToLineAndOffset(2, 20);
        dte.ExecuteCommand("Edit.GoToDefinition");
        Wait.Until(() => dte.ActiveDocument?.Name == "customer.sql", "the definition is open");
        Screen.Save("definition");

        script = Open(dte, project, "customer.sql");
        script.MoveToLineAndOffset(1, 16);
        dte.ExecuteCommand("Edit.FindAllReferences");
        Thread.Sleep(3000);
        Screen.Save("references");
    });

    [Fact]
    public void Proposals_complete_a_name() => VisualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Proposals");
        Write(project, "customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY, name text);");
        Write(project, "names.sql", "CREATE VIEW names AS\nSELECT 1 FROM ;\n\nCREATE VIEW others AS\nSELECT 2 FROM ;");
        Ready(dte, project);

        var script = Open(dte, project, "names.sql");
        script.MoveToLineAndOffset(2, 15);
        Screen.Type(dte, "custo");
        Thread.Sleep(3000);
        Screen.Save("completion");
        Screen.Type(dte, "{TAB}");
        Wait.Until(() => Text(dte).Contains("1 FROM customer;"), "the name is complete while a person types");

        script.MoveToLineAndOffset(5, 15);
        script.Insert("custom");
        Screen.Type(dte, "^ ");
        Wait.Until(() => Text(dte).Contains("2 FROM customer;"), "Ctrl+Space completes the name");
    });

    [Fact]
    public void A_script_that_changes_on_the_disk_keeps_its_folds() => VisualStudio.Run(dte =>
    {
        const string Table = "CREATE TABLE customer (\n    id bigint PRIMARY KEY,\n    name text\n);\n";
        var before = VisualStudio.Logged().Count();
        var project = NewProject(dte, "Folds");
        Write(project, "customer.sql", Table + "\nCREATE VIEW names AS\nSELECT name\nFROM customer;");
        Ready(dte, project);
        var script = Open(dte, project, "customer.sql");
        Fold();

        // Another program writes it, such as pgdt or git.
        for (var turn = 0; turn < 6; turn++)
        {
            var text = turn % 2 == 0 ? "-- Short\n" : "-- Long\n" + Table + "\nCREATE VIEW names AS\nSELECT name\nFROM customer;";
            // It can also change behind another one.
            Open(dte, project, turn < 3 ? "customer.sql" : "ready.sql");
            Write(project, "customer.sql", text);
            Thread.Sleep(turn % 3 * 1000);
            script = Open(dte, project, "customer.sql");
            Wait.Until(() => Text(dte).StartsWith(text.Substring(0, 6), StringComparison.Ordinal), "the editor has what the disk has");
        }

        // Many changes in a row: Visual Studio still asks for the folds of an older text.
        for (var turn = 0; turn < 20; turn++)
        {
            Write(project, "customer.sql", $"-- {turn}\n" + (turn % 2 == 0 ? "" : Table + Table.Replace("customer", "other")));
            Thread.Sleep(turn * 40);
        }

        Write(project, "customer.sql", "-- Last\n" + Table + "\nCREATE VIEW names AS\nSELECT name\nFROM customer;");
        Wait.Until(() => Text(dte).StartsWith("-- Last", StringComparison.Ordinal), "the editor has the last text");
        Fold();
        Screen.Save("fold");
        VisualStudio.EditorErrors(before).Should().BeEmpty();

        // From the first line of the table, the next one that a person sees is after the table.
        void Fold()
        {
            var first = Text(dte).StartsWith("--", StringComparison.Ordinal) ? 2 : 1;
            Wait.Until(
                () =>
                {
                    script.MoveToLineAndOffset(first, 1);
                    dte.ExecuteCommand("Edit.ToggleOutliningExpansion");
                    script.LineDown();
                    return script.CurrentLine == first + 4;
                },
                "the table is folded");
        }
    });

    [Fact]
    public void The_editor_knows_comments() => VisualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Comments");
        Write(project, "a.sql", "CREATE TABLE a (id int);");
        var script = Open(dte, project, "a.sql");
        script.SelectAll();

        Execute(dte, "Edit.CommentSelection");

        Text(dte).Should().StartWith("-- CREATE");
        script.SelectAll();
        Execute(dte, "Edit.UncommentSelection");
        Text(dte).Should().StartWith("CREATE");
    });

    [Fact]
    public void The_server_stops_with_the_solution() => VisualStudio.Run(dte =>
    {
        var before = Output(dte, "PGDT").Length;
        var project = NewProject(dte, "Stops");
        Write(project, "a.sql", "CREATE TABLE a (id int);");
        Ready(dte, project);
        var first = Servers().Should().ContainSingle().Subject;

        Execute(dte, "PGDT.RestartLanguageServer");
        Wait.Until(() => Servers() is { Count: 1 } servers && servers[0] != first, "another server runs", Start);
        Wait.Until(() => Said().Count(line => line.Contains("server started")) == 2, "the output says it", Start);
        Said().Where(line => line.Contains("server started") || line.Contains("server stopped")).Select(line => line.Contains("started")).SkipWhile(isStart => !isStart).Should().Equal(true, false, true);

        dte.Solution.Close(false);
        Wait.Until(() => Servers().Count == 0, "the server stops");

        List<string> Said() => [.. Output(dte, "PGDT").Substring(before).Split('\n')];
    });

    [Fact]
    public void The_server_comes_back_when_it_falls() => VisualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Falls");
        Write(project, "a.sql", "CREATE TABLE a (id int);");
        Ready(dte, project);
        var first = Servers().Should().ContainSingle().Subject;

        Process.GetProcessById(first).Kill();

        Wait.Until(() => Servers() is { Count: 1 } servers && servers[0] != first, "another server runs", Start);
        Write(project, "b.sql", "CREATE VIEW b AS SELECT * FROM nothing;");
        Open(dte, project, "b.sql");
        Wait.Until(() => ErrorItems(dte).Any(error => error.FileName.EndsWith("b.sql", StringComparison.Ordinal)), "the new server knows the project", Start);

        dte.Solution.Close(false);
        Wait.Until(() => ErrorItems(dte).Count == 0, "the errors go away with the solution");
    });

    [Fact]
    public void A_script_that_is_open_before_its_project_gets_its_help() => VisualStudio.Run(dte =>
    {
        var project = NewProject(dte, "Early");
        dte.ExecuteCommand("File.SaveAll");
        var solution = (string)dte.Solution.Properties.Item("Path").Value;
        dte.Solution.Close(true);
        var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(solution), "Early", "a.sql");
        File.WriteAllText(file, "CREATE VIEW a AS SELECT * FROM missing;\n");
        var link = System.IO.Path.Combine(VisualStudio.Folder, "link.sql");
        File.WriteAllText(link, "CREATE VIEW link AS SELECT * FROM missing;\n");
        var projectFile = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(solution), "Early", "Early.pgproj");
        File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("</Project>", "<ItemGroup><Build Include=\"../../link.sql\" /></ItemGroup></Project>"));

        OpenText(dte, file);
        dte.Solution.Open(solution);
        OpenText(dte, link);

        dte.ToolWindows.ErrorList.Parent.Activate();
        Wait.Until(() => ErrorItems(dte).Any(error => error.FileName.EndsWith("a.sql", StringComparison.Ordinal)), "the script has its error", Start);
        Wait.Until(() => ErrorItems(dte).Any(error => error.FileName.EndsWith("link.sql", StringComparison.Ordinal)), "the link has its error", Start);

        dte.Solution.Close(false);
        Thread.Sleep(5000);
        VisualStudio.Logged().Should().NotContain(entry => entry.Contains("ObjectDisposedException"), "the editor stays in good health");
    });

    [Fact]
    public void Scripts_of_nobody_have_no_server() => VisualStudio.Run(dte =>
    {
        dte.Solution.Close(false);
        Wait.Until(() => Servers().Count == 0, "no server runs");
        var file = System.IO.Path.Combine(VisualStudio.Folder, "other.sql");
        File.WriteAllText(file, "SELECT TOP 1 * FROM missing;\n");

        OpenText(dte, file);
        Thread.Sleep(5000);

        Screen.Save("other");
        Servers().Should().BeEmpty();
        dte.ActiveDocument.Close(vsSaveChanges.vsSaveChangesNo);
    });

    /// <summary>Waits until the server has read the project: a wrong script gets its error.</summary>
    private static void Ready(DTE2 dte, Project project)
    {
        dte.ToolWindows.ErrorList.Parent.Activate();
        Write(project, "ready.sql", "CREATE VIEW ready AS SELECT * FROM missing;");
        Open(dte, project, "ready.sql");
        Wait.Until(() => ErrorItems(dte).Any(error => error.FileName.EndsWith("ready.sql", StringComparison.Ordinal)), "the server reads the project", Start);
    }

    private static string Text(DTE2 dte)
    {
        var document = (TextDocument)dte.ActiveDocument.Object("TextDocument");
        return document.StartPoint.CreateEditPoint().GetText(document.EndPoint);
    }

    /// <summary>What a pane of the Output window has. It comes with its first line.</summary>
    private static string Output(DTE2 dte, string pane) =>
        dte.ToolWindows.OutputWindow.OutputWindowPanes.Cast<OutputWindowPane>().FirstOrDefault(item => item.Name == pane)?.TextDocument is { } document
            ? document.StartPoint.CreateEditPoint().GetText(document.EndPoint)
            : "";

    private static List<int> Servers() => Process.GetProcessesByName("pgdt-language-server").Select(server => server.Id).ToList();
}
