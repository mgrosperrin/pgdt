using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about partitions, inheritance and storage, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class PartitionOracleTests(PostgresFixture postgres)
{
    private const string Range = "CREATE TABLE p (a int, b text) PARTITION BY RANGE (a); ";
    private const string List = "CREATE TABLE p (a int, b text) PARTITION BY LIST (a); ";
    private const string Hash = "CREATE TABLE p (a int, b text) PARTITION BY HASH (a); ";
    private const string Base = "CREATE TABLE t (a int, b text DEFAULT 'x', CONSTRAINT c CHECK (a > 0)); ";

    private static readonly string[] Valid =
    [
        "CREATE TABLE p (a int) PARTITION BY RANGE (a)",
        "CREATE TABLE p (a int, b text) PARTITION BY RANGE (a, (lower(b)))",
        "CREATE TABLE p (a int, b text) PARTITION BY RANGE (b COLLATE \"C\" text_pattern_ops, a int4_ops)",
        "CREATE TABLE p (a int, b text) PARTITION BY HASH (a, b)",
        "CREATE TABLE p (a int, b text, UNIQUE (b, a), PRIMARY KEY (a)) PARTITION BY RANGE (a)",
        Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (MINVALUE) TO (1); CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (1) TO (MAXVALUE)",
        Range + "CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (10) TO (20); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (-5) TO (10); CREATE TABLE d PARTITION OF p DEFAULT",
        Range + "CREATE TABLE p1 PARTITION OF p (b NOT NULL DEFAULT 'x', CHECK (a < 5), PRIMARY KEY (a)) FOR VALUES FROM (0) TO (1 + 4)",
        Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (9) PARTITION BY LIST (b); CREATE TABLE p11 PARTITION OF p1 FOR VALUES IN ('a', NULL)",
        Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM ('0') TO ('9') WITH (fillfactor = 50) TABLESPACE pg_default",
        Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (9) USING heap",
        Range + "CREATE UNLOGGED TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (9)",
        Range + "CREATE INDEX i ON p (b); CREATE UNIQUE INDEX j ON p (b, a)",
        Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (9); CREATE UNIQUE INDEX ON p1 (b)",
        Range + "COMMENT ON TABLE p IS 'c'; COMMENT ON COLUMN p.a IS 'c'",
        "CREATE TABLE p (a int, b int, c int) PARTITION BY RANGE (a, b); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (1, MINVALUE) TO (1, MAXVALUE); CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (2, 5) TO (3, 0)",
        "CREATE TABLE p (d date) PARTITION BY RANGE (d); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM ('2024-1-1') TO ('2024-02-01'); CREATE TABLE p2 PARTITION OF p FOR VALUES FROM ('2024-02-01') TO ('2024-03-01')",
        "CREATE TABLE p (d text) PARTITION BY RANGE (d); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM ('a') TO ('b'); CREATE TABLE p2 PARTITION OF p FOR VALUES FROM ('b') TO ('c')",
        "CREATE TYPE k AS ENUM ('a', 'b'); CREATE TABLE p (d k) PARTITION BY LIST (d); CREATE TABLE p1 PARTITION OF p FOR VALUES IN ('a'); CREATE TABLE p2 PARTITION OF p FOR VALUES IN ('b')",
        List + "CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1, 2, 2); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (3); CREATE TABLE p3 PARTITION OF p FOR VALUES IN (NULL)",
        Hash + "CREATE TABLE p1 PARTITION OF p FOR VALUES WITH (MODULUS 2, REMAINDER 1); CREATE TABLE p2 PARTITION OF p FOR VALUES WITH (MODULUS 4, REMAINDER 0); CREATE TABLE p3 PARTITION OF p FOR VALUES WITH (MODULUS 8, REMAINDER 2)",
        "CREATE TABLE u (a int PRIMARY KEY); CREATE TABLE p (a int REFERENCES u) PARTITION BY RANGE (a); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (9)",
        "CREATE TABLE p (a int PRIMARY KEY) PARTITION BY RANGE (a); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (9); CREATE TABLE u (a int REFERENCES p, b int REFERENCES p1 (a))",
        "CREATE TABLE p (a int, b int GENERATED ALWAYS AS (a * 2) STORED) PARTITION BY RANGE (a); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (9)",
        "CREATE TABLE p (a serial, b int DEFAULT 5) PARTITION BY RANGE (a); CREATE TABLE p1 PARTITION OF p (b DEFAULT 6) FOR VALUES FROM (0) TO (9)",
        "CREATE TABLE m (a int CHECK (a > 0), b text); CREATE TABLE p (LIKE m INCLUDING ALL) PARTITION BY RANGE (a)",
        Base + "CREATE TABLE u () INHERITS (t)",
        Base + "CREATE TABLE u (a int, x int) INHERITS (t); CREATE TABLE v (b text DEFAULT 'y') INHERITS (u)",
        Base + "CREATE TABLE u (CONSTRAINT c CHECK (a > 0)) INHERITS (t); CREATE TABLE v (CONSTRAINT other CHECK (x > 0), x int) INHERITS (t)",
        Base + "CREATE TABLE s (a int, z int); CREATE TABLE u () INHERITS (t, s)",
        "CREATE TABLE t (x int DEFAULT 1); CREATE TABLE s (x int); CREATE TABLE u () INHERITS (t, s); CREATE TABLE v () INHERITS (s, t); CREATE TABLE w () INHERITS (s)",
        "CREATE TABLE t (x int CONSTRAINT c CHECK (x > 0)); CREATE TABLE s (x int CONSTRAINT c CHECK (x > 0)); CREATE TABLE u () INHERITS (t, s)",
        "CREATE TABLE t (a int, CONSTRAINT c CHECK (a > 0) NO INHERIT); CREATE TABLE u (CONSTRAINT c CHECK (a > 5)) INHERITS (t)",
        "CREATE UNLOGGED TABLE t (a int PRIMARY KEY); CREATE UNLOGGED TABLE u (a int REFERENCES t)",
        "CREATE TABLE t (a int PRIMARY KEY); CREATE UNLOGGED TABLE u (a int REFERENCES t)",
        "CREATE TABLE t (a int) WITH (fillfactor = 50, autovacuum_enabled = off, toast.autovacuum_vacuum_threshold = 5, parallel_workers = 2)",
        "CREATE TABLE t (a int) WITH (oids = false)",
        "CREATE TABLE t (a int) USING heap; CREATE TABLE u (a int) TABLESPACE pg_default",
        "CREATE TABLE t (a int, b text COMPRESSION pglz, c text COMPRESSION default)",
        "CREATE TABLE t (a int, b text); ALTER TABLE t ALTER COLUMN b SET STATISTICS 100, ALTER a SET STATISTICS -1",
        "CREATE TABLE t (a int NOT NULL); CREATE UNIQUE INDEX i ON t (a); ALTER TABLE t REPLICA IDENTITY USING INDEX i",
        "CREATE TABLE t (a int PRIMARY KEY); ALTER TABLE t REPLICA IDENTITY USING INDEX t_pkey; CREATE TABLE u (); ALTER TABLE u REPLICA IDENTITY FULL",
        "CREATE TABLE t (a int); ALTER TABLE t REPLICA IDENTITY NOTHING; CREATE TABLE u (); ALTER TABLE u REPLICA IDENTITY DEFAULT",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE TABLE p (a int) PARTITION BY RANGE (z)", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE TABLE p (a int, b int) PARTITION BY LIST (a, b)", "PGDT1046", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE p (a json) PARTITION BY LIST (a)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE TABLE p (a int, b int PRIMARY KEY) PARTITION BY RANGE (a)", "PGDT2052", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE TABLE p (a int, b int, UNIQUE (b)) PARTITION BY RANGE (a)", "PGDT2052", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE TABLE p (a int PRIMARY KEY) PARTITION BY RANGE ((a + 1))", "PGDT2052", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE TABLE p (a int, CHECK (a > 0) NO INHERIT) PARTITION BY RANGE (a)", "PGDT1046", PostgresErrorCodes.InvalidTableDefinition),
        (Range + "CREATE UNIQUE INDEX i ON p (b)", "PGDT2052", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE TABLE p (a int); CREATE TABLE p1 PARTITION OF p DEFAULT", "PGDT2053", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE p1 PARTITION OF nothing DEFAULT", "PGDT2014", PostgresErrorCodes.UndefinedTable),
        (Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1)", "PGDT2050", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE TYPE e AS ENUM ('x', 'y'); CREATE TABLE p (a e) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN ('x', 'z')", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        (Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (1, 2) TO (3, 4)", "PGDT2050", PostgresErrorCodes.InvalidTableDefinition),
        (Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (5) TO (5)", "PGDT2050", PostgresErrorCodes.InvalidObjectDefinition),
        (Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (5) TO (1)", "PGDT2050", PostgresErrorCodes.InvalidObjectDefinition),
        (Range + "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (1) TO (10); CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (9) TO (20)", "PGDT2051", PostgresErrorCodes.InvalidObjectDefinition),
        (Range + "CREATE TABLE p1 PARTITION OF p DEFAULT; CREATE TABLE p2 PARTITION OF p DEFAULT", "PGDT2051", PostgresErrorCodes.InvalidObjectDefinition),
        (List + "CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1, 2); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (2)", "PGDT2051", PostgresErrorCodes.InvalidObjectDefinition),
        (List + "CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1, NULL); CREATE TABLE p2 PARTITION OF p FOR VALUES IN (NULL)", "PGDT2051", PostgresErrorCodes.InvalidObjectDefinition),
        (Hash + "CREATE TABLE p1 PARTITION OF p DEFAULT", "PGDT2050", PostgresErrorCodes.InvalidTableDefinition),
        (Hash + "CREATE TABLE p1 PARTITION OF p FOR VALUES WITH (MODULUS 2, REMAINDER 2)", "PGDT2050", PostgresErrorCodes.InvalidTableDefinition),
        (Hash + "CREATE TABLE p1 PARTITION OF p FOR VALUES WITH (MODULUS 2, REMAINDER 0); CREATE TABLE p2 PARTITION OF p FOR VALUES WITH (MODULUS 4, REMAINDER 2)", "PGDT2051", PostgresErrorCodes.InvalidObjectDefinition),
        (Hash + "CREATE TABLE p1 PARTITION OF p FOR VALUES WITH (MODULUS 2, REMAINDER 0); CREATE TABLE p2 PARTITION OF p FOR VALUES WITH (MODULUS 3, REMAINDER 1)", "PGDT2050", PostgresErrorCodes.InvalidObjectDefinition),
        (Range + "CREATE TABLE p1 PARTITION OF p (z DEFAULT 1) FOR VALUES FROM (0) TO (9)", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        (Range + "CREATE TABLE p1 PARTITION OF p (a GENERATED ALWAYS AS IDENTITY) FOR VALUES FROM (0) TO (9)", "PGDT1047", PostgresErrorCodes.FeatureNotSupported),
        (Range + "CREATE TABLE u () INHERITS (p)", "PGDT2054", PostgresErrorCodes.WrongObjectType),
        (Range + "CREATE TABLE p1 PARTITION OF p DEFAULT; CREATE TABLE u () INHERITS (p1)", "PGDT2054", PostgresErrorCodes.WrongObjectType),
        ("CREATE TABLE u () INHERITS (nothing)", "PGDT2014", PostgresErrorCodes.UndefinedTable),
        (Base + "CREATE TABLE u (a text) INHERITS (t)", "PGDT2055", PostgresErrorCodes.DatatypeMismatch),
        (Base + "CREATE TABLE s (a bigint); CREATE TABLE u () INHERITS (t, s)", "PGDT2055", PostgresErrorCodes.DatatypeMismatch),
        (Base + "CREATE TABLE s (b text DEFAULT 'z'); CREATE TABLE u () INHERITS (t, s)", "PGDT2055", PostgresErrorCodes.InvalidColumnDefinition),
        (Base + "CREATE TABLE u (CONSTRAINT c CHECK (a > 5)) INHERITS (t)", "PGDT2057", PostgresErrorCodes.DuplicateObject),
        ("CREATE TABLE t (x int CONSTRAINT c CHECK (x > 0)); CREATE TABLE s (x int CONSTRAINT c CHECK (x > 1)); CREATE TABLE u () INHERITS (t, s)", "PGDT2057", PostgresErrorCodes.DuplicateObject),
        ("CREATE TABLE u (a int) INHERITS (u)", "PGDT2021", PostgresErrorCodes.UndefinedTable),
        (Base + "CREATE TABLE u () INHERITS (t, t)", "PGDT2066", PostgresErrorCodes.DuplicateTable),
        ("CREATE TABLE p (a int PRIMARY KEY) PARTITION BY RANGE (a); CREATE TABLE p1 PARTITION OF p (PRIMARY KEY (a)) DEFAULT", "PGDT1028", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE TABLE p (a int, b int GENERATED ALWAYS AS (a * 2) STORED) PARTITION BY RANGE (b)", "PGDT1046", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE p (a int, b int GENERATED ALWAYS AS (a * 2) STORED) PARTITION BY RANGE ((b + 1))", "PGDT1046", PostgresErrorCodes.InvalidObjectDefinition),
        (List + "CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1); CREATE TABLE p2 PARTITION OF p FOR VALUES IN ('1')", "PGDT2051", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE UNLOGGED TABLE t (a int PRIMARY KEY); CREATE TABLE u (a int REFERENCES t)", "PGDT2058", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE TABLE t (a int) WITH (nothing = 1)", "PGDT1035", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE TABLE t (a int); ALTER TABLE t ALTER z SET STATISTICS 10", "PGDT2003", PostgresErrorCodes.UndefinedColumn),
        ("ALTER TABLE t REPLICA IDENTITY FULL", "PGDT2003", PostgresErrorCodes.UndefinedTable),
        ("CREATE TABLE t (a int); ALTER TABLE t REPLICA IDENTITY USING INDEX nothing", "PGDT2048", PostgresErrorCodes.UndefinedObject),
        ("CREATE TABLE t (a int NOT NULL); CREATE INDEX i ON t (a); ALTER TABLE t REPLICA IDENTITY USING INDEX i", "PGDT2049", PostgresErrorCodes.WrongObjectType),
        ("CREATE TABLE t (a int); CREATE UNIQUE INDEX i ON t (a); ALTER TABLE t REPLICA IDENTITY USING INDEX i", "PGDT2049", PostgresErrorCodes.WrongObjectType),
        ("CREATE TABLE t (a int NOT NULL); CREATE UNIQUE INDEX i ON t (a) WHERE a > 0; ALTER TABLE t REPLICA IDENTITY USING INDEX i", "PGDT2049", PostgresErrorCodes.FeatureNotSupported),
    ];

    // The names of the constraints that refuse NULL came with PostgreSQL 18.
    private static readonly string[] Newer =
    [
        Range + "CREATE TABLE p1 PARTITION OF p (NOT NULL b, CONSTRAINT n NOT NULL a) DEFAULT",
        Base + "CREATE TABLE u (NOT NULL b, x int) INHERITS (t)",
    ];

    private static readonly (string Script, string Code, string SqlState)[] NewerInvalid =
    [
        (Range + "CREATE TABLE p1 PARTITION OF p (NOT NULL z) DEFAULT", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        (Base + "CREATE TABLE u (NOT NULL z) INHERITS (t)", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
    ];

    private static readonly (string Script, string Code)[] Strict =
    [
        (Range + "CREATE TABLE p1 (a int, b text); ALTER TABLE p ATTACH PARTITION p1 DEFAULT", "PGDT1015"),
        (Range + "CREATE INDEX i ON ONLY p (b)", "PGDT1021"),
        (Range + "CREATE INDEX i ON p (b); CREATE TABLE p1 PARTITION OF p DEFAULT; CREATE INDEX j ON p1 (b)", "PGDT2056"),
        ("CREATE TYPE k AS (a int); CREATE TABLE t OF k", "PGDT1021"),
        (Base + "CREATE TABLE u (LIKE t INCLUDING ALL); ALTER TABLE u INHERIT t", "PGDT1015"),
    ];

    [Theory, PostgresVersionData]
    public Task Pgdt_and_postgresql_agree(int version) => Oracle.AgreeAsync(
        postgres,
        version,
        [.. Valid, .. version >= 17 ? ["CREATE TABLE p (a int) PARTITION BY RANGE (a) USING heap"] : Array.Empty<string>(), .. version >= 18 ? Newer : []],
        [
            .. Invalid,
            .. version >= 18 ? NewerInvalid : [],
            ("CREATE TABLE p (a int) PARTITION BY RANGE (a) WITH (fillfactor = 50)", "PGDT1046", version >= 16 ? PostgresErrorCodes.WrongObjectType : PostgresErrorCodes.InvalidParameterValue),
        ],
        version >= 18 ? Strict : [.. Strict, ("CREATE UNLOGGED TABLE p (a int) PARTITION BY RANGE (a)", "PGDT1046")]);
}
