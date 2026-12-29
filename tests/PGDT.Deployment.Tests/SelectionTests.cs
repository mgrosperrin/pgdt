using PGDT.Comparison;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Deployment.Tests;

/// <summary>A deployment of some Differences only.</summary>
[UnitTest]
public sealed class SelectionTests
{
    private static readonly OptionSet WithDrops = OptionSet.Default.With(DeploymentOptions.DropObjectsNotInSource, true);

    [Fact]
    public void Only_what_the_user_chose_is_deployed()
    {
        var comparison = Compare("CREATE TABLE a (id int, x text); CREATE TABLE b (id int); CREATE TABLE c (id int)", "CREATE TABLE a (id int)");

        Sql(comparison, include: ["a"]).Should().Equal("ALTER TABLE public.a ADD COLUMN x text");
        Sql(comparison, exclude: ["a", "b"]).Should().Equal("CREATE TABLE public.c (id integer)");
        Sql(comparison, include: ["a", "b"], exclude: ["a"]).Should().Equal("CREATE TABLE public.b (id integer)");
        Sql(comparison, exclude: ["a", "b", "c"]).Should().BeEmpty();
        Sql(comparison).Should().HaveCount(3);
    }

    [Fact]
    public void What_a_chosen_difference_needs_comes_with_it()
    {
        var comparison = Compare(
            "CREATE TABLE t (id int); CREATE VIEW v AS SELECT id FROM t; CREATE VIEW w AS SELECT id FROM v; CREATE TABLE other (id int)", "");

        Sql(comparison, include: ["w"]).Should().Equal("CREATE TABLE public.t (id integer)", "CREATE VIEW public.v AS SELECT id FROM t", "CREATE VIEW public.w AS SELECT id FROM v");
        Messages(comparison, include: ["w"]).Should().Be("""
            pgdt: info PGDT5007: The table public.t is also deployed, because the view public.v needs it.
            pgdt: info PGDT5007: The view public.v is also deployed, because the view public.w needs it.

            """);
    }

    [Fact]
    public void What_needs_an_excluded_difference_stays_out()
    {
        var comparison = Compare("CREATE TABLE t (id int); CREATE VIEW v AS SELECT id FROM t; CREATE VIEW w AS SELECT id FROM v; CREATE TABLE other (id int)", "");

        Sql(comparison, exclude: ["t"]).Should().Equal("CREATE TABLE public.other (id integer)");
        Messages(comparison, exclude: ["t"]).Should().Be("""
            pgdt: warning PGDT5008: The view public.v is not deployed, because it needs the table public.t, which is excluded or left out.
            pgdt: warning PGDT5008: The view public.w is not deployed, because it needs the view public.v, which is excluded or left out.

            """);
        Sql(comparison, include: ["w"], exclude: ["t"]).Should().BeEmpty();
        Messages(comparison, include: ["w"], exclude: ["t"]).Should().Be("""
            pgdt: warning PGDT5008: The view public.w is not deployed, because it needs the view public.v, which is excluded or left out.

            """);
    }

    [Fact]
    public void What_uses_an_object_goes_before_it()
    {
        var comparison = Compare("CREATE VIEW changed AS SELECT 1", "CREATE TABLE t (id int); CREATE VIEW v AS SELECT id FROM t; CREATE VIEW changed AS SELECT id FROM t; CREATE TABLE other (id int)", WithDrops);

        Sql(comparison, include: ["t"]).Should().Contain(["DROP VIEW public.v", "DROP TABLE public.t"]).And.NotContain("DROP TABLE public.other").And.Contain(sql => sql.Contains("changed"));
        Sql(comparison, include: ["v"]).Should().Equal("DROP VIEW public.v");
    }

