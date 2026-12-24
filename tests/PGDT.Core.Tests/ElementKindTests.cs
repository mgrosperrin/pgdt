using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Core.Tests;

/// <summary>Uses the toy kinds through the public contract, as the compiler, the comparison and the planner will.</summary>
public class ElementKindTests(PostgresFixture postgres)
{
    private const string Shop = """
        CREATE TABLE app.orders (id serial NOT NULL, customer int REFERENCES app.customers, total numeric DEFAULT app.zero());
        CREATE TABLE app.customers (id int NOT NULL, last_order int, FOREIGN KEY (last_order) REFERENCES app.orders);
        CREATE FUNCTION app.zero() RETURNS numeric LANGUAGE sql AS 'SELECT 0 FROM app.orders';
        CREATE FUNCTION app.find(a int) RETURNS SETOF app.orders LANGUAGE sql AS 'SELECT * FROM app.orders';
        CREATE FUNCTION app.find(a text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        """;

    [Fact, UnitTest]
    public void Kinds_are_found_by_scanning_with_parents_first() =>
        ToyProject.Kinds.Kinds.Select(kind => kind.Id).Should().Equal(
            "toy-routine", "toy-sequence", "toy-table", "toy-column", "toy-foreign-key");

    [Fact, UnitTest]
    public void Implicit_elements_and_dependencies_are_in_the_model()
    {
        var model = ToyProject.Compile(Shop);

        var sequence = model.OfKind(ToySequenceKind.KindId).Should().ContainSingle().Subject;
        sequence.Id.ToString().Should().Be("toy-sequence:app.orders_id_seq");
        sequence.IsDeployed.Should().BeFalse();
        Snapshot.Text(string.Concat(model.Dependencies.Dependencies.Select(dependency =>
            $"{dependency}: {dependency.Kind}{(dependency.IsBreakable ? ", breakable" : "")} at {dependency.Location}\n")));
    }

    [Fact, UnitTest]
    public void Mutual_foreign_keys_are_created_after_the_tables()
    {
        var model = ToyProject.Compile(Shop);

        model.CreationOrder().Cycles.Should().BeEmpty();
        Snapshot.Text(Describe(ToyProject.Plan(model, Model.Empty)));
        ToyProject.Plan(Model.Empty, model).Select(operation => operation.Phase).Should().StartWith([OperationPhase.Early, OperationPhase.Early]);
    }

    [Fact, UnitTest]
    public void Changes_are_made_in_place_or_not()
    {
        var target = ToyProject.Compile("""
            CREATE TABLE app.a (kept decimal, renumbered int, dropped int, retyped int, b_id int REFERENCES app.b);
            ALTER TABLE app.a OWNER TO alice;
            CREATE TABLE app.b (x int) PARTITION BY RANGE (x);
            CREATE TABLE app.old (x int);
            CREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS 'SELECT 1';
            CREATE FUNCTION app.g() RETURNS int LANGUAGE sql AS 'SELECT 1';
            """.Replace("decimal", "numeric", StringComparison.Ordinal));
        var source = ToyProject.Compile("""
            CREATE UNLOGGED TABLE app.a (renumbered int, kept decimal, retyped bigint, added text, b_id int);
            CREATE TABLE app.b (x int);
            CREATE TABLE app.new (x int, y int);
            CREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS 'SELECT 2';
            CREATE FUNCTION app.g() RETURNS bigint LANGUAGE sql AS 'SELECT 1';
            """);
        var rename = (Toy.Table("app", "old"), Toy.Table("app", "new"));

        Snapshot.Text(Describe(ToyProject.Plan(source, target, OptionSet.Default.With(Toy.DropColumns, true), rename)));
        ToyProject.Plan(source, target).Should().NotContain(operation => operation.Sql.Contains("DROP COLUMN", StringComparison.Ordinal));
    }

    [Fact, UnitTest]
    public void Differences_have_the_levels_of_the_elements()
    {
        var target = ToyProject.Compile("CREATE TABLE a (x int DEFAULT 1, y int)");
        var source = ToyProject.Compile("CREATE TABLE a (x int DEFAULT 2, z int); COMMENT ON TABLE a IS 'c'");

        var difference = ToyProject.Compare(source, target).Should().ContainSingle().Subject;

        difference.Properties.Should().ContainSingle().Which.Property.Should().BeSameAs(ElementProperty.Comment);
        difference.Children.Select(child => $"{child.Kind} {child.Id.Name.Name}").Should().Equal("Alter x", "Drop y", "Create z");
        difference.Children[0].Find(ToyColumnKind.Default)!.IsUnverifiable.Should().BeTrue();
        ToyProject.Compare(target, target).Should().BeEmpty();
    }

    [Fact, UnitTest]
    public void Unspecified_properties_are_not_compared()
    {
        var plain = ToyProject.Compile("CREATE TABLE a (x int)");
        var owned = ToyProject.Compile("CREATE TABLE a (x int); ALTER TABLE a OWNER TO alice");

        ToyProject.Compare(plain, owned).Should().BeEmpty();
        ToyProject.Compare(owned, plain).Should().ContainSingle().Which.Find(ToyTableKind.Owner).Should().NotBeNull();
    }

