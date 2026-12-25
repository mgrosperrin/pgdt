using PGDT.Comparison;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Deployment.Tests;

[UnitTest]
public sealed class DeploymentPlannerTests
{
    private static readonly OptionSet WithDrops = OptionSet.Default.With(DeploymentOptions.DropObjectsNotInSource, true);

    [Fact]
    public void What_only_the_target_has_is_kept_unless_the_user_says_so()
    {
        const string Source = "CREATE TABLE a.x (id int)";
        const string Target = "CREATE TABLE a.old (id int); CREATE VIEW a.v AS SELECT id FROM a.old";

        var plan = Plan(Source, Target);
        Sql(plan).Should().Equal("CREATE TABLE a.x (id integer)");
        plan.Kept.Select(item => item.Difference.Id.ToString()).Should().Equal("toy-table:a.old", "toy-view:a.v");
        plan.Diagnostics.Should().BeEmpty();

        plan = Plan(Source, Target, WithDrops);
        Sql(plan).Should().Equal("DROP VIEW a.v", "DROP TABLE a.old", "CREATE TABLE a.x (id integer)");
        plan.Kept.Should().BeEmpty();
        ProductAssemblies.Render(plan.Diagnostics).Should().StartWith("pgdt: warning PGDT4001: ");
        plan.HasErrors.Should().BeFalse();
    }

    [Fact]
    public void Objects_are_created_after_what_they_need()
    {
        // From the last to the first.
        var scripts = Enumerable.Range(1, 30).Reverse().Select(index => $"CREATE VIEW a{31 - index:D2}.v{index:D2} AS SELECT id FROM {(index == 1 ? "z.t" : $"a{32 - index:D2}.v{index - 1:D2}")}");

        var source = $"{string.Join(';', scripts)}; CREATE TABLE z.t (id int)";

        Sql(Plan(source, "")).Select(sql => sql[^4..]).Should().BeEquivalentTo(Sql(Plan(source, "")).Select(sql => sql[^4..]), options => options.WithStrictOrdering());
        Elements(Plan(source, "")).Should().Equal(["z.t", .. Enumerable.Range(1, 30).Select(index => $"a{31 - index:D2}.v{index:D2}")]);
        Elements(Plan("", source, WithDrops)).Should().Equal([.. Enumerable.Range(1, 30).Reverse().Select(index => $"a{31 - index:D2}.v{index:D2}"), "z.t"]);
    }

    [Fact]
    public void What_needs_a_replaced_object_is_created_again()
    {
        const string Rest = "CREATE VIEW b AS SELECT id FROM t; CREATE VIEW a AS SELECT id FROM b; CREATE VIEW other AS SELECT 1; CREATE TABLE u (id int)";

        var plan = Plan($"CREATE TABLE t (id int) PARTITION BY RANGE (id); {Rest}", $"CREATE TABLE t (id int); {Rest}");

        Sql(plan).Should().Equal(
            "DROP VIEW public.a", "DROP VIEW public.b", "DROP TABLE public.t",
            "CREATE TABLE public.t (id integer) PARTITION BY RANGE (id)", "CREATE VIEW public.b AS SELECT id FROM t", "CREATE VIEW public.a AS SELECT id FROM b");
        plan.Operations.Where(operation => operation.Element.Name.Name == "a").Select(operation => ProductAssemblies.Render(operation.Reason!)).Should().Equal(
            "It needs the view public.b, which is dropped or changed.", "It needs the view public.b, which is dropped or changed.");
        plan.HasErrors.Should().BeFalse();
    }

    [Fact]
    public void Only_what_uses_a_changed_column_is_created_again()
    {
        const string Views = "CREATE VIEW v1 AS SELECT id FROM t; CREATE VIEW v2 AS SELECT name FROM t";

        Sql(Plan($"CREATE TABLE t (id bigint, name text); {Views}", $"CREATE TABLE t (id int, name text); {Views}")).Should().Equal(
            "DROP VIEW public.v1", "ALTER TABLE public.t ALTER COLUMN id TYPE bigint", "CREATE VIEW public.v1 AS SELECT id FROM t");
    }

