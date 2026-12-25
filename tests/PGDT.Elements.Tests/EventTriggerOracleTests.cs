namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about event triggers, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class EventTriggerOracleTests(PostgresFixture postgres)
{
    private const string Objects = """
        CREATE FUNCTION f() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN END';
        CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION with_default(a int DEFAULT 1) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION number() RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE EVENT TRIGGER known ON sql_drop EXECUTE FUNCTION f();

        """;

    private static readonly string[] Valid =
    [
        "CREATE EVENT TRIGGER x ON ddl_command_start EXECUTE FUNCTION f()",
        "CREATE EVENT TRIGGER x ON ddl_command_end WHEN TAG IN ('create table', 'DROP TABLE') EXECUTE PROCEDURE public.f()",
        "CREATE EVENT TRIGGER x ON table_rewrite EXECUTE FUNCTION f()",
        "CREATE EVENT TRIGGER \"X y\" ON \"sql_drop\" EXECUTE FUNCTION f(); ALTER EVENT TRIGGER \"X y\" DISABLE",
        "ALTER EVENT TRIGGER known ENABLE REPLICA; COMMENT ON EVENT TRIGGER known IS 'x'",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE EVENT TRIGGER x ON ddl_command EXECUTE FUNCTION f()", "PGDT1062", "42601"),
        ("CREATE EVENT TRIGGER x ON \"SQL_DROP\" EXECUTE FUNCTION f()", "PGDT1062", "42601"),
        ("CREATE EVENT TRIGGER x ON sql_drop WHEN name IN ('a') EXECUTE FUNCTION f()", "PGDT1062", "42601"),
        ("CREATE EVENT TRIGGER x ON sql_drop WHEN tag IN ('DROP TABLE') AND tag IN ('DROP VIEW') EXECUTE FUNCTION f()", "PGDT1062", "42601"),
        ("CREATE EVENT TRIGGER x ON sql_drop EXECUTE FUNCTION nothing()", "PGDT2011", "42883"),
        ("CREATE EVENT TRIGGER x ON sql_drop EXECUTE FUNCTION with_default()", "PGDT2011", "42883"),
        ("CREATE EVENT TRIGGER x ON sql_drop EXECUTE FUNCTION number()", "PGDT2076", "42P17"),
        ("CREATE EVENT TRIGGER known ON sql_drop EXECUTE FUNCTION f()", "PGDT2002", "42710"),
        ("ALTER EVENT TRIGGER nothing DISABLE", "PGDT2003", "42704"),
        ("COMMENT ON EVENT TRIGGER nothing IS 'x'", "PGDT2003", "42704"),
        ("ALTER EVENT TRIGGER nothing OWNER TO postgres", "PGDT2003", "42704"),
    ];

    [Theory, PostgresVersionData]
    public Task What_PGDT_refuses_PostgreSQL_refuses_too(int version)
    {
        const string Login = "CREATE EVENT TRIGGER x ON login EXECUTE FUNCTION f()";
        IEnumerable<string> valid = version >= 17 ? Valid.Append(Login) : Valid;
        var invalid = Invalid.Append(version >= 17 ? ("CREATE EVENT TRIGGER x ON login WHEN tag IN ('DROP TABLE') EXECUTE FUNCTION f()", "PGDT1062", "0A000") : (Login, "PGDT1026", "42601"));
        return Oracle.AgreeAsync(postgres, version, valid.Select(script => Objects + script), invalid.Select(item => (Objects + item.Item1, item.Item2, item.Item3)), []);
    }
}
