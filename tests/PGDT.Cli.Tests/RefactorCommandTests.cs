using System.Text;

namespace PGDT.Cli.Tests;

[UnitTest]
public sealed class RefactorCommandTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt refactor ").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_rename_changes_the_scripts_and_is_recorded()
    {
        WriteFile("tables/a.sql", "\uFEFFCREATE TABLE a (\r\n    id serial PRIMARY KEY, -- of a, é\r\n    n int\r\n);\r\n");
        WriteFile("tables/b.sql", "CREATE TABLE b (a int REFERENCES a, CONSTRAINT c CHECK (a > 0));\n");
        WriteFile("post.sql", "INSERT INTO a (n) VALUES (1);");
        WriteProject("tables/a.sql", "tables/b.sql");

        var (code, output, error) = Run("", "refactor", "rename", "--project", "project.json", "--element", "a", "--to", "\"A b\"");

        error.Should().Contain("tables/a.sql(2,34): info PGDT3018").And.Contain("post.sql(1,13): info PGDT3018").And.NotContain("tables/b.sql");
        code.Should().Be(ExitCode.Success);
        WithoutTimes(output).Should().Be("""
            tables/a.sql: changes: 1.
            tables/b.sql: changes: 1.
            Recorded in p.refactorlog.json:
              TIME table:public.a -> public."A b"
              TIME sequence:public.a_id_seq -> public."A b_id_seq"
              TIME constraint:public."A b".a_pkey -> public."A b"."A b_pkey"

            """);
        File.ReadAllBytes(PathOf("tables/a.sql")).Should().Equal(
            Encoding.UTF8.GetBytes("\uFEFFCREATE TABLE \"A b\" (\r\n    id serial PRIMARY KEY, -- of a, é\r\n    n int\r\n);\r\n"));
        File.ReadAllText(PathOf("tables/b.sql")).Should().Be("CREATE TABLE b (a int REFERENCES \"A b\", CONSTRAINT c CHECK (a > 0));\n");
        Directory.GetFiles(_directory, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public void Operations_are_added_listed_and_removed()
    {
        WriteFile("a.sql", "CREATE SCHEMA app; CREATE TYPE e AS ENUM ('x'); CREATE TABLE t (id int, CONSTRAINT p PRIMARY KEY (id));");
        WriteProject("a.sql");
        Run("", "refactor", "rename", "--project", "project.json", "--element", "public.t", "--to", "app.t").Code.Should().Be(ExitCode.Success);
        Run("", "refactor", "rename", "--project", "project.json", "--element", "column:app.t.id", "--to", "key").Code.Should().Be(ExitCode.Success);
        Run("", "refactor", "rename", "--project", "project.json", "--element", "e.x", "--to", "y").Code.Should().Be(ExitCode.Success);
        File.ReadAllText(PathOf("a.sql")).Should().Be("CREATE SCHEMA app; CREATE TYPE e AS ENUM ('y'); CREATE TABLE app.t (key int, CONSTRAINT p PRIMARY KEY (key));");

        var (_, list, _) = Run("", "refactor", "list", "--project", "project.json");
        const string All = """
              TIME table:public.t -> app.t
              TIME column:app.t.id -> app.t.key
              TIME enum-value:public.e.x -> public.e.y

            """;
        WithoutTimes(list).Should().Be(All);
        Run("", "refactor", "prune", "--project", "project.json", "--before", "2020-01-01").Output.Trim().Should().Be("There is nothing to remove.");
        Run("n", "refactor", "prune", "--project", "project.json", "--all").Should().Match<(ExitCode Code, string Output, string Error)>(
            result => result.Code == ExitCode.Success && result.Output.EndsWith("Nothing was changed." + Environment.NewLine, StringComparison.Ordinal));
        Run("", "refactor", "prune", "--project", "project.json", "--all").Code.Should().Be(ExitCode.ToolFailure, "nobody answers");
        WithoutTimes(Run("", "refactor", "list", "--project", "project.json").Output).Should().Be(All);
        Run("y", "refactor", "prune", "--project", "project.json", "--all").Output.Should().EndWith("Removed: 3." + Environment.NewLine);
        Run("", "refactor", "list", "--project", "project.json").Should().Be((ExitCode.Success, "", ""));
    }

    [Fact]
    public void Scripts_that_already_have_the_name_are_left_alone()
    {
        const string Script = "CREATE TABLE new_name (id int);";
        WriteFile("a.sql", Script);
        WriteProject(["other.refactorlog.json"], "a.sql");

        var (code, output, error) = Run("", "refactor", "rename", "--project", "project.json", "--element", "public.old_name", "--to", "new_name", "--no-propagate", "--log", "other");

        (code, error).Should().Be((ExitCode.Success, ""));
        WithoutTimes(output).Should().Contain("Recorded in other.refactorlog.json:").And.Contain("table:public.old_name -> public.new_name");
        File.ReadAllText(PathOf("a.sql")).Should().Be(Script);
    }

    [Theory]
    [InlineData("x", "y", "The project does not have x")]
    [InlineData("t", "app.u", "--to must be another name")]
    [InlineData("t", "t", "--to must be another name")]
    [InlineData("t", "a b", "--to cannot be a b.")]
    [InlineData("t", "nowhere.t", "The project has no schema nowhere.")]
    [InlineData("t", "a_name_that_has_more_characters_than_the_sixty_three_that_postgres_keeps", "has 72 bytes, and PostgreSQL keeps only 63")]
    [InlineData("a.a", "b", "a.a can be several things. Write one of: column:public.a.a, constraint:public.a.a.")]
    [InlineData("constraint:t.t_pkey", "b", "No script gives it a name")]
    public void What_is_wrong_is_explained(string element, string to, string expected)
    {
        WriteFile("a.sql", "CREATE SCHEMA app; CREATE TABLE t (id int PRIMARY KEY); CREATE TABLE a (a int, CONSTRAINT a CHECK (a > 0));");
        WriteProject("a.sql");

        var (code, output, error) = Run("", "refactor", "rename", "--project", "project.json", "--element", element, "--to", to);

        code.Should().NotBe(ExitCode.Success);
        output.Should().BeEmpty();
        error.Should().Contain(expected);
        File.Exists(PathOf("p.refactorlog.json")).Should().BeFalse();
    }

    [Theory]
    [InlineData()]
    [InlineData("--log", "other")]
    [InlineData("--log", "../other")]
    [InlineData("--no-propagate")]
    public void The_project_must_have_the_file(params string[] options)
    {
        const string Script = "CREATE TABLE t (id int);";
        WriteFile("a.sql", Script);
        WriteProject([], "a.sql");

        var (code, output, error) = Run("", ["refactor", "rename", "--project", "project.json", "--element", "public.t", "--to", "u", .. options]);

        (code, output).Should().Be((ExitCode.ToolFailure, ""));
        error.Should().Contain("error PGDT0024: The project does not have the file ").And.Contain(".refactorlog.json");
        File.ReadAllText(PathOf("a.sql")).Should().Be(Script);
        Directory.GetFiles(_directory, "*.refactorlog.json").Should().BeEmpty();
    }

    [Fact]
    public void A_long_name_is_never_recorded()
    {
        WriteFile("a.sql", "CREATE TABLE t (id int);");
        WriteProject("a.sql");

        Run("", "refactor", "rename", "--project", "project.json", "--element", "t", "--to", new('x', 64), "--no-propagate").Error.Should().Contain("PostgreSQL keeps only 63");

        File.Exists(PathOf("p.refactorlog.json")).Should().BeFalse();
    }

    [Fact]
    public void One_of_several_files_must_be_chosen()
    {
        const string Empty = """{ "formatVersion": 1, "operations": [] }""";
        WriteFile("a.sql", "CREATE TABLE t (id int);");
        WriteFile("1.refactorlog.json", Empty);
        WriteFile("2.refactorlog.json", Empty);
        WriteProject(["1.refactorlog.json", "2.refactorlog.json"], "a.sql");

        Run("", "refactor", "rename", "--project", "project.json", "--element", "t", "--to", "u").Error.Should().Contain("Say which one with --log.");
        Run("", "refactor", "rename", "--project", "project.json", "--element", "t", "--to", "u", "--log", "2.refactorlog.json").Code.Should().Be(ExitCode.Success);

        File.ReadAllText(PathOf("1.refactorlog.json")).Should().Be(Empty);
        File.ReadAllText(PathOf("2.refactorlog.json")).Should().Contain("public.u");
    }

    [Fact]
    public void A_project_with_errors_is_not_changed()
    {
        WriteFile("a.sql", "CREATE TABLE t (id nothing);");
        WriteProject("a.sql");

        var (code, _, error) = Run("", "refactor", "rename", "--project", "project.json", "--element", "t", "--to", "u");

        code.Should().Be(ExitCode.ProjectErrors);
        error.Should().Contain("a.sql(1,17): error PGDT2010").And.Contain("PGDT3017");
        Run("", "refactor", "list", "--project", "no.pgproj").Error.Should().Contain("PGDT0023").And.Contain("There is no such file.");
        Run("", "refactor").Error.Should().Contain("refactor is not a command.");
        Run("", "refactor", "prune", "--project", "project.json").Error.Should().Contain("--before or --all");
    }

    [Theory, UnitTest]
    [InlineData("public.add")]
    [InlineData("function:public.add(integer, integer)")]
    [InlineData("function:public.add(integer,integer)")]
    public void A_function_keeps_its_arguments(string element)
    {
        WriteFile("a.sql", "CREATE FUNCTION add(int, int) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE AGGREGATE total(int) (SFUNC = add, STYPE = int);\n");
        WriteProject("a.sql");

        Run("", "refactor", "rename", "--project", "project.json", "--element", element, "--to", "plus").Code.Should().Be(ExitCode.Success);

        File.ReadAllText(PathOf("a.sql")).Should().Be("CREATE FUNCTION plus(int, int) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE AGGREGATE total(int) (SFUNC = plus, STYPE = int);\n");
        File.ReadAllText(PathOf("p.refactorlog.json")).Should().Contain("add(integer, integer)").And.Contain("plus(integer, integer)");
    }

    private static string WithoutTimes(string output) =>
        System.Text.RegularExpressions.Regex.Replace(output.ReplaceLineEndings("\n"), @"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ", "TIME");

    private string PathOf(string path) => Path.Combine(_directory, path);

    private void WriteProject(params string[] scripts) => WriteProject(["p.refactorlog.json"], scripts);

    private void WriteProject(string[] logs, params string[] scripts)
    {
        var items = scripts.Select(path => $$"""{ "kind": "build", "path": "{{path}}" }""")
            .Concat(logs.Select(path => $$"""{ "kind": "refactorlog", "path": "{{path}}" }"""))
            .Concat(File.Exists(PathOf("post.sql")) ? ["""{ "kind": "postDeploy", "path": "post.sql" }"""] : []);
        WriteFile("project.json", $$"""{ "schemaVersion": 1, "output": "p.pgpac", "items": [ {{string.Join(", ", items)}} ] }""");
    }

    private void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(path))!);
        File.WriteAllText(PathOf(path), text, new UTF8Encoding(false));
    }

    private (ExitCode Code, string Output, string Error) Run(string input, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var reader = new StringReader(input);
        var code = new CommandLineTool(output, error, reader, _directory, _ => null).Run(arguments, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
