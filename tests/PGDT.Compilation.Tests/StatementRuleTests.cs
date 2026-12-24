using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Compilation.Tests;

/// <summary>What a definition script may contain, whatever the element kinds are: here, the toy ones.</summary>
[UnitTest]
public class StatementRuleTests
{
    [Theory]
    [InlineData("CREATE TABEL a ();", "PGDT1001(detail: syntax error at or near \"TABEL\")")]
    [InlineData("CREATE TABLE a (", "PGDT1001(detail: syntax error at end of input)")]
    [InlineData("SELECT 'a\0b';", "PGDT1002()")]
    [InlineData("\\connect shop", "PGDT1004(command: \\connect)")]
    [InlineData("\\i other.sql", "PGDT1004(command: \\i)")]
    [InlineData("\\.", "PGDT1004(command: \\)")]
    [InlineData("INSERT INTO a VALUES (1);", "PGDT1005(statement: INSERT)")]
    [InlineData("WITH x AS (SELECT 1) UPDATE a SET b = 1;", "PGDT1005(statement: UPDATE)")]
    [InlineData("DELETE FROM a;", "PGDT1005(statement: DELETE)")]
    [InlineData("MERGE INTO a USING b ON true WHEN MATCHED THEN DELETE;", "PGDT1005(statement: MERGE)")]
    [InlineData("COPY a FROM STDIN;", "PGDT1005(statement: COPY)")]
    [InlineData("TRUNCATE a;", "PGDT1005(statement: TRUNCATE)")]
    [InlineData("SELECT pg_catalog.set_config('search_path', '', false);", "PGDT1005(statement: SELECT)")]
    [InlineData("(VALUES (1));", "PGDT1005(statement: SELECT)")]
    [InlineData("CALL p();", "PGDT1005(statement: CALL)")]
    [InlineData("vacuum;", "PGDT1005(statement: VACUUM)")]
    [InlineData("REFRESH MATERIALIZED VIEW v;", "PGDT1005(statement: REFRESH)")]
    [InlineData("DO $$ BEGIN END $$;", "PGDT1006()")]
    [InlineData("CREATE TABLE a AS SELECT 1;", "PGDT1007(statement: CREATE TABLE AS)")]
    [InlineData("SELECT 1 INTO a;", "PGDT1007(statement: SELECT INTO)")]
    [InlineData("CREATE TEMP TABLE a ();", "PGDT1008(statement: CREATE TABLE)")]
    [InlineData("CREATE OR REPLACE TEMPORARY VIEW a AS SELECT 1;", "PGDT1008(statement: CREATE VIEW)")]
    [InlineData("CREATE TEMP SEQUENCE a;", "PGDT1008(statement: CREATE SEQUENCE)")]
    [InlineData("SELECT 1 INTO TEMP a;", "PGDT1008(statement: SELECT)")]
    [InlineData("CREATE DATABASE a;", "PGDT1009(statement: CREATE DATABASE)")]
    [InlineData("ALTER DATABASE a SET work_mem = 1;", "PGDT1009(statement: ALTER DATABASE)")]
    [InlineData("COMMENT ON DATABASE a IS 'b';", "PGDT1009(statement: COMMENT ON DATABASE)")]
    [InlineData("ALTER DATABASE a RENAME TO b;", "PGDT1009(statement: ALTER DATABASE)")]
    [InlineData("CREATE ROLE a;", "PGDT1009(statement: CREATE ROLE)")]
    [InlineData("CREATE USER a;", "PGDT1009(statement: CREATE USER)")]
    [InlineData("GRANT a TO b;", "PGDT1009(statement: GRANT)")]
    [InlineData("CREATE TABLESPACE a LOCATION '/a';", "PGDT1009(statement: CREATE TABLESPACE)")]
    [InlineData("ALTER SYSTEM SET work_mem = 1;", "PGDT1009(statement: ALTER SYSTEM)")]
    [InlineData("BEGIN;", "PGDT1010(statement: BEGIN)")]
    [InlineData("COMMIT;", "PGDT1010(statement: COMMIT)")]
    [InlineData("SET search_path = app;", "PGDT1011(statement: SET)")]
    [InlineData("SET LOCAL search_path TO DEFAULT;", "PGDT1011(statement: SET)")]
    [InlineData("SET \"SEARCH_PATH\" = app;", "PGDT1011(statement: SET)")]
    [InlineData("SET SCHEMA 'app';", "PGDT1011(statement: SET)")]
    [InlineData("RESET search_path;", "PGDT1011(statement: RESET)")]
    [InlineData("RESET ALL;", "PGDT1011(statement: RESET)")]
    [InlineData("SET statement_timeout = 0;", "PGDT1012(name: statement_timeout)")]
    [InlineData("SET ROLE a;", "PGDT1012(name: role)")]
    [InlineData("DROP TABLE a;", "PGDT1013(statement: DROP TABLE)")]
    [InlineData("DROP MATERIALIZED VIEW a;", "PGDT1013(statement: DROP MATERIALIZED VIEW)")]
    [InlineData("DROP USER MAPPING FOR a SERVER b;", "PGDT1013(statement: DROP USER MAPPING)")]
    [InlineData("ALTER TABLE a RENAME TO b;", "PGDT1014(statement: ALTER TABLE)")]
    [InlineData("ALTER TABLE a RENAME COLUMN b TO c;", "PGDT1014(statement: ALTER TABLE)")]
    [InlineData("ALTER TYPE a SET SCHEMA b;", "PGDT1014(statement: ALTER TYPE)")]
    [InlineData("ALTER TABLE a ADD b int;", "PGDT1015(statement: ALTER TABLE, create: CREATE TABLE)")]
    [InlineData("ALTER TABLE ONLY a ADD CONSTRAINT b CHECK (true);", "PGDT1015(statement: ALTER TABLE, create: CREATE TABLE)")]
    [InlineData("ALTER SEQUENCE a RESTART;", "PGDT1015(statement: ALTER SEQUENCE, create: CREATE SEQUENCE)")]
    [InlineData("ALTER TYPE a ADD VALUE 'b';", "PGDT1015(statement: ALTER TYPE, create: CREATE TYPE)")]
    [InlineData("ALTER TYPE a ADD ATTRIBUTE b int;", "PGDT1015(statement: ALTER TYPE, create: CREATE TYPE)")]
    [InlineData("ALTER VIEW a SET (security_barrier);", "PGDT1015(statement: ALTER VIEW, create: CREATE VIEW)")]
    [InlineData("ALTER FUNCTION a() STRICT;", "PGDT1015(statement: ALTER FUNCTION, create: CREATE FUNCTION)")]
    [InlineData("ALTER EXTENSION a UPDATE;", "PGDT1015(statement: ALTER EXTENSION, create: CREATE EXTENSION)")]
    [InlineData("ALTER EXTENSION a ADD TABLE b;", "PGDT1015(statement: ALTER EXTENSION, create: CREATE EXTENSION)")]
    [InlineData("CREATE UNLOGGED SEQUENCE a;", "PGDT1016(statement: CREATE SEQUENCE)")]
    [InlineData("CREATE UNIQUE INDEX a ON b (c);", "PGDT1016(statement: CREATE INDEX)")]
    [InlineData("CREATE MATERIALIZED VIEW a AS SELECT 1;", "PGDT1016(statement: CREATE MATERIALIZED VIEW)")]
    [InlineData("CREATE /* what? */ FOREIGN DATA WRAPPER a;", "PGDT1016(statement: CREATE FOREIGN DATA WRAPPER)")]
    [InlineData("CREATE TRUSTED PROCEDURAL LANGUAGE a;", "PGDT1016(statement: CREATE LANGUAGE)")]
    [InlineData("CREATE DEFAULT CONVERSION a FOR 'UTF8' TO 'LATIN1' FROM b;", "PGDT1016(statement: CREATE CONVERSION)")]
    [InlineData("COMMENT ON CONSTRAINT a ON b IS 'c';", "PGDT1016(statement: COMMENT ON CONSTRAINT)")]
    [InlineData("ALTER TABLE a ENABLE ROW LEVEL SECURITY;", "PGDT1016(statement: ALTER TABLE ... ROW LEVEL SECURITY)")]
    [InlineData("ALTER TABLE a DISABLE TRIGGER b;", "PGDT1016(statement: ALTER TABLE ... TRIGGER)")]
    [InlineData("ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO a;", "PGDT1016(statement: ALTER DEFAULT PRIVILEGES)")]
    [InlineData("ALTER SCHEMA a OWNER TO b;", "PGDT1016(statement: ALTER SCHEMA)")]
    [InlineData("GRANT SELECT ON a TO b;", "PGDT1016(statement: GRANT)")]
    [InlineData("IMPORT FOREIGN SCHEMA a FROM SERVER b INTO c;", "PGDT1016(statement: IMPORT FOREIGN SCHEMA)")]
    [InlineData("SECURITY LABEL ON TABLE a IS 'b';", "PGDT1016(statement: SECURITY LABEL)")]
    [InlineData("ALTER VIEW a ALTER COLUMN b SET DEFAULT 1;", "PGDT1016(statement: ALTER VIEW)")]
    [InlineData("ALTER VIEW a OWNER TO b;", "PGDT1016(statement: ALTER VIEW ... OWNER TO)")]
    [InlineData("ALTER INDEX a ATTACH PARTITION b;", "PGDT1016(statement: ALTER INDEX)")]
    [InlineData("ALTER INDEX a SET (fillfactor = 50);", "PGDT1015(statement: ALTER INDEX, create: CREATE INDEX)")]
    public void A_statement_that_defines_nothing_is_reported(string script, string expected)
    {
        var (model, diagnostics) = ToyProject.Analyze(new(), script);

        model.Elements.Should().BeEmpty();
        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Message.ToString().Should().Be(expected);
        diagnostic.Severity.Should().Be(expected.StartsWith("PGDT1012", StringComparison.Ordinal) ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error);
    }