    [Fact]
    public void A_dependent_that_will_need_a_new_object_on_the_same_table_is_created_again()
    {
        var plan = Plan(
            "CREATE TABLE t (id bigint); CREATE VIEW n AS SELECT id AS x FROM t; CREATE VIEW b AS SELECT x FROM n",
            "CREATE TABLE t (id int); CREATE VIEW b AS SELECT id FROM t");

        ProductAssemblies.Render(plan.Diagnostics).Should().Be("");
        Sql(plan).Should().Equal(
            "DROP VIEW public.b", "ALTER TABLE public.t ALTER COLUMN id TYPE bigint",
            "CREATE VIEW public.n AS SELECT id AS x FROM t", "CREATE VIEW public.b AS SELECT x FROM n");
    }

    [Fact]
    public void A_dependent_that_changes_first_does_not_have_to_be_dropped()
    {
        // It stops needing the table.
        Sql(Plan("CREATE TABLE u (x int); CREATE VIEW v AS SELECT x FROM u", "CREATE TABLE u (x int); CREATE TABLE t (id int); CREATE VIEW v AS SELECT id FROM t", WithDrops)).Should().Equal(
            "CREATE OR REPLACE VIEW public.v AS SELECT x FROM u", "DROP TABLE public.t");

        // It still needs it.
        Sql(Plan("CREATE TABLE t (id int) PARTITION BY RANGE (id); CREATE VIEW v AS SELECT id + 1 FROM t", "CREATE TABLE t (id int); CREATE VIEW v AS SELECT id FROM t")).Should().Equal(
            "DROP VIEW public.v", "DROP TABLE public.t", "CREATE TABLE public.t (id integer) PARTITION BY RANGE (id)", "CREATE VIEW public.v AS SELECT id + 1 FROM t");
    }

    [Fact]
    public void What_stays_cannot_need_what_goes()
    {
        var plan = Plan("CREATE TABLE t (id int) PARTITION BY RANGE (id)", "CREATE TABLE t (id int); CREATE VIEW v AS SELECT id FROM t; CREATE VIEW w AS SELECT id FROM v");

        plan.HasErrors.Should().BeTrue();
        ProductAssemblies.Render(plan.Diagnostics).Should().Contain(
            "pgdt: error PGDT4003: The table public.t has to be dropped or changed, but the view public.v needs it, and this deployment does not manage public.v.");
    }

    [Fact]
    public void Foreign_keys_go_first_and_come_last()
    {
        const string Tables = "CREATE TABLE a (id int, b int, CONSTRAINT ab FOREIGN KEY (b) REFERENCES b); CREATE TABLE b (id int, a int, CONSTRAINT ba FOREIGN KEY (a) REFERENCES a)";

        var plan = Plan(Tables, "");
        Elements(plan).Should().Equal("public.a", "public.b", "public.a.ab", "public.b.ba");
        plan.HasErrors.Should().BeFalse();
        Elements(Plan("", Tables, WithDrops)).Should().Equal("public.b.ba", "public.a.ab", "public.b", "public.a");

        // The type of a column with a foreign key changes: the key goes, and comes back.
        Sql(Plan(Tables.Replace("b int", "b bigint", StringComparison.Ordinal), Tables)).Should().Equal(
            "ALTER TABLE public.a DROP CONSTRAINT ab", "ALTER TABLE public.a ALTER COLUMN b TYPE bigint", "ALTER TABLE public.a ADD CONSTRAINT ab FOREIGN KEY (b) REFERENCES public.b");
    }

    [Fact]
    public void A_cycle_that_nothing_breaks_is_an_error_with_its_members()
    {
        // The compiler refuses it, so it can only come from elsewhere.
        var model = ToyProject.Compile("CREATE VIEW c AS SELECT 1; CREATE VIEW b AS SELECT 1 FROM c; CREATE VIEW a AS SELECT 1 FROM b; CREATE VIEW d AS SELECT 1 FROM a");
        var source = Model.Create(model.Elements, [.. model.Dependencies.Dependencies, new Dependency(model.Elements[2].Id, model.Elements[0].Id)]);

        var plan = DeploymentPlanner.Plan(ToyProject.Kinds, ModelComparer.Compare(ToyProject.Kinds, source, Model.Empty), 18);

        plan.HasErrors.Should().BeTrue();
        ProductAssemblies.Render(plan.Diagnostics).Should().Be(
            "pgdt: error PGDT4004: PGDT finds no order for these objects, because each one needs the next: public.a, public.b, public.c.\n");
    }

