using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about constraints and copies of tables, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class ConstraintOracleTests(PostgresFixture postgres)
{
    private static readonly string[] Valid =
    [
        "CREATE TABLE p (k regtype PRIMARY KEY); CREATE TABLE c (c regclass REFERENCES p, o oid REFERENCES p)",
        "CREATE TABLE p (k cidr PRIMARY KEY); CREATE TABLE c (c inet REFERENCES p)",
        "CREATE TABLE p (k varchar(9) PRIMARY KEY, n name UNIQUE); CREATE TABLE c (c text REFERENCES p, n name REFERENCES p, m name REFERENCES p (n), t text REFERENCES p (n))",
        "CREATE TABLE t (a int UNIQUE); CREATE TABLE u (LIKE t INCLUDING INDEXES, UNIQUE (a))",
        "CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (LIKE t INCLUDING INDEXES, UNIQUE (a))",
        "CREATE TABLE t (a int PRIMARY KEY, b numeric UNIQUE, c varchar(3) UNIQUE, d date UNIQUE, e int[] UNIQUE); CREATE TABLE u (a bigint REFERENCES t, b int REFERENCES t (b), c char(2) REFERENCES t (c), d timestamptz REFERENCES t (d), e int[] REFERENCES t (e), f text REFERENCES t (c))",
        "CREATE TABLE t (a int PRIMARY KEY, x int GENERATED ALWAYS AS (1) STORED REFERENCES t ON DELETE CASCADE)",
        "CREATE TABLE t (a int PRIMARY KEY, b text UNIQUE, c int CHECK (c > 0), d int REFERENCES t)",
        "CREATE TABLE t (a int, b int, PRIMARY KEY (a, b), UNIQUE (b, a), UNIQUE NULLS NOT DISTINCT (b))",
        "CREATE TABLE t (a int NOT NULL PRIMARY KEY, b int CONSTRAINT x UNIQUE CONSTRAINT y CHECK (b > 0))",
        "CREATE TABLE t (a int, b int, CHECK (a > b) NO INHERIT, CHECK (t.a > 0), CHECK (public.t.a < 5), CONSTRAINT c CHECK (t IS NOT NULL))",
        "CREATE TABLE t (a int PRIMARY KEY DEFERRABLE INITIALLY DEFERRED, b int UNIQUE DEFERRABLE, c int UNIQUE NOT DEFERRABLE, d int UNIQUE INITIALLY IMMEDIATE)",
        "CREATE TABLE t (a int UNIQUE INITIALLY DEFERRED, b int REFERENCES t (b) UNIQUE)",
        "CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (a int REFERENCES t, b int REFERENCES public.t (a) MATCH FULL ON DELETE CASCADE ON UPDATE SET NULL DEFERRABLE INITIALLY DEFERRED)",
        "CREATE TABLE t (a int, b int, PRIMARY KEY (a, b)); CREATE TABLE u (x int, y int, FOREIGN KEY (x, y) REFERENCES t, FOREIGN KEY (y, x) REFERENCES t (b, a))",
        "CREATE TABLE t (a int, b int, PRIMARY KEY (a, b)); CREATE TABLE u (x int, y int, FOREIGN KEY (x, y) REFERENCES t ON DELETE SET NULL (y))",
        "CREATE TABLE t (a int PRIMARY KEY, b int UNIQUE); CREATE TABLE u (x int REFERENCES t (b) ON DELETE RESTRICT ON UPDATE NO ACTION, y int REFERENCES t ON DELETE SET DEFAULT)",
        "CREATE TABLE t (a int, UNIQUE (a), UNIQUE (a) DEFERRABLE)",
        "CREATE TABLE t (a int CONSTRAINT x CHECK (a > 0)); CREATE TABLE u (a int CONSTRAINT x CHECK (a > 0))",
        "CREATE TABLE t (a int CONSTRAINT x PRIMARY KEY); COMMENT ON CONSTRAINT x ON t IS 'c'; COMMENT ON CONSTRAINT x ON public.t IS 'c'",
        "CREATE TABLE t (a int PRIMARY KEY); COMMENT ON CONSTRAINT t_pkey ON t IS 'c'",
        "CREATE TABLE t (a varchar(5) CHECK (a IN ('x', 'y')), b date CHECK (b BETWEEN '2020-01-01' AND CURRENT_DATE), c text CHECK (c ~ '^a' OR c IS NULL))",
        "CREATE TABLE t (a int CHECK (true), CHECK (tableoid IS NOT NULL))",
        "CREATE TABLE t (a serial PRIMARY KEY, b int GENERATED ALWAYS AS IDENTITY UNIQUE)",
        "CREATE TABLE t (a int, b int GENERATED ALWAYS AS (a) STORED UNIQUE CHECK (b > 0))",
        "CREATE TABLE t (a int); CREATE TABLE u (LIKE t)",
        "CREATE TABLE t (a serial, b int CHECK (t.b > 0) UNIQUE); CREATE TABLE u (x int, LIKE t INCLUDING ALL, y int, CHECK (b < y))",
        "CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (LIKE public.t INCLUDING ALL EXCLUDING INDEXES, PRIMARY KEY (a)); CREATE TABLE v (LIKE u INCLUDING INDEXES)",
        "CREATE TABLE t (a int); CREATE TABLE u (b int); CREATE TABLE v (LIKE t, LIKE u)",
        "CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (LIKE t INCLUDING CONSTRAINTS, PRIMARY KEY (a), FOREIGN KEY (a) REFERENCES t)",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE TABLE t (a int CONSTRAINT x CHECK (a > 0), CONSTRAINT x CHECK (a > 1))", "PGDT1027", PostgresErrorCodes.DuplicateObject),
        ("CREATE TABLE t (a int PRIMARY KEY, b int PRIMARY KEY)", "PGDT1028", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE TABLE t (a int, UNIQUE (a, a))", "PGDT1029", PostgresErrorCodes.DuplicateColumn),
        ("CREATE TABLE t (a int, PRIMARY KEY (a, a))", "PGDT1029", PostgresErrorCodes.DuplicateColumn),
        ("CREATE TABLE t (a int NOT NULL DEFERRABLE)", "PGDT1030", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int DEFERRABLE)", "PGDT1030", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int UNIQUE DEFERRABLE DEFERRABLE)", "PGDT1030", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int UNIQUE NOT DEFERRABLE INITIALLY DEFERRED)", "PGDT1030", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int UNIQUE INITIALLY DEFERRED NOT DEFERRABLE)", "PGDT1030", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int CHECK (a > 0) DEFERRABLE)", "PGDT1030", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int, UNIQUE (b))", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE TABLE t (a int, CHECK (b > 0))", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE TABLE t (a int, FOREIGN KEY (b) REFERENCES t (a))", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE TABLE t (a int PRIMARY KEY, FOREIGN KEY (a) REFERENCES t (b))", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE TABLE t (a int CHECK (nothing(a)))", "PGDT2011", PostgresErrorCodes.UndefinedFunction),
        ("CREATE TABLE t (a int REFERENCES nothing)", "PGDT2014", PostgresErrorCodes.UndefinedTable),
        ("CREATE SEQUENCE s; CREATE TABLE t (a int REFERENCES s)", "PGDT2018", PostgresErrorCodes.WrongObjectType),
        ("CREATE TABLE t (a int); CREATE TABLE u (b int REFERENCES t)", "PGDT2019", PostgresErrorCodes.UndefinedObject),
        ("CREATE TABLE t (a int); CREATE TABLE u (b int REFERENCES t (a))", "PGDT2019", PostgresErrorCodes.InvalidForeignKey),
        ("CREATE TABLE t (a int UNIQUE DEFERRABLE); CREATE TABLE u (b int REFERENCES t (a))", "PGDT2019", PostgresErrorCodes.ObjectNotInPrerequisiteState),
        ("CREATE TABLE t (a int PRIMARY KEY DEFERRABLE); CREATE TABLE u (b int REFERENCES t)", "PGDT2019", PostgresErrorCodes.ObjectNotInPrerequisiteState),
        ("CREATE TABLE t (a int, b int, PRIMARY KEY (a, b)); CREATE TABLE u (x int REFERENCES t)", "PGDT2020", PostgresErrorCodes.InvalidForeignKey),
        ("CREATE TABLE t (a int, b int, UNIQUE (a, b)); CREATE TABLE u (x int, FOREIGN KEY (x) REFERENCES t (a, b))", "PGDT2020", PostgresErrorCodes.InvalidForeignKey),
        ("CREATE TABLE t (a int PRIMARY KEY, b int, FOREIGN KEY (a) REFERENCES t ON DELETE SET NULL (b))", "PGDT1032", PostgresErrorCodes.InvalidColumnReference),
        ("CREATE TABLE t (a int); CREATE TABLE u (b int CONSTRAINT t UNIQUE)", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE TABLE t (a int CONSTRAINT x UNIQUE); CREATE TABLE u (b int CONSTRAINT x PRIMARY KEY)", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE TABLE t (a int); COMMENT ON CONSTRAINT x ON t IS 'c'", "PGDT2003", PostgresErrorCodes.UndefinedObject),
        ("CREATE TABLE u (LIKE nothing)", "PGDT2014", PostgresErrorCodes.UndefinedTable),
        ("CREATE SEQUENCE s; CREATE TABLE u (LIKE s)", "PGDT2018", PostgresErrorCodes.WrongObjectType),
        ("CREATE TABLE t (a int); CREATE TABLE u (a int, LIKE t)", "PGDT1025", PostgresErrorCodes.DuplicateColumn),
        ("CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (LIKE t INCLUDING INDEXES, b int PRIMARY KEY)", "PGDT1028", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE TABLE t (LIKE t)", "PGDT2021", PostgresErrorCodes.UndefinedTable),
        ("CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (x text REFERENCES t)", "PGDT2022", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (x numeric REFERENCES t)", "PGDT2022", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE TABLE t (a int PRIMARY KEY); CREATE TABLE u (x int[] REFERENCES t)", "PGDT2022", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE TABLE t (a int PRIMARY KEY, x int GENERATED ALWAYS AS (1) STORED REFERENCES t ON DELETE SET NULL)", "PGDT2023", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int PRIMARY KEY, x int GENERATED ALWAYS AS (1) STORED REFERENCES t ON UPDATE CASCADE)", "PGDT2023", PostgresErrorCodes.SyntaxError),
        ("CREATE TABLE t (a int CHECK (a > (SELECT 1)))", "PGDT2024", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE TABLE t (a int CHECK (a IN (SELECT 1)))", "PGDT2024", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE TABLE t (a int DEFAULT (SELECT 1))", "PGDT2024", PostgresErrorCodes.FeatureNotSupported),
    ];

    private static readonly (string Script, string Code)[] Strict =
    [
        ("CREATE TABLE t (a int, UNIQUE (a), UNIQUE (a))", "PGDT1031"),
        ("CREATE TABLE t (a int UNIQUE, PRIMARY KEY (a))", "PGDT1031"),
        ("CREATE TABLE t (a int, b int, UNIQUE (a) INCLUDE (b))", "PGDT1021"),
        ("CREATE TABLE t (a int, UNIQUE (a) WITH (fillfactor = 50))", "PGDT1021"),
        ("CREATE TABLE t (a int, UNIQUE (a) USING INDEX TABLESPACE pg_default)", "PGDT1021"),
        ("CREATE TABLE t (a int, EXCLUDE (a WITH =))", "PGDT1021"),
        ("CREATE TABLE t (a int); ALTER TABLE t ADD PRIMARY KEY (a)", "PGDT1015"),
        ("CREATE TABLE t (a int); ALTER TABLE t ADD CONSTRAINT x CHECK (a > 0)", "PGDT1015"),
    ];

    // The first version that accepts them.
    private static readonly (string Script, int Version)[] Newer =
    [
        ("CREATE TABLE t (a int CHECK (a > 0) NOT ENFORCED, b int, CONSTRAINT x CHECK (b > 0) NOT ENFORCED)", 18),
        ("CREATE TABLE t (a int PRIMARY KEY, b int REFERENCES t NOT ENFORCED)", 18),
        ("CREATE TABLE t (a int, NOT NULL a)", 18),
        ("CREATE TABLE t (a int, b int, CONSTRAINT x NOT NULL b)", 18),
    ];

    [Theory, PostgresVersionData]
    public Task Pgdt_and_postgresql_agree(int version) => Oracle.AgreeAsync(
        postgres,
        version,
        Valid.Concat(Newer.Where(item => item.Version <= version).Select(item => item.Script)),
        Invalid.Concat(version < 18 ? [] :
        [
            ("CREATE TABLE t (a int NULL PRIMARY KEY)", "PGDT1022", PostgresErrorCodes.SyntaxError),
            ("CREATE TABLE t (a int CONSTRAINT x NOT NULL, b int CONSTRAINT x NOT NULL)", "PGDT1027", PostgresErrorCodes.DuplicateObject),
            ("CREATE TABLE t (a int CONSTRAINT x NOT NULL, b int CONSTRAINT x CHECK (b > 0))", "PGDT1027", PostgresErrorCodes.UniqueViolation),
        ]).Concat(Newer.Where(item => item.Version > version).Select(item => (item.Script, "PGDT1026", PostgresErrorCodes.SyntaxError))),

        // Before, PostgreSQL forgets the name of NOT NULL, and accepts a primary key with NULL.
        Strict.Concat(version < 18 ? [("CREATE TABLE t (a int CONSTRAINT x NOT NULL)", "PGDT1026"), ("CREATE TABLE t (a int NULL PRIMARY KEY)", "PGDT1022")] : []));
}
