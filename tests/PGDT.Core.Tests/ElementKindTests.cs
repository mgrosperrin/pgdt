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
            "toy-routine", "toy-sequence", "toy-table", "toy-view", "toy-column", "toy-foreign-key", "toy-trigger");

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
        ToyProject.Compare(owned, plain).Should().ContainSingle().Which.Find(ToyOwnerFacet.Owner).Should().NotBeNull();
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
    public void The_order_and_the_spelling_of_statements_do_not_change_the_model()
    {
        string[] statements =
        [
            "CREATE TABLE app.t (id serial, parent int REFERENCES t, other int CONSTRAINT t_parent_fkey REFERENCES t)",
            "COMMENT ON TABLE t IS 'in app, not in public'",
            "COMMENT ON COLUMN t.id IS 'c'",
            "ALTER TABLE v OWNER TO alice",
            "CREATE VIEW v AS SELECT id FROM t",
            "CREATE TRIGGER tr AFTER INSERT ON t EXECUTE FUNCTION f()",
            "CREATE TRIGGER tr AFTER INSERT ON v EXECUTE FUNCTION app.f()",
            "CREATE FUNCTION f() RETURNS trigger LANGUAGE sql AS ''",
            "CREATE FUNCTION f(a t) RETURNS int LANGUAGE sql AS ''",
            "COMMENT ON FUNCTION app.f(app.t) IS 'd'",
        ];
        var options = new ProjectOptions { SearchPath = ["app", "public"] };
        var (expected, diagnostics) = ToyProject.Analyze(options, statements);

        diagnostics.Should().BeEmpty();
        Snapshot.Text(string.Concat(expected.Elements.SelectMany(element => element.SelfAndDescendants()).Select(element =>
            $"{element.Id}: {string.Join(", ", element.Values.Select(value => $"{value.Key}={value.Value}"))} {element.Comment}".TrimEnd() + "\n")));
        var random = new Random(1);
        for (var round = 0; round < 20; round++)
        {
            random.Shuffle(statements);
            ToyProject.Analyze(options, statements).Model.Should().Be(expected);
        }
    }

    [Theory, UnitTest]
    [InlineData("CREATE TABLE a (x int); CREATE VIEW a AS SELECT 1", "1.sql(1,37): error PGDT9005: public.a is defined twice.\n")]
    [InlineData("CREATE FUNCTION f(int) RETURNS int LANGUAGE sql AS ''; CREATE FUNCTION public.f(b integer) RETURNS int LANGUAGE sql AS ''",
        "1.sql(1,56): error PGDT9005: public.f(integer) is defined twice.\n")]
    [InlineData("CREATE VIEW v AS SELECT 1; COMMENT ON COLUMN v.c IS ''", "1.sql(1,28): error PGDT9002: Nothing has the name v.c.\n")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON v EXECUTE FUNCTION f()", "1.sql(1,1): error PGDT9002: Nothing has the name v.\n")]
    [InlineData("CREATE TABLE a (x int); ALTER TABLE a OWNER TO b, ADD y int, DROP x",
        "1.sql(1,25): error PGDT9004: The statement AlterTableStmt ObjectTable AtAddColumn is not supported.\n"
        + "1.sql(1,25): error PGDT9004: The statement AlterTableStmt ObjectTable AtDropColumn is not supported.\n")]
    public void What_cannot_be_understood_is_reported(string script, string expected) =>
        ProductAssemblies.Render(ToyProject.Analyze(new(), script).Diagnostics).Should().Be(expected);

    [Fact, UnitTest]
    public void A_rename_changes_nothing_else()
    {
        const string Script = """
            CREATE TABLE app.old (id int, parent int CONSTRAINT k REFERENCES app.old);
            CREATE TABLE app.other (x int CONSTRAINT k REFERENCES app.old);
            CREATE TRIGGER tr AFTER INSERT ON app.old EXECUTE FUNCTION app.f();
            CREATE FUNCTION app.f() RETURNS trigger LANGUAGE sql AS '';
            """;
        var target = ToyProject.Compile(Script);
        var source = ToyProject.Compile(Script.Replace("app.old", "app.new", StringComparison.Ordinal).Replace("id int", "key int", StringComparison.Ordinal));
        var (oldTable, newTable) = (Toy.Table("app", "old"), Toy.Table("app", "new"));

        var difference = ToyProject.Compare(source, target, (oldTable, newTable), (Toy.Column(oldTable, "id"), Toy.Column(newTable, "key")))
            .Should().ContainSingle().Subject;

        difference.RenamedFrom.Should().Be(oldTable);
        difference.Properties.Should().BeEmpty();
        difference.Children.Should().ContainSingle().Which.RenamedFrom.Should().Be(Toy.Column(oldTable, "id"));
        ToyProject.Plan(source, target, null, (oldTable, newTable), (Toy.Column(oldTable, "id"), Toy.Column(newTable, "key")))
            .Should().ContainSingle().Which.Kind.Should().Be(OperationKind.Rename);
    }

    [Fact, UnitTest]
    public void What_others_add_to_an_element_comes_back_when_it_is_recreated()
    {
        const string Script = """
            CREATE TABLE a (x int, y int REFERENCES b) PARTITION BY RANGE (x);
            CREATE TABLE b (x int);
            ALTER TABLE a OWNER TO alice;
            CREATE TRIGGER tr AFTER INSERT ON a EXECUTE FUNCTION f();
            CREATE FUNCTION f() RETURNS trigger LANGUAGE sql AS '';
            """;

        Snapshot.Text(Describe(ToyProject.Plan(ToyProject.Compile(Script.Replace("(x);", "(y);", StringComparison.Ordinal)), ToyProject.Compile(Script))));
    }

    [Fact, UnitTest]
    public void What_the_statement_of_the_parent_cannot_say_is_planned_after_it()
    {
        var source = ToyProject.Compile("""
            CREATE TABLE a (x text);
            COMMENT ON COLUMN a.x IS 'c';
            ALTER TABLE a ALTER COLUMN x SET STORAGE external;
            """);

        Sql(ToyProject.Plan(source, Model.Empty)).Should().Be("""
            CREATE TABLE "public"."a" ("x" text)
            COMMENT ON COLUMN "public"."a"."x" IS 'c'
            ALTER TABLE "public"."a" ALTER COLUMN "x" SET STORAGE external
            """);
    }

    [Fact, UnitTest]
    public void What_the_project_leaves_unmanaged_is_kept_when_the_element_is_recreated()
    {
        const string Unmanaged = "; ALTER TABLE a OWNER TO alice; ALTER TABLE a ALTER COLUMN x SET STORAGE external";
        var target = ToyProject.Compile("CREATE TABLE a (x text, y int) PARTITION BY RANGE (x)" + Unmanaged);
        var source = ToyProject.Compile("CREATE TABLE b (z text, y int) PARTITION BY RANGE (y)");
        var (from, to) = (Toy.Table("public", "a"), Toy.Table("public", "b"));

        Sql(ToyProject.Plan(source, target, null, (from, to), (Toy.Column(from, "x"), Toy.Column(to, "z")))).Should().Be("""
            DROP TABLE "public"."a"
            CREATE TABLE "public"."b" ("z" text, "y" integer) PARTITION BY RANGE ("y")
            ALTER TABLE "public"."b" OWNER TO "alice"
            ALTER TABLE "public"."b" ALTER COLUMN "z" SET STORAGE external
            """);
    }

    [Fact, UnitTest]
    public void A_child_is_dropped_from_its_renamed_parent()
    {
        var target = ToyProject.Compile("CREATE TABLE old (x int, y int REFERENCES old)");
        var source = ToyProject.Compile("CREATE TABLE new (x int)");
        var rename = (Toy.Table("public", "old"), Toy.Table("public", "new"));

        Sql(ToyProject.Plan(source, target, OptionSet.Default.With(Toy.DropColumns, true), rename)).Should().Be("""
            ALTER TABLE "public"."old" DROP CONSTRAINT "old_y_fkey"
            ALTER TABLE "public"."old" RENAME TO "new"
            ALTER TABLE "public"."new" DROP COLUMN "y"
            """);
    }

    [Fact, UnitTest]
    public void A_name_cannot_be_given_to_two_elements()
    {
        var model = ToyProject.Compile("CREATE TABLE a (x int, y int)");
        var table = Toy.Table("public", "a");
        var (x, y) = (Toy.Column(table, "x"), Toy.Column(table, "y"));

        var rename = () => ToyProject.Compare(model, model, (x, y));
        rename.Should().Throw<ArgumentException>();
        ToyProject.Compare(model, model, (x, y), (y, x)).Should().ContainSingle();
    }

    [Fact, UnitTest]
    public void Properties_are_compared_as_they_say()
    {
        var kind = new ComparedKind();
        var comparer = new ElementComparer(new([kind]), new(Model.Empty, Model.Empty));
        string[] Compare(Action<ElementBuilder> source, Action<ElementBuilder> target)
        {
            var (left, right) = (new ElementBuilder(ElementId.Parse("compared:a")), new ElementBuilder(ElementId.Parse("compared:a")));
            source(left);
            target(right);
            return [.. comparer.Compare(left.Build(), right.Build())?.Properties.Select(difference =>
                difference.Property.Name + (difference.IsUnverifiable ? "?" : "")) ?? []];
        }

        Compare(source => source.Set(ComparedKind.IgnoreCase, "A").Set(ComparedKind.Set, ["a", "b", "a"]),
            target => target.Set(ComparedKind.IgnoreCase, "a").Set(ComparedKind.Set, ["b", "a"])).Should().BeEmpty();
        Compare(source => source.Set(ComparedKind.IgnoreCase, "A").Set(ComparedKind.Set, ["a", "b"]),
            target => target.Set(ComparedKind.IgnoreCase, "b").Set(ComparedKind.Set, ["a", "c"])).Should().Equal("ignoreCase", "set");
        Compare(source => source.Set(ComparedKind.Ordered, ["a", "b"]), target => target.Set(ComparedKind.Ordered, ["b", "a"])).Should().Equal("ordered");
        Compare(source => source.Set(ComparedKind.Expression, "a"), target => target.Set(ComparedKind.Expression, "b")).Should().Equal("expression?");
        Compare(source => source.Set(ComparedKind.Expression, "a"), _ => { }).Should().Equal("expression");
        Compare(_ => { }, target => target.Set(ComparedKind.Unmanaged, "b")).Should().BeEmpty();
        Compare(source => source.Set(ComparedKind.Unmanaged, "a"), _ => { }).Should().Equal("unmanaged");
    }

    [Fact, UnitTest]
    public void A_service_is_given_by_type()
    {
        var services = KindServices.None.With("text");

        new NamingContext((_, _) => false, services).Services.Get<string>().Should().Be("text");
        var get = () => KindServices.None.Get<string>();
        get.Should().Throw<InvalidOperationException>().WithMessage("This phase has no String.");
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
        var target = builder.Build();
        ToyProject.Compare(source, target).Should().BeEmpty();
        target.Elements.Select(element => $"{element.Id.Name} {element.Comment} {element.Get(ToyTableKind.IsUnlogged)} {element.Children.Length}")
            .Should().Equal("app.t é False 2", "app.u  True 1");
    }

    private static string Sql(IEnumerable<Operation> operations) => string.Join('\n', operations.Select(operation => operation.Sql));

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

    private sealed class ComparedKind : IElementKind
    {
        public static readonly ElementProperty<string?> IgnoreCase = ElementProperty.Text("ignoreCase", new("x"), PropertyComparison.IgnoreCase);
        public static readonly ElementProperty<ImmutableArray<string>> Set = ElementProperty.TextList("set", new("x"), PropertyComparison.UnorderedSet);
        public static readonly ElementProperty<ImmutableArray<string>> Ordered = ElementProperty.TextList("ordered", new("x"));
        public static readonly ElementProperty<string?> Expression = ElementProperty.Sql("expression", new("x"));
        public static readonly ElementProperty<string?> Unmanaged = ElementProperty.Text("unmanaged", new("x"), absence: PropertyAbsence.Unmanaged);

        public string Id => "compared";

        public Message DisplayName => new("fake");

        public ImmutableArray<ElementProperty> Properties => [IgnoreCase, Set, Ordered, Expression, Unmanaged];

        public string DocumentationPage => "";
    }

    private sealed class FakeKind(string id, string? parentKind) : IElementKind
    {
        public string Id => id;

        public Message DisplayName => new("fake");

        public ImmutableArray<string> ParentKinds => parentKind is null ? [] : [parentKind];

        public ImmutableArray<ElementProperty> Properties => [];

        public string DocumentationPage => "";
    }
}
