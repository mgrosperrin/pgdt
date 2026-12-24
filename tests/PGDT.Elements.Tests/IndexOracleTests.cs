using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about indexes and the constraints that have one, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class IndexOracleTests(PostgresFixture postgres)
{
    private const string Table = "CREATE TABLE t (a int, b text, c timestamptz, j jsonb, r int4range, i inet, n int[], p point, js json, v varchar(9), ts tsvector, nm name); ";

    private static readonly string[] Valid =
    [
        "CREATE INDEX x ON t (a)",
        "CREATE INDEX ON t (a); CREATE INDEX ON t (a); CREATE INDEX ON public.t (b)",
        "CREATE UNIQUE INDEX x ON public.t USING btree (a DESC, b NULLS FIRST, c ASC NULLS LAST)",
        "CREATE INDEX IF NOT EXISTS x ON t (a)",
        "CREATE INDEX x ON ONLY t (a)",
        "CREATE INDEX x ON t (lower(b)); CREATE INDEX y ON t ((a + 1)); CREATE INDEX z ON t ((a + 1), lower(b), b)",
        "CREATE INDEX x ON t USING hash (a); CREATE INDEX y ON t USING gin (j); CREATE INDEX z ON t USING gist (r); CREATE INDEX q ON t USING spgist (b); CREATE INDEX w ON t USING brin (a, c)",
        "CREATE INDEX x ON t USING rtree (r)",
        "CREATE INDEX x ON t USING gin (j jsonb_path_ops, n, ts)",
        "CREATE INDEX x ON t (b text_pattern_ops, v varchar_pattern_ops, b COLLATE \"C\", b COLLATE \"C\" text_pattern_ops DESC)",
        "CREATE INDEX x ON t USING gist (i inet_ops, ts tsvector_ops (siglen = 100))",
        "CREATE INDEX x ON t USING brin (a int4_minmax_multi_ops (values_per_range = 16)) WITH (pages_per_range = 16, autosummarize)",
        "CREATE INDEX x ON t (a) INCLUDE (b, c); CREATE INDEX y ON t USING gist (r) INCLUDE (a); CREATE INDEX z ON t USING spgist (b) INCLUDE (a)",
        "CREATE UNIQUE INDEX x ON t (a) NULLS NOT DISTINCT; CREATE UNIQUE INDEX y ON t (a) NULLS DISTINCT",
        "CREATE INDEX x ON t (a) WHERE b IS NOT NULL AND a > 0",
        "CREATE INDEX x ON t (a) WITH (fillfactor = 70, deduplicate_items = off)",
        "CREATE INDEX x ON t USING gin (j) WITH (fastupdate = off, gin_pending_list_limit = 128); CREATE INDEX y ON t USING gist (r) WITH (buffering = auto, fillfactor = 50)",
        "CREATE INDEX x ON t (a) TABLESPACE pg_default",
        "CREATE INDEX x ON t (nm); CREATE INDEX y ON t (n); CREATE INDEX z ON t (r); CREATE INDEX w ON t (i)",
        "CREATE INDEX x ON t ((c AT TIME ZONE 'UTC')); CREATE INDEX y ON t (date_trunc('day', c AT TIME ZONE 'UTC')); CREATE INDEX z ON t ((j ->> 'x'))",
        "CREATE INDEX x ON t (coalesce(b, '')); CREATE INDEX y ON t ((CASE WHEN a > 0 THEN 1 END)); CREATE INDEX z ON t (md5(b))",
        "CREATE INDEX x ON t (a); COMMENT ON INDEX x IS 'c'", "CREATE INDEX x ON t (a); COMMENT ON INDEX public.x IS NULL",
        "CREATE INDEX ON t (a); COMMENT ON INDEX t_a_idx IS 'c'",
        "CREATE INDEX t_a_idx1 ON t (b); CREATE INDEX ON t (a); CREATE INDEX ON t (a)",
        "CREATE UNIQUE INDEX x ON t (a); CREATE TABLE u (a int REFERENCES t (a))",
        "CREATE UNIQUE INDEX x ON t (a) INCLUDE (b); CREATE TABLE u (a int REFERENCES t (a))",
        "CREATE TABLE u (a int, b int, c int, PRIMARY KEY (a) INCLUDE (b), UNIQUE (a, b) INCLUDE (c) WITH (fillfactor = 50), UNIQUE (b) USING INDEX TABLESPACE pg_default)",
        "CREATE TABLE u (a int, b int, UNIQUE (a), UNIQUE (a) INCLUDE (b))",
        "CREATE TABLE u (a int PRIMARY KEY WITH (fillfactor = 50), b int UNIQUE WITH (fillfactor = 60))",
        "CREATE TABLE u (a int, r int4range, EXCLUDE (a WITH =), EXCLUDE USING gist (r WITH &&), CONSTRAINT x EXCLUDE USING gist (r WITH &&) WHERE (a > 0) DEFERRABLE INITIALLY DEFERRED)",
        "CREATE TABLE u (a int, r int4range, c circle, EXCLUDE USING gist (r WITH &&, c WITH &&) INCLUDE (a) WITH (fillfactor = 50), EXCLUDE USING hash (a WITH =), EXCLUDE ((a + 1) WITH =))",
        "CREATE TABLE u (r int4range, EXCLUDE USING gist (r range_ops WITH OPERATOR(pg_catalog.&&)), EXCLUDE USING spgist (r WITH -|-))",
        "CREATE INDEX x ON t (a) INCLUDE (b); CREATE TABLE u (LIKE t INCLUDING ALL); CREATE INDEX t2 ON u (a)",
        "CREATE TABLE u (a int, b int, EXCLUDE (a WITH =)); CREATE TABLE w (LIKE u INCLUDING INDEXES)",
        "CREATE TABLE u (x text UNIQUE, y int[] PRIMARY KEY, z int4range UNIQUE, q inet UNIQUE, w cidr UNIQUE, e bit(3) UNIQUE, f uuid UNIQUE, g name UNIQUE, h oid UNIQUE, k tsvector UNIQUE, l regclass UNIQUE)",
        "CREATE INDEX x ON t ((t)); CREATE INDEX y ON t ((a::int)); CREATE INDEX z ON t (a) WHERE true",
        "CREATE INDEX x ON t (quote_literal(a), quote_nullable(a), (b || a), (a::text), (a::numeric(5, 2)), (nm::text), (i::text))",
        "CREATE TABLE u (d date, ts timestamp, x int8, y float8, z uuid, g text GENERATED ALWAYS AS (z::text || x || y) STORED); CREATE INDEX x ON u ((d + 1), (ts - ts), (d::timestamp), (ts::date), (ts > d), (x::int4), (d > '2020-01-01'), (extract(year FROM d)))",
        "CREATE EXTENSION pg_trgm; CREATE INDEX x ON t USING gin (b gin_trgm_ops); CREATE INDEX y ON t USING gist (b gist_trgm_ops (siglen = 32))",
        "CREATE EXTENSION btree_gist; CREATE TABLE u (a int, r int4range, EXCLUDE USING gist (a WITH =, r WITH &&)); CREATE INDEX x ON t USING gist (a, b)",
        "CREATE EXTENSION bloom; CREATE INDEX x ON t USING bloom (a) WITH (length = 80, col1 = 2)",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE INDEX x ON nothing (a)", "PGDT2003", PostgresErrorCodes.UndefinedTable),
        ("CREATE INDEX x ON t (nothing)", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE INDEX x ON t (a) INCLUDE (nothing)", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE INDEX x ON t (a) WHERE nothing > 1", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE INDEX x ON t (nothing(a))", "PGDT2011", PostgresErrorCodes.UndefinedFunction),
        ("CREATE INDEX x ON t (a); CREATE INDEX x ON t (b)", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE INDEX t ON t (a)", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE TABLE u (a int); CREATE INDEX x ON t (a); CREATE INDEX x ON u (a)", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE TABLE u (a int CONSTRAINT x UNIQUE); CREATE INDEX x ON t (a)", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE INDEX x ON t USING nothing (a)", "PGDT2026", PostgresErrorCodes.UndefinedObject),
        ("CREATE INDEX x ON t (a nothing_ops)", "PGDT2027", PostgresErrorCodes.UndefinedObject),
        ("CREATE INDEX x ON t USING gin (j text_ops)", "PGDT2027", PostgresErrorCodes.UndefinedObject),
        ("CREATE INDEX x ON t (js)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE INDEX x ON t (p)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE INDEX x ON t USING gin (a)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE INDEX x ON t USING gist (a)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE TABLE u (a json UNIQUE)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE TABLE u (a point PRIMARY KEY)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE INDEX x ON t (a text_ops)", "PGDT2029", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE INDEX x ON t (random())", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE INDEX x ON t (to_char(c, 'YYYY'))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE INDEX x ON t (a) WHERE c > now()", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE INDEX x ON t (a) WHERE c > CURRENT_DATE", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (a timestamptz, EXCLUDE ((date_part('day', a) + random()) WITH =))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (a text, b text GENERATED ALWAYS AS (a || now()::text) STORED)", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((c::date))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((c::text))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((c::timestamp))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u (('x' || c))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((c + interval '1 day'))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((c > ts1))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((extract(epoch FROM c)))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((d1::text))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((d1::timestamptz))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((b::date))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((b::timestamptz))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((a::money))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((iv::text))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u (((c, iv) OVERLAPS (c, iv)))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((n::text))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((r::text))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((c BETWEEN ts1 AND ts1))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE u (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range); CREATE INDEX x ON u ((ts1 IN (c, c)))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TABLE w (c timestamptz, d1 date, ts1 timestamp, a int, b text, iv interval, n int[], r int4range, g text GENERATED ALWAYS AS (c::text) STORED)", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE INDEX x ON t (sum(a))", "PGDT2031", PostgresErrorCodes.GroupingError),
        ("CREATE TABLE u (a int CHECK (count(*) > 0))", "PGDT2031", PostgresErrorCodes.GroupingError),
        ("CREATE TABLE u (a int DEFAULT row_number() OVER ())", "PGDT2031", PostgresErrorCodes.WindowingError),
        ("CREATE INDEX x ON t USING hash (a, b)", "PGDT1034", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE INDEX x ON t USING hash (a) INCLUDE (b)", "PGDT1034", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE UNIQUE INDEX x ON t USING hash (a)", "PGDT1034", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE INDEX x ON t USING gist (r DESC)", "PGDT1034", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE INDEX x ON t USING gin (j NULLS LAST)", "PGDT1034", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE TABLE u (a int[], EXCLUDE USING gin (a WITH &&))", "PGDT1034", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE INDEX x ON t (a) WITH (nothing = 1)", "PGDT1035", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE INDEX x ON t USING hash (a) WITH (fastupdate = off)", "PGDT1035", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE INDEX x ON t (a) INCLUDE ((a + 1))", "PGDT1037", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE INDEX x ON t (a) INCLUDE (b DESC)", "PGDT1037", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE INDEX x ON t ((a + (SELECT 1)))", "PGDT2024", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE UNIQUE INDEX x ON t (a) WHERE a > 0; CREATE TABLE u (a int REFERENCES t (a))", "PGDT2019", PostgresErrorCodes.InvalidForeignKey),
        ("CREATE UNIQUE INDEX x ON t ((a + 0)); CREATE TABLE u (a int REFERENCES t (a))", "PGDT2019", PostgresErrorCodes.InvalidForeignKey),
        ("CREATE INDEX x ON t (a); CREATE TABLE u (a int REFERENCES t (a))", "PGDT2019", PostgresErrorCodes.InvalidForeignKey),
        ("COMMENT ON INDEX x IS 'c'", "PGDT2003", PostgresErrorCodes.UndefinedTable),
        ("CREATE INDEX x ON t (a, b, a COLLATE \"C\")", "PGDT2017", PostgresErrorCodes.DatatypeMismatch),
    ];

    private static readonly (string Script, string Code)[] Strict =
    [
        ("CREATE INDEX x ON t (a); ALTER INDEX x SET (fillfactor = 50)", "PGDT1015"),
        ("CREATE MATERIALIZED VIEW m AS SELECT 1 AS a; CREATE INDEX x ON m (a)", "PGDT1016"),
    ];

    private static readonly string[] Newer =
    [
        "CREATE TABLE u (a int4range, r int4range, x int, PRIMARY KEY (a, r WITHOUT OVERLAPS) INCLUDE (x) WITH (buffering = off))",
        "CREATE TABLE u (a int4range, r int4range, UNIQUE (a, r WITHOUT OVERLAPS)); CREATE TABLE w (a int4range, r int4range, FOREIGN KEY (a, PERIOD r) REFERENCES u (a, PERIOD r))",
        "CREATE EXTENSION btree_gist; CREATE TABLE u (a int, r int4range, PRIMARY KEY (a, r WITHOUT OVERLAPS)); CREATE TABLE w (a int, r int4range, FOREIGN KEY (a, PERIOD r) REFERENCES u)",
    ];

    [Theory, PostgresVersionData]
    public Task Pgdt_and_postgresql_agree(int version) => Oracle.AgreeAsync(
        postgres,
        version,
        Valid.Concat(version >= 18 ? Newer : []).Select(script => Table + script),
        Invalid.Concat(version >= 18 ? [] : Newer.Select(script => (script, "PGDT1026", PostgresErrorCodes.SyntaxError)))
            .Concat(version < 18 ? [] :
            [
                ("CREATE TABLE u (r int4range, UNIQUE (r WITHOUT OVERLAPS))", "PGDT1030", PostgresErrorCodes.SyntaxError),
                ("CREATE TABLE u (a int4range, r int4range, UNIQUE (a, r WITHOUT OVERLAPS)); CREATE TABLE w (a int4range, r int4range, FOREIGN KEY (a, r) REFERENCES u (a, r))", "PGDT2019", PostgresErrorCodes.InvalidForeignKey),
                ("CREATE TABLE u (a int4range, r int4range, UNIQUE (a, r)); CREATE TABLE w (a int4range, r int4range, FOREIGN KEY (a, PERIOD r) REFERENCES u (a, PERIOD r))", "PGDT2019", PostgresErrorCodes.InvalidForeignKey),
                ("CREATE TABLE u (a int, r int4range, PRIMARY KEY (a, r WITHOUT OVERLAPS))", "PGDT2028", PostgresErrorCodes.UndefinedObject),
            ]).Select(item => (Table + item.Item1, item.Item2, item.Item3)),
        Strict.Select(item => (Table + item.Script, item.Code)));
}
