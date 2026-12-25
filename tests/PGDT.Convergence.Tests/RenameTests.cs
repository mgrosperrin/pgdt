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
        CREATE VIEW app.people AS SELECT * FROM app.parent WHERE mood = 'fine';
        CREATE VIEW app.pairs AS SELECT c.n AS number, parent.id, (parent.pair).a AS a, positive, nextval('app.numbers') AS next FROM app.child c JOIN app.parent ON c.parent = parent.id;
        CREATE VIEW app.same (first, second) AS SELECT people.id, app.people.code FROM app.people JOIN app.child ON people.id = child.id WHERE app.people.mood <> 'fine'::app.mood;
        CREATE MATERIALIZED VIEW app.stored AS SELECT id, count(*) AS total FROM app.pairs GROUP BY id;
        CREATE UNIQUE INDEX stored_id ON app.stored (id);
        CREATE VIEW app.last AS SELECT s.total, span FROM app.stored s, (SELECT span FROM app.child) x;
        CREATE TABLE app.log (id int NOT NULL, day date NOT NULL, mood app.mood DEFAULT 'fine', note text, CONSTRAINT log_key PRIMARY KEY (id, day), CONSTRAINT noted CHECK (note <> '' OR id > 0)) PARTITION BY RANGE (day);
        CREATE INDEX log_note ON app.log (note, (id + 1));
        CREATE TABLE app.log_old PARTITION OF app.log (note DEFAULT 'old', CONSTRAINT short CHECK (length(note) < 9)) FOR VALUES FROM (MINVALUE) TO ('2025-01-01') PARTITION BY LIST (id);
        CREATE TABLE app.log_old_all PARTITION OF app.log_old DEFAULT;
        CREATE INDEX log_all_day ON app.log_old_all (day);
        CREATE TABLE app.log_new PARTITION OF app.log FOR VALUES FROM ('2025-01-01') TO (MAXVALUE);
        CREATE TABLE app.moods (mood app.mood, n int) PARTITION BY LIST ((CASE WHEN n > 0 THEN mood END));
        CREATE TABLE app.moods_fine PARTITION OF app.moods FOR VALUES IN ('fine', NULL);
        CREATE TABLE app.base (a int, b text DEFAULT 'b', CONSTRAINT base_a CHECK (a > 0));
        CREATE TABLE app.derived (b text DEFAULT 'own', c int) INHERITS (app.base);
        CREATE VIEW app.logs AS SELECT o.day, l.id, d.a FROM app.log_old o JOIN app.log l USING (id), app.derived d;
        CREATE FUNCTION app.twice(value app.positive) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT value * 2';
        CREATE FUNCTION app.moods_of(wanted app.mood DEFAULT 'fine', OUT id int, OUT mood app.mood) RETURNS SETOF record LANGUAGE sql STABLE AS $$
            -- The rows of app.parent.
            SELECT parent.id, p.mood FROM app.parent AS p JOIN app.parent USING (id) WHERE p.mood = wanted OR p.mood = 'fine' AND app.twice(parent.id) > 2
        $$;
        CREATE FUNCTION app.short() RETURNS bigint LANGUAGE sql SET search_path TO app AS $$ SELECT count(*) + max(twice(n)) FROM child $$;
        CREATE FUNCTION app.read(p app.pair) RETURNS int LANGUAGE sql STABLE RETURN (SELECT p.a + app.twice(c.n) FROM app.child c LIMIT 1);
        CREATE PROCEDURE app.add_child(n int, mood app.mood[]) LANGUAGE sql BEGIN ATOMIC INSERT INTO app.child (n) VALUES (add_child.n + app.twice(1)); UPDATE app.parent SET mood = 'sad' WHERE parent.mood = ANY (add_child.mood); END;
        CREATE PROCEDURE app.keep(code text) LANGUAGE sql BEGIN ATOMIC
            INSERT INTO app.parent AS p (code, mood) VALUES (keep.code, 'fine') ON CONFLICT (code) DO UPDATE SET code = excluded.code, mood = excluded.mood WHERE p.code <> 'a' RETURNING code;
            DELETE FROM app.child USING app.parent WHERE child.parent = parent.id AND parent.code = keep.code;
        END;
        CREATE PROCEDURE app.keep_all() LANGUAGE sql AS 'INSERT INTO app.parent (code) SELECT code FROM app.people; UPDATE app.parent SET code = ''b'' WHERE code IS NULL';
        CREATE FUNCTION app.log_it() RETURNS int LANGUAGE plpgsql AS 'DECLARE m int; BEGIN RETURN m; END';
        CREATE TABLE app.calls (a int DEFAULT app.twice(2), CONSTRAINT called CHECK (app.twice(a) > 0));
        CREATE VIEW app.called AS SELECT m.id, app.twice(m.id) AS t FROM app.moods_of('sad') m;
        CREATE FUNCTION app.touched() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN new; END';
        CREATE TRIGGER touch BEFORE UPDATE OF mood, code ON app.parent FOR EACH ROW
            WHEN (OLD.mood IS DISTINCT FROM NEW.mood AND NEW.mood <> 'fine' AND (NEW.pair).a > 0 AND app.twice(new.id) > 0 OR old.* IS NULL)
            EXECUTE FUNCTION app.touched('parent', 'code');
        CREATE CONSTRAINT TRIGGER linked AFTER INSERT ON app.child FROM app.parent FOR EACH ROW WHEN (new."n" = 1) EXECUTE FUNCTION app.touched();
        CREATE TRIGGER of_people INSTEAD OF INSERT ON app.people FOR EACH ROW EXECUTE FUNCTION app.touched();
        CREATE TRIGGER of_log AFTER UPDATE OF note ON app.log FOR EACH ROW WHEN (new.day > old.day) EXECUTE FUNCTION app.touched();
        ALTER TABLE app.parent DISABLE TRIGGER touch;
        COMMENT ON TRIGGER touch ON app.parent IS 't';
        ALTER TABLE app.parent ENABLE ROW LEVEL SECURITY;
        CREATE POLICY "by code" ON app.parent TO app_reader USING (parent.code <> 'x' AND app.parent.mood = 'fine' AND id IN (SELECT c.parent FROM app.child c WHERE c.n > parent.id));
        CREATE POLICY by_row ON app.parent FOR INSERT WITH CHECK (parent IS NOT NULL AND app.twice(id) > (SELECT count(*) FROM app.log parent WHERE parent.note = app.parent.code));
        COMMENT ON POLICY by_row ON app.parent IS 'p';
        ALTER TABLE app.calls OWNER TO app_owner;
        GRANT SELECT, UPDATE (code) ON app.parent TO app_reader;
        ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA app GRANT SELECT ON TABLES TO app_reader;
        CREATE COLLATION app.sorted (LOCALE = 'C');
        COMMENT ON COLLATION app.sorted IS 'o';
        CREATE DOMAIN app.word AS text COLLATE app.sorted DEFAULT 'a' CHECK (VALUE < 'z' COLLATE app.sorted);
        CREATE TYPE app.words AS RANGE (SUBTYPE = text, COLLATION = app.sorted);
        CREATE TYPE app.entry AS (word text COLLATE app.sorted);
        CREATE TABLE app.dictionary (word text COLLATE app.sorted DEFAULT 'a', plain text, CONSTRAINT words CHECK (plain > 'a' COLLATE app.sorted)) PARTITION BY RANGE (plain COLLATE app.sorted);
        CREATE INDEX dictionary_plain ON app.dictionary (plain COLLATE app.sorted, (plain || 'x') COLLATE app.sorted);
        CREATE VIEW app.sorted_words AS SELECT word, plain COLLATE app.sorted AS plain FROM app.dictionary ORDER BY plain COLLATE app.sorted;
        CREATE FUNCTION app.first(a text) RETURNS boolean LANGUAGE sql AS 'SELECT a < ''b'' COLLATE app.sorted';
        CREATE FUNCTION app.second() RETURNS void LANGUAGE plpgsql AS 'DECLARE a text COLLATE app.sorted; BEGIN a := ''x''; END';
        CREATE FUNCTION app.keep_mood(state app.mood, value app.mood) RETURNS app.mood LANGUAGE sql IMMUTABLE AS 'SELECT $2';
        CREATE FUNCTION app.done(state app.mood) RETURNS app.mood LANGUAGE sql IMMUTABLE AS 'SELECT $1';
        CREATE FUNCTION app.done(state int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT $1';
        CREATE AGGREGATE app.last_mood(app.mood) (SFUNC = app.keep_mood, STYPE = app.mood, FINALFUNC = app.done);
        CREATE AGGREGATE app.last_mood(int) (SFUNC = int4pl, STYPE = int, FINALFUNC = app.done);
        COMMENT ON AGGREGATE app.last_mood(app.mood) IS 'a';
        GRANT EXECUTE ON FUNCTION app.last_mood(app.mood) TO app_reader;
        CREATE VIEW app.last_moods AS SELECT app.last_mood(mood ORDER BY id) AS mood, app.last_mood(id) AS id FROM app.parent;
        CREATE FUNCTION app.watch() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN END';
        CREATE STATISTICS app.by_code (mcv) ON id, code, (app.twice(id) + 1), (mood = 'fine') FROM app.parent;
        ALTER STATISTICS app.by_code SET STATISTICS 100;
        CREATE EVENT TRIGGER watch ON sql_drop EXECUTE FUNCTION app.watch();
        ALTER EVENT TRIGGER watch DISABLE;
        COMMENT ON EVENT TRIGGER watch IS 'e';
        COMMENT ON FUNCTION app.twice(app.positive) IS 'f';
        COMMENT ON PROCEDURE app.add_child IS 'p';
        COMMENT ON VIEW app.people IS 'v';
        COMMENT ON COLUMN app.people.code IS 'vc';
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
            ("column:app.parent.code", "column:app.parent.new"),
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
            ("collation:app.sorted", "collation:app.new"),
            ("collation:app.sorted", "collation:other.sorted"),
            ("aggregate:app.last_mood(app.mood)", "aggregate:app.new(app.mood)"),
            ("aggregate:app.last_mood(app.mood)", "aggregate:other.last_mood(app.mood)"),
            ("statistics:app.by_code", "statistics:app.new"),
            ("statistics:app.by_code", "statistics:other.by_code"),
            ("event-trigger:watch", "event-trigger:new"),
            ("function:app.watch()", "function:app.new()"),
            ("function:app.done(app.mood)", "function:app.new(app.mood)"),
            ("composite-type:app.pair", "composite-type:app.new"),
            ("composite-type:app.pair", "composite-type:other.pair"),
            ("attribute:app.pair.a", "attribute:app.pair.new"),
            ("domain:app.positive", "domain:app.new"),
            ("domain:app.positive", "domain:other.positive"),
            ("domain-constraint:app.positive.above", "domain-constraint:app.positive.new"),
            ("range-type:app.span", "range-type:app.new"),
            ("range-type:app.span", "range-type:other.span"),
            ("view:app.people", "view:app.new"),
            ("view:app.people", "view:other.people"),
            ("materialized-view:app.stored", "materialized-view:app.new"),
            ("materialized-view:app.stored", "materialized-view:other.stored"),
            ("index:app.stored.stored_id", "index:app.stored.new"),
            ("function:app.twice(app.positive)", "function:app.new(app.positive)"),
            ("function:app.twice(app.positive)", "function:other.twice(app.positive)"),
            ("function:app.moods_of(app.mood)", "function:app.\"New moods\"(app.mood)"),
            ("function:app.read(app.pair)", "function:other.read(app.pair)"),
            ("procedure:app.add_child(integer, app.mood[])", "procedure:app.new(integer, app.mood[])"),
            ("function:app.touched()", "function:app.new()"),
            ("function:app.touched()", "function:other.touched()"),
            ("trigger:app.parent.touch", "trigger:app.parent.\"New name\""),
            ("policy:app.parent.\"by code\"", "policy:app.parent.new"),
            ("trigger:app.child.linked", "trigger:app.child.new"),
            ("trigger:app.people.of_people", "trigger:app.people.new"),
            ("trigger:app.log.of_log", "trigger:app.log.new"),
            ("table:app.log", "table:app.new"),
            ("table:app.log", "table:other.log"),
            ("table:app.log_old", "table:app.new"),
            ("table:app.log_new", "table:other.log_new"),
            ("column:app.log.day", "column:app.log.new"),
            ("column:app.log.note", "column:app.log.\"New note\""),
            ("constraint:app.log.log_key", "constraint:app.log.new"),
            ("constraint:app.log.noted", "constraint:app.log.new"),
            ("constraint:app.log_old.short", "constraint:app.log_old.new"),
            ("index:app.log.log_note", "index:app.log.new"),
            ("index:app.log_old_all.log_all_day", "index:app.log_old_all.new"),
            ("column:app.moods.n", "column:app.moods.new"),
            ("table:app.base", "table:app.new"),
            ("column:app.base.a", "column:app.base.new"),
            ("column:app.base.b", "column:app.base.new"),
            ("column:app.derived.c", "column:app.derived.new"),
            ("constraint:app.base.base_a", "constraint:app.base.new"),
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
            INSERT INTO app.log (id, day) VALUES (1, '2024-01-01'), (2, '2026-01-01'); INSERT INTO app.derived (a) VALUES (1);
            """, Token);
        var rows = await ReadRowsAsync();
        rows.Should().Contain("fine");

        var rename = RenameEngine.Rename(ElementKinds.All, ConvergenceHarness.Create(before, version), ElementId.Parse(from), ElementId.Parse(to), cancellationToken: Token);
        rename.HasErrors.Should().BeFalse(ProductAssemblies.Render(rename.Diagnostics));
        var after = ConvergenceHarness.Compile(Case(rename.Apply("a.sql", Script)), version).Model;
        var log = Renames.Log(rename.Renames);
        var script = await ConvergenceHarness.PublishAsync(after, database, refactorlog: log);

        var steps = Regex.Split(script, "^-- pgdt: step ", RegexOptions.Multiline).Skip(1).ToList();

        // PostgreSQL does not change the text of a function.
        steps.Should().NotBeEmpty().And.AllSatisfy(step => step.Should().MatchRegex("RENAME|SET SCHEMA|CREATE OR REPLACE (FUNCTION|PROCEDURE)|ALTER FUNCTION .* SET \"search_path\""), "{0}", script);
        (await ReadRowsAsync()).Should().Be(from.StartsWith("enum-value", StringComparison.Ordinal) ? rows.Replace("fine", "new", StringComparison.Ordinal) : rows);
        (await ConvergenceHarness.CompareAsync(after, database)).Differences.Should().BeEmpty("{0}", script);
        (await ConvergenceHarness.PublishAsync(after, database, refactorlog: log)).Should().EndWith("-- Steps: 0\n", "the log does nothing the second time");

        // Two rows for each table, in the order in which the tables were made.
        Task<string> ReadRowsAsync() => database.ScalarAsync<string>("""
            SELECT string_agg(query_to_xml('SELECT t::text AS row FROM ' || oid::regclass || ' t ORDER BY 1', true, true, '')::text, '; ' ORDER BY oid)
            FROM pg_class WHERE relkind = 'r' AND oid >= 16384
            """, Token)!;
    }

    private static ConvergenceCase Case(string script) => new("rename", [KeyValuePair.Create("a.sql", SourceText.From(script))]);

    /// <summary>The scripts, the log, some rows, and what a query must then give.</summary>
    public static IEnumerable<TheoryDataRow<string, string, string, string, string, string, int>> Orders() =>
        from item in ((string, string, string, string, string, string)[])
        [
            // The log says nothing about the sequence, which goes on where it was.
            ("CREATE TABLE a (id serial PRIMARY KEY, n int);", "CREATE TABLE b (key serial PRIMARY KEY, n int);", "table:public.a > table:public.b; column:public.b.id > column:public.b.key",
                "INSERT INTO a (n) VALUES (1), (2)", "INSERT INTO b (n) VALUES (3) RETURNING key", "3"),

            // Two columns, then two tables, had the same name, one after the other. The rows are those of the first.
            ("CREATE TABLE t (a int);", "CREATE TABLE t (z int, c int);", "column:public.t.a > column:public.t.z; column:public.t.a > column:public.t.c", "INSERT INTO t VALUES (42)", "SELECT z FROM t", "42"),
            ("CREATE TABLE a (n int);", "CREATE TABLE z (n int); CREATE TABLE c (n int);", "table:public.a > table:public.z; table:public.a > table:public.c", "INSERT INTO a VALUES (42)", "SELECT n FROM z", "42"),
            ("CREATE TABLE a (n int); CREATE TABLE z (n int);", "CREATE TABLE z (n int); CREATE TABLE c (n int);", "table:public.a > table:public.z; table:public.a > table:public.c", "INSERT INTO a VALUES (42)", "SELECT n FROM c", "42"),

            // Something of another kind has the name first.
            ("CREATE TABLE a (id int); CREATE TABLE o (v int); CREATE INDEX x ON o (v);", "CREATE TABLE x (id int); CREATE TABLE o (v int); CREATE INDEX o_v ON o (v);",
                "index:public.o.x > index:public.o.o_v; table:public.a > table:public.x", "INSERT INTO a VALUES (42)", "SELECT id FROM x", "42"),
            ("CREATE TABLE b (id int); CREATE SEQUENCE a;", "CREATE TABLE c (id int); CREATE SEQUENCE b;", "table:public.b > table:public.c; sequence:public.a > sequence:public.b",
                "INSERT INTO b VALUES (42); SELECT nextval('a')", "SELECT id + nextval('b') FROM c", "44"),
            ("""
             CREATE SCHEMA s; CREATE SCHEMA r; CREATE TABLE s.t (id int CONSTRAINT t_pk PRIMARY KEY); CREATE TABLE r.t (id int CONSTRAINT t_pk PRIMARY KEY);
             """, """
             CREATE SCHEMA s; CREATE SCHEMA r; CREATE TABLE r.u (id int CONSTRAINT t_pk PRIMARY KEY); CREATE TABLE r.t (id int CONSTRAINT r_pk PRIMARY KEY);
             """, "constraint:r.t.t_pk > constraint:r.t.r_pk; table:s.t > table:s.u; table:s.u > table:r.u", "INSERT INTO s.t VALUES (42)", "SELECT id FROM r.u", "42"),

            // They exchange their names.
            ("CREATE TABLE a (id int); CREATE SEQUENCE b;", "CREATE TABLE b (id int); CREATE SEQUENCE a;",
                "table:public.a > table:public.t; sequence:public.b > sequence:public.a; table:public.t > table:public.b", "INSERT INTO a VALUES (42); SELECT nextval('b')", "SELECT id + nextval('a') FROM b", "44"),

            // Everything at once: the schema of a table has another name, and the table goes to one that takes the old name.
            ("CREATE SCHEMA s; CREATE TABLE s.t (id serial); CREATE SCHEMA r;", "CREATE SCHEMA old; CREATE SCHEMA s; CREATE TABLE s.u (id serial);",
                "schema:s > schema:old; schema:r > schema:s; table:old.t > table:s.t; table:s.t > table:s.u", "INSERT INTO s.t DEFAULT VALUES", "INSERT INTO s.u DEFAULT VALUES RETURNING id", "2"),

            // Two tables take each other's place, and their sequences too.
            ("CREATE TABLE cur (id serial PRIMARY KEY, v int); CREATE TABLE next (id serial PRIMARY KEY, v int);", "CREATE TABLE prev (id serial PRIMARY KEY, v int); CREATE TABLE cur (id serial PRIMARY KEY, v int);",
                "table:public.cur > table:public.prev; table:public.next > table:public.cur", "INSERT INTO cur (v) VALUES (1), (2); INSERT INTO next (v) VALUES (1), (2), (3), (4)",
                "WITH p AS (INSERT INTO prev (v) VALUES (0) RETURNING id), c AS (INSERT INTO cur (v) VALUES (0) RETURNING id) SELECT p.id * 10 + c.id FROM p, c", "35"),
            ("CREATE SCHEMA a; CREATE SCHEMA z; CREATE TABLE a.t (id serial, v int); CREATE TABLE z.t (id serial, v int);", "CREATE SCHEMA a; CREATE SCHEMA z; CREATE TABLE z.old (id serial, v int); CREATE TABLE z.t (id serial, v int);",
                "table:z.t > table:z.old; table:a.t > table:z.t", "INSERT INTO a.t (v) VALUES (1), (2); INSERT INTO z.t (v) VALUES (1), (2), (3), (4)",
                "WITH o AS (INSERT INTO z.old (v) VALUES (0) RETURNING id), t AS (INSERT INTO z.t (v) VALUES (0) RETURNING id) SELECT o.id * 10 + t.id FROM o, t", "53"),

            // A table takes the name of its index.
            ("CREATE TABLE a (v int); CREATE INDEX b ON a (v);", "CREATE TABLE b (v int); CREATE INDEX b_v ON b (v);", "index:public.a.b > index:public.a.b_v; table:public.a > table:public.b",
                "INSERT INTO a VALUES (42)", "SELECT v FROM b", "42"),
        ]
        from version in PostgresVersions.Selected
        select new TheoryDataRow<string, string, string, string, string, string, int>(item.Item1, item.Item2, item.Item3, item.Item4, item.Item5, item.Item6, version);

    [Theory]
    [MemberData(nameof(Orders))]
    public async Task Each_name_is_free_when_something_gets_it(string before, string after, string log, string rows, string query, string expected, int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await ConvergenceHarness.PublishAsync(ConvergenceHarness.Compile(Case(before), version).Model, database);
        await database.ExecuteAsync(rows, Token);
        var renames = Renames.Log(log.Split("; ").Select(line => line.Split(" > ")).Select(parts => (parts[0], parts[1])));
        var model = ConvergenceHarness.Compile(Case(after), version).Model;

        var script = await ConvergenceHarness.PublishAsync(model, database, refactorlog: renames);

        (await ConvergenceHarness.CompareAsync(model, database)).Differences.Should().BeEmpty("{0}", script);
        (await ConvergenceHarness.PublishAsync(model, database, refactorlog: renames)).Should().EndWith("-- Steps: 0\n", "the log does nothing the second time");
        (await database.ScalarAsync<object>(query, Token))!.ToString().Should().Be(expected, "{0}", script);
    }
}
