using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about types and domains, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class TypeOracleTests(PostgresFixture postgres)
{
    private static readonly string Long = new('x', 64);

    private static readonly string[] Valid =
    [
        "CREATE TYPE e AS ENUM ('a', 'b')",
        "CREATE TYPE e AS ENUM ()",
        "CREATE TYPE e AS ENUM ('it''s', 'A', 'a', '', 'é', ' '); COMMENT ON TYPE e IS 'c'",
        "CREATE SCHEMA s; CREATE TYPE s.e AS ENUM ('a'); CREATE TABLE s.t (a s.e, b s.e[], c s.e DEFAULT 'a', d s.e[] DEFAULT '{a}', CHECK (a <> 'a'), CHECK (a = ANY (b)))",
        "CREATE TYPE e AS ENUM ('a', 'b'); CREATE TABLE t (a e, b _e, c public.e); CREATE INDEX x ON t (a); CREATE UNIQUE INDEX y ON t (b); CREATE INDEX z ON t (a) WHERE a = 'a'; CREATE INDEX q ON t USING hash (a)",
        "CREATE TYPE e AS ENUM ('a', 'b'); CREATE TABLE t (a e PRIMARY KEY); CREATE TABLE u (a e REFERENCES t)",
        "CREATE TYPE e AS ENUM ('a', 'b'); CREATE TABLE t (a e, b text GENERATED ALWAYS AS (CASE a WHEN 'a' THEN 'x' ELSE 'y' END) STORED)",
        "CREATE TYPE c AS ()",
        "CREATE TYPE c AS (a int, b text COLLATE \"C\", d numeric(5, 2)[]); COMMENT ON COLUMN c.a IS 'c'; COMMENT ON TYPE c IS 'd'",
        "CREATE TYPE c AS (a int, b text); CREATE TYPE d AS (x c, y c[]); CREATE TABLE t (z d, w d[], CHECK ((z).x IS NOT NULL), CHECK (((z).x).a > 0))",
        "CREATE TYPE c AS (a int, b text); CREATE TABLE t (z c DEFAULT ROW(1, 'x'), y c DEFAULT '(1,x)', PRIMARY KEY (z)); CREATE INDEX x ON t (((z).a))",
        "CREATE TABLE t (a int); CREATE TYPE c AS (r t, s t[]); CREATE TABLE u (x t, y c)",
        "CREATE TYPE r AS RANGE (SUBTYPE = float8)",
        "CREATE TYPE r AS RANGE (subtype = float8, subtype_diff = float8mi); COMMENT ON TYPE r IS 'c'",
        "CREATE TYPE r AS RANGE (SUBTYPE = text, COLLATION = \"C\", SUBTYPE_OPCLASS = text_pattern_ops)",
        "CREATE TYPE r AS RANGE (SUBTYPE = pg_catalog.time, MULTIRANGE_TYPE_NAME = many); CREATE TABLE t (a r, b many, c r[], d many[])",
        "CREATE TYPE floatrange AS RANGE (SUBTYPE = float8); CREATE TABLE t (a floatrange DEFAULT floatrange(1, 2), b floatmultirange, CHECK (a && floatrange(0, 9, '[]')), CHECK (b @> 1.5::float8), EXCLUDE USING gist (a WITH &&))",
        "CREATE TYPE r AS RANGE (SUBTYPE = numeric(5, 2)); CREATE TABLE t (a r CHECK (lower(a) > 0), b r_multirange DEFAULT r_multirange(r(1, 2)))",
        "CREATE TYPE e AS ENUM ('a', 'b'); CREATE TYPE r AS RANGE (SUBTYPE = e); CREATE TYPE q AS RANGE (SUBTYPE = r)",
        "CREATE DOMAIN d AS int",
        "CREATE DOMAIN d AS varchar(5) COLLATE \"C\" DEFAULT 'x' NOT NULL CHECK (VALUE <> '') CONSTRAINT q CHECK (length(VALUE) < 4); COMMENT ON TYPE d IS 'c'; COMMENT ON CONSTRAINT q ON DOMAIN d IS 'c3'",
        "CREATE DOMAIN d AS text NULL CHECK (VALUE ~ '^[a-z]+$'); CREATE DOMAIN f AS d CHECK (VALUE <> 'x') NOT NULL; CREATE TABLE t (a d, b f DEFAULT 'y', c d[], CHECK (a <> 'z'))",
        "CREATE DOMAIN d AS int CHECK (VALUE > 0) CHECK (VALUE < 9); COMMENT ON CONSTRAINT d_check1 ON DOMAIN d IS 'c'; COMMENT ON DOMAIN d IS 'c'",
        "CREATE DOMAIN d AS int CHECK (value > 0 AND \"value\" < 9)",
        "CREATE DOMAIN d AS int[] CHECK (array_length(VALUE, 1) = 2); CREATE TABLE t (a d DEFAULT '{1,2}', b d[])",
        "CREATE DOMAIN d AS int DEFAULT 1; CREATE DOMAIN f AS d; CREATE DOMAIN g AS d DEFAULT NULL; CREATE TABLE t (a d DEFAULT NULL, b f)",
        "CREATE DOMAIN d AS int CONSTRAINT d_not_null NOT NULL",
        "CREATE DOMAIN d AS numeric(10, 2) CHECK (VALUE >= 0); CREATE TABLE t (a d, b d GENERATED ALWAYS AS (a * 2) STORED, UNIQUE (a)); CREATE INDEX x ON t ((a + 1)); CREATE INDEX y ON t (a) WHERE a > 10",
        "CREATE TYPE e AS ENUM ('a', 'b'); CREATE DOMAIN d AS e CHECK (VALUE <> 'a'); CREATE TYPE c AS (x d); CREATE DOMAIN f AS c CHECK ((VALUE).x IS NOT NULL)",
        "CREATE TYPE e AS ENUM ('a'); CREATE TABLE date (a e); CREATE TABLE t (b date, c public.date)",
        "CREATE TYPE date AS ENUM ('a'); CREATE TABLE t (b date DEFAULT now(), c public.date DEFAULT 'a')",
        "CREATE TYPE e AS ENUM ('a'); CREATE TABLE u (a e DEFAULT 'a'); CREATE TABLE t (LIKE u INCLUDING ALL)",
        "CREATE DOMAIN a_text AS text; CREATE TABLE t (a a_text COLLATE \"C\"); CREATE INDEX x ON t (a COLLATE \"POSIX\", a text_pattern_ops)",
        "CREATE EXTENSION citext; CREATE DOMAIN email AS citext CHECK (VALUE LIKE '%@%'); CREATE TABLE t (a email UNIQUE, CHECK (a <> 'x'))",
        "CREATE SCHEMA s; CREATE TYPE r AS RANGE (SUBTYPE = int, MULTIRANGE_TYPE_NAME = s.many); CREATE TABLE t (a s.many DEFAULT many(r(1, 2)))",
        "CREATE DOMAIN d AS int; CREATE TABLE t (a d); CREATE INDEX x ON t ((a::text))",
        "CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e, b e GENERATED ALWAYS AS (coalesce(a, 'a'::e)) STORED); CREATE INDEX x ON t ((a = 'a'::e))",
        "CREATE TYPE c AS (a int, b text COLLATE \"C\"); COMMENT ON COLUMN c.a IS 'c'; CREATE TABLE t (x int, LIKE c INCLUDING ALL, y int)",
        "CREATE TYPE e AS ENUM ('a', 'b'); CREATE DOMAIN d AS e DEFAULT 'a'; CREATE TABLE t (a e DEFAULT 'b'::e, b d DEFAULT 'b', CHECK (a IN ('a', 'b')), CHECK (a BETWEEN 'a' AND 'b'), CHECK ('a' = a), CHECK (nullif(a, 'a') IS NULL), CHECK (a::text = 'z'))",
        "CREATE DOMAIN d AS int CHECK (VALUE IN (1, 2, 3)); CREATE DOMAIN f AS text CHECK (VALUE = ANY (ARRAY['a', 'b'])) CHECK (VALUE BETWEEN 'a' AND 'c')",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ($"CREATE TYPE e AS ENUM ('{Long}')", "PGDT1040", PostgresErrorCodes.InvalidName),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TYPE e AS (a int)", "PGDT2002", PostgresErrorCodes.DuplicateObject),
        ("CREATE TYPE e AS ENUM ('a'); CREATE DOMAIN e AS int", "PGDT2002", PostgresErrorCodes.DuplicateObject),
        ("CREATE TABLE e (a int); CREATE TYPE e AS ENUM ('a')", "PGDT2002", PostgresErrorCodes.DuplicateObject),
        ("CREATE SEQUENCE e; CREATE TYPE e AS (a int)", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int); CREATE TYPE r_multirange AS ENUM ('a')", "PGDT2002", PostgresErrorCodes.DuplicateObject),
        ("CREATE TYPE c AS (a int, a text)", "PGDT1041", PostgresErrorCodes.DuplicateColumn),
        ("CREATE TYPE c AS (a nothing)", "PGDT2010", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE c AS (a c)", "PGDT2010", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE c AS (a c[])", "PGDT2010", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE c AS (a anyelement)", "PGDT2032", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE TYPE c AS (a int COLLATE \"C\")", "PGDT2017", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e COLLATE \"C\")", "PGDT2017", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE DOMAIN d AS int; CREATE TABLE t (a d COLLATE \"C\")", "PGDT2017", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE SCHEMA s; CREATE TYPE r AS RANGE (SUBTYPE = int, MULTIRANGE_TYPE_NAME = s.many); CREATE TABLE t (a s.many DEFAULT s.many())", "PGDT2011", PostgresErrorCodes.UndefinedFunction),
        ("CREATE TYPE r AS RANGE (SUBTYPE = nothing)", "PGDT2010", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE r AS RANGE (SUBTYPE = point)", "PGDT2028", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int, SUBTYPE_OPCLASS = nothing_ops)", "PGDT2027", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int, SUBTYPE_OPCLASS = text_ops)", "PGDT2029", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int, SUBTYPE_DIFF = float8mi)", "PGDT2011", PostgresErrorCodes.UndefinedFunction),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int, SUBTYPE_DIFF = nothing)", "PGDT2011", PostgresErrorCodes.UndefinedFunction),
        ("CREATE TYPE r AS RANGE (SUBTYPE_DIFF = float8mi)", "PGDT1043", PostgresErrorCodes.SyntaxError),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int, NOTHING = 1)", "PGDT1043", PostgresErrorCodes.SyntaxError),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int, COLLATION = \"C\")", "PGDT2017", PostgresErrorCodes.WrongObjectType),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int, SUBTYPE_DIFF = int4mi)", "PGDT1043", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE TYPE c AS (a int); CREATE TABLE t (a int, LIKE c)", "PGDT1025", PostgresErrorCodes.DuplicateColumn),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (LIKE e)", "PGDT2014", PostgresErrorCodes.UndefinedTable),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e DEFAULT 'b')", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a text DEFAULT 'A'::e)", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e, CHECK (a <> 'b'))", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e, CHECK (a IN ('a', 'b')))", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e, b e[], CHECK ('b' = ANY (b)))", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e, CHECK (CASE a WHEN 'b' THEN true END))", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e, CHECK (a = ANY (ARRAY['a', 'b']::e[])))", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e[] DEFAULT '{a, b}'::e[])", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE TYPE e AS ENUM ('a'); CREATE DOMAIN d AS e DEFAULT 'b'", "PGDT2034", PostgresErrorCodes.InvalidTextRepresentation),
        ("CREATE DOMAIN d AS nothing", "PGDT2010", PostgresErrorCodes.UndefinedObject),
        ("CREATE DOMAIN d AS d", "PGDT2010", PostgresErrorCodes.UndefinedObject),
        ("CREATE DOMAIN d AS anyelement", "PGDT2032", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE DOMAIN d AS int COLLATE \"C\"", "PGDT2017", PostgresErrorCodes.DatatypeMismatch),
        ("CREATE DOMAIN d AS int DEFAULT 1 DEFAULT 2", "PGDT1042", PostgresErrorCodes.SyntaxError),
        ("CREATE DOMAIN d AS int NULL NOT NULL", "PGDT1042", PostgresErrorCodes.SyntaxError),
        ("CREATE DOMAIN d AS int UNIQUE", "PGDT1042", PostgresErrorCodes.SyntaxError),
        ("CREATE DOMAIN d AS int PRIMARY KEY", "PGDT1042", PostgresErrorCodes.SyntaxError),
        ("CREATE DOMAIN d AS int CHECK (VALUE > 0) NO INHERIT", "PGDT1042", PostgresErrorCodes.InvalidObjectDefinition),
        ("CREATE DOMAIN d AS int CHECK (VALUE > 0) DEFERRABLE", "PGDT1042", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE DOMAIN d AS int CONSTRAINT x CHECK (VALUE > 0) CONSTRAINT x CHECK (VALUE < 9)", "PGDT1027", PostgresErrorCodes.DuplicateObject),
        ("CREATE DOMAIN d AS int CHECK (nothing > 0)", "PGDT2033", PostgresErrorCodes.UndefinedColumn),
        ("CREATE DOMAIN d AS int CHECK (VALUE > (SELECT 1))", "PGDT2024", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE DOMAIN d AS int DEFAULT VALUE", "PGDT2015", PostgresErrorCodes.FeatureNotSupported),
        ("COMMENT ON TYPE e IS 'c'", "PGDT2003", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE e AS ENUM ('a'); COMMENT ON DOMAIN e IS 'c'", "PGDT2003", PostgresErrorCodes.WrongObjectType),
        ("CREATE DOMAIN d AS int; COMMENT ON CONSTRAINT x ON DOMAIN d IS 'c'", "PGDT2003", PostgresErrorCodes.UndefinedObject),
        ("CREATE TYPE c AS (a int); COMMENT ON COLUMN c.b IS 'c'", "PGDT2003", PostgresErrorCodes.UndefinedColumn),
        ("CREATE TYPE c AS (a int); COMMENT ON TABLE c IS 'c'", "PGDT2003", PostgresErrorCodes.WrongObjectType),
        ("CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e); CREATE INDEX x ON t ((a::text))", "PGDT2025", PostgresErrorCodes.InvalidObjectDefinition),
    ];

    private static readonly (string Script, string Code)[] Strict =
    [
        ("CREATE TYPE e", "PGDT1038"),
        ("CREATE TYPE e AS ENUM ('a'); ALTER TYPE e ADD VALUE 'b'", "PGDT1015"),
        ("CREATE DOMAIN d AS int; ALTER DOMAIN d SET NOT NULL", "PGDT1015"),
        ("CREATE DOMAIN d AS int CONSTRAINT x NOT NULL", "PGDT1021"),
        ("CREATE TABLE t (a int); COMMENT ON TYPE t IS 'c'", "PGDT1044"),
        ("CREATE TYPE r AS RANGE (SUBTYPE = int); COMMENT ON TYPE r_multirange IS 'c'", "PGDT1044"),
    ];

    [Theory, PostgresVersionData]
    public Task Pgdt_and_postgresql_agree(int version) => Oracle.AgreeAsync(
        postgres,
        version,
        Valid,
        [
            .. Invalid,
            ("CREATE TYPE e AS ENUM ('a', 'a')", "PGDT1039", version < 19 ? PostgresErrorCodes.UniqueViolation : PostgresErrorCodes.DuplicateObject),
            .. version < 18 ? Array.Empty<(string, string, string)>() : [("CREATE DOMAIN d AS int NOT NULL NOT NULL", "PGDT1042", PostgresErrorCodes.InvalidObjectDefinition)],
        ],
        [.. Strict, ("CREATE SEQUENCE thing; CREATE TYPE thing AS ENUM ('a')", "PGDT2002"), .. version < 18 ? [("CREATE DOMAIN d AS int NOT NULL NOT NULL", "PGDT1042")] : Array.Empty<(string, string)>()]);
}
