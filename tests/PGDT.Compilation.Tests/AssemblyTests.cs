using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Parsing;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Compilation.Tests;

/// <summary>How the statements of all files are put together.</summary>
[UnitTest]
public class AssemblyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("CREATE TABLE a (x int); CREATE VIEW a AS SELECT 1", "PGDT2002(element: public.a, place: 1.sql(1,14)) at 1.sql(1,37)")]
    [InlineData("CREATE TABLE a (x int); CREATE TABLE IF NOT EXISTS public.a (x int)", "PGDT2002(element: public.a, place: 1.sql(1,14)) at 1.sql(1,52)")]
    [InlineData("CREATE FUNCTION f(int) RETURNS int LANGUAGE sql AS ''; CREATE FUNCTION public.f(b integer) RETURNS int LANGUAGE sql AS ''",
        "PGDT2002(element: public.f(integer), place: 1.sql(1,1)) at 1.sql(1,56)")]
    [InlineData("CREATE VIEW v AS SELECT 1; CREATE FUNCTION f() RETURNS trigger LANGUAGE sql AS ''; CREATE TRIGGER t AFTER INSERT ON v EXECUTE FUNCTION f(); CREATE TRIGGER t AFTER INSERT ON public.v EXECUTE FUNCTION f()",
        "PGDT2002(element: public.v.t, place: 1.sql(1,84)) at 1.sql(1,141)")]
    [InlineData("CREATE VIEW v AS SELECT 1; COMMENT ON COLUMN v.c IS 'c'", "PGDT2003(element: v.c) at 1.sql(1,28)")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON app.v EXECUTE FUNCTION f()", "PGDT2003(element: app.v) at 1.sql(1,1)")]
    [InlineData("CREATE TABLE a (x int); COMMENT ON TABLE a IS 'b'; COMMENT ON TABLE a IS 'b'; COMMENT ON TABLE a IS 'c'",
        "PGDT2004(property: property.comment(), element: public.a) at 1.sql(1,79)")]
    [InlineData("CREATE TABLE a (x int); COMMENT ON TABLE a IS NULL; COMMENT ON TABLE a IS 'b'",
        "PGDT2004(property: property.comment(), element: public.a) at 1.sql(1,53)")]
    [InlineData("CREATE TABLE a (x int); COMMENT ON TABLE a IS 'b'; COMMENT ON TABLE a IS ''",
        "PGDT2004(property: property.comment(), element: public.a) at 1.sql(1,52)")]
    [InlineData("CREATE TABLE a (x int); ALTER TABLE a OWNER TO b; ALTER TABLE a OWNER TO c",
        "PGDT2004(property: toy.property.owner(), element: public.a) at 1.sql(1,63)")]
    [InlineData("CREATE VIEW a AS SELECT * FROM b; CREATE VIEW b AS SELECT * FROM a", "PGDT2006(elements: public.a → public.b → public.a) at 1.sql(1,13)")]
    public void What_does_not_fit_together_is_reported(string script, string expected)
    {
        var diagnostic = ToyProject.Analyze(new(), script).Diagnostics.Should().ContainSingle().Subject;

        $"{diagnostic.Message} at {diagnostic.Location}".Should().Be(expected);
    }

    [Fact]
    public void An_object_that_cannot_contain_another_is_reported()
    {
        var kinds = new ElementKindRegistry([.. ToyProject.Kinds.Kinds, .. ToyProject.Kinds.Facets, new PolicyKind()]);
        var compilation = ProjectCompilation.Create(kinds, new())
            .WithAddedFile("a.sql", SourceText.From("CREATE TABLE t (x int); CREATE VIEW v AS SELECT 1; CREATE POLICY p ON t; CREATE POLICY q ON v"));

        compilation.GetResult(Token).Diagnostics.Should().ContainSingle().Which.Message.ToString().Should().Be(
            "PGDT2008(child: q, childKind: toy.trigger.displayName(), parent: public.v, parentKind: toy.view.displayName())");
        compilation.GetResult(Token).Model.OfKind("policy").Should().ContainSingle();
    }

    [Fact]
    public void Two_definitions_are_told_apart_by_the_order_of_the_files()
    {
        var empty = ProjectCompilation.Create(ToyProject.Kinds, new());
        KeyValuePair<string, SourceText>[] files =
        [
            new("b.sql", SourceText.From("CREATE TABLE t (b int)")),
            new("a.sql", SourceText.From("CREATE TABLE t (a int)")),
        ];

        foreach (var order in new[] { files, [.. files.Reverse()] })
        {
            var result = empty.WithAddedFiles(order).GetResult(Token);

            ProductAssemblies.Render(result.Diagnostics).Should().Be("b.sql(1,14): error PGDT2002: public.t is already defined in a.sql(1,14). Keep one definition.\n");
            result.Model.Elements.Single().Children.Single().Id.Name.Name.Should().Be("a");
        }
    }

    [Fact]
    public void Generated_names_do_not_depend_on_the_order()
    {
        const string First = "CREATE TABLE t (a int REFERENCES t, b int CONSTRAINT t_a_fkey REFERENCES t)";
        const string Second = "CREATE TABLE t_id_seq (x int); CREATE TABLE u (a int)";
        const string Third = "CREATE TABLE app.t (id serial)";
        var options = new ProjectOptions { SearchPath = ["public", "app"] };

        var model = ToyProject.Analyze(options, First, Second, Third).Model;

        model.Should().Be(ToyProject.Analyze(options, Third, Second, First).Model);
        model.OfKind(ToySequenceKind.KindId).Should().ContainSingle().Which.Id.Name.Should().Be(new QualifiedName("app", "t_id_seq"));
        model.Find(Toy.Table("public", "t"))!.Children.Select(child => child.Id.Name.Name).Should().Contain(["t_a_fkey", "t_a_fkey1"]);
    }

    private sealed class PolicyKind : IElementKind, IStatementBinder
    {
        public string Id => "policy";

        public Message DisplayName => new ToyTriggerKind().DisplayName;

        public ImmutableArray<string> ParentKinds => [ToyTableKind.KindId];

        public ImmutableArray<ElementProperty> Properties => [];

        public string DocumentationPage => "";

        public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreatePolicyStmt>()];

        public void Bind(ParsedStatement statement, BindingContext context)
        {
            var policy = (CreatePolicyStmt)statement.Statement;
            context.DefineChild(new ElementTarget(Toy.Relation, new(policy.Table.Relname)), Id, policy.PolicyName, statement.Span);
        }
    }
}