    [Fact]
    public void Each_thing_that_a_statement_does_is_read_or_reported()
    {
        var (model, diagnostics) = ToyProject.Analyze(new(), "CREATE TABLE a (x int); ALTER TABLE a OWNER TO b, ENABLE ROW LEVEL SECURITY, ADD y int, DROP x");

        ProductAssemblies.Render(diagnostics).Should().Be("""
            1.sql(1,25): error PGDT1015: ALTER TABLE changes an object, but a script describes its final state. Write the change in CREATE TABLE: the order of the statements and of the files does not matter.
            1.sql(1,25): error PGDT1016: PGDT does not support ALTER TABLE ... ROW LEVEL SECURITY yet.

            """);
        model.Elements.Should().ContainSingle().Which.Get(ToyOwnerFacet.Owner).Should().Be("b");
    }

    [Fact]
    public void An_error_in_a_statement_does_not_hide_the_others()
    {
        var (model, diagnostics) = ToyProject.Analyze(new(), "CREATE TABLE a (x int);\n\n  CREATE VEIW b;\nDROP TABLE c;\nCREATE TABLE d (x int);");

        model.Elements.Should().HaveCount(2);
        ProductAssemblies.Render(diagnostics).Should().Be("""
            1.sql(3,10): error PGDT1001: PostgreSQL does not accept this text: syntax error at or near "VEIW".
            1.sql(4,1): error PGDT1013: DROP TABLE has no place in a script that describes the final state. Remove the CREATE statement of the object instead: the deployment finds what to drop.

            """);
    }

    [Fact]
    public void A_statement_too_deep_for_the_parser_is_reported()
    {
        var (_, diagnostics) = ToyProject.Analyze(new(), $"CREATE VIEW v AS SELECT {new string('(', 20_000)}1{new string(')', 20_000)}");

        diagnostics.Should().ContainSingle().Which.Code.Should().Be("PGDT1003");
    }

    [Fact]
    public void Every_diagnostic_of_the_compiler_keeps_its_arguments_in_another_language()
    {
        var text = ProductAssemblies.Render(
            ToyProject.Analyze(new(), "CREATE TABEL a; DROP TABLE \"Été\"; ALTER TABLE a ADD b int;").Diagnostics, PseudoLocale.Culture);

        text.Should().Contain("\"TABEL\"").And.Contain("DROP TABLE").And.Contain("CREATE TABLE").And.Contain("PGDT1015: [").And.NotContain("Remove");
    }
}
