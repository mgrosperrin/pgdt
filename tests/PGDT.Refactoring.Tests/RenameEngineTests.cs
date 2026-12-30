using PGDT.Compilation;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements;
using PGDT.Text;

namespace PGDT.Refactoring.Tests;

public class RenameEngineTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>One file for each script. What must change is between « and », followed by the new text and ».</summary>
    private static RenameResult Check(string from, string to, params string[] files)
    {
        var project = Create(files.Select(Before));
        var result = RenameEngine.Rename(ElementKinds.All, project, ElementId.Parse(from), ElementId.Parse(to), cancellationToken: Token);

        ProductAssemblies.Render(result.Diagnostics.RemoveAll(diagnostic => diagnostic.Descriptor == RenameEngine.ToReview)).Should().BeEmpty();
        var after = files.Select((file, index) => result.Apply(NameOf(index), Before(file))).ToList();
        after.Should().Equal(files.Select(After));
        ProductAssemblies.Render([.. Create(after).GetResult(Token).Diagnostics.Where(diagnostic => diagnostic.Severity == Core.Diagnostics.DiagnosticSeverity.Error)]).Should().BeEmpty();
        return result;

        static string Before(string file) => string.Concat(file.Split('«', '»').Select((part, index) => index % 3 == 2 ? "" : part));
        static string After(string file) => string.Concat(file.Split('«', '»').Select((part, index) => index % 3 == 1 ? "" : part));
    }

    private static string NameOf(int index) => $"{(char)('a' + index)}.sql";

    private static ProjectCompilation Create(IEnumerable<string> files) => ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { SearchPath = ["public"] })
        .WithAddedFiles(files.Select((file, index) => KeyValuePair.Create(NameOf(index), SourceText.From(file))));

    [Fact, UnitTest]
    public void The_types_of_variables_follow_and_the_rest_of_a_body_is_shown()
    {
        const string Table = "CREATE SCHEMA app; CREATE TABLE app.«t»u» (id int, a text);";
        const string Body = """
            CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
            DECLARE r app.«t»u»; w app . «t»u»%ROWTYPE; x app.«t»u».a%TYPE; n int; s app.«t»u»[];
            BEGIN SELECT * INTO r FROM app.t; RETURN r.id; END
            $$;
            """;

        Reviews(Check("table:app.t", "table:app.u", Table, Body)).Should().Equal("b.sql(3,32)");
        Reviews(Check("column:app.t.a", "column:app.t.b", "CREATE SCHEMA app; CREATE TABLE app.t (id int, «a»b» text);", """
            CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS 'DECLARE r app.t; x app.t.«a»b»%TYPE; BEGIN x := r.a; RETURN 1; END';
            """)).Should().Equal("b.sql(1,104)");
        Check("schema:app", "schema:new", "CREATE SCHEMA «app»new»; CREATE TYPE «app»new».e AS ENUM ('x');",
            "CREATE FUNCTION public.f() RETURNS int LANGUAGE plpgsql AS 'DECLARE r «app»new».e := ''x''; BEGIN RETURN 1; END';");
    }

    // An empty path is what the documentation of PostgreSQL advises for SECURITY DEFINER.
    [Fact, UnitTest]
    public void The_search_path_of_a_function_follows_and_can_be_empty() => Check(
        "schema:app", "schema:new", "CREATE SCHEMA «app»new»; CREATE TABLE «app»new».t (id int);",
        "CREATE FUNCTION public.f() RETURNS int LANGUAGE sql SET search_path = '' AS 'SELECT id FROM «app»new».t';",
        "CREATE FUNCTION public.g() RETURNS int LANGUAGE plpgsql SET search_path = '', pg_temp AS 'BEGIN RETURN 1; END';");

    [Fact, UnitTest]
    public void The_column_of_a_view_follows_the_function_that_gives_its_name()
    {
        var result = Check("function:public.f(integer)", "function:public.g(integer)", "CREATE FUNCTION «f»g»(k int) RETURNS int LANGUAGE sql RETURN $1;",
            "CREATE VIEW v AS SELECT «f»g»(1);", "CREATE VIEW w AS SELECT v.«f»g» FROM v;");
        result.Renames.Select(rename => $"{rename.From} > {rename.To.Name}").Should().Equal("function:public.f(integer) > public.g", "column:public.v.f > public.v.g", "column:public.w.f > public.w.g");
    }

    [Fact, UnitTest]
    public void The_columns_of_new_and_old_are_shown()
    {
        const string Functions = """
            CREATE FUNCTION f() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN new.a := OLD . "a"; RETURN new; END';
            CREATE FUNCTION g() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN new.a := 1; RETURN new; END';
            """;
        var result = Check(
            "column:public.t.a", "column:public.t.b", "CREATE TABLE t (id int, «a»b» int); CREATE TABLE other (a int);", Functions,
            "CREATE TRIGGER x BEFORE UPDATE ON t FOR EACH ROW EXECUTE FUNCTION f(); CREATE TRIGGER y BEFORE UPDATE ON other FOR EACH ROW EXECUTE FUNCTION g();");

        // Only for the function that a trigger of the table calls.
        Reviews(result).Should().Equal("b.sql(1,68)", "b.sql(1,80)");
    }

    [Fact, UnitTest]
    public void The_conditions_of_a_policy_follow()
    {
        const string Types = "CREATE TYPE «mood»state» AS ENUM ('fine', 'bad');";
        Check("enum-value:public.mood.fine", "enum-value:public.mood.good", "CREATE TYPE mood AS ENUM («'fine'»'good'», 'bad'); CREATE TABLE t (id int, mood mood, x text); ALTER TABLE t ENABLE ROW LEVEL SECURITY;",
            "CREATE POLICY p ON t USING (t.mood = «'fine'»'good'» AND x <> 'fine' AND id IN (SELECT id FROM t u WHERE u.mood = «'fine'»'good'»));");
        Check("enum:public.mood", "enum:public.state", Types, "CREATE TABLE t (id int, mood «mood»state»); ALTER TABLE t ENABLE ROW LEVEL SECURITY; CREATE POLICY p ON t USING (mood = 'fine'::«mood»state»);");
        Check("column:public.t.id", "column:public.t.key", "CREATE TABLE t («id»key» int); CREATE TABLE u (id int); ALTER TABLE t ENABLE ROW LEVEL SECURITY; GRANT SELECT («id»key») ON t TO PUBLIC;",
            "CREATE POLICY p ON t USING («id»key» > 0 AND t.«id»key» IN (SELECT id FROM u WHERE u.id = t.«id»key»));");
        Check("table:public.t", "table:public.v", "CREATE TABLE «t»v» (id int); CREATE TABLE u (id int); ALTER TABLE «t»v» ENABLE ROW LEVEL SECURITY; GRANT SELECT ON «t»v» TO PUBLIC;",
            "CREATE POLICY p ON «t»v» USING (EXISTS (SELECT FROM u WHERE u.id = «t»v».id)); COMMENT ON POLICY p ON «t»v» IS 'x';");
        Check("policy:public.t.p", "policy:public.t.q", "CREATE TABLE t (id int); ALTER TABLE t ENABLE ROW LEVEL SECURITY; CREATE POLICY «p»q» ON t USING (id > 0); COMMENT ON POLICY «p»q» ON t IS 'x';");
    }

    [Fact, UnitTest]
    public void The_functions_of_an_aggregate_follow()
    {
        const string Aggregate = "CREATE AGGREGATE total(int) (sfunc = «sf»add», stype = int, finalfunc = public.done);";
        Check("function:public.sf(integer, integer)", "function:public.add(integer, integer)", "CREATE FUNCTION «sf»add»(int, int) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE FUNCTION done(int) RETURNS int LANGUAGE sql AS 'SELECT 1';", Aggregate);
        Check("function:public.done(integer)", "function:public.end_of(integer)", "CREATE FUNCTION sf(int, int) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE FUNCTION «done»end_of»(int) RETURNS int LANGUAGE sql AS 'SELECT 1';",
            "CREATE AGGREGATE total(int) (sfunc = sf, stype = int, finalfunc = public.«done»end_of»);");
    }

    private static IEnumerable<string> Reviews(RenameResult result) => result.Diagnostics.Select(diagnostic => diagnostic.Location!.ToString());

    [Fact, UnitTest]
    public void A_table_has_another_name_everywhere()
    {
        var result = Check(
            "table:app.order", "table:app.purchase",
            """
            CREATE SCHEMA app;
            -- The order table.
            CREATE TABLE app.«"order"»purchase» (id serial PRIMARY KEY, "order" int, CHECK (id > 0), CONSTRAINT o CHECK ("order" > 1));
            COMMENT ON TABLE app.«"order"»purchase» IS 'order';
            COMMENT ON COLUMN app.«"order"»purchase»."order" IS 'The order';
            """,
            """
            CREATE TABLE app.line (id int PRIMARY KEY, "order" int REFERENCES app.«"order"»purchase» (id), o app.«"order"»purchase», n int DEFAULT nextval(«'app.order_id_seq'»'app.purchase_id_seq'»));
            CREATE INDEX i ON app.«"order"»purchase» ("order");
            CREATE INDEX ON app.«"order"»purchase» (("order" + 1));
            """,
            """
            CREATE TABLE "order" (id int PRIMARY KEY, x int REFERENCES "order" (id));
            """);

        result.Renames.Select(rename => $"{rename.From} > {rename.To}").Should().BeEquivalentTo(
            "table:app.order > table:app.purchase",
            "constraint:app.purchase.order_pkey > constraint:app.purchase.purchase_pkey",
            "constraint:app.purchase.order_id_check > constraint:app.purchase.purchase_id_check",
            "index:app.purchase.order_expr_idx > index:app.purchase.purchase_expr_idx",
            "sequence:app.order_id_seq > sequence:app.purchase_id_seq");
    }

    [Fact, UnitTest]
    public void A_column_has_another_name_where_it_is_the_one() => Check(
        "column:public.a.id", "column:public.a.key",
        """
        CREATE TABLE a («id»key» int, other int, CONSTRAINT pk PRIMARY KEY («id»key»), CONSTRAINT u UNIQUE (other, «id»key»), CONSTRAINT c CHECK («id»key» > 0 AND other < «a.id»a.key» * «id»key»));
        """.Replace("«a.id»a.key»", "a.«id»key»", StringComparison.Ordinal),
        """
        CREATE TABLE b (id int, CONSTRAINT pk_b PRIMARY KEY (id), a int, CONSTRAINT f FOREIGN KEY (id) REFERENCES a («id»key»), CONSTRAINT c CHECK (id > 0));
        COMMENT ON COLUMN a.«id»key» IS 'x';
        COMMENT ON COLUMN b.id IS 'y';
        CREATE INDEX i ON a («id»key», (other + «id»key») DESC) WHERE «id»key» > 1;
        """);

    [Fact, UnitTest]
    public void A_name_that_is_a_keyword_is_found() => Check(
        "column:public.t.name", "column:public.t.select",
        """CREATE TABLE t («name»"select"» text, type name, CONSTRAINT c CHECK («name»"select"» <> 'name' AND type IS NOT NULL));""");

    [Fact, UnitTest]
    public void A_table_goes_to_another_schema()
    {
        var result = Check(
            "table:public.t", "table:app.t",
            "CREATE SCHEMA app; CREATE TABLE «»app.»t (id serial, CONSTRAINT p PRIMARY KEY (id), CHECK (t.id > 0));",
            "CREATE TABLE u (id int REFERENCES «»app.»t, i int REFERENCES «public»app».t (id)); COMMENT ON TABLE «»app.»t IS 't'; CREATE INDEX i ON «»app.»t (id);");

        result.Renames.Should().ContainSingle();
    }

    [Fact, UnitTest]
    public void A_schema_has_another_name() => Check(
        "schema:app", "schema:shop",
        """
        CREATE SCHEMA «app»shop»;
        CREATE TYPE «app»shop».e AS ENUM ('app');
        CREATE TABLE «app»shop».t (app «app»shop».e DEFAULT 'app'::«app»shop».e, CONSTRAINT app CHECK (app <> 'app'));
        """,
        "CREATE SEQUENCE «app»shop».s; CREATE TABLE app (n int DEFAULT nextval(«'app.s'»'shop.s'»), app int);");

    [Fact, UnitTest]
    public void Types_and_their_parts_have_other_names()
    {
        string[] files = ["CREATE TYPE «pair»couple» AS (a int, b text); CREATE DOMAIN d AS «pair»couple»[]; CREATE TABLE t (pair «pair»couple» DEFAULT ROW(1, 'pair')::«pair»couple», d d);"];
        Check("composite-type:public.pair", "composite-type:public.couple", files);
        Check("attribute:public.pair.a", "attribute:public.pair.c", "CREATE TYPE pair AS («a»c» int, b text); CREATE TABLE t (a pair, CONSTRAINT k CHECK ((a).«a»c» > 0 AND (a).b <> 'a'));");
        Check("enum-value:public.e.new", "enum-value:public.e.\"it's\"", "CREATE TYPE e AS ENUM («'new'»'it''s'», 'old'); CREATE TABLE t (new text DEFAULT 'new', e e DEFAULT «'new'»'it''s'», CONSTRAINT c CHECK (e <> «'new'»'it''s'» OR new = 'new')); COMMENT ON TYPE e IS 'new';");
    }

    [Fact, UnitTest]
    public void What_nothing_can_check_is_listed()
    {
        var project = Create(["CREATE TABLE a (id int); -- See A.\nCOMMENT ON TABLE a IS 'about a, not ab';"]);

        var result = RenameEngine.Rename(
            ElementKinds.All, project, ElementId.Parse("table:public.a"), ElementId.Parse("table:public.b"), [KeyValuePair.Create("post.sql", SourceText.From("INSERT INTO a\nSELECT 1 FROM a;"))], Token);

        result.Edits.Should().HaveCount(2);
        result.Diagnostics.Select(diagnostic => diagnostic.Location!.ToString()).Should().Equal("a.sql(1,33)", "a.sql(2,30)", "post.sql(1,13)", "post.sql(2,15)");
    }

    [Fact, UnitTest]
    public void The_values_of_an_enumeration_are_changed_or_listed()
    {
        Check("enum-value:public.e.new", "enum-value:public.e.open", "CREATE TYPE e AS ENUM («'new'»'open'», 'old'); CREATE TABLE t (e e, CONSTRAINT c CHECK (e = ANY (ARRAY[«'new'»'open'», 'old']::e[])));");
        var project = Create([
            """
            CREATE TYPE e AS ENUM ('new', 'old'); -- a new e
            CREATE TABLE t (
              a e DEFAULT 'new', -- new by default
              b text DEFAULT 'new',
              c text DEFAULT 'a new one');
            CREATE TABLE u (a text DEFAULT 'new', b text DEFAULT 'a new one');
            """,
        ]);

        var result = RenameEngine.Rename(ElementKinds.All, project, ElementId.Parse("enum-value:public.e.new"), ElementId.Parse("enum-value:public.e.open"), cancellationToken: Token);

        result.Edits.Should().HaveCount(2);
        result.Diagnostics.Select(diagnostic => diagnostic.Location!.ToString()).Should().Equal("a.sql(1,44)", "a.sql(3,25)", "a.sql(4,19)", "a.sql(5,21)", "a.sql(6,33)");
    }

    [Theory, UnitTest]
    [InlineData("table:public.x", "table:public.y", "The project does not have it.")]
    [InlineData("table:public.t", "table:public.u", "The project already has public.u.")]
    [InlineData("table:public.t", "table:public.i", "The project already has public.i.")]
    [InlineData("constraint:public.t.t_pkey", "constraint:public.t.p", "No script gives it a name")]
    [InlineData("sequence:public.t_id_seq", "sequence:public.s", "No script gives it a name")]
    [InlineData("index:public.u.i", "index:app.u.i", "PostgreSQL cannot move it alone")]
    [InlineData("table:public.u", "table:other.u", "The project has no schema other. Create it first.")]
    [InlineData("column:public.u.id", "column:public.u.a_name_that_has_more_characters_than_the_sixty_three_that_postgres_keeps", "has 72 bytes")]
    [InlineData("schema:public", "schema:x", "The project looks for names in the schema public.")]
    public void What_is_not_possible_is_explained(string from, string to, string reason)
    {
        var project = Create(["CREATE SCHEMA app; CREATE TABLE t (id serial PRIMARY KEY); CREATE TABLE u (id int); CREATE INDEX i ON u (id);"]);

        var result = RenameEngine.Rename(ElementKinds.All, project, ElementId.Parse(from), ElementId.Parse(to), cancellationToken: Token);

        result.HasErrors.Should().BeTrue();
        ProductAssemblies.Render(result.Diagnostics).Should().Contain(reason);
    }

    [Fact, UnitTest]
    public void A_project_with_errors_is_left_alone() =>
        ProductAssemblies.Render(RenameEngine.Rename(ElementKinds.All, Create(["CREATE TABLE t (id nothing);"]), ElementId.Parse("table:public.t"), ElementId.Parse("table:public.u"), cancellationToken: Token).Diagnostics)
            .Should().Contain("The project has errors.");
}
