using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Options;
using PGDT.Elements;
using PGDT.Elements.Security;
using PGDT.Import;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>A project that takes the differences of another structure says the same as it.</summary>
public class UpdateTests
{
    [Theory, UnitTest]
    [MemberData(nameof(ConvergenceCase.AllMutations), MemberType = typeof(ConvergenceCase))]
    public void A_project_takes_any_change(string name, int version)
    {
        var (before, after) = ConvergenceCase.ReadMutation(name);

        Update(before, after, version, isStepByStep: false);
        Update(after, before, version, isStepByStep: false);
    }

    [Theory, UnitTest]
    [MemberData(nameof(ConvergenceCase.AllMutations), MemberType = typeof(ConvergenceCase))]
    public void A_project_takes_one_difference_at_a_time(string name, int version)
    {
        var (before, after) = ConvergenceCase.ReadMutation(name);

        Update(before, after, version, isStepByStep: true);
    }

    [Fact, UnitTest]
    public void What_people_wrote_stays() => Update(
        """
        -- The heart of the shop.
        create table t (   -- not as PGDT writes it
            id int primary key
        );

        -- For the support team.
        comment on table t is 'old';

        -- Goes away.
        create table gone (id int);

        /* Counts. */ create view v as select 1 as one   ; -- same line
        create view w as select 2 as two
        """,
        """
        create table t (id int primary key);
        comment on table t is 'new';
        create view v as select 1 as one;
        create view w as select 2 as two;
        comment on view w is 'more';
        """).Should().Be("""
        -- The heart of the shop.
        create table t (   -- not as PGDT writes it
            id int primary key
        );

        -- For the support team.
        COMMENT ON TABLE public.t IS 'new';

        -- Goes away.

        /* Counts. */ create view v as select 1 as one   ; -- same line
        create view w as select 2 as two;

        COMMENT ON VIEW public.w IS 'more';
        """);

    [Fact, UnitTest]
    public void The_lines_of_a_file_end_as_before() => Update("create table t (id int);\r\n\r\ncreate table u (id int);\r\n", "create table t (id bigint); create table u (id int);")
        .Should().Be("CREATE TABLE public.t (\r\n    id bigint\r\n);\r\n\r\ncreate table u (id int);\r\n");

    [Fact, UnitTest]
    public void A_value_keeps_its_line_breaks_in_any_file()
    {
        const string To = "create table t (id int); comment on table t is E'a\\nb\\r\\nc\\\\d'; create function f() returns int language plpgsql as 'begin\n  return 1;\nend';";

        const string From = "create table t (id int);\ncreate function f() returns int language plpgsql as 'begin return 0; end';\n";
        Update(From.Replace("\n", "\r\n", StringComparison.Ordinal), To).Should().Contain(@"IS E'a\nb\r\nc\\d';").And.Contain("begin\r\n  return 1;\r\nend").And.NotMatchRegex("[^\r]\n");
        Update(From, To).Should().Contain(@"IS E'a\nb\r\nc\\d';").And.NotContain("\r");
    }

    [Fact, UnitTest]
    public void A_file_that_is_not_in_the_project_stays()
    {
        var project = new ConvergenceCase("", [KeyValuePair.Create("Tables/public.a.sql", SourceText.From("create table a (id int);\n"))]);

        Run(project, Case("create table a (id int); create table taken (id int);"), PostgresVersions.Supported[^1], isStepByStep: false)
            .Files.Select(file => $"{file.Kind} {file.Path}").Should().Equal("Create Tables/public.taken-2.sql");
    }

    [Fact, UnitTest]
    public void A_table_keeps_the_statements_of_its_parts() => Update(
        """
        create table t (id int, a int);
        create index t_id on t (id);
        -- Who can see what.
        create policy mine on t using (a = 1);
        grant select on t to public;
        """,
        """
        create table t (id int, a int, b int);
        create index t_id on t (id);
        create index t_b on t (b);
        create policy mine on t using (a = 1);
        grant select on t to public;
        """).Should().Be("""
        CREATE TABLE public.t (
            id integer,
            a integer,
            b integer
        );
        create index t_id on t (id);
        -- Who can see what.
        create policy mine on t using (a = 1);
        grant select on t to public;

        CREATE INDEX t_b ON public.t (b);
        """);

    [Fact, UnitTest]
    public void A_statement_about_several_objects_is_shared() => Update(
        "create table a (id int);\ncreate table b (id int);\ngrant select on a, b to public;\n",
        "create table b (id int); grant select on b to public;").Should().Be("create table b (id int);\nGRANT SELECT ON TABLE public.b TO PUBLIC;\n");