    [Fact]
    public void A_name_is_free_before_something_else_takes_it()
    {
        Sql(Plan("CREATE VIEW x AS SELECT 1", "CREATE TABLE x (id int)", WithDrops)).Should().Equal("DROP TABLE public.x", "CREATE VIEW public.x AS SELECT 1");

        var plan = Plan("CREATE VIEW x AS SELECT 1", "CREATE TABLE x (id int)");
        plan.HasErrors.Should().BeTrue();
        ProductAssemblies.Render(plan.Diagnostics).Should().StartWith("pgdt: error PGDT4005: The name public.x is not free in the target. In the source: view. In the target: table.");
    }

    [Fact]
    public void A_renamed_object_can_be_created_again()
    {
        var context = Compare("CREATE TABLE t (id int) PARTITION BY RANGE (id); CREATE VIEW new AS SELECT id FROM t", "CREATE TABLE t (id int); CREATE VIEW old AS SELECT id FROM t", OptionSet.Default,
            (new ElementId(ToyViewKind.KindId, new("public", "old")), new ElementId(ToyViewKind.KindId, new("public", "new"))));

        var plan = DeploymentPlanner.Plan(ToyProject.Kinds, context, 18);

        Sql(plan).Should().Equal(
            "ALTER VIEW public.old RENAME TO new", "DROP VIEW public.new", "DROP TABLE public.t", "CREATE TABLE public.t (id integer) PARTITION BY RANGE (id)", "CREATE VIEW public.new AS SELECT id FROM t");
        plan.HasErrors.Should().BeFalse();
    }

    [Fact]
    public void A_renamed_object_leaves_its_name_to_another_one()
    {
        var comparison = Compare("CREATE TABLE z (id int); CREATE TABLE a (x int)", "CREATE TABLE a (id int); CREATE TABLE b (x int)", OptionSet.Default,
            (new ElementId(ToyTableKind.KindId, new("public", "a")), new ElementId(ToyTableKind.KindId, new("public", "z"))),
            (new ElementId(ToyTableKind.KindId, new("public", "b")), new ElementId(ToyTableKind.KindId, new("public", "a"))));

        Sql(DeploymentPlanner.Plan(ToyProject.Kinds, comparison, 18)).Should().Equal("ALTER TABLE public.a RENAME TO z", "ALTER TABLE public.b RENAME TO a");
    }

    [Fact]
    public void The_user_chooses_what_to_do_about_what_nobody_can_compare()
    {
        const string Source = "CREATE TABLE a (x text DEFAULT 'n')";
        const string Target = "CREATE TABLE a (x text DEFAULT 'n'::text)";

        Codes(UnverifiableAction.Warn).Should().Equal("PGDT5001 Warning");
        Codes(UnverifiableAction.Ignore).Should().BeEmpty();
        Codes(UnverifiableAction.Fail).Should().Equal("PGDT4006 Error");

        IEnumerable<string> Codes(UnverifiableAction action) =>
            Plan(Source, Target, OptionSet.Default.With(DeploymentOptions.OnUnverifiable, action)).Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Severity}");
    }

    [Fact]
    public void An_older_server_is_a_warning() =>
        ProductAssemblies.Render(DeploymentPlanner.Plan(ToyProject.Kinds, Compare("", "", OptionSet.Default), 16, 18).Diagnostics).Should().Be(
            "pgdt: warning PGDT4007: The source is for PostgreSQL 18, and the target is PostgreSQL 16. Some statements can fail.\n");

    private static DeploymentPlan Plan(string source, string target, OptionSet? options = null) =>
        DeploymentPlanner.Plan(ToyProject.Kinds, Compare(source, target, options ?? OptionSet.Default), 18);

    private static ModelComparison Compare(string source, string target, OptionSet options, params (ElementId From, ElementId To)[] renames) =>
        ModelComparer.Compare(ToyProject.Kinds, ToyProject.Compile(source), ToyProject.Compile(target), options, Renames.Log(renames));

    private static IEnumerable<string> Sql(DeploymentPlan plan) => plan.Operations.Select(operation => operation.Sql.Replace("\"", "", StringComparison.Ordinal));

    private static IEnumerable<string> Elements(DeploymentPlan plan) => plan.Operations.Select(operation => operation.Element.Name.ToString());
}
