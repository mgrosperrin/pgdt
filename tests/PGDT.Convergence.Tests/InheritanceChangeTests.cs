using PGDT.Core.Modeling;
using PGDT.Deployment;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>Changes of tables that share columns, on a database that has rows and that PGDT did not make.</summary>
[IntegrationTest]
public class InheritanceChangeTests(PostgresFixture postgres)
{
    private static readonly (string Name, string Before, string Rows, string After, string Query, string Expected)[] Changes =
    [
        ("The type of a column with a check",
            "CREATE TABLE p (a int, c int CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (2);",
            "INSERT INTO p VALUES (1, 2), (2, 3)",
            "CREATE TABLE p (a int, c bigint CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (2);",
            "SELECT sum(c)::text FROM p",
            "5"),
        ("The type of a column with a check, through several levels",
            "CREATE TABLE p (a int, c int CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1) PARTITION BY LIST (a); CREATE TABLE p11 PARTITION OF p1 DEFAULT;",
            "INSERT INTO p VALUES (1, 2)",
            "CREATE TABLE p (a int, c bigint CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1) PARTITION BY LIST (a); CREATE TABLE p11 PARTITION OF p1 DEFAULT;",
            "SELECT sum(c)::text FROM p",
            "2"),
        ("The collation of a column with a check",
            "CREATE TABLE p (a int, c text COLLATE \"C\" CHECK (c > 'a')) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "INSERT INTO p VALUES (1, 'b')",
            "CREATE TABLE p (a int, c text COLLATE \"POSIX\" CHECK (c > 'a')) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "SELECT c FROM p",
            "b"),
        ("The type of both columns of a foreign key",
            "CREATE TABLE r (id int PRIMARY KEY); CREATE TABLE p (a int, c int REFERENCES r) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "INSERT INTO r VALUES (5); INSERT INTO p VALUES (1, 5)",
            "CREATE TABLE r (id bigint PRIMARY KEY); CREATE TABLE p (a int, c bigint REFERENCES r) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "SELECT c::text FROM p",
            "5"),
        ("What a check, an index and a default value of all the partitions use",
            "CREATE TYPE st AS ENUM ('a', 'b'); CREATE TABLE p (a int, s text DEFAULT 'a'::st, CHECK (s <> ('b'::st)::text)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE INDEX ON p ((a > 0 AND 'b'::st > 'a'::st));",
            "INSERT INTO p VALUES (1)",
            "CREATE TYPE st AS ENUM ('b', 'a'); CREATE TABLE p (a int, s text DEFAULT 'a'::st, CHECK (s <> ('b'::st)::text)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE INDEX ON p ((a > 0 AND 'b'::st > 'a'::st));",
            "SELECT s FROM p",
            "a"),
        ("The type of an inherited column with a check",
            "CREATE TABLE q (a int, c varchar(5), CHECK (c <> '')); CREATE TABLE r () INHERITS (q);",
            "INSERT INTO r VALUES (1, 'x')",
            "CREATE TABLE q (a int, c varchar(10), CHECK (c <> '')); CREATE TABLE r () INHERITS (q);",
            "SELECT c FROM q",
            "x"),
        ("A column of a check, through several levels",
            "CREATE TABLE q (a int, c int, d int, CHECK (c > d)); CREATE TABLE r () INHERITS (q); CREATE TABLE s () INHERITS (r);",
            "INSERT INTO s VALUES (1, 3, 2); INSERT INTO r VALUES (2, 3, 2)",
            "CREATE TABLE q (a int, c int); CREATE TABLE r () INHERITS (q); CREATE TABLE s () INHERITS (r);",
            "SELECT sum(a)::text FROM q",
            "3"),
        ("A check that another table also has",
            "CREATE TABLE q (x int, CONSTRAINT qk CHECK (x > 0)); CREATE TABLE r (x int, CONSTRAINT qk CHECK (x > 0)) INHERITS (q); CREATE TABLE s (CONSTRAINT qk CHECK (x > 0)) INHERITS (r);",
            "INSERT INTO s VALUES (2)",
            "CREATE TABLE q (x int, CONSTRAINT qk CHECK (x > 1)); CREATE TABLE r () INHERITS (q); CREATE TABLE s () INHERITS (r);",
            "SELECT x::text FROM q",
            "2"),
        ("A check that another table also has, and that goes",
            "CREATE TABLE q (x int, CONSTRAINT qk CHECK (x > 0)); CREATE TABLE r (x int, CONSTRAINT qk CHECK (x > 0)) INHERITS (q);",
            "INSERT INTO r VALUES (2)",
            "CREATE TABLE q (x int); CREATE TABLE r () INHERITS (q);",
            "SELECT x::text FROM q",
            "2"),
        ("A check that only stays below",
            "CREATE TABLE q (x int, CONSTRAINT qk CHECK (x > 0)); CREATE TABLE r (x int) INHERITS (q);",
            "INSERT INTO r VALUES (2)",
            "CREATE TABLE q (x int); CREATE TABLE r (CONSTRAINT qk CHECK (x > 0)) INHERITS (q);",
            "SELECT x::text FROM q",
            "2"),
        ("A check that goes up",
            "CREATE TABLE q (x int); CREATE TABLE r (CONSTRAINT qk CHECK (x > 0)) INHERITS (q);",
            "INSERT INTO r VALUES (2)",
            "CREATE TABLE q (x int, CONSTRAINT qk CHECK (x > 0)); CREATE TABLE r () INHERITS (q);",
            "SELECT x::text FROM q",
            "2"),
        ("A foreign key to a table that gets its partition",
            "CREATE TABLE p (a int PRIMARY KEY) PARTITION BY LIST (a); CREATE TABLE p1 (a int NOT NULL); CREATE TABLE ref (a int);",
            "INSERT INTO p1 VALUES (1); INSERT INTO ref VALUES (1)",
            "CREATE TABLE p (a int PRIMARY KEY) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE TABLE ref (a int REFERENCES p);",
            "SELECT count(*)::text FROM p",
            "1"),
        ("The bound of a partition with rows that others refer to",
            "CREATE TABLE p (a int PRIMARY KEY) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE TABLE ref (a int REFERENCES p);",
            "INSERT INTO p VALUES (1); INSERT INTO ref VALUES (1)",
            "CREATE TABLE p (a int PRIMARY KEY) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1, 2); CREATE TABLE ref (a int REFERENCES p);",
            "SELECT count(*)::text FROM p",
            "1"),
        ("A column that goes down two levels",
            "CREATE TABLE p (a int, x int); CREATE TABLE c () INHERITS (p); CREATE TABLE g () INHERITS (c); CREATE TABLE h () INHERITS (p);",
            "INSERT INTO g VALUES (1, 5)",
            "CREATE TABLE p (a int); CREATE TABLE c () INHERITS (p); CREATE TABLE g (x int) INHERITS (c); CREATE TABLE h () INHERITS (p);",
            "SELECT x::text FROM g",
            "5"),
        ("Another expression of a generated column",
            "CREATE TABLE p (a int, c int, g int GENERATED ALWAYS AS (c * 2) STORED) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "INSERT INTO p VALUES (1, 2)",
            "CREATE TABLE p (a int, c int, g int GENERATED ALWAYS AS (c * 3) STORED) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "SELECT g::text FROM p",
            "6"),
        ("Another expression of an inherited generated column",
            "CREATE TABLE p (c int, g int GENERATED ALWAYS AS (c * 2) STORED); CREATE TABLE ch () INHERITS (p);",
            "INSERT INTO ch VALUES (2); INSERT INTO p VALUES (3)",
            "CREATE TABLE p (c int, g int GENERATED ALWAYS AS (c * 3) STORED); CREATE TABLE ch () INHERITS (p);",
            "SELECT sum(g)::text FROM p",
            "15"),
        ("Another expression of a generated column that each table has (PostgreSQL 16)",
            "CREATE TABLE p (c int, g int GENERATED ALWAYS AS (c * 2) STORED); CREATE TABLE own (g int GENERATED ALWAYS AS (c * 2) STORED) INHERITS (p); CREATE TABLE more () INHERITS (own);",
            "INSERT INTO more VALUES (2); INSERT INTO own VALUES (3)",
            "CREATE TABLE p (c int, g int GENERATED ALWAYS AS (c * 3) STORED); CREATE TABLE own (g int GENERATED ALWAYS AS (c * 3) STORED) INHERITS (p); CREATE TABLE more () INHERITS (own);",
            "SELECT sum(g)::text FROM p",
            "15"),
        ("Tables without a journal",
            "CREATE TABLE z (id int PRIMARY KEY); CREATE TABLE b (id int PRIMARY KEY REFERENCES z); CREATE TABLE a (id int REFERENCES b, me int UNIQUE REFERENCES a (me));",
            "INSERT INTO z VALUES (1); INSERT INTO b VALUES (1)",
            "CREATE UNLOGGED TABLE z (id int PRIMARY KEY); CREATE UNLOGGED TABLE b (id int PRIMARY KEY REFERENCES z); CREATE UNLOGGED TABLE a (id int REFERENCES b, me int UNIQUE REFERENCES a (me));",
            "SELECT count(*)::text FROM b",
            "1"),
        ("Tables with a journal again",
            "CREATE UNLOGGED TABLE z (id int REFERENCES z PRIMARY KEY); CREATE UNLOGGED TABLE a (id int PRIMARY KEY REFERENCES z); CREATE UNLOGGED TABLE b (id int REFERENCES a);",
            "INSERT INTO z VALUES (1); INSERT INTO a VALUES (1)",
            "CREATE TABLE z (id int REFERENCES z PRIMARY KEY); CREATE TABLE a (id int PRIMARY KEY REFERENCES z); CREATE TABLE b (id int REFERENCES a);",
            "SELECT count(*)::text FROM a",
            "1"),
        ("An enumeration that loses a value",
            "CREATE TYPE st AS ENUM ('a', 'b', 'c'); CREATE TABLE p (a int, s st DEFAULT 'a') PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p (s DEFAULT 'b') FOR VALUES IN (1); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (2);",
            "INSERT INTO p1 (a) VALUES (1); INSERT INTO p (a) VALUES (2)",
            "CREATE TYPE st AS ENUM ('a', 'b'); CREATE TABLE p (a int, s st DEFAULT 'a') PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p (s DEFAULT 'b') FOR VALUES IN (1); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (2);",
            "SELECT string_agg(s::text, '' ORDER BY a) FROM p",
            "ba"),
        ("Statistics",
            "CREATE TABLE p (a int, t text, u text, w text) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ALTER TABLE p ALTER t SET STATISTICS 200, ALTER u SET STATISTICS 100; ALTER TABLE ONLY p ALTER w SET STATISTICS 70; ALTER TABLE p1 ALTER u SET STATISTICS 50;",
            "INSERT INTO p VALUES (1, 'x')",
            "CREATE TABLE p (a int, t text, u text, w text) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (2); ALTER TABLE p ALTER t SET STATISTICS 300, ALTER u SET STATISTICS 150; ALTER TABLE ONLY p ALTER w SET STATISTICS 70; ALTER TABLE p1 ALTER u SET STATISTICS 50;",
            "SELECT string_agg(attrelid::regclass || attname || attstattarget, ' ' ORDER BY attrelid::regclass::text, attname) FROM pg_attribute WHERE attrelid::regclass::text IN ('p', 'p1', 'p2') AND attname IN ('t', 'u')",
            "pt300 pu150 p1t300 p1u50 p2t300 p2u150"),
        ("A partition of the database with its own default",
            "CREATE TABLE p (a int, c int DEFAULT 1 CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "CREATE TABLE p_run PARTITION OF p (c DEFAULT 5) FOR VALUES IN (3); INSERT INTO p VALUES (3, 2)",
            "CREATE TABLE p (a int, c bigint DEFAULT 1 CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); ",
            "SELECT c::text FROM p_run",
            "2"),
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task A_change_keeps_the_rows(int version)
    {
        var failures = new List<string>();
        foreach (var (name, before, rows, after, query, expected) in Changes.Where(change => version >= 16 || !change.Name.EndsWith("(PostgreSQL 16)", StringComparison.Ordinal)))
        {
            await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
            await database.ExecuteAsync(before, Token);
            try
            {
                (await ConvergenceHarness.CompareAsync(Compile(version, before), database)).Differences.Should().BeEmpty("the script itself made the database");
                await database.ExecuteAsync(rows, Token);

                var script = await ConvergenceHarness.PublishAsync(Compile(version, after), database, options => options.With(DeploymentOptions.DropObjectsNotInSource, !rows.Contains("_run", StringComparison.Ordinal)));

                (await database.ScalarAsync<string>(query, Token)).Should().Be(expected, "of {0}", script);
                var left = (await ConvergenceHarness.CompareAsync(Compile(version, after), database)).Differences.Where(difference => !difference.Contains("_run", StringComparison.Ordinal));
                left.Should().BeEmpty();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add($"{name}: {exception.Message}");
            }
        }

        failures.Should().BeEmpty();
    }

    private static Model Compile(int version, string script) =>
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]), version).Model;
}
