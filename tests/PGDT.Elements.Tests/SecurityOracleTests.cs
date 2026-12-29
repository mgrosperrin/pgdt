namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about owners, privileges and policies, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class SecurityOracleTests(PostgresFixture postgres)
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TYPE mood AS ENUM ('sad', 'happy');
        CREATE TYPE pair AS (a int, b int);
        CREATE TYPE span AS RANGE (subtype = int4);
        CREATE DOMAIN positive AS int CHECK (VALUE > 0);
        CREATE SEQUENCE s;
        CREATE TABLE t (id int PRIMARY KEY, name text, m mood, who text DEFAULT current_user);
        CREATE TABLE u (id int, team text);
        CREATE SEQUENCE owned OWNED BY u.id;
        CREATE VIEW v AS SELECT id, name FROM t;
        CREATE MATERIALIZED VIEW mv AS SELECT 1 AS a;
        CREATE FUNCTION f(a int) RETURNS boolean LANGUAGE sql STABLE AS 'SELECT a > 0';
        CREATE FUNCTION g(a int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION g(a text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE p(a int) LANGUAGE sql AS 'SELECT 1';
        ALTER TABLE t ENABLE ROW LEVEL SECURITY;
        CREATE TABLE parts (a int, b int) PARTITION BY RANGE (a);
        CREATE TABLE part PARTITION OF parts DEFAULT;

        """;

    private static readonly string[] Valid =
    [
        "ALTER SCHEMA app OWNER TO app_owner",
        "CREATE SCHEMA other AUTHORIZATION app_owner",
        "CREATE SCHEMA AUTHORIZATION app_owner",
        "ALTER TABLE t OWNER TO app_owner",
        "ALTER TABLE v OWNER TO \"Sales Team\"",
        "ALTER TABLE mv OWNER TO app_owner",
        "ALTER TABLE s OWNER TO app_owner",
        "ALTER VIEW v OWNER TO app_owner",
        "ALTER MATERIALIZED VIEW mv OWNER TO app_owner",
        "ALTER SEQUENCE s OWNER TO app_owner",
        "ALTER TYPE mood OWNER TO app_owner; ALTER TYPE pair OWNER TO app_owner; ALTER TYPE span OWNER TO app_owner",
        "ALTER TYPE positive OWNER TO app_owner",
        "ALTER DOMAIN positive OWNER TO app_owner",
        "ALTER FUNCTION f(int) OWNER TO app_owner",
        "ALTER FUNCTION f OWNER TO app_owner",
        "ALTER PROCEDURE p(int) OWNER TO app_owner",
        "ALTER ROUTINE p OWNER TO app_owner; ALTER ROUTINE g(text) OWNER TO app_owner",
        "GRANT SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER ON t TO app_reader",
        "GRANT ALL ON t TO app_reader, app_writer",
        "GRANT ALL ON s TO app_reader",
        "GRANT ALL ON s, t TO app_reader WITH GRANT OPTION",
        "REVOKE ALL ON s FROM PUBLIC",
        "GRANT USAGE ON s TO app_reader",
        "GRANT SELECT, USAGE ON TABLE s TO app_reader",
        "GRANT ALL PRIVILEGES ON TABLE t, u, v, mv TO PUBLIC",
        "GRANT SELECT ON t TO app_reader WITH GRANT OPTION",
        "GRANT SELECT ON t TO GROUP app_reader",
        "GRANT SELECT ON t TO pg_monitor",
        "GRANT SELECT ON s TO app_reader",
        "GRANT USAGE, SELECT, UPDATE ON SEQUENCE s TO app_reader",
        "GRANT USAGE ON SEQUENCE owned TO app_reader",
        "GRANT USAGE, CREATE ON SCHEMA app TO app_reader",
        "CREATE SCHEMA IF NOT EXISTS public; GRANT USAGE ON SCHEMA public TO app_reader",
        "GRANT EXECUTE ON FUNCTION f(int), g(int) TO app_reader",
        "GRANT EXECUTE ON FUNCTION f TO app_reader",
        "GRANT ALL ON PROCEDURE p TO app_reader",
        "GRANT EXECUTE ON ROUTINE p, f TO app_reader",
        "GRANT USAGE ON TYPE mood, pair, span TO app_reader",
        "GRANT USAGE ON TYPE positive TO app_reader",
        "GRANT USAGE ON DOMAIN positive TO app_reader",
        "GRANT SELECT (id, name), UPDATE (name), INSERT ON t TO app_reader",
        "GRANT ALL (id) ON t TO app_reader",
        "GRANT SELECT (id) ON v TO app_reader",
        "GRANT SELECT (a) ON mv TO app_reader",
        "REVOKE EXECUTE ON FUNCTION f(int) FROM PUBLIC",
        "REVOKE ALL ON TYPE mood FROM PUBLIC",
        "CREATE SCHEMA IF NOT EXISTS public; REVOKE USAGE ON SCHEMA public FROM PUBLIC",
        "REVOKE DELETE ON t FROM app_reader",
        "REVOKE SELECT (id) ON t FROM app_reader",
        "REVOKE SELECT ON t FROM app_reader RESTRICT",
        "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO app_reader",
        "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner, app_writer IN SCHEMA app, public GRANT SELECT, INSERT ON TABLES TO app_reader, PUBLIC",
        "ALTER DEFAULT PRIVILEGES FOR USER app_owner GRANT USAGE ON SEQUENCES TO app_reader WITH GRANT OPTION",
        "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC",
        "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner REVOKE EXECUTE ON ROUTINES FROM PUBLIC",
        "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner REVOKE USAGE ON TYPES FROM PUBLIC",
        "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT ALL ON SCHEMAS TO app_reader",
        "ALTER TABLE u ENABLE ROW LEVEL SECURITY, FORCE ROW LEVEL SECURITY",
        "ALTER TABLE u DISABLE ROW LEVEL SECURITY, NO FORCE ROW LEVEL SECURITY",
        "ALTER TABLE part ENABLE ROW LEVEL SECURITY",
        "GRANT SELECT ON t TO app_reader; GRANT INSERT ON t TO app_reader; GRANT SELECT, INSERT ON t TO app_reader",
        "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO app_reader; ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT INSERT ON TABLES TO app_reader",
        "CREATE POLICY x ON t",
        "CREATE POLICY x ON t USING (true); CREATE POLICY y ON t AS RESTRICTIVE USING (id > 0)",
        "CREATE POLICY x ON t FOR SELECT TO app_reader, app_writer USING (who = current_user)",
        "CREATE POLICY x ON t FOR INSERT TO PUBLIC WITH CHECK (f(id))",
        "CREATE POLICY x ON t FOR UPDATE USING (m = 'sad') WITH CHECK (m <> 'happy')",
        "CREATE POLICY x ON t FOR DELETE USING (t.id = 1 AND public.t.name IS NOT NULL)",
        "CREATE POLICY x ON t USING (EXISTS (SELECT FROM u WHERE u.id = t.id AND u.team = name))",
        "CREATE POLICY x ON t USING (id IN (SELECT id FROM v))",
        "CREATE POLICY x ON t USING (who = current_setting('app.user', true))",
        "CREATE POLICY x ON t USING (pg_has_role(who, 'MEMBER')); COMMENT ON POLICY x ON t IS 'x'",
        "CREATE POLICY x ON t USING (t IS NOT NULL)",
        "CREATE POLICY x ON t TO \"Sales Team\" USING (ctid IS NOT NULL)",
        "CREATE POLICY x ON t; CREATE POLICY x ON u; ALTER TABLE u ENABLE ROW LEVEL SECURITY",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("ALTER TABLE missing OWNER TO app_owner", "PGDT2003", "42P01"),
        ("ALTER VIEW t OWNER TO app_owner", "PGDT2003", "42809"),
        ("ALTER SEQUENCE t OWNER TO app_owner", "PGDT2003", "42809"),
        ("ALTER DOMAIN mood OWNER TO app_owner", "PGDT2003", "42809"),
        ("ALTER FUNCTION p(int) OWNER TO app_owner", "PGDT2003", "42809"),
        ("ALTER FUNCTION g OWNER TO app_owner", "PGDT2003", "42725"),
        ("ALTER SCHEMA missing OWNER TO app_owner", "PGDT2003", "3F000"),
        ("ALTER TABLE t OWNER TO nobody_knows", "PGDT2072", "42704"),
        ("ALTER SEQUENCE owned OWNER TO app_owner", "PGDT2073", "0A000"),
        ("GRANT SELECT ON missing TO app_reader", "PGDT2003", "42P01"),
        ("GRANT SELECT ON t TO nobody_knows", "PGDT2072", "42704"),
        ("GRANT EXECUTE ON t TO app_reader", "PGDT1056", "0LP01"),
        ("GRANT reading ON t TO app_reader", "PGDT1056", "42601"),
        ("GRANT USAGE ON t TO app_reader", "PGDT1056", "0LP01"),
        ("GRANT SELECT ON FUNCTION f(int) TO app_reader", "PGDT1056", "0LP01"),
        ("GRANT SELECT ON SCHEMA app TO app_reader", "PGDT1056", "0LP01"),
        ("GRANT DELETE ON SEQUENCE s TO app_reader", "PGDT1056", "0LP01"),
        ("GRANT DELETE (id) ON t TO app_reader", "PGDT1056", "0LP01"),
        ("GRANT SELECT (missing) ON t TO app_reader", "PGDT2003", "42703"),
        ("GRANT SELECT ON t TO PUBLIC WITH GRANT OPTION", "PGDT1057", "0LP01"),
        ("GRANT EXECUTE ON FUNCTION missing(int) TO app_reader", "PGDT2003", "42883"),
        ("GRANT EXECUTE ON FUNCTION p(int) TO app_reader", "PGDT2003", "42809"),
        ("GRANT USAGE ON DOMAIN mood TO app_reader", "PGDT2003", "42809"),
        ("GRANT USAGE ON TYPE missing TO app_reader", "PGDT2003", "42704"),
        ("GRANT SELECT ON SEQUENCE t TO app_reader", "PGDT2003", "42809"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE nobody_knows GRANT SELECT ON TABLES TO app_reader", "PGDT2072", "42704"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT EXECUTE ON TABLES TO app_reader", "PGDT1056", "0LP01"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA app GRANT USAGE ON SCHEMAS TO app_reader", "PGDT1059", "0LP01"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA missing GRANT SELECT ON TABLES TO app_reader", "PGDT2005", "3F000"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO PUBLIC WITH GRANT OPTION", "PGDT1057", "0LP01"),
        ("ALTER TABLE v ENABLE ROW LEVEL SECURITY", "PGDT2003", "42809"),
        ("CREATE POLICY x ON v", "PGDT2008", "42809"),
        ("CREATE POLICY x ON missing", "PGDT2003", "42P01"),
        ("CREATE POLICY x ON t; CREATE POLICY x ON t", "PGDT2002", "42710"),
        ("CREATE POLICY x ON t TO nobody_knows", "PGDT2072", "42704"),
        ("CREATE POLICY x ON t FOR INSERT USING (true)", "PGDT1061", "42601"),
        ("CREATE POLICY x ON t FOR SELECT WITH CHECK (true)", "PGDT1061", "42601"),
        ("CREATE POLICY x ON t FOR DELETE WITH CHECK (true)", "PGDT1061", "42601"),
        ("CREATE POLICY x ON t USING (missing > 1)", "PGDT2036", "42703"),
        ("CREATE POLICY x ON t USING (u.id > 1)", "PGDT2045", "42P01"),
        ("CREATE POLICY x ON t USING (missing(id))", "PGDT2011", "42883"),
        ("CREATE POLICY x ON t USING (id IN (SELECT id FROM missing))", "PGDT2014", "42P01"),
        ("CREATE POLICY x ON t USING (m = 'angry')", "PGDT2034", "22P02"),
        ("CREATE POLICY x ON t USING (EXISTS (SELECT FROM u JOIN t ON true WHERE id = 1))", "PGDT2035", "42702"),
        ("COMMENT ON POLICY missing ON t IS 'x'", "PGDT2003", "42704"),
        ("GRANT app_owner TO nobody_knows", "PGDT1009", "42704"),
    ];

    private static readonly (string Script, string Code)[] Strict =
    [
        // These depend on who deploys.
        ("ALTER TABLE t OWNER TO CURRENT_USER", "PGDT1018"),
        ("ALTER TABLE t OWNER TO SESSION_USER", "PGDT1018"),
        ("GRANT SELECT ON t TO CURRENT_ROLE", "PGDT1018"),
        ("ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO app_reader", "PGDT1058"),
        ("CREATE POLICY x ON t TO CURRENT_USER USING (true)", "PGDT1018"),

        // PostgreSQL only warns that an index has the owner of its table.
        ("ALTER TABLE t_pkey OWNER TO app_owner", "PGDT2003"),

        // Only the objects of the day would have the privilege.
        ("GRANT SELECT ON ALL TABLES IN SCHEMA public TO app_reader", "PGDT1021"),
        ("GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO app_reader", "PGDT1021"),

        // The order of the statements means nothing.
        ("GRANT SELECT ON t TO app_reader; REVOKE SELECT ON t FROM app_reader", "PGDT2004"),
        ("GRANT ALL ON t TO app_reader; REVOKE DELETE ON t FROM app_reader", "PGDT2004"),
        ("ALTER TABLE t OWNER TO app_owner; ALTER TABLE t OWNER TO app_writer", "PGDT2004"),
        ("CREATE SCHEMA other AUTHORIZATION app_owner; ALTER SCHEMA other OWNER TO app_writer", "PGDT2004"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO app_reader; ALTER DEFAULT PRIVILEGES FOR ROLE app_owner REVOKE SELECT ON TABLES FROM app_reader", "PGDT2004"),

        ("GRANT SELECT ON t TO app_reader; GRANT SELECT ON t TO app_reader WITH GRANT OPTION", "PGDT2004"),

        // PostgreSQL only warns, and gives nothing.
        ("GRANT DELETE ON s TO app_reader", "PGDT1056"),

        // A role belongs to the server.
        ("GRANT app_owner TO app_reader", "PGDT1009"),
        ("CREATE ROLE other", "PGDT1009"),

        // PostgreSQL gives the privilege as the owner anyway, or asks who runs the script.
        ("GRANT SELECT ON t TO app_reader GRANTED BY CURRENT_USER", "PGDT1021"),
        ("REVOKE GRANT OPTION FOR SELECT ON t FROM app_reader", "PGDT1021"),
        ("REVOKE SELECT ON t FROM app_reader CASCADE", "PGDT1021"),

        // PostgreSQL accepts it and changes nothing.
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA app REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC", "PGDT1060"),
        ("CREATE POLICY x ON u USING (true)", "PGDT2074"),
        ("CREATE POLICY x ON t USING (id IN (SELECT id FROM t))", "PGDT2075"),
    ];

    /// <summary>What a version has added, with the version.</summary>
    private static readonly (string Script, int Since, string SqlState)[] Newer =
    [
        ("GRANT MAINTAIN ON t TO app_reader", 17, "42601"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT MAINTAIN ON TABLES TO app_reader", 17, "42601"),
        ("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON LARGE OBJECTS TO app_reader", 18, "42601"),
    ];

    [Theory]
    [PostgresVersionData]
    public Task PGDT_and_PostgreSQL_agree(int version) => Oracle.AgreeAsync(
        postgres,
        version,
        Valid.Concat(Newer.Where(item => version >= item.Since).Select(item => item.Script)).Select(script => Objects + script),
        Invalid.Concat(Newer.Where(item => version < item.Since).Select(item => (item.Script, Code: "PGDT1026", item.SqlState))).Select(item => (Objects + item.Script, item.Code, item.SqlState)),
        Strict.Select(item => (Objects + item.Script, item.Code)));
}