    [Fact]
    public void What_is_not_chosen_is_created_again_as_it_was()
    {
        // The table is replaced, and the view of the target needs it.
        var comparison = Compare(
            "CREATE TABLE t (id int) PARTITION BY RANGE (id); CREATE VIEW v AS SELECT id AS other FROM t", "CREATE TABLE t (id int); CREATE VIEW v AS SELECT id FROM t");

        Sql(comparison, include: ["t"]).Should().Equal(
            "DROP VIEW public.v", "DROP TABLE public.t", "CREATE TABLE public.t (id integer) PARTITION BY RANGE (id)", "CREATE VIEW public.v AS SELECT id FROM t");
    }

    [Fact]
    public void Renames_are_all_there_or_none_is()
    {
        var comparison = Compare(
            "CREATE TABLE new (id int); CREATE VIEW uses AS SELECT id FROM new; CREATE TABLE last (id int); CREATE TABLE other (id int); CREATE VIEW same AS SELECT id FROM new",
            "CREATE TABLE old (id int); CREATE TABLE first (id int); CREATE VIEW same AS SELECT id FROM old", OptionSet.Default, ("old", "new"), ("first", "last"));

        Sql(comparison, include: ["other"]).Should().Equal("CREATE TABLE public.other (id integer)");
        string[] all = ["ALTER TABLE public.first RENAME TO last", "ALTER TABLE public.old RENAME TO new"];
        Sql(comparison, include: ["new"]).Should().BeEquivalentTo(all);
        Sql(comparison, include: ["uses"]).Should().BeEquivalentTo([.. all, "CREATE VIEW public.uses AS SELECT id FROM new"]);
        Sql(comparison, exclude: ["last"]).Should().Equal("CREATE TABLE public.other (id integer)");
    }

    [Fact]
    public void An_id_that_nothing_has_is_an_error()
    {
        var comparison = Compare("CREATE TABLE a (id int, x text)", "CREATE TABLE a (id int)");
        var part = comparison.Differences.Single().Children.Single().Id;

        var result = new DifferenceSelection([part], ["0123456789abcdef"]).Apply(ToyProject.Kinds, comparison, 18);

        ProductAssemblies.Render(result.Diagnostics).Replace(part, "<part>", StringComparison.Ordinal).Replace(comparison.Differences.Single().Id, "<whole>", StringComparison.Ordinal).Should().Be("""
            pgdt: error PGDT5006: PGDT cannot select the difference <part>. It is a part of the table public.a, which can only be deployed as a whole. Its id is <whole>.
            pgdt: error PGDT5006: PGDT cannot select the difference 0123456789abcdef. The two sides do not have it. If one of them changed, compare them again.

            """);
    }

    private static SelectionResult Select(ModelComparison comparison, string[]? include, string[]? exclude)
    {
        return new DifferenceSelection([.. (include ?? []).Select(Find)], [.. (exclude ?? []).Select(Find)]).Apply(ToyProject.Kinds, comparison, 18);

        string Find(string name) => comparison.Differences.Single(item => item.Difference.Id.Name.Name == name).Id;
    }

    private static string Messages(ModelComparison comparison, string[]? include = null, string[]? exclude = null) => ProductAssemblies.Render(Select(comparison, include, exclude).Diagnostics);

    private static IEnumerable<string> Sql(ModelComparison comparison, string[]? include = null, string[]? exclude = null)
    {
        var plan = DeploymentPlanner.Plan(ToyProject.Kinds, Select(comparison, include, exclude).Comparison, 18);
        plan.HasErrors.Should().BeFalse();
        return plan.Operations.Select(operation => operation.Sql.Replace("\"", "", StringComparison.Ordinal));
    }

    private static ModelComparison Compare(string source, string target, OptionSet? options = null, params (string From, string To)[] renames) =>
        ModelComparer.Compare(ToyProject.Kinds, ToyProject.Compile(source), ToyProject.Compile(target), options, Renames.Log(renames.Select(rename => (Table(rename.From), Table(rename.To)))));

    private static ElementId Table(string name) => new(ToyTableKind.KindId, new("public", name));
}
