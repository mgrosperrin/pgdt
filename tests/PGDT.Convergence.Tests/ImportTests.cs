using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Database;
using PGDT.Elements;
using PGDT.Import;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>A project made from a database is not different from it.</summary>
public class ImportTests(PostgresFixture postgres)
{
    [Fact, UnitTest]
    public void Names_are_safe_in_paths_and_quoted_only_when_they_must()
    {
        var scripts = Import("""
            CREATE SCHEMA "../up"; CREATE SCHEMA "CON";
            CREATE TABLE "../up"."a/b:c" ("user" int, value int, "Name" int, "select" int, "wéird $1" int);
            CREATE TABLE "CON"."T" (id int); CREATE TABLE "CON".t (id int);
            CREATE TABLE "CON"."with "" quote." (id int);
            """);

        scripts.Keys.Should().OnlyHaveUniqueItems(path => path.ToUpperInvariant());
        scripts.Keys.Should().OnlyContain(path => path.Split('/').All(part => part.Trim('.', ' ') == part && !"\\:*?\"<>|".Any(part.Contains) && part != "CON"));
        scripts.Values.Should().Contain(text => text.Contains("(\n    \"user\" integer,\n    value integer,\n    \"Name\" integer,\n    \"select\" integer,\n    \"wéird $1\" integer\n)"));
    }

    [Fact, UnitTest]
    public void The_parts_of_a_table_are_in_its_file()
    {
        var scripts = Import("""
            CREATE SCHEMA app; CREATE TABLE app.t (id serial, a int, CONSTRAINT t_a CHECK (a > 0));
            CREATE INDEX t_a_idx ON app.t (a); COMMENT ON COLUMN app.t.a IS 'x';
            CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN
              RETURN NEW; -- as written
            END'; CREATE TRIGGER changed AFTER INSERT ON app.t FOR EACH ROW EXECUTE FUNCTION app.f();
            """);

        scripts.Keys.Should().Equal("app/Functions/f.sql", "app/Tables/t.sql", "app/app.sql");
        scripts["app/Tables/t.sql"].Should().ContainAll("CREATE TABLE", "CREATE INDEX", "COMMENT ON COLUMN", "CREATE SEQUENCE", "CREATE TRIGGER");
        scripts["app/Functions/f.sql"].Should().Contain("BEGIN\n  RETURN NEW; -- as written\nEND");
    }

    private static ImmutableSortedDictionary<string, string> Import(string sql)
    {
        var project = ConvergenceHarness.Compile(new("", [KeyValuePair.Create("a.sql", SourceText.From(sql))]), 18);
        ProductAssemblies.Render(project.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).Should().BeEmpty();
        return ProjectWriter.Write(project.Model, new("test", 18, "1.0.0")).Scripts;
    }

    [Theory, IntegrationTest]
    [MemberData(nameof(ConvergenceCase.All), MemberType = typeof(ConvergenceCase))]
    public async Task An_imported_project_is_not_different_from_the_database(string name, int version)
    {
        var token = TestContext.Current.CancellationToken;
        var convergenceCase = ConvergenceCase.Read(name);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        foreach (var statement in ConvergenceHarness.Statements(convergenceCase, ConvergenceHarness.Compile(convergenceCase, version)))
        {
            await database.ExecuteAsync($"SET check_function_bodies = off; {statement}", token);
        }

        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var snapshot = (await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, token))!;

        var imported = ProjectWriter.Write(snapshot.Model, new("test", version, "1.0.0"));

        var text = string.Concat(imported.Scripts.Select(script => $"---- {script.Key}\n{script.Value}\n"));
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        var project = ConvergenceHarness.Create(new(name, [.. imported.Scripts.Select(script => KeyValuePair.Create(script.Key, SourceText.From(script.Value)))]), version).GetResult(token);
        ProductAssemblies.Render(project.Diagnostics.Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Info)).Should().BeEmpty("{0}", text);
        (await ConvergenceHarness.CompareAsync(project.Model, database)).Differences.Should().BeEmpty("{0}", text);
    }
}