    [Theory, UnitTest]
    [InlineData("CREATE TABLE a (x int); CREATE TABLE b (x int REFERENCES a)", "")]
    [InlineData("CREATE TABLE second.a (x int); CREATE TABLE b (x int REFERENCES a)", "")]
    [InlineData("CREATE TABLE third.a (x int); CREATE TABLE b (x int REFERENCES a)", "1.sql(1,64): error PGDT9002: Nothing has the name a.\n")]
    [InlineData("CREATE TABLE a ()", "1.sql(1,14): warning PGDT9001: The table \"public\".a has no column.\n")]
    public void Names_are_looked_for_in_the_search_path(string script, string expected)
    {
        var (_, diagnostics) = ToyProject.Analyze(new() { SearchPath = ["public", "second"] }, script);

        ProductAssemblies.Render(diagnostics).Should().Be(expected.Replace("\"public\"", "public", StringComparison.Ordinal));
    }

    [Fact, UnitTest]
    public void A_name_that_is_too_long_is_reported_where_it_is_written()
    {
        var (_, diagnostics) = ToyProject.Analyze(new(), $"CREATE TABLE a (\n  {new string('é', 32)} int, \"{new string('b', 62)}\"\"\" int, \"{new string('b', 61)}\"\"\" int)");

        diagnostics.Select(diagnostic => diagnostic.Location!.ToString()).Should().Equal("1.sql(2,3)");
        diagnostics[0].Message.Arguments[0].Value.ToString().Should().HaveLength(32);
    }

    [Fact, UnitTest]
    public void Templates_are_valid_scripts()
    {
        foreach (var template in ToyProject.Kinds.OfType<IItemTemplateSource>().SelectMany(kind => kind.Templates))
        {
            ToyProject.Compile(template.Content.Replace("$schema$", "app", StringComparison.Ordinal).Replace("$name$", "\"N\"", StringComparison.Ordinal))
                .Elements.Should().ContainSingle();
        }
    }

    [Theory, UnitTest]
    [InlineData("a", null, "b", null, null)]
    [InlineData("a", null, "a", null, "Two element kinds have the id a.")]
    [InlineData("a", "c", "b", null, "The element kind a is in the unknown kind c.")]
    [InlineData("a", "b", "b", "a", "The element kind a contains itself.")]
    [InlineData("A", null, "b", null, "FakeKind has an invalid id: A")]
    public void Inconsistent_kinds_are_refused(string first, string? firstParent, string second, string? secondParent, string? expected)
    {
        var create = () => new ElementKindRegistry([new FakeKind(first, firstParent), new FakeKind(second, secondParent)]);

        if (expected is null)
        {
            create.Should().NotThrow();
        }
        else
        {
            create.Should().Throw<InvalidOperationException>().WithMessage(expected);
        }
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_model_is_read_from_a_database(int version)
    {
        var token = TestContext.Current.CancellationToken;
        const string Script = """
            CREATE TABLE app.t ("Id" integer NOT NULL, dropped integer, name text DEFAULT 'a'::text);
            COMMENT ON TABLE app.t IS 'é';
            CREATE UNLOGGED TABLE app.u (x integer);
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync($"CREATE SCHEMA app; {Script} ALTER TABLE app.t DROP COLUMN dropped", token);
        await using var connection = await database.OpenConnectionAsync(token);

        var builder = new ModelBuilder();
        var context = new CatalogReadContext(version, builder);
        foreach (var query in ToyProject.Kinds.OfType<ICatalogReader>().SelectMany(kind => kind.Queries).Where(query => query.AppliesTo(version)))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = query.Sql;
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                query.ReadRow(reader, context);
            }
        }

        var source = ToyProject.Compile(Script.Replace("dropped integer, ", "", StringComparison.Ordinal));
        ToyProject.Compare(source, builder.Build()).SelectMany(difference => difference.Children)
            .Should().OnlyContain(difference => difference.Properties.All(property => property.IsUnverifiable));
        builder.Build().OfKind(ToyColumnKind.KindId).Should().HaveCount(3);
    }

    private static string Describe(IEnumerable<Operation> operations)
    {
        var text = new StringBuilder();
        foreach (var operation in operations)
        {
            text.Append(CultureInfo.InvariantCulture, $"{operation.Phase} {operation.Kind}: {ProductAssemblies.Render(operation.Description)}\n");
            text.Append(operation.Reason is null ? "" : $"  reason: {ProductAssemblies.Render(operation.Reason)}\n");
            text.Append(operation.DataLoss is null ? "" : $"  data loss: {ProductAssemblies.Render(operation.DataLoss)}\n");
            text.Append(operation.RequiresExclusiveLock ? "  exclusive lock\n" : "");
            text.Append(CultureInfo.InvariantCulture, $"  {operation.Sql};\n");
        }

        return text.ToString();
    }

    private sealed class FakeKind(string id, string? parentKind) : IElementKind
    {
        public string Id => id;

        public Message DisplayName => new("fake");

        public string? ParentKind => parentKind;

        public ImmutableArray<ElementProperty> Properties => [];

        public string DocumentationPage => "";
    }
}
