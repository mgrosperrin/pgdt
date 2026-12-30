namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about collations, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class CollationOracleTests(PostgresFixture postgres)
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE COLLATION german (PROVIDER = icu, LOCALE = 'de-DE');
        CREATE COLLATION app.german (PROVIDER = icu, LOCALE = 'de-DE');
        CREATE TABLE t (id int, name text COLLATE german);

        """;

    private static readonly string[] Valid =
    [
        "CREATE COLLATION x (LOCALE = 'C')",
        "CREATE COLLATION x (LOCALE = \"POSIX\")",
        "create collation x (locale = 'C')",
        "CREATE COLLATION x (LC_COLLATE = 'C', LC_CTYPE = 'C')",
        "CREATE COLLATION x (LC_CTYPE = 'POSIX', LC_COLLATE = 'C')",
        "CREATE COLLATION x (PROVIDER = libc, LOCALE = 'C.utf8')",
        "CREATE COLLATION x (PROVIDER = LIBC, LOCALE = 'C')",
        "CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en')",
        "CREATE COLLATION x (PROVIDER = 'icu', LOCALE = 'en-US-u-kn')",
        "CREATE COLLATION x (PROVIDER = ICU, LOCALE = 'fr_FR')",
        "CREATE COLLATION x (PROVIDER = icu, LOCALE = 'de@colStrength=secondary')",
        "CREATE COLLATION x (PROVIDER = icu, LOCALE = '')",
        "CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en', DETERMINISTIC = false)",
        "CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en', DETERMINISTIC = 0)",
        "CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en', DETERMINISTIC = 'off')",
        "CREATE COLLATION x (LOCALE = 'C', DETERMINISTIC)",
        "CREATE COLLATION x (LOCALE = 'C', DETERMINISTIC = true)",
        "CREATE COLLATION x (LOCALE = 'C', DETERMINISTIC = on)",
        "CREATE COLLATION IF NOT EXISTS x (LOCALE = 'C')",
        "CREATE COLLATION app.x (LOCALE = 'C')",
        "CREATE COLLATION \"X y\" (LOCALE = 'C'); COMMENT ON COLLATION \"X y\" IS 'x'",
        "COMMENT ON COLLATION german IS 'x'; COMMENT ON COLLATION app.german IS 'y'",
        "ALTER COLLATION german OWNER TO app_owner; ALTER COLLATION app.german OWNER TO \"Sales Team\"",
        "CREATE TABLE x (a text COLLATE german, b varchar(5) COLLATE app.german, c text[] COLLATE public.german, d text COLLATE \"C\")",
        "CREATE INDEX ON t (name COLLATE app.german)",
        "CREATE INDEX ON t ((name || 'x') COLLATE app.german)",
        "CREATE VIEW v AS SELECT name COLLATE app.german AS n FROM t ORDER BY name COLLATE german",
        "CREATE DOMAIN d AS text COLLATE german CHECK (VALUE > 'a' COLLATE app.german)",
        "CREATE TYPE p AS (a text COLLATE german)",
        "CREATE TYPE r AS RANGE (SUBTYPE = text, COLLATION = app.german)",
        "CREATE FUNCTION f(a text) RETURNS boolean LANGUAGE sql AS $$ SELECT a < 'b' COLLATE german $$",
        "CREATE FUNCTION f() RETURNS void LANGUAGE plpgsql AS $$ DECLARE a text COLLATE german; BEGIN a := 'x' COLLATE app.german; END $$",
        "CREATE TABLE x (a text COLLATE german) PARTITION BY RANGE (a COLLATE app.german)",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE COLLATION german (LOCALE = 'C')", "PGDT2002", "42710"),
        ("CREATE COLLATION nowhere.x (LOCALE = 'C')", "PGDT2005", "3F000"),
        ("CREATE COLLATION x (PROVIDER = icu)", "PGDT1062", "42P17"),
        ("CREATE COLLATION x (LC_COLLATE = 'C')", "PGDT1062", "42P17"),
        ("CREATE COLLATION x (LC_CTYPE = 'C')", "PGDT1062", "42P17"),
        ("CREATE COLLATION x (DETERMINISTIC = true)", "PGDT1062", "42P17"),
        ("CREATE COLLATION x (LOCALE = 'C', LC_CTYPE = 'C')", "PGDT1062", "42601"),
        ("CREATE COLLATION x (LOCALE = 'C', LC_COLLATE = 'C', LC_CTYPE = 'C')", "PGDT1062", "42601"),
        ("CREATE COLLATION x (PROVIDER = icu, LC_COLLATE = 'en', LC_CTYPE = 'en')", "PGDT1062", "42P17"),
        ("CREATE COLLATION x (LOCALE = 'C', LOCALE = 'C')", "PGDT1019", "42601"),
        ("CREATE COLLATION x (LANGUAGE = 'C')", "PGDT1062", "42601"),
        ("CREATE COLLATION x (\"LOCALE\" = 'C')", "PGDT1062", "42601"),
        ("CREATE COLLATION x (LOCALE)", "PGDT1062", "42601"),
        ("CREATE COLLATION x (PROVIDER = other, LOCALE = 'C')", "PGDT1062", "42P17"),
        ("CREATE COLLATION x (LOCALE = 'C', DETERMINISTIC = false)", "PGDT1062", "0A000"),
        ("CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en', DETERMINISTIC = maybe)", "PGDT1062", "42601"),
        ("CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en', DETERMINISTIC = 2)", "PGDT1062", "42601"),
        ("COMMENT ON COLLATION public.nothing IS 'x'", "PGDT2003", "42704"),
        ("ALTER COLLATION public.nothing OWNER TO app_owner", "PGDT2003", "42704"),
        ("ALTER COLLATION app.german OWNER TO nobody", "PGDT2072", "42704"),
        ("CREATE TABLE x (a text COLLATE public.nothing)", "PGDT2013", "42704"),
        ("CREATE TABLE x (a int COLLATE german)", "PGDT2017", "42804"),
        ("CREATE INDEX ON t (name COLLATE app.nothing)", "PGDT2013", "42704"),
        ("CREATE VIEW v AS SELECT name COLLATE app.nothing AS n FROM t", "PGDT2013", "42704"),
        ("CREATE DOMAIN d AS text COLLATE app.nothing", "PGDT2013", "42704"),
        ("CREATE TYPE p AS (a text COLLATE app.nothing)", "PGDT2013", "42704"),
        ("CREATE TYPE r AS RANGE (SUBTYPE = text, COLLATION = app.nothing)", "PGDT2013", "42704"),
        ("CREATE TYPE r AS RANGE (SUBTYPE = '')", "PGDT1043", "42704"),
        ("CREATE TYPE r AS RANGE (SUBTYPE = text, COLLATION = '')", "PGDT1043", "42704"),
        ("CREATE FUNCTION f() RETURNS void LANGUAGE plpgsql AS $$ DECLARE a text COLLATE app.nothing; BEGIN END $$", "PGDT2013", "42704"),
    ];

    private static readonly (string Script, string Code)[] Strict =
    [
        ("CREATE COLLATION x FROM \"C\"", "PGDT1021"),
        ("CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en', VERSION = '1')", "PGDT1021"),
    ];

    [Theory, PostgresVersionData]
    public Task What_PGDT_refuses_PostgreSQL_refuses_too(int version)
    {
        IEnumerable<string> valid = Valid;
        IEnumerable<(string, string, string)> invalid = Invalid;
        const string Rules = "CREATE COLLATION x (PROVIDER = icu, LOCALE = 'en', RULES = '&a < g')";
        const string Builtin = "CREATE COLLATION x (PROVIDER = builtin, LOCALE = 'C.UTF-8')";
        const string Fast = "CREATE COLLATION x (PROVIDER = builtin, LOCALE = 'PG_UNICODE_FAST')";
        (valid, invalid) = version >= 16
            ? (valid.Append(Rules), invalid.Append(("CREATE COLLATION x (LOCALE = 'C', RULES = '&a < g')", "PGDT1062", "42P17")))
            : (valid, invalid.Append((Rules, "PGDT1026", "42601")));
        (valid, invalid) = version >= 17
            ? (valid.Concat([Builtin, Builtin.Replace("-8", "8", StringComparison.Ordinal)]), invalid.Append(("CREATE COLLATION x (PROVIDER = builtin, LOCALE = 'en')", "PGDT1062", "42809")))
            : (valid, invalid.Append((Builtin, "PGDT1026", "42P17")));
        (valid, invalid) = version >= 18 ? (valid.Append(Fast), invalid) : (valid, invalid.Append((Fast, "PGDT1026", version == 17 ? "42809" : "42P17")));
        return Oracle.AgreeAsync(
            postgres, version, valid.Select(script => Objects + script), invalid.Select(item => (Objects + item.Item1, item.Item2, item.Item3)), Strict.Select(item => (Objects + item.Script, item.Code)));
    }
}
