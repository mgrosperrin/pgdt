using System.Text.RegularExpressions;
using PGDT.Core.Modeling;
using PGDT.Elements;
using PGDT.Refactoring;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>Each kind of element, renamed in the scripts by the engine and then in a database with rows.</summary>
[IntegrationTest]
public class RenameTests(PostgresFixture postgres)
{
    private const string Script = """
        CREATE SCHEMA app;
        CREATE SCHEMA other;
        CREATE TYPE app.mood AS ENUM ('sad', 'fine');
        CREATE TYPE app.pair AS (a int, b app.mood);
        CREATE DOMAIN app.positive AS int DEFAULT 1 CONSTRAINT above CHECK (VALUE > 0);
        CREATE TYPE app.span AS RANGE (SUBTYPE = int);
        CREATE SEQUENCE app.numbers;
        CREATE TABLE app.parent (
            id serial PRIMARY KEY,
            code text UNIQUE,
            mood app.mood DEFAULT 'sad' NOT NULL,
            pair app.pair DEFAULT ROW(1, 'fine'::app.mood)::app.pair,
            CHECK (mood <> 'fine' OR (pair).a > 0),
            CHECK (code <> 'fine')
        );
        CREATE TABLE app.child (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            parent int REFERENCES app.parent,
            n int DEFAULT nextval('app.numbers'),
            span app.span DEFAULT app.span(1, 5),
            spans app.span_multirange,
            positive app.positive,
            whole app.parent,
            total int GENERATED ALWAYS AS (n + 1) STORED,
            CONSTRAINT inside CHECK (span <@ app.span(0, 100) AND n > 0),
            CONSTRAINT apart EXCLUDE USING gist (span WITH &&) WHERE (n > 100)
        );
        CREATE INDEX by_n ON app.child (n, (n + parent)) WHERE n > 1;
        CREATE INDEX ON app.child (parent);
        COMMENT ON TABLE app.child IS 'The child of app.parent';
        COMMENT ON COLUMN app.child.n IS 'n';
        COMMENT ON CONSTRAINT inside ON app.child IS 'c';
        COMMENT ON INDEX app.by_n IS 'i';
        COMMENT ON TYPE app.mood IS 'mood';
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static IEnumerable<TheoryDataRow<string, string, int>> All() =>
        from rename in ((string From, string To)[])
        [
            ("schema:app", "schema:new"),
            ("table:app.parent", "table:app.new"),
            ("table:app.parent", "table:other.parent"),
            ("table:app.child", "table:other.child"),
            ("column:app.parent.id", "column:app.parent.key"),
            ("column:app.parent.pair", "column:app.parent.select"),
            ("column:app.child.n", "column:app.child.\"New n\""),
            ("column:app.child.span", "column:app.child.new"),
            ("constraint:app.child.inside", "constraint:app.child.new"),
            ("constraint:app.child.apart", "constraint:app.child.new"),
            ("index:app.child.by_n", "index:app.child.new"),
            ("sequence:app.numbers", "sequence:app.new"),
            ("sequence:app.numbers", "sequence:other.numbers"),
            ("enum:app.mood", "enum:app.new"),
            ("enum:app.mood", "enum:other.mood"),
            ("enum-value:app.mood.fine", "enum-value:app.mood.new"),
            ("composite-type:app.pair", "composite-type:app.new"),
            ("composite-type:app.pair", "composite-type:other.pair"),
            ("attribute:app.pair.a", "attribute:app.pair.new"),
            ("domain:app.positive", "domain:app.new"),
            ("domain:app.positive", "domain:other.positive"),
            ("domain-constraint:app.positive.above", "domain-constraint:app.positive.new"),
            ("range-type:app.span", "range-type:app.new"),
            ("range-type:app.span", "range-type:other.span"),
        ]
        from version in PostgresVersions.Selected
        select new TheoryDataRow<string, string, int>(rename.From, rename.To, version);

    [Theory]
    [MemberData(nameof(All))]
    public async Task The_rows_stay(string from, string to, int version)
    {
        var before = Case(Script);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await ConvergenceHarness.PublishAsync(ConvergenceHarness.Compile(before, version).Model, database);
        await database.ExecuteAsync("""
            INSERT INTO app.parent (code) VALUES ('a'), ('b');
            INSERT INTO app.child (parent, spans, positive, whole) SELECT id, '{[1,2)}', id, parent FROM app.parent;
            """, Token);
        var rows = await ReadRowsAsync();
        rows.Should().Contain("fine");

        var rename = RenameEngine.Rename(ElementKinds.All, ConvergenceHarness.Create(before, version), ElementId.Parse(from), ElementId.Parse(to), cancellationToken: Token);
        rename.HasErrors.Should().BeFalse(ProductAssemblies.Render(rename.Diagnostics));
        var after = ConvergenceHarness.Compile(Case(rename.Apply("a.sql", Script)), version).Model;
        var log = Renames.Log(rename.Renames);
        var script = await ConvergenceHarness.PublishAsync(after, database, refactorlog: log);

        var steps = Regex.Split(script, "^-- pgdt: step ", RegexOptions.Multiline).Skip(1).ToList();
        steps.Should().NotBeEmpty().And.AllSatisfy(step => step.Should().MatchRegex("RENAME|SET SCHEMA"), "{0}", script);
        (await ReadRowsAsync()).Should().Be(from.StartsWith("enum-value", StringComparison.Ordinal) ? rows.Replace("fine", "new", StringComparison.Ordinal) : rows);
        (await ConvergenceHarness.CompareAsync(after, database)).Differences.Should().BeEmpty("{0}", script);
        (await ConvergenceHarness.PublishAsync(after, database, refactorlog: log)).Should().EndWith("-- Steps: 0\n", "the log does nothing the second time");

        static ConvergenceCase Case(string script) => new("rename", [KeyValuePair.Create("a.sql", SourceText.From(script))]);

        // Two rows for each table, in the order in which the tables were made.
        Task<string> ReadRowsAsync() => database.ScalarAsync<string>("""
            SELECT string_agg(query_to_xml('SELECT t::text AS row FROM ' || oid::regclass || ' t ORDER BY 1', true, true, '')::text, '; ' ORDER BY oid)
            FROM pg_class WHERE relkind = 'r' AND oid >= 16384
            """, Token)!;
    }
}