    [Fact, UnitTest]
    public void New_files_go_where_the_others_are_and_empty_ones_go_away()
    {
        var project = new ConvergenceCase("", [KeyValuePair.Create("Tables/public.a.sql", SourceText.From("create table a (id int);\n")), KeyValuePair.Create("Tables/public.b.sql", SourceText.From("create table b (id int);\n"))]);

        var update = Run(project, Case("create table a (id int); create table c (id int); create index on c (id); create index on a (id);"), PostgresVersions.Supported[^1], isStepByStep: false);

        update.Files.Select(file => $"{file.Kind} {file.Path}").Should().Equal("Alter Tables/public.a.sql", "Delete Tables/public.b.sql", "Create Tables/public.c.sql");
        update.Files[2].Text.Should().Be("CREATE TABLE public.c (\n    id integer\n);\n\nCREATE INDEX c_id_idx ON public.c (id);\n");
    }

    [Fact, UnitTest]
    public void New_objects_do_not_say_what_the_comparison_ignores()
    {
        const string From = "create table a (id int);", To = "create table a (id int, more int); create table b (id int); alter table b owner to app_owner; grant select on b to public;";

        Update(From, To).Should().Contain("OWNER").And.Contain("GRANT");
        Update(From, To, OptionSet.Default.With(PrivilegeFacet.IgnoreOwner, true).With(PrivilegeFacet.IgnorePrivileges, true)).Should().Contain("more").And.NotContain("OWNER").And.NotContain("GRANT");
    }

    private static ConvergenceCase Case(string sql) => new("", [KeyValuePair.Create("a.sql", SourceText.From(sql))]);

    /// <summary>The file after the change, with the new ones after it.</summary>
    private static string Update(string from, string to, OptionSet? options = null) =>
        string.Concat(Run(Case(from), Case(to), PostgresVersions.Supported[^1], isStepByStep: false, options).Files.OrderBy(file => file.Kind != FileUpdateKind.Alter).Select(file => file.Text));

    private static void Update(ConvergenceCase from, ConvergenceCase to, int version, bool isStepByStep) => Run(from, to, version, isStepByStep);

    private static ProjectUpdate Run(ConvergenceCase from, ConvergenceCase to, int version, bool isStepByStep, OptionSet? options = null)
    {
        var token = TestContext.Current.CancellationToken;
        var project = ConvergenceHarness.Create(from, version);
        var wanted = ConvergenceHarness.Create(to, version).GetResult(token).Model;
        ProjectUpdate update;
        var skipped = 0;
        do
        {
            var comparison = ModelComparer.Compare(ElementKinds.All, wanted, project.GetResult(token).Model);
            if (isStepByStep && comparison.Differences.Length <= skipped)
            {
                // Nothing is left, or what only makes sense together.
                isStepByStep = false;
            }

            var chosen = isStepByStep ? comparison.Differences[^(skipped + 1)] : null;
            var goal = isStepByStep ? new DifferenceSelection([chosen!.Id], []).Apply(ElementKinds.All, comparison, version).Comparison.Context.Source : wanted;
            update = ProjectUpdater.Update(project, goal, isDatabase: false, options ?? OptionSet.Default, version, path => path == "Tables/public.taken.sql", token);

            var text = string.Concat(project.Paths.Select(path => $"---- was {path}\n{project.GetText(path)}\n").Concat(update.Files.Select(file => $"---- {file.Kind} {file.Path}\n{file.Text}\n")));
            if (isStepByStep && (update.Files.IsEmpty || update.Project.GetResult(token).HasErrors))
            {
                // The project would be wrong between the two steps, so the tool refuses. Or the scripts already say it.
                skipped++;
                continue;
            }

            skipped = 0;
            ProductAssemblies.Render(update.Project.GetResult(token).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).Should().BeEmpty("{0}", text);
            update.Left.Where(item => !isStepByStep || (item.Difference.Id.Equals(chosen!.Difference.Id) && !SaysTheSame(item.Difference))).Select(item => Describe(item.Difference)).Should().BeEmpty("{0}", text);
            project = update.Project;
        }
        while (isStepByStep);

        return update;
    }

    /// <summary>A view differs with the types of what it calls, although its text is the same: PGDT0034 tells it.</summary>
    private static bool SaysTheSame(Difference difference) => difference.Children.IsEmpty && difference.Properties.All(item => $"{item.Source}" == $"{item.Target}");

    private static string Describe(Difference difference) =>
        $"{difference.Kind} {difference.Id} ({string.Join(", ", difference.Properties.Select(item => $"{item.Property.Name}: {item.Source} / {item.Target}").Concat(difference.Children.Select(Describe)))})";
}
